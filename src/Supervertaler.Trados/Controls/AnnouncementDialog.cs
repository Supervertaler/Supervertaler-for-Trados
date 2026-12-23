using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// A tiny, one-way in-app notice with a link out to further reading (e.g. a
    /// GitHub Discussions post). Unlike <see cref="SurveyDialog"/> this collects
    /// no answer and has no server round-trip: it is shown at most once per
    /// caller-supplied id (tracked in <see cref="Settings.AnnouncementState"/>),
    /// and closing it by any means – the link, "Got it", Esc, or the window's
    /// close button – dismisses it for good.
    ///
    /// LAYOUT: laid out with a TableLayoutPanel and Margins, with no computed
    /// coordinates and no literal ClientSize, for the same reason as
    /// <see cref="SurveyDialog"/> – users have every combination of resolution,
    /// DPI and system font size, and a layout built from hardcoded pixel
    /// positions can only be verified on the machine it was written on. Rows
    /// auto-size and the Form follows them, so measurement happens after the
    /// DPI auto-scale pass rather than being frozen in beforehand. Message text
    /// is a compile-time constant today, but sizing to it costs nothing and
    /// means a longer notice later cannot silently clip.
    ///
    /// Deliberately generic so future one-off announcements (e.g. a References
    /// feature launch) reuse this rather than growing a new dialog each time.
    /// </summary>
    internal sealed class AnnouncementDialog : Form
    {
        private const int ContentWidth = 430;

        /// <summary>One tick box in a notice that offers several things (217: the Matches tab and SuperSearch as a
        /// tab): a bold title beside the box, and a line under it saying what it is.</summary>
        internal sealed class Choice
        {
            public Choice(string title, string text) { Title = title; Text = text; }
            public string Title { get; }
            public string Text { get; }
        }

        private readonly CheckBox[] _boxes = new CheckBox[0];

        /// <summary>For each choice, in order: whether it is ticked. Empty without choices.</summary>
        public bool[] Ticked => Array.ConvertAll(_boxes, b => b.Checked);

        /// <param name="acceptLabel">Optional. When given, a second button with this text comes before the close
        /// button and closes the dialogue with <see cref="DialogResult.Yes"/>; the close button and every other
        /// way out give <see cref="DialogResult.Cancel"/> or OK. For a notice that offers one thing to switch on
        /// (217: the Matches tab).</param>
        /// <param name="choices">Optional, with <paramref name="acceptLabel"/>: tick boxes under the message, all
        /// ticked to start with, read back through <see cref="Ticked"/>. The accept button is greyed out while none
        /// is ticked.</param>
        public AnnouncementDialog(string introText, string messageText, string linkUrl, string linkLabel,
            string closeLabel = "Got it", string acceptLabel = null, Choice[] choices = null)
        {
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            SuspendLayout();

            Text = "Supervertaler for Trados";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 9F);
            KeyPreview = true;

            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                    DialogResult = DialogResult.Cancel;
            };

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(20, 16, 20, 16),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ContentWidth));

            var lblIntro = new Label
            {
                Text = introText ?? "",
                ForeColor = Color.FromArgb(90, 90, 90),
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 0, 0, 8)
            };

            var lblMessage = new Label
            {
                Text = messageText ?? "",
                Font = new Font("Segoe UI", 10F),
                ForeColor = Color.FromArgb(30, 30, 30),
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 0, 0, 12)
            };

            var lnkRead = new LinkLabel
            {
                Text = string.IsNullOrEmpty(linkLabel) ? "Read more" : linkLabel,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                LinkColor = Color.FromArgb(0, 102, 204),
                Margin = new Padding(0, 0, 0, 14)
            };
            lnkRead.Click += (s, e) =>
            {
                if (string.IsNullOrEmpty(linkUrl)) return;
                try
                {
                    // Same "open externally" pattern as the SuperMemory Overview
                    // report (AiAssistantViewPart.OnOverview): hand off to the
                    // shell rather than the plugin owning a browser dependency.
                    Process.Start(new ProcessStartInfo(linkUrl) { UseShellExecute = true });
                }
                catch { /* opening the browser is best-effort */ }
            };

            var btnClose = new Button
            {
                Text = string.IsNullOrEmpty(closeLabel) ? "Got it" : closeLabel,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(150, 32),
                MaximumSize = new Size(ContentWidth, 0),
                FlatStyle = FlatStyle.System,
                Margin = new Padding(0)
            };
            btnClose.Click += (s, e) => DialogResult = DialogResult.OK;

            root.Controls.Add(lblIntro);
            root.Controls.Add(lblMessage);
            if (choices != null && choices.Length > 0 && !string.IsNullOrEmpty(acceptLabel))
            {
                _boxes = new CheckBox[choices.Length];
                for (int i = 0; i < choices.Length; i++)
                {
                    var box = new CheckBox
                    {
                        Text = choices[i].Title,
                        Checked = true,
                        AutoSize = true,
                        Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                        ForeColor = Color.FromArgb(30, 30, 30),
                        Margin = new Padding(0, 0, 0, 0)
                    };
                    var text = new Label
                    {
                        Text = choices[i].Text ?? "",
                        ForeColor = Color.FromArgb(70, 70, 70),
                        AutoSize = true,
                        MaximumSize = new Size(ContentWidth - 20, 0),
                        Margin = new Padding(20, 0, 0, i == choices.Length - 1 ? 14 : 8)
                    };
                    text.Click += (s, e) => box.Checked = !box.Checked;
                    _boxes[i] = box;
                    root.Controls.Add(box);
                    root.Controls.Add(text);
                }
            }
            root.Controls.Add(lnkRead);
            if (string.IsNullOrEmpty(acceptLabel))
            {
                root.Controls.Add(btnClose);
            }
            else
            {
                var btnAccept = new Button
                {
                    Text = acceptLabel,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MinimumSize = new Size(150, 32),
                    MaximumSize = new Size(ContentWidth, 0),
                    FlatStyle = FlatStyle.System,
                    Margin = new Padding(0, 0, 8, 0)
                };
                btnAccept.Click += (s, e) => DialogResult = DialogResult.Yes;
                foreach (var box in _boxes)
                    box.CheckedChanged += (s, e) => btnAccept.Enabled = Array.Exists(_boxes, b => b.Checked);
                btnClose.MinimumSize = new Size(100, 32);
                var buttons = new FlowLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = true,
                    MaximumSize = new Size(ContentWidth, 0),
                    Margin = new Padding(0)
                };
                buttons.Controls.Add(btnAccept);
                buttons.Controls.Add(btnClose);
                root.Controls.Add(buttons);
                AcceptButton = btnAccept;
                CancelButton = btnClose;
            }
            Controls.Add(root);

            // Designed at 96 DPI, and said so last, once every control is in, as the designer does: set first,
            // the form scaled itself while still empty, so at 125% or 250% the fonts (in points) grew while
            // every width in pixels stayed as at 100%, and the text wrapped narrow.
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformLayout();
        }
    }
}
