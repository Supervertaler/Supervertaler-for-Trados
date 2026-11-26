using System;
using System.Windows.Forms;

namespace Supervertaler.Trados
{
    /// <summary>
    /// IMessageFilter that offers a plain Escape key-down to the owner, so it
    /// can close the TermLens number popup or the TermLens popup. One of three
    /// Escape paths (with EscapeKeyHook and EscapeKeyHookLL); Studio's editor
    /// eats Escape before this filter in most places, which is why the other
    /// two exist.
    ///
    /// Until 211 this class was CtrlTapFilter and also held the Ctrl tap
    /// detector, switched off since 18.20.186. The opt-in tap that came back in
    /// 211 lives in CtrlTapHook / CtrlTapDetector: it needs a low-level hook to
    /// see injected input and keys swallowed by other programs, which a message
    /// filter never sees.
    /// </summary>
    internal sealed class EscapeMessageFilter : IMessageFilter
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_ESCAPE  = 0x1B;

        private readonly Func<bool> _onEscape;

        /// <param name="onEscape">Called on a plain Escape key-down; return
        /// true to CONSUME the keypress (something was closed). Return false
        /// to let Escape reach Studio untouched - which is what happens
        /// whenever no Supervertaler popup is open, so Studio's own Escape
        /// behaviour is unaffected. Alt+Escape (WM_SYSKEYDOWN, the Windows
        /// window switcher) is never touched.</param>
        public EscapeMessageFilter(Func<bool> onEscape)
        {
            _onEscape = onEscape ?? throw new ArgumentNullException(nameof(onEscape));
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_KEYDOWN) return false;
            // m.WParam is IntPtr (64-bit under x64): read as Int64 and mask to
            // the virtual-key byte before narrowing, or high bits throw.
            int vk = (int)(m.WParam.ToInt64() & 0xFF);
            return vk == VK_ESCAPE && _onEscape();
        }
    }
}
