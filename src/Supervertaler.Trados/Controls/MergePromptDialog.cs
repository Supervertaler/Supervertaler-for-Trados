using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Dialog that prompts the user when adding a term whose source or target
    /// already exists in the termbase. Offers to merge as a synonym (quick or
    /// via the term entry editor), keep both as separate entries, or cancel.
    ///
    /// DialogResult.Yes    = Add as Synonym (quick – insert and done)
    /// DialogResult.Retry  = Add as Synonym &amp; open Term Entry Editor for review
    /// DialogResult.No     = Keep Both (create a separate entry)
    /// DialogResult.Cancel = Cancel (abort the add operation)
    /// </summary>
    public class MergePromptDialog : Form
    {
        private readonly List<MergeMatch> _matches;
        private readonly string _newSource;
        private readonly string _newTarget;
        private Button _btnMerge, _btnEditReview, _btnKeepBoth;

        /// <summary>
        /// A button whose access key is underlined from the start. Windows hides
        /// the underline until Alt is pressed, and a shortcut nobody can see is
        /// one nobody uses.
        /// </summary>
        private sealed class CueButton : Button
        {
            protected override bool ShowKeyboardCues => true;
        }

        /// <summary>
        /// The list of merge matches the user is responding to.
        /// </summary>
        public List<MergeMatch> Matches => _matches;

        /// <summary>
        /// Creates the merge prompt dialog.
        /// </summary>
        /// <param name="matches">Merge candidates. Each carries TermbaseInverted
        /// indicating whether its termbase stores rows in the inverse direction
        /// of the project, used to display the existing entry in project direction.</param>
        /// <param name="newSource">The new term's source, in PROJECT direction
        /// (what the translator typed in the source column).</param>
        /// <param name="newTarget">The new term's target, in PROJECT direction
        /// (what the translator typed in the target column).</param>
        public MergePromptDialog(
            List<MergeMatch> matches, string newSource, string newTarget)
        {
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            _matches = matches ?? new List<MergeMatch>();
            _newSource = newSource ?? "";
            _newTarget = newTarget ?? "";

            BuildUI();
        }

        // Content width in 96-DPI pixels; AutoScaleMode.Dpi scales it with the rest.
        private const int ContentWidth = 460;

        /// <summary>
        /// Lays the dialog out with a TableLayoutPanel and AutoSize everywhere,
        /// the way SurveyDialog does. Until 212 it placed every control at a
        /// computed pixel position with fixed-size labels and a literal
        /// ClientSize; the DPI pass scales those differently from the measured
        /// sizes, so at 250% the lines overlapped and the buttons were cut off
        /// (seen on the ThinkPad, 2 Dec 2026). Nothing here may go back to
        /// assigning Location or a literal ClientSize.
        /// </summary>
        private void BuildUI()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Similar Term Found";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            // Fonts given in points grow with the display scaling; pixel numbers
            // do not (this form sets no AutoScaleDimensions, so the DPI pass has
            // nothing to scale them from). Every width and gap below therefore
            // goes through S(), or at 250% the text wraps into a 460-pixel column
            // and the buttons fall onto a second row (seen 2 Dec 2026).
            float dpi = 1f;
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96f; } catch { }
            if (dpi <= 0f || dpi > 4f) dpi = 1f;
            int S(int px) => (int)Math.Round(px * dpi);
            Padding P(int l, int t, int r, int b) => new Padding(S(l), S(t), S(r), S(b));
            int cw = S(ContentWidth);

            // The new term is supplied in project direction – display directly.
            var displayNewSource = _newSource;
            var displayNewTarget = _newTarget;

            var match = _matches.Count > 0 ? _matches[0] : null;
            string matchDescription = "";
            string synonymAction = "";
            if (match != null)
            {
                // Display the existing match in project direction. When the termbase
                // is inverted relative to the project (e.g. EN→NL termbase, NL→EN
                // project), swap source/target so the translator sees their own
                // language pair, not the termbase's storage direction.
                var displayMatchSource = match.TermbaseInverted ? match.TargetTerm : match.SourceTerm;
                var displayMatchTarget = match.TermbaseInverted ? match.SourceTerm : match.TargetTerm;

                // MatchType is relative to termbase storage. When the termbase is
                // inverted, a DB "source" match means the project-target column
                // matched, and vice versa.
                var effectiveMatchType = match.TermbaseInverted
                    ? (match.MatchType == "source" ? "target" : "source")
                    : match.MatchType;

                if (effectiveMatchType == "source")
                {
                    matchDescription = $"The source term “{displayMatchSource}” already exists " +
                        $"with target “{displayMatchTarget}”";
                    synonymAction = $"Add “{displayNewTarget}” as a target synonym " +
                        $"to the existing entry?";
                }
                else
                {
                    matchDescription = $"The target term “{displayMatchTarget}” already exists " +
                        $"with source “{displayMatchSource}”";
                    synonymAction = $"Add “{displayNewSource}” as a source synonym " +
                        $"to the existing entry?";
                }

                matchDescription += $"\nin termbase “{match.TermbaseName}”.";

                int additionalCount = _matches.Count - 1;
                if (additionalCount > 0)
                {
                    matchDescription += $"\n(and {additionalCount} more " +
                        $"{(additionalCount == 1 ? "match" : "matches")} in other termbases)";
                }
            }

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = P(20, 16, 20, 12),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, cw));

            Label Line(string text, FontStyle style, Padding margin) => new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(cw, 0),
                Font = style == FontStyle.Regular ? Font : new Font("Segoe UI", 9f, style),
                Margin = margin
            };
            Label Rule(Padding margin) => new Label
            {
                BorderStyle = BorderStyle.Fixed3D,
                AutoSize = false,
                Height = Math.Max(2, S(2)),
                Dock = DockStyle.Fill,
                Margin = margin
            };

            root.Controls.Add(Line("You are adding:", FontStyle.Regular, P(0, 0, 0, 2)));
            root.Controls.Add(Line($"  {displayNewSource}  →  {displayNewTarget}", FontStyle.Bold,
                P(0, 0, 0, 8)));
            root.Controls.Add(Rule(P(0, 0, 0, 8)));
            root.Controls.Add(Line(matchDescription, FontStyle.Regular, P(0, 0, 0, 8)));
            root.Controls.Add(Line(synonymAction, FontStyle.Italic, P(0, 0, 0, 10)));
            root.Controls.Add(Rule(P(0, 0, 0, 10)));

            // --- Buttons: right-aligned, each as wide as its text needs ---
            CueButton MakeButton(string text, DialogResult result) => new CueButton
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(S(80), S(30)),
                Padding = P(6, 0, 6, 0),
                DialogResult = result,
                Margin = P(8, 0, 0, 0)
            };
            var btnMerge = MakeButton("Add as &Synonym", DialogResult.Yes);
            var btnEditReview = MakeButton("Add && &Edit…", DialogResult.None);
            var btnKeepBoth = MakeButton("&Keep Both", DialogResult.No);
            var btnCancel = MakeButton("Cancel", DialogResult.Cancel);
            btnEditReview.Click += (s, e) =>
            {
                DialogResult = DialogResult.Retry;
                Close();
            };

            var tips = new ToolTip();
            tips.SetToolTip(btnMerge, "Quickly add the term as a synonym to the existing entry (S or Enter)");
            tips.SetToolTip(btnEditReview, "Add as synonym and open the Term Entry Editor for review (E)");
            tips.SetToolTip(btnKeepBoth, "Create a separate termbase entry instead of merging (K)");
            tips.SetToolTip(btnCancel, "Cancel without adding the term (Esc)");

            _btnMerge = btnMerge; _btnEditReview = btnEditReview; _btnKeepBoth = btnKeepBoth;

            // RightToLeft flow: added in reverse so they read left to right as
            // Add as Synonym, Add & Edit, Keep Both, Cancel. WrapContents lets a
            // very large font move a button to a second row instead of clipping.
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                MaximumSize = new Size(cw, 0),
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(btnKeepBoth);
            buttons.Controls.Add(btnEditReview);
            buttons.Controls.Add(btnMerge);
            root.Controls.Add(buttons);

            Controls.Add(root);

            // Added in reverse for the right-to-left row, so tab order must be set:
            // otherwise Cancel gets the focus and Enter cancels instead of adding.
            btnMerge.TabIndex = 0; btnEditReview.TabIndex = 1; btnKeepBoth.TabIndex = 2; btnCancel.TabIndex = 3;
            ActiveControl = btnMerge;
            AcceptButton = btnMerge;
            CancelButton = btnCancel;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            if (TryAccessKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// The buttons' access keys: S, E and K, alone or with Alt. Handled here
        /// and not left to WinForms' mnemonics, which depend on the message loop
        /// the dialog runs in; inside Studio that is not ours. The dialog has no
        /// control one can type in, so a bare letter cannot be meant as text.
        /// </summary>
        internal bool TryAccessKey(Keys keyData)
        {
            if ((keyData & (Keys.Control | Keys.Shift)) != 0) return false;
            Button button;
            switch (keyData & Keys.KeyCode)
            {
                case Keys.S: button = _btnMerge; break;
                case Keys.E: button = _btnEditReview; break;
                case Keys.K: button = _btnKeepBoth; break;
                default: return false;
            }
            if (button == null || !button.Enabled || !button.Visible) return false;
            button.PerformClick();
            return true;
        }
    }
}
