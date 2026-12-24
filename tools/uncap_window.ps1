# Dot-sourced by the tests that lay a dialogue out at a SIMULATED scaling
# (dpi_sweep.ps1, matches_tab_test.ps1). Not a test.
#
# Windows, and WinForms itself, never let a window grow past the desktop, and a
# 96 DPI process on the ThinkPad's own screen (3840 x 2400 at 250%) is told that
# is 1536 x 960. A dialogue that sizes itself to its content and is simulated at
# 200% needs more, was cut to 980 pixels, and its buttons were reported "outside
# the window" - on that screen only, not with a larger monitor attached.
#
# Uncap-Window, called once the dialogue is shown and laid out, gives such a
# dialogue the size it asks for. It does nothing when the size was not cut, and
# nothing to a dialogue of a fixed size or one that fits itself to the screen.
# Not for runs at the screen's real scaling: there the limit is the real one.
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
public sealed class UncappedWindow : NativeWindow
{
    const int WM_GETMINMAXINFO = 0x24, MaxTrackSizeOffset = 32, Largest = 16000;
    const uint NoMove = 2, NoZOrder = 4, NoActivate = 16;
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_GETMINMAXINFO) return;
        Marshal.WriteInt32(m.LParam, MaxTrackSizeOffset, Largest);
        Marshal.WriteInt32(m.LParam, MaxTrackSizeOffset + 4, Largest);
    }
    public static void Uncap(Form form)
    {
        var cap = SystemInformation.MaxWindowTrackSize;
        if (!form.AutoSize || (form.Width < cap.Width && form.Height < cap.Height)) return;
        var wanted = form.GetPreferredSize(Size.Empty);
        if (wanted.Width <= form.Width && wanted.Height <= form.Height) return;
        form.AutoSize = false;   // or its next layout cuts it again
        var hook = new UncappedWindow();
        hook.AssignHandle(form.Handle);
        try { if (!SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, wanted.Width, wanted.Height, NoMove | NoZOrder | NoActivate)) throw new System.ComponentModel.Win32Exception(); }
        finally { hook.ReleaseHandle(); }
        if (form.Size != wanted) throw new InvalidOperationException("still cut: wanted " + wanted + ", got " + form.Size);
    }
}
'@
function Uncap-Window([Windows.Forms.Form]$form) { [UncappedWindow]::Uncap($form); [Windows.Forms.Application]::DoEvents() }
