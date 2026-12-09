using System;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Dialog for adding a terminology entry or a background note to SuperMemory.
    /// Captures a source term, a target term, optional notes, the bank to write
    /// to, and optionally appends the entry to the active translation prompt.
    ///
    /// Two save modes:
    ///   • Terminology row (default): appends a row to the bank's
    ///     terminology.md, which IS read into prompts. Takes effect at once.
    ///   • Background reference: writes a note to the bank's reference/ folder,
    ///     which is deliberately NOT read into prompts - it is the audit trail.
    ///     For knowledge too fuzzy to be a term pair yet ("fiche can mean either
    ///     sheet or plug depending on context").
    ///
    /// The labels used to name 02_TERMINOLOGY and 00_INBOX, which the bank
    /// redesign replaced with terminology.md and reference/, and the second mode
    /// advertised "AI processing" by a Process Inbox command that does not exist
    /// in this plugin. Saying where something goes is the whole job of this
    /// dialog, so naming the wrong place was the one error it could not afford.
    /// </summary>
    internal class SuperMemoryQuickAddDialog : Form
    {
        private TextBox _txtTerm;
        private TextBox _txtCorrection;
        private TextBox _txtNotes;
        private CheckBox _chkAppendToPrompt;
        private CheckBox _chkRawNote;
        private ComboBox _cmbBank;
        private Label _lblDestination;

        /// <summary>Display suffix marking the bank that is currently active, so
        /// the preselected entry is recognisable as "where things normally go"
        /// rather than just the first name in a list.</summary>
        private const string ActiveSuffix = "  (active)";

        /// <summary>Display suffix on <c>_shared</c>. Every other name in the list
        /// is one client; this one is loaded alongside whichever bank is active,
        /// so it needs to say so at the point of choosing rather than only after
        /// the fact. Kept to three words — a warning long enough to need reading
        /// is one that gets skipped.</summary>
        private const string SharedSuffix = "  (applies to all banks)";

        /// <summary>The source-language term.</summary>
        public string Term => _txtTerm?.Text?.Trim() ?? "";

        /// <summary>The target-language term or translation.</summary>
        public string Correction => _txtCorrection?.Text?.Trim() ?? "";

        /// <summary>Optional notes / context.</summary>
        public string Notes => _txtNotes?.Text?.Trim() ?? "";

        /// <summary>Whether to also append the entry to the active translation prompt.</summary>
        public bool AppendToPrompt => _chkAppendToPrompt != null && _chkAppendToPrompt.Enabled && _chkAppendToPrompt.Checked;

        /// <summary>
        /// When true, write a note into the bank's reference/ folder instead of
        /// appending a row to its terminology.md. Nothing reads reference/ into
        /// a prompt — it is the audit trail — so this is for knowledge that is
        /// worth keeping but not yet expressible as a term pair.
        /// </summary>
        public bool SaveAsRawNote => _chkRawNote?.Checked ?? false;

        /// <summary>
        /// The memory bank to write to: the active one by default, any other
        /// bank, or <c>_shared</c> for something true of the translator's work
        /// rather than of one client.
        ///
        /// <para>Before this existed the destination was resolved silently from
        /// the active bank and only named in the confirmation, i.e. after the
        /// write. A term filed into the wrong client's terminology is exactly the
        /// kind of mistake that stays invisible until it reaches a delivery.</para>
        /// </summary>
        public string SelectedBank => BankOf(_cmbBank?.SelectedItem);

        /// <summary>The open project, as Studio names it; null when none is known.</summary>
        private readonly string _projectName;

        /// <summary>
        /// The project file the row goes into (<c>projects/&lt;project&gt;.md</c>)
        /// when the chosen bank is approved (<c>approved: true</c> in its brief.md):
        /// Supervertaler then never writes to the bank's own files. Null for any
        /// other bank, which takes the row in its terminology.md as before.
        /// </summary>
        public string ProjectFile =>
            SelectedBankIsApproved ? MemoryBanks.ProjectFilePath(_projectName) : null;

        /// <summary>The chosen bank is marked approved. Read from its brief.md each
        /// time the choice changes, never kept: a colleague may mark it meanwhile.</summary>
        public bool SelectedBankIsApproved
        {
            get
            {
                var bank = SelectedBank;
                if (string.IsNullOrEmpty(bank) || MemoryBanks.IsSharedName(bank)) return false;
                try { return MemoryBanks.IsApproved(Settings.UserDataPath.GetMemoryBankDir(bank)); }
                catch { return false; }
            }
        }

        /// <summary>The bank name behind a list entry made by <see cref="FillBankList"/>.</summary>
        internal static string BankOf(object item)
        {
            var text = item as string;
            if (string.IsNullOrEmpty(text)) return null;

            // Strip any display annotation. Splitting on the double space is
            // safe rather than clever: UserDataPath.SanitizeBankName allows
            // only [a-z0-9-_], so a real bank name can contain neither a
            // space nor a bracket, and any "  (" is therefore ours.
            var marker = text.IndexOf("  (", StringComparison.Ordinal);
            if (marker > 0) text = text.Substring(0, marker);
            return text.Trim();
        }

        /// <summary>
        /// Creates the Quick Add dialog.
        /// </summary>
        /// <param name="defaultTerm">Pre-filled source term (from selection).</param>
        /// <param name="defaultCorrection">Pre-filled correction (from target selection).</param>
        /// <param name="activePromptName">Display name of the active prompt (shown below checkbox).</param>
        /// <param name="targetLanguage">Display name of the target language (e.g. "English (GB)").</param>
        /// <param name="sourceLanguage">Display name of the source language (e.g. "Dutch (BE)").</param>
        /// <param name="activeBankName">The bank to preselect — normally the active one.</param>
        /// <param name="promptNotWritable">Why the active prompt may not be
        /// appended to (a prompt that ships with Supervertaler), shown under the
        /// greyed-out checkbox; null when it may.</param>
        public SuperMemoryQuickAddDialog(string defaultTerm = "", string defaultCorrection = "",
            string activePromptName = null, string targetLanguage = null, string sourceLanguage = null,
            string activeBankName = null, string promptNotWritable = null, string projectName = null)
        {
            _projectName = projectName;
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            // Scaled to the screen DPI by DialogScale.Apply at the end of the
            // constructor: AutoScaleMode.Dpi, which this set before, scaled nothing.
            AutoScaleMode = AutoScaleMode.None;
            Text = "Quick Add to memory bank";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(460, 470);
            BackColor = Color.White;

            var y = 14;

            // ── Destination bank ─────────────────────────────────────
            // First, not last: everything below is "what to save", and this is
            // "where it goes". It used to be neither shown nor choosable.
            Controls.Add(new Label
            {
                Text = "Save to memory bank:",
                Location = new Point(16, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(80, 80, 80)
            });
            y += 20;

            _cmbBank = new ComboBox
            {
                Location = new Point(16, y),
                Width = ClientSize.Width - 32,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9f)
            };
            PopulateBanks(activeBankName);
            _cmbBank.SelectedIndexChanged += (s, e) => UpdateDestinationLabel();
            ComboFilter.Attach(_cmbBank, "Type to filter memory banks");
            Controls.Add(_cmbBank);
            y += 26;

            _lblDestination = new Label
            {
                Location = new Point(18, y),
                AutoSize = false,
                Width = ClientSize.Width - 36,
                Height = 20,   // 16 cut the italic line's descenders off
                ForeColor = Color.FromArgb(0, 90, 158),
                Font = new Font("Segoe UI", 8.25f, FontStyle.Italic)
            };
            Controls.Add(_lblDestination);
            y += 24;

            // ── Source term ──────────────────────────────────────────
            var sourceLabel = string.IsNullOrEmpty(sourceLanguage)
                ? "Source term:"
                : $"Source term ({sourceLanguage}):";
            Controls.Add(new Label
            {
                Text = sourceLabel,
                Location = new Point(16, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(80, 80, 80)
            });
            y += 20;

            _txtTerm = new TextBox
            {
                Location = new Point(16, y),
                Width = ClientSize.Width - 32,
                Text = defaultTerm ?? "",
                BackColor = Color.FromArgb(250, 250, 250),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            Controls.Add(_txtTerm);
            y += 30;

            // ── Target term ─────────────────────────────────────────
            var targetLabel = string.IsNullOrEmpty(targetLanguage)
                ? "Target term:"
                : $"Target term ({targetLanguage}):";
            Controls.Add(new Label
            {
                Text = targetLabel,
                Location = new Point(16, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(80, 80, 80)
            });
            y += 20;

            _txtCorrection = new TextBox
            {
                Location = new Point(16, y),
                Width = ClientSize.Width - 32,
                Text = defaultCorrection ?? "",
                BackColor = Color.FromArgb(250, 250, 250),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            Controls.Add(_txtCorrection);
            y += 30;

            // ── Notes (optional) ─────────────────────────────────────
            Controls.Add(new Label
            {
                Text = "Notes (optional \u2013 context, alternatives, client preferences):",
                Location = new Point(16, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(80, 80, 80)
            });
            y += 20;

            _txtNotes = new TextBox
            {
                Location = new Point(16, y),
                Width = ClientSize.Width - 32,
                Height = 60,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(250, 250, 250)
            };
            Controls.Add(_txtNotes);
            y += 68;

            // ── Background-reference toggle ──────────────────────────
            _chkRawNote = new CheckBox
            {
                Text = "Save as background reference instead",
                Location = new Point(14, y),
                AutoSize = true,
                Checked = false,
                ForeColor = Color.FromArgb(60, 60, 60)
            };
            _chkRawNote.CheckedChanged += (s, e) => UpdateDestinationLabel();
            Controls.Add(_chkRawNote);

            // States what each mode DOES, since the difference that matters is
            // whether the AI ever sees it. The old hint named two folders that no
            // longer exist and promised a Process Inbox command that does not.
            var rawNoteHint = new Label
            {
                // Names no file: the line under the bank list does, and it is
                // terminology.md or, in an approved bank, the project's own file.
                Text = "Unchecked: a row in the file named above – the AI reads it, straight away.  "
                     + "Checked: a note in reference/, kept for you but never read into a prompt.",
                Location = new Point(32, y + 20),
                AutoSize = false,
                Width = ClientSize.Width - 48,
                Height = 30,
                ForeColor = Color.FromArgb(140, 140, 140),
                Font = new Font("Segoe UI", 7.5f)
            };
            Controls.Add(rawNoteHint);
            y += 54;

            // ── Append to prompt checkbox ────────────────────────────
            _chkAppendToPrompt = new CheckBox
            {
                Text = "Also append to active translation prompt",
                Location = new Point(14, y),
                AutoSize = true,
                // Off every time: appending changes the prompt for every job that
                // uses it, so it is a choice made each time, not a default (211).
                Checked = false,
                ForeColor = Color.FromArgb(60, 60, 60)
            };
            Controls.Add(_chkAppendToPrompt);
            y += 22;

            // Show active prompt name (or warning if none)
            if (!string.IsNullOrEmpty(activePromptName))
            {
                Controls.Add(new Label
                {
                    Text = "\u2192 " + activePromptName,
                    Location = new Point(32, y),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(0, 90, 158), // Supervertaler blue
                    Font = new Font("Segoe UI", 8.25f, FontStyle.Italic)
                });
                if (!string.IsNullOrEmpty(promptNotWritable))
                {
                    _chkAppendToPrompt.Enabled = false;
                    y += 20;
                    Controls.Add(new Label
                    {
                        Text = promptNotWritable,
                        Location = new Point(32, y),
                        AutoSize = true,
                        MaximumSize = new Size(ClientSize.Width - 48, 0),
                        ForeColor = Color.FromArgb(140, 140, 140),
                        Font = new Font("Segoe UI", 7.5f)
                    });
                    y += 10;
                }
            }
            else
            {
                Controls.Add(new Label
                {
                    Text = "\u26A0 No active prompt set for this project",
                    Location = new Point(32, y),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(180, 120, 0),
                    Font = new Font("Segoe UI", 8.25f, FontStyle.Italic)
                });
                _chkAppendToPrompt.Checked = false;
                _chkAppendToPrompt.Enabled = false;
            }
            y += 22;

            // ── Separator ────────────────────────────────────────────
            Controls.Add(new Label
            {
                Location = new Point(16, y),
                Width = ClientSize.Width - 32,
                Height = 1,
                BorderStyle = BorderStyle.Fixed3D
            });
            y += 10;

            // ── Buttons ──────────────────────────────────────────────
            var btnOk = new Button
            {
                Text = "Add",
                DialogResult = DialogResult.OK,
                Location = new Point(ClientSize.Width - 170, y),
                Width = 75,
                FlatStyle = FlatStyle.System
            };
            Controls.Add(btnOk);
            AcceptButton = btnOk;
            FormClosing += (s, e) =>
            {
                if (DialogResult != DialogResult.OK) return;
                if (!string.IsNullOrEmpty(SelectedBank))
                {
                    var refusal = ApprovedRefusal();
                    if (refusal == null) return;
                    e.Cancel = true;
                    MessageBox.Show(this, refusal, "Supervertaler – SuperMemory", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                e.Cancel = true;
                MessageBox.Show(this,
                    "Choose the memory bank to save to. No project bank is chosen, so none is picked for you.",
                    "Supervertaler – SuperMemory", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _cmbBank.Focus();
            };

            var btnCancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new Point(ClientSize.Width - 88, y),
                Width = 75,
                FlatStyle = FlatStyle.System
            };
            Controls.Add(btnCancel);
            CancelButton = btnCancel;

            // Focus the target field if source is pre-filled, otherwise the source field
            Load += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_txtTerm.Text) && string.IsNullOrEmpty(_txtCorrection.Text))
                    _txtCorrection.Focus();
                else
                    _txtTerm.Focus();
            };

            UpdateDestinationLabel();
            Supervertaler.Trados.Core.DialogScale.Apply(this);
        }

        /// <summary>
        /// Fills the bank list: the active bank first and preselected, then every
        /// other bank, then <c>_shared</c> last.
        ///
        /// <para><c>_shared</c> is placed at the end and labelled rather than
        /// hidden. It is loaded alongside whichever bank is active, so a rule put
        /// there applies to every job — powerful when meant and wrong when not,
        /// which is an argument for making it visible and deliberate, not for
        /// leaving it reachable only by editing files by hand.</para>
        /// </summary>
        private void PopulateBanks(string activeBankName) => FillBankList(_cmbBank, activeBankName);

        /// <summary>The bank list as <see cref="PopulateBanks"/> describes it, for
        /// any dialog that writes to a bank: Add segments to SuperMemory too.</summary>
        internal static void FillBankList(ComboBox combo, string activeBankName)
        {
            var shared = MemoryBankReader.SharedBankName;

            // _shared as the active bank is listed once, as itself with its
            // "(applies to all banks)" label, and preselected. It used to lead as
            // "_shared (active)" and appear again at the end, and the active
            // label hid the one that says what writing there means.
            var sharedIsActive = string.Equals(activeBankName, shared, StringComparison.OrdinalIgnoreCase);
            if (sharedIsActive) activeBankName = null;

            var banks = Settings.UserDataPath.ListMemoryBanks() ?? new System.Collections.Generic.List<string>();
            var others = new System.Collections.Generic.List<string>();
            foreach (var b in banks)
            {
                if (string.IsNullOrWhiteSpace(b)) continue;
                if (string.Equals(b, shared, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(activeBankName) &&
                    string.Equals(b, activeBankName, StringComparison.OrdinalIgnoreCase)) continue;
                others.Add(b);
            }

            // The active bank leads even if the folder does not exist yet — the
            // write path creates it, and omitting it would silently retarget the
            // entry somewhere else.
            if (!string.IsNullOrWhiteSpace(activeBankName))
                combo.Items.Add(activeBankName + ActiveSuffix);

            foreach (var b in others)
                combo.Items.Add(b);

            combo.Items.Add(shared + SharedSuffix);

            // No project bank chosen (null, see UserDataPath.BankToWriteTo):
            // nothing is preselected. The first entry would be another client's
            // bank or _shared, picked for the person without a word; until 211 it
            // was a 'default' bank the write then created.
            if (sharedIsActive)
                combo.SelectedIndex = combo.Items.Count - 1;
            else if (combo.Items.Count > 0 && !string.IsNullOrWhiteSpace(activeBankName))
                combo.SelectedIndex = 0;
            else
                combo.SelectedIndex = -1;
        }

        /// <summary>
        /// Names the exact file the entry will land in, before the user commits.
        /// The confirmation used to be the first and only place this appeared.
        /// </summary>
        /// <summary>The destination line for _shared: it goes with every job.</summary>
        internal static string SharedDestinationText(string target) =>
            "⚠ " + target + " in _shared: sent with every job, for every client";

        /// <summary>
        /// Why an approved bank cannot take this entry, or null when it can: a
        /// background note would go into the bank itself, and without a project
        /// there is no project file to go to.
        /// </summary>
        private string ApprovedRefusal()
        {
            if (!SelectedBankIsApproved) return null;
            if (SaveAsRawNote)
                return "Memory bank \"" + SelectedBank + "\" is marked approved, so Supervertaler does not write to it, "
                    + "background notes included. Untick \"Save as background reference instead\" to add the term "
                    + "to this project's own file, or choose another bank.";
            if (ProjectFile == null)
                return "Memory bank \"" + SelectedBank + "\" is marked approved, so terms go into the project's own file "
                    + "in it – but no Trados project is open. Open a document of the project first.";
            return null;
        }

        private void UpdateDestinationLabel()
        {
            if (_lblDestination == null) return;

            var bank = SelectedBank;
            if (string.IsNullOrEmpty(bank))
            {
                _lblDestination.Text = "";
                return;
            }

            if (SelectedBankIsApproved)
            {
                // The bank holds approved rules only: the row goes into this
                // project's file in it, which no other project reads.
                var file = ProjectFile;
                _lblDestination.Text = SaveAsRawNote || file == null
                    ? "⚠ " + bank + " is approved: Supervertaler does not write to it"
                    : "→ " + file + "  in  " + bank + "  (this project only)";
                _lblDestination.ForeColor = SaveAsRawNote || file == null
                    ? Color.FromArgb(180, 120, 0)
                    : Color.FromArgb(0, 90, 158);
                return;
            }

            var target = SaveAsRawNote
                ? MemoryBankReader.ReferenceFolder + "/"
                : MemoryBankReader.TerminologyFile;

            var isShared = string.Equals(bank, MemoryBankReader.SharedBankName,
                StringComparison.OrdinalIgnoreCase);

            // For _shared the line says what that means, as Add segments does:
            // the colour alone went unnoticed (1 Dec 2026, a client term about to
            // go into _shared). One line, so it fits the label; the test measures it.
            _lblDestination.Text = isShared
                ? SharedDestinationText(target)
                : "→ " + target + "  in  " + bank;

            _lblDestination.ForeColor = isShared
                ? Color.FromArgb(180, 120, 0)   // applies to every job, not just this client
                : Color.FromArgb(0, 90, 158);
        }
    }
}
