using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Settings
{
    /// <summary>
    /// Settings dialog for Supervertaler for Trados.
    /// Two tabs: TermLens (termbase settings) and AI Settings (provider/model/keys).
    /// </summary>
    public class TermLensSettingsForm : Form
    {
        /// <summary>
        /// The event args carry the termbase name and formatted term text.
        /// </summary>

        /// <summary>
        /// Bubbled from <see cref="PromptManagerPanel.ActivePromptChanged"/>. Fires
        /// while the dialog is open so subscribers (e.g. the Batch Translate panel)
        /// can live-refresh. The payload is the new active prompt's relative path,
        /// or empty if the active prompt was cleared.
        /// </summary>
        public event EventHandler<string> ActivePromptChanged;

        /// <summary>The one shared settings instance, not a copy handed in.
        ///
        /// <para>It used to be a constructor parameter, and each caller passed
        /// whatever it happened to hold — so the dialog you got depended on
        /// which gear icon you clicked, and saving it reverted whatever another
        /// panel had changed since that copy was loaded. A property rather than
        /// a field because <c>Reload()</c> replaces the instance.</para></summary>
        private TermLensSettings _settings => SettingsService.Current;
        private readonly PromptLibrary _promptLibrary;

        // Tab control
        private TabControl _tabControl;
        private AiSettingsPanel _aiSettingsPanel;
        private GroupShareSettingsPanel _groupShareSettingsPanel;
        private PromptManagerPanel _promptManagerPanel;

        // TermLens tab controls
        private TextBox _txtTermbasePath;
        private Button _btnBrowse;
        private Button _btnCreateNew;
        private Label _lblTermbaseInfo;
        private DataGridView _dgvTermbases;
        private Label _lblTermbasesHeader;
        private FilterTextBox _txtTermbaseFilter;
        private Label _lblTermbaseFilterCount;
        private Button _btnAddTermbase;
        private Button _btnRemoveTermbase;
        private Button _btnImport;
        private Button _btnExport;
        private Button _btnOpenTermbase;
        private CheckBox _chkAutoLoad;
        private CheckBox _chkCaseSensitive;
        private CheckBox _chkAdaptCasing;
        private CheckBox _chkUsageStats;
        private TextBox _txtTeamFolder;
        private string _teamFolderPending;   // what OK will save; null = none
        private bool _copyToTeamFolder;      // copy this computer's banks and prompts there on OK
        private CheckBox _chkTeamUsageLog;   // also write my usage lines to the team folder
        private Label _lblDataFolderMove;
        private string _dataFolderMoveTarget; // where OK will copy the data folder; null = no move
        private bool _dataFolderSwitchOnly;   // the target already holds a data folder: switch, copy nothing
        private CheckBox _chkSuperSearchInTab;
        private CheckBox _chkMatchesTab;   // 217: TermLens and EverTM Matches on a tab of the Assistant
        private CheckBox _chkStampProject, _chkStampClient;   // Studio TMs: stamp the project's name / client (off by default)
        private CheckBox _chkDiagnosticLogging;
        private NumericUpDown _nudFontSize;
        private ComboBox _cboUiScale;
        private ComboBox _cboShortcutStyle;
        private ComboBox _cboPopupKey;
        private ComboBox _cboSuffixTolerant;
        private NumericUpDown _nudChordDelay;

        // Form buttons (outside tabs)
        private Button _btnOK;
        private Button _btnCancel;

        /// <summary>
        /// True if the user imported settings from a file.
        /// The caller should reload settings from disk when this is set.
        /// </summary>
        public bool SettingsImported { get; private set; }

        // Cached termbase list from the DB, aligned with DataGridView row indices
        private List<TermbaseInfo> _termbases = new List<TermbaseInfo>();

        // MultiTerm termbases from the active Trados project (rows after _termbases in the grid)
        private List<MultiTermTermbaseInfo> _multiTermInfos = new List<MultiTermTermbaseInfo>();

        // Active project source language captured at form open. Null when no
        // project is loaded – in that case the language-mismatch warning is
        // suppressed because we have nothing to compare against.
        private string _projectSourceLanguage;

        /// <summary>
        /// Prefer <see cref="SettingsDialog.Show"/> over constructing this
        /// directly — it is the single entry point every gear icon goes
        /// through, and it owns the refresh that has to follow a save.
        /// </summary>
        public TermLensSettingsForm(PromptLibrary promptLibrary = null, int defaultTab = 0)
        {
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;
            _promptLibrary = promptLibrary ?? new PromptLibrary();
            _projectSourceLanguage = TermLensEditorViewPart.GetCurrentProjectSourceLanguage();
            BuildUI();
            PopulateFromSettings();

            // Select the requested default tab
            if (defaultTab >= 0 && defaultTab < _tabControl.TabPages.Count)
                _tabControl.SelectedIndex = defaultTab;

            // Restore persisted form size (capped to reasonable bounds)
            if (_settings.SettingsFormWidth > 0 && _settings.SettingsFormHeight > 0)
            {
                var maxW = Screen.PrimaryScreen.WorkingArea.Width;
                var maxH = Screen.PrimaryScreen.WorkingArea.Height;
                var w = Math.Max(MinimumSize.Width, Math.Min(_settings.SettingsFormWidth, maxW));
                var h = Math.Max(MinimumSize.Height, Math.Min(_settings.SettingsFormHeight, maxH));
                Size = new Size(w, h);
            }
        }

        private void BuildUI()
        {
            // Let WinForms scale this dialog by system DPI so it doesn't squish
            // at >100% Windows display scaling. Cheap fallback; for surfaces
            // with their own UiScale-driven layout, set AutoScaleMode = None
            // instead and let UiScale own scaling.
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Supervertaler Settings";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            HelpButton = true;
            HelpButtonClicked += OnHelpButtonClicked;
            StartPosition = FormStartPosition.CenterParent;
            // Pixel sizes here go through Px(): the form sets no
            // AutoScaleDimensions, so AutoScaleMode.Dpi scales nothing, and at
            // 250% the buttons' text outgrew them (seen 2 Dec 2026).
            int Px(int at96) => Supervertaler.Trados.Core.DialogScale.Pixels(at96);
            ClientSize = new Size(Px(560), Px(480));
            MinimumSize = new Size(Px(480), Px(460));
            MaximumSize = new Size(Screen.PrimaryScreen.WorkingArea.Width, Screen.PrimaryScreen.WorkingArea.Height);
            BackColor = Color.White;

            // === OK / Cancel – anchored to bottom of form, outside tabs ===
            // Wider than the old 75px (which cropped "Cancel" / "OK" at high DPI);
            // plain anchored buttons so they always render bottom-right.
            _btnOK = new Button
            {
                Text = "OK",
                DialogResult = DialogResult.OK,
                Location = new Point(ClientSize.Width - Px(218), ClientSize.Height - Px(42)),
                Width = Px(100),
                Height = Px(28),
                FlatStyle = FlatStyle.System,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            _btnOK.Click += OnOKClick;

            _btnCancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new Point(ClientSize.Width - Px(112), ClientSize.Height - Px(42)),
                Width = Px(100),
                Height = Px(28),
                FlatStyle = FlatStyle.System,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };

            AcceptButton = _btnOK;
            CancelButton = _btnCancel;

            // === Tab Control ===
            _tabControl = new TabControl
            {
                Location = new Point(Px(8), Px(8)),
                Size = new Size(ClientSize.Width - Px(16), ClientSize.Height - Px(56)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                Font = new Font("Segoe UI", 8.5f),
                Padding = new Point(6, 3)
            };

            // --- General tab ---
            var generalPage = new TabPage("General") { BackColor = Color.White };
            BuildGeneralTab(generalPage);
            AddTab(generalPage, HelpSystem.Topics.SettingsGeneral, "General Settings Help");

            // --- Termbases tab ---
            var termLensPage = new TabPage("Termbases") { BackColor = Color.White };
            BuildTermLensTab(termLensPage);
            AddTab(termLensPage, HelpSystem.Topics.SettingsTermLens, "TermLens Settings Help");

            // --- AI Settings tab ---
            var aiPage = new TabPage("AI Settings") { BackColor = Color.White };
            _aiSettingsPanel = new AiSettingsPanel
            {
                Dock = DockStyle.Fill
            };
            _aiSettingsPanel.ExampleProjectRequested += OnExampleProjectRequested;
            aiPage.Controls.Add(_aiSettingsPanel);
            AddTab(aiPage, HelpSystem.Topics.SettingsAi, "AI Settings Help");

            // --- GroupShare tab ---
            var groupSharePage = new TabPage("GroupShare") { BackColor = Color.White };
            _groupShareSettingsPanel = new GroupShareSettingsPanel { Dock = DockStyle.Fill };
            groupSharePage.Controls.Add(_groupShareSettingsPanel);
            AddTab(groupSharePage, SettingsHelpLinks.GroupShareServer.Topic, "GroupShare Help");

            // --- Prompts tab ---
            var promptsPage = new TabPage("Library") { BackColor = Color.White };
            _promptManagerPanel = new PromptManagerPanel
            {
                Dock = DockStyle.Fill
            };
            _promptManagerPanel.ActivePromptChanged += (s, newPath) =>
                ActivePromptChanged?.Invoke(this, newPath);
            promptsPage.Controls.Add(_promptManagerPanel);
            AddTab(promptsPage, HelpSystem.Topics.SettingsPrompts, "Library Help");

            // --- Licence tab ---
            var licensePage = new TabPage("Licence") { BackColor = Color.White };
            var licensePanel = new LicensePanel { Dock = DockStyle.Fill };
            licensePage.Controls.Add(licensePanel);
            AddTab(licensePage, HelpSystem.Topics.Licensing, "Licensing Help");

            // --- Backup tab ---
            var backupPage = new TabPage("Backup") { BackColor = Color.White };
            BuildBackupTab(backupPage);
            AddTab(backupPage, HelpSystem.Topics.SettingsBackup, "Backup Help");

            Controls.AddRange(new Control[] { _tabControl, _btnOK, _btnCancel });
        }

        /// <summary>
        /// Builds the General tab – plugin-wide settings that are not specific to TermLens or AI.
        /// </summary>
        // ─── Shared scaled-layout helpers (UiScale + AutoScaleMode.None) ───
        // Each settings tab's content lives inside a UserControl host with
        // AutoScaleMode.None, so UiScale (not WinForms autoscaling) owns all
        // sizing. The layout is built from TableLayoutPanels with AutoSize
        // rows/columns, so nothing clips or overlaps at any Windows display
        // scale. (The form itself stays AutoScaleMode.Dpi for its chrome; each
        // host is an independent scaling boundary, like AiSettingsPanel.)
        private static readonly Color SvLabelColor = Color.FromArgb(70, 70, 70);
        private static readonly Color SvHeaderColor = Color.FromArgb(50, 50, 50);

        private UserControl NewScaledHost() => new UserControl
        {
            Dock = DockStyle.Fill,
            AutoScaleMode = AutoScaleMode.None,
            AutoScroll = true,
            BackColor = Color.White,
            Font = new Font("Segoe UI", UiScale.FontSize(9f)),
            Padding = new Padding(UiScale.Pixels(16), UiScale.Pixels(12), UiScale.Pixels(16), UiScale.Pixels(12))
        };

        private TableLayoutPanel NewFormGrid()
        {
            var t = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Margin = Padding.Empty
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            return t;
        }

        private Label HeaderG(string text, bool first = false) => new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Segoe UI", UiScale.FontSize(9f), FontStyle.Bold),
            ForeColor = SvHeaderColor,
            Margin = new Padding(0, UiScale.Pixels(first ? 0 : 12), 0, UiScale.Pixels(6))
        };

        private Label NoteG(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Color.FromArgb(140, 140, 140),
            Font = new Font("Segoe UI", UiScale.FontSize(7.5f), FontStyle.Italic),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, UiScale.Pixels(2), 0, UiScale.Pixels(2))
        };

        private Label SeparatorG() => new Label
        {
            Height = Math.Max(1, UiScale.Pixels(1)),
            BorderStyle = BorderStyle.Fixed3D,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, UiScale.Pixels(10), 0, UiScale.Pixels(6))
        };

        private CheckBox CheckG(string text, int indentSteps = 0) => new CheckBox
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(0, UiScale.Pixels(20)),
            ForeColor = SvLabelColor,
            Margin = new Padding(UiScale.Pixels(indentSteps * 20), UiScale.Pixels(4), 0, UiScale.Pixels(5))
        };

        private Label FieldLabelG(string text, int indentSteps = 0) => new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = SvLabelColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(UiScale.Pixels(indentSteps * 20), UiScale.Pixels(7), UiScale.Pixels(8), UiScale.Pixels(7))
        };

        private FlowLayoutPanel FlowG(params Control[] controls)
        {
            var f = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = Padding.Empty
            };
            f.Controls.AddRange(controls);
            return f;
        }

        /// <summary>
        /// A row of one field and the buttons after it, in which the field takes
        /// the width the buttons leave. Use it instead of FlowG for a path box
        /// with buttons: a box of fixed width pushed its last button past the
        /// edge of the tab, where it was cut off ("Clear" showed as "C").
        /// </summary>
        private TableLayoutPanel StretchRowG(Control field, params Control[] buttons)
        {
            var t = new TableLayoutPanel
            {
                ColumnCount = 1 + buttons.Length,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            field.Dock = DockStyle.Fill;
            t.Controls.Add(field, 0, 0);
            for (int i = 0; i < buttons.Length; i++)
            {
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.Controls.Add(buttons[i], i + 1, 0);
            }
            return t;
        }

        private void SpanG(TableLayoutPanel t, ref int r, Control c)
        {
            t.Controls.Add(c, 0, r);
            t.SetColumnSpan(c, 2);
            r++;
        }

        private void PairG(TableLayoutPanel t, ref int r, Control labelCtrl, Control field)
        {
            t.Controls.Add(labelCtrl, 0, r);
            t.Controls.Add(field, 1, r);
            r++;
        }

        private void RowG(TableLayoutPanel t, ref int r, string labelText, Control field, int indentSteps = 0)
        {
            PairG(t, ref r, FieldLabelG(labelText, indentSteps), field);
        }

        private void BuildGeneralTab(TabPage page)
        {
            var host = NewScaledHost();
            var root = NewFormGrid();
            int row = 0;
            var tips = new ToolTip();

            // ─── Appearance ───
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Appearance", first: true), SettingsHelpLinks.Appearance));

            _cboUiScale = new ComboBox
            {
                Width = UiScale.Pixels(90),
                Anchor = AnchorStyles.Left,
                DropDownStyle = ComboBoxStyle.DropDownList,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = UiScale.Pixels(22),
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            // Owner-draw so the selected text ("100%") is vertically centred in the
            // box instead of sitting on the bottom edge at high DPI.
            _cboUiScale.DrawItem += (s, e) =>
            {
                e.DrawBackground();
                if (e.Index >= 0)
                {
                    using (var brush = new SolidBrush(e.ForeColor))
                    using (var fmt = new StringFormat
                    {
                        LineAlignment = StringAlignment.Center,
                        Alignment = StringAlignment.Near,
                        FormatFlags = StringFormatFlags.NoWrap
                    })
                    {
                        var rect = e.Bounds;
                        rect.X += UiScale.Pixels(3);
                        e.Graphics.DrawString(_cboUiScale.Items[e.Index].ToString(), e.Font, brush, rect, fmt);
                    }
                }
                e.DrawFocusRectangle();
            };
            // 70-90% lets users dial the plugin smaller than Windows' display
            // scaling on hi-DPI machines where the global scaling is too
            // aggressive but they don't want to change Windows-wide settings.
            _cboUiScale.Items.AddRange(new object[] { "70%", "80%", "90%", "100%", "110%", "125%", "150%" });
            var scalePercent = (int)Math.Round(_settings.UiScaleFactor * 100);
            var scaleText = scalePercent + "%";
            var idx = _cboUiScale.Items.IndexOf(scaleText);
            _cboUiScale.SelectedIndex = idx >= 0 ? idx : 0;
            RowG(root, ref row, "UI scale:", FlowG(_cboUiScale, NoteG("(restart required)")));

            // ─── Privacy ───
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Privacy"), SettingsHelpLinks.Privacy));
            _chkUsageStats = CheckG("Share anonymous usage statistics (no personal data)");
            tips.SetToolTip(_chkUsageStats,
                "Sends a single anonymous ping on startup (plugin version, OS, Trados version, locale).\n" +
                "No personal data, translation content, or termbase info is ever collected.");
            SpanG(root, ref row, _chkUsageStats);

            // ─── Supervertaler Assistant pane ─── (headed "Panels" until 217: two tick boxes, each with the
            // whole sentence and its own restart note; now one lead line and two short boxes under it)
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Supervertaler Assistant pane"), SettingsHelpLinks.AssistantPane));
            SpanG(root, ref row, FieldLabelG("Show in the Supervertaler Assistant pane (restart required):"));
            _chkSuperSearchInTab = CheckG(Core.MatchesTab.SuperSearchSettingLabel, 1);
            tips.SetToolTip(_chkSuperSearchInTab,
                "When on, SuperSearch is hosted as a 4th tab inside the Supervertaler Assistant\n" +
                "panel instead of its own dockable panel. Requires a Trados restart, and an\n" +
                "Assistant licence (without one, SuperSearch stays in its own panel).");
            SpanG(root, ref row, _chkSuperSearchInTab);
            _chkMatchesTab = CheckG(Core.MatchesTab.SettingLabel, 1);
            tips.SetToolTip(_chkMatchesTab,
                "When on, TermLens and EverTM Matches are shown one above the other on a Matches tab,\n" +
                "the first tab of the Supervertaler Assistant, with the segment's comments below them,\n" +
                "instead of in panes of their own. Requires a Trados restart, and a licence\n" +
                "(without one, both stay in their own panes).");
            SpanG(root, ref row, _chkMatchesTab);

            Func<string, Button> mkSmallButton = (txt) => new Button
            {
                Text = txt,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(0, UiScale.Pixels(3), UiScale.Pixels(4), UiScale.Pixels(3)),
                Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(2), UiScale.Pixels(8), UiScale.Pixels(2))
            };

            // ─── Studio translation memories: stamp project and client (Michael, 11 Nov) ───
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Studio translation memories"), SettingsHelpLinks.StudioTms));
            _chkStampProject = CheckG("Stamp the project's name on every unit Studio adds to the project's TMs");
            _chkStampClient = CheckG("Stamp the project's client (its Customer) too");
            tips.SetToolTip(_chkStampProject,
                "Fills the project's field values (Project Settings > Translation Memory > Update) with the project's name,\n" +
                "for a field called Project in its TMs. Studio then adds it to every unit it stores in them.");
            tips.SetToolTip(_chkStampClient, "The same for a field called Client (or Customer), with the project's customer.");
            SpanG(root, ref row, _chkStampProject);
            SpanG(root, ref row, _chkStampClient);
            var stampNote = NoteG(
                "Studio stores a field only in a TM that has it: This project's TMs shows which of this project's TMs do, " +
                "and can add it. A value you typed yourself is never changed, and a project from a package or GroupShare " +
                "is left alone.");
            stampNote.MaximumSize = new Size(UiScale.Pixels(520), 0);
            SpanG(root, ref row, stampNote);
            var btnProjectTms = mkSmallButton("This project's TMs...");
            btnProjectTms.Click += (s, e) =>
            {
                // The switches as ticked now count for the window's preview, before OK.
                using (var dlg = new TmStampDialog(_chkStampProject.Checked, _chkStampClient.Checked)) dlg.ShowDialog(this);
            };
            SpanG(root, ref row, FlowG(btnProjectTms));

            // ─── Job profiles (step 2): apply a Studio project template to the open project; Studio's customer list ───
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Project templates"), SettingsHelpLinks.ProjectTemplates));
            var jobNote = NoteG(
                "A Studio project template can hold Supervertaler's project settings too: the memory bank, prompts, " +
                "client and termbase choices. The Project templates window shows what each template holds, and what " +
                "applying it would change before anything changes.");
            jobNote.MaximumSize = new Size(UiScale.Pixels(520), 0);
            SpanG(root, ref row, jobNote);
            var btnJobProfile = mkSmallButton("Project templates...");
            tips.SetToolTip(btnJobProfile, "See what each project template holds, and apply one to the open project.");
            btnJobProfile.Click += (s, e) =>
            {
                bool applied;
                using (var dlg = new JobProfileDialog()) { dlg.ShowDialog(this); applied = dlg.Applied; }
                // Applying wrote the project's termbase and prompt choices. This window still shows the ones from
                // before it was applied, and OK would write those back over them (Michael, 20 Nov: the IMPALA
                // termbase was switched on by the job profile, then off again by OK). So show the new ones.
                if (applied) PopulateProjectChoices();
            };
            var btnCustomers = mkSmallButton("Studio customers...");
            tips.SetToolTip(btnCustomers, "Add, edit or remove Studio's customers, kept in alphabetical order.");
            btnCustomers.Click += (s, e) => { using (var dlg = new StudioCustomersDialog()) dlg.ShowDialog(this); };
            SpanG(root, ref row, FlowG(btnJobProfile, btnCustomers));

            // ─── Data folder ───
            // Chosen by the first-run SetupDialog; Move… copies it elsewhere (on OK).
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Data folder"), SettingsHelpLinks.DataFolder));
            var dataFolder = Settings.UserDataPath.Root;
            var txtDataFolder = new TextBox
            {
                Width = UiScale.Pixels(300),
                ReadOnly = true,
                Text = dataFolder,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, UiScale.Pixels(3), UiScale.Pixels(4), UiScale.Pixels(3))
            };
            tips.SetToolTip(txtDataFolder,
                "Chosen when Supervertaler was first set up, and shared by every Supervertaler product on this computer.");
            var btnOpenDataFolder = mkSmallButton("Open");
            btnOpenDataFolder.Click += (s, e) =>
            {
                try
                {
                    if (System.IO.Directory.Exists(dataFolder))
                        System.Diagnostics.Process.Start("explorer.exe", "\"" + dataFolder + "\"");
                    else
                        MessageBox.Show("The data folder cannot be found:\n" + dataFolder,
                            "Data folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                catch { }
            };
            var btnMoveDataFolder = mkSmallButton("Move…");
            btnMoveDataFolder.Click += (s, e) => ChooseDataFolderMove();
            RowG(root, ref row, "Data folder:", StretchRowG(txtDataFolder, btnOpenDataFolder, btnMoveDataFolder));
            var dataNote = NoteG(
                "Your licence, settings, API keys and termbases are kept here, and so are your memory banks " +
                "and prompts unless a team folder is set.");
            dataNote.MaximumSize = new Size(UiScale.Pixels(520), 0);
            SpanG(root, ref row, dataNote);

            _lblDataFolderMove = NoteG("");
            _lblDataFolderMove.ForeColor = Color.FromArgb(176, 80, 0);
            _lblDataFolderMove.MaximumSize = new Size(UiScale.Pixels(520), 0);
            _lblDataFolderMove.Visible = false;
            SpanG(root, ref row, _lblDataFolderMove);
            // A move done earlier this session (or a hand edit) takes effect at the
            // next start; until then, moving again would copy the folder still in use.
            var configured = Settings.UserDataPath.ConfiguredDataFolder;
            if (!SamePath(configured, dataFolder))
            {
                _lblDataFolderMove.Text = "From the next start of Trados Studio: " + configured;
                _lblDataFolderMove.Visible = true;
                btnMoveDataFolder.Enabled = false;
            }

            // ─── Team folder ───
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Team folder"), SettingsHelpLinks.TeamFolder));
            var teamNote = NoteG(
                "Share memory banks and the prompt library with colleagues: point everyone's team folder " +
                "at the same folder on your file server. Your licence, settings, API keys and termbases " +
                "stay in your own data folder.");
            teamNote.MaximumSize = new Size(UiScale.Pixels(520), 0);
            SpanG(root, ref row, teamNote);

            _teamFolderPending = Settings.UserDataPath.ConfiguredTeamFolder;
            _txtTeamFolder = new TextBox
            {
                Width = UiScale.Pixels(300),
                ReadOnly = true,
                Text = _teamFolderPending ?? "",
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, UiScale.Pixels(3), UiScale.Pixels(4), UiScale.Pixels(3))
            };
            var btnTeamBrowse = mkSmallButton("Browse…");
            btnTeamBrowse.Click += (s, e) => BrowseTeamFolder();
            var btnTeamClear = mkSmallButton("Clear");
            btnTeamClear.Click += (s, e) =>
            {
                _teamFolderPending = null;
                _copyToTeamFolder = false;
                _txtTeamFolder.Text = "";
                UpdateTeamUsageLogBox();
            };
            RowG(root, ref row, "Team folder:", StretchRowG(_txtTeamFolder, btnTeamBrowse, btnTeamClear));
            SpanG(root, ref row, NoteG("(restart required)"));

            var teamProblem = Supervertaler.Core.SupervertalerPaths.TeamFolderProblem;
            var teamInUse = Supervertaler.Core.SupervertalerPaths.TeamFolder;
            if (teamProblem != null)
            {
                var warn = NoteG("⚠ " + teamProblem);
                warn.ForeColor = Color.FromArgb(176, 80, 0);
                warn.Font = new Font("Segoe UI", UiScale.FontSize(8f), FontStyle.Regular);
                warn.MaximumSize = new Size(UiScale.Pixels(520), 0);
                SpanG(root, ref row, warn);
            }
            else if (teamInUse != null)
            {
                var ok = NoteG("In use: memory banks and prompts come from the team folder.");
                ok.MaximumSize = new Size(UiScale.Pixels(520), 0);
                SpanG(root, ref row, ok);
            }

            // Usage lines to the team folder: each person's own choice, off by default.
            _chkTeamUsageLog = CheckG("Also write my AI usage and costs to the team folder");
            SpanG(root, ref row, _chkTeamUsageLog);
            var usageNote = NoteG(
                "Everyone who can open the team folder can then see who made each AI request (your Windows user name " +
                "and computer name), when, in which mode, with which provider, model and memory bank, and the tokens " +
                "and estimated cost. Prompts, text, API keys and the names of projects, files and clients are never " +
                "written there. This month's requests so far are included.");
            usageNote.MaximumSize = new Size(UiScale.Pixels(520), 0);
            SpanG(root, ref row, usageNote);
            var usageStatus = Core.TeamUsageLog.StatusLine();
            if (usageStatus != null && _settings.AiSettings != null && _settings.AiSettings.TeamUsageLog)
            {
                var st = NoteG(usageStatus);
                st.MaximumSize = new Size(UiScale.Pixels(520), 0);
                if (Core.TeamUsageLog.Problem != null) st.ForeColor = Color.FromArgb(176, 80, 0);
                SpanG(root, ref row, st);
            }

            // ─── Diagnostics ───
            SpanG(root, ref row, SeparatorG());
            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Diagnostics"), SettingsHelpLinks.Diagnostics));
            _chkDiagnosticLogging = CheckG("Enable diagnostic logging");
            tips.SetToolTip(_chkDiagnosticLogging,
                "Writes a detailed debug trace to a log file. Turn it on, reproduce the problem,\n" +
                "then send me the log file. Leave off for normal use.");
            SpanG(root, ref row, _chkDiagnosticLogging);
            SpanG(root, ref row, NoteG("Log file: " + Core.DiagnosticLog.LogFilePath));

            Func<string, Button> mkLogBtn = (txt) => new Button
            {
                Text = txt,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(0, UiScale.Pixels(3), UiScale.Pixels(4), UiScale.Pixels(3)),
                Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(2), UiScale.Pixels(8), UiScale.Pixels(2))
            };
            var btnOpenLogFolder = mkLogBtn("Open log folder");
            btnOpenLogFolder.Click += (s, e) =>
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Core.DiagnosticLog.LogDir);
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + Core.DiagnosticLog.LogDir + "\"");
                }
                catch { }
            };
            var btnOpenLogFile = mkLogBtn("Open log file");
            btnOpenLogFile.Click += (s, e) =>
            {
                try
                {
                    if (System.IO.File.Exists(Core.DiagnosticLog.LogFilePath))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Core.DiagnosticLog.LogFilePath) { UseShellExecute = true });
                    else
                        MessageBox.Show("No log file yet – enable logging, reproduce the issue, then check again.",
                            "Diagnostic log", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { }
            };
            var btnClearLog = mkLogBtn("Clear log");
            btnClearLog.Click += (s, e) => Core.DiagnosticLog.Clear();
            SpanG(root, ref row, FlowG(btnOpenLogFolder, btnOpenLogFile, btnClearLog));

            host.Controls.Add(root);
            page.Controls.Add(host);
        }

        /// <summary>
        /// Builds all TermLens controls inside the given TabPage.
        /// Layout is the same as the original flat form, but relative to the tab page.
        /// </summary>
        private void BuildTermLensTab(TabPage page)
        {
            var host = NewScaledHost();
            host.AutoScroll = false; // the grid fills the middle and scrolls internally

            // === Top section: database path + termbase management ===
            var topGrid = NewFormGrid();
            int tr = 0;

            SpanG(topGrid, ref tr, SettingsHelpLinks.HeadingRow(HeaderG("Database", first: true), SettingsHelpLinks.TermbaseDatabase));

            _btnBrowse = new Button
            {
                Text = "Browse...",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(UiScale.Pixels(4), UiScale.Pixels(3), 0, UiScale.Pixels(3)),
                Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(2), UiScale.Pixels(8), UiScale.Pixels(2))
            };
            _btnBrowse.Click += OnBrowseClick;

            _btnCreateNew = new Button
            {
                Text = "Create New...",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(UiScale.Pixels(4), UiScale.Pixels(3), 0, UiScale.Pixels(3)),
                Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(2), UiScale.Pixels(8), UiScale.Pixels(2))
            };
            _btnCreateNew.Click += OnCreateNewClick;

            _txtTermbasePath = new TextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(250, 250, 250),
                ForeColor = Color.FromArgb(40, 40, 40),
                Margin = new Padding(0, UiScale.Pixels(3), UiScale.Pixels(2), UiScale.Pixels(3))
            };
            var pathHost = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
            pathHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pathHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathHost.Controls.Add(_txtTermbasePath, 0, 0);
            pathHost.Controls.Add(_btnCreateNew, 1, 0);
            pathHost.Controls.Add(_btnBrowse, 2, 0);
            RowG(topGrid, ref tr, "Database file (.db):", pathHost);

            _lblTermbaseInfo = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(UiScale.Pixels(640), 0),
                ForeColor = Color.FromArgb(100, 100, 100),
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                Margin = new Padding(0, UiScale.Pixels(2), 0, UiScale.Pixels(6))
            };
            SpanG(topGrid, ref tr, _lblTermbaseInfo);

            // Termbase management buttons \u2013 AutoSize so labels never clip at any scale.
            Button MakeFlatButton(string text)
            {
                var b = new Button
                {
                    Text = text,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(2), UiScale.Pixels(8), UiScale.Pixels(2)),
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", UiScale.FontSize(8.5f)),
                    ForeColor = Color.FromArgb(80, 80, 80),
                    Margin = new Padding(UiScale.Pixels(2), 0, 0, 0)
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
                return b;
            }

            _btnOpenTermbase = MakeFlatButton("Open");
            _btnOpenTermbase.Click += OnOpenTermbaseClick;
            _btnExport = MakeFlatButton("Export");
            _btnExport.Click += OnExportClick;
            _btnImport = MakeFlatButton("Import");
            _btnImport.Click += OnImportClick;
            var btnImportExternal = MakeFlatButton("Import .sdltb/.ttb\u2026");
            btnImportExternal.Click += OnImportExternalTermbaseClick;
            _btnRemoveTermbase = MakeFlatButton("\u2212 Remove");
            _btnRemoveTermbase.Click += OnRemoveTermbaseClick;
            _btnAddTermbase = MakeFlatButton("+ Add");
            _btnAddTermbase.Click += OnAddTermbaseClick;

            var tbButtonFlow = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                // Down a little, so the buttons' text is level with the label
                // and the filter box's text (it sat 2 px higher at 100%).
                Margin = new Padding(0, UiScale.Pixels(4), 0, 0)
            };
            tbButtonFlow.Controls.AddRange(new Control[]
            {
                _btnOpenTermbase, _btnExport, _btnImport, btnImportExternal, _btnRemoveTermbase, _btnAddTermbase
            });
            _lblTermbasesHeader = new Label
            {
                Text = "Termbases:",
                AutoSize = true,
                ForeColor = Color.FromArgb(80, 80, 80),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, UiScale.Pixels(7), 0, UiScale.Pixels(3))
            };
            // Type-to-filter for a long termbase list: by name or language. It only
            // hides rows; every tick stays as it is and still counts when saved.
            _txtTermbaseFilter = new FilterTextBox
            {
                Cue = "Filter by name or language",
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(UiScale.Pixels(12), UiScale.Pixels(4), UiScale.Pixels(6), UiScale.Pixels(2))
            };
            _txtTermbaseFilter.TextChanged += (s, ev) => ApplyTermbaseFilter();
            _txtTermbaseFilter.MoveToResults += (s, ev) => FocusFirstVisibleTermbase();
            _lblTermbaseFilterCount = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(110, 110, 110),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, UiScale.Pixels(7), UiScale.Pixels(8), UiScale.Pixels(3))
            };
            var tbHeaderHost = new TableLayoutPanel
            {
                ColumnCount = 4,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
            tbHeaderHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tbHeaderHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            tbHeaderHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tbHeaderHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tbHeaderHost.Controls.Add(_lblTermbasesHeader, 0, 0);
            tbHeaderHost.Controls.Add(_txtTermbaseFilter, 1, 0);
            tbHeaderHost.Controls.Add(_lblTermbaseFilterCount, 2, 0);
            tbHeaderHost.Controls.Add(tbButtonFlow, 3, 0);
            SpanG(topGrid, ref tr, tbHeaderHost);

            _dgvTermbases = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                ReadOnly = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackgroundColor = Color.FromArgb(250, 250, 250),
                Font = new Font("Segoe UI", 8.5f),
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                EnableHeadersVisualStyles = false
            };
            _dgvTermbases.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(240, 240, 240),
                ForeColor = Color.FromArgb(50, 50, 50),
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                SelectionBackColor = Color.FromArgb(240, 240, 240),
                SelectionForeColor = Color.FromArgb(50, 50, 50)
            };
            _dgvTermbases.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(250, 250, 250),
                ForeColor = Color.FromArgb(40, 40, 40),
                SelectionBackColor = Color.FromArgb(220, 235, 252),
                SelectionForeColor = Color.FromArgb(40, 40, 40)
            };
            // Columns
            // The tick-box columns and Terms get their width from their header
            // text, measured by the grid in the header's own font
            // (FitNarrowColumns) - so they are right at any display scaling.
            // They used to have fixed widths in pixels (80, 80, 90, 56, 56, 80),
            // which nothing scales: at 250% the headers read "Re...", "W...",
            // "Pro..." and "Te...". Never give these a pixel Width again.
            // MinimumWidth keeps a short header ("CS", "AI") easy to click.
            // Not AutoSizeMode.ColumnHeader: with that the grid measures the
            // headers again for every row added, 0.4 s at 1,000 termbases.
            var colRead = new DataGridViewCheckBoxColumn
            {
                Name = "colRead",
                HeaderText = "Read",
                MinimumWidth = UiScale.Pixels(36),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ToolTipText = "Click header to select/deselect all"
            };
            var colWrite = new DataGridViewCheckBoxColumn
            {
                Name = "colWrite",
                HeaderText = "Write",
                MinimumWidth = UiScale.Pixels(36),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ToolTipText = "Click header to select/deselect all"
            };
            var colProject = new DataGridViewCheckBoxColumn
            {
                Name = "colProject",
                HeaderText = "Project",
                MinimumWidth = UiScale.Pixels(36),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ToolTipText = "Mark as project termbase (shown in pink). Click header to clear."
            };
            var colCS = new DataGridViewCheckBoxColumn
            {
                Name = "colCS",
                HeaderText = "CS",
                MinimumWidth = UiScale.Pixels(36),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ToolTipText = "Case-sensitive matching for this termbase."
            };
            var colAi = new DataGridViewCheckBoxColumn
            {
                Name = "colAi",
                HeaderText = "AI",
                MinimumWidth = UiScale.Pixels(36),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ToolTipText = "Send this termbase's terms to the AI (Chat, AutoPrompt, batch operations). Click header to select/deselect all."
            };
            var colName = new DataGridViewTextBoxColumn
            {
                Name = "colName",
                HeaderText = "Termbase",
                ReadOnly = true,
                FillWeight = 40
            };
            var colTermCount = new DataGridViewTextBoxColumn
            {
                Name = "colTermCount",
                HeaderText = "Terms",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    Alignment = DataGridViewContentAlignment.MiddleRight
                }
            };
            var colLanguages = new DataGridViewTextBoxColumn
            {
                Name = "colLanguages",
                HeaderText = "Languages",
                ReadOnly = true,
                FillWeight = 20
            };
            _dgvTermbases.Columns.AddRange(new DataGridViewColumn[]
            {
                colRead, colWrite, colProject, colCS, colAi, colName, colTermCount, colLanguages
            });
            // If the list's fonts change later, fit again.
            _dgvTermbases.FontChanged += (s, ev) => FitNarrowColumns();
            _dgvTermbases.ColumnHeadersDefaultCellStyleChanged += (s, ev) => FitNarrowColumns();

            // Enforce radio-button behaviour on the Project column (only one can be project)
            _dgvTermbases.CellContentClick += OnGridCellContentClick;

            // Click column header to select/deselect all checkboxes in that column
            _dgvTermbases.ColumnHeaderMouseClick += OnColumnHeaderMouseClick;

            // Double-click a termbase row to open the Termbase Editor
            _dgvTermbases.CellDoubleClick += OnGridCellDoubleClick;

            // Right-click context menu for termbase rows
            var termbaseContextMenu = new ContextMenuStrip();
            var renameMenuItem = new ToolStripMenuItem("Rename");
            renameMenuItem.ShortcutKeyDisplayString = "F2";
            renameMenuItem.Click += (s, ev) =>
            {
                if (_dgvTermbases.SelectedRows.Count > 0)
                {
                    var rowIndex = _dgvTermbases.SelectedRows[0].Index;
                    if (rowIndex >= 0 && IsDatabaseRow(_dgvTermbases.Rows[rowIndex]))
                        RenameTermbase(rowIndex);
                }
            };
            var openMenuItem = new ToolStripMenuItem("Open in Editor");
            openMenuItem.Click += (s, ev) => OnOpenTermbaseClick(s, ev);
            termbaseContextMenu.Items.Add(openMenuItem);
            termbaseContextMenu.Items.Add(renameMenuItem);
            _dgvTermbases.ContextMenuStrip = termbaseContextMenu;
            _dgvTermbases.CellMouseDown += (s, ev) =>
            {
                if (ev.Button == MouseButtons.Right && ev.RowIndex >= 0 && IsDatabaseRow(_dgvTermbases.Rows[ev.RowIndex]))
                {
                    _dgvTermbases.ClearSelection();
                    _dgvTermbases.Rows[ev.RowIndex].Selected = true;
                }
            };

            // === Bottom section: options ===
            var bottomGrid = NewFormGrid();
            bottomGrid.Dock = DockStyle.Bottom;
            int br = 0;

            SpanG(bottomGrid, ref br, SeparatorG());

            _chkAutoLoad = CheckG("Automatically load database when Trados Studio starts");
            SpanG(bottomGrid, ref br, _chkAutoLoad);

            _chkCaseSensitive = CheckG("Enable case-sensitive matching globally");
            SpanG(bottomGrid, ref br, _chkCaseSensitive);

            _chkAdaptCasing = CheckG("Adapt term capitalisation to the segment");
            SpanG(bottomGrid, ref br, _chkAdaptCasing);

            Label UnitLabel(string t) => new Label
            {
                Text = t,
                AutoSize = true,
                ForeColor = Color.FromArgb(100, 100, 100),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(UiScale.Pixels(4), UiScale.Pixels(7), 0, 0)
            };

            _nudFontSize = new NumericUpDown
            {
                Width = UiScale.Pixels(90),
                Anchor = AnchorStyles.Left,
                Minimum = 7,
                Maximum = 16,
                DecimalPlaces = 1,
                Increment = 0.5m,
                Value = (decimal)_settings.PanelFontSize,
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            RowG(bottomGrid, ref br, "Panel font size:", FlowG(_nudFontSize, UnitLabel("pt")));

            _cboShortcutStyle = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            _cboShortcutStyle.Items.Add("Sequential (Alt+45 = term 45)");
            _cboShortcutStyle.Items.Add("Repeated digit (Alt+55, Alt+66, etc.)");
            _cboShortcutStyle.SelectedIndex = _settings.TermShortcutStyle == "repeated" ? 1 : 0;
            RowG(bottomGrid, ref br, "Term shortcuts:", _cboShortcutStyle);

            _cboPopupKey = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            _cboPopupKey.Items.Add("Alt+L");
            _cboPopupKey.Items.Add("Ctrl tap (press and release Ctrl on its own)");
            _cboPopupKey.Items.Add("Both");
            switch ((_settings.TermLensPopupKey ?? "").Trim().ToLowerInvariant())
            {
                case "ctrltap": _cboPopupKey.SelectedIndex = 1; break;
                case "both": _cboPopupKey.SelectedIndex = 2; break;
                default: _cboPopupKey.SelectedIndex = 0; break;
            }
            _nudChordDelay = new NumericUpDown
            {
                Width = UiScale.Pixels(95),
                Anchor = AnchorStyles.Left,
                Minimum = 300,
                Maximum = 3000,
                Increment = 100,
                Value = Math.Max(300, Math.Min(3000, _settings.ChordDelayMs)),
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            RowG(bottomGrid, ref br, "Shortcut delay:", FlowG(_nudChordDelay, UnitLabel("ms")));
            RowG(bottomGrid, ref br, "TermLens popup key:", _cboPopupKey);

            _cboSuffixTolerant = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            _cboSuffixTolerant.Items.Add("Auto (on for Korean / Japanese)");
            _cboSuffixTolerant.Items.Add("Always on");
            _cboSuffixTolerant.Items.Add("Always off");
            switch ((_settings.SuffixTolerantMatching ?? "auto").Trim().ToLowerInvariant())
            {
                case "on": _cboSuffixTolerant.SelectedIndex = 1; break;
                case "off": _cboSuffixTolerant.SelectedIndex = 2; break;
                default: _cboSuffixTolerant.SelectedIndex = 0; break;
            }
            RowG(bottomGrid, ref br, "Particle matching:", _cboSuffixTolerant);

            var tips = new ToolTip();
            tips.SetToolTip(_btnOpenTermbase, "Open the selected termbase in the built-in termbase editor.");
            tips.SetToolTip(_btnExport,
                "Export all terms from the selected termbase. Pick the format in the save dialog:\n\n" +
                "  .tsv   – tab-separated; the one that re-imports here unchanged.\n" +
                "  .xml   – MultiTerm XML; convert to a Trados termbase with Glossary\n" +
                "           Converter, or import it in MultiTerm.\n" +
                "  .tbx   – the ISO standard; MultiTerm and most other CAT tools read it.\n\n" +
                "Supervertaler cannot write .sdltb or .ttb directly, so the last two need\n" +
                "one conversion step outside the plugin.");
            tips.SetToolTip(_btnImport,
                "Import terms from a tab-separated (.tsv) file into the selected termbase.");
            tips.SetToolTip(btnImportExternal,
                "Copy terms OUT of a Trados termbase (.sdltb or .ttb) INTO a Supervertaler termbase.\n" +
                "You choose the language pair, whether to create a new Supervertaler termbase or add\n" +
                "to an existing one, and which of the Trados fields map to definition, domain, notes\n" +
                "and so on.\n\n" +
                "This is a one-way copy: the Trados termbase is read only and is never modified.");
            tips.SetToolTip(_btnRemoveTermbase,
                "Remove the selected termbase from the database.\nThe termbase and its terms will be permanently deleted.");
            tips.SetToolTip(_btnAddTermbase, "Add a new termbase to the database.");
            tips.SetToolTip(_cboShortcutStyle,
                "Sequential: type the term number digit by digit (short delay).\n" +
                "Repeated digit: press the same key multiple times (no delay).");
            tips.SetToolTip(_cboPopupKey,
                "Which key opens the floating TermLens popup.\n\n" +
                "Alt+L: the default.\n" +
                "Ctrl tap: press and release Ctrl on its own, as in memoQ. Alt+L then does nothing.\n" +
                "Both: either one.\n\n" +
                "If you run a macro or text-expander tool (AutoHotkey, PhraseExpress, Wispr Flow\n" +
                "and the like) whose shortcuts use Ctrl, Alt+L is the safer choice: such a tool can\n" +
                "swallow the letter of its Ctrl shortcut, and what is left can look like a tap.\n" +
                "Supervertaler filters out most of these, but not every one.");
            tips.SetToolTip(_nudChordDelay,
                "How long the system waits for the next digit in Sequential mode (in milliseconds).\n" +
                "Increase if you need more time between keystrokes. Only applies to Sequential mode.");
            tips.SetToolTip(_chkCaseSensitive,
                "When checked, terms only match if the case matches exactly.\n" +
                "Individual termbases can override this using the Case column above.");
            tips.SetToolTip(_chkAdaptCasing,
                "Display and insert target terms with the capitalisation of the source\n" +
                "occurrence in the segment, not the capitalisation stored in the termbase.\n" +
                "A term stored as “More preferably” shows as “more preferably” when the\n" +
                "segment has it lower-case mid-sentence, and vice versa at sentence start.\n" +
                "Acronyms and mixed-case terms (MRI, pH) are never changed.");
            tips.SetToolTip(_cboSuffixTolerant,
                "For Korean / Japanese, grammatical particles attach to nouns with no space.\n" +
                "When active, a term still matches when the segment word has a trailing particle\n" +
                "(값 matches 값으로), and adding a term keeps your exact selection instead of\n" +
                "expanding to the whole word.\n" +
                "Auto: on when the source language is Korean or Japanese.");

            // === Grid (fills the middle) ===
            var gridPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(0, UiScale.Pixels(4), 0, UiScale.Pixels(4)),
                BackColor = Color.White
            };
            gridPanel.Controls.Add(_dgvTermbases);

            // Assemble inside the scaled host: grid fills, options dock bottom,
            // database section docks top. (Add Fill first so the docked edges win.)
            host.Controls.Add(gridPanel);
            host.Controls.Add(bottomGrid);
            host.Controls.Add(topGrid);
            page.Controls.Add(host);
        }

        private void BuildBackupTab(TabPage page)
        {
            var host = NewScaledHost();
            var root = NewFormGrid();
            int row = 0;

            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Back up and restore your Supervertaler settings", first: true), SettingsHelpLinks.BackupExportImport));

            SpanG(root, ref row, new Label
            {
                Text = "Export your settings to a file so you can restore them later – for example " +
                       "before upgrading the plugin, or to transfer your setup to another machine.\n\n" +
                       "The settings file contains all your plugin configuration: termbase paths, " +
                       "toggle states, font size, shortcut preferences, AI provider keys, model " +
                       "selections, and prompt configuration.",
                AutoSize = true,
                MaximumSize = new Size(UiScale.Pixels(560), 0),
                ForeColor = SvLabelColor,
                Margin = new Padding(0, 0, 0, UiScale.Pixels(10))
            });

            Button BackupButton(string text)
            {
                var b = new Button
                {
                    Text = text,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    FlatStyle = FlatStyle.System,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(0, UiScale.Pixels(4), 0, UiScale.Pixels(4)),
                    Padding = new Padding(UiScale.Pixels(10), UiScale.Pixels(3), UiScale.Pixels(10), UiScale.Pixels(3))
                };
                return b;
            }
            Label BackupHint(string text) => new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = Color.FromArgb(100, 100, 100),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(UiScale.Pixels(10), UiScale.Pixels(9), 0, 0)
            };

            var btnExport = BackupButton("Export Settings...");
            btnExport.Click += OnExportSettingsClick;
            PairG(root, ref row, btnExport, BackupHint("Save a copy of your current settings to a JSON file."));

            var btnImport = BackupButton("Import Settings...");
            btnImport.Click += OnImportSettingsClick;
            PairG(root, ref row, btnImport, BackupHint("Restore settings from a previously exported file."));

            SpanG(root, ref row, SettingsHelpLinks.HeadingRow(HeaderG("Settings file location:"), SettingsHelpLinks.BackupFileLocation));

            var txtPath = new TextBox
            {
                Text = TermLensSettings.SettingsFilePath,
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(245, 245, 245),
                ForeColor = Color.FromArgb(60, 60, 60),
                Font = new Font("Consolas", UiScale.FontSize(8.5f)),
                Margin = new Padding(0, UiScale.Pixels(3), 0, UiScale.Pixels(3))
            };
            SpanG(root, ref row, txtPath);

            var lnkOpenFolder = new LinkLabel
            {
                Text = "Open settings folder",
                AutoSize = true,
                Margin = new Padding(0, UiScale.Pixels(4), 0, 0)
            };
            lnkOpenFolder.LinkClicked += (s, e) =>
            {
                var folder = Path.GetDirectoryName(TermLensSettings.SettingsFilePath);
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    System.Diagnostics.Process.Start("explorer.exe", folder);
            };
            SpanG(root, ref row, lnkOpenFolder);

            host.Controls.Add(root);
            page.Controls.Add(host);
        }

        private void OnGridCellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.ColumnIndex < 0 || e.RowIndex < 0) return;

            var colName = _dgvTermbases.Columns[e.ColumnIndex].Name;

            // Prevent toggling Write/Project/Case for MultiTerm rows (read-only)
            if (!IsDatabaseRow(_dgvTermbases.Rows[e.RowIndex]) && (colName == "colWrite" || colName == "colProject" || colName == "colCS"))
            {
                _dgvTermbases.CommitEdit(DataGridViewDataErrorContexts.Commit);
                _dgvTermbases.Rows[e.RowIndex].Cells[colName].Value = false;
                return;
            }

            // Warn-once when a non-matching termbase is being assigned as Write
            // or Project. We only check the database termbases (rows tagged
            // TermbaseInfo); MultiTerm rows already short-circuit above. Untick removes the
            // confirmation so a re-tick re-asks. Read column is exempt –
            // there's no harm in *reading* a non-matching termbase, only in
            // writing into it.
            if ((colName == "colWrite" || colName == "colProject")
                && _dgvTermbases.Rows[e.RowIndex].Tag is TermbaseInfo tb)   // by Tag: survives sorting
            {
                _dgvTermbases.CommitEdit(DataGridViewDataErrorContexts.Commit);
                var clicked = _dgvTermbases.Rows[e.RowIndex].Cells[colName].Value as bool? ?? false;

                if (clicked)
                {
                    if (!ConfirmWriteToNonMatchingTermbase(tb, colName))
                    {
                        // User cancelled – revert the tick.
                        _dgvTermbases.Rows[e.RowIndex].Cells[colName].Value = false;
                        _dgvTermbases.RefreshEdit();
                        return;
                    }
                }
                else
                {
                    // Unticking removes the override so a future re-tick re-asks.
                    if (_settings.ConfirmedNonMatchingWriteTermbaseNames != null && tb?.Name != null)
                    {
                        _settings.ConfirmedNonMatchingWriteTermbaseNames.RemoveAll(
                            n => string.Equals(n, tb.Name, StringComparison.Ordinal));
                    }
                }
            }

            // Radio-button enforcement for Project column only (only one can be project)
            // Write column allows multiple selections – terms are inserted into all write targets.
            if (colName == "colProject")
            {
                var clicked = _dgvTermbases.Rows[e.RowIndex].Cells[colName].Value as bool? ?? false;

                if (clicked)
                {
                    // Radio-button: uncheck all other rows in this column
                    foreach (DataGridViewRow row in _dgvTermbases.Rows)
                    {
                        if (row.Index != e.RowIndex)
                            row.Cells[colName].Value = false;
                    }
                }
            }
        }

        /// <summary>
        /// Whether the termbase is eligible to be auto-ticked by a bulk
        /// "tick-all Write" header click. Non-matching termbases that the
        /// user hasn't already confirmed are skipped – the user has to tick
        /// them individually so the per-termbase confirm dialog can ask.
        /// </summary>
        private bool IsTermbaseEligibleForBulkWriteTick(TermbaseInfo tb)
        {
            if (tb == null) return false;
            if (string.IsNullOrEmpty(_projectSourceLanguage)) return true;

            var direction = LanguageUtils.CompareTermbaseDirection(
                _projectSourceLanguage, tb.SourceLang, tb.TargetLang);
            if (direction != LanguageUtils.TermbaseDirection.Unrelated) return true;

            return !string.IsNullOrEmpty(tb.Name)
                && _settings.ConfirmedNonMatchingWriteTermbaseNames != null
                && _settings.ConfirmedNonMatchingWriteTermbaseNames.Contains(tb.Name, StringComparer.Ordinal);
        }

        /// <summary>
        /// Shows a confirm dialog when the user ticks Write or Project on a
        /// termbase whose declared language pair doesn't match the active
        /// project (the <see cref="LanguageUtils.TermbaseDirection.Unrelated"/>
        /// case from <see cref="LanguageUtils.CompareTermbaseDirection"/>).
        /// Returns <c>true</c> if the tick should proceed (no project loaded,
        /// language pair matches, or the user already confirmed for this
        /// termbase, or the user clicks Yes), <c>false</c> if it should be
        /// reverted.
        ///
        /// Pre-v4.19.58 the user could silently tick Write or Project on a
        /// non-matching termbase and the AI / Quick-Add paths would happily
        /// write terms into it without questioning – v4.19.56 stopped the
        /// per-write *inversion* of unrelated termbases, but writing the
        /// wrong-language terms into them was still possible. This dialog
        /// catches the mistake at tick-time. Confirmations persist across
        /// sessions in <see cref="TermLensSettings.ConfirmedNonMatchingWriteTermbaseNames"/>.
        /// </summary>
        private bool ConfirmWriteToNonMatchingTermbase(TermbaseInfo tb, string colName)
        {
            // No project loaded → can't compare → don't warn.
            if (string.IsNullOrEmpty(_projectSourceLanguage)) return true;
            if (tb == null) return true;

            var direction = LanguageUtils.CompareTermbaseDirection(
                _projectSourceLanguage, tb.SourceLang, tb.TargetLang);
            if (direction != LanguageUtils.TermbaseDirection.Unrelated) return true;

            // Already confirmed for this termbase – don't nag.
            if (!string.IsNullOrEmpty(tb.Name)
                && _settings.ConfirmedNonMatchingWriteTermbaseNames != null
                && _settings.ConfirmedNonMatchingWriteTermbaseNames.Contains(tb.Name, StringComparer.Ordinal))
            {
                return true;
            }

            var role = colName == "colProject" ? "the Project termbase" : "a Write termbase";
            var projShort = LanguageUtils.ShortenLanguageName(_projectSourceLanguage) ?? _projectSourceLanguage;
            var tbDir = $"{LanguageUtils.ShortenLanguageName(tb.SourceLang) ?? tb.SourceLang} → " +
                        $"{LanguageUtils.ShortenLanguageName(tb.TargetLang) ?? tb.TargetLang}";

            var msg =
                $"“{tb.Name}” is a {tbDir} termbase, but the active project's source " +
                $"language is {projShort}.\n\n" +
                $"Setting it as {role} means new terms added during this project will be written " +
                "into a termbase whose language pair doesn't match.\n\n" +
                "This is occasionally intentional (multilingual or global termbases, bootstrapping " +
                "a new direction) – tick “Yes” to continue. The plugin will remember this " +
                "choice for this termbase and won't ask again until you untick the box.";

            var result = MessageBox.Show(this, msg,
                "Supervertaler – Termbase language pair doesn't match project",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);

            if (result != DialogResult.Yes) return false;

            if (_settings.ConfirmedNonMatchingWriteTermbaseNames == null)
                _settings.ConfirmedNonMatchingWriteTermbaseNames = new List<string>();
            if (!string.IsNullOrEmpty(tb.Name)
                && !_settings.ConfirmedNonMatchingWriteTermbaseNames.Contains(tb.Name, StringComparer.Ordinal))
            {
                _settings.ConfirmedNonMatchingWriteTermbaseNames.Add(tb.Name);
            }
            return true;
        }

        // A row of a Supervertaler (database) termbase, as opposed to a read-only
        // MultiTerm one. Judged by the row's Tag, never by its position: the user
        // can sort the grid by a column, and then MultiTerm rows are no longer the
        // ones after _termbases.Count.
        private static bool IsDatabaseRow(DataGridViewRow row) => row.Tag is TermbaseInfo;

        // A Trados termbase the open document cannot use (no index for one of its
        // languages). Its Read and AI boxes are locked; bulk ticks pass it by.
        private static bool IsNotReadRow(DataGridViewRow row)
            => row.Tag is MultiTermTermbaseInfo mt && mt.LoadMode == MultiTermLoadMode.NotRead;

        private void OnColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            var col = _dgvTermbases.Columns[e.ColumnIndex];
            if (col.Name != "colRead" && col.Name != "colWrite" && col.Name != "colProject" && col.Name != "colAi")
                return;

            if (_dgvTermbases.Rows.Count == 0) return;

            // While the list is filtered, ticking or unticking a whole column acts
            // on the rows the user can see, never on ones the filter hides.

            // For Write/Project, skip MultiTerm rows (they're read-only)
            bool skipMultiTerm = col.Name == "colWrite" || col.Name == "colProject";

            if (col.Name == "colProject")
            {
                // Project is radio-button style – header click clears the selection
                foreach (var row in TermbaseGridFilter.BulkTargets(_dgvTermbases))
                {
                    if (skipMultiTerm && !IsDatabaseRow(row)) continue;
                    row.Cells[col.Name].Value = false;
                }
            }
            else
            {
                // Toggle: if all are checked → uncheck all, otherwise check all
                bool allChecked = true;
                foreach (var row in TermbaseGridFilter.BulkTargets(_dgvTermbases))
                {
                    if (skipMultiTerm && !IsDatabaseRow(row)) continue;
                    if (IsNotReadRow(row)) continue;
                    if (!(row.Cells[col.Name].Value as bool? ?? false))
                    {
                        allChecked = false;
                        break;
                    }
                }

                bool newValue = !allChecked;
                foreach (var row in TermbaseGridFilter.BulkTargets(_dgvTermbases))
                {
                    if (skipMultiTerm && !IsDatabaseRow(row)) continue;
                    if (IsNotReadRow(row)) continue;

                    // Skip non-matching termbases when bulk-ticking Write –
                    // each one needs explicit per-termbase confirmation, not a
                    // hidden bulk override. Already-confirmed ones flow
                    // through normally. Unticking is unconditional.
                    if (newValue && col.Name == "colWrite" && row.Tag is TermbaseInfo tb)   // by Tag: survives sorting
                    {
                        if (!IsTermbaseEligibleForBulkWriteTick(tb))
                            continue;
                    }

                    row.Cells[col.Name].Value = newValue;
                }
            }

            _dgvTermbases.RefreshEdit();
        }

        private void OnGridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;

            // Don't open editor for MultiTerm rows (read-only)
            if (!IsDatabaseRow(_dgvTermbases.Rows[e.RowIndex])) return;

            // Don't open editor when double-clicking checkbox columns
            var colName = _dgvTermbases.Columns[e.ColumnIndex].Name;
            if (colName == "colRead" || colName == "colWrite" || colName == "colProject" || colName == "colCS" || colName == "colAi")
                return;

            OpenTermbaseEditor(e.RowIndex);
        }

        private void OnOpenTermbaseClick(object sender, EventArgs e)
        {
            if (_dgvTermbases.SelectedRows.Count == 0)
            {
                MessageBox.Show("Select a termbase to open.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            OpenTermbaseEditor(_dgvTermbases.SelectedRows[0].Index);
        }

        private void OpenTermbaseEditor(int rowIndex)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                MessageBox.Show("Please select or create a database file first.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selected = _dgvTermbases.Rows[rowIndex].Tag as TermbaseInfo;
            if (selected == null) return;

            using (var editor = new TermbaseEditorDialog(dbPath, selected))
            {
                editor.ShowDialog(this);
            }

            // Refresh the list – term counts may have changed
            UpdateTermbaseInfo(dbPath);
            PopulateTermbaseList(dbPath);
        }


        private void PopulateFromSettings()
        {
            _txtTermbasePath.Text = _settings.TermbasePath ?? "";
            _chkAutoLoad.Checked = _settings.AutoLoadOnStartup;
            _chkCaseSensitive.Checked = _settings.CaseSensitiveMatching;
            _chkAdaptCasing.Checked = _settings.AdaptTermCasing;
            _chkUsageStats.Checked = _settings.UsageStatisticsEnabled;
            _chkTeamUsageLog.Checked = _settings.AiSettings != null && _settings.AiSettings.TeamUsageLog;
            UpdateTeamUsageLogBox();
            _chkSuperSearchInTab.Checked = _settings.SuperSearchInAssistantTab;
            _chkMatchesTab.Checked = _settings.MatchesInAssistantTab;
            _chkStampProject.Checked = _settings.StampStudioTmProject;
            _chkStampClient.Checked = _settings.StampStudioTmClient;
            _chkDiagnosticLogging.Checked = _settings.DiagnosticLogging;
            _nudFontSize.Value = Math.Max(_nudFontSize.Minimum, Math.Min(_nudFontSize.Maximum, (decimal)_settings.PanelFontSize));
            var curScaleText = ((int)Math.Round(_settings.UiScaleFactor * 100)) + "%";
            var scaleIdx = _cboUiScale.Items.IndexOf(curScaleText);
            _cboUiScale.SelectedIndex = scaleIdx >= 0 ? scaleIdx : 0;
            UpdateTermbaseInfo(_settings.TermbasePath);
            PopulateTermbaseList(_settings.TermbasePath);

            // AI settings
            _aiSettingsPanel.PopulateFromSettings(_settings.AiSettings);
            _groupShareSettingsPanel.PopulateFromSettings(_settings);

            PopulatePrompts();
        }

        /// <summary>
        /// The parts of this window that belong to the open project, read again: the termbase list and the active
        /// prompts. Used after a job profile was applied from this window.
        /// </summary>
        private void PopulateProjectChoices()
        {
            PopulateTermbaseList(_txtTermbasePath.Text);
            PopulatePrompts();
        }

        private void PopulatePrompts()
        {
            // Prompts – pass per-project active prompt if available
            string projectActivePrompt = null;
            string projectActiveProofreadPrompt = null;
            string projectActiveRevisePrompt = null;
            var projPath = TermLensEditorViewPart.GetCurrentProjectPath();
            if (!string.IsNullOrEmpty(projPath))
            {
                var ps = ProjectSettings.Load(projPath);
                if (ps != null && !string.IsNullOrEmpty(ps.ActivePromptPath))
                    projectActivePrompt = ps.ActivePromptPath;
                if (ps != null && !string.IsNullOrEmpty(ps.ActiveProofreadPromptPath))
                    projectActiveProofreadPrompt = ps.ActiveProofreadPromptPath;
                if (ps != null && !string.IsNullOrEmpty(ps.ActiveRevisePromptPath))
                    projectActiveRevisePrompt = ps.ActiveRevisePromptPath;
            }
            _promptManagerPanel.PopulateFromSettings(_settings.AiSettings, _promptLibrary, projectActivePrompt,
                projectActiveProofreadPrompt, projectActiveRevisePrompt);
        }

        private void OnBrowseClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Select Supervertaler database";
                dlg.Filter = "Supervertaler database (*.db)|*.db|All files (*.*)|*.*";
                dlg.FilterIndex = 1;

                var current = _txtTermbasePath.Text;
                if (!string.IsNullOrEmpty(current) && File.Exists(current))
                    dlg.InitialDirectory = Path.GetDirectoryName(current);

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtTermbasePath.Text = dlg.FileName;
                    UpdateTermbaseInfo(dlg.FileName);
                    PopulateTermbaseList(dlg.FileName);
                }
            }
        }

        private void UpdateTermbaseInfo(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                _lblTermbaseInfo.Text = string.IsNullOrEmpty(path)
                    ? "No database selected."
                    : "File not found.";
                _lblTermbaseInfo.ForeColor = Color.FromArgb(160, 160, 160);
                return;
            }

            try
            {
                using (var reader = new TermbaseReader(path))
                {
                    if (!reader.Open())
                    {
                        _lblTermbaseInfo.Text = $"Could not open: {reader.LastError}";
                        _lblTermbaseInfo.ForeColor = Color.FromArgb(180, 60, 60);
                        return;
                    }

                    var termbases = reader.GetTermbases();
                    int total = 0;
                    foreach (var tb in termbases) total += tb.TermCount;

                    _lblTermbaseInfo.Text = termbases.Count == 1
                        ? $"\u2713  {termbases[0].Name}  \u2013  {total:N0} terms  ({LanguageUtils.ShortenLanguageName(termbases[0].SourceLang)} \u2192 {LanguageUtils.ShortenLanguageName(termbases[0].TargetLang)})"
                        : $"\u2713  {termbases.Count} termbases, {total:N0} terms total";

                    _lblTermbaseInfo.ForeColor = Color.FromArgb(30, 130, 60);
                }
            }
            catch
            {
                _lblTermbaseInfo.Text = "Error reading database.";
                _lblTermbaseInfo.ForeColor = Color.FromArgb(180, 60, 60);
            }
        }

        private void PopulateTermbaseList(string path)
        {
            _dgvTermbases.Rows.Clear();
            _termbases.Clear();
            _multiTermInfos.Clear();

            // AI inclusion ("AI" column) is stored as an opt-in disable list, shared by
            // Supervertaler termbases (by Id) and MultiTerm termbases (by SyntheticId).
            var disabledAi = new HashSet<long>(
                _settings.AiSettings?.DisabledAiTermbaseIds ?? new List<long>());
            // MultiTerm termbases are opt-in for AI: ticked only when explicitly enabled.
            var enabledAiMt = new HashSet<long>(
                _settings.AiSettings?.EnabledAiMultiTermIds ?? new List<long>());

            // Load Supervertaler termbases from the .db file
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    using (var reader = new TermbaseReader(path))
                    {
                        if (reader.Open())
                        {
                            _termbases = reader.GetTermbases();
                            var disabled = new HashSet<long>(_settings.DisabledTermbaseIds ?? new List<long>());
                            var writeIds = new HashSet<long>(_settings.WriteTermbaseIds ?? new List<long>());

                            // Shown by name, whatever their stored priority: GetTermbases
                            // orders by ranking first, so a termbase just added went to
                            // the bottom of the list. Only the display is sorted; rows are
                            // found by their Tag, never by position.
                            foreach (var tb in _termbases.OrderBy(t => t.Name ?? "", StringComparer.CurrentCultureIgnoreCase))
                            {
                                bool isRead = !disabled.Contains(tb.Id);
                                bool isWrite = writeIds.Contains(tb.Id);
                                bool isProject = tb.Id == _settings.ProjectTermbaseId;
                                bool isCaseSensitive = tb.CaseSensitive == 1;
                                bool isAi = !disabledAi.Contains(tb.Id);
                                int rowIdx = _dgvTermbases.Rows.Add(
                                    isRead,
                                    isWrite,
                                    isProject,
                                    isCaseSensitive,
                                    isAi,
                                    tb.Name,
                                    tb.TermCount.ToString("N0"),
                                    $"{LanguageUtils.ShortenLanguageName(tb.SourceLang)} \u2192 {LanguageUtils.ShortenLanguageName(tb.TargetLang)}");
                                _dgvTermbases.Rows[rowIdx].Tag = tb;
                            }
                        }
                    }
                }
                catch
                {
                    // If we can't read the DB, just leave the Supervertaler rows empty
                }
            }

            // Add MultiTerm termbases from the active Trados project
            var mtInfos = TermLensEditorViewPart.GetMultiTermInfosForSettings();
            if (mtInfos != null)
                _multiTermInfos = mtInfos;

            if (_multiTermInfos.Count > 0)
            {
                var disabledMtIds = new HashSet<long>(_settings.DisabledMultiTermIds ?? new List<long>());

                foreach (var info in _multiTermInfos)
                {
                    bool notRead = info.LoadMode == MultiTermLoadMode.NotRead;
                    // A termbase the open document cannot use shows unticked: a tick
                    // would claim it is read. Its stored ticks are kept as they are
                    // (see SaveSettings) - they apply to documents in its languages.
                    bool isRead = !notRead && !disabledMtIds.Contains(info.SyntheticId);
                    bool isAiMt = !notRead && enabledAiMt.Contains(info.SyntheticId);
                    var langText = notRead ? "Not read (hover for why)"
                        : !string.IsNullOrEmpty(info.SourceIndexName)
                        && !string.IsNullOrEmpty(info.TargetIndexName)
                        ? $"{info.SourceIndexName} \u2192 {info.TargetIndexName}"
                        : info.LoadMode == MultiTermLoadMode.Failed ? "Failed to load" : "";

                    // Label by actual file format – .sdltb (MultiTerm, Studio 2024)
                    // or .ttb (SQLite, Studio 2026). The subsystem is named
                    // "MultiTerm" for historical reasons but handles both.
                    var ext = System.IO.Path.GetExtension(info.FilePath ?? "").ToLowerInvariant();
                    var fmtLabel = string.IsNullOrEmpty(ext) ? "[Trados]" : $"[{ext}]";

                    int rowIdx = _dgvTermbases.Rows.Add(
                        isRead,     // Read
                        false,      // Write (always disabled for Trados termbases)
                        false,      // Project (always disabled for Trados termbases)
                        false,      // CS (always disabled for Trados termbases)
                        isAiMt,     // AI (Trados termbases CAN be sent to the AI)
                        $"{info.Name} {fmtLabel}",
                        info.TermCount.ToString("N0"),
                        langText);

                    // Style MultiTerm rows with a light green tint
                    var row = _dgvTermbases.Rows[rowIdx];
                    row.Tag = info;
                    row.Cells["colWrite"].ReadOnly = true;
                    row.Cells["colProject"].ReadOnly = true;
                    row.Cells["colCS"].ReadOnly = true;
                    row.DefaultCellStyle.BackColor = Color.FromArgb(232, 245, 233);
                    row.DefaultCellStyle.SelectionBackColor = Color.FromArgb(200, 230, 201);
                    if (notRead)
                    {
                        // Attached in Studio but unusable for this document (no index
                        // for one of its languages): greyed, with the reason, so it is
                        // never simply missing from the list.
                        row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
                        row.Cells["colRead"].ReadOnly = true;
                        row.Cells["colAi"].ReadOnly = true;
                        foreach (DataGridViewCell cell in row.Cells)
                            cell.ToolTipText = info.Status + ". If it does hold that language under another " +
                                "name, map it in Studio's Project Settings > Termbases > Language mapping.";
                    }
                }
            }

            FitNarrowColumns();

            // A filter typed before an import, add or remove still applies to the new list.
            ApplyTermbaseFilter();
        }

        /// <summary>
        /// Sets the width of the tick-box columns and of Terms from their text,
        /// in the fonts they are drawn in, so nothing is cut off to "Re..." or
        /// "13,..." at any display scaling. Each tick-box column is as wide as its
        /// header; Terms is as wide as its header or its widest count, whichever
        /// is wider, and never narrower than a seven-digit count (1,234,567).
        /// Termbase and Languages share what is left. Measured once per fill,
        /// however long the list is: the digits of the font are equally wide, so
        /// the longest count is the widest.
        /// </summary>
        private void FitNarrowColumns()
        {
            if (_dgvTermbases == null || _dgvTermbases.Columns["colTermCount"] == null) return;

            var terms = _dgvTermbases.Columns["colTermCount"];
            var widest = 1234567.ToString("N0");
            foreach (DataGridViewRow row in _dgvTermbases.Rows)
            {
                var text = row.Cells[terms.Index].Value as string;
                if (text != null && text.Length > widest.Length) widest = text;
            }
            var style = terms.InheritedStyle;
            terms.MinimumWidth = TextRenderer.MeasureText(widest, style.Font ?? _dgvTermbases.Font,
                Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width
                + style.Padding.Horizontal + UiScale.Pixels(6);

            // Not AutoResizeColumn: it does nothing until the list has a window
            // handle, and the list is first filled before the dialogue is shown.
            foreach (var name in new[] { "colRead", "colWrite", "colProject", "colCS", "colAi", "colTermCount" })
            {
                var col = _dgvTermbases.Columns[name];
                col.Width = Math.Max(col.MinimumWidth, col.HeaderCell.PreferredSize.Width);
            }
        }

        /// <summary>
        /// Shows only the termbases whose name or languages match the filter box.
        /// Rows are hidden, never removed: their ticks are untouched and are saved
        /// with the rest when the user clicks OK.
        /// </summary>
        private void ApplyTermbaseFilter()
        {
            if (_dgvTermbases == null || _txtTermbaseFilter == null) return;
            var r = TermbaseGridFilter.Apply(_dgvTermbases, _txtTermbaseFilter.Text, "colName", "colLanguages",
                new[] { "colRead", "colWrite", "colProject", "colAi" });
            if (r.Shown == r.Total)
                _lblTermbaseFilterCount.Text = "";
            else
                _lblTermbaseFilterCount.Text = $"{r.Shown:N0} of {r.Total:N0}" +
                    (r.HiddenTicked > 0 ? $" – {r.HiddenTicked:N0} hidden still in use" : "");
        }

        private void FocusFirstVisibleTermbase()
        {
            foreach (DataGridViewRow row in _dgvTermbases.Rows)
            {
                if (!row.Visible) continue;
                _dgvTermbases.Focus();
                var col = _dgvTermbases.Columns["colName"];
                _dgvTermbases.CurrentCell = row.Cells[col != null ? col.Index : 0];
                row.Selected = true;
                return;
            }
        }

        private void OnCreateNewClick(object sender, EventArgs e)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Create new database";
                dlg.Filter = "Supervertaler database (*.db)|*.db";
                dlg.FileName = "supervertaler.db";

                var current = _txtTermbasePath.Text;
                if (!string.IsNullOrEmpty(current) && File.Exists(current))
                    dlg.InitialDirectory = Path.GetDirectoryName(current);

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        TermbaseReader.CreateDatabase(dlg.FileName);
                        _txtTermbasePath.Text = dlg.FileName;
                        UpdateTermbaseInfo(dlg.FileName);
                        PopulateTermbaseList(dlg.FileName);
                    }
                    catch (Exception ex)
                    {
                        // Show full exception chain for diagnostics
                        var msg = ex.Message;
                        if (ex.InnerException != null)
                            msg += "\n\nInner: " + ex.InnerException.Message;
                        if (ex.InnerException?.InnerException != null)
                            msg += "\n\nRoot: " + ex.InnerException.InnerException.Message;
                        MessageBox.Show($"Failed to create database:\n{msg}",
                            "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void OnAddTermbaseClick(object sender, EventArgs e)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                MessageBox.Show("Please select or create a database file first.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var dlg = new NewTermbaseDialog())
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        var newId = TermbaseReader.CreateTermbase(dbPath, dlg.TermbaseName,
                            dlg.SourceLang, dlg.TargetLang);
                        // Start it not-sent-to-AI (issue #62). Applied to this
                        // dialog's own settings copy BEFORE the grid is rebuilt, so
                        // the AI box renders unticked and the OK handler — which
                        // writes the disable list from the grid — preserves it.
                        Core.NewTermbaseDefaults.ApplyTo(_settings, newId);
                        UpdateTermbaseInfo(dbPath);
                        PopulateTermbaseList(dbPath);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to create termbase:\n{ex.Message}",
                            "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void RenameTermbase(int rowIndex)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath)) return;
            if (rowIndex < 0 || rowIndex >= _dgvTermbases.Rows.Count) return;

            // The row's own Tag, never _termbases[rowIndex]: the grid can be sorted
            // by any column, after which row positions no longer line up with the
            // list, and the wrong termbase was offered for renaming. A MultiTerm
            // row carries a different Tag type and cannot be renamed here.
            var tb = _dgvTermbases.Rows[rowIndex].Tag as TermbaseInfo;
            if (tb == null) return;

            using (var dlg = new Form())
            {
                dlg.Text = "Rename Termbase";
                dlg.Width = 400;
                dlg.Height = 150;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.Font = new Font("Segoe UI", 9f);

                var lbl = new Label { Text = "New name:", Left = 15, Top = 15, AutoSize = true };
                var txt = new TextBox { Text = tb.Name, Left = 15, Top = 38, Width = 350 };
                txt.SelectAll();
                var btnOk = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 210, Top = 72, Width = 75 };
                var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 290, Top = 72, Width = 75 };
                dlg.AcceptButton = btnOk;
                dlg.CancelButton = btnCancel;
                dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });

                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                var newName = txt.Text.Trim();
                if (string.IsNullOrWhiteSpace(newName) || newName == tb.Name) return;

                try
                {
                    TermbaseReader.RenameTermbase(dbPath, tb.Id, newName);
                    UpdateTermbaseInfo(dbPath);
                    PopulateTermbaseList(dbPath);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to rename termbase: {ex.Message}",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void OnRemoveTermbaseClick(object sender, EventArgs e)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
                return;

            if (_dgvTermbases.SelectedRows.Count == 0)
            {
                MessageBox.Show("Select a termbase first.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selected = _dgvTermbases.SelectedRows[0].Tag as TermbaseInfo;
            if (selected == null) return;

            var result = MessageBox.Show(
                $"Delete termbase \"{selected.Name}\" and all its {selected.TermCount:N0} terms?\n\nThis cannot be undone.",
                "TermLens \u2013 Delete Termbase",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

            if (result == DialogResult.Yes)
            {
                try
                {
                    TermbaseReader.DeleteTermbase(dbPath, selected.Id);

                    // Clear write/project references if the deleted termbase was selected
                    if (_settings.WriteTermbaseIds != null)
                        _settings.WriteTermbaseIds.Remove(selected.Id);
                    if (_settings.ProjectTermbaseId == selected.Id)
                        _settings.ProjectTermbaseId = -1;

                    UpdateTermbaseInfo(dbPath);
                    PopulateTermbaseList(dbPath);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to delete termbase:\n{ex.Message}",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void OnImportClick(object sender, EventArgs e)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                MessageBox.Show("Please select or create a database file first.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_dgvTermbases.SelectedRows.Count == 0)
            {
                MessageBox.Show("Select a termbase to import into.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selected = _dgvTermbases.SelectedRows[0].Tag as TermbaseInfo;
            if (selected == null) return;

            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = $"Import TSV into \"{selected.Name}\"";
                dlg.Filter = "Tab-separated files (*.tsv;*.txt)|*.tsv;*.txt|All files (*.*)|*.*";

                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                int rowCount = 0;   // filled from the preview below

                var srcName = LanguageUtils.ShortenLanguageName(selected.SourceLang);
                var tgtName = LanguageUtils.ShortenLanguageName(selected.TargetLang);
                var fileName = Path.GetFileName(dlg.FileName);

                // #94: one grid, a row per column in the file, a dropdown of fields
                // for each - pre-filled from the header matching (#93), so our own
                // export is one glance and OK, and a file with no language headers,
                // or target before source, is a choice instead of a guess. The #93
                // warnings live on as the note under the grid.
                var preview = TermbaseReader.InspectTsv(dlg.FileName, selected.SourceLang, selected.TargetLang);
                if (preview.DataRowCount > 0) rowCount = preview.DataRowCount;
                var note = Supervertaler.Trados.Controls.TsvColumnMappingDialog.NoteFor(
                    preview.Origin, preview.SourceHeader, preview.TargetHeader, srcName, tgtName);
                Dictionary<string, int> columnMap;
                using (var mapDlg = new Supervertaler.Trados.Controls.TsvColumnMappingDialog(
                    fileName, rowCount, selected.Name, srcName, tgtName, note))
                {
                    mapDlg.SetColumns(preview.Headers, preview.SampleRows, preview.SuggestedMap);
                    if (mapDlg.ShowDialog(this) != DialogResult.OK) return;
                    columnMap = mapDlg.Mapping;
                }

                // Run import on a background thread with a progress dialog.
                var tsvFilePath = dlg.FileName;
                var progressDlg = new Form
                {
                    Text = "Importing…",
                    Font = new Font("Segoe UI", 9f),
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    StartPosition = FormStartPosition.CenterParent,
                    ClientSize = new Size(400, 90),
                    BackColor = Color.White,
                    ControlBox = false
                };
                var lblProgress = new Label
                {
                    Text = $"Importing into \"{selected.Name}\"…",
                    Location = new Point(16, 12),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(80, 80, 80)
                };
                var progressBar = new ProgressBar
                {
                    Location = new Point(16, 38),
                    Width = 368,
                    Height = 22,
                    Minimum = 0,
                    Maximum = Math.Max(rowCount, 1),
                    Style = ProgressBarStyle.Continuous
                };
                progressDlg.Controls.Add(lblProgress);
                progressDlg.Controls.Add(progressBar);

                int importedCount = 0;
                Exception importError = null;

                var progress = new Progress<int>(imported =>
                {
                    if (progressDlg.IsDisposed) return;
                    progressBar.Value = Math.Min(imported, progressBar.Maximum);
                    lblProgress.Text = $"Importing into \"{selected.Name}\"… {imported:N0} / {rowCount:N0} terms";
                });

                progressDlg.Shown += async (s2, e2) =>
                {
                    try
                    {
                        importedCount = await Task.Run(() =>
                            TermbaseReader.ImportTsv(dbPath, selected.Id, tsvFilePath,
                                selected.SourceLang, selected.TargetLang, progress, columnMap));
                    }
                    catch (Exception ex)
                    {
                        importError = ex;
                    }
                    progressDlg.Close();
                };

                progressDlg.ShowDialog(this);

                if (importError != null)
                {
                    MessageBox.Show($"Import failed:\n{importError.Message}",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    MessageBox.Show($"Imported {importedCount:N0} terms into \"{selected.Name}\".",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                UpdateTermbaseInfo(dbPath);
                PopulateTermbaseList(dbPath);
            }
        }

        private void OnImportExternalTermbaseClick(object sender, EventArgs e)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                MessageBox.Show("Please select or create a Supervertaler termbase database first.",
                    "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string sourcePath;
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Import external Trados termbase";
                dlg.Filter = "Trados termbases (*.sdltb;*.ttb)|*.sdltb;*.ttb|" +
                             "MultiTerm termbase (*.sdltb)|*.sdltb|" +
                             "Studio 2026 termbase (*.ttb)|*.ttb|All files (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                sourcePath = dlg.FileName;
            }

            ImportedTermbase imported = null;
            string readError = null;
            try
            {
                // Read a WAL-safe copy so a live/edited .ttb's uncheckpointed changes
                // are seen and the original is never modified.
                using (var snapshot = Core.TtbImportSnapshot.Prepare(sourcePath))
                using (var reader = Core.TermbaseReaderFactory.Create(snapshot.ReadPath))
                {
                    if (!reader.Open())
                    {
                        readError = reader.LastError
                            ?? "Could not open the termbase file.";
                    }
                    else
                    {
                        imported = reader.LoadForImport();
                        if (string.IsNullOrEmpty(readError) && !string.IsNullOrEmpty(reader.LastError))
                            readError = reader.LastError;
                    }
                }
            }
            catch (Exception ex)
            {
                readError = ex.Message;
            }

            // Show the original file's name, not the temp snapshot's.
            if (imported != null)
                imported.Name = Path.GetFileNameWithoutExtension(sourcePath);

            if (imported == null || imported.Languages.Count == 0)
            {
                var extra = sourcePath.EndsWith(".sdltb", StringComparison.OrdinalIgnoreCase)
                    ? "\n\n.sdltb files need the 32-bit MultiTerm/Access engine, which is only available in the " +
                      "Studio 2024 build. In Studio 2026, convert the termbase to .ttb first (Termbases view), then import the .ttb."
                    : "";
                MessageBox.Show(
                    $"Could not read \"{Path.GetFileName(sourcePath)}\".{(string.IsNullOrEmpty(readError) ? "" : "\n\n" + readError)}{extra}",
                    "Import termbase", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var dlg = new Controls.ImportTermbaseDialog(imported, dbPath))
            {
                dlg.ShowDialog(this);
                if (dlg.DidImport)
                {
                    UpdateTermbaseInfo(dbPath);
                    PopulateTermbaseList(dbPath);
                }
            }
        }

        private void OnExportClick(object sender, EventArgs e)
        {
            var dbPath = _txtTermbasePath.Text.Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                MessageBox.Show("Please select or create a database file first.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_dgvTermbases.SelectedRows.Count == 0)
            {
                MessageBox.Show("Select a termbase to export.",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selected = _dgvTermbases.SelectedRows[0].Tag as TermbaseInfo;
            if (selected == null) return;

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = $"Export \"{selected.Name}\"";
                // Filter order defines FilterIndex below (1-based).
                dlg.Filter =
                    "Tab-separated, re-importable here (*.tsv)|*.tsv|" +
                    "MultiTerm XML – for Trados (*.xml)|*.xml|" +
                    "TBX – for any CAT tool (*.tbx)|*.tbx";
                dlg.FileName = $"{selected.Name}.tsv";

                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    Cursor = Cursors.WaitCursor;
                    string message;

                    if (dlg.FilterIndex == 1)
                    {
                        int count = TermbaseReader.ExportTsv(dbPath, selected.Id, dlg.FileName);
                        message = $"Exported {count:N0} terms from \"{selected.Name}\".";
                    }
                    else
                    {
                        var format = dlg.FilterIndex == 3
                            ? Core.TermbaseExportFormat.Tbx
                            : Core.TermbaseExportFormat.MultiTermXml;

                        var res = Core.TermbaseExporter.Export(
                            dbPath, selected.Id, dlg.FileName, format,
                            selected.SourceLang, selected.TargetLang, selected.Name);

                        // Neither format is a Trados termbase; both need one
                        // conversion step. Saying so here is the difference
                        // between a useful file and a file the user cannot
                        // work out what to do with.
                        var next = format == Core.TermbaseExportFormat.Tbx
                            ? "TBX imports into MultiTerm, and into most other CAT tools."
                            : "Convert it to a Trados termbase with Glossary Converter, or import it " +
                              "in MultiTerm. For Studio 2026 (.ttb), convert in Studio's Termbases view.";

                        message =
                            $"Exported {res.Terms:N0} terms ({res.Concepts:N0} entries) from " +
                            $"\"{selected.Name}\".\n\n{next}";

                        if (res.Warnings.Count > 0)
                            message += "\n\n" + string.Join("\n", res.Warnings);
                    }

                    Cursor = Cursors.Default;
                    MessageBox.Show(message, "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    Cursor = Cursors.Default;
                    MessageBox.Show($"Export failed:\n{ex.Message}",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        /// <summary>Picks a team folder. When it holds no memory banks or prompts
        /// yet, offers to copy this computer's there - the colleague who sets the
        /// folder up seeds it; everyone after them just points at it.</summary>
        private void BrowseTeamFolder()
        {
            {
                var chosen = Supervertaler.Trados.Controls.FolderPicker.Show(this,
                    "Choose the team folder for shared memory banks and prompts", _teamFolderPending);
                if (string.IsNullOrWhiteSpace(chosen)) return;
                var dataRoot = Settings.UserDataPath.Root;
                if (string.Equals(System.IO.Path.GetFullPath(chosen).TrimEnd('\\'),
                        System.IO.Path.GetFullPath(dataRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "That is your own data folder. Choose a folder your colleagues can reach, " +
                        "such as one on your file server.", "Team folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                _teamFolderPending = chosen;
                _txtTeamFolder.Text = chosen;
                _copyToTeamFolder = false;
                UpdateTeamUsageLogBox();

                bool teamIsEmpty = !System.IO.Directory.Exists(System.IO.Path.Combine(chosen, "memory-banks"))
                                   && !System.IO.Directory.Exists(System.IO.Path.Combine(chosen, "prompt_library"));
                bool haveOwn = System.IO.Directory.Exists(Settings.UserDataPath.MemoryBanksRoot)
                               || System.IO.Directory.Exists(Settings.UserDataPath.PromptLibraryDir);
                if (teamIsEmpty && haveOwn)
                {
                    _copyToTeamFolder = MessageBox.Show(this,
                        "This folder has no memory banks or prompts yet.\n\n" +
                        "Copy your memory banks and prompt library into it, so your colleagues start with them? " +
                        "Your own copies stay where they are.",
                        "Team folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                }
            }
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\'),
                    System.IO.Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>Picks where to move the data folder. The copy itself waits for
        /// OK, after everything else in this dialog is saved, so the copy has it.</summary>
        private void ChooseDataFolderMove()
        {
            const string caption = "Move data folder";
            var current = Settings.UserDataPath.Root;
            var chosen = Supervertaler.Trados.Controls.FolderPicker.Show(this,
                "Choose where to move your data folder", System.IO.Path.GetDirectoryName(current));
            if (string.IsNullOrWhiteSpace(chosen)) return;

            var problem = DataFolderMover.Problem(current, chosen);

            // A folder that already holds a data folder (the old one after a move,
            // a restored backup) is switched to as it is, not refused as non-empty.
            if (problem != null && DataFolderMover.SwitchProblem(current, chosen) == null)
            {
                if (MessageBox.Show(this,
                        chosen + " already holds a Supervertaler data folder.\n\n" +
                        "Use it as it is, instead of your current one? Nothing is copied: from the next start of " +
                        "Trados Studio, Supervertaler uses what is in " + chosen + ", and " + current +
                        " is left as it is.", caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                _dataFolderMoveTarget = chosen;
                _dataFolderSwitchOnly = true;
                _lblDataFolderMove.Text = "Switches to " + chosen + " when you click OK (restart required).";
                _lblDataFolderMove.Visible = true;
                return;
            }

            bool hasEntries;
            try { hasEntries = System.IO.Directory.Exists(chosen) && System.IO.Directory.EnumerateFileSystemEntries(chosen).Any(); }
            catch { hasEntries = false; }   // unreadable: Problem has already said why
            // Picking the parent ("E:\Work") is the natural slip: offer a folder inside it.
            if (problem != null && hasEntries)
            {
                var inside = System.IO.Path.Combine(chosen, "Supervertaler");
                if (DataFolderMover.Problem(current, inside) == null &&
                    MessageBox.Show(this, chosen + " already has files in it, and the data folder needs an empty folder.\n\n" +
                        "Move it to " + inside + " instead?", caption,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    chosen = inside;
                    problem = null;
                }
                else if (DataFolderMover.Problem(current, inside) == null)
                {
                    return;
                }
            }
            if (problem != null)
            {
                MessageBox.Show(this, problem, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (DataFolderMover.IsNetworkPath(chosen) &&
                MessageBox.Show(this, chosen + " is on a network drive. Supervertaler's termbase database does not work " +
                    "reliably over a network, so a folder on this computer is strongly recommended.\n\nUse it anyway?",
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            if (MessageBox.Show(this,
                    "Move your data folder to " + chosen + "?\n\n" +
                    "When you click OK in Settings, Supervertaler copies everything in " + current +
                    " to the new folder, and uses it from the next start of Trados Studio. Your current folder is " +
                    "left exactly as it is, so you can check the new one before you delete the old one.\n\n" +
                    "Close Supervertaler Workbench, and memoQ if you use Supervertaler for memoQ, before you click OK.",
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _dataFolderMoveTarget = chosen;
            _dataFolderSwitchOnly = false;
            _lblDataFolderMove.Text = "Moves to " + chosen + " when you click OK (restart required).";
            _lblDataFolderMove.Visible = true;
        }

        /// <summary>
        /// Copies the data folder to <see cref="_dataFolderMoveTarget"/> and points
        /// config.json at it for the next start. Runs last in OK, after every
        /// setting is saved. Any failure leaves the current folder in use and
        /// removes the partial copy.
        /// </summary>
        private void MoveDataFolderOnOK()
        {
            const string caption = "Move data folder";
            var from = Settings.UserDataPath.Root;
            var to = _dataFolderMoveTarget;
            var unchanged = "\n\nNothing has changed: Supervertaler still uses " + from + ".";

            if (_dataFolderSwitchOnly)
            {
                var switchProblem = DataFolderMover.SwitchProblem(from, to);
                try
                {
                    if (switchProblem != null) throw new InvalidOperationException(switchProblem);
                    Settings.UserDataPath.SaveDataFolder(System.IO.Path.GetFullPath(to));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Supervertaler could not switch to " + to + ":\n" + ex.Message + unchanged,
                        caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Core.DiagnosticLog.WriteAlways("DataFolder", "Switched " + from + " -> " + to + " (existing folder, nothing copied)");
                MessageBox.Show(this,
                    "From the next start of Trados Studio, Supervertaler uses the data folder in " + to + ".\n\n" +
                    "Restart Trados Studio now. Until you do, Supervertaler keeps using " + from +
                    ", and anything you change before restarting is saved there.",
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Checked again: the folder may have filled up since it was chosen.
            var problem = DataFolderMover.Problem(from, to);
            if (problem != null)
            {
                MessageBox.Show(this, "Your data folder was not moved: " + problem + unchanged,
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DataFolderMover.Result result;
            using (var dlg = new DataFolderMoveForm(to, (progress, ct) => DataFolderMover.Copy(from, to, progress, ct)))
            {
                dlg.ShowDialog(this);
                if (dlg.Error is OperationCanceledException)
                {
                    MessageBox.Show(this, "The move was cancelled." + unchanged,
                        caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (dlg.Error != null)
                {
                    Core.DiagnosticLog.WriteAlways("DataFolder", "Move to " + to + " failed: " + dlg.Error);
                    MessageBox.Show(this, "Your data folder could not be moved:\n" + dlg.Error.Message + unchanged,
                        caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                result = dlg.Result;
            }

            try
            {
                Settings.UserDataPath.SaveDataFolder(System.IO.Path.GetFullPath(to));
            }
            catch (Exception ex)
            {
                bool removed = DataFolderMover.RemoveCopy(to, result.CreatedTarget);
                Core.DiagnosticLog.WriteAlways("DataFolder", "Copied to " + to + " but config.json failed: " + ex);
                MessageBox.Show(this, "Your data folder was copied, but Supervertaler could not record the new location:\n" +
                    ex.Message + unchanged + (removed ? "" : "\n\nThe copy in " + to + " can be deleted."),
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Core.DiagnosticLog.WriteAlways("DataFolder", string.Format(
                "Moved {0} -> {1}: {2} files, {3} databases, {4} settings files repointed",
                from, to, result.Files, result.Databases, result.RewrittenFiles));
            MessageBox.Show(this,
                "Your data folder has been copied to " + to + " (" + result.Files.ToString("N0") + " files, " +
                DataFolderMover.FormatBytes(result.Bytes) + ").\n\n" +
                "Restart Trados Studio now to start using it. Until you do, Supervertaler keeps using " + from +
                ", and anything you change before restarting is saved there, not in the new folder.\n\n" +
                "Your old folder has not been changed. Once you have checked that everything is in the new one, " +
                "you can delete it.",
                caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>The usage box can only be ticked while a team folder is set.</summary>
        private void UpdateTeamUsageLogBox()
        {
            if (_chkTeamUsageLog == null) return;
            bool hasTeam = !string.IsNullOrWhiteSpace(_teamFolderPending);
            _chkTeamUsageLog.Enabled = hasTeam;
            if (!hasTeam) _chkTeamUsageLog.Checked = false;
        }

        /// <summary>Saves the team folder when it changed. False when it could
        /// not be saved, after telling the user.</summary>
        private bool SaveTeamFolderIfChanged()
        {
            var before = Settings.UserDataPath.ConfiguredTeamFolder;
            var after = string.IsNullOrWhiteSpace(_teamFolderPending) ? null : _teamFolderPending.Trim();
            if (string.Equals(before ?? "", after ?? "", StringComparison.OrdinalIgnoreCase) && !_copyToTeamFolder)
                return true;
            try
            {
                int copied = 0;
                if (after != null && _copyToTeamFolder)
                {
                    Cursor = Cursors.WaitCursor;
                    try { copied = Settings.UserDataPath.CopySharedContentTo(after); }
                    finally { Cursor = Cursors.Default; }
                }
                Settings.UserDataPath.SaveTeamFolder(after);
                MessageBox.Show(this,
                    (after == null
                        ? "The team folder is cleared. Memory banks and prompts will come from your own data folder"
                        : (copied > 0 ? "Copied " + copied + " file(s) to the team folder. " : "") +
                          "Memory banks and prompts will come from the team folder") +
                    " the next time you start Trados Studio.",
                    "Team folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "The team folder could not be saved:\n" + ex.Message,
                    "Team folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        /// <summary>True when the dialog closed through "Open example project…": the
        /// settings are saved and the caller makes the project.</summary>
        public bool OpenExampleProjectAfterClose { get; private set; }

        private void OnExampleProjectRequested(object sender, EventArgs e)
        {
            // Through OK, so a key just pasted in is saved before the example uses
            // it. If OK keeps the dialog open (a problem it shows), nothing is made.
            OpenExampleProjectAfterClose = true;
            _btnOK.PerformClick();
            if (DialogResult != DialogResult.OK) OpenExampleProjectAfterClose = false;
        }

        private void OnOKClick(object sender, EventArgs e)
        {
            if (!SaveTeamFolderIfChanged())
            {
                DialogResult = DialogResult.None;   // keep the dialog open
                return;
            }

            // TermLens settings
            _settings.TermbasePath = _txtTermbasePath.Text.Trim();
            _settings.AutoLoadOnStartup = _chkAutoLoad.Checked;
            _settings.CaseSensitiveMatching = _chkCaseSensitive.Checked;
            _settings.AdaptTermCasing = _chkAdaptCasing.Checked;
            _settings.UsageStatisticsEnabled = _chkUsageStats.Checked;
            if (_settings.AiSettings != null)
            {
                // Ticking it shares from the first day of this month; a tick
                // that was already there keeps its date.
                bool share = _chkTeamUsageLog.Checked;
                if (share && !_settings.AiSettings.TeamUsageLog)
                    _settings.AiSettings.TeamUsageLogSince = Core.TeamUsageLog.StartOfThisMonth();
                _settings.AiSettings.TeamUsageLog = share;
            }
            _settings.SuperSearchInAssistantTab = _chkSuperSearchInTab.Checked;
            _settings.MatchesInAssistantTab = _chkMatchesTab.Checked;
            _settings.StampStudioTmProject = _chkStampProject.Checked;
            _settings.StampStudioTmClient = _chkStampClient.Checked;
            bool diagWasOff = !Core.DiagnosticLog.Enabled;
            _settings.DiagnosticLogging = _chkDiagnosticLogging.Checked;
            Core.DiagnosticLog.Enabled = _chkDiagnosticLogging.Checked;
            if (_chkDiagnosticLogging.Checked && diagWasOff)
                Core.DiagnosticLog.WriteSessionHeader("Diagnostic logging enabled from Settings.");
            // Mark as asked (both v1 and v2 flags) so the opt-in dialog won't show again
            _settings.UsageStatisticsAsked = true;
            _settings.UsageStatisticsAskedV2 = true;
            // Generate anonymous ID on first opt-in
            if (_settings.UsageStatisticsEnabled && string.IsNullOrEmpty(_settings.UsageStatisticsId))
                _settings.UsageStatisticsId = System.Guid.NewGuid().ToString("D");
            _settings.PanelFontSize = (float)_nudFontSize.Value;

            // Parse UI scale from dropdown (e.g. "125%" → 1.25f)
            if (_cboUiScale.SelectedItem is string scaleStr)
            {
                scaleStr = scaleStr.TrimEnd('%');
                if (int.TryParse(scaleStr, out var pct) && pct > 0)
                    _settings.UiScaleFactor = pct / 100f;
            }

            _settings.TermShortcutStyle = _cboShortcutStyle.SelectedIndex == 1 ? "repeated" : "sequential";
            _settings.ChordDelayMs = (int)_nudChordDelay.Value;
            switch (_cboPopupKey.SelectedIndex)
            {
                case 1: _settings.TermLensPopupKey = "ctrltap"; break;
                case 2: _settings.TermLensPopupKey = "both"; break;
                default: _settings.TermLensPopupKey = "altl"; break;
            }
            switch (_cboSuffixTolerant.SelectedIndex)
            {
                case 1: _settings.SuffixTolerantMatching = "on"; break;
                case 2: _settings.SuffixTolerantMatching = "off"; break;
                default: _settings.SuffixTolerantMatching = "auto"; break;
            }

            // Build disabled list, write IDs, and project ID from grid cells
            _settings.DisabledTermbaseIds = new List<long>();
            _settings.WriteTermbaseIds = new List<long>();
            _settings.WriteTermbaseId = -1; // deprecated single-ID field
            _settings.ProjectTermbaseId = -1;

            var dbPath = _txtTermbasePath.Text;

            // Iterate by Tag so the mapping survives column sorts. A not-read row's
            // boxes are shown unticked and locked, so its stored ticks are carried
            // over from before rather than read from the grid.
            var wasDisabledMt = new HashSet<long>(_settings.DisabledMultiTermIds ?? new List<long>());
            var wasAiMt = new HashSet<long>(_settings.AiSettings?.EnabledAiMultiTermIds ?? new List<long>());
            _settings.DisabledMultiTermIds = new List<long>();
            var disabledAiIds = new List<long>();        // .db termbases unticked for AI (opt-out)
            var enabledAiMtIds = new List<long>();       // MultiTerm termbases ticked for AI (opt-in)
            foreach (DataGridViewRow row in _dgvTermbases.Rows)
            {
                if (row.Tag is TermbaseInfo tb)
                {
                    var readChecked = row.Cells["colRead"].Value as bool? ?? false;
                    var writeChecked = row.Cells["colWrite"].Value as bool? ?? false;
                    var projectChecked = row.Cells["colProject"].Value as bool? ?? false;
                    bool csChecked = row.Cells["colCS"].Value as bool? ?? false;
                    int caseSetting = csChecked ? 1 : 0;
                    if (caseSetting != tb.CaseSensitive && !string.IsNullOrEmpty(dbPath) && File.Exists(dbPath))
                    {
                        try { TermbaseReader.SetTermbaseCaseSensitive(dbPath, tb.Id, caseSetting); }
                        catch { /* ignore write failures */ }
                        tb.CaseSensitive = caseSetting;
                    }
                    if (!readChecked) _settings.DisabledTermbaseIds.Add(tb.Id);
                    if (writeChecked) _settings.WriteTermbaseIds.Add(tb.Id);
                    if (projectChecked) _settings.ProjectTermbaseId = tb.Id;

                    var aiChecked = row.Cells["colAi"].Value as bool? ?? false;
                    if (!aiChecked) disabledAiIds.Add(tb.Id);
                }
                else if (row.Tag is MultiTermTermbaseInfo nrInfo && nrInfo.LoadMode == MultiTermLoadMode.NotRead)
                {
                    if (wasDisabledMt.Contains(nrInfo.SyntheticId)) _settings.DisabledMultiTermIds.Add(nrInfo.SyntheticId);
                    if (wasAiMt.Contains(nrInfo.SyntheticId)) enabledAiMtIds.Add(nrInfo.SyntheticId);
                }
                else if (row.Tag is MultiTermTermbaseInfo mtInfo)
                {
                    var readChecked = row.Cells["colRead"].Value as bool? ?? false;
                    if (!readChecked)
                        _settings.DisabledMultiTermIds.Add(mtInfo.SyntheticId);

                    // MultiTerm is opt-in for AI: only record termbases the user ticked.
                    var aiChecked = row.Cells["colAi"].Value as bool? ?? false;
                    if (aiChecked)
                        enabledAiMtIds.Add(mtInfo.SyntheticId);
                }
            }

            // The "AI" column on the Termbases tab is now the single source of truth for
            // which termbases the AI may see (Chat, AutoPrompt, batch). Persist it as the
            // opt-in disable list and mark it initialized so the opt-in auto-migration in
            // TermLensEditorViewPart doesn't reset the user's choices on next startup.
            if (_settings.AiSettings != null)
            {
                _settings.AiSettings.DisabledAiTermbaseIds = disabledAiIds;
                _settings.AiSettings.EnabledAiMultiTermIds = enabledAiMtIds;
                _settings.AiSettings.AiTermbaseIdsInitialized = true;
            }

            // The MultiTerm "AI" opt-in reaches the Trados project settings bundle (issue
            // #36) with the rest of the project's set-up, through ProjectSettings.Save
            // below (ProjectProfileStore): one writer for the bundle, not two.

            // AI settings
            _aiSettingsPanel.ApplyToSettings(_settings.AiSettings);
            _groupShareSettingsPanel.ApplyToSettings(_settings);

            // Prompts
            _promptManagerPanel.ApplyToSettings(_settings.AiSettings);

            SettingsService.Save();
            // After the save: settings.json first, then the locked key file.
            _aiSettingsPanel.SaveLockedProfileKeys();

            // Also save per-project settings if a Trados project is active
            var projectPath = TermLensEditorViewPart.GetCurrentProjectPath();
            var projectName = TermLensEditorViewPart.GetCurrentProjectName();
            if (!string.IsNullOrEmpty(projectPath))
            {
                ProjectSettings.Save(projectPath,
                    _settings.ExtractProjectSettings(projectPath, projectName));
            }

            // Last, so the copy includes everything saved above.
            if (_dataFolderMoveTarget != null)
                MoveDataFolderOnOK();
        }

        private void OnExportSettingsClick(object sender, EventArgs e)
        {
            using (var dlg = new SaveFileDialog
            {
                Title = "Export Settings",
                Filter = "JSON files (*.json)|*.json",
                FileName = "supervertaler-settings.json",
                OverwritePrompt = true
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        var src = TermLensSettings.SettingsFilePath;
                        if (!File.Exists(src))
                        {
                            // Save current in-memory settings first so there is something to export
                            SettingsService.Save();
                        }
                        File.Copy(src, dlg.FileName, overwrite: true);
                        MessageBox.Show(this,
                            "Settings exported successfully.",
                            "Export Settings",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this,
                            "Failed to export settings:\n" + ex.Message,
                            "Export Settings",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void OnImportSettingsClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Import Settings",
                Filter = "JSON files (*.json)|*.json"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;

                // Validate the file is a readable settings JSON
                TermLensSettings imported;
                try
                {
                    var json = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
                    using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
                    {
                        var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(
                            typeof(TermLensSettings));
                        imported = (TermLensSettings)serializer.ReadObject(stream);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this,
                        "The selected file is not a valid Supervertaler settings file.\n\n" + ex.Message,
                        "Import Settings",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                var result = MessageBox.Show(this,
                    "Importing settings will replace all your current settings and close this dialog.\n\n" +
                    "Your current settings will be backed up as settings.backup.json.\n\n" +
                    "Continue?",
                    "Import Settings",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (result != DialogResult.Yes)
                    return;

                try
                {
                    // Back up current settings
                    var currentFile = TermLensSettings.SettingsFilePath;
                    if (File.Exists(currentFile))
                    {
                        var backupFile = Path.Combine(
                            Path.GetDirectoryName(currentFile),
                            "settings.backup.json");
                        File.Copy(currentFile, backupFile, overwrite: true);
                    }

                    // Copy imported file over current settings
                    File.Copy(dlg.FileName, currentFile, overwrite: true);

                    MessageBox.Show(this,
                        "Settings imported successfully. The dialog will now close and the new settings will take effect.",
                        "Import Settings",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);

                    // Signal import and close – caller checks SettingsImported flag
                    SettingsImported = true;
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this,
                        "Failed to import settings:\n" + ex.Message,
                        "Import Settings",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Always persist form size (even on Cancel)
            _settings.SettingsFormWidth = Width;
            _settings.SettingsFormHeight = Height;
            SettingsService.Save();

            base.OnFormClosing(e);
        }

        // Each tab's Help page and the name of its item in the title bar's ? menu,
        // kept with the tab page itself. They used to be looked up by the tab's
        // position, and a tab added in the middle (GroupShare) left every later
        // tab opening its neighbour's page.
        private readonly Dictionary<TabPage, KeyValuePair<string, string>> _tabHelp =
            new Dictionary<TabPage, KeyValuePair<string, string>>();

        private void AddTab(TabPage page, string helpTopic, string helpLabel)
        {
            _tabHelp[page] = new KeyValuePair<string, string>(helpTopic, helpLabel);
            _tabControl.TabPages.Add(page);
        }

        private KeyValuePair<string, string> CurrentTabHelp()
        {
            KeyValuePair<string, string> help;
            var page = _tabControl?.SelectedTab;
            if (page != null && _tabHelp.TryGetValue(page, out help)) return help;
            return new KeyValuePair<string, string>(HelpSystem.Topics.SettingsGeneral, "Settings Help");
        }

        private string GetCurrentHelpTopic() => CurrentTabHelp().Key;

        private string GetCurrentHelpLabel() => CurrentTabHelp().Value;

        /// <summary>The title bar's ? menu for the tab that is showing: its Help page first, then About.</summary>
        private ContextMenuStrip BuildHelpMenu()
        {
            var topic = GetCurrentHelpTopic();
            var label = GetCurrentHelpLabel();

            var menu = new ContextMenuStrip();
            menu.Items.Add(label, null, (s, ev) =>
                HelpSystem.OpenHelp(topic));
            menu.Items.Add("-");
            menu.Items.Add("About Supervertaler for Trados", null, (s, ev) =>
            {
                using (var dlg = new AboutDialog())
                    dlg.ShowDialog(this);
            });
            return menu;
        }

        private void OnHelpButtonClicked(object sender, System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true; // prevent the "What's This?" cursor

            var menu = BuildHelpMenu();

            // Show near the title bar help button (top-right area)
            var btnLocation = new Point(ClientSize.Width - 60, 0);
            menu.Show(this, btnLocation);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                HelpSystem.OpenHelp(GetCurrentHelpTopic());
                return true;
            }
            if (keyData == Keys.F2 && _dgvTermbases.Focused && _dgvTermbases.SelectedRows.Count > 0)
            {
                var rowIndex = _dgvTermbases.SelectedRows[0].Index;
                if (rowIndex >= 0)
                    RenameTermbase(rowIndex);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

}
