using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Is Studio showing a window that waits for a person - a message box, a
    /// "Save changes?" prompt, a project-upgrade question? For the MCP tools
    /// that drive Studio unattended (issue #140): they must fail with a clear
    /// error rather than wait for a click nobody will make.
    ///
    /// <para><b>What counts.</b> A visible, enabled top-level window of this
    /// process, with a title bar, whose owner is disabled. That is what a modal
    /// dialogue does to the window it belongs to, whichever toolkit drew it
    /// (Win32 MessageBox, WinForms ShowDialog, WPF ShowDialog). Docked and
    /// floating panes have an enabled owner, tooltips and menus no title bar.
    /// A window with a progress bar is not counted: that is Studio working,
    /// not asking.</para>
    ///
    /// <para><b>Any thread, never blocks.</b> Only calls that read the window
    /// manager's own state: <c>InternalGetWindowText</c> rather than
    /// GetWindowText, which sends WM_GETTEXT to the window's thread and would
    /// wait on a busy UI thread - the very case this is for.</para>
    /// </summary>
    internal static class StudioDialogs
    {
        internal sealed class Dialog
        {
            public IntPtr Handle;
            public string Title;
            /// <summary>The texts of its labels and buttons, in window order.</summary>
            public List<string> Texts = new List<string>();
            public string Describe() => StudioDialogs.Describe(Title, Texts);
        }

        /// <summary>The dialogue this process is showing now, or null. Never throws.</summary>
        internal static Dialog Find()
        {
            try
            {
                var pid = (uint)Process.GetCurrentProcess().Id;
                Dialog found = null;
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var p);
                    if (p != pid) return true;
                    if (!IsDialog(h)) return true;
                    found = Read(h);
                    return false;   // the first is enough
                }, IntPtr.Zero);
                return found;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsDialog(IntPtr h)
        {
            if (!IsWindowVisible(h) || !IsWindowEnabled(h)) return false;
            var owner = GetWindow(h, GW_OWNER);
            if (owner == IntPtr.Zero) return false;
            var style = GetWindowLong(h, GWL_STYLE);
            bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
            bool ownerEnabled = IsWindowEnabled(owner);
            return IsDialogCandidate(hasCaption, ownerEnabled, HasProgressBar(h));
        }

        /// <summary>The rule, apart from the window manager so it can be tested.</summary>
        internal static bool IsDialogCandidate(bool hasCaption, bool ownerEnabled, bool hasProgressBar) =>
            hasCaption && !ownerEnabled && !hasProgressBar;

        private static bool HasProgressBar(IntPtr h)
        {
            bool found = false;
            EnumChildWindows(h, (c, _) =>
            {
                if (ClassOf(c).IndexOf("progress", StringComparison.OrdinalIgnoreCase) >= 0) { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static Dialog Read(IntPtr h)
        {
            var d = new Dialog { Handle = h, Title = TextOf(h) };
            int seen = 0;
            EnumChildWindows(h, (c, _) =>
            {
                if (++seen > 200) return false;   // a huge form is not a question; enough read
                if (!IsWindowVisible(c)) return true;
                var cls = ClassOf(c);
                if (cls.IndexOf("static", StringComparison.OrdinalIgnoreCase) < 0 &&
                    cls.IndexOf("button", StringComparison.OrdinalIgnoreCase) < 0 &&
                    cls.IndexOf("label", StringComparison.OrdinalIgnoreCase) < 0 &&
                    cls.IndexOf("richedit", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
                var t = TextOf(c);
                if (!string.IsNullOrWhiteSpace(t)) d.Texts.Add(t);
                return true;
            }, IntPtr.Zero);
            return d;
        }

        /// <summary>
        /// One line naming the window: "\"Title\": text | OK | Cancel" (buttons
        /// keep their place), at most 400 characters, ampersands of access keys
        /// removed. Testable without a window.
        /// </summary>
        internal static string Describe(string title, IList<string> texts)
        {
            string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(
                (s ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&"), @"\s+", " ").Trim();
            var parts = (texts ?? new List<string>()).Select(Clean).Where(s => s.Length > 0).Distinct().ToList();
            var head = "\"" + (Clean(title).Length > 0 ? Clean(title) : "(untitled window)") + "\"";
            var line = parts.Count > 0 ? head + ": " + string.Join(" | ", parts) : head;
            return line.Length <= 400 ? line : line.Substring(0, 397) + "...";
        }

        private static string TextOf(IntPtr h)
        {
            var sb = new StringBuilder(512);
            InternalGetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private const uint GW_OWNER = 4;
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;

        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int InternalGetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    }
}
