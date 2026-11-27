using System;
using System.Drawing;
using System.Windows.Forms;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Adds or edits one Studio comment from the TermLens pane: a severity choice
    /// (Error / Warning / Info, Studio's own words) and the text. Ctrl+Enter or OK
    /// saves, Esc cancels. Laid out with a TableLayoutPanel, no pixel positions.
    /// </summary>
    public class CommentEditDialog : Form
    {
        private readonly ComboBox _severity;
        private readonly TextBox _text;
        private readonly Label _error;

        public string CommentText => _text.Text.Trim();
        public Severity CommentSeverity
        {
            get
            {
                switch (_severity.SelectedIndex)
                {
                    case 0: return Severity.High;
                    case 1: return Severity.Medium;
                    default: return Severity.Low;
                }
            }
        }

        /// <param name="what">The line above the text box: what the comment is on.</param>
        public CommentEditDialog(string title, string what, string text, Severity severity, Font baseFont)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            Font = new Font("Segoe UI", UiScale.FontSize(9f));
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(UiScale.Pixels(480), UiScale.Pixels(300));
            MinimumSize = new Size(UiScale.Pixels(340), UiScale.Pixels(240));

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5,
                Padding = new Padding(UiScale.Pixels(10))
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // what
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // severity
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // text
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // error
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // buttons

            var whatLabel = new Label
            {
                Text = what ?? "",
                AutoSize = true,
                ForeColor = Color.FromArgb(90, 90, 90),
                Margin = new Padding(0, 0, 0, UiScale.Pixels(6)),
                MaximumSize = new Size(UiScale.Pixels(700), 0)
            };
            table.Controls.Add(whatLabel, 0, 0);
            table.SetColumnSpan(whatLabel, 2);

            table.Controls.Add(new Label
            {
                Text = "Severity:",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, UiScale.Pixels(4), UiScale.Pixels(6), 0)
            }, 0, 1);
            _severity = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiScale.Pixels(140),
                Anchor = AnchorStyles.Left
            };
            _severity.Items.AddRange(new object[] { "Error", "Warning", "Info" });
            _severity.SelectedIndex = severity == Severity.High ? 0 : severity == Severity.Medium ? 1 : 2;
            table.Controls.Add(_severity, 1, 1);

            _text = new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Text = (text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"),
                Font = new Font(baseFont?.FontFamily ?? Font.FontFamily, Math.Max(9f, baseFont?.Size ?? 9f)),
                Margin = new Padding(0, UiScale.Pixels(8), 0, 0)
            };
            table.Controls.Add(_text, 0, 2);
            table.SetColumnSpan(_text, 2);

            _error = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(190, 40, 40),
                Visible = false,
                MaximumSize = new Size(UiScale.Pixels(700), 0),
                Margin = new Padding(0, UiScale.Pixels(6), 0, 0)
            };
            table.Controls.Add(_error, 0, 3);
            table.SetColumnSpan(_error, 2);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, UiScale.Pixels(8), 0, 0)
            };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var ok = new Button { Text = "OK", AutoSize = true };
            ok.Click += (s, e) => TryAccept();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            buttons.Controls.Add(new Label
            {
                Text = "Ctrl+Enter saves",
                AutoSize = true,
                ForeColor = Color.FromArgb(130, 130, 130),
                Margin = new Padding(0, UiScale.Pixels(7), UiScale.Pixels(10), 0)
            });
            table.Controls.Add(buttons, 0, 4);
            table.SetColumnSpan(buttons, 2);

            Controls.Add(table);
            CancelButton = cancel;
            Shown += (s, e) => { _text.Focus(); _text.SelectionStart = _text.TextLength; };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && e.Control)
            {
                e.Handled = e.SuppressKeyPress = true;
                TryAccept();
                return;
            }
            base.OnKeyDown(e);
        }

        private void TryAccept()
        {
            if (string.IsNullOrWhiteSpace(_text.Text))
            {
                ShowError("Type a comment, or press Cancel.");
                return;
            }
            DialogResult = DialogResult.OK;
        }

        /// <summary>Shows a reason in the window (e.g. Studio refused the edit) and keeps it open.</summary>
        public void ShowError(string message)
        {
            _error.Text = message ?? "";
            _error.Visible = !string.IsNullOrEmpty(message);
        }
    }
}
