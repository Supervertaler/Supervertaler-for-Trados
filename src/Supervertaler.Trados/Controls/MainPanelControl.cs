using System;
using System.Drawing;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi.Interfaces;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Top-level container for the TermLens ViewPart.
    /// Hosts the TermLensControl directly (no tabs).
    /// The settings gear button is at the top-right.
    /// </summary>
    public class MainPanelControl : UserControl, IUIControl
    {
        private readonly Button _btnSettings;
        private readonly Button _btnHelp;
        private readonly UnsegmentedTextStrip _unsegmented;
        private readonly TermLensControl _termLens;
        private Button _btnBoxMenu;   // 217: only while this panel is a box of the Matches tab

        /// <summary>
        /// Fired when the user clicks the gear/settings button.
        /// </summary>
        public event EventHandler SettingsRequested;

        public MainPanelControl(TermLensControl termLensControl)
        {
            SuspendLayout();

            BackColor = Color.White;
            _termLens = termLensControl;

            // Host TermLensControl directly – no TabControl
            termLensControl.Dock = DockStyle.Fill;
            Controls.Add(termLensControl);

            // Warning strip above it, hidden unless the open document has source
            // text outside every segment. Added after the Fill control so it docks
            // first and takes the top.
            _unsegmented = new UnsegmentedTextStrip();
            Controls.Add(_unsegmented);
            _unsegmented.VisibleChanged += (s, e) => PositionTopButtons();

            // Settings gear button – floats at top-right
            _btnSettings = new Button
            {
                Text = "\uE713",  // Settings gear from Segoe MDL2 Assets
                Size = new Size(UiScale.Pixels(26), UiScale.Pixels(22)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe MDL2 Assets", UiScale.FontSize(8f)),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                UseCompatibleTextRendering = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            _btnSettings.FlatAppearance.BorderSize = 0;
            _btnSettings.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnSettings.Click += (s, e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
            // Studio 2026 first-click-eaten workaround — see Core/ClickThrough.cs.
            Core.ClickThrough.Attach(_btnSettings,
                () => SettingsRequested?.Invoke(this, EventArgs.Empty));

            // Help/about button (?) – floats to the left of the gear button
            _btnHelp = new Button
            {
                Text = "?",
                Size = new Size(UiScale.Pixels(26), UiScale.Pixels(22)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(8f), FontStyle.Bold),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                UseCompatibleTextRendering = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(0, UiScale.Pixels(1), 0, 0),
                Margin = Padding.Empty
            };
            _btnHelp.FlatAppearance.BorderSize = 0;
            _btnHelp.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnHelp.Click += OnHelpDropdown;
            Core.ClickThrough.Attach(_btnHelp, () => OnHelpDropdown(_btnHelp, EventArgs.Empty));

            Controls.Add(_btnSettings);
            Controls.Add(_btnHelp);
            _btnSettings.BringToFront(); // render on top of the content
            _btnHelp.BringToFront();

            ResumeLayout(false);

            // Position buttons at top-right, and keep them there on resize
            Resize += (s, e) => PositionTopButtons();
            PositionTopButtons();
        }

        private void PositionTopButtons()
        {
            if (_btnHelp == null || _btnSettings == null) return;
            // Help "?" at far right, gear to its left - on TermLens's header,
            // so below the warning strip while it shows.
            int top = 1 + (_unsegmented != null && _unsegmented.Visible ? _unsegmented.Height : 0);
            int right = Width - 2;
            if (_btnBoxMenu != null)
            {
                // On the Matches tab the box's menu arrow is the last thing in the header.
                _btnBoxMenu.Location = new Point(right - _btnBoxMenu.Width, top);
                right = _btnBoxMenu.Left;
            }
            _btnHelp.Location = new Point(right - _btnHelp.Width, top);
            _btnSettings.Location = new Point(_btnHelp.Left - _btnSettings.Width, top);
        }

        /// <summary>TermLens's header bar and the bold "TermLens" in it (the Matches tab uses them as its box's title bar).</summary>
        internal Control HeaderBar => _termLens.Header;
        internal Label HeaderTitle => _termLens.HeaderTitle;

        /// <summary>
        /// 217, the Matches tab: TermLens's header serves as the title bar of its box, so the box's menu arrow
        /// goes at the header's right-hand end, after the gear and help buttons, and a right-click on the header
        /// opens the same menu. <paramref name="showMenu"/> gets the control and the point to show the menu at.
        /// Returns the arrow. In TermLens's own pane this is never called: no arrow, nothing changes.
        /// </summary>
        internal Button ShowBoxMenu(Action<Control, Point> showMenu, ToolTip tips)
        {
            if (_btnBoxMenu != null) return _btnBoxMenu;
            var arrow = new Button
            {
                Text = "\u25BE",   // ▾
                Size = new Size(UiScale.Pixels(22), UiScale.Pixels(22)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                ForeColor = Color.FromArgb(90, 90, 90),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            arrow.FlatAppearance.BorderSize = 0;
            arrow.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            Action click = () => showMenu(arrow, new Point(0, arrow.Height));
            arrow.Click += (s, e) => click();
            Core.ClickThrough.Attach(arrow, click);   // Studio 2026 eats a pane's first click
            tips?.SetToolTip(arrow, "Move this box up or down");

            _btnBoxMenu = arrow;
            Controls.Add(arrow);
            arrow.BringToFront();
            _termLens.UseHeaderAsBoxTitle(showMenu);
            PositionTopButtons();
            return arrow;
        }

        /// <summary>Undoes <see cref="ShowBoxMenu"/>: the panel is as it is in its own pane.</summary>
        internal void HideBoxMenu()
        {
            var arrow = _btnBoxMenu;
            if (arrow == null) return;
            _btnBoxMenu = null;
            Controls.Remove(arrow);
            arrow.Dispose();
            _termLens.UseHeaderAsBoxTitle(null);
            PositionTopButtons();
        }

        // Force MA_ACTIVATE on WM_MOUSEACTIVATE — default per Win32 docs but
        // Trados 2026's WPF docking host appears to return something that ends
        // up consuming the LBUTTONDOWN. The override below is harmless when
        // already MA_ACTIVATE; it's the GotFocus-synthesis above that actually
        // fixes the symptom on 2026.
        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21;
            const int MA_ACTIVATE = 1;
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_ACTIVATE;
                return;
            }
            base.WndProc(ref m);
        }

        private void OnHelpDropdown(object sender, EventArgs e)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("TermLens Help", null, (s, ev) =>
                HelpSystem.OpenHelp(HelpSystem.Topics.TermLensPanel));
            menu.Items.Add("MultiTerm Help", null, (s, ev) =>
                HelpSystem.OpenHelp(HelpSystem.Topics.MultiTermSupport));
            menu.Items.Add("-");  // separator
            menu.Items.Add("About Supervertaler for Trados", null, (s, ev) =>
            {
                using (var dlg = new AboutDialog())
                    dlg.ShowDialog(FindForm());
            });
            menu.Show(_btnHelp, new Point(0, _btnHelp.Height));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                HelpSystem.OpenHelp(HelpSystem.Topics.TermLensPanel);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

    }
}
