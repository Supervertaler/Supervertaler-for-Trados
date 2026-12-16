using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// memoQ-style term entry editor with source/target fields and synonym lists.
    /// Supports add and edit modes. Synonyms can be added, removed, reordered,
    /// and toggled as forbidden. The top item in each list is the primary term.
    /// </summary>
    public class TermEntryEditorDialog : Form
    {
        private readonly string _dbPath;
        private TermbaseInfo _termbase;
        private long _termId;
        private bool _isInverted; // true when project direction is opposite to termbase direction

        /// <summary>
        /// One control's place within its language column, captured from the
        /// design layout so a resize can reproduce it. See ClaimColumns().
        /// </summary>
        private sealed class ColumnBound
        {
            public Control Ctl;
            public bool RightColumn;
            public int Inset;         // gap from the column's left edge
            public int TrailingGap;   // gap to the column's right edge
            public bool Stretch;      // was anchored Left|Right within the column
        }

        private readonly System.Collections.Generic.List<ColumnBound> _columnBounds
            = new System.Collections.Generic.List<ColumnBound>();

        // Language labels above the term/synonym fields. Held rather than
        // discarded because the multi-entry dialog can switch to a termbase whose
        // direction differs from the one the UI was built for, and labels that
        // keep describing the PREVIOUS termbase are worse than no labels: they
        // invite the user to "correct" a perfectly good entry by swapping it.
        private Label _lblSourceLang;
        private Label _lblTargetLang;
        private Label _lblSourceSyn;
        private Label _lblTargetSyn;

        // Main fields
        private TextBox _txtSource;
        private TextBox _txtTarget;
        // The ⇄ button in the gutter between the head-term fields. It is
        // wider than the gap a column leaves at its edge, so the column pass
        // would skip it; LayoutColumns centres it in the gutter instead.
        private Button _btnReverse;
        private TextBox _txtSourceAbbr;
        private TextBox _txtTargetAbbr;
        private TextBox _txtDefinition;
        private TextBox _txtDomain;
        private TextBox _txtNotes;
        private TextBox _txtUrl;
        private TextBox _txtClient;
        private TextBox _txtProject;
        private const int CollapsedHeight = 60;
        private const int ExpandedHeight = 120;
        private bool _definitionExpanded;
        private bool _notesExpanded;
        private CheckBox _chkNonTranslatable;
        private CheckBox _chkForbidden;

        // Synonym lists
        private ListBox _lstSourceSynonyms;
        private ListBox _lstTargetSynonyms;
        private TextBox _txtNewSourceSyn;
        private TextBox _txtNewTargetSyn;

        // Internal synonym data (parallel to ListBox items)
        private List<SynonymEntry> _sourceSyns = new List<SynonymEntry>();
        private List<SynonymEntry> _targetSyns = new List<SynonymEntry>();

        // Layout
        private Panel _contentPanel;
        private ToolTip _toolTip;

        // Multi-entry support (for editing entries from multiple termbases)
        private readonly List<EntryData> _allEntryData = new List<EntryData>();
        private int _activeEntryIndex;
        private ComboBox _cboTermbase;

        private class EntryData
        {
            public TermEntry Entry;
            public TermbaseInfo Termbase;
            public string Source, Target, Definition, Domain, Notes, Url, Client, Project;
            public string SourceAbbr, TargetAbbr;
            public bool IsNonTranslatable;
            public bool IsForbidden;
            public bool IsInverted;
            public List<SynonymEntry> SourceSyns = new List<SynonymEntry>();
            public List<SynonymEntry> TargetSyns = new List<SynonymEntry>();
            public bool SynonymsLoaded;
            /// <summary>The entry as first shown (see <see cref="Signature"/>);
            /// null until it has been shown, which means it cannot have been edited.</summary>
            public string LoadedState;
        }

        /// <summary>Edit mode, single entry: the entry as first shown.</summary>
        private string _loadedState;

        private readonly List<long> _savedTermIds = new List<long>();

        /// <summary>
        /// Edit mode: the ids of the existing terms this dialog actually wrote.
        /// Empty after a Save that changed nothing, which writes nothing. Can be
        /// non-empty after Cancel too, when a multi-entry Save wrote some entries
        /// and then failed on another - the caller should refresh these whatever
        /// the dialog result.
        /// </summary>
        public IReadOnlyList<long> SavedTermIds => _savedTermIds;

        // Output properties
        public string SourceTerm => _txtSource.Text.Trim();
        public string TargetTerm => _txtTarget.Text.Trim();
        public string SourceAbbreviation => _txtSourceAbbr.Text.Trim();
        public string TargetAbbreviation => _txtTargetAbbr.Text.Trim();
        public string Definition => _txtDefinition.Text.Trim();
        public string Domain => _txtDomain.Text.Trim();
        public string Notes => _txtNotes.Text.Trim();
        public string Url => _txtUrl.Text.Trim();
        public string Client => _txtClient.Text.Trim();
        public string Project => _txtProject.Text.Trim();
        public bool IsNonTranslatable => _chkNonTranslatable.Checked;
        public bool IsForbidden => _chkForbidden.Checked;
        public long TermId => _termId;
        public bool IsEditMode => _termId > 0;
        public List<SynonymEntry> SourceSynonymsList => _sourceSyns;
        public List<SynonymEntry> TargetSynonymsList => _targetSyns;

        /// <summary>
        /// In add mode: the freshly inserted term as a project-direction
        /// TermEntry (mirroring what TermbaseReader.LoadAllTerms would produce
        /// for the new row), so the caller can refresh TermLens incrementally
        /// via NotifyTermInserted instead of a full database reload. Null in
        /// edit mode or when nothing was saved.
        /// </summary>
        public TermEntry SavedEntry { get; private set; }

        /// <summary>
        /// Add mode only: true when the project direction is inverted relative
        /// to the termbase (the ctor pre-swapped the seed text, so the left
        /// column holds termbase-source text). Used to swap SavedEntry back
        /// into project direction.
        /// </summary>
        private bool _addModeInverted;

        /// <summary>
        /// Edit mode – opens an existing term with its synonyms.
        /// </summary>
        /// <remarks>
        /// Fields are always shown in termbase-declared direction (source on the left,
        /// target on the right). The entry is re-fetched from the database by ID so
        /// the values displayed are guaranteed to be in termbase direction even when
        /// the caller passes a TermEntry that has been swapped to project direction
        /// by TermbaseReader's load-time inversion handling for inverted-direction
        /// termbases. Reading the values straight from the in-memory matcher entry
        /// was the root cause of edits silently writing into the wrong DB columns.
        /// The <paramref name="projectSourceLang"/> parameter is retained for source
        /// compatibility but is no longer consulted – the database row is the single
        /// source of truth for direction.
        /// </remarks>
        public TermEntryEditorDialog(TermEntry entry, string dbPath, TermbaseInfo termbase,
            string projectSourceLang = null)
        {
            _dbPath = dbPath;
            _termbase = termbase;
            _termId = entry?.Id ?? -1;
            _isInverted = false;

            var loadEntry = ReloadEntryInTermbaseDirection(entry, dbPath, _termId);

            BuildUI(termbase);
            PopulateFromEntry(loadEntry);
            LoadSynonymsFromDb();
            _loadedState = Signature(SnapshotCurrent());
        }

        /// <summary>
        /// Add mode – creates a new term entry. Pre-fills are passed in PROJECT
        /// direction (e.g. <paramref name="sourceTerm"/> contains the project source
        /// word, <paramref name="targetTerm"/> contains the project target word).
        /// The dialog displays labels and saves to the DB in TERMBASE direction, so
        /// when the termbase's declared direction is the inverse of the project's
        /// the pre-fills are swapped here so they land in the correctly-labelled
        /// fields and are written to the correct DB columns on save.
        /// </summary>
        public TermEntryEditorDialog(string sourceTerm, string targetTerm,
            string dbPath, TermbaseInfo termbase, string projectSourceLang = null,
            string sourceAbbreviation = null, string targetAbbreviation = null)
        {
            _dbPath = dbPath;
            _termbase = termbase;
            _termId = -1;
            _isInverted = false;
            _addModeInverted = IsProjectDirectionInverted(termbase, projectSourceLang);

            if (_addModeInverted)
            {
                var tmp = sourceTerm;
                sourceTerm = targetTerm;
                targetTerm = tmp;

                // The abbreviations belong to their terms and must travel with
                // them – swapping the terms alone would file SFDR against the
                // wrong language on an inverted termbase.
                var tmpAbbr = sourceAbbreviation;
                sourceAbbreviation = targetAbbreviation;
                targetAbbreviation = tmpAbbr;
            }

            BuildUI(termbase);
            _txtSource.Text = sourceTerm ?? "";
            _txtTarget.Text = targetTerm ?? "";

            // Source first, then target: the source abbreviation's TextChanged
            // handler mirrors into the target field while "non-translatable" is
            // ticked, so the explicit target assignment must come last to win.
            _txtSourceAbbr.Text = sourceAbbreviation ?? "";
            _txtTargetAbbr.Text = targetAbbreviation ?? "";
        }

        /// <summary>
        /// Multi-entry edit mode – opens with a termbase switcher for entries from
        /// multiple termbases. Each entry is re-fetched from the database by ID so
        /// values are in termbase direction (see Edit ctor for rationale).
        /// </summary>
        public TermEntryEditorDialog(List<KeyValuePair<TermEntry, TermbaseInfo>> entries, string dbPath,
            string projectSourceLang = null)
        {
            _dbPath = dbPath;

            foreach (var kv in entries)
            {
                var entry = ReloadEntryInTermbaseDirection(kv.Key, dbPath, kv.Key?.Id ?? -1);
                _allEntryData.Add(new EntryData
                {
                    Entry = entry,
                    Termbase = kv.Value,
                    Source = entry.SourceTerm ?? "",
                    Target = entry.TargetTerm ?? "",
                    SourceAbbr = entry.SourceAbbreviation ?? "",
                    TargetAbbr = entry.TargetAbbreviation ?? "",
                    Definition = entry.Definition ?? "",
                    Domain = entry.Domain ?? "",
                    Notes = entry.Notes ?? "",
                    Url = entry.Url ?? "",
                    Client = entry.Client ?? "",
                    Project = entry.Project ?? "",
                    IsNonTranslatable = entry.IsNonTranslatable,
                    IsForbidden = entry.Forbidden,
                    IsInverted = false
                });
            }

            _activeEntryIndex = 0;
            var primary = _allEntryData[0];
            _termbase = primary.Termbase;
            _termId = primary.Entry.Id;
            _isInverted = false;

            BuildUI(primary.Termbase);
            PopulateFromEntry(primary.Entry);
            LoadSynonymsFromDb();

            // Store loaded synonyms back into the entry data
            primary.SourceSyns = new List<SynonymEntry>(_sourceSyns);
            primary.TargetSyns = new List<SynonymEntry>(_targetSyns);
            primary.SynonymsLoaded = true;
            CaptureCurrentState();
            primary.LoadedState = Signature(primary);
        }

        /// <summary>
        /// Re-reads an entry from the database by ID so the dialog operates on
        /// termbase-direction values (source_term column → left field, target_term
        /// column → right field). Falls back to the supplied <paramref name="entry"/>
        /// if the database read fails or no usable ID is available.
        /// </summary>
        private static TermEntry ReloadEntryInTermbaseDirection(TermEntry entry, string dbPath, long termId)
        {
            if (termId <= 0 || string.IsNullOrEmpty(dbPath)) return entry;
            try
            {
                var dbEntry = TermbaseReader.GetTermById(dbPath, termId);
                return dbEntry ?? entry;
            }
            catch
            {
                return entry;
            }
        }

        /// <summary>
        /// Returns true when the termbase's declared source language is the inverse
        /// of the project's source language (e.g. project NL→EN, termbase EN→NL).
        /// Mirrors the comparison in TermbaseReader so add-mode pre-fills line up
        /// with the dialog's termbase-direction labels and DB columns.
        /// </summary>
        private static bool IsProjectDirectionInverted(TermbaseInfo termbase, string projectSourceLang)
        {
            if (termbase == null) return false;
            // Only true Inverted (project source matches termbase target) counts –
            // pre-v4.19.56 this returned true for any termbase whose source
            // language wasn't the project source, so editor pre-fills for
            // unrelated termbases would land in swapped columns.
            var direction = LanguageUtils.CompareTermbaseDirection(
                projectSourceLang, termbase.SourceLang, termbase.TargetLang);
            return direction == LanguageUtils.TermbaseDirection.Inverted;
        }

        private void BuildUI(TermbaseInfo termbase)
        {
            // Built at 96-DPI pixel positions and scaled to the screen by
            // DialogScale.Apply at the end of BuildUI. AutoScaleMode.Dpi, which
            // this set before, scaled nothing: at 250% the fonts grew and the
            // positions did not, so labels sat under the fields and the bottom
            // check boxes fell off the dialog (seen 2 Dec 2026).
            AutoScaleMode = AutoScaleMode.None;
            // In BuildUI rather than a constructor: the dialog has three ctors
            // (edit / add / multi-entry) and only the edit one used to set the
            // icon, so Add mode showed the generic WinForms icon.
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            Text = IsEditMode ? $"Edit term entry (ID {_termId})" : "Add term entry";
            if (termbase != null)
                Text += $" \u2013 {termbase.Name}";

            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            HelpButton = true;
            HelpButtonClicked += OnHelpButtonClicked;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(580, 770);
            MinimumSize = new Size(500, 644);
            var formBg = Color.FromArgb(243, 243, 243);
            BackColor = formBg;

            var labelColor = Color.FromArgb(80, 80, 80);
            var inputBg = Color.White;

            _toolTip = new ToolTip { InitialDelay = 400, ShowAlways = true };

            // ── Bottom bar (Dock=Bottom) ────────────────────────────────
            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                Width = ClientSize.Width,
                BackColor = formBg
            };
            bottomPanel.Controls.Add(new Label
            {
                Dock = DockStyle.Top,
                Height = 1,
                BorderStyle = BorderStyle.Fixed3D
            });

            if (IsEditMode)
            {
                var btnDelete = new Button
                {
                    Text = "Delete",
                    Width = 75,
                    FlatStyle = FlatStyle.System,
                    ForeColor = Color.FromArgb(180, 60, 60),
                    Location = new Point(16, 14)
                };
                btnDelete.Click += OnDeleteClick;
                bottomPanel.Controls.Add(btnDelete);
            }

            var btnCancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Width = 75,
                FlatStyle = FlatStyle.System,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(bottomPanel.Width - 75 - 16, 14)
            };
            bottomPanel.Controls.Add(btnCancel);

            var btnSave = new Button
            {
                Text = IsEditMode ? "Save" : "Add",
                DialogResult = DialogResult.None,
                Width = 75,
                FlatStyle = FlatStyle.System,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(btnCancel.Left - 75 - 8, 14)
            };
            btnSave.Click += OnSaveClick;
            bottomPanel.Controls.Add(btnSave);

            AcceptButton = btnSave;
            CancelButton = btnCancel;

            // ── Content panel (Dock=Fill, hosts all controls above bottom bar) ──
            // Set explicit Size so anchored children get correct distances before docking.
            _contentPanel = new Panel
            {
                BackColor = formBg,
                Size = new Size(ClientSize.Width, ClientSize.Height - 48)
            };

            int colWidth = (_contentPanel.Width - 48) / 2;
            int leftX = 16;
            int rightX = leftX + colWidth + 16;
            int y = 14;

            // === Termbase selector (multi-entry mode only) ===
            if (_allEntryData.Count > 1)
            {
                _contentPanel.Controls.Add(MakeLabel("Editing in:", leftX, y, labelColor));
                y += 18;

                _cboTermbase = new ComboBox
                {
                    Location = new Point(leftX, y),
                    Width = _contentPanel.Width - 32,
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };

                foreach (var ed in _allEntryData)
                {
                    var tbName = ed.Termbase?.Name ?? "Unknown";
                    _cboTermbase.Items.Add($"{tbName}: {ed.Source} \u2192 {ed.Target}");
                }
                _cboTermbase.SelectedIndex = 0;
                _cboTermbase.SelectedIndexChanged += OnTermbaseSwitched;
                _contentPanel.Controls.Add(_cboTermbase);
                y += 30;
            }

            // === Source / Target terms (use actual language names when available) ===
            // When the project direction is inverted relative to the termbase, show labels in
            // project order (project source on the left, project target on the right).
            _lblSourceLang = MakeLabel("", leftX, y, labelColor);
            _lblTargetLang = MakeLabel("", rightX, y, labelColor);
            _contentPanel.Controls.Add(_lblSourceLang);
            _contentPanel.Controls.Add(_lblTargetLang);
            y += 18;

            _txtSource = new TextBox
            {
                Location = new Point(leftX, y),
                Width = colWidth,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _contentPanel.Controls.Add(_txtSource);

            // Reverse button: swaps source ↔ target head terms
            var btnReverse = new Button
            {
                Text = "\u21C4",
                Location = new Point(leftX + colWidth + 1, y - 1),
                Size = new Size(14, 24),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8f),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btnReverse.FlatAppearance.BorderSize = 0;
            var reverseTip = new ToolTip();
            reverseTip.SetToolTip(btnReverse, "Swap source and target terms");
            btnReverse.Click += (s, ev) =>
            {
                var tmp = _txtSource.Text;
                _txtSource.Text = _txtTarget.Text;
                _txtTarget.Text = tmp;
            };
            _contentPanel.Controls.Add(btnReverse);
            _btnReverse = btnReverse;

            _txtTarget = new TextBox
            {
                Location = new Point(rightX, y),
                Width = colWidth,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _contentPanel.Controls.Add(_txtTarget);
            y += 30;

            // === Abbreviation fields ===
            _contentPanel.Controls.Add(MakeLabel("Abbreviation:", leftX, y, labelColor));
            _contentPanel.Controls.Add(MakeLabel("Abbreviation:", rightX, y, labelColor));
            y += 18;

            _txtSourceAbbr = new TextBox
            {
                Location = new Point(leftX, y),
                Width = colWidth,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Segoe UI", 9f)
            };
            _contentPanel.Controls.Add(_txtSourceAbbr);

            _txtTargetAbbr = new TextBox
            {
                Location = new Point(rightX, y),
                Width = colWidth,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI", 9f)
            };
            _contentPanel.Controls.Add(_txtTargetAbbr);

            // The two sides genuinely behave differently, so they say different
            // things: every source spelling is indexed and matched, whereas only
            // the first target spelling is ever produced.
            _toolTip.SetToolTip(_txtSourceAbbr,
                "Separate alternative spellings with a pipe: PCPs|PCP's\n" +
                "Every spelling is matched when it appears in the source.");
            _toolTip.SetToolTip(_txtTargetAbbr,
                "Separate alternative spellings with a pipe: PCPs|PCP's\n" +
                "The first spelling is the one inserted into the target.");

            y += 30;

            // Auto-fill target abbreviation when non-translatable
            _txtSourceAbbr.TextChanged += (s, e) =>
            {
                if (_chkNonTranslatable.Checked)
                    _txtTargetAbbr.Text = _txtSourceAbbr.Text;
            };

            // ── Separator between primary terms and synonyms ──
            _contentPanel.Controls.Add(new Label
            {
                AutoSize = false,
                Location = new Point(leftX, y + 2),
                Width = _contentPanel.Width - 32,
                Height = 1,
                BackColor = Color.FromArgb(215, 215, 215),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            });
            y += 14;

            // === Source / Target synonyms (use actual language names when available) ===
            _lblSourceSyn = MakeLabel("", leftX, y, labelColor);
            _lblTargetSyn = MakeLabel("", rightX, y, labelColor);
            _contentPanel.Controls.Add(_lblSourceSyn);
            _contentPanel.Controls.Add(_lblTargetSyn);
            ApplyLanguageLabels(termbase);   // all four exist by now
            y += 18;

            _txtNewSourceSyn = new TextBox
            {
                Location = new Point(leftX, y),
                Width = colWidth - 28,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtNewSourceSyn);

            var btnAddSrc = MakeSmallButton("+", new Point(leftX + colWidth - 24, y), () => AddSourceSynonym());
            btnAddSrc.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolTip.SetToolTip(btnAddSrc, "Add synonym");
            _contentPanel.Controls.Add(btnAddSrc);

            _txtNewTargetSyn = new TextBox
            {
                Location = new Point(rightX, y),
                Width = colWidth - 28,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtNewTargetSyn);

            var btnAddTgt = MakeSmallButton("+", new Point(rightX + colWidth - 24, y), () => AddTargetSynonym());
            btnAddTgt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolTip.SetToolTip(btnAddTgt, "Add synonym");
            _contentPanel.Controls.Add(btnAddTgt);
            y += 26;

            // Source synonym list + buttons
            int listHeight = 120;

            _lstSourceSynonyms = new ListBox
            {
                Location = new Point(leftX, y),
                Width = colWidth - 28,
                Height = listHeight,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _lstSourceSynonyms.MouseDown += OnSynonymListRightClick;
            _lstSourceSynonyms.DoubleClick += (s, ev) => OnSynonymDoubleClick(_lstSourceSynonyms, _sourceSyns);
            _toolTip.SetToolTip(_lstSourceSynonyms, "Double-click to promote to primary term\nRight-click for more options");
            _contentPanel.Controls.Add(_lstSourceSynonyms);

            int btnX = leftX + colWidth - 24;
            var srcUp = MakeSmallButton("\u25B2", new Point(btnX, y), () => MoveSynonymUp(_lstSourceSynonyms, _sourceSyns));
            _toolTip.SetToolTip(srcUp, "Move up");
            _contentPanel.Controls.Add(srcUp);
            var srcDown = MakeSmallButton("\u25BC", new Point(btnX, y + 26), () => MoveSynonymDown(_lstSourceSynonyms, _sourceSyns));
            _toolTip.SetToolTip(srcDown, "Move down");
            _contentPanel.Controls.Add(srcDown);
            var srcRemove = MakeSmallButton("\u2715", new Point(btnX, y + 52), () => RemoveSynonym(_lstSourceSynonyms, _sourceSyns));
            _toolTip.SetToolTip(srcRemove, "Remove synonym");
            _contentPanel.Controls.Add(srcRemove);

            // Target synonym list + buttons
            _lstTargetSynonyms = new ListBox
            {
                Location = new Point(rightX, y),
                Width = colWidth - 28,
                Height = listHeight,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _lstTargetSynonyms.MouseDown += OnSynonymListRightClick;
            _lstTargetSynonyms.DoubleClick += (s, ev) => OnSynonymDoubleClick(_lstTargetSynonyms, _targetSyns);
            _toolTip.SetToolTip(_lstTargetSynonyms, "Double-click to promote to primary term\nRight-click for more options");
            _contentPanel.Controls.Add(_lstTargetSynonyms);

            btnX = rightX + colWidth - 24;
            var tgtUp = MakeSmallButton("\u25B2", new Point(btnX, y), () => MoveSynonymUp(_lstTargetSynonyms, _targetSyns));
            tgtUp.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolTip.SetToolTip(tgtUp, "Move up");
            _contentPanel.Controls.Add(tgtUp);
            var tgtDown = MakeSmallButton("\u25BC", new Point(btnX, y + 26), () => MoveSynonymDown(_lstTargetSynonyms, _targetSyns));
            tgtDown.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolTip.SetToolTip(tgtDown, "Move down");
            _contentPanel.Controls.Add(tgtDown);
            var tgtRemove = MakeSmallButton("\u2715", new Point(btnX, y + 52), () => RemoveSynonym(_lstTargetSynonyms, _targetSyns));
            tgtRemove.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolTip.SetToolTip(tgtRemove, "Remove synonym");
            _contentPanel.Controls.Add(tgtRemove);

            y += listHeight + 8;

            // ── Separator between synonyms and metadata ──
            _contentPanel.Controls.Add(new Label
            {
                AutoSize = false,
                Location = new Point(leftX, y + 2),
                Width = _contentPanel.Width - 32,
                Height = 1,
                BackColor = Color.FromArgb(215, 215, 215),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            });
            y += 14;

            // === Metadata fields ===
            _contentPanel.Controls.Add(MakeLabel("Definition:", leftX, y, labelColor));
            var btnExpandDef = MakeExpandButton(leftX + 75, y, labelColor);
            y += 18;

            _txtDefinition = new TextBox
            {
                Location = new Point(leftX, y),
                Width = _contentPanel.Width - 32,
                Height = CollapsedHeight,
                BackColor = inputBg,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                AcceptsReturn = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtDefinition);
            // Add button AFTER textbox so it's on top (WinForms z-order)
            _contentPanel.Controls.Add(btnExpandDef);
            btnExpandDef.BringToFront();
            btnExpandDef.Click += (s, e) => ToggleExpand(_txtDefinition, btnExpandDef, ref _definitionExpanded);
            y += CollapsedHeight + 8;

            _contentPanel.Controls.Add(MakeLabel("Domain:", leftX, y, labelColor));
            y += 18;

            _txtDomain = new TextBox
            {
                Location = new Point(leftX, y),
                Width = colWidth,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtDomain);
            y += 28;

            _contentPanel.Controls.Add(MakeLabel("Notes:", leftX, y, labelColor));
            var btnExpandNotes = MakeExpandButton(leftX + 48, y, labelColor);
            y += 18;

            _txtNotes = new TextBox
            {
                Location = new Point(leftX, y),
                Width = _contentPanel.Width - 32,
                Height = CollapsedHeight,
                BackColor = inputBg,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                AcceptsReturn = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtNotes);
            // Add button AFTER textbox so it's on top (WinForms z-order)
            _contentPanel.Controls.Add(btnExpandNotes);
            btnExpandNotes.BringToFront();
            btnExpandNotes.Click += (s, e) => ToggleExpand(_txtNotes, btnExpandNotes, ref _notesExpanded);
            y += CollapsedHeight + 8;

            _contentPanel.Controls.Add(MakeLabel("URL (optional):", leftX, y, labelColor));
            y += 18;

            _txtUrl = new TextBox
            {
                Location = new Point(leftX, y),
                Width = _contentPanel.Width - 32,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(_txtUrl);
            y += 28;

            _contentPanel.Controls.Add(MakeLabel("Client (optional):", leftX, y, labelColor));
            y += 18;

            _txtClient = new TextBox
            {
                Location = new Point(leftX, y),
                Width = _contentPanel.Width - 32,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            var clientTip = new ToolTip { AutoPopDelay = 8000 };
            clientTip.SetToolTip(_txtClient,
                "Client code – a short identifier like ACME or GLOBEX.\n" +
                "Used to filter SuperMemory knowledge base context\n" +
                "and link terms to specific clients.");
            _contentPanel.Controls.Add(_txtClient);
            y += 28;

            _contentPanel.Controls.Add(MakeLabel("Project (optional):", leftX, y, labelColor));
            y += 18;

            _txtProject = new TextBox
            {
                Location = new Point(leftX, y),
                Width = _contentPanel.Width - 32,
                BackColor = inputBg,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            var projectTip = new ToolTip { AutoPopDelay = 8000 };
            projectTip.SetToolTip(_txtProject,
                "Project name – free-text identifier for the project this\n" +
                "term came from (e.g. \"PROJ-033 patent\" or job code).\n" +
                "Bookkeeping metadata; not sent to the AI in translation\n" +
                "prompts.");
            _contentPanel.Controls.Add(_txtProject);
            y += 28;

            // Non-translatable checkbox
            _chkNonTranslatable = new CheckBox
            {
                Text = "Non-translatable (keep source text in target)",
                Location = new Point(leftX, y),
                AutoSize = true,
                ForeColor = labelColor
            };
            _chkNonTranslatable.CheckedChanged += (s, e) =>
            {
                if (_chkNonTranslatable.Checked)
                {
                    _txtTarget.Text = _txtSource.Text;
                    _txtTarget.ReadOnly = true;
                    _txtTarget.BackColor = Color.FromArgb(230, 230, 230);
                    _txtTargetAbbr.Text = _txtSourceAbbr.Text;
                    _txtTargetAbbr.ReadOnly = true;
                    _txtTargetAbbr.BackColor = Color.FromArgb(230, 230, 230);
                }
                else
                {
                    _txtTarget.ReadOnly = false;
                    _txtTarget.BackColor = inputBg;
                    _txtTargetAbbr.ReadOnly = false;
                    _txtTargetAbbr.BackColor = inputBg;
                }
            };
            _contentPanel.Controls.Add(_chkNonTranslatable);
            y += 24;

            // Forbidden checkbox
            _chkForbidden = new CheckBox
            {
                Text = "Forbidden term (warn when used in translation)",
                Location = new Point(leftX, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(180, 0, 0)
            };
            _contentPanel.Controls.Add(_chkForbidden);

            _txtSource.TextChanged += (s, e) =>
            {
                if (_chkNonTranslatable.Checked)
                    _txtTarget.Text = _txtSource.Text;
            };

            // Hand the two language columns to ClaimColumns before docking,
            // while every control is still at the position it was built at.
            ClaimColumns(leftX, rightX, colWidth);

            // === Add panels to form (last-added docks first) ===
            _contentPanel.Dock = DockStyle.Fill;
            Controls.Add(_contentPanel);
            Controls.Add(bottomPanel);

            // Everything above is in 96-DPI pixels. Scale it once; the column
            // pass sits out while WinForms moves things, then lays the columns
            // out again in screen pixels.
            _scaling = true;
            try { Supervertaler.Trados.Core.DialogScale.Apply(this); }
            finally { _scaling = false; }
            _scale = Supervertaler.Trados.Core.DialogScale.Factor;
            // Full-width fields keep their right margin by anchoring, but the
            // scaling pass rounds it a few pixels off the columns'; set it once.
            foreach (Control c in _contentPanel.Controls)
            {
                if ((c.Anchor & (AnchorStyles.Left | AnchorStyles.Right)) == (AnchorStyles.Left | AnchorStyles.Right)
                    && !_columnBounds.Exists(b => b.Ctl == c))
                    c.Width = _contentPanel.ClientSize.Width - c.Left - Px(16);
            }
            _contentPanel.AutoScroll = true;
            Supervertaler.Trados.Core.DialogScale.FitToScreen(this);
            LayoutColumns();
        }

        /// <summary>The DPI factor the layout was scaled by (1 until BuildUI ends).
        /// The column insets, margins and expand heights are 96-DPI numbers and
        /// are multiplied by it.</summary>
        private float _scale = 1f;
        private bool _scaling;
        private int Px(int at96) => (int)Math.Round(at96 * _scale);

        /// <summary>
        /// Take over horizontal layout for the controls that live in one of the
        /// two language columns, recording where each sits relative to its
        /// column.
        /// </summary>
        /// <remarks>
        /// Called once, at the end of BuildUI, while every control is still at
        /// its design position. Full-width controls (the termbase switcher, the
        /// separator, definition/notes and so on) are left to ordinary anchoring
        /// - they span both columns and have nothing to stay aligned with.
        /// </remarks>
        private void ClaimColumns(int leftX, int rightX, int colWidth)
        {
            foreach (Control c in _contentPanel.Controls)
            {
                // Spans both columns: not ours.
                if (c.Left <= leftX + 4 && c.Right >= rightX + 4) continue;

                bool right = c.Left >= rightX - 4;
                int colX = right ? rightX : leftX;
                if (!right && c.Right > leftX + colWidth + 4) continue;   // overhangs

                var anchor = c.Anchor;
                bool hasLeft = (anchor & AnchorStyles.Left) != 0;
                bool hasRight = (anchor & AnchorStyles.Right) != 0;

                _columnBounds.Add(new ColumnBound
                {
                    Ctl = c,
                    RightColumn = right,
                    Inset = c.Left - colX,
                    TrailingGap = colX + colWidth - c.Right,
                    // The right column's fields are anchored Right only, but must
                    // stretch like their left-hand twins (anchored Left and Right):
                    // otherwise widening the dialog, or a scroll bar narrowing it,
                    // leaves the two columns different widths.
                    Stretch = (hasLeft && hasRight) || (right && hasRight && c.Left - colX <= 4)
                });

                // Stop WinForms moving it: the column pass owns X and width now.
                // Vertical anchoring is unaffected - nothing here anchors Bottom.
                c.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            }

            _contentPanel.SizeChanged += (s, e) => LayoutColumns();
            LayoutColumns();
        }

        /// <summary>
        /// Split the panel's width evenly between the two language columns and
        /// re-seat every tracked control, honouring the anchor it was built with
        /// but relative to its COLUMN rather than to the form.
        /// </summary>
        private void LayoutColumns()
        {
            if (_contentPanel == null || _columnBounds.Count == 0 || _scaling) return;

            int margin = Px(16);
            int gutter = Px(16);
            int colWidth = (_contentPanel.ClientSize.Width - margin * 2 - gutter) / 2;
            if (colWidth < Px(80)) return;      // too narrow to lay out sensibly
            int leftX = margin;
            int rightX = leftX + colWidth + gutter;

            foreach (var b in _columnBounds)
            {
                int colX = b.RightColumn ? rightX : leftX;
                int inset = Px(b.Inset), trailingGap = Px(b.TrailingGap);
                if (b.Stretch)
                {
                    b.Ctl.Left = colX + inset;
                    int w = colWidth - inset - trailingGap;
                    if (w > 0) b.Ctl.Width = w;
                }
                else if (b.TrailingGap < b.Inset)
                {
                    // Was pinned to the column's right edge (the +, up, down and
                    // remove buttons beside each synonym list).
                    b.Ctl.Left = colX + colWidth - trailingGap - b.Ctl.Width;
                }
                else
                {
                    b.Ctl.Left = colX + inset;
                }
            }

            // The swap button sits in the gutter, which belongs to neither
            // column: centre it there, never wider than the gutter, so at any
            // scaling it covers neither head-term field.
            if (_btnReverse != null)
            {
                if (_btnReverse.Width > gutter) _btnReverse.Width = gutter;
                _btnReverse.Left = leftX + colWidth + (gutter - _btnReverse.Width) / 2;
            }
        }

        // ─── Lifecycle ────────────────────────────────────────────────

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // Set placeholder text AFTER handles are created (accessing .Handle
            // during the constructor breaks the WinForms parent-child handle chain)
            // All four use the drawn placeholder rather than the native cue
            // banner, so they share one grey. Mixing the two mechanisms in one
            // dialog would leave the synonym hints visibly darker than the
            // abbreviation ones.
            SetLightPlaceholder(_txtNewSourceSyn, "Type synonym, press Enter or +");
            SetLightPlaceholder(_txtNewTargetSyn, "Type synonym, press Enter or +");

            // One field can hold several spellings, pipe-separated. Nothing on
            // screen said so, so the feature was effectively invisible.
            SetLightPlaceholder(_txtSourceAbbr, "PCPs|PCP's");
            SetLightPlaceholder(_txtTargetAbbr, "PCPs|PCP's");
        }

        // ─── Key handling ─────────────────────────────────────────────

        private void OnHelpButtonClicked(object sender, System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;
            HelpSystem.OpenHelp(HelpSystem.Topics.AddTermDialog);
        }

        /// <summary>
        /// Intercepts Enter in the synonym textboxes so AcceptButton (Save) doesn't steal it.
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                HelpSystem.OpenHelp(HelpSystem.Topics.AddTermDialog);
                return true;
            }

            if (keyData == Keys.Enter)
            {
                if (_txtNewSourceSyn.Focused)
                {
                    AddSourceSynonym();
                    return true;
                }
                if (_txtNewTargetSyn.Focused)
                {
                    AddTargetSynonym();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ─── Populate / Load ─────────────────────────────────────────

        private void PopulateFromEntry(TermEntry entry)
        {
            if (entry == null) return;
            _txtSource.Text = entry.SourceTerm ?? "";
            _txtTarget.Text = entry.TargetTerm ?? "";
            _txtSourceAbbr.Text = entry.SourceAbbreviation ?? "";
            _txtTargetAbbr.Text = entry.TargetAbbreviation ?? "";
            _txtDefinition.Text = entry.Definition ?? "";
            _txtDomain.Text = entry.Domain ?? "";
            _txtNotes.Text = entry.Notes ?? "";
            _txtUrl.Text = entry.Url ?? "";
            _txtClient.Text = entry.Client ?? "";
            _txtProject.Text = entry.Project ?? "";
            _chkNonTranslatable.Checked = entry.IsNonTranslatable;
            _chkForbidden.Checked = entry.Forbidden;
        }

        private void LoadSynonymsFromDb()
        {
            if (_termId <= 0 || string.IsNullOrEmpty(_dbPath)) return;

            try
            {
                var synonyms = TermbaseReader.GetSynonyms(_dbPath, _termId);
                foreach (var syn in synonyms)
                {
                    // When inverted: DB source synonyms (termbase source language) display on the
                    // right (project target side); DB target synonyms display on the left (project source side).
                    bool showOnLeft = _isInverted ? syn.Language == "target" : syn.Language == "source";
                    if (showOnLeft)
                    {
                        _sourceSyns.Add(syn);
                        _lstSourceSynonyms.Items.Add(FormatSynonymDisplay(syn));
                    }
                    else
                    {
                        _targetSyns.Add(syn);
                        _lstTargetSynonyms.Items.Add(FormatSynonymDisplay(syn));
                    }
                }
            }
            catch
            {
                // Non-critical – editor still works without synonyms
            }
        }

        // ─── Multi-entry switching ─────────────────────────────────────

        private void OnTermbaseSwitched(object sender, EventArgs e)
        {
            if (_cboTermbase == null || _allEntryData.Count <= 1) return;
            int newIndex = _cboTermbase.SelectedIndex;
            if (newIndex == _activeEntryIndex || newIndex < 0) return;
            SwitchToEntry(newIndex);
        }

        private void CaptureCurrentState()
        {
            if (_activeEntryIndex < 0 || _activeEntryIndex >= _allEntryData.Count) return;
            var ed = _allEntryData[_activeEntryIndex];
            ed.Source = _txtSource.Text.Trim();
            ed.Target = _txtTarget.Text.Trim();
            ed.SourceAbbr = _txtSourceAbbr.Text.Trim();
            ed.TargetAbbr = _txtTargetAbbr.Text.Trim();
            ed.Definition = _txtDefinition.Text.Trim();
            ed.Domain = _txtDomain.Text.Trim();
            ed.Notes = _txtNotes.Text.Trim();
            ed.Url = _txtUrl.Text.Trim();
            ed.Client = _txtClient.Text.Trim();
            ed.Project = _txtProject.Text.Trim();
            ed.IsNonTranslatable = _chkNonTranslatable.Checked;
            ed.IsForbidden = _chkForbidden.Checked;
            // Synonym lists are stored by reference – already up to date
            ed.SourceSyns = new List<SynonymEntry>(_sourceSyns);
            ed.TargetSyns = new List<SynonymEntry>(_targetSyns);
        }

        private void SwitchToEntry(int newIndex)
        {
            // Save current state
            CaptureCurrentState();

            _activeEntryIndex = newIndex;
            var ed = _allEntryData[newIndex];

            // Update tracked termbase/ID/direction for save/delete operations
            _termbase = ed.Termbase;
            _termId = ed.Entry.Id;
            _isInverted = ed.IsInverted;

            // The new termbase may declare the opposite direction, and the values
            // below load in ITS direction - so the labels have to follow, or they
            // describe the termbase we just left.
            ApplyLanguageLabels(ed.Termbase);

            // Load fields
            _txtSource.Text = ed.Source;
            _txtTarget.Text = ed.Target;
            _txtSourceAbbr.Text = ed.SourceAbbr ?? "";
            _txtTargetAbbr.Text = ed.TargetAbbr ?? "";
            _txtDefinition.Text = ed.Definition;
            _txtDomain.Text = ed.Domain;
            _txtNotes.Text = ed.Notes;
            _txtUrl.Text = ed.Url ?? "";
            _txtClient.Text = ed.Client ?? "";
            _txtProject.Text = ed.Project ?? "";
            _chkNonTranslatable.Checked = ed.IsNonTranslatable;
            _chkForbidden.Checked = ed.IsForbidden;

            // Load synonyms
            _sourceSyns.Clear();
            _targetSyns.Clear();
            _lstSourceSynonyms.Items.Clear();
            _lstTargetSynonyms.Items.Clear();

            if (!ed.SynonymsLoaded)
            {
                // Lazy-load synonyms from DB on first access
                LoadSynonymsForEntry(ed);
            }
            else
            {
                // Restore from cached state
                _sourceSyns.AddRange(ed.SourceSyns);
                _targetSyns.AddRange(ed.TargetSyns);
            }

            foreach (var syn in _sourceSyns)
                _lstSourceSynonyms.Items.Add(FormatSynonymDisplay(syn));
            foreach (var syn in _targetSyns)
                _lstTargetSynonyms.Items.Add(FormatSynonymDisplay(syn));

            // Update title bar
            Text = $"Edit term entry (ID {ed.Entry.Id}) \u2013 {ed.Termbase?.Name ?? "Unknown"}";

            // First time shown: remember it as loaded, in the same trimmed form
            // CaptureCurrentState gives it, so Save can tell an edit from a visit.
            if (ed.LoadedState == null)
            {
                CaptureCurrentState();
                ed.LoadedState = Signature(ed);
            }
        }

        private void LoadSynonymsForEntry(EntryData ed)
        {
            if (ed.Entry.Id <= 0 || string.IsNullOrEmpty(_dbPath)) return;

            try
            {
                var synonyms = TermbaseReader.GetSynonyms(_dbPath, ed.Entry.Id);
                foreach (var syn in synonyms)
                {
                    if (syn.Language == "source")
                    {
                        _sourceSyns.Add(syn);
                        ed.SourceSyns.Add(syn);
                    }
                    else
                    {
                        _targetSyns.Add(syn);
                        ed.TargetSyns.Add(syn);
                    }
                }
            }
            catch
            {
                // Non-critical
            }
            ed.SynonymsLoaded = true;
        }

        // ─── Synonym operations ──────────────────────────────────────

        private void AddSourceSynonym()
        {
            var text = _txtNewSourceSyn.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;

            // Check for duplicates
            if (IsDuplicate(text, _sourceSyns, _txtSource.Text))
            {
                MessageBox.Show("This synonym already exists.", "TermLens",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var syn = new SynonymEntry
            {
                Text = text,
                Language = "source",
                DisplayOrder = _sourceSyns.Count,
                Forbidden = false
            };
            _sourceSyns.Add(syn);
            _lstSourceSynonyms.Items.Add(FormatSynonymDisplay(syn));
            _txtNewSourceSyn.Clear();
            _txtNewSourceSyn.Focus();
        }

        private void AddTargetSynonym()
        {
            var text = _txtNewTargetSyn.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;

            if (IsDuplicate(text, _targetSyns, _txtTarget.Text))
            {
                MessageBox.Show("This synonym already exists.", "TermLens",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var syn = new SynonymEntry
            {
                Text = text,
                Language = "target",
                DisplayOrder = _targetSyns.Count,
                Forbidden = false
            };
            _targetSyns.Add(syn);
            _lstTargetSynonyms.Items.Add(FormatSynonymDisplay(syn));
            _txtNewTargetSyn.Clear();
            _txtNewTargetSyn.Focus();
        }

        private bool IsDuplicate(string text, List<SynonymEntry> list, string primaryTerm)
        {
            if (string.Equals(text, primaryTerm, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var syn in list)
            {
                if (string.Equals(syn.Text, text, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void MoveSynonymUp(ListBox list, List<SynonymEntry> data)
        {
            int idx = list.SelectedIndex;
            if (idx <= 0) return;

            var syn = data[idx];
            data.RemoveAt(idx);
            data.Insert(idx - 1, syn);

            var item = list.Items[idx];
            list.Items.RemoveAt(idx);
            list.Items.Insert(idx - 1, item);
            list.SelectedIndex = idx - 1;
        }

        private void MoveSynonymDown(ListBox list, List<SynonymEntry> data)
        {
            int idx = list.SelectedIndex;
            if (idx < 0 || idx >= data.Count - 1) return;

            var syn = data[idx];
            data.RemoveAt(idx);
            data.Insert(idx + 1, syn);

            var item = list.Items[idx];
            list.Items.RemoveAt(idx);
            list.Items.Insert(idx + 1, item);
            list.SelectedIndex = idx + 1;
        }

        private void RemoveSynonym(ListBox list, List<SynonymEntry> data)
        {
            int idx = list.SelectedIndex;
            if (idx < 0) return;

            data.RemoveAt(idx);
            list.Items.RemoveAt(idx);

            if (list.Items.Count > 0)
                list.SelectedIndex = Math.Min(idx, list.Items.Count - 1);
        }

        // ─── Drawing ─────────────────────────────────────────────────

        private void OnDrawSynonymItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            e.DrawBackground();

            var list = (ListBox)sender;
            var data = list == _lstSourceSynonyms ? _sourceSyns : _targetSyns;

            if (e.Index < data.Count)
            {
                var syn = data[e.Index];
                var text = syn.Text;
                var color = syn.Forbidden ? Color.FromArgb(180, 60, 60) : Color.FromArgb(40, 40, 40);
                var font = syn.Forbidden
                    ? new Font(e.Font, FontStyle.Strikeout)
                    : e.Font;

                if (syn.Forbidden)
                    text = "[F] " + text;

                TextRenderer.DrawText(e.Graphics, text, font,
                    new Rectangle(e.Bounds.X + 2, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height),
                    color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);

                if (syn.Forbidden && font != e.Font)
                    font.Dispose();
            }

            e.DrawFocusRectangle();
        }

        private void OnSynonymListRightClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;

            var list = (ListBox)sender;
            int idx = list.IndexFromPoint(e.Location);
            if (idx < 0) return;

            list.SelectedIndex = idx;
            var data = list == _lstSourceSynonyms ? _sourceSyns : _targetSyns;

            if (idx >= data.Count) return;
            var syn = data[idx];

            var menu = new ContextMenuStrip();

            var toggleForbidden = new ToolStripMenuItem(
                syn.Forbidden ? "Mark as Allowed" : "Mark as Forbidden");
            toggleForbidden.Click += (s, ev) =>
            {
                syn.Forbidden = !syn.Forbidden;
                list.Items[idx] = FormatSynonymDisplay(syn);
                list.Invalidate();
            };
            menu.Items.Add(toggleForbidden);

            var promoteItem = new ToolStripMenuItem("Promote to Primary");
            promoteItem.Click += (s, ev) => PromoteToPrimary(list, data, idx);
            menu.Items.Add(promoteItem);

            menu.Show(list, e.Location);
        }

        private void OnSynonymDoubleClick(ListBox list, List<SynonymEntry> data)
        {
            int idx = list.SelectedIndex;
            if (idx >= 0)
                PromoteToPrimary(list, data, idx);
        }

        private void PromoteToPrimary(ListBox list, List<SynonymEntry> data, int idx)
        {
            if (idx < 0 || idx >= data.Count) return;

            var syn = data[idx];
            var textBox = list == _lstSourceSynonyms ? _txtSource : _txtTarget;

            // Swap: current primary → synonym, selected synonym → primary
            var oldPrimary = textBox.Text.Trim();
            textBox.Text = syn.Text;
            syn.Text = oldPrimary;

            // Update display
            list.Items[idx] = FormatSynonymDisplay(syn);
            list.Invalidate();
        }

        private static string FormatSynonymDisplay(SynonymEntry syn)
        {
            return syn.Forbidden ? $"[F] {syn.Text}" : syn.Text;
        }

        // ─── Save / Delete ───────────────────────────────────────────

        private void OnSaveClick(object sender, EventArgs e)
        {
            if (IsEditMode)
            {
                SaveEdits();
                return;
            }

            var source = _txtSource.Text.Trim();
            var target = _txtTarget.Text.Trim();

            // When the project direction is inverted relative to the termbase, the left field
            // holds the project source (termbase target) and vice versa – swap before saving.
            if (_isInverted) { var t = source; source = target; target = t; }

            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            {
                MessageBox.Show("Both source and target terms are required.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                if (_termbase != null)
                {
                    // Insert new term – store ID for synonym save
                    // Note: InsertTerm is for single termbase; for add mode we need the termbase
                    var newId = TermbaseReader.InsertTerm(_dbPath, _termbase.Id,
                        source, target,
                        _termbase.SourceLang, _termbase.TargetLang,
                        Definition, Domain, Notes,
                        isNonTranslatable: IsNonTranslatable,
                        sourceAbbreviation: SourceAbbreviation,
                        targetAbbreviation: TargetAbbreviation,
                        url: Url, client: Client, forbidden: IsForbidden,
                        project: Project);

                    // Can't save synonyms without a term ID
                    if (newId <= 0)
                    {
                        MessageBox.Show(
                            "This term already exists in the termbase.",
                            "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }

                    // Save synonyms for the newly created term
                    SaveAllSynonyms(newId);

                    // Build the project-direction entry for the caller's
                    // incremental index update (mirrors LoadAllTerms: swapped
                    // into project direction, forbidden synonyms excluded).
                    // source/target/abbreviations are in termbase direction here;
                    // _sourceSyns is the left column (termbase source).
                    var pSource = source; var pTarget = target;
                    var pSrcAbbr = SourceAbbreviation; var pTgtAbbr = TargetAbbreviation;
                    var pSrcSyns = _sourceSyns; var pTgtSyns = _targetSyns;
                    if (_addModeInverted)
                    {
                        var ts = pSource; pSource = pTarget; pTarget = ts;
                        var ta = pSrcAbbr; pSrcAbbr = pTgtAbbr; pTgtAbbr = ta;
                        var tl = pSrcSyns; pSrcSyns = pTgtSyns; pTgtSyns = tl;
                    }

                    var sourceSynonyms = new List<SynonymEntry>();
                    foreach (var syn in pSrcSyns)
                        if (!syn.Forbidden && !string.IsNullOrWhiteSpace(syn.Text))
                            sourceSynonyms.Add(new SynonymEntry { Text = syn.Text, Language = "source" });

                    var targetSynonyms = new List<string>();
                    foreach (var syn in pTgtSyns)
                        if (!syn.Forbidden && !string.IsNullOrWhiteSpace(syn.Text))
                            targetSynonyms.Add(syn.Text);

                    SavedEntry = new TermEntry
                    {
                        Id = newId,
                        SourceTerm = pSource,
                        TargetTerm = pTarget,
                        SourceLang = _addModeInverted ? _termbase.TargetLang : _termbase.SourceLang,
                        TargetLang = _addModeInverted ? _termbase.SourceLang : _termbase.TargetLang,
                        TermbaseId = _termbase.Id,
                        TermbaseName = _termbase.Name,
                        IsProjectTermbase = _termbase.IsProjectTermbase,
                        Ranking = _termbase.Ranking,
                        Definition = Definition,
                        Domain = Domain,
                        Notes = Notes,
                        Url = Url,
                        Client = Client,
                        Project = Project,
                        Forbidden = IsForbidden,
                        CaseSensitive = false,
                        IsNonTranslatable = IsNonTranslatable,
                        SourceAbbreviation = pSrcAbbr,
                        TargetAbbreviation = pTgtAbbr,
                        SourceSynonyms = sourceSynonyms.Count > 0 ? sourceSynonyms : null,
                        TargetSynonyms = targetSynonyms
                    };

                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }

                // Add mode with no termbase to add to: no caller opens it so.
                SaveAllSynonyms(_termId);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save term:\n{ex.Message}",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Edit mode: writes every entry whose fields or synonyms now differ from
        /// how they were shown, and nothing else.
        ///
        /// An unchanged Save writes nothing. It used to rewrite the row, which
        /// stamped a new modified date on an untouched term and sent TermLens
        /// into a full reload for nothing.
        ///
        /// In the multi-entry dialog (one term in several termbases) every
        /// edited entry is written, not just the one on screen. Only the current
        /// entry used to be saved: edits made to another termbase's entry before
        /// switching back were kept in memory and then silently dropped.
        /// </summary>
        private void SaveEdits()
        {
            List<EntryData> changed;
            if (_allEntryData.Count > 0)
            {
                CaptureCurrentState();
                changed = _allEntryData
                    .Where(ed => ed.LoadedState != null && Signature(ed) != ed.LoadedState)
                    .ToList();
            }
            else
            {
                var current = SnapshotCurrent();
                changed = Signature(current) == _loadedState
                    ? new List<EntryData>()
                    : new List<EntryData> { current };
            }

            foreach (var ed in changed)
            {
                if (string.IsNullOrWhiteSpace(ed.Source) || string.IsNullOrWhiteSpace(ed.Target))
                {
                    MessageBox.Show(changed.Count > 1 && ed.Termbase != null
                            ? $"Both source and target terms are required (entry in {ed.Termbase.Name})."
                            : "Both source and target terms are required.",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            foreach (var ed in changed)
            {
                try
                {
                    WriteEntry(ed);
                }
                catch (Exception ex)
                {
                    // Entries written before this one stay written, and are in
                    // SavedTermIds for the caller to refresh.
                    MessageBox.Show($"Failed to save term:\n{ex.Message}",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                if (!_savedTermIds.Contains(ed.Entry.Id)) _savedTermIds.Add(ed.Entry.Id);
                // Written: a second Save after a later failure must not rewrite it.
                ed.LoadedState = Signature(ed);
                if (_allEntryData.Count == 0) _loadedState = ed.LoadedState;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>The single entry on screen, as an EntryData (edit mode).</summary>
        private EntryData SnapshotCurrent()
        {
            return new EntryData
            {
                Entry = new TermEntry { Id = _termId },
                Termbase = _termbase,
                Source = _txtSource.Text.Trim(),
                Target = _txtTarget.Text.Trim(),
                SourceAbbr = _txtSourceAbbr.Text.Trim(),
                TargetAbbr = _txtTargetAbbr.Text.Trim(),
                Definition = _txtDefinition.Text.Trim(),
                Domain = _txtDomain.Text.Trim(),
                Notes = _txtNotes.Text.Trim(),
                Url = _txtUrl.Text.Trim(),
                Client = _txtClient.Text.Trim(),
                Project = _txtProject.Text.Trim(),
                IsNonTranslatable = _chkNonTranslatable.Checked,
                IsForbidden = _chkForbidden.Checked,
                IsInverted = _isInverted,
                SourceSyns = new List<SynonymEntry>(_sourceSyns),
                TargetSyns = new List<SynonymEntry>(_targetSyns),
                SynonymsLoaded = true,
            };
        }

        /// <summary>
        /// Everything Save would write for an entry, as one string, so "has it
        /// changed?" is a comparison. Synonyms count with their order and
        /// forbidden flag, since reordering or flagging one is an edit.
        /// </summary>
        private static string Signature(EntryData ed)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var s in new[] { ed.Source, ed.Target, ed.SourceAbbr, ed.TargetAbbr, ed.Definition,
                                      ed.Domain, ed.Notes, ed.Url, ed.Client, ed.Project })
                sb.Append(s ?? "").Append('\u0001');
            sb.Append(ed.IsNonTranslatable ? '1' : '0').Append(ed.IsForbidden ? '1' : '0').Append('\u0001');
            foreach (var syn in ed.SourceSyns)
                sb.Append(syn.Text).Append(syn.Forbidden ? "\u0003F" : "").Append('\u0002');
            sb.Append('\u0001');
            foreach (var syn in ed.TargetSyns)
                sb.Append(syn.Text).Append(syn.Forbidden ? "\u0003F" : "").Append('\u0002');
            return sb.ToString();
        }

        /// <summary>Writes one existing entry and its synonyms.</summary>
        private void WriteEntry(EntryData ed)
        {
            var source = ed.Source;
            var target = ed.Target;

            // When the project direction is inverted relative to the termbase, the left field
            // holds the project source (termbase target) and vice versa – swap before saving.
            if (ed.IsInverted) { var t = source; source = target; target = t; }

            TermbaseReader.UpdateTerm(_dbPath, ed.Entry.Id,
                source, target, ed.Definition, ed.Domain, ed.Notes,
                isNonTranslatable: ed.IsNonTranslatable,
                sourceAbbreviation: ed.SourceAbbr,
                targetAbbreviation: ed.TargetAbbr,
                url: ed.Url, client: ed.Client, forbidden: ed.IsForbidden,
                project: ed.Project);
            WriteSynonyms(ed.Entry.Id, ed.SourceSyns, ed.TargetSyns, ed.IsInverted);
        }

        private void SaveAllSynonyms(long termId)
            => WriteSynonyms(termId, _sourceSyns, _targetSyns, _isInverted);

        private void WriteSynonyms(long termId, List<SynonymEntry> leftSyns, List<SynonymEntry> rightSyns,
            bool inverted)
        {
            // Combine source and target synonym lists.
            // When inverted, the left column shows DB target synonyms and the right
            // column shows DB source synonyms, so we must reverse the language tags.
            var leftLang = inverted ? "target" : "source";
            var rightLang = inverted ? "source" : "target";
            var allSynonyms = new List<SynonymEntry>();

            for (int i = 0; i < leftSyns.Count; i++)
            {
                leftSyns[i].DisplayOrder = i;
                leftSyns[i].Language = leftLang;
                allSynonyms.Add(leftSyns[i]);
            }

            for (int i = 0; i < rightSyns.Count; i++)
            {
                rightSyns[i].DisplayOrder = i;
                rightSyns[i].Language = rightLang;
                allSynonyms.Add(rightSyns[i]);
            }

            TermbaseReader.SaveSynonyms(_dbPath, termId, allSynonyms);
        }

        private void OnDeleteClick(object sender, EventArgs e)
        {
            var result = MessageBox.Show(
                $"Delete the term \u201c{_txtSource.Text.Trim()} \u2192 {_txtTarget.Text.Trim()}\u201d" +
                " and all its synonyms?\n\nThis cannot be undone.",
                "TermLens \u2013 Delete Term",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (result != DialogResult.Yes) return;

            try
            {
                TermbaseReader.DeleteTerm(_dbPath, _termId);
                DialogResult = DialogResult.Abort; // Signal deletion to caller
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to delete term:\n{ex.Message}",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ─── UI helpers ──────────────────────────────────────────────

        private static Button MakeExpandButton(int x, int y, Color color)
        {
            var btn = new Button
            {
                Text = "\u25BE",  // ▾ small down triangle
                Location = new Point(x, y),
                Size = new Size(18, 16),
                Font = new Font("Segoe UI", 6f),
                ForeColor = color,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(230, 230, 230);
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(210, 210, 210);
            return btn;
        }

        private void ToggleExpand(TextBox textBox, Button button, ref bool expanded)
        {
            expanded = !expanded;
            // Grow and shrink by the same amount the rows below are moved, so
            // nothing overlaps whatever height the DPI scaling gave the box.
            int delta = Px(ExpandedHeight - CollapsedHeight);
            if (!expanded) delta = -delta;

            textBox.Height += delta;
            button.Text = expanded ? "\u25B4" : "\u25BE";  // ▴ or ▾

            // Shift all controls below the textbox
            int threshold = textBox.Bottom - (expanded ? delta : 0);
            foreach (Control ctrl in _contentPanel.Controls)
            {
                if (ctrl != textBox && ctrl.Top >= threshold)
                    ctrl.Top += delta;
            }

            // Resize the dialog
            Height += delta;
        }

        /// <summary>
        /// Title the four language labels for <paramref name="termbase"/>.
        ///
        /// <para>Called both when the UI is built and whenever the multi-entry
        /// dialog switches termbase, because the two can declare opposite
        /// directions - and the fields are always shown in the CURRENT
        /// termbase's direction.</para>
        /// </summary>
        private void ApplyLanguageLabels(TermbaseInfo termbase)
        {
            string Side(string lang, string fallback, string suffix)
            {
                return string.IsNullOrEmpty(lang)
                    ? fallback
                    : LanguageUtils.ShortenLanguageName(lang) + suffix;
            }

            // _isInverted is false in every current path (the dialog works in
            // termbase direction throughout), but the branch is kept so the
            // labels stay correct if that ever changes.
            var left = _isInverted ? termbase?.TargetLang : termbase?.SourceLang;
            var right = _isInverted ? termbase?.SourceLang : termbase?.TargetLang;

            if (_lblSourceLang != null) _lblSourceLang.Text = Side(left, "Source term:", ":");
            if (_lblTargetLang != null) _lblTargetLang.Text = Side(right, "Target term:", ":");
            if (_lblSourceSyn != null) _lblSourceSyn.Text = Side(left, "Source synonyms:", " synonyms:");
            if (_lblTargetSyn != null) _lblTargetSyn.Text = Side(right, "Target synonyms:", " synonyms:");
        }

        private static Label MakeLabel(string text, int x, int y, Color color)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                AutoSize = true,
                ForeColor = color
            };
        }

        // Win32 cue banner (placeholder text) for textboxes
        private const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private static void SetPlaceholder(TextBox textBox, string placeholder)
        {
            SendMessage(textBox.Handle, EM_SETCUEBANNER, (IntPtr)1, placeholder);
        }

        /// <summary>The grey used for placeholder hints - deliberately lighter
        /// than the system's cue-banner grey, which reads as content rather than
        /// as a hint.</summary>
        private static readonly Color PlaceholderGrey = Color.FromArgb(160, 160, 160);

        /// <summary>
        /// Placeholder text drawn by us rather than by Windows.
        ///
        /// The native cue banner (<see cref="SetPlaceholder"/>) renders in a
        /// system grey that cannot be changed - there is no message to set its
        /// colour - and it comes out heavy enough to compete with real content.
        /// This overlays a label inside the textbox instead, so the colour is
        /// ours. The textbox's own Text is never touched, so nothing that reads
        /// the field has to know a placeholder exists.
        ///
        /// The hint hides as soon as the field has focus, not only once
        /// something is typed. The label is docked over the whole client area,
        /// so while it is visible the caret blinks behind it: the field looked
        /// dead when clicked, even though it had focus and typing worked.
        /// Keeping the hint through focus - the way an HTML placeholder behaves -
        /// would need the hint painted onto the textbox rather than parented
        /// inside it. Not worth it for a hint the user has already acted on.
        /// </summary>
        private static void SetLightPlaceholder(TextBox textBox, string placeholder)
        {
            var hint = new Label
            {
                Text = placeholder,
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = PlaceholderGrey,
                BackColor = textBox.BackColor,
                Font = textBox.Font,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(1, 0, 0, 0),
                Cursor = Cursors.IBeam
            };

            // Clicking the hint must feel like clicking the field beneath it.
            hint.Click += (s, e) => textBox.Focus();
            // Follow the field if it is later greyed out (e.g. the target
            // abbreviation while "non-translatable" is ticked).
            textBox.BackColorChanged += (s, e) => hint.BackColor = textBox.BackColor;

            void Sync() => hint.Visible = textBox.Text.Length == 0 && !textBox.Focused;

            Sync();
            textBox.TextChanged += (s, e) => Sync();
            textBox.Enter += (s, e) => Sync();
            textBox.Leave += (s, e) => Sync();
            textBox.Controls.Add(hint);
        }

        private static Button MakeSmallButton(string text, Point location, Action onClick)
        {
            var btn = new Button
            {
                Text = text,
                Location = location,
                Size = new Size(26, 26),
                FlatStyle = FlatStyle.System,
                Font = new Font("Segoe UI", 8f)
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }
    }
}
