using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Settings;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// WinForms UserControl for the Batch Operations tab.
    /// Supports two modes: Translate (batch AI translation) and Proofread (AI proofreading).
    /// Displays mode toggle, scope selector, provider info, progress, and log.
    /// All layout is programmatic (no designer file).
    /// </summary>
    /// <summary>
    /// One custom OpenAI-compatible profile as shown in a provider menu.
    /// Built by the view part from AiSettings so the controls stay
    /// settings-agnostic; Name doubles as the modelId for
    /// AiSettings.SetProviderAndModel("custom_openai", name).
    /// </summary>
    public sealed class CustomProfileMenuItem
    {
        public string Name;
        public string Model;
        public bool IsActive;
    }

    public class BatchTranslateControl : UserControl
    {
        // Header
        private Label _lblHeader;

        // Mode toggle
        private Panel _modePanel;
        private RadioButton _rbTranslate;
        private RadioButton _rbProofread;
        private RadioButton _rbRevise;
        private BatchMode _currentMode = BatchMode.Translate;

        // Configuration
        private ComboBox _cmbScope;
        private Label _lblScopeLabel;
        private Label _lblMaxSegLabel;
        private NumericUpDown _nudMaxSegments;
        private Label _lblBatchSizeLabel;
        private NumericUpDown _nudBatchSize;
        private bool _settingBatchSize;   // true while BatchSize is set from the stored setting
        private ComboBox _cmbPrompt;
        private Label _lblPromptLabel;
        private LinkLabel _lblProvider;
        private Label _lblProviderLabel;
        private Label _lblSegmentCount;
        private LinkLabel _lnkAiSettings;

        // Prompt list (aligned with ComboBox indices; index 0 = "None")
        private List<PromptTemplate> _promptList = new List<PromptTemplate>();
        private string _activePromptPath; // per-project active prompt for visual indicator

        // Progress
        private ProgressBar _progressBar;
        private Label _lblProgress;

        // Action
        private Button _btnTranslate;
        private CheckBox _chkAddComments;
        private LinkLabel _lnkGeneratePrompt;
        private LinkLabel _lnkPreviewPrompt;
        private LinkLabel _lnkSuperBench;   // #107
        private LinkLabel _lnkNumerals;
        private LinkLabel _lnkImages;   // #84: the figure pipeline, one panel

        // Clipboard Mode
        private CheckBox _chkClipboardMode;
        private CheckBox _chkSendTmMatches;   // #110
        private CheckBox _chkIncludeDocument;   // the batch features' document context (208)
        private bool _settingIncludeDocument;   // true while IncludeDocumentContext is set from the stored setting
        private Button _btnCopyToClipboard;
        private Button _btnPasteFromClipboard;

        // Shared "retry segments left empty" – applies to Translate and the offload
        private CheckBox _chkRetry;

        // Proofread: check the translation alone. Shown in the TM-matches row,
        // whose two boxes are Translate-only and hidden in Proofread mode.
        private CheckBox _chkTargetOnly;

        // TMX backup
        private CheckBox _chkTmxBackup;
        private LinkLabel _lnkOpenBackupFolder;

        // Log
        private Label _lblLog;
        private TextBox _txtLog;

        // State
        private bool _isRunning;
        // Clipboard Mode's TM search before a copy (214): the Copy button is its Stop.
        private bool _clipboardSearching;
        private string _currentProvider;
        private string _currentModel;

        /// <summary>Fired when user clicks "Translate".</summary>
        public event EventHandler TranslateRequested;

        /// <summary>Fired when user clicks "Proofread".</summary>
        public event EventHandler ProofreadRequested;

        /// <summary>Fired when user clicks "Stop".</summary>
        public event EventHandler StopRequested;

        /// <summary>Fired when user clicks the "AI Settings…" link.</summary>
        public event EventHandler OpenAiSettingsRequested;

        /// <summary>Fired when user changes the scope dropdown.</summary>
        public event EventHandler ScopeChanged;

        /// <summary>Fired when user switches between Translate and Proofread mode.</summary>
        public event EventHandler BatchModeChanged;

        /// <summary>Fired when user clicks "AutoPrompt".</summary>
        public event EventHandler GeneratePromptRequested;

        /// <summary>
        /// Raised when the user selects a different model from the provider dropdown.
        /// Args: (providerKey, modelId).
        /// </summary>
        public event Action<string, string> ModelChangeRequested;

        /// <summary>Fired when user clicks "Copy to Clipboard" in Clipboard Mode.</summary>
        public event EventHandler CopyToClipboardRequested;

        /// <summary>Fired when user clicks "Paste from Clipboard" in Clipboard Mode.</summary>
        public event EventHandler PasteFromClipboardRequested;


        /// <summary>Fired when user clicks "Preview prompt" – pops a dialog showing
        /// exactly what would be sent to the AI (system prompt + termbase + document
        /// context + bilingual segment list), regardless of mode (API or Clipboard).</summary>
        public event EventHandler PreviewPromptRequested;

        /// <summary>Fired when the user clicks "SuperBench" - compare three models on this document (#107).</summary>
        public event EventHandler SuperBenchRequested;

        /// <summary>Raised when the user asks for the reference-numeral
        /// inventory: every parenthesised numeral cited in the source, with the
        /// sentences citing it. No AI call - it is a scan of the open
        /// document.</summary>
        public event EventHandler ReferenceNumeralsRequested;

        /// <summary>Raised to open the Images panel (#84): the reference images
        /// folder, what the project's Word documents contain, and the three
        /// stages - extract, analyse with AI, write figures.md - with their cost.</summary>
        public event EventHandler ImagesRequested;

        /// <summary>Gets the current batch mode.</summary>
        public BatchMode CurrentMode => _currentMode;

        /// <summary>Whether Clipboard Mode is active.</summary>
        public bool IsClipboardMode => _chkClipboardMode?.Checked ?? false;

        /// <summary>#110/#116: whether TM matches go to the AI with the batch.</summary>
        public bool SendTmMatches
        {
            get { return _chkSendTmMatches?.Checked ?? true; }
            set { if (_chkSendTmMatches != null) _chkSendTmMatches.Checked = value; }
        }

        /// <summary>Raised when the translator toggles the TM-match checkbox, so the setting persists.</summary>
        public event EventHandler SendTmMatchesChanged;

        /// <summary>The label of the tick box, here and on the Chat tab.</summary>
        internal const string DocumentContextLabel = "Include full document content in AI context";

        /// <summary>
        /// Whether the batch features send the whole document as context, as the
        /// tick box shows it. Setting it shows the stored value and never raises
        /// <see cref="IncludeDocumentContextChanged"/>, like <see cref="BatchSize"/>:
        /// a refresh from the settings is not a change the translator made.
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

        /// <summary>Raised when the translator ticks or unticks the document box on the tab, so the setting persists.</summary>
        public event EventHandler IncludeDocumentContextChanged;

        /// <summary>The largest batch size this Studio takes: a 32-bit Studio is held to 10 (MemoryGuard.ClampBatchSize).</summary>
        internal static int MaxBatchSize => Supervertaler.Trados.Core.MemoryGuard.Is32Bit ? 10 : 100;

        /// <summary>
        /// Segments per request, as the Batch size box shows it. Setting it shows the
        /// stored value, held to what this Studio takes, and never raises
        /// <see cref="BatchSizeChanged"/>: a 32-bit Studio showing 10 for a stored 50
        /// must not write 10 back for the 64-bit one.
        /// </summary>
        public int BatchSize
        {
            get { return _nudBatchSize != null ? (int)_nudBatchSize.Value : 20; }
            set
            {
                if (_nudBatchSize == null) return;
                var v = value > 0 ? value : 20;
                v = Math.Max((int)_nudBatchSize.Minimum, Math.Min((int)_nudBatchSize.Maximum, v));
                _settingBatchSize = true;
                try { _nudBatchSize.Value = v; }
                finally { _settingBatchSize = false; }
            }
        }

        /// <summary>Raised when the translator changes the batch size on the tab, so the setting persists.</summary>
        public event EventHandler BatchSizeChanged;

        /// <summary>Whether "Retry segments left empty" is ticked (Translate + offload).</summary>
        public bool IsRetryEnabled => _chkRetry?.Checked ?? false;

        /// <summary>Whether proofreading issues should also be added as Trados comments.</summary>
        public bool AddAsComments => _chkAddComments?.Checked ?? false;

        /// <summary>Whether Proofread checks the translation alone, without sending
        /// the source (<see cref="Core.ProofreadingPrompt.BuildTargetOnlySystemPrompt"/>).
        /// Not saved: every Studio session starts with the full check, so a box
        /// left ticked cannot quietly skip the accuracy check on the next job.</summary>
        public bool TargetOnly => _currentMode != BatchMode.Translate && (_chkTargetOnly?.Checked ?? false);

        /// <summary>Whether the user wants translated segments auto-backed-up to a TMX file.</summary>
        public bool IsTmxBackupEnabled => _chkTmxBackup?.Checked ?? true;

        /// <summary>Fired when user clicks "Open folder…" next to the TMX backup checkbox.</summary>
        public event EventHandler OpenBackupFolderRequested;

        public BatchTranslateControl()
        {
            BuildUI();
        }

        private void BuildUI()
        {
            SuspendLayout();
            // We size every layout dimension via UiScale.Pixels / UiScale.FontSize
            // so that this control matches the system DPI even when WinForms
            // can't infer it (Trados Studio embeds plugin UserControls in
            // ways that confuse the default AutoScaleMode.Font heuristic).
            // AutoScaleMode = None disables WinForms' built-in scaling so we
            // don't end up double-scaling on top of UiScale.
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.White;
            AutoScroll = false;

            var labelColor = Color.FromArgb(80, 80, 80);
            var headerFont = new Font("Segoe UI", UiScale.FontSize(9f), FontStyle.Bold);
            var bodyFont = new Font("Segoe UI", UiScale.FontSize(8.5f));
            var logFont = new Font("Consolas", UiScale.FontSize(8f));

            // Local helper: shorter than UiScale.Pixels at every call site.
            int Px(int p) => UiScale.Pixels(p);

            // No control on this tab has a computed position (#142): the rows are
            // stacked by one TableLayoutPanel and every row sizes itself to its
            // text, so nothing overlaps at any scaling or pane width. The layout
            // is put together at the end of this method, after the controls.

            // ─── Header ────────────────────────────────────────
            _lblHeader = new Label
            {
                Text = "Batch Operations",
                Font = headerFont,
                ForeColor = Color.FromArgb(50, 50, 50),
                AutoSize = true
            };

            // ─── Mode Toggle ──────────────────────────────────
            // One radio after the other, each as wide as its text; a further
            // mode is one more radio added to this panel.
            _modePanel = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                BackColor = Color.Transparent
            };

            _rbTranslate = new RadioButton
            {
                Text = "Translate",
                AutoSize = true,
                MinimumSize = new Size(0, Px(22)),
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = true,
                FlatStyle = FlatStyle.Flat
            };
            _rbTranslate.CheckedChanged += OnModeChanged;

            _rbProofread = new RadioButton
            {
                Text = "Proofread",
                AutoSize = true,
                MinimumSize = new Size(0, Px(22)),
                Font = bodyFont,
                ForeColor = labelColor,
                FlatStyle = FlatStyle.Flat
            };
            // Revise: the step between Translate and Proofread. The prompt
            // describes a change to make to existing translations; each change
            // comes back as a proposal on the Reports tab, written only by Apply.
            _rbRevise = new RadioButton
            {
                Text = "Revise",
                AutoSize = true,
                MinimumSize = new Size(0, Px(22)),
                Font = bodyFont,
                ForeColor = labelColor,
                FlatStyle = FlatStyle.Flat
            };
            var reviseTip = new ToolTip { AutoPopDelay = 20000 };
            reviseTip.SetToolTip(_rbRevise,
                "Make a change you describe to translations that already exist: a form of\r\n" +
                "address, a spelling convention, a client rule that changed, a term whose\r\n" +
                "change also changes the grammar.\r\n\r\n" +
                "Your prompt (Revise folder of the Library) says what to change. Each change\r\n" +
                "comes back as a proposal on the Reports tab. Nothing is written to the\r\n" +
                "document until you click Apply or Apply all; with Track Changes on, it is\r\n" +
                "written as tracked changes.");
            _rbTranslate.Margin = new Padding(0, Px(2), Px(20), 0);
            _rbProofread.Margin = new Padding(0, Px(2), Px(20), 0);
            _rbRevise.Margin = new Padding(0, Px(2), Px(20), 0);
            // With three radios, Translate's own event no longer sees every
            // switch (Proofread to Revise leaves it unticked throughout).
            _rbProofread.CheckedChanged += OnModeChanged;
            _rbRevise.CheckedChanged += OnModeChanged;

            _modePanel.Controls.Add(_rbTranslate);
            _modePanel.Controls.Add(_rbProofread);
            _modePanel.Controls.Add(_rbRevise);

            // ─── Clipboard Mode ──────────────────────────────────
            _chkClipboardMode = new CheckBox
            {
                Text = "Clipboard Mode",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = false
            };
            _chkClipboardMode.CheckedChanged += OnClipboardModeChanged;
            var clipTip = new ToolTip { AutoPopDelay = 15000, InitialDelay = 300 };
            clipTip.SetToolTip(_chkClipboardMode,
                "Use a chat window (claude.ai, ChatGPT, Gemini, etc.) instead of the API:\r\n" +
                "no API key, no API cost.\r\n\r\n" +
                "Translate, Proofread and Revise: Copy to Clipboard copies the request with the\r\n" +
                "segments, instructions, terminology and context. Paste it into the chat,\r\n" +
                "copy the reply and click Paste from Clipboard.\r\n\r\n" +
                "AutoPrompt: copies its request too. Paste the chat’s reply back with\r\n" +
                "Paste prompt from Clipboard, and the prompt is checked and saved.");

            // ─── TM matches (#110, #116) ────
            _chkSendTmMatches = new CheckBox
            {
                Text = "Send TM matches to the AI",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = true
            };
            _chkSendTmMatches.CheckedChanged += (s, ev) =>
                SendTmMatchesChanged?.Invoke(this, EventArgs.Empty);
            var tmTip = new ToolTip { AutoPopDelay = 15000, InitialDelay = 300 };
            tmTip.SetToolTip(_chkSendTmMatches,
                "Search the project's translation memories for each segment and send the\r\n" +
                "closest match to the AI as a reference, which it checks before using: a\r\n" +
                "memory can hold translations from other documents, products or clients,\r\n" +
                "and they can be wrong, even at 100%.\r\n\r\n" +
                "A fuzzy match is sent together with the source it was made for, so the AI\r\n" +
                "can see exactly which words differ instead of assuming the wording fits.\r\n" +
                "It is never sent on its own. The lowest percentage worth sending is set in\r\n" +
                "AI Settings; below that a match competes with your termbase for attention.\r\n\r\n" +
                "Works on empty segments too, not only ones Studio pre-translated.\r\n\r\n" +
                "Turn this off for a job whose translation memory you do not trust.\r\n\r\n" +
                "Proofread and Revise send the matches too, so the AI can see what differs\r\n" +
                "between a segment and the fuzzy match its translation came from. Not with\r\n" +
                "Translation only, which sends no source to compare them with.\r\n\r\n" +
                "This box is for Batch Translate, Proofread, Revise and Translate active\r\n" +
                "segment (Alt+T). Chat,\r\n" +
                "QuickLauncher and AutoPrompt have a box of their own: “Include TM matches in\r\n" +
                "AI context” in Settings → AI Settings.");

            _chkTargetOnly = new CheckBox
            {
                Text = "Translation only (no source)",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = false,
                Visible = false   // Proofread mode only
            };
            _chkTargetOnly.CheckedChanged += (s, ev) => UpdateSendTmMatchesEnabled();
            var targetOnlyTip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
            targetOnlyTip.SetToolTip(_chkTargetOnly,
                "Check the translation alone, without sending the source text: a quick final\r\n" +
                "read after post-editing, for roughly half the tokens of a full check.\r\n\r\n" +
                "It checks spelling, words left behind while editing, grammar, punctuation,\r\n" +
                "number formats, spelling that varies across the document, and the memory\r\n" +
                "bank's language and style rules.\r\n\r\n" +
                "Without the source it cannot check accuracy, omissions or terminology, so\r\n" +
                "no termbase is sent either. Untick it for the full check.\r\n\r\n" +
                "Not remembered: Studio always starts with the full check.");


            // ─── Document context (208) ────
            // Under the TM-matches row, in Translate and in Proofread mode alike.
            // Until 208 one tick box in AI Settings decided this for Chat as well.
            _chkIncludeDocument = new CheckBox
            {
                Text = DocumentContextLabel,
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = true
            };
            _chkIncludeDocument.CheckedChanged += (s, ev) =>
            {
                if (!_settingIncludeDocument) IncludeDocumentContextChanged?.Invoke(this, EventArgs.Empty);
            };
            var docTip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
            docTip.SetToolTip(_chkIncludeDocument,
                "Sends the whole document to the AI as context with every request, up to\r\n" +
                "the number of segments set as Max segments in AI Settings, so the AI can\r\n" +
                "see what kind of document this is and what the rest of it says.\r\n\r\n" +
                "It costs more input tokens. Untick it to spend less.\r\n\r\n" +
                "Followed by Batch Translate, Batch Proofread, Translate active segment\r\n" +
                "(Alt+T) and SuperBench. Chat and QuickLauncher have a tick box of their\r\n" +
                "own, on the Chat tab.\r\n\r\n" +
                "AutoPrompt is not affected: it always reads the whole document, because\r\n" +
                "the document is what it writes the prompt from.");


            // ─── Retry option ────
            _chkRetry = new CheckBox
            {
                Text = "Retry segments left empty",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor,
                Checked = false
            };
            var retryTip = new ToolTip { AutoPopDelay = 10000, InitialDelay = 300 };
            retryTip.SetToolTip(_chkRetry,
                "Re-translate any segments the model leaves empty, in extra passes.\r\n");

            // ─── Scope ─────────────────────────────────────────
            _lblScopeLabel = new Label
            {
                Text = "Scope:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _cmbScope = new ComboBox
            {
                // Wider so "Empty segments only" isn't clipped at high DPI.
                Width = Px(260),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = bodyFont
            };
            PopulateTranslateScopes();
            _cmbScope.SelectedIndexChanged += (s, e) => ScopeChanged?.Invoke(this, EventArgs.Empty);
            var scopeTip = new ToolTip { AutoPopDelay = 12000, InitialDelay = 300 };
            scopeTip.SetToolTip(_cmbScope,
                "Which segments the batch run targets.\n\n" +
                "• Empty segments only – untranslated (empty target) segments\n" +
                "• All segments – every segment\n" +
                "• All unfinished segments – every status EXCEPT Translated,\n" +
                "   Approved, and Signed off (i.e. Not Translated, Draft, Rejected),\n" +
                "   so confirmed/signed-off work is left untouched\n" +
                "• Filtered segments – whatever Trados' display filter currently shows\n" +
                "• Filtered (empty only) – empty segments within the display filter");

            _lblMaxSegLabel = new Label
            {
                Text = "Limit:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _nudMaxSegments = new NumericUpDown
            {
                Width = Px(60),
                Minimum = 0,
                Maximum = 99999,
                Value = 0,
                Font = bodyFont
            };
            var limitTip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 300 };
            limitTip.SetToolTip(_nudMaxSegments,
                "Maximum number of segments to process.\r\n" +
                "0 = no limit (process all matching segments).\r\n" +
                "Useful for testing prompts on a small subset.");
            limitTip.SetToolTip(_lblMaxSegLabel,
                "Maximum number of segments to process.\r\n" +
                "0 = no limit (process all matching segments).\r\n" +
                "Useful for testing prompts on a small subset.");

            // Batch size, beside Limit: it is chosen per run as often as Scope is,
            // and used to be reachable only through Settings (14 Nov 2026).
            _lblBatchSizeLabel = new Label
            {
                Text = "Batch size:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _nudBatchSize = new NumericUpDown
            {
                Width = Px(50),
                Minimum = 5,
                Maximum = MaxBatchSize,
                Value = Math.Min(20, MaxBatchSize),
                Font = bodyFont
            };
            _nudBatchSize.ValueChanged += (s, e) =>
            {
                if (!_settingBatchSize) BatchSizeChanged?.Invoke(this, EventArgs.Empty);
            };
            var batchSizeText =
                "Segments sent to the AI per request, for Batch Translate and Batch Proofread." + "\r\n" +
                "Smaller is safer when replies fail or come back incomplete; larger costs less." + "\r\n" +
                (MaxBatchSize < 100
                    ? "This Studio is a 32-bit program, so " + MaxBatchSize + " is the most it takes."
                    : "5 to 100. The same setting as Batch size in Supervertaler Settings.");
            var batchSizeTip = new ToolTip { AutoPopDelay = 10000, InitialDelay = 300 };
            batchSizeTip.SetToolTip(_nudBatchSize, batchSizeText);
            batchSizeTip.SetToolTip(_lblBatchSizeLabel, batchSizeText);

            // ─── Prompt ──────────────────────────────────────────
            _lblPromptLabel = new Label
            {
                Text = "Prompt:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _cmbPrompt = new ComboBox
            {
                Width = Px(200),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = bodyFont,
            };
            _cmbPrompt.Items.Add(_builtInItem);
            _cmbPrompt.SelectedIndex = 0;
            _cmbPrompt.SelectedIndexChanged += (s, ev) =>
            {
                if (_fillingPrompts) return;
                PromptPicked?.Invoke(this, GetSelectedPromptPath());
            };
            // Type to filter: the prompt library grows per client and per task.
            ComboFilter.Attach(_cmbPrompt, "Type to filter prompts",
                IsBuiltInItem);
            _promptTip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
            UpdatePromptTip();

            // ─── Generate Prompt link ────────────────────────────
            _lnkGeneratePrompt = new LinkLabel
            {
                Text = "AutoPrompt\u2026",
                AutoSize = true,
                Font = bodyFont,
                LinkColor = Color.FromArgb(0, 102, 204)
            };
            _lnkGeneratePrompt.LinkClicked += (s, ev) =>
                GeneratePromptRequested?.Invoke(this, EventArgs.Empty);
            var tip = new ToolTip { AutoPopDelay = 12000, InitialDelay = 300 };
            tip.SetToolTip(_lnkGeneratePrompt,
                "Available in Translate mode only – AutoPrompt generates a\r\n" +
                "translation prompt, so it doesn't apply to Proofread runs.\r\n" +
                "Switch the mode toggle above to Translate to use it.\r\n\r\n" +
                "AutoPrompt analyses your project\u2019s content, terminology (via TermScan),\r\n" +
                "and TM data to generate a domain-specific translation prompt using AI.\r\n\r\n" +
                "The result appears in the AI Assistant chat, where you can refine it.\r\n" +
                "Right-click any assistant message \u2192 \u201cSave as Prompt\u2026\u201d to save it.\r\n\r\n" +
                "With Clipboard Mode ticked, AutoPrompt uses no API: it copies the request,\r\n" +
                "you paste it into a chat window (claude.ai, Gemini, ChatGPT), copy the\r\n" +
                "reply and click \u201cPaste prompt from Clipboard\u201d. The prompt is checked,\r\n" +
                "saved and made the active prompt. To generate it through the API\r\n" +
                "instead, untick Clipboard Mode before clicking AutoPrompt.");

            // ─── Provider ───────────────────────────────────────
            _lblProviderLabel = new Label
            {
                Text = "Provider:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _lblProvider = new LinkLabel
            {
                Text = "Not configured",
                AutoSize = true,
                Font = bodyFont,
                LinkColor = Color.FromArgb(50, 50, 50),
                ActiveLinkColor = Color.FromArgb(0, 102, 204),
                VisitedLinkColor = Color.FromArgb(50, 50, 50)
            };
            _lblProvider.LinkClicked += OnProviderSelectorClicked;

            // ─── AI Settings link ─────────────────────────────────
            _lnkAiSettings = new LinkLabel
            {
                Text = "AI Settings\u2026",
                AutoSize = true,
                Font = bodyFont,
                LinkColor = Color.FromArgb(0, 102, 204)
            };
            _lnkAiSettings.LinkClicked += (s, ev) =>
                OpenAiSettingsRequested?.Invoke(this, EventArgs.Empty);

            // ─── Segment count ──────────────────────────────────
            _lblSegmentCount = new Label
            {
                Text = "Segments: \u2013",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = Color.FromArgb(100, 100, 100)
            };

            // ─── Progress bar ───────────────────────────────────
            _progressBar = new ProgressBar
            {
                Height = Px(18),
                Width = Px(320),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _lblProgress = new Label
            {
                Text = "",
                AutoSize = true,
                Font = new Font("Segoe UI", UiScale.FontSize(7.5f)),
                ForeColor = Color.FromArgb(100, 100, 100),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            // ─── Translate / Stop button ────────────────────────
            _btnTranslate = new Button
            {
                Text = "\u25B6  Translate",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                MinimumSize = new Size(Px(120), Px(28)),
                Height = Px(28),
                FlatStyle = FlatStyle.System,
                Font = bodyFont
            };
            _btnTranslate.Click += OnActionClick;

            _chkAddComments = new CheckBox
            {
                Text = "Also add issues as Trados comments",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = Color.FromArgb(80, 80, 80),
                Checked = false,
                Visible = false // only shown in Proofread mode
            };


            // ─── Preview prompt link ───────────────────────────────
            // Shows a read-only dialog with EXACTLY what would be sent to the AI
            // (system prompt incl. termbase + bilingual document context + the
            // numbered segments to review). Available in both API and Clipboard
            // mode – useful for debugging "why is the model doing X" without
            // having to switch modes or actually trigger the LLM call.
            _lnkPreviewPrompt = new LinkLabel
            {
                Text = "👁  Preview prompt",
                AutoSize = true,
                Font = bodyFont,
            };
            _lnkPreviewPrompt.LinkClicked += (s, ev) =>
                PreviewPromptRequested?.Invoke(this, EventArgs.Empty);
            var previewTip = new ToolTip();
            previewTip.SetToolTip(_lnkPreviewPrompt,
                "See exactly what will be sent to the AI for this batch:\r\n" +
                "the assembled system prompt (including the active custom prompt,\r\n" +
                "termbase entries, language-specific checks, and the full bilingual\r\n" +
                "document context for proofread), plus the numbered segment list.\r\n" +
                "Useful for inspecting before triggering an actual call.");

            // ─── SuperBench link (#107) ─────────────────────────────
            // Sits to the right of Preview prompt and follows it wherever the
            // action row puts it, so it needs no layout code of its own.
            _lnkSuperBench = new LinkLabel
            {
                Text = "\u2696  SuperBench\u2026",
                AutoSize = true,
                Font = bodyFont,
            };
            _lnkSuperBench.LinkClicked += (s, ev) => SuperBenchRequested?.Invoke(this, EventArgs.Empty);
            var benchTip = new ToolTip();
            benchTip.SetToolTip(_lnkSuperBench,
                "Translate the first segments of this document with three models under\r\n" +
                "exactly these batch settings, and have a judge compare them blind.\r\n" +
                "Nothing is written to the document.");
            _lnkPreviewPrompt.VisibleChanged += (s, ev) => _lnkSuperBench.Visible = _lnkPreviewPrompt.Visible;

            // ─── Clipboard Mode buttons (hidden by default) ─────
            _btnCopyToClipboard = new Button
            {
                Text = "\uD83D\uDCCB  Copy to Clipboard",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                MinimumSize = new Size(Px(140), Px(28)),
                Height = Px(28),
                FlatStyle = FlatStyle.System,
                Font = bodyFont,
                Visible = false
            };
            _btnCopyToClipboard.Click += (s, ev) => OnCopyClick();

            _btnPasteFromClipboard = new Button
            {
                Text = "\uD83D\uDCCB  Paste from Clipboard",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                MinimumSize = new Size(Px(150), Px(28)),
                Height = Px(28),
                FlatStyle = FlatStyle.System,
                Font = bodyFont,
                Visible = false,
                Enabled = false
            };
            _btnPasteFromClipboard.Click += (s, ev) =>
                PasteFromClipboardRequested?.Invoke(this, EventArgs.Empty);


            // ─── Reference numerals link ─────────────────────
            // Its own row, deliberately: the action row above is full enough.
            // Same species as Preview prompt otherwise: instant, no API call,
            // tells you about the document rather than changing it. Patent-
            // shaped, but harmless elsewhere - a document with no parenthesised
            // numerals simply says so.
            _lnkNumerals = new LinkLabel
            {
                Text = "Reference numbers - like \"(12)\"",
                AutoSize = true,
                Font = bodyFont,
            };
            _lnkNumerals.LinkClicked += (s, ev) =>
                ReferenceNumeralsRequested?.Invoke(this, EventArgs.Empty);
            var numeralsTip = new ToolTip();
            numeralsTip.SetToolTip(_lnkNumerals,
                "Lists the numbers the text uses to point at parts of a drawing - (12), (3a) -\r\n" +
                "with how often each is used and the sentence that first mentions it. Common in\r\n" +
                "patents, manuals and technical specifications; a document without them just\r\n" +
                "says so. Reads the whole document, makes no AI call, and opens in the Chat tab.");

            // #84: one link for the whole figure pipeline. The panel behind it
            // shows the folder, what the documents contain and the three stages
            // with their cost, so nothing here needs a tooltip to explain the order.
            _lnkImages = new LinkLabel
            {
                Text = "FigureLens\u2026",
                AutoSize = true,
                Font = bodyFont,
            };
            _lnkImages.LinkClicked += (s, ev) => ImagesRequested?.Invoke(this, EventArgs.Empty);
            var imagesTip = new ToolTip();
            imagesTip.SetToolTip(_lnkImages,
                "FigureLens: the AI sees the text of your documents, not the pictures in them. Take\r\n" +
                "the images out of the project's source documents into a folder, and give the AI a\r\n" +
                "description of what each one shows. Opens a panel that explains each step.");


            // ─── TMX Backup ──────────────────────────────────────
            // The tick box and its "Open folder…" link share one row that lines
            // them up itself. The link used to be placed at the tick box's Right
            // before AutoSize had widened it, so it sat under the tick box's text,
            // hidden and unclickable, at every scaling (#142).
            var tmxRow = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Color.Transparent
            };
            _chkTmxBackup = new CheckBox
            {
                Text = "Auto-backup translations to TMX",
                Margin = Padding.Empty,
                AutoSize = true,
                Font = bodyFont,
                ForeColor = Color.FromArgb(80, 80, 80),
                Checked = true
            };
            var tmxTip = new ToolTip { AutoPopDelay = 12000, InitialDelay = 300 };
            tmxTip.SetToolTip(_chkTmxBackup,
                "Saves every translated segment to a TMX file as it arrives.\r\n" +
                "If Trados crashes mid-run, you can import the backup TMX into\r\n" +
                "any TM and recover the completed translations.\r\n\r\n" +
                "The file is also useful for populating TMs in other CAT tools.");
            tmxRow.Controls.Add(_chkTmxBackup);

            _lnkOpenBackupFolder = new LinkLabel
            {
                Text = "Open folder\u2026",
                AutoSize = true,
                Font = bodyFont,
                LinkColor = Color.FromArgb(0, 102, 204),
                Margin = new Padding(Px(8), Px(2), 0, 0)
            };
            _lnkOpenBackupFolder.LinkClicked += (s, ev) =>
                OpenBackupFolderRequested?.Invoke(this, EventArgs.Empty);
            tmxTip.SetToolTip(_lnkOpenBackupFolder,
                "Opens the folder where backup TMX files are stored.");
            tmxRow.Controls.Add(_lnkOpenBackupFolder);

            // ─── Log ────────────────────────────────────────────
            _lblLog = new Label
            {
                Text = "Log:",
                AutoSize = true,
                Font = bodyFont,
                ForeColor = labelColor
            };
            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = logFont,
                BackColor = Color.FromArgb(248, 248, 248),
                ForeColor = Color.FromArgb(60, 60, 60),
                BorderStyle = BorderStyle.FixedSingle,
                WordWrap = true,
                Dock = DockStyle.Fill,
                MinimumSize = new Size(0, Px(40))
            };

            // ─── Layout (#142) ──────────────────────────────────
            // One column of rows. Each row is as tall as its tallest visible
            // control; a row whose controls are all hidden (Proofread, Clipboard
            // Mode) takes no room. Rows of several controls flow left to right
            // and wrap in a narrow pane; the label/value rows share one grid so
            // the values line up. Controls in a flow are centred on their line
            // (Anchor = Left), so a link sits level with the button beside it.
            var gap = new Padding(Px(3));
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = new Padding(Px(9), Px(7), Px(9), Px(5)),
                BackColor = Color.White,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            void Row(Control c, SizeType height = SizeType.AutoSize)
            {
                if (!(c is FlowLayoutPanel) && !(c is TableLayoutPanel)) c.Margin = gap;
                layout.RowStyles.Add(height == SizeType.Percent
                    ? new RowStyle(SizeType.Percent, 100f)
                    : new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(c, 0, layout.RowStyles.Count - 1);
            }

            FlowLayoutPanel Flow(params Control[] items)
            {
                var f = new FlowLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    WrapContents = true,
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    BackColor = Color.Transparent
                };
                foreach (var item in items)
                {
                    item.Margin = gap;
                    item.Anchor = AnchorStyles.Left;
                    f.Controls.Add(item);
                }
                return f;
            }

            // Scope, Limit, Prompt, Provider: labels in the first column, values
            // in the second.
            var grid = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            void GridRow(Control label, Control value)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var r = grid.RowStyles.Count - 1;
                if (label != null)
                {
                    label.Margin = new Padding(gap.Left, gap.Top, Px(12), gap.Bottom);
                    label.Anchor = AnchorStyles.Left;
                    grid.Controls.Add(label, 0, r);
                }
                if (!(value is FlowLayoutPanel) && !(value is TableLayoutPanel)) value.Margin = gap;
                grid.Controls.Add(value, 1, r);
            }

            // The scope list fills its cell up to a sensible width, and gives
            // way in a narrow pane.
            _cmbScope.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _cmbScope.MinimumSize = new Size(Px(80), 0);
            _cmbScope.MaximumSize = new Size(Px(360), 0);
            GridRow(_lblScopeLabel, _cmbScope);
            GridRow(_lblMaxSegLabel, Flow(_nudMaxSegments, _lblBatchSizeLabel, _nudBatchSize));

            // The prompt list takes the room AutoPrompt leaves.
            var promptCell = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            promptCell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            promptCell.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            promptCell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cmbPrompt.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _cmbPrompt.MinimumSize = new Size(Px(80), 0);
            _cmbPrompt.Margin = gap;
            _lnkGeneratePrompt.Anchor = AnchorStyles.Left;
            _lnkGeneratePrompt.Margin = new Padding(Px(5), gap.Top, gap.Right, gap.Bottom);
            promptCell.Controls.Add(_cmbPrompt, 0, 0);
            promptCell.Controls.Add(_lnkGeneratePrompt, 1, 0);
            GridRow(_lblPromptLabel, promptCell);

            _lblProvider.Anchor = AnchorStyles.Left;
            GridRow(_lblProviderLabel, _lblProvider);
            _lnkAiSettings.Anchor = AnchorStyles.Left;
            GridRow(null, _lnkAiSettings);

            // The progress bar fills the row; the count sits after it.
            var progressRow = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            progressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            progressRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            progressRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _progressBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _progressBar.Margin = gap;
            _lblProgress.Anchor = AnchorStyles.Left;
            _lblProgress.Margin = new Padding(Px(5), gap.Top, gap.Right, gap.Bottom);
            progressRow.Controls.Add(_progressBar, 0, 0);
            progressRow.Controls.Add(_lblProgress, 1, 0);

            // In Clipboard Mode Copy and Paste take Translate's place; in
            // Proofread the comments box follows the button. Preview prompt and
            // SuperBench come after whatever is showing.
            var actionRow = Flow(_btnTranslate, _btnCopyToClipboard, _btnPasteFromClipboard,
                _chkAddComments, _lnkPreviewPrompt, _lnkSuperBench);
            actionRow.Margin = new Padding(0, Px(4), 0, Px(4));

            tmxRow.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            tmxRow.WrapContents = true;
            _chkTmxBackup.Margin = gap;
            _chkTmxBackup.Anchor = AnchorStyles.Left;
            _lnkOpenBackupFolder.Margin = new Padding(Px(5), gap.Top, gap.Right, gap.Bottom);
            _lnkOpenBackupFolder.Anchor = AnchorStyles.Left;

            _modePanel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _modePanel.Margin = Padding.Empty;

            Row(_lblHeader);
            Row(_modePanel);
            Row(_chkClipboardMode);
            Row(Flow(_chkSendTmMatches, _chkTargetOnly));   // translation-only shows in Proofread and Revise
            Row(_chkIncludeDocument);
            Row(_chkRetry);
            Row(grid);
            Row(_lblSegmentCount);
            Row(progressRow);
            Row(actionRow);
            Row(_lnkNumerals);
            Row(_lnkImages);
            Row(tmxRow);
            Row(_lblLog);
            Row(_txtLog, SizeType.Percent);
            _lblHeader.Margin = new Padding(gap.Left, gap.Top, gap.Right, Px(6));
            Controls.Add(layout);

            ResumeLayout(false);
        }

        // ─── Mode Toggle ──────────────────────────────────────────

        /// <summary>A check of the translation alone sends no TM matches (they
        /// are compared with the source), so the box is greyed out then; its
        /// tick is kept for the other modes.</summary>
        private void UpdateSendTmMatchesEnabled()
        {
            if (_chkSendTmMatches == null || _chkTargetOnly == null) return;
            _chkSendTmMatches.Enabled = !(_currentMode != BatchMode.Translate && _chkTargetOnly.Checked);
        }

        private void OnModeChanged(object sender, EventArgs e)
        {
            // Every radio raises this twice on a switch (one unticked, one ticked):
            // act on the ticked one only.
            var rb = sender as RadioButton;
            if (rb != null && !rb.Checked) return;
            if (!_rbTranslate.Checked && !_rbProofread.Checked && !_rbRevise.Checked) return;

            _currentMode = _rbTranslate.Checked ? BatchMode.Translate
                : _rbRevise.Checked ? BatchMode.Revise
                : BatchMode.Proofread;
            var checking = _currentMode != BatchMode.Translate;   // Proofread or Revise

            // Update scope dropdown items
            var prevScope = _cmbScope.SelectedIndex;
            if (_currentMode == BatchMode.Translate)
                PopulateTranslateScopes();
            else
                PopulateProofreadScopes();
            // Revise usually goes over translations already revised and
            // confirmed, and writes nothing until Apply: it starts on
            // "Translated + approved/signed-off" (Michael, 12 Dec 2026).
            if (_currentMode == BatchMode.Revise)
                _cmbScope.SelectedIndex = 2;

            // Update action button text
            UpdateActionButtonText();

            // Show/hide mode-specific controls
            _chkAddComments.Visible = checking && !(_chkClipboardMode?.Checked ?? false);
            UpdateAddCommentsText();
            // Retry does nothing in a proofread or a revision. TM matches are sent
            // in every mode from 214, except a check of the translation alone.
            _chkRetry.Visible = _currentMode == BatchMode.Translate;
            _chkTargetOnly.Visible = checking;
            UpdateSendTmMatchesEnabled();

            // AutoPrompt is a translation-prompt generator – it makes no
            // sense in Proofread mode. Previously we hid it entirely there,
            // which led to a confused support email ("AutoPrompt has
            // vanished"). Now it stays visible but greyed out, with a
            // tooltip explaining when it works.
            bool inTranslateMode = _currentMode == BatchMode.Translate;
            _lnkGeneratePrompt.Enabled = inTranslateMode;
            _lnkGeneratePrompt.LinkColor = inTranslateMode
                ? Color.FromArgb(0, 102, 204)
                : Color.FromArgb(150, 150, 150);
            _lnkGeneratePrompt.DisabledLinkColor = Color.FromArgb(150, 150, 150);
            var isTranslateMode = _currentMode == BatchMode.Translate && !(_chkClipboardMode?.Checked ?? false);
            _chkTmxBackup.Visible = isTranslateMode;
            _lnkOpenBackupFolder.Visible = isTranslateMode;

            UpdatePromptTip();

            // Notify listeners to refresh prompt dropdown
            BatchModeChanged?.Invoke(this, EventArgs.Empty);
        }

        private void PopulateTranslateScopes()
        {
            _cmbScope.Items.Clear();
            _cmbScope.Items.Add("Empty segments only");          // 0
            _cmbScope.Items.Add("All segments");                 // 1
            _cmbScope.Items.Add("All unfinished segments");      // 2
            _cmbScope.Items.Add("Filtered segments");            // 3
            _cmbScope.Items.Add("Filtered (empty only)");        // 4
            _cmbScope.SelectedIndex = 0;
        }

        private void PopulateProofreadScopes()
        {
            // Not persisted, so an item can go anywhere - as long as
            // GetSelectedProofreadScope moves with it.
            _cmbScope.Items.Clear();
            _cmbScope.Items.Add("Translated only");                    // 0
            _cmbScope.Items.Add("Draft only");                         // 1 - what Batch Translate and the MCP server write
            _cmbScope.Items.Add("Translated + approved/signed-off");   // 2
            _cmbScope.Items.Add("All segments");                       // 3
            _cmbScope.Items.Add("Filtered segments");                  // 4
            _cmbScope.Items.Add("Filtered (translated only)");         // 5
            _cmbScope.SelectedIndex = 0;
        }

        private void UpdateActionButtonText()
        {
            if (_isRunning)
            {
                _btnTranslate.Text = _currentMode == BatchMode.Translate ? "\u25A0  Stop translating"
                    : _currentMode == BatchMode.Revise ? "\u25A0  Stop revising"
                    : "\u25A0  Stop proofreading";
            }
            else
            {
                _btnTranslate.Text = _currentMode == BatchMode.Translate ? "\u25B6  Translate"
                    : _currentMode == BatchMode.Revise ? "\u25B6  Revise"
                    : "\u25B6  Proofread";
            }
        }

        // ─── Clipboard Mode ───────────────────────────────────────

        private void OnClipboardModeChanged(object sender, EventArgs e)
        {
            var clip = _chkClipboardMode.Checked;

            // Toggle visibility: API controls vs clipboard buttons
            _lblProviderLabel.Visible = !clip;
            _lblProvider.Visible = !clip;
            _lnkAiSettings.Visible = !clip;
            _btnTranslate.Visible = !clip;

            _btnCopyToClipboard.Visible = clip;
            _btnPasteFromClipboard.Visible = clip;

            // Proofread comments checkbox stays visible in proofread mode regardless
            if (clip)
                _chkAddComments.Visible = false;
            else
                _chkAddComments.Visible = _currentMode != BatchMode.Translate;

            // TMX backup only applies to non-clipboard translate mode
            var showTmx = !clip && _currentMode == BatchMode.Translate;
            _chkTmxBackup.Visible = showTmx;
            _lnkOpenBackupFolder.Visible = showTmx;

        }

        /// <summary>
        /// Enables or disables the "Paste from Clipboard" button.
        /// Called by the ViewPart after a successful copy operation.
        /// </summary>
        public void EnablePasteButton(bool enabled)
        {
            if (_btnPasteFromClipboard != null)
                _btnPasteFromClipboard.Enabled = enabled;
        }

        /// <summary>
        /// The paste button says what it is waiting for: an AutoPrompt reply
        /// (a prompt to save) or a batch reply (translations to write). One
        /// button; the last copy decides.
        /// </summary>
        public void SetPasteWaitsForPrompt(bool prompt)
        {
            if (_btnPasteFromClipboard == null) return;
            _btnPasteFromClipboard.Text = prompt
                ? "📋  Paste prompt from Clipboard"
                : "📋  Paste from Clipboard";
        }

        // ─── Event Handlers ──────────────────────────────────────

        /// <summary>
        /// Copy to Clipboard, or Stop while the TM search before a copy runs: in
        /// Clipboard Mode the Copy button stands where ▶ Translate does, so it is
        /// where the translator stops work, as ■ Stop is for a run.
        /// </summary>
        private void OnCopyClick()
        {
            if (_clipboardSearching)
                StopRequested?.Invoke(this, EventArgs.Empty);
            else
                CopyToClipboardRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 214: while Clipboard Mode searches the translation memories before a
        /// copy (or a preview), the Copy button reads "■ Stop TM search" and
        /// raises <see cref="StopRequested"/>; the panel is otherwise locked as
        /// for a run (<see cref="SetRunning"/>, which the caller sets first).
        /// UI thread.
        /// </summary>
        public void SetClipboardSearching(bool searching)
        {
            _clipboardSearching = searching;
            if (_btnCopyToClipboard == null) return;
            _btnCopyToClipboard.Text = searching ? "\u25A0  Stop TM search" : "\uD83D\uDCCB  Copy to Clipboard";
            _btnCopyToClipboard.Enabled = searching || !_isRunning;
        }

        private void OnActionClick(object sender, EventArgs e)
        {
            if (_isRunning)
            {
                StopRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (_currentMode != BatchMode.Translate)
            {
                // Revise runs through the proofreading run (AiAssistantViewPart
                // reads CurrentMode), with its own prompt and reply.
                ProofreadRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                TranslateRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        // ─── Public Methods (called by ViewPart) ─────────────────

        /// <summary>
        /// Updates the displayed provider and model name.
        /// </summary>
        public void UpdateProviderDisplay(string providerName, string modelName)
        {
            _currentProvider = providerName;
            _currentModel = modelName;
            _lblProvider.Text = !string.IsNullOrEmpty(providerName) && !string.IsNullOrEmpty(modelName)
                ? providerName + " / " + modelName
                : "Not configured";
        }

        // ─── Provider/model selector menu ──────────────────────

        /// <summary>
        /// Supplies the user's custom OpenAI-compatible profiles for the
        /// provider menu, set by the view part (the control itself never reads
        /// settings). Null or empty = no "Custom" submenu. Requested by a user
        /// who switches between several custom endpoints (institutional
        /// gateways) and had to open Settings for every switch.
        /// </summary>
        public Func<List<CustomProfileMenuItem>> CustomProfilesSource { get; set; }

        private void OnProviderSelectorClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            var menu = new ContextMenuStrip { Font = new Font("Segoe UI", UiScale.FontSize(8.5f)) };
            BuildProviderMenuItems(menu, _currentProvider, _currentModel,
                CustomProfilesSource, OnModelMenuItemClicked);
            menu.Show(_lblProvider, new Point(0, -menu.PreferredSize.Height));
        }

        /// <summary>
        /// Fills a provider/model menu: every built-in provider's models, then
        /// one submenu with the custom OpenAI-compatible profiles (their
        /// profile NAME travels as the modelId, which is what
        /// AiSettings.SetProviderAndModel expects for custom_openai). Shared by
        /// this control and the chat status bar so the two menus can't drift.
        /// </summary>
        internal static void BuildProviderMenuItems(ContextMenuStrip menu,
            string currentProvider, string currentModel,
            Func<List<CustomProfileMenuItem>> customProfilesSource,
            EventHandler onItemClicked)
        {
            // #106: curated models plus what the provider's own list added.
            var aiSettings = SettingsService.Current?.AiSettings;
            foreach (var providerKey in LlmModels.AllProviderKeys)
            {
                var models = Core.ModelCatalog.ModelsFor(providerKey, aiSettings);

                // Custom OpenAI profiles get their own submenu below.
                if (providerKey == LlmModels.ProviderCustomOpenAi)
                    continue;

                if (models.Length == 0) continue;

                var providerName = LlmModels.GetProviderDisplayName(providerKey);
                var providerItem = new ToolStripMenuItem(providerName);

                foreach (var model in models)
                {
                    var modelItem = new ToolStripMenuItem(model.DisplayName)
                    {
                        ToolTipText = model.Description,
                        Tag = new[] { providerKey, model.Id }
                    };

                    // Checkmark for current selection
                    if (providerKey == currentProvider && model.Id == currentModel)
                        modelItem.Checked = true;

                    modelItem.Click += onItemClicked;
                    providerItem.DropDownItems.Add(modelItem);
                }

                // Bold the provider submenu if it's the active one
                if (providerKey == currentProvider)
                    providerItem.Font = new Font(providerItem.Font, FontStyle.Bold);

                menu.Items.Add(providerItem);
            }

            var profiles = customProfilesSource?.Invoke();
            if (profiles != null && profiles.Count > 0)
            {
                var customItem = new ToolStripMenuItem(
                    LlmModels.GetProviderDisplayName(LlmModels.ProviderCustomOpenAi));
                foreach (var p in profiles)
                {
                    var label = string.IsNullOrEmpty(p.Model)
                        ? p.Name
                        : p.Name + "  (" + p.Model + ")";
                    var profileItem = new ToolStripMenuItem(label)
                    {
                        Tag = new[] { LlmModels.ProviderCustomOpenAi, p.Name }
                    };
                    if (p.IsActive) profileItem.Checked = true;
                    profileItem.Click += onItemClicked;
                    customItem.DropDownItems.Add(profileItem);
                }
                if (currentProvider == LlmModels.ProviderCustomOpenAi)
                    customItem.Font = new Font(customItem.Font, FontStyle.Bold);
                menu.Items.Add(customItem);
            }
        }

        private void OnModelMenuItemClicked(object sender, EventArgs e)
        {
            var item = sender as ToolStripMenuItem;
            var tag = item?.Tag as string[];
            if (tag == null || tag.Length != 2) return;

            ModelChangeRequested?.Invoke(tag[0], tag[1]);
        }

        /// <summary>
        /// Updates the segment count display.
        /// </summary>
        public void UpdateSegmentCounts(int emptyCount, int totalCount, int filteredCount = -1, int notFinalizedCount = -1)
        {
            // The two modes list different scopes at the same positions, so read the
            // one that is showing: through GetSelectedScope, Proofread's "All segments"
            // came out as Translate's "All unfinished segments".
            if (_currentMode != BatchMode.Translate)
            {
                var proofScope = GetSelectedProofreadScope();
                _lblSegmentCount.Text =
                    (proofScope == ProofreadScope.Filtered || proofScope == ProofreadScope.FilteredConfirmedOnly) && filteredCount >= 0
                        ? $"Segments: {filteredCount} filtered / {emptyCount} empty / {totalCount} total"
                        : $"Segments: {emptyCount} empty / {totalCount} total";
                UpdateTranslateButton();
                return;
            }

            var scope = GetSelectedScope();
            if ((scope == BatchScope.Filtered || scope == BatchScope.FilteredEmptyOnly) && filteredCount >= 0)
                _lblSegmentCount.Text = $"Segments: {filteredCount} filtered / {emptyCount} empty / {totalCount} total";
            else if (scope == BatchScope.NotFinalized && notFinalizedCount >= 0)
                _lblSegmentCount.Text = $"Segments: {notFinalizedCount} unfinished / {totalCount} total";
            else
                _lblSegmentCount.Text = $"Segments: {emptyCount} empty / {totalCount} total";
            UpdateTranslateButton();
        }

        /// <summary>
        /// Populates the prompt dropdown with available prompts and selects the specified one.
        /// When categoryFilter is provided, only prompts whose Domain matches are shown.
        /// If no prompt matches selectedRelativePath and a projectName is provided,
        /// the dropdown auto-selects the first prompt whose name contains the project name.
        /// </summary>
        /// <summary>
        /// Does a prompt in <paramref name="category"/> belong under
        /// <paramref name="filter"/>? True for the folder itself and anything
        /// below it, so "Proofread/Default" counts as Proofread.
        /// </summary>
        /// <remarks>
        /// This used to be an exact string comparison, which excluded every
        /// prompt the plugin ships: the default proofreading prompt declares
        /// category "Proofread/Default" and the default translate prompt
        /// "Translate/Default", so neither matched its own filter. The Proofread
        /// dropdown was empty for everyone, and on a fresh install - where the
        /// only prompts are the shipped ones - so was Translate. Reported by a
        /// user who could see three prompts in the Proofread folder of the
        /// Library and none of them in the dropdown.
        ///
        /// The trailing separator matters: without it "Proofreading" would match
        /// a filter of "Proofread".
        /// </remarks>
        internal static bool CategoryBelongsTo(string category, string filter)
        {
            var c = (category ?? "").Replace('\\', '/').Trim().Trim('/');
            if (c.Length == 0) return false;
            return string.Equals(c, filter, StringComparison.OrdinalIgnoreCase)
                || c.StartsWith(filter + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The dropdown's first item: no library prompt, the built-in instructions
        /// alone. It said "(None \u2013 default)", which read as the Default
        /// prompt and was not (see Core/BatchPromptChoice). Then "(Built-in
        /// instructions only)" in both modes, while Settings > Library called the
        /// same text "System Prompt" (Michael, 19 Nov 2026). Translate now uses the
        /// Library's name. Proofread keeps its own: the System Prompt is a
        /// translation prompt, and proofreading's instructions are fixed in code.
        /// </summary>
        internal const string BuiltInItemTranslate = "(System Prompt only)";
        internal const string BuiltInItemProofread = "(Built-in checks only)";
        /// <summary>Revise has no built-in task: this item stands for no prompt,
        /// and a run with it is refused before anything is sent.</summary>
        internal const string BuiltInItemRevise = "(No prompt \u2013 choose one)";

        /// <summary>The first item for the list as last filled.</summary>
        private string _builtInItem = BuiltInItemTranslate;

        private static bool IsBuiltInItem(object item)
        {
            var text = item as string;
            return text == BuiltInItemTranslate || text == BuiltInItemProofread || text == BuiltInItemRevise;
        }

        private ToolTip _promptTip;

        /// <summary>Set while <see cref="SetPrompts"/> fills the list, whose own
        /// selection is not the user's pick and must not be stored as one - least
        /// of all the default it falls back to when the stored prompt is gone.</summary>
        private bool _fillingPrompts;

        /// <summary>
        /// The user picked a prompt in the list (not a rebuild of it). Carries
        /// the pick as stored: a prompt's relative path, or
        /// <see cref="BatchPromptChoice.BuiltInOnly"/> for the first item.
        /// </summary>
        public event EventHandler<string> PromptPicked;

        /// <summary>What the prompt list's items mean, for the mode it is in. The
        /// first item said nothing about itself, and the shipped default prompt
        /// was the last of a long list (Michael, 16 Oct 2026).</summary>
        private void UpdatePromptTip()
        {
            if (_promptTip == null || _cmbPrompt == null) return;
            if (_currentMode == BatchMode.Revise)
            {
                _promptTip.SetToolTip(_cmbPrompt,
                    "The prompt from the Revise folder of your Library that describes the change to\r\n" +
                    "make. Revise has no instructions of its own beyond the reply format, so the\r\n" +
                    "prompt is the whole task.\r\n\r\n" +
                    "\u2022 Default Revise Prompt \u2013 a template: describe the change in it (Settings >\r\n" +
                    "   Library), or copy it and make one prompt per kind of change. A run with the\r\n" +
                    "   template's example text still in it is refused.\r\n" +
                    "\u2022 Your own prompts follow. A \u2714 marks the prompt set as active for this\r\n" +
                    "   project in the Prompt Manager.");
                return;
            }
            var proofread = _currentMode == BatchMode.Proofread;
            _promptTip.SetToolTip(_cmbPrompt, proofread
                ? "The prompt from your Library that is sent with Supervertaler's own proofreading\r\n" +
                  "instructions.\r\n\r\n" +
                  "\u2022 " + BuiltInItemProofread + " \u2013 no Library prompt: the built-in checks alone\r\n" +
                  "   (accuracy, completeness, terminology, grammar, number formatting).\r\n" +
                  "\u2022 Default Proofreading Prompt \u2013 used until you choose another prompt: it\r\n" +
                  "   reports only errors it can point to, cites the segments behind a consistency\r\n" +
                  "   claim and proposes no other terminology without evidence.\r\n" +
                  "\u2022 Your own prompts follow. A \u2714 marks the prompt set as active for this\r\n" +
                  "   project in the Prompt Manager."
                : "The prompt from your Library that is sent with Supervertaler's own translation\r\n" +
                  "instructions.\r\n\r\n" +
                  "\u2022 " + BuiltInItemTranslate + " \u2013 no Library prompt: the System Prompt from\r\n" +
                  "   Settings > Library (inline tags, numbers) and the fixed output rules shown\r\n" +
                  "   under it, with your termbase, translation memory matches and memory bank\r\n" +
                  "   as set in AI Settings.\r\n" +
                  "\u2022 Default Translation Prompt \u2013 used until you choose another prompt: a\r\n" +
                  "   general-purpose prompt (fluent, faithful, consistent terminology, matching\r\n" +
                  "   register).\r\n" +
                  "\u2022 Your own prompts follow. A \u2714 marks the prompt set as active for this\r\n" +
                  "   project in the Prompt Manager.");
        }

        /// <summary>The prompts in list order: the mode's shipped prompts first,
        /// then the rest as the Library has them. Stable, so each group keeps its
        /// own order.</summary>
        private static IEnumerable<PromptTemplate> ShippedFirst(List<PromptTemplate> prompts, string categoryFilter)
        {
            Func<PromptTemplate, bool> shipped = p => p != null && p.IsDefault
                && (string.IsNullOrEmpty(categoryFilter) || CategoryBelongsTo(p.Category, categoryFilter));
            return prompts.Where(shipped).Concat(prompts.Where(p => !shipped(p)));
        }

        /// <param name="selectedRelativePath">The stored choice: a prompt's path,
        /// "" for none made, or <see cref="BatchPromptChoice.BuiltInOnly"/> for the
        /// built-in instructions chosen on purpose.</param>
        /// <param name="fallbackPath">Shown when no choice was made and no prompt
        /// is named after the project: the mode's shipped default prompt.</param>
        public void SetPrompts(List<PromptTemplate> prompts, string selectedRelativePath,
            string categoryFilter = null, string projectName = null, string activePromptPath = null,
            string fallbackPath = null)
        {
            _activePromptPath = activePromptPath;
            // A deliberate "built-in only" is a choice: no prompt is guessed in its place.
            bool builtInChosen = selectedRelativePath == BatchPromptChoice.BuiltInOnly;
            _fillingPrompts = true;
            try
            {
                FillPrompts(prompts, selectedRelativePath, categoryFilter, projectName, activePromptPath,
                    fallbackPath, builtInChosen);
            }
            finally { _fillingPrompts = false; }
        }

        private void FillPrompts(List<PromptTemplate> prompts, string selectedRelativePath,
            string categoryFilter, string projectName, string activePromptPath,
            string fallbackPath, bool builtInChosen)
        {
            // The list is filled for one mode at a time (categoryFilter), so its
            // first item is named for that mode.
            _builtInItem = CategoryBelongsTo(categoryFilter ?? "", "Proofread") ? BuiltInItemProofread
                : CategoryBelongsTo(categoryFilter ?? "", "Revise") ? BuiltInItemRevise
                : BuiltInItemTranslate;
            _cmbPrompt.Items.Clear();
            _cmbPrompt.Items.Add(_builtInItem);
            _promptList.Clear();

            int selectedIdx = 0;
            int projectMatchIdx = 0;
            int activeIdx = 0;
            int fallbackIdx = 0;
            if (prompts != null)
            {
                foreach (var p in ShippedFirst(prompts, categoryFilter))
                {
                    // Is this the active prompt for the project?
                    // Marker-tolerant (#100): the remembered path may predate a
                    // rename of the file it names.
                    var isActive = PromptPaths.Match(p.RelativePath, activePromptPath);

                    // Filter by category if specified – but always include the active
                    // prompt even if its category doesn't match, so "Set as active"
                    // works for any prompt regardless of folder.
                    if (!string.IsNullOrEmpty(categoryFilter)
                        && !CategoryBelongsTo(p.Category, categoryFilter)
                        && !isActive)
                        continue;

                    _promptList.Add(p);
                    _cmbPrompt.Items.Add(isActive ? p.Name + "  \u2714" : p.Name);
                    if (isActive) activeIdx = _cmbPrompt.Items.Count - 1;

                    if (PromptPaths.Match(p.RelativePath, selectedRelativePath))
                    {
                        selectedIdx = _cmbPrompt.Items.Count - 1;
                    }

                    if (fallbackIdx == 0 && PromptPaths.Match(p.RelativePath, fallbackPath))
                        fallbackIdx = _cmbPrompt.Items.Count - 1;

                    // Track first prompt whose name contains the project name (fallback)
                    if (projectMatchIdx == 0 && !string.IsNullOrEmpty(projectName) &&
                        p.Name.IndexOf(projectName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        projectMatchIdx = _cmbPrompt.Items.Count - 1;
                    }
                }
            }

            // The active prompt wins, whenever there is one.
            //
            // The tick and the closed-box text used to be worked out
            // independently: the tick from the active prompt, the text from a
            // path lookup or a project-name guess. So one control could give two
            // answers at once — "BARI" showing in the box, the tick against
            // "TRAX v5" once opened. The tick means active, and active is what a
            // run should use, so the box has to agree with it.
            //
            // The project-name fallback stays, but only when nothing is active:
            // it is a guess, and a guess must not outrank a choice.
            if (activeIdx > 0)
                selectedIdx = activeIdx;
            else if (selectedIdx == 0 && !builtInChosen && projectMatchIdx > 0)
                selectedIdx = projectMatchIdx;
            else if (selectedIdx == 0 && !builtInChosen && fallbackIdx > 0)
                selectedIdx = fallbackIdx;

            _cmbPrompt.SelectedIndex = selectedIdx;

            // Auto-size dropdown width to fit longest item
            int maxWidth = _cmbPrompt.Width;
            using (var g = _cmbPrompt.CreateGraphics())
            {
                foreach (var item in _cmbPrompt.Items)
                {
                    var w = (int)g.MeasureString(item.ToString(), _cmbPrompt.Font).Width + UiScale.Pixels(24);
                    if (w > maxWidth) maxWidth = w;
                }
            }
            _cmbPrompt.DropDownWidth = maxWidth;
        }

        /// <summary>
        /// Returns the currently selected prompt template, or null if "(None)" is selected.
        /// </summary>
        public PromptTemplate GetSelectedPrompt()
        {
            var idx = _cmbPrompt.SelectedIndex - 1; // 0 = "(None)", so subtract 1
            if (idx < 0 || idx >= _promptList.Count)
                return null;
            return _promptList[idx];
        }

        /// <summary>
        /// Returns the relative path of the selected prompt (for settings persistence).
        /// </summary>
        public string GetSelectedPromptPath()
        {
            var prompt = GetSelectedPrompt();
            if (prompt != null) return prompt.RelativePath ?? "";
            // The first item is a choice, stored as such: "" means "never
            // chosen", which runs the mode's shipped default (Core/BatchPromptChoice).
            return BatchPromptChoice.BuiltInOnly;
        }

        /// <summary>
        /// Returns the selected batch scope (for Translate mode).
        /// </summary>
        public BatchScope GetSelectedScope()
        {
            switch (_cmbScope.SelectedIndex)
            {
                case 1: return BatchScope.All;
                case 2: return BatchScope.NotFinalized;
                case 3: return BatchScope.Filtered;
                case 4: return BatchScope.FilteredEmptyOnly;
                default: return BatchScope.EmptyOnly;
            }
        }

        /// <summary>
        /// Returns the segment limit (0 = no limit).
        /// </summary>
        public int GetMaxSegments() => (int)_nudMaxSegments.Value;

        /// <summary>
        /// Returns the selected proofread scope (for Proofread mode).
        /// </summary>
        public ProofreadScope GetSelectedProofreadScope()
        {
            // By index, matching PopulateProofreadScopes.
            switch (_cmbScope.SelectedIndex)
            {
                case 1: return ProofreadScope.DraftOnly;
                case 2: return ProofreadScope.TranslatedAndConfirmed;
                case 3: return ProofreadScope.AllSegments;
                case 4: return ProofreadScope.Filtered;
                case 5: return ProofreadScope.FilteredConfirmedOnly;
                default: return ProofreadScope.ConfirmedOnly;
            }
        }

        /// <summary>
        /// Reports progress from the batch translator.
        /// </summary>
        public void ReportProgress(int current, int total, string message, bool isError)
        {
            if (total > 0)
            {
                _progressBar.Maximum = total;
                _progressBar.Value = Math.Min(current, total);
                _lblProgress.Text = $"{current}/{total}";
            }

            if (!string.IsNullOrEmpty(message))
                AppendLog(message, isError);
        }

        /// <summary>
        /// Reports batch translation completion.
        /// </summary>
        public void ReportCompleted(int translated, int failed, int skipped,
            TimeSpan elapsed, bool cancelled)
        {
            SetRunning(false);

            var status = cancelled ? "Cancelled" : "Complete";
            AppendLog(
                $"\u2013 {status}: {translated} translated, {failed} failed " +
                $"({elapsed.TotalSeconds:F1}s)",
                false);
        }

        /// <summary>
        /// Reports proofreading progress.
        /// </summary>
        public void ReportProofreadProgress(int current, int total)
        {
            if (total > 0)
            {
                _progressBar.Maximum = total;
                _progressBar.Value = Math.Min(current, total);
                _lblProgress.Text = $"{current}/{total}";
            }

            AppendLog($"\u2713 Checking segment {current}/{total}\u2026", false);
        }

        /// <summary>
        /// Reports proofreading completion with summary.
        /// </summary>
        public void ReportProofreadCompleted(int checkedCount, int issues, int ok,
            TimeSpan elapsed, bool cancelled)
        {
            SetRunning(false);

            var status = cancelled ? "Cancelled" : "Complete";
            var issueMarker = issues > 0 ? "\u26A0" : "\u2713";
            AppendLog(
                $"\u2013 {status}: {issueMarker} {issues} issue{(issues != 1 ? "s" : "")} found, " +
                $"\u2713 {ok} OK ({elapsed.TotalSeconds:F1}s)",
                false);
        }

        /// <summary>Reports the end of a Revise run.</summary>
        public void ReportReviseCompleted(int sent, int revised, int unchanged, int notAnswered,
            TimeSpan elapsed, bool cancelled)
        {
            SetRunning(false);
            var status = cancelled ? "Cancelled" : "Complete";
            AppendLog(
                $"\u2013 {status}: {revised} change{(revised != 1 ? "s" : "")} proposed, {unchanged} unchanged" +
                (notAnswered > 0 ? $", {notAnswered} not answered" : "") +
                $" ({elapsed.TotalSeconds:F1}s)." +
                (revised > 0 ? " Review them on the Reports tab: nothing is written until you apply them." : ""),
                notAnswered > 0);
        }

        /// <summary>The comments box says what it does in the mode showing: a
        /// proofread adds its findings at the end of the run, a revision adds
        /// the reason for a change when the change is applied.</summary>
        private void UpdateAddCommentsText()
        {
            if (_chkAddComments == null) return;
            var revise = _currentMode == BatchMode.Revise;
            _chkAddComments.Text = revise
                ? "Add reasons as Trados comments"
                : "Also add issues as Trados comments";
            if (_addCommentsTip == null) _addCommentsTip = new ToolTip { AutoPopDelay = 20000 };
            _addCommentsTip.SetToolTip(_chkAddComments, revise
                ? "When you apply a proposed change on the Reports tab, the AI's reason for it\r\n" +
                  "is added to the segment as a Trados comment. Nothing is added for a proposal\r\n" +
                  "you do not apply."
                : "At the end of the run, each issue found is added to its segment as a Trados\r\n" +
                  "comment.");
        }
        private ToolTip _addCommentsTip;

        /// <summary>
        /// Toggles the UI between running and idle states.
        /// </summary>
        /// <summary>#135: whether any batch run is in progress - the memory bank must not change under one.</summary>
        public static bool IsAnyRunning { get; private set; }
        /// <summary>#135: raised when a run ends, so a deferred bank switch can be applied.</summary>
        public static event Action RunFinished;

        public void SetRunning(bool running)
        {
            _isRunning = running;
            IsAnyRunning = running;
            if (!running) { try { RunFinished?.Invoke(); } catch { } }
            UpdateActionButtonText();
            _cmbScope.Enabled = !running;
            _nudBatchSize.Enabled = !running;   // a run uses the size it started with
            _chkIncludeDocument.Enabled = !running;   // and the document context it started with
            _cmbPrompt.Enabled = !running;
            _rbTranslate.Enabled = !running;
            _rbProofread.Enabled = !running;
            _rbRevise.Enabled = !running;
            _chkClipboardMode.Enabled = !running;
            // Read when the run ends: it must say then what it said at the start.
            _chkAddComments.Enabled = !running;
            _chkTargetOnly.Enabled = !running;
            if (_btnCopyToClipboard != null)
                _btnCopyToClipboard.Enabled = !running;

            if (!running)
            {
                _progressBar.Value = 0;
                _lblProgress.Text = "";
            }
        }

        /// <summary>
        /// Appends a timestamped line to the log.
        /// </summary>
        public void AppendLog(string message, bool isError = false)
        {
            var timestamp = DateTime.Now.ToString("HH:mm:ss");
            var prefix = isError ? "\u2717 " : "";
            var line = timestamp + "  " + prefix + message + Environment.NewLine;

            _txtLog.AppendText(line);
            // Auto-scroll to bottom
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.ScrollToCaret();
        }

        /// <summary>
        /// Resets the control state (e.g., when document changes).
        /// </summary>
        public void Reset()
        {
            _progressBar.Value = 0;
            _lblProgress.Text = "";
            _lblSegmentCount.Text = "Segments: \u2013";
            SetRunning(false);
        }

        private void UpdateTranslateButton()
        {
            // Disable translate button if there are no segments
            // (actual logic depends on document state; the ViewPart calls this)
        }
    }
}
