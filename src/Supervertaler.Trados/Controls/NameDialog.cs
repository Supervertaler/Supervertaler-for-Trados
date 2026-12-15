using System;
using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Asks for a name: a memory bank's in "Create new memory bank" (the
    /// SuperMemory toolbar's "+ New memory bank…") and the Library's "Rename
    /// memory bank", where it shows under the box the folder name the bank will
    /// get (<see cref="UserDataPath.NewBankFolderName"/>); and a prompt folder's
    /// in the Library's "New Folder".
    ///
    /// <para>Until 214 all three were built at fixed pixel positions in a fixed-size
    /// window, so at 250% the explanation showed one line, the folder-name line
    /// sat behind the text box and the buttons read "Crea" and "Can". Laid out
    /// like <see cref="NoProjectBankDialog"/>: one column that sizes itself, and
    /// <see cref="DialogScale.Apply"/> for the screen's scaling.</para>
    /// </summary>
    internal sealed class NameDialog : Form
    {
        private const int ContentWidth = 400;

        private readonly TextBox _txtName;
        private readonly Label _lblPreview;
        private readonly Button _btnOk;
        private readonly bool _bankPreview;

        /// <summary>The name as typed; the caller makes it a folder name.</summary>
        public string EnteredName => _txtName.Text;

        /// <summary>The longest realistic state, for tools/dpi_sweep and
        /// tools/layout_probe. Never shown by the plugin.</summary>
        internal NameDialog() : this("Create new memory bank", NewBankText,
            "Acme pharma patents 2026 \u2013 claims amended after the examination report", "Create", true)
        { }

        /// <summary>The explanation "Create new memory bank" shows.</summary>
        internal const string NewBankText =
            "Short name for the new bank (lowercase letters, digits, hyphens or underscores). " +
            "Example: legal, medical, eu-procurement.";

        /// <summary>The name typed, or null when the dialogue was cancelled.</summary>
        /// <param name="bankPreview">Show the bank folder name the text gives.</param>
        internal static string Ask(IWin32Window owner, string title, string text, string initial, string okText, bool bankPreview)
        {
            using (var dlg = new NameDialog(title, text, initial, okText, bankPreview))
            {
                var result = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                return result == DialogResult.OK ? dlg.EnteredName : null;
            }
        }

        internal NameDialog(string title, string text, string initial, string okText, bool bankPreview)
        {
            _bankPreview = bankPreview;
            Icon = IconHelper.AppIcon;
            AutoScaleMode = AutoScaleMode.None;
            Text = title;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            SuspendLayout();
            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(14, 14, 14, 12),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ContentWidth));

            root.Controls.Add(new Label
            {
                Text = text ?? "",
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                ForeColor = Color.FromArgb(60, 60, 60),
                Margin = new Padding(0, 0, 0, 8)
            });

            _txtName = new TextBox
            {
                Text = initial ?? "",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 6)
            };
            root.Controls.Add(_txtName);

            _lblPreview = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 0, 0, 14)
            };
            if (bankPreview) root.Controls.Add(_lblPreview);
            else _txtName.Margin = new Padding(0, 0, 0, 14);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                WrapContents = false
            };
            var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(6, 0, 0, 0) };
            _btnOk = new Button { Text = string.IsNullOrEmpty(okText) ? "OK" : okText, DialogResult = DialogResult.OK, AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(6, 0, 0, 0) };
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(_btnOk);
            root.Controls.Add(buttons);

            Controls.Add(root);
            AcceptButton = _btnOk;
            CancelButton = btnCancel;

            _txtName.TextChanged += (s, e) => UpdatePreview();
            UpdatePreview();
            _txtName.SelectAll();
            ActiveControl = _txtName;

            ResumeLayout(false);
            PerformLayout();
            DialogScale.Apply(this);
        }

        private void UpdatePreview()
        {
            if (!_bankPreview)
            {
                _btnOk.Enabled = _txtName.Text.Trim().Length > 0;
                return;
            }
            var safe = UserDataPath.NewBankFolderName(_txtName.Text);
            var empty = string.IsNullOrEmpty(safe);
            _lblPreview.Text = "Folder name: " + (empty ? "–" : safe);
            _lblPreview.ForeColor = empty ? Color.FromArgb(120, 120, 120) : Color.FromArgb(30, 90, 158);
            _btnOk.Enabled = !empty;
        }
    }
}
