using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi.Interfaces;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Main UI control for the Supervertaler Assistant dockable ViewPart.
    /// Hosts a TabControl with two tabs:
    ///   - Chat: conversational AI interface with context strip, message area, input, image attachments
    ///   - Batch Translate: BatchTranslateControl for bulk AI translation
    /// Gear and help buttons float at the top-right, visible on all tabs.
    /// </summary>
    public partial class AiAssistantControl : UserControl, IUIControl
    {
        // Tab control + floating buttons
        private readonly TabControl _tabControl;
        private readonly Button _btnSettings;
        private readonly Button _btnHelp;

        // Chat tab controls (assigned in BuildChatTab, called from constructor)
        private Panel _contextStrip;
        private Label _lblContext;
        private Panel _chatPanel;
        private FlowLayoutPanel _messageFlow;

        // Auto-scroll state. _userScrolledUp goes true when the user has
        // manually scrolled away from the bottom of the chat by more than
        // ~50px; while it is true, ScrollChatToBottom() is a no-op so the
        // chat does not yank the user back when new messages arrive.
        // _suppressScrollEvent is set briefly during programmatic scrolls
        // so they do not get misinterpreted as user scrolls.
        private bool _userScrolledUp;
        private bool _suppressScrollEvent;
        private Panel _inputPanel;
        private TextBox _txtInput;
        private Button _btnSend;
        private Button _btnStop;
        private Button _btnClear;
        private Button _btnAttach;
        private LinkLabel _lblStatus;
        private string _currentProvider;
        private string _currentModel;
        private Label _lblThinking;
        private Control _thinkingBubble;
        private Timer _thinkingTimer;
        private int _thinkingTicks;
        private FlowLayoutPanel _attachmentStrip;

        // Batch Translate tab
        private readonly BatchTranslateControl _batchTranslateControl;

        // Reports tab
        private ReportsControl _reportsControl;

        // Import / Export tab — bilingual review export & round-trip re-import.
        // Added in v4.20.7.
        private ImportExportControl _importExportControl;

        // SuperSearch tab (optional — added by EnsureSuperSearchTab when the
        // SuperSearchInAssistantTab setting is on)
        private TabPage _superSearchPage;

        // Matches tab (optional, 217: added first by EnsureMatchesTab when the
        // MatchesInAssistantTab setting is on), and the other fixed pages, so
        // that no code depends on a tab's position in the strip.
        private TabPage _matchesPage;
        private TabPage _batchPage, _importExportPage, _reportsPage;

        // SuperMemory toolbar (inside Chat tab)
        private SuperMemoryToolbar _superMemoryToolbar;

        private bool _isThinking;

        // Pending attachments for the next message
        private readonly List<ImageAttachment> _pendingImages = new List<ImageAttachment>();
        private readonly List<DocumentAttachment> _pendingDocuments = new List<DocumentAttachment>();

        // Optional display-only override for the next programmatically submitted message.
        // When set, the chat bubble shows this text instead of the full prompt content.
        // Used by SubmitMessage(text, displayText) for {{PROJECT}} prompts.
        private string _pendingDisplayText;

        // Optional max token override for the next API call.
        // Used by prompt generation which needs more output tokens than regular chat.
        private int? _pendingMaxTokens;

        // When true, the next message displays as an assistant-styled (gray) bubble
        // instead of a user-styled (blue) bubble. Used for system-initiated messages.
        private bool _pendingShowAsStatus;
        private string _pendingPromptName;
        private Supervertaler.Core.Models.PromptLogFeature? _pendingFeature;

        private const int MaxImages = 5;
        private const int MaxDocuments = 5;
        private const int MaxImageBytes = 10 * 1024 * 1024; // 10 MB

        // Input panel resize handle
        private Panel _resizeHandle;
        private bool _resizeDragging;
        private int _resizeDragStartY;
        private int _resizeDragStartHeight;
        private const int InputPanelMaxHeight = 400;

        // The input panel's rows (214): until then LayoutInputPanel placed the
        // buttons by hand, 30 unscaled pixels above the panel's bottom edge, so
        // at 250% the Send button (about 65 pixels tall) showed only its top
        // edge and the model line was cut in half.
        private TableLayoutPanel _inputGrid;
        private TableLayoutPanel _buttonRow;
        private TabPage _chatPage;
        private Panel _documentStrip;
        /// <summary>The height the input panel is asked to have (the default, or
        /// where the translator dragged it); it gets less when the pane is short.</summary>
        private int _inputDesiredHeight;

        /// <summary>Raised when the user presses Enter or clicks Send.</summary>
        public event EventHandler<ChatSendEventArgs> SendRequested;

        /// <summary>Raised when the user clicks Clear.</summary>
        public event EventHandler ClearRequested;

        /// <summary>Raised when the user clicks "Apply to target" on a message.</summary>
        public event EventHandler<string> ApplyToTargetRequested;

        /// <summary>Raised when the user clicks "Save as Prompt" on a message.</summary>
        public event EventHandler<string> SaveAsPromptRequested;

        /// <summary>Raised when the user clicks "Save to memory bank" on a message.</summary>
        public event EventHandler<string> SaveToMemoryBankRequested;

        /// <summary>Raised when the user clicks Stop during a chat request.</summary>
        public event EventHandler StopRequested;

        /// <summary>Raised when the user clicks the gear/settings button.</summary>
        public event EventHandler SettingsRequested;

        /// <summary>Raised when the user clicks "Process Inbox" in the SuperMemory toolbar.</summary>
        public event EventHandler ConvertLegacyBankRequested;



        /// <summary>Raised when the user clicks "Overview" in the SuperMemory toolbar.</summary>
        public event EventHandler OverviewRequested;

        /// <summary>The toolbar's Instructions button: the project's instructions file.</summary>
        public event EventHandler ProjectInstructionsRequested;

        /// <summary>Open the active bank's folder on disk.</summary>
        public event EventHandler OpenBankFolderRequested;

        /// <summary>Harvest the document's tracked changes into the active bank.</summary>
        public event EventHandler HarvestTrackedChangesRequested;


        /// <summary>Raised when the user clicks the refresh button in the SuperMemory toolbar.</summary>
        public event EventHandler SuperMemoryRefreshRequested;

        /// <summary>
        /// Raised when the user picks a different memory bank from the dropdown
        /// in the SuperMemory toolbar. The ViewPart handler is responsible for
        /// persisting the new active bank to settings and invalidating any
        /// cached readers.
        /// </summary>
        public event EventHandler<MemoryBankChangedEventArgs> MemoryBankChanged;

        /// <summary>
        /// Raised when the user picks the "+ New memory bank…" sentinel entry
        /// in the SuperMemory toolbar. The ViewPart handler is responsible for
        /// prompting the user for a name, creating the bank on disk, and then
        /// refreshing the dropdown with the new bank selected.
        /// </summary>
        public event EventHandler NewMemoryBankRequested;

        /// <summary>#135: "(match by project name)" was picked in the SuperMemory dropdown.</summary>
        public event EventHandler MatchByProjectNameRequested;

        /// <summary>#135: "(no project bank)" was picked while a bank was chosen.</summary>
        public event EventHandler NoProjectBankRequested;

        /// <summary>
        /// Fired when the user changes chat font size via the A+/A- buttons.
        /// The ViewPart should persist the new size.
        /// </summary>
        public event EventHandler ChatFontSizeChanged;

        private float _chatFontSize = 9f;

        private CheckBox _chkIncludeDocument;   // Chat and QuickLauncher's document context (208)
        private bool _settingIncludeDocument;   // true while IncludeDocumentContext is set from the stored setting

        /// <summary>
        /// Whether Chat and QuickLauncher send the whole document as context, as
        /// the tick box under the chat shows it. Setting it shows the stored value
        /// and never raises <see cref="IncludeDocumentContextChanged"/>.
        /// </summary>
        public bool IncludeDocumentContext
        {
            get { return _chkIncludeDocument?.Checked ?? true; }
            set
            {
                if (_chkIncludeDocument == null) return;
                _settingIncludeDocument = true;
                try { _chkIncludeDocument.Checked = value; }
                finally { _settingIncludeDocument = false; }
            }
        }

        /// <summary>Raised when the user ticks or unticks the document box on the Chat tab. The ViewPart persists it.</summary>
        public event EventHandler IncludeDocumentContextChanged;

        /// <summary>Exposes the BatchTranslateControl for event wiring by the ViewPart.</summary>
        public BatchTranslateControl BatchTranslateControl => _batchTranslateControl;

        /// <summary>Exposes the ReportsControl for event wiring by the ViewPart.</summary>
        public ReportsControl ReportsControl => _reportsControl;

        /// <summary>Exposes the ImportExportControl for event wiring by the ViewPart.</summary>
        public ImportExportControl ImportExportControl => _importExportControl;

        /// <summary>Exposes the SuperMemory toolbar for event wiring by the ViewPart.</summary>
        public SuperMemoryToolbar SuperMemoryToolbar => _superMemoryToolbar;

        /// <summary>Updates the SuperMemory inbox count display.</summary>
        public void UpdateInboxCount(int count) => _superMemoryToolbar?.UpdateInboxCount(count);

        /// <summary>Enables or disables the SuperMemory toolbar buttons.</summary>
        public void SetSuperMemoryBusy(bool busy) => _superMemoryToolbar?.SetBusy(busy);

        public AiAssistantControl()
        {
            SuspendLayout();
            // UiScale already drives every dimension and font size in this
            // control via UiScale.Pixels / UiScale.FontSize. Disable
            // WinForms' built-in font-based autoscaling so it doesn't apply
            // a second scaling pass on top of UiScale at high DPI.
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.White;

            // ─── Tab control (fills entire panel) ────────────────────
            // Outlined: Windows draws the tabs in a grey so light they ran together.
            _tabControl = new OutlinedTabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", UiScale.FontSize(8.5f)),
                Padding = new Point(UiScale.Pixels(6), UiScale.Pixels(3)),
            };

            // === Chat tab ===
            var chatPage = new TabPage("Chat") { Name = "Chat", BackColor = Color.White };
            BuildChatTab(chatPage);
            _tabControl.TabPages.Add(chatPage);

            // === Batch Translate tab ===
            var batchPage = _batchPage = new TabPage("Batch Operations") { Name = "Batch Operations", BackColor = Color.White };
            _batchTranslateControl = new BatchTranslateControl
            {
                Dock = DockStyle.Fill
            };
            batchPage.Controls.Add(_batchTranslateControl);
            _tabControl.TabPages.Add(batchPage);

            // === Import / Export tab ===
            // New in v4.20.7. Bilingual review export (DOCX / Markdown / HTML)
            // and round-trip re-import. Sits between Batch Operations and
            // Reports because it's part of the same "do something with the
            // whole document" workflow family.
            var importExportPage = _importExportPage = new TabPage("Import/Export") { Name = "Import/Export", BackColor = Color.White };
            _importExportControl = new ImportExportControl { Dock = DockStyle.Fill };
            importExportPage.Controls.Add(_importExportControl);
            _tabControl.TabPages.Add(importExportPage);

            // === Reports tab ===
            var reportsPage = _reportsPage = new TabPage("Reports") { Name = "Reports", BackColor = Color.White };
            _reportsControl = new ReportsControl { Dock = DockStyle.Fill };
            reportsPage.Controls.Add(_reportsControl);
            _tabControl.TabPages.Add(reportsPage);

            Controls.Add(_tabControl);

            // ─── SuperMemory bar, above the tabs ─────────────────────
            // The active memory bank feeds every AI feature - the chat, Batch
            // Translate, Proofread, Translate active segment, AutoPrompt - so it
            // sits above the tabs and stays in view on all of them. It was inside
            // the Chat tab, where it read as a chat setting and could not be seen
            // from Batch Operations or Reports, which made it easy to run one
            // client's job with another client's bank (Michael, 16 Oct 2026).
            // Built in BuildChatTab with the rest of its wiring. Docked after the
            // tab control is added, then the tab control is brought to the front:
            // WinForms docks the Fill control last only when it is frontmost.
            Controls.Add(_superMemoryToolbar);
            _tabControl.BringToFront();

            // ─── Settings gear button – floats at top-right ──────────
            _btnSettings = new Button
            {
                Text = "\uE713",  // Settings gear from Segoe MDL2 Assets
                Size = new Size(UiScale.Pixels(26), UiScale.Pixels(22)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe MDL2 Assets", UiScale.FontSize(8f)),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                UseCompatibleTextRendering = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            _btnSettings.FlatAppearance.BorderSize = 0;
            _btnSettings.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnSettings.Click += (s, e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
            Core.ClickThrough.Attach(_btnSettings, () => SettingsRequested?.Invoke(this, EventArgs.Empty));

            // Help/about button (?) – floats to the left of the gear button
            _btnHelp = new Button
            {
                Text = "?",
                Size = new Size(UiScale.Pixels(26), UiScale.Pixels(22)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(8f), FontStyle.Bold),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                UseCompatibleTextRendering = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(0, UiScale.Pixels(1), 0, 0),
                Margin = Padding.Empty
            };
            _btnHelp.FlatAppearance.BorderSize = 0;
            _btnHelp.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnHelp.Click += OnHelpDropdown;
            Core.ClickThrough.Attach(_btnHelp, OnHelpDropdown);

            Controls.Add(_btnSettings);
            Controls.Add(_btnHelp);
            _btnSettings.BringToFront(); // render on top of the tab control
            _btnHelp.BringToFront();

            ResumeLayout(false);

            // Position buttons at top-right, and keep them there on resize
            Resize += (s, e) => PositionTopButtons();
            _tabControl.LocationChanged += (s, e) => PositionTopButtons();   // below the SuperMemory bar
            PositionTopButtons();
        }

        /// <summary>
        /// Builds the Chat tab contents inside the given TabPage.
        /// Layout: context strip (top) → input panel (bottom) → thinking indicator → chat area (fill)
        /// </summary>
        private void BuildChatTab(TabPage page)
        {
            // ─── Context strip (top) ──────────────────────────────
            _contextStrip = new Panel
            {
                Dock = DockStyle.Top,
                Height = UiScale.Pixels(28),
                BackColor = Color.FromArgb(248, 248, 248),
                Padding = new Padding(UiScale.Pixels(8), 0, UiScale.Pixels(60), 0)
            };

            _lblContext = new Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", UiScale.FontSize(7.5f)),
                // Material Design Green 800 – distinctive on the light grey
                // strip without being garish. Makes the language pair and
                // current source segment visually stand out as the most
                // important "where am I right now" hint in the panel.
                ForeColor = Color.FromArgb(46, 125, 50),
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "No document open",
                AutoEllipsis = true
            };
            _contextStrip.Controls.Add(_lblContext);

            // Font size buttons follow the universal "− on the left, + on
            // the right" zoom convention (browsers, macOS Books, Kindle,
            // iOS accessibility, the Workbench TermLens panel): a small "A"
            // on the left decreases the chat font, a big bold "A" on the
            // right increases it. We use font size as the sole visual cue
            // rather than tacking U+002B "+" / U+2212 "-" glyphs onto the
            // letter, because at low DPI those glyphs collapse into thin
            // strokes and a user reported he couldn't tell which was which
            // – he ended up clicking the smaller-font button thinking it
            // was the bigger one. Tooltips spell out which is which on
            // hover.
            var fontButtonTip = new ToolTip { AutoPopDelay = 6000, InitialDelay = 400 };

            var btnChatFontUp = new Button
            {
                Text = "A",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(11f), FontStyle.Bold),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            btnChatFontUp.FlatAppearance.BorderSize = 0;
            btnChatFontUp.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            btnChatFontUp.Click += OnChatFontIncrease;
            Core.ClickThrough.Attach(btnChatFontUp, OnChatFontIncrease);
            fontButtonTip.SetToolTip(btnChatFontUp, "Increase chat font size");

            var btnChatFontDown = new Button
            {
                Text = "A",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(7f), FontStyle.Regular),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            btnChatFontDown.FlatAppearance.BorderSize = 0;
            btnChatFontDown.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            btnChatFontDown.Click += OnChatFontDecrease;
            Core.ClickThrough.Attach(btnChatFontDown, OnChatFontDecrease);
            fontButtonTip.SetToolTip(btnChatFontDown, "Decrease chat font size");

            // TableLayoutPanel: deterministic [col 0][col 1] ordering AND
            // Dock=Fill cells so each button stretches to the full strip
            // height (centred on its baseline) – fixes bold-A clipping and
            // the visual offset we got with FlowLayoutPanel.
            var fontButtonHost = new TableLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = Color.Transparent
            };
            fontButtonHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Pixels(28)));
            fontButtonHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Pixels(28)));
            fontButtonHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            fontButtonHost.Controls.Add(btnChatFontDown, 0, 0);  // small a → left column
            fontButtonHost.Controls.Add(btnChatFontUp,   1, 0);  // big A   → right column
            _contextStrip.Controls.Add(fontButtonHost);

            // Thin separator line below context
            var contextSep = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 1,
                BackColor = Color.FromArgb(220, 220, 220)
            };
            _contextStrip.Controls.Add(contextSep);

            // ─── SuperMemory toolbar (placed above the tabs, in the constructor) ─
            _superMemoryToolbar = new SuperMemoryToolbar();
            _superMemoryToolbar.ConvertLegacyRequested += (s, e) =>
                ConvertLegacyBankRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.OverviewRequested += (s, e) =>
                OverviewRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.OpenFolderRequested += (s, e) =>
                OpenBankFolderRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.HarvestRequested += (s, e) =>
                HarvestTrackedChangesRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.ProjectInstructionsRequested += (s, e) =>
                ProjectInstructionsRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.RefreshRequested += (s, e) =>
                SuperMemoryRefreshRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.MemoryBankChanged += (s, e) =>
                MemoryBankChanged?.Invoke(this, e);
            _superMemoryToolbar.NewMemoryBankRequested += (s, e) =>
                NewMemoryBankRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.MatchByProjectNameRequested += (s, e) =>
                MatchByProjectNameRequested?.Invoke(this, EventArgs.Empty);
            _superMemoryToolbar.NoProjectBankRequested += (s, e) =>
                NoProjectBankRequested?.Invoke(this, EventArgs.Empty);

            // ─── Input panel (bottom) ─────────────────────────────
            _inputPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = UiScale.Pixels(90),
                Padding = new Padding(UiScale.Pixels(8), UiScale.Pixels(4), UiScale.Pixels(8), UiScale.Pixels(4)),
                BackColor = Color.FromArgb(250, 250, 250)
            };

            // Drag handle at top of input panel – allows vertical resizing
            _resizeHandle = new Panel
            {
                Dock = DockStyle.Top,
                Height = 5,
                Cursor = Cursors.SizeNS,
                BackColor = Color.FromArgb(235, 235, 235)
            };

            // Visual grip: thin line centred in the handle
            var gripLine = new Panel
            {
                Height = 1,
                BackColor = Color.FromArgb(190, 190, 190),
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top
            };
            _resizeHandle.Controls.Add(gripLine);
            _resizeHandle.Layout += (s, e) =>
            {
                gripLine.Location = new Point((_resizeHandle.Width / 2) - 30, 2);
                gripLine.Width = 60;
            };

            _resizeHandle.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _resizeDragging = true;
                _resizeDragStartY = _resizeHandle.PointToScreen(e.Location).Y;
                _resizeDragStartHeight = _inputPanel.Height;
                _resizeHandle.Capture = true;
            };
            _resizeHandle.MouseMove += (s, e) =>
            {
                if (!_resizeDragging) return;
                var currentY = _resizeHandle.PointToScreen(e.Location).Y;
                var delta = _resizeDragStartY - currentY; // positive = dragging up = taller
                _inputDesiredHeight = Math.Max(InputPanelMinimumHeight(),
                    Math.Min(UiScale.Pixels(InputPanelMaxHeight), _resizeDragStartHeight + delta));
                LayoutInputPanel();
            };
            _resizeHandle.MouseUp += (s, e) =>
            {
                _resizeDragging = false;
                _resizeHandle.Capture = false;
            };

            _inputPanel.Controls.Add(_resizeHandle);

            // Send / Stop / Clear: AutoSize with MinimumSize floor so the
            // labels don't clip ("Sto" / "Clea") at high Windows display
            // scaling. The previous fixed widths (60 / 48 / 48 logical) were
            // tight even at 100%; once UiScale.Pixels factored system DPI in
            // and the ambient font rendered the text wider than the
            // pre-scaled width predicted, the button clipped.
            _btnSend = new Button
            {
                Text = "Send",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(UiScale.Pixels(60), UiScale.Pixels(26)),
                Padding = new Padding(UiScale.Pixels(8), 0, UiScale.Pixels(8), 0),
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorTranslator.FromHtml("#D6EBFF"),
                ForeColor = Color.FromArgb(30, 30, 30),
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Left,
                TabIndex = 1
            };
            _btnSend.FlatAppearance.BorderColor = Color.FromArgb(180, 200, 220);
            _btnSend.Click += (s, e) => DoSend();
            Core.ClickThrough.Attach(_btnSend, () => DoSend());

            _btnStop = new Button
            {
                Text = "Stop",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(UiScale.Pixels(60), UiScale.Pixels(26)),
                Padding = new Padding(UiScale.Pixels(8), 0, UiScale.Pixels(8), 0),
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 230, 230),
                ForeColor = Color.FromArgb(30, 30, 30),
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Left,
                Visible = false,
                TabIndex = 2
            };
            _btnStop.FlatAppearance.BorderColor = Color.FromArgb(220, 180, 180);
            _btnStop.Click += (s, e) => StopRequested?.Invoke(this, EventArgs.Empty);
            Core.ClickThrough.Attach(_btnStop, () => StopRequested?.Invoke(this, EventArgs.Empty));

            _btnClear = new Button
            {
                Text = "Clear",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(UiScale.Pixels(60), UiScale.Pixels(26)),
                Padding = new Padding(UiScale.Pixels(8), 0, UiScale.Pixels(8), 0),
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(120, 120, 120),
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Left,
                TabIndex = 3
            };
            _btnClear.FlatAppearance.BorderSize = 0;
            _btnClear.FlatAppearance.MouseOverBackColor = Color.FromArgb(230, 230, 230);
            _btnClear.Click += (s, e) => ClearRequested?.Invoke(this, EventArgs.Empty);
            Core.ClickThrough.Attach(_btnClear, () => ClearRequested?.Invoke(this, EventArgs.Empty));

            // Attach button for browsing files (images + documents)
            _btnAttach = new Button
            {
                Text = "\uE723",  // Attach / paperclip icon in Segoe MDL2 Assets
                Size = new Size(UiScale.Pixels(28), UiScale.Pixels(26)),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe MDL2 Assets", UiScale.FontSize(9f)),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Left,
                TabIndex = 4,
                UseCompatibleTextRendering = true,
                TextAlign = ContentAlignment.MiddleCenter
            };
            _btnAttach.FlatAppearance.BorderSize = 0;
            _btnAttach.FlatAppearance.MouseOverBackColor = Color.FromArgb(230, 230, 230);
            _btnAttach.Click += OnAttachClick;
            Core.ClickThrough.Attach(_btnAttach, OnAttachClick);

            _lblStatus = new LinkLabel
            {
                Font = new Font("Segoe UI", UiScale.FontSize(7f)),
                LinkColor = Color.FromArgb(140, 140, 140),
                ActiveLinkColor = Color.FromArgb(100, 100, 100),
                VisitedLinkColor = Color.FromArgb(140, 140, 140),
                LinkBehavior = LinkBehavior.HoverUnderline,
                Text = "",
                // One line across its cell between the buttons, cut with "..."
                // when the pane is narrow (a Label wraps whenever it is tall
                // enough for two lines, so its height is one line); the buttons
                // set the row's height. Height set below, from the font.
                AutoSize = false,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(UiScale.Pixels(6), 0, UiScale.Pixels(4), 0),
                Cursor = Cursors.Hand
            };
            _lblStatus.Height = TextRenderer.MeasureText("Ag", _lblStatus.Font).Height + UiScale.Pixels(2);
            _lblStatus.LinkClicked += OnModelSelectorClicked;
            var modelTip = new ToolTip { AutoPopDelay = 5000, InitialDelay = 400 };
            modelTip.SetToolTip(_lblStatus, "Click to change model");

            _txtInput = new ChatInputTextBox
            {
                Multiline = true,
                AcceptsReturn = true,   // allow Enter keys as input (we handle send vs newline in KeyDown)
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Segoe UI", UiScale.FontSize(9f)),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, UiScale.Pixels(2), 0, UiScale.Pixels(2)),
                AllowDrop = true,
                TabIndex = 0
            };
            _txtInput.KeyDown += OnInputKeyDown;
            _txtInput.DragEnter += OnDragEnter;
            _txtInput.DragDrop += OnDragDrop;

            // ─── Attachment thumbnail strip ──────────────────────
            _attachmentStrip = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                MinimumSize = new Size(0, 0),
                MaximumSize = new Size(0, StripMaxHeight),  // max one row of thumbnails
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.FromArgb(250, 250, 250),
                Padding = new Padding(0),
                Margin = new Padding(0, 0, 0, UiScale.Pixels(2)),
                Visible = false,
                Anchor = AnchorStyles.Left | AnchorStyles.Top
            };

            // ─── Documents still sent (211) ──────────────────────
            _lblStillSent = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Height = StillSentHeight,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", UiScale.FontSize(7.5f)),
                ForeColor = Color.FromArgb(90, 90, 90),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, UiScale.Pixels(2)),
                Visible = false,
            };

            // Rows that size themselves: the documents still sent, the message
            // box (whatever height is left), the attachments, then Clear, attach,
            // the model line, Stop and Send. When the pane is short the message
            // box gives way, never the buttons (LayoutInputPanel).
            _buttonRow = new TableLayoutPanel
            {
                ColumnCount = 5,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = Color.Transparent
            };
            _buttonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttonRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _buttonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttonRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _btnClear.Margin = new Padding(0, 0, UiScale.Pixels(2), 0);
            _btnAttach.Margin = new Padding(0);
            _btnStop.Margin = new Padding(0, 0, UiScale.Pixels(4), 0);
            _btnSend.Margin = new Padding(0);
            _buttonRow.Controls.Add(_btnClear, 0, 0);
            _buttonRow.Controls.Add(_btnAttach, 1, 0);
            _buttonRow.Controls.Add(_lblStatus, 2, 0);
            _buttonRow.Controls.Add(_btnStop, 3, 0);
            _buttonRow.Controls.Add(_btnSend, 4, 0);

            _inputGrid = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 4,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(0, UiScale.Pixels(2), 0, 0),
                BackColor = Color.Transparent
            };
            _inputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _inputGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            _inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _inputGrid.Controls.Add(_lblStillSent, 0, 0);
            _inputGrid.Controls.Add(_txtInput, 0, 1);
            _inputGrid.Controls.Add(_attachmentStrip, 0, 2);
            _inputGrid.Controls.Add(_buttonRow, 0, 3);
            // Fill first, then the handle: WinForms docks later-added controls nearer the edge.
            _inputPanel.Controls.Add(_inputGrid);
            _resizeHandle.BringToFront();
            _inputDesiredHeight = UiScale.Pixels(90);

            // Tooltips for input buttons
            var inputTips = new ToolTip { AutoPopDelay = 5000, InitialDelay = 400 };
            inputTips.SetToolTip(_btnSend, "Send message (Enter)");
            inputTips.SetToolTip(_btnStop, "Stop AI response");
            inputTips.SetToolTip(_btnClear, "Clear conversation history");
            inputTips.SetToolTip(_btnAttach,
                "Attach files – images, documents, spreadsheets, and translation files\n" +
                "(Ctrl+V to paste images, or drag and drop)\n\n" +
                "Supported: docx, pdf, rtf, pptx, xlsx, csv, tsv,\n" +
                "tmx, sdlxliff, xliff, tbx, txt, md, html, json, xml,\n" +
                "png, jpg, gif, webp, bmp");
            inputTips.SetToolTip(_txtInput, "Type your message. Shift+Enter for new line.");
            inputTips.SetToolTip(_resizeHandle, "Drag to resize input area");
            inputTips.SetToolTip(_lblStatus, "Click to change model");

            // ─── Thinking indicator ───────────────────────────────
            _lblThinking = new Label
            {
                Dock = DockStyle.Bottom,
                Height = UiScale.Pixels(24),
                Font = new Font("Segoe UI", UiScale.FontSize(8f), FontStyle.Italic),
                ForeColor = Color.FromArgb(100, 100, 100),
                Text = "  Thinking\u2026",
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(252, 252, 252),
                Visible = false
            };

            // ─── Document context tick box (a strip of its own above the input) ──
            // Its own row, so it is always in view and takes nothing from the
            // input box or the button row, where the model name already competes
            // for room in a narrow pane. Quiet, like the model line.
            _chkIncludeDocument = new CheckBox
            {
                Text = BatchTranslateControl.DocumentContextLabel,
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Font = new Font("Segoe UI", UiScale.FontSize(7.5f)),
                ForeColor = Color.FromArgb(90, 90, 90),
                Checked = true,
                TabIndex = 5
            };
            _chkIncludeDocument.CheckedChanged += (s, e) =>
            {
                if (!_settingIncludeDocument) IncludeDocumentContextChanged?.Invoke(this, EventArgs.Empty);
            };
            var docTip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 400 };
            docTip.SetToolTip(_chkIncludeDocument,
                "Sends the whole document to the AI as context with every message, up to\r\n" +
                "the number of segments set as Max segments in AI Settings, so the AI can\r\n" +
                "see what kind of document this is and what the rest of it says.\r\n\r\n" +
                "It costs more input tokens. Untick it to spend less.\r\n\r\n" +
                "Followed by Chat and QuickLauncher. The batch features have a tick box\r\n" +
                "of their own, on the Batch Operations tab.");
            var documentStrip = _documentStrip = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = UiScale.Pixels(22),
                Padding = new Padding(UiScale.Pixels(10), 0, UiScale.Pixels(8), 0),
                BackColor = Color.FromArgb(250, 250, 250)
            };
            documentStrip.Controls.Add(_chkIncludeDocument);

            // ─── Chat message area (fill) ─────────────────────────
            _chatPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.White,
                Padding = new Padding(0, 4, 0, 4)
            };

            _messageFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                // AutoSize is DELIBERATELY off. The AutoSize + AutoScrollMinSize
                // combination proved impossible to make reliable in WinForms:
                // even with GrowAndShrink, the FlowLayoutPanel's Height
                // routinely drifted out of sync with its actual children's
                // bottoms (sometimes because PerformLayout had not yet run,
                // sometimes because the panel cached a stale preferred size,
                // sometimes for reasons I could not reproduce). The visible
                // symptom was ghost white space below the last bubble that
                // users could scroll through – and worse, new messages
                // landing in that white space, invisible to the user.
                //
                // The fix is to take AutoSize off entirely and set the
                // panel's Height manually from the actual last child's
                // bottom in UpdateChatScrollRange. This is deterministic:
                // after every add/remove/resize, _messageFlow.Height is
                // set to exactly the content height, the parent panel's
                // AutoScrollMinSize tracks it automatically, and there is
                // no ghost space anywhere.
                AutoSize = false,
                Height = 0,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.White,
                Padding = new Padding(0)
            };
            _chatPanel.Controls.Add(_messageFlow);

            // Track whether the user has manually scrolled away from the
            // bottom of the chat. When they have, ScrollChatToBottom() is a
            // no-op so reading older content during a long-running operation
            // is not interrupted by progress messages or thinking-bubble
            // animation ticks. The flag is reset to false when the user
            // scrolls back to within ~50px of the bottom.
            //
            // Programmatic scrolls fire the same Scroll event, so we wrap
            // them in _suppressScrollEvent to prevent them from being
            // misinterpreted as the user scrolling away.
            _chatPanel.Scroll += (s, e) =>
            {
                if (_suppressScrollEvent) return;
                if (_chatPanel == null) return;
                try
                {
                    var distanceFromBottom = _chatPanel.VerticalScroll.Maximum
                        - (_chatPanel.VerticalScroll.Value + _chatPanel.ClientSize.Height);
                    _userScrolledUp = distanceFromBottom > 50;
                }
                catch { }
            };

            // Add controls to the tab page in correct dock order
            // (bottom first, then top, then fill)
            page.Controls.Add(_chatPanel);
            page.Controls.Add(_lblThinking);
            page.Controls.Add(documentStrip);   // directly above the input panel
            page.Controls.Add(_inputPanel);
            page.Controls.Add(_contextStrip);

            // The input panel's height follows the pane (LayoutInputPanel).
            _chatPage = page;
            _chatPanel.Resize += (s, e) => RelayoutBubbles();
            page.Layout += (s, e) => LayoutInputPanel();
        }

        /// <summary>
        /// Sets the chat bubble font size. Called by the ViewPart on startup
        /// to restore the persisted size.
        /// </summary>
        public void SetChatFontSize(float sizeInPoints)
        {
            _chatFontSize = Math.Max(7f, Math.Min(16f, sizeInPoints));
        }

        /// <summary>Current chat font size in points.</summary>
        public float ChatFontSize => _chatFontSize;

        private void OnChatFontIncrease(object sender, EventArgs e)
        {
            _chatFontSize = Math.Min(_chatFontSize + 0.5f, 16f);
            ChatFontSizeChanged?.Invoke(this, EventArgs.Empty);
            RebuildBubblesWithNewFont();
        }

        private void OnChatFontDecrease(object sender, EventArgs e)
        {
            _chatFontSize = Math.Max(_chatFontSize - 0.5f, 7f);
            ChatFontSizeChanged?.Invoke(this, EventArgs.Empty);
            RebuildBubblesWithNewFont();
        }

        private void RebuildBubblesWithNewFont()
        {
            if (_chatPanel == null || _messageFlow == null) return;
            var w = _chatPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            _messageFlow.SuspendLayout();
            foreach (Control ctrl in _messageFlow.Controls)
            {
                var bubble = ctrl as ChatBubble;
                bubble?.UpdateFontSize(_chatFontSize, w);
            }
            _messageFlow.ResumeLayout(true);
        }

        private void PositionTopButtons()
        {
            if (_btnHelp == null || _btnSettings == null) return;
            // Help "?" at far right, gear to its left - on the tab row, which
            // starts below the SuperMemory bar.
            var top = (_tabControl?.Top ?? 0) + 1;
            _btnHelp.Location = new Point(Width - _btnHelp.Width - 2, top);
            _btnSettings.Location = new Point(_btnHelp.Left - _btnSettings.Width, top);
        }

        private void OnHelpDropdown(object sender, EventArgs e)
        {
            string topic;
            string label;
            switch (SelectedTabNumber())
            {
                case -1:
                    topic = HelpSystem.Topics.MatchesTab;
                    label = "Matches tab Help";
                    break;
                case 1:
                    if (_batchTranslateControl.IsClipboardMode)
                    {
                        topic = HelpSystem.Topics.ClipboardMode;
                        label = "Clipboard Mode Help";
                    }
                    else if (_batchTranslateControl.CurrentMode == BatchMode.Proofread)
                    {
                        topic = HelpSystem.Topics.AiProofreader;
                        label = "AI Proofreader Help";
                    }
                    else if (_batchTranslateControl.CurrentMode == BatchMode.Revise)
                    {
                        topic = HelpSystem.Topics.Revise;
                        label = "Revise Help";
                    }
                    else
                    {
                        topic = HelpSystem.Topics.BatchTranslate;
                        label = "Batch Translate Help";
                    }
                    break;
                case 2:
                    // Import / Export tab was inserted between Batch and
                    // Reports in v4.20.7; Reports and SuperSearch indices
                    // bumped accordingly.
                    topic = HelpSystem.Topics.ImportExport;
                    label = "Import/Export Help";
                    break;
                case 3:
                    topic = HelpSystem.Topics.Reports;
                    label = "Reports Help";
                    break;
                case 4:
                    topic = HelpSystem.Topics.SuperSearch;
                    label = "SuperSearch Help";
                    break;
                default:
                    topic = HelpSystem.Topics.AiAssistantChat;
                    label = "Supervertaler Help";
                    break;
            }

            var menu = new ContextMenuStrip();
            menu.Items.Add(label, null, (s, ev) =>
                HelpSystem.OpenHelp(topic));
            // Add SuperMemory help on Chat tab (where the toolbar lives)
            if (SelectedTabNumber() == 0)
            {
                menu.Items.Add("SuperMemory Help", null, (s, ev) =>
                    HelpSystem.OpenHelp(HelpSystem.Topics.SuperMemory));
            }
            // AI Cost Guide is relevant on every tab – Chat shows per-message cost
            // estimates, Batch shows whole-run estimates, Reports shows the prompt
            // log with token/cost columns. The guide explains they are estimates
            // and links to each provider's actual usage console.
            menu.Items.Add("AI Cost Guide", null, (s, ev) =>
                HelpSystem.OpenHelp(HelpSystem.Topics.AiCostGuide));
            menu.Items.Add("-");  // separator
            menu.Items.Add("About Supervertaler for Trados", null, (s, ev) =>
            {
                using (var dlg = new AboutDialog())
                    dlg.ShowDialog(FindForm());
            });
            menu.Show(_btnHelp, new Point(0, _btnHelp.Height));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                string topic;
                switch (SelectedTabNumber())
                {
                    case -1: topic = HelpSystem.Topics.MatchesTab; break;
                    case 1: topic = _batchTranslateControl.IsClipboardMode
                                ? HelpSystem.Topics.ClipboardMode
                                : _batchTranslateControl.CurrentMode == BatchMode.Proofread
                                    ? HelpSystem.Topics.AiProofreader
                                    : _batchTranslateControl.CurrentMode == BatchMode.Revise
                                        ? HelpSystem.Topics.Revise
                                        : HelpSystem.Topics.BatchTranslate; break;
                    case 2: topic = HelpSystem.Topics.ImportExport; break;
                    case 3: topic = HelpSystem.Topics.Reports; break;
                    case 4: topic = HelpSystem.Topics.SuperSearch; break;
                    default: topic = HelpSystem.Topics.AiAssistantChat; break;
                }
                HelpSystem.OpenHelp(topic);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// Gives the input panel its height: the one asked for (default or
        /// dragged), but never less than its own rows need - the buttons and the
        /// model line whole, and a message box of at least one line - and, when
        /// the pane is short, no more than the pane has left over. The rows inside
        /// lay themselves out (<see cref="_inputGrid"/>); the message box takes
        /// what remains.
        /// </summary>
        private void LayoutInputPanel()
        {
            var p = _inputPanel;
            if (p == null || _inputGrid == null) return;

            if (_attachmentStrip.Visible && _inputGrid.ClientSize.Width > 0)
                _attachmentStrip.MaximumSize = new Size(_inputGrid.ClientSize.Width, StripMaxHeight);

            var min = InputPanelMinimumHeight();
            var want = Math.Max(min, _inputDesiredHeight);
            if (_chatPage != null && _chatPage.ClientSize.Height > 0)
            {
                // What the other strips leave; the chat area above may go to nothing.
                var left = _chatPage.ClientSize.Height
                    - (_contextStrip?.Height ?? 0)
                    - (_documentStrip?.Height ?? 0)
                    - (_lblThinking != null && _lblThinking.Visible ? _lblThinking.Height : 0);
                want = Math.Max(min, Math.Min(want, left));
            }
            if (p.Height != want) p.Height = want;
        }

        /// <summary>The least height the input panel's rows need: the handle,
        /// the documents-still-sent line and the attachments when shown, one line
        /// of the message box, and the button row as tall as its buttons.</summary>
        private int InputPanelMinimumHeight()
        {
            var h = _inputPanel.Padding.Vertical + _resizeHandle.Height + _inputGrid.Padding.Vertical;
            if (_stillSentShown) h += _lblStillSent.Height + _lblStillSent.Margin.Vertical;
            if (_attachmentStrip.Visible) h += _attachmentStrip.Height + _attachmentStrip.Margin.Vertical;
            h += _txtInput.Font.Height + UiScale.Pixels(8) + _txtInput.Margin.Vertical;
            h += _buttonRow.GetPreferredSize(Size.Empty).Height + _buttonRow.Margin.Vertical;
            return h;
        }

        private void RelayoutBubbles()
        {
            if (_chatPanel == null || _chatPanel.Width < 50) return;
            var w = _chatPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            foreach (Control ctrl in _messageFlow.Controls)
            {
                var bubble = ctrl as ChatBubble;
                bubble?.RecalculateSize(w);
            }
            // Recompute the manual AutoScrollMinSize to reflect the new
            // bubble heights. Without this, widening the chat panel (which
            // makes bubbles shorter) would leave the scroll range pointing
            // at the previous taller state – the ghost white space bug.
            UpdateChatScrollRange();
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            // Ctrl+V with image on clipboard – intercept for image paste
            if (e.Control && e.KeyCode == Keys.V)
            {
                if (Clipboard.ContainsImage())
                {
                    e.SuppressKeyPress = true;
                    AddImageFromClipboard();
                    return;
                }
            }

            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                DoSend();
            }
            else if (e.KeyCode == Keys.Enter && e.Shift)
            {
                // Explicitly insert newline for Shift+Enter – Trados may intercept
                // the default TextBox handling, so we do it manually
                e.SuppressKeyPress = true;
                var selStart = _txtInput.SelectionStart;
                _txtInput.Text = _txtInput.Text.Insert(selStart, Environment.NewLine);
                _txtInput.SelectionStart = selStart + Environment.NewLine.Length;
            }
        }

        // ─── Image Attachment Methods ────────────────────────────

        private void AddImageFromClipboard()
        {
            if (_pendingImages.Count >= MaxImages) return;

            try
            {
                var img = Clipboard.GetImage();
                if (img == null) return;

                using (var ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    var data = ms.ToArray();
                    if (data.Length > MaxImageBytes) return;

                    var attachment = new ImageAttachment
                    {
                        Data = data,
                        MimeType = "image/png",
                        FileName = $"paste_{DateTime.Now:HHmmss}.png",
                        Width = img.Width,
                        Height = img.Height
                    };
                    AddImage(attachment);
                }
            }
            catch { /* Clipboard access may fail */ }
        }

        private void AddImageFromFile(string filePath)
        {
            if (_pendingImages.Count >= MaxImages) return;

            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                string mimeType;
                switch (ext)
                {
                    case ".png": mimeType = "image/png"; break;
                    case ".jpg": case ".jpeg": mimeType = "image/jpeg"; break;
                    case ".gif": mimeType = "image/gif"; break;
                    case ".webp": mimeType = "image/webp"; break;
                    case ".bmp": mimeType = "image/bmp"; break;
                    default: return; // unsupported format
                }

                var data = File.ReadAllBytes(filePath);
                if (data.Length > MaxImageBytes) return;

                // Get dimensions
                int w = 0, h = 0;
                try
                {
                    using (var ms = new MemoryStream(data))
                    using (var img = Image.FromStream(ms, false, false))
                    {
                        w = img.Width;
                        h = img.Height;
                    }
                }
                catch { }

                var attachment = new ImageAttachment
                {
                    Data = data,
                    MimeType = mimeType,
                    FileName = Path.GetFileName(filePath),
                    Width = w,
                    Height = h
                };
                AddImage(attachment);
            }
            catch { /* File read failure */ }
        }

        private void AddImage(ImageAttachment attachment)
        {
            _pendingImages.Add(attachment);
            AddThumbnailToStrip(attachment);
            UpdateAttachmentStripVisibility();
            LayoutInputPanel();
        }

        private void RemoveImage(ImageAttachment attachment)
        {
            _pendingImages.Remove(attachment);
            RemoveStripItem(attachment);
            UpdateAttachmentStripVisibility();
            LayoutInputPanel();
        }

        // ─── Document attachments ─────────────────────────────────

        private void AddDocumentFromFile(string filePath)
        {
            // A PDF goes as the file, or as its text if the translator chooses (AiAssistantControl.Pdf.cs).
            if (ChatAttachmentFiles.IsPdf(filePath)) { AddPdfFromFile(filePath); return; }
            if (_pendingDocuments.Count + _readingPdfs >= MaxDocuments) return;

            try
            {
                var fi = new FileInfo(filePath);
                if (!fi.Exists) return;

                var extractedText = Supervertaler.Core.ChatDocumentText.ExtractText(filePath);

                var doc = new DocumentAttachment
                {
                    FileName = fi.Name,
                    ExtractedText = extractedText,
                    FileSize = fi.Length
                };
                AddDocument(doc);
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(),
                    $"Could not read file:\n{ex.Message}",
                    "Attachment Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void AddDocument(DocumentAttachment doc)
        {
            _pendingDocuments.Add(doc);
            AddDocumentChipToStrip(doc);
            UpdateAttachmentStripVisibility();
            LayoutInputPanel();
        }

        private void RemoveDocument(DocumentAttachment doc)
        {
            _pendingDocuments.Remove(doc);
            _pdfChoices.Remove(doc);
            RemoveStripItem(doc);
            UpdateAttachmentStripVisibility();
            LayoutInputPanel();
        }

        private void AddDocumentChipToStrip(DocumentAttachment doc)
        {
            // Container panel for document chip + remove button
            var chipPanel = new Panel
            {
                Size = new Size(ChipSize, ChipSize),
                Margin = new Padding(2),
                Tag = doc
            };

            // Document icon area (file icon instead of image thumbnail)
            var iconLabel = new Label
            {
                Size = new Size(ChipPicture, ChipPicture),
                Location = new Point(0, 0),
                BackColor = Color.FromArgb(235, 243, 254),
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe MDL2 Assets", UiScale.FontSize(16f)),
                ForeColor = Color.FromArgb(80, 120, 180),
                Text = GetDocumentIcon(doc.FileName),
                Cursor = Cursors.Hand
            };


            // Tooltip with filename and size (a PDF has its own, with the choice: DecoratePdfChip)
            if (!_pdfChoices.ContainsKey(doc))
            {
                var sizeStr = ChatDocumentText.FormatFileSize(doc.FileSize);
                var tip = new ToolTip();
                tip.SetToolTip(iconLabel, $"{doc.FileName} ({sizeStr})");
            }

            chipPanel.Controls.Add(iconLabel);
            // ✕ remove, inside the picture's top-right corner
            RemoveCorner(iconLabel, () => RemoveDocument(doc));
            DecoratePdfChip(chipPanel, iconLabel, doc);

            _attachmentStrip.Controls.Add(chipPanel);
        }

        private static string GetDocumentIcon(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            switch (ext)
            {
                case ".pdf": return "\uEA90";         // PDF icon
                case ".docx": case ".doc": case ".rtf":
                    return "\uE8A5";                  // Document icon
                case ".pptx": case ".ppt":
                    return "\uEE71";                  // Slideshow icon
                case ".xlsx": case ".xls": case ".csv": case ".tsv":
                    return "\uE80A";                  // Grid/table icon
                case ".tmx": case ".sdlxliff": case ".xliff": case ".xlf": case ".tbx":
                    return "\uE8C1";                  // Switch/translate icon
                default: return "\uE8A5";             // Generic document icon
            }
        }

        // ─── Shared attachment helpers ─────────────────────────────

        private void RemoveStripItem(object tag)
        {
            for (int i = _attachmentStrip.Controls.Count - 1; i >= 0; i--)
            {
                if (_attachmentStrip.Controls[i].Tag == tag)
                {
                    var ctrl = _attachmentStrip.Controls[i];
                    _attachmentStrip.Controls.RemoveAt(i);
                    ctrl.Dispose();
                    break;
                }
            }
        }

        private void ClearAttachments()
        {
            _pendingImages.Clear();
            _pendingDocuments.Clear();
            _pdfChoices.Clear();
            _attachmentStrip.SuspendLayout();
            foreach (Control ctrl in _attachmentStrip.Controls)
                ctrl.Dispose();
            _attachmentStrip.Controls.Clear();
            _attachmentStrip.ResumeLayout();
            UpdateAttachmentStripVisibility();
            LayoutInputPanel();
        }

        private bool HasPendingAttachments => _pendingImages.Count > 0 || _pendingDocuments.Count > 0;

        private void UpdateAttachmentStripVisibility()
        {
            _attachmentStrip.Visible = HasPendingAttachments;
            UpdateInputPanelHeight();
        }

        /// <summary>
        /// Grow the input panel for the attachment strip and the still-sent line.
        /// Scaled like the chips in it: at 125% the unscaled 140 left the strip too
        /// low for its chips (211).
        /// </summary>
        private void UpdateInputPanelHeight()
        {
            _inputDesiredHeight = UiScale.Pixels(HasPendingAttachments ? 140 : 90) + (_stillSentShown ? StillSentHeight + 2 : 0);
            LayoutInputPanel();
        }

        // ─── Documents still sent (211) ───────────────────────────

        private Label _lblStillSent;
        private readonly ToolTip _stillSentTip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
        /// <summary>Kept apart from Visible, which reads false while the pane is hidden.</summary>
        private bool _stillSentShown;
        private static int StillSentHeight => UiScale.Pixels(16);

        /// <summary>
        /// Name the documents the next questions still send, with how many more
        /// questions each goes with; none hides the line. Called by the pane after
        /// each question, Clear and loading a saved chat.
        /// </summary>
        public void ShowStillSent(List<ChatAttachmentCost.StillSentDocument> still)
        {
            var text = StillSentText(still);
            _stillSentShown = text != null;
            _lblStillSent.Text = text ?? "";
            _lblStillSent.Visible = _stillSentShown;
            _stillSentTip.SetToolTip(_lblStillSent, text == null ? null :
                text + "\n\n" + ChatAttachmentCost.StillSentExplained + "\nClear empties the chat and this list.");
            UpdateInputPanelHeight();
            LayoutInputPanel();
        }

        /// <summary>"Still sent with your next questions: EP.pdf as text (2 more), notes.docx (1 more)", or null (core's wording, shared with memoQ).</summary>
        internal static string StillSentText(List<ChatAttachmentCost.StillSentDocument> still) => ChatAttachmentCost.StillSentLine(still);

        // ─── Chip sizes ───────────────────────────────────────────

        /// <summary>
        /// The remove corner of a chip: a Label, not a Button. A flat Button's own
        /// text padding clipped the × to a "v" in Studio 2026 at 125%, and it had
        /// no tooltip; a solid red square was too loud, and a pale one hid part of
        /// the picture's border (Michael, 28 Nov). Now it looks like Studio's own
        /// pane close button, which Michael showed as the model: a small, thin,
        /// dark-grey ✕ with no background, inside the picture with a little margin
        /// from its border, so the border stays whole all round; under the mouse a
        /// light grey highlight. The square (14 px scaled) is the click area,
        /// larger than the ✕ in it. The chat PDF test measures all this at 100%
        /// to 200%.
        /// </summary>
        internal Label RemoveCorner(Control picture, Action remove)
        {
            var corner = new Label
            {
                Name = "removeCorner",
                Text = "✕", // ✕
                AutoSize = false,
                Size = new Size(ChipRemove, ChipRemove),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", UiScale.FontSize(6.5f), FontStyle.Regular),
                ForeColor = RemoveRestFore,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
            };
            corner.Click += (s, e) => remove();
            corner.MouseEnter += (s, e) => { corner.BackColor = Color.FromArgb(218, 218, 218); corner.ForeColor = Color.FromArgb(30, 30, 30); };
            corner.MouseLeave += (s, e) => { corner.BackColor = Color.Transparent; corner.ForeColor = RemoveRestFore; };
            _removeTips.SetToolTip(corner, "Remove this attachment");
            picture.Controls.Add(corner);
            corner.BringToFront();
            // The picture's inside is only final once its border is applied (the
            // first ClientSize is the whole size): keep the corner in the top-right
            // of the inside, never on the border.
            EventHandler place = (s, e) => corner.Location = new Point(Math.Max(0, picture.ClientSize.Width - corner.Width - ChipRemoveMargin), ChipRemoveMargin);
            picture.ClientSizeChanged += place;
            picture.HandleCreated += place;
            place(null, EventArgs.Empty);
            return corner;
        }

        private static readonly Color RemoveRestFore = Color.FromArgb(70, 70, 70);

        private readonly ToolTip _removeTips = new ToolTip { InitialDelay = 300 };


        /// <summary>A chip in the attachment strip, its picture and its remove corner, all scaled together.</summary>
        private static int ChipSize => UiScale.Pixels(54);
        private static int ChipPicture => UiScale.Pixels(48);
        private static int ChipRemove => UiScale.Pixels(14);
        /// <summary>The gap between the remove ✕'s square and the picture's border.</summary>
        private static int ChipRemoveMargin => UiScale.Pixels(2);
        private static int StripMaxHeight => ChipSize + 6;

        private void AddThumbnailToStrip(ImageAttachment attachment)
        {
            // Container panel for thumbnail + remove button
            var thumbPanel = new Panel
            {
                Size = new Size(ChipSize, ChipSize),
                Margin = new Padding(2),
                Tag = attachment
            };

            // Thumbnail image
            var picBox = new PictureBox
            {
                Size = new Size(ChipPicture, ChipPicture),
                Location = new Point(0, 0),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(240, 240, 240),
                BorderStyle = BorderStyle.FixedSingle,
                Cursor = Cursors.Hand
            };

            try
            {
                using (var ms = new MemoryStream(attachment.Data))
                {
                    picBox.Image = Image.FromStream(ms);
                }
            }
            catch
            {
                picBox.BackColor = Color.FromArgb(200, 200, 200);
            }


            // Tooltip with filename
            var tip = new ToolTip();
            tip.SetToolTip(picBox, attachment.FileName);

            thumbPanel.Controls.Add(picBox);
            // ✕ remove, inside the thumbnail's top-right corner
            RemoveCorner(picBox, () => RemoveImage(attachment));

            _attachmentStrip.Controls.Add(thumbPanel);
        }

        // ─── Drag and Drop ─────────────────────────────────────

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && HasSupportedFiles(files))
                {
                    e.Effect = DragDropEffects.Copy;
                    return;
                }
            }

            e.Effect = DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null) return;

            foreach (var file in files)
            {
                if (ChatAttachmentFiles.IsImageFile(file))
                {
                    if (_pendingImages.Count < MaxImages)
                        AddImageFromFile(file);
                }
                else if (ChatAttachmentFiles.IsDocumentFile(file))
                {
                    if (_pendingDocuments.Count < MaxDocuments)
                        AddDocumentFromFile(file);
                }
            }
        }

        private static bool HasSupportedFiles(string[] files)
        {
            foreach (var f in files)
                if (ChatAttachmentFiles.IsImageFile(f) || ChatAttachmentFiles.IsDocumentFile(f))
                    return true;
            return false;
        }

        // ─── Attach button (file browse) ─────────────────────

        private void OnAttachClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Attach File",
                Filter =
                    "All supported files|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;" +
                    "*.docx;*.doc;*.pdf;*.rtf;*.pptx;*.ppt;*.xlsx;*.xls;*.csv;*.tsv;" +
                    "*.tmx;*.sdlxliff;*.xliff;*.xlf;*.tbx;*.txt;*.md;*.htm;*.html;*.json;*.xml|" +
                    "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp|" +
                    "Documents|*.docx;*.doc;*.pdf;*.rtf;*.pptx;*.ppt|" +
                    "Spreadsheets|*.xlsx;*.xls;*.csv;*.tsv|" +
                    "Translation files|*.tmx;*.sdlxliff;*.xliff;*.xlf;*.tbx|" +
                    "Text files|*.txt;*.md;*.htm;*.html;*.json;*.xml|" +
                    "All files|*.*",
                Multiselect = true
            })
            {
                if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    foreach (var file in dlg.FileNames)
                    {
                        if (ChatAttachmentFiles.IsImageFile(file))
                        {
                            if (_pendingImages.Count < MaxImages)
                                AddImageFromFile(file);
                        }
                        else if (ChatAttachmentFiles.IsDocumentFile(file))
                        {
                            if (_pendingDocuments.Count < MaxDocuments)
                                AddDocumentFromFile(file);
                        }
                    }
                }
            }
        }

        // ─── Send ──────────────────────────────────────────────

        internal void DoSend()
        {
            if (_isThinking) return;

            // User-initiated action – re-engage auto-scroll so their message
            // and the AI response land in view even if they had previously
            // scrolled up to read history.
            ReengageAutoScroll();

            var text = _txtInput.Text?.Trim();

            // Allow sending attachments even without text
            var hasText = !string.IsNullOrEmpty(text);
            var hasImages = _pendingImages.Count > 0;
            var hasDocs = _pendingDocuments.Count > 0;

            if (!hasText && !hasImages && !hasDocs) return;

            // A PDF still being read, or one this model cannot take: nothing is sent,
            // what was typed stays in the box, and a notice in the chat says why
            // (shown only; never saved or sent to the model).
            var pdfProblem = _readingPdfs > 0
                ? "The attached PDF is still being read. Send again in a moment."
                : UnsendablePdfProblem();
            if (pdfProblem != null)
            {
                AddMessage(ChatPrompt.Notice(pdfProblem));
                return;
            }

            _txtInput.Clear();

            // Capture and clear pending images
            List<ImageAttachment> images = null;
            if (hasImages)
                images = new List<ImageAttachment>(_pendingImages);

            // Capture and clear pending documents
            List<DocumentAttachment> documents = null;
            if (hasDocs)
                documents = PreparedDocuments();

            if (hasImages || hasDocs)
                ClearAttachments();

            var displayText = _pendingDisplayText;
            _pendingDisplayText = null;
            var maxTokens = _pendingMaxTokens;
            _pendingMaxTokens = null;
            var showAsStatus = _pendingShowAsStatus;
            _pendingShowAsStatus = false;
            var promptName = _pendingPromptName;
            _pendingPromptName = null;
            var feature = _pendingFeature;
            _pendingFeature = null;

            SendRequested?.Invoke(this, new ChatSendEventArgs
            {
                Text = text ?? "",
                Images = images,
                Documents = documents,
                DisplayText = displayText,
                MaxTokens = maxTokens,
                ShowAsStatus = showAsStatus,
                PromptName = promptName,
                Feature = feature
            });
        }

        /// <summary>
        /// Reentry guard for <see cref="UpdateChatScrollRange"/> – the
        /// <see cref="Panel.AutoScrollMinSize"/> setter can trigger layout
        /// events which in turn call back into this method.
        /// </summary>
        private bool _updatingScrollRange;

        /// <summary>
        /// Clears <see cref="_userScrolledUp"/> so the next
        /// <see cref="ScrollChatToBottom"/> call actually scrolls. Call this
        /// at the top of every user-initiated action that adds a chat bubble
        /// (toolbar button click, Send, memory bank switch, etc.).
        ///
        /// The rationale: <see cref="_userScrolledUp"/> was introduced to
        /// stop the chat from yanking the user back to the bottom every
        /// time a new AI-streamed message arrived while they were reading
        /// history. That goal is still valid – but it was too aggressive:
        /// if the user had scrolled up earlier and then clicked an action
        /// button, the flag was still set to true, and the new progress
        /// bubble from the click landed below the viewport with no scroll.
        /// The user saw the button go grey but nothing else, which is
        /// exactly the "I clicked Health Check and no message appeared"
        /// symptom reported during real-world use.
        ///
        /// Resetting the flag here means: "the user just took an explicit
        /// action; they obviously want to see what happens next, so give
        /// them one scroll-to-bottom for free, then go back to respecting
        /// whatever scroll position they choose from there on".
        /// </summary>
        public void ReengageAutoScroll()
        {
            _userScrolledUp = false;
        }

        /// <summary>
        /// Manually computes and sets <see cref="Panel.AutoScrollMinSize"/>
        /// on the chat panel based on the actual positions of child bubbles
        /// in the message flow. This bypasses WinForms' automatic AutoScroll
        /// range computation, which has repeatedly been shown to get out of
        /// sync with the real content – sometimes because AutoSize does not
        /// recompute in time, sometimes because a docked-Top child with
        /// AutoSize inherits stale dimensions from an earlier layout at a
        /// different chat panel width, and sometimes for reasons I still
        /// cannot fully explain. The symptom is ghost white space below the
        /// last bubble that the user can scroll through.
        ///
        /// Call this after any add / remove / resize of children in
        /// <c>_messageFlow</c>. <see cref="ScrollChatToBottom"/> calls it
        /// internally before scrolling so the scroll target is always
        /// computed against an up-to-date scroll range.
        /// </summary>
        private void UpdateChatScrollRange()
        {
            if (_chatPanel == null || _messageFlow == null) return;
            if (_updatingScrollRange) return;

            _updatingScrollRange = true;
            _suppressScrollEvent = true;
            try
            {
                // Force the FlowLayoutPanel to lay out its children at
                // their current preferred sizes. After this, each child's
                // Top and Bottom properties reflect the latest positions.
                _messageFlow.PerformLayout();

                // Find the actual bottom of the content (the last child's
                // Bottom, in _messageFlow's local coord space). Using the
                // max across all children is defensive against any out-of-
                // order layout; in practice with TopDown/WrapContents=false
                // the last child always has the greatest Bottom.
                int maxChildBottom = 0;
                foreach (Control ctrl in _messageFlow.Controls)
                {
                    if (ctrl.Bottom > maxChildBottom)
                        maxChildBottom = ctrl.Bottom;
                }

                // Set _messageFlow.Height MANUALLY to exactly match the
                // children's total height plus a small breathing margin.
                // With AutoSize off, this is the authoritative source of
                // the FlowLayoutPanel's height – there is no AutoSize
                // machinery to fight with, no stale cached preferred size,
                // no ghost space beyond the last child.
                //
                // The parent _chatPanel has AutoScroll = true and will
                // automatically compute its AutoScrollMinSize from its
                // docked child's Bottom. Because _messageFlow.Height now
                // exactly matches the content, _chatPanel's scroll range
                // also exactly matches. No more ghost white space, no more
                // "scroll to bottom lands in empty void" bug.
                int desiredHeight = Math.Max(0, maxChildBottom + 4);
                if (_messageFlow.Height != desiredHeight)
                    _messageFlow.Height = desiredHeight;

                // Belt and braces: also explicitly set AutoScrollMinSize on
                // the parent. In cases where _chatPanel's automatic scroll
                // range tracking lags the child resize by a layout cycle,
                // this ensures the scroll range is correct right now.
                //
                // IMPORTANT: AutoScrollMinSize is in unscrolled (logical)
                // coordinates and must reflect the FULL content size – it
                // is NOT the bottom of the child in the currently-scrolled
                // viewport. _messageFlow.Top reads as a negative number
                // when the user has scrolled down (it's the scroll offset
                // applied to the docked child). The previous formula
                // ``_messageFlow.Top + desiredHeight`` therefore collapsed
                // to roughly the viewport height as soon as the user was
                // scrolled to the bottom of a long history, which clamped
                // the scrollbar back to 0 and snapped the panel to the
                // top, leaving the new bubble below the now-impossible
                // scroll range. (Reported by a user as "the chat scrolls
                // upwards automatically and there is no response" with
                // 23+ chat messages or a 40k-char AutoPrompt response.)
                //
                // Use desiredHeight directly: _messageFlow always lives at
                // logical y=0 inside _chatPanel (it's the only child, no
                // header above it), so the unscrolled bottom is just the
                // content height.
                _chatPanel.AutoScrollMinSize = new Size(0, desiredHeight);
            }
            finally
            {
                _updatingScrollRange = false;
                // Re-enable user-scroll detection on the next message pump
                // cycle so any Scroll events fired by the height changes
                // above are processed first under the suppression.
                if (_chatPanel.IsHandleCreated)
                    _chatPanel.BeginInvoke(new Action(() => _suppressScrollEvent = false));
                else
                    _suppressScrollEvent = false;
            }
        }

        /// <summary>
        /// Scrolls the chat panel so that the most recently added bubble is
        /// visible. Calls <see cref="UpdateChatScrollRange"/> first so the
        /// scroll target is computed against an accurate range, then uses
        /// <see cref="Panel.ScrollControlIntoView"/> on the last child of
        /// the message flow – the WinForms-recommended "make this control
        /// visible" API, which handles coordinate-space conversions and
        /// clamps to the actual scroll range.
        ///
        /// Respects <see cref="_userScrolledUp"/> – if the user has manually
        /// scrolled away from the bottom by more than ~50 px, this is a
        /// no-op so reading older content is not interrupted by progress
        /// messages or thinking-bubble animation ticks. The user can
        /// re-engage auto-scroll by scrolling back to the bottom themselves.
        /// </summary>
        private void ScrollChatToBottom()
        {
            if (_chatPanel == null || _messageFlow == null) return;

            // Deliberately do NOT early-return on _userScrolledUp here –
            // even when we end up not scrolling, UpdateChatScrollRange still
            // needs to run so the scroll range stays honest. The previous
            // implementation early-returned and skipped both, which left
            // the scroll range stale whenever the user happened to be
            // scrolled up when a new bubble arrived.

            Action work = () =>
            {
                if (_chatPanel == null || _messageFlow == null) return;
                if (_messageFlow.Controls.Count == 0) return;

                // Always update the scroll range, regardless of whether we
                // end up scrolling. This keeps _messageFlow.Height and
                // _chatPanel.AutoScrollMinSize in sync with the real
                // content on every add/remove/resize, which is what
                // actually fixes the "messages disappear into white space"
                // bug – the scroll math only works if the panel knows
                // where the content actually ends.
                UpdateChatScrollRange();

                // Now decide whether to scroll. If the user has manually
                // scrolled up to read history, leave their viewport alone.
                // They can re-engage by scrolling back to the bottom, or
                // by clicking a user-initiated action (ReengageAutoScroll).
                if (_userScrolledUp) return;

                _suppressScrollEvent = true;
                try
                {
                    var lastControl = _messageFlow.Controls[_messageFlow.Controls.Count - 1];
                    _chatPanel.ScrollControlIntoView(lastControl);
                }
                finally
                {
                    // Re-enable user-scroll detection on the next message
                    // pump cycle so any Scroll events from the programmatic
                    // scroll above are processed first under the suppression.
                    if (_chatPanel.IsHandleCreated)
                        _chatPanel.BeginInvoke(new Action(() => _suppressScrollEvent = false));
                    else
                        _suppressScrollEvent = false;
                }
            };

            // Defer to BeginInvoke when possible so we run after any
            // pending layout passes triggered by the caller's just-added
            // control. Falls back to inline execution if the handle is
            // not yet created (early initialisation path).
            if (_chatPanel.IsHandleCreated)
                _chatPanel.BeginInvoke(work);
            else
                work();
        }

        /// <summary>
        /// Adds a message bubble to the chat panel and scrolls to it.
        /// </summary>
        /// <summary>
        /// Maximum characters to display in a single chat bubble before
        /// truncating. Long AI responses (Health Check reports, Distill
        /// output, AutoPrompt drafts) can easily exceed 3000–5000 characters,
        /// which creates a bubble tall enough to break the WinForms scroll
        /// math in various subtle ways. Truncating to a manageable display
        /// size while preserving the full text for Copy keeps the chat
        /// responsive and the scroll deterministic.
        /// </summary>
        private const int BubbleTruncateThreshold = 3000;

        /// <summary>
        /// How many characters of the original message to show when a bubble
        /// is truncated. Enough to see the gist (~350 words / ~25 lines)
        /// without creating an oversized bubble.
        /// </summary>
        private const int BubbleTruncateDisplayChars = 2000;

        /// <summary>
        /// Adds a message the user asked for by clicking something outside the
        /// Chat tab (the Report button on the SuperMemory bar): shows the Chat
        /// tab and scrolls to the message. On another tab the click seemed to do
        /// nothing. A message nobody asked for goes through
        /// <see cref="AddMessage"/>, which leaves the tab alone.
        ///
        /// <para>The tab is selected before the bubble is added: a bubble
        /// measured on an unselected tab gets no "Show full response" link.
        /// Selecting the tab moves the keyboard focus to the Chat tab's first
        /// control. The click that asked had already put the focus in this
        /// pane, so the Trados editor loses nothing more; that is why this is
        /// for clicks only.</para>
        /// </summary>
        public void AddRequestedMessage(ChatMessage message)
        {
            SwitchToChatTab();
            ReengageAutoScroll();
            AddMessage(message);
        }

        public void AddMessage(ChatMessage message)
        {
            // ── Truncate long assistant responses for display ────────
            // The full text is preserved for Copy (via bubble.FullMarkdownContent)
            // and is always stored in the chat history by the caller. Only the
            // rendered bubble is shortened.
            var displayMessage = message;
            string fullMarkdown = null;
            int displayedChars = 0;

            if (message.Role != ChatRole.User &&
                message.Content != null &&
                message.Content.Length > BubbleTruncateThreshold)
            {
                fullMarkdown = message.Content;

                // Cut at the last line break inside the budget, not at an exact
                // character count. A hard cut lands mid-table-row and the
                // markdown renderer shows the fragment raw - "| 17 | 1 | De
                // elektrol". Only honour the line break if it keeps at least
                // half the budget, so a single enormous line still gets cut.
                var cut = Math.Min(BubbleTruncateDisplayChars, message.Content.Length);
                var lastBreak = message.Content.LastIndexOf('\n', cut - 1);
                if (lastBreak > BubbleTruncateDisplayChars / 2) cut = lastBreak;

                displayedChars = cut;
                var truncated = message.Content.Substring(0, cut);

                displayMessage = new ChatMessage
                {
                    Role = message.Role,
                    Content = truncated
                };
            }

            var bubbleWidth = _chatPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            var bubble = new ChatBubble(displayMessage, Math.Max(200, bubbleWidth), _chatFontSize);

            // Preserve the full text for Copy when the bubble was truncated,
            // and add a clickable "Show full response" link
            if (fullMarkdown != null)
            {
                bubble.FullMarkdownContent = fullMarkdown;
                var remaining = fullMarkdown.Length - displayedChars;
                bubble.SetTruncationSource(fullMarkdown, remaining);
                bubble.ExpandedChanged += (s, e) =>
                {
                    UpdateChatScrollRange();
                    ScrollChatToBottom();
                };
            }

            bubble.ApplyRequested += (s, text) =>
                ApplyToTargetRequested?.Invoke(this, text);
            bubble.SaveAsPromptRequested += (s, text) =>
                SaveAsPromptRequested?.Invoke(this, text);
            bubble.SaveToMemoryBankRequested += (s, text) =>
                SaveToMemoryBankRequested?.Invoke(this, text);

            _messageFlow.Controls.Add(bubble);

            // ScrollChatToBottom's deferred action handles both updating
            // the scroll range (UpdateChatScrollRange) and the actual
            // scroll, in the right order and after the FlowLayoutPanel
            // has had a message-pump cycle to propagate the new child's
            // layout. Calling UpdateChatScrollRange synchronously here
            // would be premature – the new child's position isn't settled
            // yet – and would just get re-run in the deferred action
            // anyway. So a single ScrollChatToBottom call is enough.
            ScrollChatToBottom();
        }

        /// <summary>
        /// Adds a small muted summary line below the last chat bubble.
        /// Used to show token/cost info after an AI call completes.
        /// </summary>
        public void AddSummaryLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            var bubbleWidth = _chatPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            var lbl = new Label
            {
                Text = text,
                Font = new Font("Segoe UI", 7.5f),
                ForeColor = Color.FromArgb(150, 150, 150),
                AutoSize = false,
                Width = Math.Max(200, bubbleWidth),
                Height = 18,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 12, 0),
                Margin = new Padding(0, 0, 0, 4)
            };
            _messageFlow.Controls.Add(lbl);
            ScrollChatToBottom(); // handles UpdateChatScrollRange internally (deferred)
        }

        /// <summary>
        /// Removes all chat bubbles and resets the display.
        /// </summary>
        public void ClearMessages()
        {
            _messageFlow.SuspendLayout();
            foreach (Control ctrl in _messageFlow.Controls)
                ctrl.Dispose();
            _messageFlow.Controls.Clear();
            _messageFlow.ResumeLayout();
            UpdateChatScrollRange();
        }

        // Status messages shown while waiting for AI response
        private static readonly string[] ThinkingMessages = new[]
        {
            "Thinking\u2026",
            "Still working on it\u2026",
            "Generating response\u2026",
            "Almost there\u2026",
            "Still thinking\u2026",
            "Working on it\u2026",
            "Processing\u2026",
            "Hang tight\u2026"
        };

        /// <summary>
        /// Shows or hides the "Thinking..." indicator and toggles Send/Stop buttons.
        /// Uses an animated bubble in the chat flow so it stays visible regardless of
        /// dock layout changes. The bubble cycles through reassuring status messages.
        /// </summary>
        /// <summary>
        /// Overload that sets a custom status message on the thinking bubble.
        /// Call with isThinking=true and a message like "Checking Trados projects..."
        /// to update the bubble text mid-flight (e.g. during tool use).
        /// </summary>
        public void SetThinking(bool isThinking, string statusMessage)
        {
            if (isThinking && _thinkingBubble != null && !string.IsNullOrEmpty(statusMessage))
            {
                // Update the existing thinking bubble text without recreating it
                var lbl = _thinkingBubble.Controls.Count > 0
                    ? _thinkingBubble.Controls[0] as Label : null;
                if (lbl != null)
                {
                    lbl.Text = "  " + statusMessage;
                    ScrollChatToBottom();
                }
                return;
            }

            SetThinking(isThinking);
        }

        public void SetThinking(bool isThinking)
        {
            // Every chat request ends here (answer, error, Stop, a declined cost
            // question), so this is where a task's model label goes back to the
            // chat's own.
            if (!isThinking) ClearTaskModel();

            // Idempotent: if we are already in the requested state, just
            // make sure the button/input state is consistent and return
            // without touching the thinking bubble. Without this guard,
            // a second SetThinking(true) call (e.g. when a caller pre-sets
            // thinking before delegating to RunSuperMemoryAgent) would
            // create a duplicate thinking bubble and leave the previous
            // one orphaned in the message flow.
            if (isThinking && _thinkingBubble != null)
            {
                _btnSend.Visible = false;
                _btnStop.Visible = true;
                _txtInput.Enabled = false;
                return;
            }
            if (!isThinking && _thinkingBubble == null)
            {
                _btnSend.Visible = true;
                _btnStop.Visible = false;
                _txtInput.Enabled = true;
                _isThinking = false;
                return;
            }

            _isThinking = isThinking;
            // Old docked label kept hidden – the thinking bubble in the chat flow
            // is more reliable and visible
            _lblThinking.Visible = false;
            _btnSend.Visible = !isThinking;
            _btnStop.Visible = isThinking;
            _txtInput.Enabled = !isThinking;

            if (isThinking)
            {
                // Add an animated thinking bubble to the chat flow
                _thinkingBubble = CreateThinkingBubble();
                _messageFlow.Controls.Add(_thinkingBubble);
                ScrollChatToBottom(); // handles UpdateChatScrollRange internally (deferred)

                // Animate: cycle through status messages every ~8 seconds,
                // with animated dots within each message
                _thinkingTicks = 0;
                if (_thinkingTimer == null)
                {
                    _thinkingTimer = new Timer { Interval = 2000 };
                    _thinkingTimer.Tick += (s, e) =>
                    {
                        if (_thinkingBubble == null) return;
                        _thinkingTicks++;
                        var lbl = _thinkingBubble.Controls.Count > 0
                            ? _thinkingBubble.Controls[0] as Label : null;
                        if (lbl == null) return;

                        // Cycle through messages every 4 ticks (~8 seconds each)
                        var msgIndex = (_thinkingTicks / 4) % ThinkingMessages.Length;
                        var dots = new string('.', (_thinkingTicks % 3) + 1);
                        var baseText = ThinkingMessages[msgIndex];
                        // Replace trailing ellipsis with animated dots
                        if (baseText.EndsWith("\u2026"))
                            baseText = baseText.Substring(0, baseText.Length - 1);
                        lbl.Text = "  " + baseText + dots;

                        // Note: deliberately do NOT call ScrollChatToBottom()
                        // here. The bubble does not move (only its label
                        // text changes), and re-scrolling on every animation
                        // tick was the cause of the "chat bounces back when
                        // I scroll to the bottom" bug. The initial scroll
                        // when the bubble was first added is enough.
                    };
                }
                _thinkingTimer.Start();
            }
            else
            {
                // Remove the thinking bubble
                _thinkingTimer?.Stop();
                if (_thinkingBubble != null)
                {
                    _messageFlow.Controls.Remove(_thinkingBubble);
                    _thinkingBubble.Dispose();
                    _thinkingBubble = null;
                }
                // Recompute the manual AutoScrollMinSize now that the
                // thinking bubble's height is no longer part of the flow.
                UpdateChatScrollRange();
            }
        }

        /// <summary>
        /// Creates a lightweight thinking indicator styled like an assistant bubble.
        /// </summary>
        private Control CreateThinkingBubble()
        {
            var container = new Panel
            {
                Width = _chatPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2,
                Height = 40,
                BackColor = Color.White,
                Margin = new Padding(0, 2, 0, 2)
            };

            var lbl = new Label
            {
                Text = "  Thinking\u2026",
                Font = new Font("Segoe UI", UiScale.FontSize(9f), FontStyle.Italic),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = ColorTranslator.FromHtml("#F0F0F0"),
                AutoSize = false,
                Size = new Size(UiScale.Pixels(200), UiScale.Pixels(30)),
                Location = new Point(UiScale.Pixels(8), UiScale.Pixels(4)),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(4, 0, 4, 0)
            };

            // Round the corners slightly via Region
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(0, 0, 10, 10, 180, 90);
            path.AddArc(lbl.Width - 10, 0, 10, 10, 270, 90);
            path.AddArc(lbl.Width - 10, lbl.Height - 10, 10, 10, 0, 90);
            path.AddArc(0, lbl.Height - 10, 10, 10, 90, 90);
            path.CloseFigure();
            lbl.Region = new Region(path);

            container.Controls.Add(lbl);
            return container;
        }

        /// <summary>
        /// Updates the context strip with current segment info.
        /// </summary>
        public void UpdateContextInfo(string sourceText, string targetText,
            int termCount, string langPair)
        {
            var parts = new List<string>();

            if (!string.IsNullOrEmpty(langPair))
                parts.Add(langPair);

            if (!string.IsNullOrEmpty(sourceText))
            {
                var truncated = sourceText.Length > 60
                    ? sourceText.Substring(0, 57) + "\u2026"
                    : sourceText;
                parts.Add("Source: \u201c" + truncated + "\u201d");
            }

            if (termCount > 0)
                parts.Add(termCount + " term" + (termCount == 1 ? "" : "s"));

            _lblContext.Text = parts.Count > 0
                ? string.Join("  |  ", parts)
                : "No document open";
        }

        /// <summary>
        /// Updates the status bar with provider/model info.
        /// </summary>
        public void UpdateProviderInfo(string provider, string model)
        {
            _currentProvider = provider;
            _currentModel = model;
            RefreshPdfChips();
            RefreshStatusLabel();
        }

        // A task that runs on a model of its own (AutoPrompt: AI Settings >
        // "AutoPrompt:") names that model in the status bar while it runs. The
        // chat's own provider and model stay in _currentProvider/_currentModel,
        // so a settings change meanwhile is shown once the task is over.
        private string _taskModelText;

        /// <summary>Shows <paramref name="text"/> in the status bar instead of the
        /// chat's model until <see cref="ClearTaskModel"/> or the end of the chat
        /// request (<see cref="SetThinking(bool)"/> false).</summary>
        public void ShowTaskModel(string text)
        {
            _taskModelText = string.IsNullOrEmpty(text) ? null : text;
            RefreshStatusLabel();
        }

        /// <summary>Puts the chat's own provider and model back in the status bar.</summary>
        public void ClearTaskModel()
        {
            if (_taskModelText == null) return;
            _taskModelText = null;
            RefreshStatusLabel();
        }

        /// <summary>What the status bar shows now (for tests).</summary>
        internal string StatusLabelText => _lblStatus.Text;

        /// <summary>True while a chat request is running.</summary>
        public bool IsThinking => _isThinking;

        private void RefreshStatusLabel()
        {
            _lblStatus.Text = _taskModelText
                ?? (!string.IsNullOrEmpty(_currentProvider) && !string.IsNullOrEmpty(_currentModel)
                    ? $"{_currentProvider} / {_currentModel}"
                    : "");
        }

        /// <summary>
        /// Raised when the user selects a different model from the status bar dropdown.
        /// Args: (providerKey, modelId).
        /// </summary>
        public event Action<string, string> ModelChangeRequested;

        /// <summary>
        /// Supplies the user's custom OpenAI-compatible profiles for the model
        /// menu, set by the view part. Same contract as
        /// <see cref="BatchTranslateControl.CustomProfilesSource"/>.
        /// </summary>
        public Func<List<CustomProfileMenuItem>> CustomProfilesSource { get; set; }

        private void OnModelSelectorClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            var menu = new ContextMenuStrip { Font = new Font("Segoe UI", UiScale.FontSize(8.5f)) };
            BatchTranslateControl.BuildProviderMenuItems(menu, _currentProvider, _currentModel,
                CustomProfilesSource, OnModelMenuItemClicked);
            menu.Show(_lblStatus, new Point(0, -menu.PreferredSize.Height));
        }

        private void OnModelMenuItemClicked(object sender, EventArgs e)
        {
            var item = sender as ToolStripMenuItem;
            var tag = item?.Tag as string[];
            if (tag == null || tag.Length != 2) return;

            ModelChangeRequested?.Invoke(tag[0], tag[1]);
        }

        /// <summary>
        /// Sets focus to the input textbox.
        /// </summary>
        public void FocusInput()
        {
            _txtInput?.Focus();
        }

        /// <summary>
        /// Puts the keyboard in the tab that is open: the message box on Chat; on any other tab the
        /// row of tabs, where the arrow keys move between them and nothing can be clicked by accident.
        /// </summary>
        public void FocusSelectedTab()
        {
            if (_tabControl.SelectedTab == _chatPage && _txtInput != null && _txtInput.CanFocus)
                _txtInput.Focus();
            else
                _tabControl.Focus();
        }

        /// <summary>
        /// Programmatically sets the input text and submits it, as if the user typed it and
        /// pressed Enter. Used by QuickLauncherAction to inject fully-expanded prompt content.
        /// Does nothing if a request is already in progress.
        /// </summary>
        public void SubmitMessage(string text)
        {
            SubmitMessage(text, null);
        }

        /// <summary>
        /// Like <see cref="SubmitMessage(string)"/> but shows <paramref name="displayText"/> in
        /// the chat bubble instead of the full <paramref name="text"/>. The full text is still
        /// sent to the AI. Use this when <paramref name="text"/> contains a large {{PROJECT}}
        /// expansion that would clutter the chat history.
        /// </summary>
        /// Returns false when nothing was sent because a request is already running
        /// or the text is empty.
        public bool SubmitMessage(string text, string displayText, string promptName = null,
            int? maxTokens = null, bool showAsStatus = false, Supervertaler.Core.Models.PromptLogFeature? feature = null)
        {
            if (_isThinking) return false;
            if (string.IsNullOrWhiteSpace(text)) return false;

            // Switch to the Chat tab so the response is visible
            _tabControl.SelectedTab = _chatPage;

            _pendingDisplayText = displayText;
            _pendingMaxTokens = maxTokens;
            _pendingShowAsStatus = showAsStatus;
            _pendingPromptName = promptName;
            _pendingFeature = feature;
            _txtInput.Text = text;
            DoSend();
            return true;
        }

        /// <summary>
        /// Updates the Reports tab text with a badge showing the issue count.
        /// Looks the tab up by label rather than by hard-coded index so the
        /// Import / Export tab (added at index 2 in v4.20.7) doesn't break
        /// the badge \u2014 every future tab insertion is safe.
        /// </summary>
        public void UpdateReportsBadge(int issueCount)
        {
            var page = FindTabByLabelStart("Reports");
            if (page != null)
            {
                page.Text = issueCount > 0
                    ? $"Reports  \u26A0 {issueCount}"
                    : "Reports";
            }
        }

        /// <summary>
        /// Switches to the Chat tab. Resolves the tab by label, not by index,
        /// for the same reason <see cref="SwitchToReportsTab"/> does.
        /// </summary>
        public void SwitchToChatTab()
        {
            var page = FindTabByLabelStart("Chat");
            if (page != null) _tabControl.SelectedTab = page;
        }

        /// <summary>
        /// Switches to the Reports tab. Resolves the tab by label, not by index.
        /// </summary>
        public void SwitchToReportsTab()
        {
            var page = FindTabByLabelStart("Reports");
            if (page != null) _tabControl.SelectedTab = page;
        }

        /// <summary>Walk the tab pages and return the first whose <c>Text</c>
        /// (with any badge / warning suffix stripped) starts with the given
        /// prefix. Returns <c>null</c> if no such tab exists.</summary>
        private TabPage FindTabByLabelStart(string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return null;
            foreach (TabPage p in _tabControl.TabPages)
            {
                var t = p.Text ?? "";
                if (t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        // ─── SuperSearch tab (optional host) ───────────────────────

        /// <summary>
        /// Adds the SuperSearch control as a 4th tab, hosting the shared
        /// <see cref="SuperSearchControl"/> instance. Idempotent — calling it
        /// again is a no-op once the tab exists. Called by the ViewPart when
        /// the <c>SuperSearchInAssistantTab</c> setting is on.
        /// </summary>
        public void EnsureSuperSearchTab(SuperSearchControl control)
        {
            if (_superSearchPage != null || control == null) return;

            _superSearchPage = new TabPage("SuperSearch") { Name = "SuperSearch", BackColor = Color.White };
            control.Dock = DockStyle.Fill;
            _superSearchPage.Controls.Add(control);
            _tabControl.TabPages.Add(_superSearchPage);
        }

        /// <summary>
        /// Switches to the SuperSearch tab, if it has been added.
        /// </summary>
        public void SwitchToSuperSearchTab()
        {
            if (_superSearchPage != null)
                _tabControl.SelectedTab = _superSearchPage;
        }

        // ─── Matches tab (optional host, 217) ──────────────────────

        /// <summary>
        /// The selected tab as the number the help code has always switched on:
        /// Chat 0, Batch Operations 1, Import/Export 2, Reports 3, SuperSearch 4,
        /// and -1 for the Matches tab. By page, not by position: the Matches tab
        /// is added in front of Chat, which moves every other tab one along.
        /// </summary>
        private int SelectedTabNumber()
        {
            var page = _tabControl.SelectedTab;
            if (page == null || page == _chatPage) return 0;
            if (page == _matchesPage) return -1;
            if (page == _batchPage) return 1;
            if (page == _importExportPage) return 2;
            if (page == _reportsPage) return 3;
            if (page == _superSearchPage) return 4;
            return 0;
        }

        /// <summary>
        /// Adds the Matches tab as the FIRST tab, before Chat, holding TermLens,
        /// EverTM Matches and the segment's comments (<see cref="MatchesTabControl"/>).
        /// Idempotent. Called by the ViewPart when the <c>MatchesInAssistantTab</c>
        /// setting is on. Chat stays the selected tab; <see cref="RememberTab"/>
        /// then opens the tab used last.
        /// </summary>
        public void EnsureMatchesTab(MatchesTabControl content)
        {
            if (_matchesPage != null || content == null) return;

            var page = new TabPage("Matches") { Name = "Matches", BackColor = Color.White };
            content.Dock = DockStyle.Fill;
            page.Controls.Add(content);

            // The pages are taken out and put back behind the new one, rather
            // than TabPages.Insert(0, ...): Insert only works once the tab
            // control has a window, and this runs before the pane is shown.
            var selected = _tabControl.SelectedTab;
            var pages = new TabPage[_tabControl.TabPages.Count];
            for (int i = 0; i < pages.Length; i++) pages[i] = _tabControl.TabPages[i];
            _tabControl.SuspendLayout();
            try
            {
                _tabControl.TabPages.Clear();
                _tabControl.TabPages.Add(page);
                _tabControl.TabPages.AddRange(pages);
                _matchesPage = page;
                if (selected != null) _tabControl.SelectedTab = selected;
            }
            finally
            {
                _tabControl.ResumeLayout(true);
            }
        }

        /// <summary>Takes the Matches tab away again without disposing what it held (the tab could not be set up).</summary>
        public void RemoveMatchesTab()
        {
            var page = _matchesPage;
            if (page == null) return;
            _matchesPage = null;
            page.Controls.Clear();
            _tabControl.TabPages.Remove(page);
            page.Dispose();
        }

        /// <summary>Whether the Matches tab exists and is the tab showing.</summary>
        public bool MatchesTabSelected => _matchesPage != null && _tabControl.SelectedTab == _matchesPage;

        private Action<string> _tabChosen;

        /// <summary>
        /// Opens the tab that was showing last (<paramref name="lastTab"/>: a tab's
        /// name, e.g. "Matches"; unknown or null: the Matches tab, else Chat), and
        /// from now on reports every change of tab to <paramref name="tabChosen"/>
        /// so that it can be saved. Once.
        /// </summary>
        public void RememberTab(string lastTab, Action<string> tabChosen)
        {
            if (_tabChosen != null || tabChosen == null) return;
            TabPage open = null;
            foreach (TabPage p in _tabControl.TabPages)
                if (string.Equals(p.Name, lastTab, StringComparison.OrdinalIgnoreCase)) open = p;
            _tabControl.SelectedTab = open ?? _matchesPage ?? _chatPage;
            _tabChosen = tabChosen;
            _tabControl.SelectedIndexChanged += (s, e) =>
            {
                var name = _tabControl.SelectedTab?.Name;
                if (!string.IsNullOrEmpty(name)) _tabChosen(name);
            };
        }

        /// <summary>The name of the tab showing ("Chat", "Matches", ...).</summary>
        public string SelectedTabName => _tabControl.SelectedTab?.Name;

        // ─── License gating ────────────────────────────────────────

        private Panel _upgradeOverlay;

        /// <summary>
        /// Shows an upgrade-required overlay that covers the AI Assistant panel.
        /// </summary>
        public void ShowUpgradeRequired()
        {
            if (_upgradeOverlay != null) return;

            _upgradeOverlay = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White
            };

            var lbl = new Label
            {
                Text = "A licence is required to use this feature.\n\nClick the \u2699 button above to open Settings \u2192 Licence.",
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", UiScale.FontSize(9.5f)),
                ForeColor = Color.FromArgb(100, 100, 100)
            };

            _upgradeOverlay.Controls.Add(lbl);
            Controls.Add(_upgradeOverlay);
            _upgradeOverlay.BringToFront();

            // Keep gear and help buttons above the overlay so users can access settings
            _btnSettings.BringToFront();
            _btnHelp.BringToFront();
        }

        /// <summary>
        /// Hides the upgrade-required overlay after license upgrade.
        /// </summary>
        public void HideUpgradeRequired()
        {
            if (_upgradeOverlay == null) return;
            Controls.Remove(_upgradeOverlay);
            _upgradeOverlay.Dispose();
            _upgradeOverlay = null;
        }
    }

    /// <summary>
    /// TextBox subclass that uses a WH_GETMESSAGE hook to intercept Enter and
    /// Shift+Enter before Trados Studio's IMessageFilter chain can steal them.
    ///
    /// Key processing order in WinForms:
    ///   -1. WH_GETMESSAGE hook  ← we intercept HERE (fires inside GetMessage)
    ///    0. IMessageFilter chain ← Trados intercepts here (FIFO – its filter runs first)
    ///    1. ProcessCmdKey        ← walks focused control → parent chain
    ///    2. IsInputKey           ← only if ProcessCmdKey didn't consume
    ///    3. KeyDown event        ← only if IsInputKey returned true
    ///
    /// Trados registers its IMessageFilter at startup, so it runs before ours
    /// (FIFO order). The only way to beat it is a WH_GETMESSAGE hook, which
    /// fires when GetMessage returns – before the IMessageFilter chain starts.
    ///
    /// Also normalizes pasted text: Trados clipboard uses bare \n for soft
    /// returns, but the Windows EDIT control only displays \r\n as line breaks.
    /// </summary>
    internal class ChatInputTextBox : TextBox
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public int message;
            public IntPtr wParam;
            public IntPtr lParam;
            public int time;
            public int pt_x;
            public int pt_y;
        }

        private const int WH_GETMESSAGE = 3;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_NULL = 0x0000;
        private const int WM_PASTE = 0x0302;
        private const int VK_RETURN = 0x0D;
        private const int HC_ACTION = 0;
        private const int PM_REMOVE = 0x0001;

        private IntPtr _hookId;
        private HookProc _hookDelegate; // prevent GC collection of delegate

        public ChatInputTextBox()
        {
            _hookDelegate = GetMsgHookProc;
            _hookId = SetWindowsHookEx(WH_GETMESSAGE, _hookDelegate, IntPtr.Zero, GetCurrentThreadId());
        }

        /// <summary>
        /// WH_GETMESSAGE hook callback – fires when GetMessage returns, before
        /// the IMessageFilter chain. If the message is WM_KEYDOWN for VK_RETURN
        /// and our TextBox has Win32 focus, we replace the message with WM_NULL
        /// (killing it) and handle the Enter key ourselves via BeginInvoke.
        /// </summary>
        private IntPtr GetMsgHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == HC_ACTION && (int)wParam == PM_REMOVE && IsHandleCreated)
            {
                var msg = (MSG)Marshal.PtrToStructure(lParam, typeof(MSG));

                if (msg.message == WM_KEYDOWN && msg.wParam == (IntPtr)VK_RETURN
                    && GetFocus() == Handle)
                {
                    // Kill the message so Trados's IMessageFilter sees WM_NULL
                    msg.message = WM_NULL;
                    Marshal.StructureToPtr(msg, lParam, false);

                    // Handle Enter key on the next message pump cycle
                    var modifiers = Control.ModifierKeys;
                    BeginInvoke(new Action(() =>
                        OnKeyDown(new KeyEventArgs(Keys.Enter | modifiers))));
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        /// <summary>
        /// Normalize pasted text: Trados clipboard uses bare \n for soft returns
        /// (Shift+Enter), but the Windows EDIT control only shows \r\n as newlines.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_PASTE && Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (text.Contains("\n") && !text.Contains("\r\n"))
                {
                    // Normalize \n → \r\n so the TextBox displays them
                    text = text.Replace("\n", "\r\n");
                    var selStart = SelectionStart;
                    var selLen = SelectionLength;
                    var before = Text.Substring(0, selStart);
                    var after = Text.Substring(selStart + selLen);
                    Text = before + text + after;
                    SelectionStart = selStart + text.Length;
                    return; // Don't call base – we handled the paste
                }
            }
            base.WndProc(ref m);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Enter)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            base.Dispose(disposing);
        }
    }
}
