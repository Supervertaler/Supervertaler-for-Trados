using System;
using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Asked before a write into a memory bank when no project bank is chosen:
    /// make (or use) the bank named after the project, pick an existing bank, or
    /// cancel. Until 211 such writes went to a bank called "default", which they
    /// created - a bank the toolbar does not even show (#135).
    ///
    /// <para><c>_shared</c> is not offered: it is loaded for every job, and the
    /// files these writes make (figures.md, harvests, saved answers) describe one
    /// project.</para>
    /// </summary>
    internal sealed class NoProjectBankDialog : Form
    {
        private const int ContentWidth = 460;

        private readonly NoBankOffer _offer;
        private readonly RadioButton _rbProject;
        private readonly RadioButton _rbExisting;
        private readonly ComboBox _cmbExisting;
        private readonly Button _btnOk;
        // Not _rbProject.Visible: that reads false until the form is shown, so
        // the project option was never preselected.
        private readonly bool _hasProjectBank;

        public NoBankReply Reply { get; private set; } = NoBankReply.Cancelled;

        /// <summary>The longest realistic state, for tools/layout_probe and the
        /// dialog gallery. Never shown by the plugin.</summary>
        internal NoProjectBankDialog() : this(new NoBankOffer
        {
            ProjectName = "PROJ-001 Acme - application as filed, claims amended after the examination report (final)",
            ProjectBank = "proj-001-acme-application-as-filed-claims-amended-after-the-examination-report-final",
            Existing = new System.Collections.Generic.List<string>
            {
                "acme-legal", "acme-pharma-patents-2026", "proj-001-acme-application-as-filed-claims-amended-after-the-examination-report"
            }
        }, "The tracked-changes harvest")
        { }

        /// <summary>Shows the question; Cancelled when it is closed any other way than Continue.</summary>
        internal static NoBankReply Ask(IWin32Window owner, NoBankOffer offer, string what)
        {
            using (var dlg = new NoProjectBankDialog(offer, what))
            {
                return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.Reply : NoBankReply.Cancelled;
            }
        }

        /// <param name="what">What is about to be written, as the start of a
        /// sentence: "The image descriptions (figures.md)".</param>
        internal NoProjectBankDialog(NoBankOffer offer, string what)
        {
            _offer = offer ?? new NoBankOffer();
            _hasProjectBank = !string.IsNullOrEmpty(_offer.ProjectBank);

            Icon = IconHelper.AppIcon;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Choose a memory bank";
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
                Padding = new Padding(16, 14, 16, 12),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ContentWidth));

            var project = string.IsNullOrWhiteSpace(_offer.ProjectName) ? "this project" : "“" + _offer.ProjectName + "”";
            root.Controls.Add(Wrapped("No memory bank is chosen for " + project + ".", new Font("Segoe UI", 9f, FontStyle.Bold), new Padding(0, 0, 0, 6)));
            root.Controls.Add(Wrapped((string.IsNullOrWhiteSpace(what) ? "This" : what)
                + " goes into the project's memory bank. Nothing is sent or written until you choose one. "
                + "Your shared bank is not offered: it is read for every job.", Font, new Padding(0, 0, 0, 10)));

            _rbProject = new RadioButton
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 0),
                Text = !_hasProjectBank ? ""
                    : _offer.ProjectBankExists
                        ? "Use the bank named after this project:"
                        : "Create a bank for this project and use it:",
                Visible = _hasProjectBank
            };
            root.Controls.Add(_rbProject);
            // The name on a label of its own: a radio button does not wrap, and a
            // project name can be a sentence long.
            if (_hasProjectBank)
            {
                var name = Wrapped(_offer.ProjectBank, new Font("Segoe UI", 9f, FontStyle.Bold), new Padding(20, 0, 0, 8));
                name.MaximumSize = new Size(ContentWidth - 20, 0);
                name.Click += (s, e) => _rbProject.Checked = true;
                root.Controls.Add(name);
            }

            _rbExisting = new RadioButton
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 2),
                Text = "Use an existing memory bank:",
                Enabled = _offer.Existing.Count > 0
            };
            root.Controls.Add(_rbExisting);

            _cmbExisting = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = ContentWidth - 20,
                Margin = new Padding(20, 0, 0, 12)
            };
            foreach (var b in _offer.Existing) _cmbExisting.Items.Add(b);
            root.Controls.Add(_cmbExisting);
            if (_offer.Existing.Count == 0)
                root.Controls.Add(Wrapped("(There are no memory banks yet.)", Font, new Padding(20, 0, 0, 12)));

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
            _btnOk = new Button { Text = "Continue", AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(6, 0, 0, 0) };
            _btnOk.Click += OnContinue;
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(_btnOk);
            root.Controls.Add(buttons);

            Controls.Add(root);
            AcceptButton = _btnOk;
            CancelButton = btnCancel;

            _rbProject.CheckedChanged += (s, e) => UpdateState();
            _rbExisting.CheckedChanged += (s, e) => UpdateState();
            _cmbExisting.SelectedIndexChanged += (s, e) => UpdateState();
            _cmbExisting.DropDown += (s, e) => _rbExisting.Checked = true;

            if (_hasProjectBank) _rbProject.Checked = true;
            else if (_rbExisting.Enabled) _rbExisting.Checked = true;
            UpdateState();
            ResumeLayout(false);
            PerformLayout();
            DialogScale.Apply(this);
        }

        private void UpdateState()
        {
            _cmbExisting.Enabled = _rbExisting.Enabled;
            _btnOk.Enabled = Picked() != null;
        }

        /// <summary>The answer the controls give now, or null when nothing is picked.</summary>
        private NoBankReply Picked()
        {
            if (_hasProjectBank && _rbProject.Checked)
                return new NoBankReply { Answer = NoBankAnswer.ProjectBank, Bank = _offer.ProjectBank };
            if (_rbExisting.Checked && _cmbExisting.SelectedItem != null)
                return new NoBankReply { Answer = NoBankAnswer.Existing, Bank = _cmbExisting.SelectedItem.ToString() };
            return null;
        }

        private void OnContinue(object sender, EventArgs e)
        {
            var picked = Picked();
            if (picked == null) return;
            Reply = picked;
            DialogResult = DialogResult.OK;
        }

        private static Label Wrapped(string text, Font font, Padding margin) => new Label
        {
            Text = text,
            Font = font,
            AutoSize = true,
            MaximumSize = new Size(ContentWidth, 0),
            Margin = margin
        };
    }
}
