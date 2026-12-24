using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Maps an external MultiTerm termbase (.sdltb / .ttb) onto a Supervertaler termbase:
    /// pick the source/target language, choose a destination termbase (new or existing),
    /// and map each descriptive field onto a Supervertaler column. Writes via
    /// <see cref="TermbaseImporter"/>. Concept-oriented entries are flattened to bilingual
    /// pairs; extra terms per language become synonyms.
    /// </summary>
    public class ImportTermbaseDialog : Form
    {
        private readonly ImportedTermbase _tb;
        private readonly string _dbPath;
        private readonly List<TermbaseInfo> _existing;

        private ComboBox _cboSource;
        private ComboBox _cboTarget;
        private Label _lblSourceCode;
        private Label _lblTargetCode;
        private Label _lblExample;
        private RadioButton _rdoNew;
        private RadioButton _rdoExisting;
        private TextBox _txtNewName;
        private ComboBox _cboExisting;
        private DataGridView _grid;
        private Label _lblPreview;
        private Button _btnImport;

        /// <summary>True if an import was performed.</summary>
        public bool DidImport { get; private set; }

        /// <summary>Summary of the completed import (null if none).</summary>
        public ImportSummary Summary { get; private set; }

        // Friendly labels for the field-target combo, in display order.
        private static readonly (ImportFieldTarget Target, string Label)[] TargetChoices =
        {
            (ImportFieldTarget.Ignore, "(ignore)"),
            (ImportFieldTarget.Definition, "Definition"),
            (ImportFieldTarget.Domain, "Domain"),
            (ImportFieldTarget.Notes, "Notes"),
            (ImportFieldTarget.Context, "Context"),
            (ImportFieldTarget.PartOfSpeech, "Part of speech"),
            (ImportFieldTarget.Url, "URL"),
            (ImportFieldTarget.Client, "Client"),
            (ImportFieldTarget.Project, "Project"),
            // Must be listed: LabelFor() looks every suggested target up here, and
            // a field named "Abbreviation" is now suggested as one.
            (ImportFieldTarget.Abbreviation, "Abbreviation"),
            (ImportFieldTarget.ForbiddenFlag, "Forbidden flag"),
            (ImportFieldTarget.AppendToNotes, "Append to notes"),
        };

        public ImportTermbaseDialog(ImportedTermbase tb, string dbPath)
        {
            _tb = tb ?? throw new ArgumentNullException(nameof(tb));
            _dbPath = dbPath;
            _existing = LoadExistingTermbases(dbPath);

            BuildUi();
            PopulateLanguages();
            PopulateFieldGrid();
            UpdatePreview();
        }

        // A name not already used by an existing termbase (appends " (2)", " (3)"…).
        private string UniqueName(string baseName)
        {
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "Imported termbase";
            bool Taken(string n) => _existing.Any(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase));
            if (!Taken(baseName)) return baseName;
            for (int i = 2; i < 1000; i++)
            {
                var candidate = $"{baseName} ({i})";
                if (!Taken(candidate)) return candidate;
            }
            return baseName;
        }

        private static List<TermbaseInfo> LoadExistingTermbases(string dbPath)
        {
            try
            {
                using (var reader = new TermbaseReader(dbPath))
                {
                    if (reader.Open()) return reader.GetTermbases();
                }
            }
            catch { /* fall through to empty list */ }
            return new List<TermbaseInfo>();
        }

        // One TableLayoutPanel, every row and control sized by its own text, so the
        // dialog lays itself out at any display scaling (213: until then every
        // control sat at a pixel position worked out for 100%, and at 150% the rows
        // ran into each other and Import and Cancel were cut off).
        private void BuildUi()
        {
            Icon = IconHelper.AppIcon;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Import termbase";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            Color labelColor = Color.FromArgb(80, 80, 80);
            // The content's width at 100%, scaled to the display; everything wraps inside it.
            int width = DialogScale.Pixels(608);

            var root = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(DialogScale.Pixels(16)),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width / 2));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width - width / 2));
            void Full(Control c) { root.Controls.Add(c); root.SetColumnSpan(c, 2); }
            Label Caption(string text, int top) => new Label { Text = text, AutoSize = true, ForeColor = labelColor, Margin = new Padding(0, DialogScale.Pixels(top), 0, DialogScale.Pixels(3)) };

            Full(new Label
            {
                Text = $"Source: {_tb.Name}  ({_tb.Format.ToUpperInvariant()}) – "
                     + $"{_tb.ConceptCount} entries, {_tb.Languages.Count} languages",
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(40, 40, 40),
                Margin = new Padding(0, 0, 0, DialogScale.Pixels(8))
            });

            // A combo box says it needs less height than Windows gives it at high
            // scaling (40 px, then 49, at 250%) until its window exists, and the
            // row kept the first figure and cut the bottom edge off. So its window
            // is made, in the dialogue's font, before it goes into its row.
            ComboBox List(Padding margin, bool enabled = true)
            {
                var c = new ComboBox { Font = Font, Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = enabled, Margin = margin };
                c.CreateControl();
                return c;
            }
            // ---- Languages (auto-detected from the file) ----
            root.Controls.Add(Caption("Store as source:", 0));
            root.Controls.Add(Caption("Store as target:", 0));
            _cboSource = List(new Padding(0, 0, DialogScale.Pixels(8), 0));
            _cboTarget = List(new Padding(0));
            _cboSource.SelectedIndexChanged += (s, e) => { UpdateCodeLabels(); UpdateExample(); UpdatePreview(); };
            _cboTarget.SelectedIndexChanged += (s, e) => { UpdateCodeLabels(); UpdateExample(); UpdatePreview(); };
            root.Controls.Add(_cboSource);
            root.Controls.Add(_cboTarget);

            _lblSourceCode = new Label { AutoSize = true, MaximumSize = new Size(width / 2, 0), ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f), Margin = new Padding(0, DialogScale.Pixels(2), 0, 0) };
            _lblTargetCode = new Label { AutoSize = true, MaximumSize = new Size(width - width / 2, 0), ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f), Margin = new Padding(0, DialogScale.Pixels(2), 0, 0) };
            root.Controls.Add(_lblSourceCode);
            root.Controls.Add(_lblTargetCode);

            // Example row so the user can confirm which side is which language.
            _lblExample = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                ForeColor = Color.FromArgb(50, 90, 50),
                Font = new Font("Segoe UI", 8.5f),
                Margin = new Padding(0, DialogScale.Pixels(6), 0, 0)
            };
            Full(_lblExample);

            Full(new Label
            {
                Text = "Matching works in both directions automatically – this only sets how "
                     + "entries are stored and displayed.",
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 8f),
                Margin = new Padding(0, DialogScale.Pixels(4), 0, 0)
            });

            // ---- Destination ----
            Full(Caption("Destination termbase:", 12));
            var dest = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0) };
            dest.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dest.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _rdoNew = new RadioButton { Text = "Create new:", AutoSize = true, Checked = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, DialogScale.Pixels(8), 0) };
            _txtNewName = new TextBox { Dock = DockStyle.Fill, Text = UniqueName(_tb.Name), BackColor = Color.FromArgb(250, 250, 250), Margin = new Padding(0, DialogScale.Pixels(2), 0, DialogScale.Pixels(2)) };
            _rdoNew.CheckedChanged += (s, e) => UpdateDestinationEnabled();
            _rdoExisting = new RadioButton { Text = "Import into:", AutoSize = true, Enabled = _existing.Count > 0, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, DialogScale.Pixels(8), 0) };
            _cboExisting = List(new Padding(0, DialogScale.Pixels(2), 0, DialogScale.Pixels(2)), enabled: false);
            _rdoExisting.CheckedChanged += (s, e) => UpdateDestinationEnabled();
            foreach (var tbi in _existing)
                _cboExisting.Items.Add($"{tbi.Name}  ({tbi.SourceLang} → {tbi.TargetLang})");
            if (_existing.Count > 0) _cboExisting.SelectedIndex = 0;
            dest.Controls.Add(_rdoNew);
            dest.Controls.Add(_txtNewName);
            dest.Controls.Add(_rdoExisting);
            dest.Controls.Add(_cboExisting);
            Full(dest);

            // ---- Field mapping ----
            Full(Caption("Field mapping:", 12));
            _grid = new DataGridView
            {
                Width = width,
                Height = DialogScale.Pixels(190),
                Margin = new Padding(0),
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                // Rows as tall as their text: a fixed row height clips it at high scaling.
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                EditMode = DataGridViewEditMode.EditOnEnter
            };
            // Give header and cell text vertical breathing room so ascenders/descenders
            // aren't clipped at higher DPI scaling.
            _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(3, 4, 3, 4);
            _grid.DefaultCellStyle.Padding = new Padding(3, 2, 3, 2);
            var colField = new DataGridViewTextBoxColumn { HeaderText = "MultiTerm field", ReadOnly = true, FillWeight = 30, MinimumWidth = DialogScale.Pixels(120) };
            var colSample = new DataGridViewTextBoxColumn { HeaderText = "Example", ReadOnly = true, FillWeight = 38, MinimumWidth = DialogScale.Pixels(120) };
            var colTarget = new DataGridViewComboBoxColumn { HeaderText = "Import as", FillWeight = 32, MinimumWidth = DialogScale.Pixels(150), FlatStyle = FlatStyle.Flat };
            foreach (var choice in TargetChoices) colTarget.Items.Add(choice.Label);
            _grid.Columns.AddRange(colField, colSample, colTarget);
            Full(_grid);

            _lblPreview = new Label { AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Color.FromArgb(60, 60, 60), Margin = new Padding(0, DialogScale.Pixels(8), 0, 0) };
            Full(_lblPreview);

            // ---- Buttons ----
            _btnImport = new Button { Text = "Import", AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(0, 0, DialogScale.Pixels(8), 0) };
            _btnImport.Click += OnImportClick;
            var btnCancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.System, Margin = new Padding(0) };
            // Buttons that size to their text keep at least the usual 75 x 23, scaled.
            foreach (var b in new[] { _btnImport, btnCancel }) b.MinimumSize = new Size(DialogScale.Pixels(75), DialogScale.Pixels(23));
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, DialogScale.Pixels(16), 0, 0) };
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(_btnImport);
            Full(buttons);
            AcceptButton = _btnImport;
            CancelButton = btnCancel;

            Controls.Add(root);
        }

        private void PopulateLanguages()
        {
            foreach (var lang in _tb.Languages)
            {
                _cboSource.Items.Add(lang.ToString());
                _cboTarget.Items.Add(lang.ToString());
            }

            // Default to the file's own order (first language = source, second = target).
            // Direction is a storage/display choice only; matching is language-code driven
            // and handles inverted termbases automatically, so we do NOT bias toward the
            // active project's direction here.
            if (_tb.Languages.Count > 0) _cboSource.SelectedIndex = 0;
            if (_tb.Languages.Count > 1) _cboTarget.SelectedIndex = 1;
            else if (_tb.Languages.Count > 0) _cboTarget.SelectedIndex = 0;

            if (_tb.Languages.Count < 2)
            {
                _btnImport.Enabled = false;
                _lblPreview.Text = "This termbase has fewer than two languages – nothing to import.";
            }
            UpdateCodeLabels();
            UpdateExample();
        }

        // Shows a real example entry for the chosen pair so the user can confirm the
        // language identification ("that side is English, that side is Dutch").
        private void UpdateExample()
        {
            if (_lblExample == null) return;
            var src = SelectedSourceLanguage();
            var tgt = SelectedTargetLanguage();
            if (src == null || tgt == null || src.Id == tgt.Id) { _lblExample.Text = ""; return; }

            foreach (var c in _tb.Concepts)
            {
                var st = c.TermsFor(src.Id);
                var tt = c.TermsFor(tgt.Id);
                if (st.Count > 0 && tt.Count > 0)
                {
                    _lblExample.Text = $"Example:  {src.Name}: “{st[0]}”   →   {tgt.Name}: “{tt[0]}”";
                    return;
                }
            }
            _lblExample.Text = "Example: (no entry has a term in both selected languages)";
        }

        private void UpdateCodeLabels()
        {
            var src = SelectedSourceLanguage();
            var tgt = SelectedTargetLanguage();
            _lblSourceCode.Text = src != null ? $"stored as: {LanguageUtils.CanonicalLocale(src.Locale ?? src.Name)}" : "";
            _lblTargetCode.Text = tgt != null ? $"stored as: {LanguageUtils.CanonicalLocale(tgt.Locale ?? tgt.Name)}" : "";
        }

        private void PopulateFieldGrid()
        {
            var suggested = TermbaseImporter.SuggestFieldMap(_tb.DiscoveredFields);
            foreach (var field in _tb.DiscoveredFields)
            {
                var sample = FirstSampleValue(field);
                int idx = _grid.Rows.Add(field, sample, LabelFor(suggested.TryGetValue(field, out var t) ? t : ImportFieldTarget.AppendToNotes));
                _grid.Rows[idx].Cells[0].Tag = field;
            }
            if (_tb.DiscoveredFields.Count == 0)
            {
                _grid.Enabled = false;
            }
        }

        private string FirstSampleValue(string field)
        {
            foreach (var c in _tb.Concepts)
            {
                if (c.Fields.TryGetValue(field, out var v) && !string.IsNullOrWhiteSpace(v)) return Trunc(v);
                foreach (var lf in c.LanguageFields.Values)
                    if (lf.TryGetValue(field, out var lv) && !string.IsNullOrWhiteSpace(lv)) return Trunc(lv);
            }
            return "";
        }

        private static string Trunc(string s) => s.Length > 60 ? s.Substring(0, 60) + "…" : s;

        private ImportLanguage SelectedSourceLanguage() =>
            _cboSource.SelectedIndex >= 0 && _cboSource.SelectedIndex < _tb.Languages.Count
                ? _tb.Languages[_cboSource.SelectedIndex] : null;

        private ImportLanguage SelectedTargetLanguage() =>
            _cboTarget.SelectedIndex >= 0 && _cboTarget.SelectedIndex < _tb.Languages.Count
                ? _tb.Languages[_cboTarget.SelectedIndex] : null;

        private void UpdateDestinationEnabled()
        {
            _txtNewName.Enabled = _rdoNew.Checked;
            _cboExisting.Enabled = _rdoExisting.Checked && _existing.Count > 0;
        }

        private void UpdatePreview()
        {
            var src = SelectedSourceLanguage();
            var tgt = SelectedTargetLanguage();
            if (src == null || tgt == null) { _lblPreview.Text = ""; return; }
            if (src.Id == tgt.Id)
            {
                _lblPreview.Text = "Source and target languages must differ.";
                return;
            }

            int pairs = _tb.Concepts.Count(c =>
                c.TermsFor(src.Id).Count > 0 && c.TermsFor(tgt.Id).Count > 0);
            int skipped = _tb.ConceptCount - pairs;
            _lblPreview.Text = skipped > 0
                ? $"Will import ~{pairs} term pair(s); {skipped} entr(y/ies) have no term on one side and will be skipped."
                : $"Will import ~{pairs} term pair(s).";
        }

        private ImportOptions BuildOptions(long destId)
        {
            var opt = new ImportOptions
            {
                SourceLanguageId = SelectedSourceLanguage().Id,
                TargetLanguageId = SelectedTargetLanguage().Id,
                DestinationTermbaseId = destId
            };
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var field = row.Cells[0].Tag as string;
                if (string.IsNullOrEmpty(field)) continue;
                var label = row.Cells[2].Value as string;
                opt.FieldMap[field] = TargetFor(label);
            }
            return opt;
        }

        private async void OnImportClick(object sender, EventArgs e)
        {
            var src = SelectedSourceLanguage();
            var tgt = SelectedTargetLanguage();
            if (src == null || tgt == null || src.Id == tgt.Id)
            {
                MessageBox.Show("Choose two different languages for source and target.",
                    "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            long destId;
            try
            {
                if (_rdoNew.Checked)
                {
                    var name = _txtNewName.Text.Trim();
                    if (name.Length == 0)
                    {
                        MessageBox.Show("Enter a name for the new termbase.",
                            "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    // Termbase names must be unique; catch the collision here with a clear
                    // message instead of letting the UNIQUE constraint surface as a raw error.
                    if (_existing.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        MessageBox.Show(
                            $"A termbase named \"{name}\" already exists.\n\n"
                            + "Choose a different name, or select \"Import into\" to add these terms "
                            + "to the existing termbase.",
                            "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        _txtNewName.Focus();
                        _txtNewName.SelectAll();
                        return;
                    }
                    destId = TermbaseReader.CreateTermbase(_dbPath, name,
                        LanguageUtils.CanonicalLocale(src.Locale ?? src.Name),
                        LanguageUtils.CanonicalLocale(tgt.Locale ?? tgt.Name));
                    // Importing a client's termbase is not consent to send it to a
                    // model – it starts not-AI-enabled like any other new one (#62).
                    NewTermbaseDefaults.Apply(destId);
                }
                else
                {
                    var idx = _cboExisting.SelectedIndex;
                    if (idx < 0 || idx >= _existing.Count)
                    {
                        MessageBox.Show("Select a termbase to import into.",
                            "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    destId = _existing[idx].Id;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not prepare the destination termbase:\n{ex.Message}",
                    "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var options = BuildOptions(destId);

            _btnImport.Enabled = false;
            UseWaitCursor = true;
            ImportSummary summary = null;
            Exception error = null;
            try
            {
                summary = await Task.Run(() => TermbaseImporter.Import(_tb, options, _dbPath));
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                UseWaitCursor = false;
                _btnImport.Enabled = true;
            }

            if (error != null)
            {
                MessageBox.Show($"Import failed:\n{error.Message}",
                    "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Summary = summary;
            DidImport = true;

            var msg = $"Imported {summary.Added} term pair(s)"
                    + (summary.SynonymsAdded > 0 ? $" and {summary.SynonymsAdded} synonym(s)" : "")
                    + $".\n\nDuplicates skipped: {summary.Duplicates}";
            if (summary.Warnings.Count > 0)
                msg += "\n\n" + string.Join("\n", summary.Warnings);

            MessageBox.Show(msg, "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string LabelFor(ImportFieldTarget target) =>
            TargetChoices.First(c => c.Target == target).Label;

        private static ImportFieldTarget TargetFor(string label)
        {
            foreach (var c in TargetChoices)
                if (c.Label == label) return c.Target;
            return ImportFieldTarget.Ignore;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                HelpSystem.OpenHelp(HelpSystem.Topics.TermbaseEditor);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
