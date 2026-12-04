using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Supervertaler.Core.SuperVault;

namespace Supervertaler.Trados.SuperVault
{
    /// <summary>
    /// The EverTM browser's "Export these to TMX...": what will be exported (every row of the list), how the language
    /// codes are written (one language pair, as the list shows it, unless the user chooses "as stored"), then Save As.
    /// The export itself runs in the background afterwards (VaultLibrary.StartExport).
    /// </summary>
    internal sealed class ExportCodesDialog : Form
    {
        readonly EverTmCodesPanel _codes = new EverTmCodesPanel(canSwap: false) { Dock = DockStyle.Fill };
        readonly Button _export = new Button { Text = "Export...", AutoSize = true };
        readonly string _sourceLang, _targetLang;

        public ExportCodesDialog(string store, VaultFilter filter, string sourceLang, string targetLang, long units)
        {
            _sourceLang = sourceLang;
            _targetLang = targetLang;
            Text = "Export these to TMX";
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            Font = new Font("Segoe UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var info = new Label
            {
                Text = VaultLibrary.Units(units, CultureInfo.CurrentCulture) + ": every row of the list, not only the selected ones. " +
                       "Its language pair, search and filters decide what goes in; its order does not.",
                AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 0, 0, 4),
            };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
            buttons.Controls.AddRange(new Control[] { cancel, _export });
            var layout = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(12), MinimumSize = new Size(584, 0) };
            layout.Controls.Add(info, 0, 0);
            layout.Controls.Add(_codes, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            AcceptButton = _export;
            CancelButton = cancel;

            _codes.SetPair(sourceLang, targetLang);
            _codes.OnePair = true;   // the list shows one pair: the file should say so
            _codes.Changed += (s, e) => _export.Enabled = _codes.Problem == null && !_codes.Busy;
            _export.Click += (s, e) => ChooseFile();
            Load += (s, e) => _codes.Read(store, filter);

            Supervertaler.Trados.Core.DialogScale.Apply(this);
            Supervertaler.Trados.Core.DialogScale.FitToScreen(this);
        }

        /// <summary>The codes to write, or null for "as stored".</summary>
        public VaultExportCodes Codes { get; private set; }

        /// <summary>Where to save.</summary>
        public string FilePath { get; private set; }

        void ChooseFile()
        {
            if (_codes.Problem != null || _codes.Busy) return;
            var codes = _codes.Codes;
            var name = "EverTM " + (codes != null ? codes.Source + "-" + codes.Target : _sourceLang + "-" + _targetLang) + " " +
                       DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".tmx";
            using (var dlg = new SaveFileDialog { Filter = "TMX files (*.tmx)|*.tmx", FileName = name, Title = Text, OverwritePrompt = true, AddExtension = true, DefaultExt = "tmx" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                FilePath = dlg.FileName;
            }
            Codes = codes;
            DialogResult = DialogResult.OK;
        }

        // Tests
        internal EverTmCodesPanel CodesPanel => _codes;
    }
}
