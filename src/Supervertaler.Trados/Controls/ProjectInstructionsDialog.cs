using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Supervertaler.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Shows, edits and creates the open project's instructions:
    /// <c>supervertaler-instructions.md</c> in the Studio project folder, and the
    /// language files beside it (<see cref="ProjectInstructions"/>).
    ///
    /// <para>The file is often managed outside Supervertaler - an agency's own
    /// tools read and write it - so it is written as bank files are, through
    /// <see cref="BankFileStore.SaveFile(string, string, string)"/>: its own line
    /// endings and BOM kept, an edit made outside since it was opened never
    /// overwritten without asking, the previous version kept in the data folder's
    /// backups. Plain text, for the reason <see cref="BankFileEditorDialog"/> gives.</para>
    ///
    /// <para>Laid out with a TableLayoutPanel and AutoSize rows, so nothing here
    /// computes a pixel position.</para>
    /// </summary>
    internal class ProjectInstructionsDialog : Form
    {
        private readonly string _folder;
        private readonly string _projectName;
        private readonly string _targetLang;

        private readonly ComboBox _cmbFile;
        private readonly TextBox _txtPath;
        private readonly Label _lblStatus;
        private readonly TextBox _txt;
        private readonly Button _btnCreate;
        private readonly Button _btnSave;
        private readonly Button _btnOpenFolder;
        private readonly Button _btnClose;

        /// <summary>The file shown, its version when read (null: not created yet), and its text as read.</summary>
        private string _path;
        private string _version;
        private string _loadedText;
        private bool _switching;

        private sealed class FileChoice
        {
            public string Path;
            public string Label;
            public override string ToString() => Label;
        }

        public ProjectInstructionsDialog(string projectFolder, string projectName, string targetLang)
        {
            _folder = projectFolder;
            _projectName = projectName;
            _targetLang = targetLang;

            Icon = Core.IconHelper.AppIcon;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Project instructions" + (string.IsNullOrWhiteSpace(projectName) ? "" : " – " + projectName);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 600);
            MinimumSize = new Size(480, 360);
            BackColor = Color.White;

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 6,
                Padding = new Padding(12, 10, 12, 10),
                BackColor = Color.White,
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // intro
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // file
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // path
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // status
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // text
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // buttons

            var intro = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                MaximumSize = new Size(730, 0),
                Margin = new Padding(0, 0, 0, 8),
                ForeColor = Color.FromArgb(80, 80, 80),
                Text = "Instructions for this project, written before the work starts: the client's instructions, "
                     + "or a brief on purpose, audience and sensitive points. They go with every AI task in this "
                     + "project (Batch Translate, Proofread, Revise, the AI Assistant and AutoPrompt) and take "
                     + "precedence over the memory bank. The bank's project notes, recorded during the work, take "
                     + "precedence over them. A file for a language (supervertaler-instructions.nl.md) or a variant "
                     + "(supervertaler-instructions.nl-BE.md) is added to the general file for work into that language.",
            };
            grid.Controls.Add(intro, 0, 0);
            grid.SetColumnSpan(intro, 2);

            grid.Controls.Add(new Label { Text = "File:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 3) }, 0, 1);
            _cmbFile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
            _cmbFile.SelectedIndexChanged += (s, e) => OnFileChosen();
            grid.Controls.Add(_cmbFile, 1, 1);

            grid.Controls.Add(new Label { Text = "Path:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 3) }, 0, 2);
            _txtPath = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 3) };
            grid.Controls.Add(_txtPath, 1, 2);

            _lblStatus = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                MaximumSize = new Size(730, 0),
                Margin = new Padding(0, 4, 0, 6),
                Font = new Font("Segoe UI", 8.25f, FontStyle.Italic),
                ForeColor = Color.FromArgb(110, 110, 110),
            };
            grid.Controls.Add(_lblStatus, 0, 3);
            grid.SetColumnSpan(_lblStatus, 2);

            _txt = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = true,
                AcceptsTab = true,
                Font = new Font("Consolas", 9f),
                BackColor = Color.FromArgb(252, 252, 252),
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
            };
            grid.Controls.Add(_txt, 0, 4);
            grid.SetColumnSpan(_txt, 2);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                WrapContents = false,
                Margin = new Padding(0, 10, 0, 0),
            };
            _btnClose = MakeButton("Close");
            _btnClose.DialogResult = DialogResult.Cancel;
            _btnSave = MakeButton("Save");
            _btnSave.Click += (s, e) => Guarded(Save);
            _btnCreate = MakeButton("Create");
            _btnCreate.Click += (s, e) => Guarded(Create);
            _btnOpenFolder = MakeButton("Open folder");
            _btnOpenFolder.Click += (s, e) => Guarded(OpenFolder);
            buttons.Controls.Add(_btnClose);
            buttons.Controls.Add(_btnSave);
            buttons.Controls.Add(_btnCreate);
            buttons.Controls.Add(_btnOpenFolder);
            grid.Controls.Add(buttons, 0, 5);
            grid.SetColumnSpan(buttons, 2);

            Controls.Add(grid);
            Core.DialogScale.Apply(this);
            Core.DialogScale.FitToScreen(this);

            AcceptButton = null;   // Enter inserts a newline: this is a text editor
            CancelButton = _btnClose;

            FormClosing += (s, e) =>
            {
                if (DialogResult == DialogResult.OK || !IsDirty) return;
                if (!ConfirmDiscard()) e.Cancel = true;
            };
            Load += (s, e) => Guarded(FillFiles);
        }

        private static Button MakeButton(string text) => new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(90, 26),
            FlatStyle = FlatStyle.System,
            Margin = new Padding(8, 0, 0, 0),
        };

        private bool IsDirty => _version != null && _txt.Enabled && !_txt.ReadOnly
            && !string.Equals(Normalise(_txt.Text), Normalise(_loadedText), StringComparison.Ordinal);

        private static string Normalise(string s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        private bool ConfirmDiscard() =>
            MessageBox.Show(this, "Your changes to " + Path.GetFileName(_path ?? "") + " are not saved.\n\nDiscard them?",
                "Project instructions", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            == DialogResult.Yes;

        /// <summary>The plain file, the file for this job's target language, and every instruction file already there.</summary>
        private void FillFiles()
        {
            var choices = new List<FileChoice>();
            void Add(string path)
            {
                if (path == null || choices.Any(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))) return;
                var name = Path.GetFileName(path);
                var exists = File.Exists(path);
                var tag = BankLanguageFiles.TagOf(name);
                var fit = tag == null ? null
                    : BankLanguageFiles.Classify(name, _targetLang) == BankLanguageFiles.Fit.Other ? "not for this job's target language"
                    : "for " + tag;
                choices.Add(new FileChoice
                {
                    Path = path,
                    Label = name + (fit != null ? "  (" + fit + ")" : "  (general)") + (exists ? "" : "  – not created yet"),
                });
            }

            Add(ProjectInstructions.PathFor(_folder));
            var target = BankLanguageFiles.ResolveTarget(_targetLang);
            if (target != null) Add(ProjectInstructions.PathFor(_folder, target));
            try
            {
                foreach (var path in Directory.GetFiles(_folder, ProjectInstructions.BaseName + "*.md", SearchOption.TopDirectoryOnly)
                             .Where(p => ProjectInstructions.IsInstructionsFile(Path.GetFileName(p)))
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    Add(path);
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "The project folder could not be listed: " + ex.Message;
            }

            _switching = true;
            _cmbFile.Items.Clear();
            foreach (var c in choices) _cmbFile.Items.Add(c);
            _switching = false;
            if (_cmbFile.Items.Count > 0) _cmbFile.SelectedIndex = 0;
        }

        private FileChoice _shown;

        private void OnFileChosen()
        {
            if (_switching) return;
            var chosen = _cmbFile.SelectedItem as FileChoice;
            if (chosen == null || ReferenceEquals(chosen, _shown)) return;
            if (IsDirty && !ConfirmDiscard())
            {
                _switching = true;
                _cmbFile.SelectedItem = _shown;
                _switching = false;
                return;
            }
            _shown = chosen;
            Guarded(() => ShowFile(chosen.Path));
        }

        /// <summary>Reads <paramref name="path"/> into the editor, or shows that it is not there yet, or why it cannot be read.</summary>
        private void ShowFile(string path)
        {
            _path = path;
            _txtPath.Text = path;
            var read = BankFileStore.LoadFile(path);

            if (read.Ok)
            {
                _version = read.Version;
                _loadedText = read.Content;
                // The TextBox needs CRLF to show line breaks; the file's own endings are kept on save.
                _txt.Text = Normalise(read.Content).Replace("\n", "\r\n");
                _txt.Enabled = true;
                _txt.ReadOnly = false;
                _btnCreate.Visible = false;
                _btnSave.Visible = true;
                _btnSave.Enabled = true;
                _lblStatus.Text = StatusFor(path, read.Content);
            }
            else if (read.Error == null)
            {
                _version = null;
                _loadedText = "";
                _txt.Text = "";
                _txt.Enabled = false;
                _btnCreate.Visible = true;
                _btnSave.Visible = false;
                _lblStatus.Text = Directory.Exists(_folder)
                    ? "This file does not exist yet. Nothing needs it to: without it, no instructions are sent. Create makes it, with a heading to start from."
                    : "The project folder " + _folder + " is not there (moved or disconnected), so nothing can be created in it.";
                _btnCreate.Enabled = Directory.Exists(_folder);
            }
            else
            {
                // Locked, or not UTF-8: shown, never written.
                _version = null;
                _loadedText = "";
                _txt.Text = "";
                _txt.Enabled = false;
                _btnCreate.Visible = false;
                _btnSave.Visible = true;
                _btnSave.Enabled = false;
                _lblStatus.Text = read.Error + " It is not sent with AI tasks until this is fixed.";
            }
            _txt.Select(0, 0);
        }

        /// <summary>Whether the file goes with this job, and whether all of it does.</summary>
        private string StatusFor(string path, string content)
        {
            var name = Path.GetFileName(path);
            var fit = BankLanguageFiles.Classify(name, _targetLang);
            string sent;
            if (fit == BankLanguageFiles.Fit.General)
                sent = "Sent with every AI task in this project.";
            else if (fit == BankLanguageFiles.Fit.Other)
                sent = "Not sent with this document: it is for another target language.";
            else if (fit == BankLanguageFiles.Fit.TargetUnknown)
                sent = "Sent with work into its language; this document's target language is not known.";
            else
                sent = "Sent with work into this document's target language, after the general file, and wins where they disagree.";

            if (string.IsNullOrWhiteSpace(content) || ProjectInstructions.IsSkeletonOnly(content))
                return "Nothing is sent yet: the file is empty, or still as Create made it. Write the instructions under the heading and save.";
            else if (content.Trim().Length > ProjectInstructions.MaxChars)
                sent += " It is " + content.Trim().Length.ToString("N0") + " characters long; only the first "
                     + ProjectInstructions.MaxChars.ToString("N0") + " are sent, and the AI is told the rest was cut.";
            return sent;
        }

        private void Create()
        {
            var made = BankFileStore.SaveFile(_path, ProjectInstructions.Skeleton(_projectName), BankFileStore.NewFile);
            if (!made.Ok && !made.Conflict)
            {
                MessageBox.Show(this, "Could not create the file:\n\n" + made.Error, "Project instructions",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // Created now, or by someone else a moment ago: either way, show it.
            var keep = _cmbFile.SelectedIndex;
            FillFiles();
            if (keep >= 0 && keep < _cmbFile.Items.Count) _cmbFile.SelectedIndex = keep;
            _shown = _cmbFile.SelectedItem as FileChoice;
            ShowFile(_path);
            _txt.Focus();
        }

        private void Save()
        {
            if (_version == null) return;
            var saved = BankFileStore.SaveFile(_path, _txt.Text, _version);

            if (saved.Conflict)
            {
                var answer = MessageBox.Show(this,
                    "This file was changed outside Supervertaler while you had it open "
                    + "(by an editor, or by your project management tools).\n\n"
                    + "Saving now replaces their version with the text in this window.\n\n"
                    + "Choose No to go back: your text stays here, so you can copy it and compare first.\n\n"
                    + "Save anyway?",
                    "File changed on disk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
                saved = BankFileStore.SaveFile(_path, _txt.Text, saved.Version ?? BankFileStore.NewFile);
            }

            if (!saved.Ok)
            {
                MessageBox.Show(this, "Could not save the file:\n\n" + saved.Error, "Project instructions",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _version = saved.Version;
            _loadedText = _txt.Text;
            _lblStatus.Text = "Saved. The next AI task in this project uses it. " + StatusFor(_path, _txt.Text);
        }

        private void OpenFolder()
        {
            if (!Directory.Exists(_folder))
            {
                MessageBox.Show(this, "The project folder is not there:\n\n" + _folder, "Project instructions",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _folder + "\"") { UseShellExecute = true });
        }

        /// <summary>Nothing unforeseen escapes a click handler into Studio.</summary>
        private void Guarded(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Project instructions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
