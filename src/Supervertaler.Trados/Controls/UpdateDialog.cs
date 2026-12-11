using System;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// The "Update Available" / "Signed Copy Available" dialogue. Layout only:
    /// TermLensEditorViewPart.ShowUpdateDialog wires the buttons and runs the
    /// install.
    ///
    /// DialogResult.Yes    = installed, or the download page was opened
    /// DialogResult.Ignore = Not Now (quiet for a week)
    /// DialogResult.Cancel = Remind Me Later
    ///
    /// Until 213 this was a plain Form built inline with a literal 440x260 size
    /// and every control at a fixed pixel position, while its 9 pt font grew with
    /// the display scaling. At 250% (the ThinkPad's panel, 11 Dec 2026) the
    /// window stayed 440x260 physical pixels: the text was cut off after one
    /// line and the buttons were off the bottom. Now a TableLayoutPanel and
    /// AutoSize everywhere; the few lengths it needs (column width, gaps,
    /// smallest button) are multiples of the font's height, so they grow with
    /// exactly what makes the text grow. Nothing here may go back to assigning
    /// Location or a literal Size.
    /// </summary>
    internal sealed class UpdateDialog : Form
    {
        // Lengths in font heights (16 px at 100%). Column: about 460 px at 100%.
        private const double ColumnEms = 29, ButtonWidthEms = 5.5, ButtonHeightEms = 1.9;

        internal readonly Label StatusLabel;
        internal readonly LinkLabel FolderLink, NotesLink;
        internal readonly Button InstallButton, SkipButton, LaterButton;

        private readonly TableLayoutPanel _root;
        private readonly FlowLayoutPanel _buttons;
        private readonly Label _message;

        internal UpdateDialog(string newVersion, string currentVersion, bool signedCopy,
            bool canOneClick, bool showFolderLink)
        {
            Text = signedCopy ? "Signed Copy Available" : "Update Available";
            try { Icon = Core.IconHelper.AppIcon; } catch { }
            // None: the font, given in points, is what grows with the display
            // scaling, and every length below is taken from it (ApplyMetrics).
            // A DPI pass on top would scale them twice.
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            _root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };

            _message = new Label
            {
                AutoSize = true,
                Text = signedCopy
                    ? "RWS has now published the signed copy of your version.\n\n" +
                      $"Version:   v{newVersion}\n" +
                      "Your copy came before RWS approval and is not signed."
                    : "A new version of Supervertaler for Trados is available.\n\n" +
                      $"Latest version:   v{newVersion}\n" +
                      $"Your version:      v{currentVersion}"
            };

            // Download progress / success / failure; shown once Install is clicked.
            StatusLabel = new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Visible = false
            };

            // Fallback for Mac/Parallels users or a failed automatic install.
            FolderLink = new LinkLabel
            {
                Text = "Open Plugins folder (manual install)",
                AutoSize = true,
                Visible = showFolderLink
            };

            NotesLink = new LinkLabel
            {
                Text = "What's new since your version?",
                AutoSize = true,
                Visible = !signedCopy   // the same version: nothing is new
            };

            Button MakeButton(string text, DialogResult result) => new Button
            {
                Text = text,
                DialogResult = result,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.System
            };
            InstallButton = MakeButton(canOneClick ? "Install Update" : "Download", DialogResult.None);
            SkipButton = MakeButton("Not Now", DialogResult.Ignore);
            LaterButton = MakeButton("Remind Me Later", DialogResult.Cancel);

            // WrapContents: a very large font moves a button to a second row
            // instead of pushing it past the edge.
            _buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0)
            };
            _buttons.Controls.Add(InstallButton);
            _buttons.Controls.Add(SkipButton);
            _buttons.Controls.Add(LaterButton);

            _root.Controls.Add(_message);
            _root.Controls.Add(StatusLabel);
            _root.Controls.Add(FolderLink);
            _root.Controls.Add(NotesLink);
            _root.Controls.Add(_buttons);
            Controls.Add(_root);

            Font = new Font("Segoe UI", 9f);
            ApplyMetrics();   // OnFontChanged does it again for any later font change

            AcceptButton = InstallButton;
            CancelButton = LaterButton;
            ActiveControl = InstallButton;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_root != null) ApplyMetrics();
        }

        /// <summary>Sets every length from the current font's height.</summary>
        private void ApplyMetrics()
        {
            int em = Math.Max(1, Font.Height);
            int U(double ems) => (int)Math.Round(ems * em);
            int cw = U(ColumnEms);

            _root.SuspendLayout();
            _root.Padding = new Padding(U(1), U(1), U(1), U(0.75));
            _root.ColumnStyles.Clear();
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, cw));

            foreach (Control c in new Control[] { _message, StatusLabel, FolderLink, NotesLink })
            {
                c.MaximumSize = new Size(cw, 0);   // wrap, never widen the window
                c.Margin = new Padding(0, 0, 0, U(0.35));
            }
            _message.Margin = new Padding(0, 0, 0, U(0.75));

            _buttons.MaximumSize = new Size(cw, 0);
            _buttons.Margin = new Padding(0, U(0.75), 0, 0);
            foreach (Button b in new[] { InstallButton, SkipButton, LaterButton })
            {
                b.MinimumSize = new Size(U(ButtonWidthEms), U(ButtonHeightEms));
                b.Padding = new Padding(U(0.4), 0, U(0.4), 0);
                b.Margin = new Padding(0, 0, U(0.5), U(0.25));
            }
            _root.ResumeLayout(true);
        }
    }
}
