using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Supervertaler.Trados
{
    /// <summary>
    /// The opt-in Ctrl tap for the TermLens popup (TermLens settings, "TermLens
    /// popup key"; 211). Exists only while the tap is switched on: the default,
    /// Alt+L only, installs nothing.
    ///
    /// Low-level keyboard and mouse hooks (WH_KEYBOARD_LL, WH_MOUSE_LL) rather
    /// than the IMessageFilter the 186 tap used, because only these see what
    /// is needed to tell a tap from something else: keys consumed by another
    /// program's RegisterHotKey before they reach Studio, the injected flag on
    /// synthetic input, and mouse clicks anywhere. The decision itself is
    /// <see cref="CtrlTapDetector"/>; its summary lists every guard and what
    /// each cannot catch.
    ///
    /// Same threading as <see cref="EscapeKeyHookLL"/>, for the same reason:
    /// a low-level hook holds every key and click on the PC until it returns,
    /// so it lives on a thread of its own that does nothing else, never on
    /// Studio's UI thread. That thread owns the detector outright (no locks).
    /// It reaches the UI thread only to report a confirmed tap, by POSTING a
    /// message (never waiting); the UI thread drops a report that arrives late,
    /// so a busy Studio never opens the popup seconds after the tap.
    ///
    /// A tap fires only when Studio was the foreground window at the press and
    /// still is the same window when the settle time ends; the UI side then
    /// also requires Studio's main window to be the active form (no dialog).
    /// </summary>
    internal sealed class CtrlTapHook : IDisposable
    {
        private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostThreadMessage(uint idThread, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public int message;
            public IntPtr wParam;
            public IntPtr lParam;
            public int time;
            public int pt_x;
            public int pt_y;
        }

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_TIMER = 0x0113;
        private const int WM_QUIT = 0x0012;
        private const int WM_TAP = 0x8000 + 0x5E2;     // WM_APP range, private to our own window
        private const int LLKHF_LOWER_IL_INJECTED = 0x02;
        private const int LLKHF_INJECTED = 0x10;
        private const uint PM_NOREMOVE = 0x0000;

        /// <summary>The UI thread acts on a tap report at most this old. Older
        /// means Studio was busy; opening the popup then would surprise.</summary>
        private const int FreshMs = 250;

        private readonly uint _ownPid;
        private readonly UiWindow _window;
        private readonly IntPtr _windowHandle;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private readonly LowLevelProc _keyProc;     // held so the GC can't collect them while hooked
        private readonly LowLevelProc _mouseProc;

        // Hook thread only.
        private readonly CtrlTapDetector _detector = new CtrlTapDetector();
        private IntPtr _keyHook, _mouseHook;
        private IntPtr _foregroundAtPress;
        private bool _timerArmed;

        private volatile uint _hookThreadId;
        private bool _disposed;

        /// <summary>Construct on the UI thread: <paramref name="onTap"/> runs
        /// there, for each confirmed tap.</summary>
        public CtrlTapHook(Action onTap)
        {
            if (onTap == null) throw new ArgumentNullException(nameof(onTap));
            using (var me = Process.GetCurrentProcess())
                _ownPid = (uint)me.Id;
            _window = new UiWindow(onTap);
            _windowHandle = _window.Handle;
            _keyProc = KeyProc;
            _mouseProc = MouseProc;
            _thread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "Supervertaler Ctrl tap hook",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
            _ready.Wait(2000);
        }

        /// <summary>For tests: whether both hooks are in place.</summary>
        internal bool Installed => _keyHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;

        private void HookThreadMain()
        {
            try
            {
                PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);   // this thread's queue, so WM_QUIT can't be lost
                _hookThreadId = GetCurrentThreadId();
                IntPtr mod;
                using (var me = Process.GetCurrentProcess())
                using (var main = me.MainModule)
                    mod = GetModuleHandle(main.ModuleName);
                _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, mod, 0);
                int keyErr = Marshal.GetLastWin32Error();
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, mod, 0);
                int mouseErr = Marshal.GetLastWin32Error();
                // Both or neither: without the mouse hook, Ctrl+click would count as a tap.
                if (_keyHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
                {
                    Core.DiagnosticLog.WriteAlways("CtrlTap",
                        "hooks not installed, errors " + keyErr + "/" + mouseErr + " - the Ctrl tap is off; Alt+L still works");
                    Unhook();
                }
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.WriteAlways("CtrlTap", "hook thread failed: " + ex.Message); } catch { }
                Unhook();
            }
            finally
            {
                _ready.Set();
            }
            if (_keyHook == IntPtr.Zero) return;

            try
            {
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == WM_TIMER && msg.hwnd == IntPtr.Zero)
                        OnSettleTimer(msg.wParam);
                }
            }
            catch { }
            finally
            {
                Unhook();
            }
        }

        private void Unhook()
        {
            if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
            if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        }

        // Runs on the hook thread for every key event on the PC: keep it trivial.
        private IntPtr KeyProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    // KBDLLHOOKSTRUCT: vkCode, scanCode, flags, time, dwExtraInfo
                    int vk = Marshal.ReadInt32(lParam, 0);
                    int flags = Marshal.ReadInt32(lParam, 8);
                    int time = Marshal.ReadInt32(lParam, 12);
                    int m = wParam.ToInt32();
                    bool down = m == WM_KEYDOWN || m == WM_SYSKEYDOWN;
                    bool injected = (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
                    bool ctrl = CtrlTapDetector.IsCtrl(vk);

                    if (ctrl && down && !injected)
                        _foregroundAtPress = GetForegroundWindow();

                    bool buttons = ctrl && AnyMouseButtonDown();
                    if (_detector.OnKey(vk, down, injected, time, buttons))
                        ArmTimer(CtrlTapDetector.SettleMs);
                }
            }
            catch { }
            return CallNextHookEx(_keyHook, nCode, wParam, lParam);
        }

        // Every mouse event on the PC, moves included: return at once for those.
        private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && wParam.ToInt32() != WM_MOUSEMOVE)
                {
                    // MSLLHOOKSTRUCT: POINT pt (8 bytes), mouseData, flags, time, dwExtraInfo
                    _detector.OnMouse(Marshal.ReadInt32(lParam, 16));
                }
            }
            catch { }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private static bool AnyMouseButtonDown()
        {
            // VK_LBUTTON, VK_RBUTTON, VK_MBUTTON, VK_XBUTTON1, VK_XBUTTON2
            return (GetAsyncKeyState(0x01) & 0x8000) != 0
                || (GetAsyncKeyState(0x02) & 0x8000) != 0
                || (GetAsyncKeyState(0x04) & 0x8000) != 0
                || (GetAsyncKeyState(0x05) & 0x8000) != 0
                || (GetAsyncKeyState(0x06) & 0x8000) != 0;
        }

        private void ArmTimer(int ms)
        {
            // A thread timer: WM_TIMER lands in this thread's GetMessage loop.
            // One at a time; an armed one re-checks the remaining time itself.
            if (_timerArmed) return;
            if (SetTimer(IntPtr.Zero, UIntPtr.Zero, (uint)Math.Max(10, ms), IntPtr.Zero) != UIntPtr.Zero)
                _timerArmed = true;
        }

        private void OnSettleTimer(IntPtr timerId)
        {
            KillTimer(IntPtr.Zero, new UIntPtr((ulong)timerId.ToInt64()));
            _timerArmed = false;

            int now = Environment.TickCount;        // GetTickCount: the hook events' own clock
            if (!_detector.Pending) return;         // something cancelled it meanwhile
            int left = _detector.RemainingSettle(now);
            if (left > 0) { ArmTimer(left); return; }
            if (!_detector.TryConfirm(now)) return;

            // The same Studio window must still be in front: a tool that took
            // the focus elsewhere after swallowing its shortcut is not a tap.
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg != _foregroundAtPress) return;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid != _ownPid) return;

            PostMessage(_windowHandle, WM_TAP, (IntPtr)now, IntPtr.Zero);
        }

        /// <summary>Call on the UI thread. Removes both hooks and ends the thread.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            uint tid = _hookThreadId;
            if (tid != 0) PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            try { _window.DestroyHandle(); } catch { }
        }

        /// <summary>For tests: waits for the hook thread to end after Dispose.</summary>
        internal bool WaitForExit(int ms) => _thread.Join(ms);

        /// <summary>Message-only window on the UI thread that receives the
        /// hook thread's tap reports.</summary>
        private sealed class UiWindow : NativeWindow
        {
            private readonly Action _onTap;

            public UiWindow(Action onTap)
            {
                _onTap = onTap;
                CreateHandle(new CreateParams { Parent = (IntPtr)(-3) });   // HWND_MESSAGE
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg != WM_TAP)
                {
                    base.WndProc(ref m);
                    return;
                }
                int age = unchecked(Environment.TickCount - (int)m.WParam.ToInt64());
                if (age >= 0 && age <= FreshMs)
                {
                    try { _onTap(); }
                    catch (Exception ex)
                    {
                        try { Core.DiagnosticLog.WriteAlways("CtrlTap", "tap handler failed: " + ex.Message); } catch { }
                    }
                }
            }
        }
    }
}
