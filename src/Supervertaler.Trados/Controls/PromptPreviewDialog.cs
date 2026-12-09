using System;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Read-only dialog showing exactly what will be sent to the AI for a Batch
    /// Translate or Batch Proofread call: assembled system prompt (incl. termbase,
    /// language-specific checks, full bilingual document context for proofread,
    /// and the active custom prompt) plus the numbered segment list.
    ///
    /// Triggered by the "Preview prompt" link in BatchTranslateControl. Works in
    /// both API and Clipboard mode and does not actually call the LLM – useful
    /// for inspecting before incurring cost or for debugging unexpected output.
    ///
    /// Bonus button copies the same text to the clipboard, so the dialog can
    /// double as a "manual paste into web LLM" path even when not in Clipboard
    /// Mode.
    /// </summary>
    public class PromptPreviewDialog : Form
    {
        private TextBox _txt;

        /// <summary>
        /// The text as a Windows text box needs it: every line break as CR+LF.
        /// A text box shows a lone LF as nothing at all, so a memory-bank file
        /// saved with Unix line endings ran together into one paragraph
        /// ("house defaultsWhere each rule..."), headings and lists included.
        /// Display only: what is sent to the AI is not changed.
        /// </summary>
        internal static string ForDisplay(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var lf = ((char)10).ToString();
            var cr = ((char)13).ToString();
            return text.Replace(cr + lf, lf).Replace(cr, lf).Replace(lf, cr + lf);
        }
        private Button _btnCopy;
        private Button _btnClose;
        private Label _lblHeader;
        private Label _lblWarning;

        /// <param name="warning">Shown in amber under the header when given: something
        /// that makes this prompt differ from what the translator would expect, such as
        /// a memory bank that could not be narrowed down for the document.</param>
        public PromptPreviewDialog(string title, string contentLabel, string content, string warning = null)
        {
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            BuildUI(title, contentLabel, content, warning);
        }

        private void BuildUI(string title, string contentLabel, string content, string warning)
        {
            // Scaled to the screen DPI by DialogScale.Apply at the end of the
            // constructor: AutoScaleMode.Dpi, which this set before, scaled nothing.
            AutoScaleMode = AutoScaleMode.None;
            Text = title ?? "Prompt preview";
            Size = new Size(900, 700);
            MinimumSize = new Size(500, 400);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.White;

            _lblHeader = new Label
            {
                Dock = DockStyle.Top,
                // As tall as its text at the window's width (FitToText): it carries
                // which request this is out of how many, and that used to be a
                // footnote 90,000 characters below, where it was read by nobody. A
                // fixed three lines cut its last sentence off.
                Height = 64,
                Padding = new Padding(12, 10, 12, 0),
                Text = contentLabel ?? "This is exactly what will be sent to the AI for this batch.",
                Font = new Font("Segoe UI", 9f, FontStyle.Italic),
                ForeColor = Color.FromArgb(80, 80, 80),
                AutoSize = false,
                TextAlign = ContentAlignment.TopLeft
            };

            // Multi-line read-only TextBox – simpler than RichTextBox, handles huge
            // text well, gives us monospace font for prompt readability, lets the
            // user select-all + copy via Ctrl+A / Ctrl+C natively.
            _txt = new TextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                // Wrapped. Without it every long paragraph - and a prompt is mostly
                // long paragraphs - runs off the right edge, so reading one means
                // scrolling horizontally, line by line. On a 90,000-character
                // preview that is how a reader concludes something is missing when
                // it is only past the edge, or further down than they scrolled.
                WordWrap = true,
                Font = new Font("Consolas", 9.5f),
                BackColor = Color.White,
                Margin = new Padding(8),
                Text = ForDisplay(content ?? "(no prompt to preview)")
            };

            var pnlButtons = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                Padding = new Padding(8, 8, 8, 8)
            };

            _btnCopy = new Button
            {
                Text = "📋  Copy to clipboard",
                Size = new Size(170, 28),
                Location = new Point(8, 10),
                FlatStyle = FlatStyle.System
            };
            _btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(_txt.Text);
                    _btnCopy.Text = "✓  Copied";
                    var t = new Timer { Interval = 1500 };
                    t.Tick += (s2, e2) =>
                    {
                        _btnCopy.Text = "📋  Copy to clipboard";
                        t.Stop();
                        t.Dispose();
                    };
                    t.Start();
                }
                catch { /* clipboard may be locked – swallow */ }
            };

            _btnClose = new Button
            {
                Text = "Close",
                Size = new Size(90, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(pnlButtons.Width - 100, 10),
                FlatStyle = FlatStyle.System,
                DialogResult = DialogResult.OK
            };

            pnlButtons.Controls.Add(_btnCopy);
            pnlButtons.Controls.Add(_btnClose);

            Controls.Add(_txt);
            if (!string.IsNullOrWhiteSpace(warning))
            {
                // Between the text and the header, so it docks just below the header.
                _lblWarning = new Label
                {
                    Dock = DockStyle.Top,
                    Height = 48,
                    Padding = new Padding(12, 6, 12, 6),
                    Text = "⚠ " + warning,
                    ForeColor = Color.FromArgb(138, 90, 0),
                    BackColor = Color.FromArgb(255, 244, 214),
                    AutoSize = false,
                    TextAlign = ContentAlignment.MiddleLeft
                };
                Controls.Add(_lblWarning);
            }
            Controls.Add(_lblHeader);
            Controls.Add(pnlButtons);
            Supervertaler.Trados.Core.DialogScale.Apply(this);

            Load += (s, e) => FitLabels();
            Resize += (s, e) => FitLabels();

            AcceptButton = _btnClose;
            CancelButton = _btnClose;
        }

        private void FitLabels()
        {
            FitToText(_lblHeader);
            FitToText(_lblWarning);
        }

        /// <summary>
        /// Makes a top-docked label exactly as tall as its wrapped text at its
        /// current width. Measured after DialogScale, so the font and padding are
        /// the scaled ones.
        /// </summary>
        private static void FitToText(Label label)
        {
            if (label == null || label.Width <= 0) return;
            // The label's own measure: same renderer and wrapping as its painting,
            // padding included (TextRenderer.MeasureText came out a line short).
            var height = label.GetPreferredSize(new Size(Math.Max(50, label.Width), 0)).Height + 4;
            if (label.Height != height) label.Height = height;
        }
    }
}
