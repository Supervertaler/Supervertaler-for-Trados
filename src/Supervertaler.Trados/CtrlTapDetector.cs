namespace Supervertaler.Trados
{
    /// <summary>
    /// Decides whether a Ctrl press and release was a deliberate "tap" (the
    /// memoQ-style gesture that opens the TermLens popup), from the input
    /// events a low-level hook reports. Pure logic: no Windows calls, no
    /// clock of its own, every time is passed in (GetTickCount milliseconds,
    /// the clock KBDLLHOOKSTRUCT.time and MSLLHOOKSTRUCT.time use). That is
    /// what lets tools\ctrl_tap_test.ps1 check it offline.
    ///
    /// Called from ONE thread only (CtrlTapHook's hook thread), so it takes
    /// no locks.
    ///
    /// The tap was retired in 18.20.186 because Studio could not tell it from
    /// another program's Ctrl shortcut whose letter that program had
    /// swallowed. It came back in 211 as an opt-in, with these guards. Each
    /// one, what it catches, and what it cannot:
    ///
    /// 1. Short hold (<see cref="MaxHoldMs"/>). Catches a Ctrl held while the
    ///    user reaches for a key and changes their mind, and slow Ctrl+click.
    ///    Cannot catch a fast shortcut whose letter we never saw.
    ///
    /// 2. Any other key, up or down, from any source, during the hold. Seen at
    ///    the low-level hook, which runs BEFORE RegisterHotKey processing, so a
    ///    shortcut another program registered the ordinary way (most text
    ///    expanders and launchers, AutoHotkey's default for simple hotkeys) is
    ///    seen here even though the letter never reaches Studio. That is the
    ///    main gain over the 186 filter, which sat at the end of Studio's
    ///    message queue. Cannot see a key that another program's own
    ///    low-level hook swallowed, if that hook was installed after ours
    ///    (Windows calls the newest hook first).
    ///
    /// 3. Injected input (LLKHF_INJECTED / LLMHF_INJECTED): a synthetic Ctrl
    ///    never counts, and any synthetic key or mouse event during the hold,
    ///    shortly before it, or in the settle time after it cancels the tap.
    ///    Catches Supervertaler's own voice commands (SendKeys) and every
    ///    macro tool or text expander that types or presses keys on the user's
    ///    behalf - which is what such a tool does right after swallowing its
    ///    hotkey. Cannot catch a tool that swallows the letter and then does
    ///    something that is not keyboard or mouse input (e.g. only reads the
    ///    clipboard, or only shows its own window - the foreground check in
    ///    CtrlTapHook covers the second).
    ///
    /// 4. Quiet before (<see cref="QuietBeforeKeyMs"/>, <see cref="QuietBeforeMouseMs"/>):
    ///    Ctrl pressed hard on the heels of another key or a mouse click is not
    ///    a tap. Catches fast typing that brushes Ctrl, and the end of another
    ///    program's synthetic burst.
    ///
    /// 5. Mouse: any button or wheel event during the hold (Ctrl+click,
    ///    Ctrl+wheel zoom), and a button still held down at press or release
    ///    (Ctrl+drag), as reported by the caller.
    ///
    /// 6. Settle time (<see cref="SettleMs"/>): the tap only fires if nothing
    ///    else happens for this long after the release. Catches a tool that
    ///    waits for Ctrl to come up before it acts (AutoHotkey's KeyWait
    ///    pattern), and a double tap. Costs the user this much delay.
    /// </summary>
    internal sealed class CtrlTapDetector
    {
        /// <summary>Longest a tap may hold Ctrl. A deliberate tap is 60-150
        /// ms; the 186 filter allowed 400.</summary>
        public const int MaxHoldMs = 300;

        /// <summary>No other key in this long before the Ctrl press.</summary>
        public const int QuietBeforeKeyMs = 250;

        /// <summary>No mouse click or wheel in this long before the Ctrl press.</summary>
        public const int QuietBeforeMouseMs = 500;

        /// <summary>Nothing at all in this long after the release.</summary>
        public const int SettleMs = 150;

        private const int VK_CONTROL  = 0x11;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;

        private bool _holding;
        private bool _spoiled;          // this hold can no longer be a tap
        private int _downAt;
        private bool _pending;          // released cleanly, waiting out the settle time
        private int _releasedAt;
        // Last disturbance of each kind; "long ago" until the first one.
        private int _lastKeyAt;
        private int _lastMouseAt;
        private bool _anyKey, _anyMouse;

        /// <summary>True while a clean release is waiting out the settle time.</summary>
        public bool Pending => _pending;

        /// <summary>Milliseconds until <see cref="TryConfirm"/> can say yes; 0 if it can now.</summary>
        public int RemainingSettle(int now)
        {
            if (!_pending) return 0;
            int left = SettleMs - unchecked(now - _releasedAt);
            return left > 0 ? left : 0;
        }

        public static bool IsCtrl(int vk) => vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL;

        /// <summary>One keyboard event, as the low-level hook saw it.</summary>
        /// <param name="mouseButtonHeld">Whether any mouse button is down right now
        /// (the caller asks Windows; only read for Ctrl events).</param>
        /// <returns>True when this event left a tap waiting out the settle
        /// time - the caller then arranges to call <see cref="TryConfirm"/>.</returns>
        public bool OnKey(int vk, bool down, bool injected, int time, bool mouseButtonHeld)
        {
            if (!IsCtrl(vk) || injected)
            {
                // Another key, or synthetic input of any kind (a synthetic
                // Ctrl included): spoils a hold, cancels a waiting tap.
                Disturb(time, key: true);
                return false;
            }

            if (down)
            {
                if (_holding) return false;      // auto-repeat while held
                _pending = false;                // a second Ctrl press: a double tap is not a tap
                _holding = true;
                _downAt = time;
                _spoiled = mouseButtonHeld
                    || (_anyKey && unchecked(time - _lastKeyAt) < QuietBeforeKeyMs)
                    || (_anyMouse && unchecked(time - _lastMouseAt) < QuietBeforeMouseMs);
                return false;
            }

            // Ctrl up
            if (!_holding) return false;         // release of a press we never saw
            _holding = false;
            int held = unchecked(time - _downAt);
            if (_spoiled || mouseButtonHeld || held < 0 || held > MaxHoldMs)
            {
                _lastKeyAt = time; _anyKey = true;   // a long or spoilt Ctrl counts as "busy" for the next one
                return false;
            }
            _pending = true;
            _releasedAt = time;
            return true;
        }

        /// <summary>A mouse button or wheel event (not a plain move), real or synthetic.</summary>
        public void OnMouse(int time) => Disturb(time, key: false);

        /// <summary>True once, when a clean tap has waited out the settle
        /// time with nothing else happening. Clears it.</summary>
        public bool TryConfirm(int now)
        {
            if (!_pending || _holding) return false;
            if (unchecked(now - _releasedAt) < SettleMs) return false;
            _pending = false;
            return true;
        }

        /// <summary>Forget everything (the tap was switched off, or the
        /// foreground changed under us).</summary>
        public void Reset()
        {
            _holding = _spoiled = _pending = false;
        }

        private void Disturb(int time, bool key)
        {
            if (key) { _lastKeyAt = time; _anyKey = true; }
            else { _lastMouseAt = time; _anyMouse = true; }
            if (_holding) _spoiled = true;
            _pending = false;
        }
    }
}
