using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi;
using Sdl.Desktop.IntegrationApi.Extensions;
using Sdl.Desktop.IntegrationApi.Interfaces;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.TranslationStudioAutomation.IntegrationApi;
using Sdl.ProjectAutomation.FileBased;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Models;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Trados Studio editor ViewPart that docks the TermLens panel above the editor.
    /// Listens to segment changes and updates the terminology display accordingly.
    /// </summary>
    [ViewPart(
        Id = "TermLensEditorViewPart",
        Name = "TermLens",
        Description = "Terminology display for Trados Studio",
        Icon = "TermLensIcon"
    )]
    [ViewPartLayout(typeof(EditorController), Dock = DockType.Top, Pinned = true)]
    public partial class TermLensEditorViewPart : AbstractViewPartController
    {
        private static readonly Lazy<TermLensControl> _control =
            new Lazy<TermLensControl>(() => new TermLensControl());

        private static readonly Lazy<MainPanelControl> _mainPanel =
            new Lazy<MainPanelControl>(() => new MainPanelControl(_control.Value));

        // Single instance – Trados creates exactly one ViewPart of each type.
        // Used by AddTermAction to trigger a reload after inserting a term.
        private static TermLensEditorViewPart _currentInstance;

        /// <summary>True while a document is open and TermLens is live - the
        /// precondition for <see cref="HandleEditCurrentTerm"/> to do anything.</summary>
        public static bool HasActiveInstance => _currentInstance != null;

        // Captured on the UI thread in Initialize(). Lets GetCurrentUsageContext()
        // tell whether it may safely touch the (thread-affine) Trados document model.
        private static int _uiThreadId;

        // Last usage-attribution snapshot, built on the UI thread and cached so the
        // usage logger can read it from a background thread (batch translation fires
        // PromptCompleted off the UI thread) WITHOUT touching the Trados model off-
        // thread, which can throw or fault natively.
        private static volatile Core.UsageContextSnapshot _cachedUsageContext;

        private EditorController _editorController;
        private Core.EditCapture.CaptureStore _captureStore;
        private Core.EditCapture.CaptureController _capture;
        private IStudioDocument _activeDocument;
        /// <summary>
        /// The shared settings instance. A property, not a field: a private copy
        /// here is what reverted a memory bank switched in the Assistant pane,
        /// because opening Settings from this pane handed the dialog stale state
        /// and its save won. See docs/design/settings-single-source-of-truth.md.
        ///
        /// <para>Note this instance carries the active project's overlay (see
        /// ApplyProjectOverlay): settings.json is deliberately used as the channel
        /// that lets disk-reading actions such as Alt+Down see the CURRENT
        /// project's Write termbases. Sharing the instance makes that visible in
        /// memory too, rather than only after a save/reload round trip.</para>
        /// </summary>
        private TermLensSettings _settings => SettingsService.Current;

        // MultiTerm integration
        private List<MultiTermTermbaseConfig> _multiTermConfigs;
        /// <summary>Attached termbases the open document cannot use (no index for one of
        /// its languages), each with its NotReadReason. Never loaded; listed so the user
        /// sees why. Set with <see cref="_multiTermConfigs"/>.</summary>
        private List<MultiTermTermbaseConfig> _multiTermNotRead;
        private List<MultiTermTermbaseInfo> _multiTermInfos;
        private List<TerminologyProviderFallback> _fallbackProviders;
        private Dictionary<string, DateTime> _multiTermFileTimestamps;

        // Source texts already queried against the fallback terminology providers
        // (issue #38). Prevents a repeat batch re-running the same per-segment
        // lookups. Cleared whenever the MultiTerm set is rebuilt.
        private readonly HashSet<string> _prewarmedTexts = new HashSet<string>(StringComparer.Ordinal);
        private readonly object _prewarmedTextsLock = new object();

        // Prompt library (shared – used by settings dialog)
        private PromptLibrary _promptLibrary;

        // Per-project settings – tracks the active project's .sdlproj path
        private string _currentProjectPath;
        private string _currentProjectName;

        // Editor-selection → TermLens highlight. The SDK's Source/TargetSelection
        // are stable per-document instances with plain Changed events; the exact
        // instances we subscribed to are kept so unsubscription can't miss when
        // the active document changes. The timer debounces the burst of Changed
        // events fired while the user drags a selection. Selection.Current
        // decides which side drives the highlight, so there is always exactly
        // one selection reflected in the panel.
        private SourceSelection _subscribedSourceSelection;
        private TargetSelection _subscribedTargetSelection;
        private System.Windows.Forms.Timer _selectionHighlightTimer;

        // --- Alt+digit shortcut state machine ---
        private static int? _pendingDigit;
        private static int _pendingRepeatCount;   // repeated mode: how many times same digit pressed
        private static int _pendingAccumulated;    // sequential mode: accumulated number so far
        private static System.Windows.Forms.Timer _chordTimer;

        // --- Escape for the pop-ups, and the opt-in Ctrl tap (memoQ-style) ---
        private static EscapeMessageFilter _escapeFilter;
        private static CtrlTapHook _ctrlTapHook;   // UI thread only; null unless the tap is switched on
        private static EscapeKeyHook _escapeHook;
        private static EscapeKeyHookLL _escapeHookLL;

        // ───────────────────────────────────────────────────────────────
        // Termbase DB file watcher (cross-process auto-refresh, v4.19.113;
        // reworked 18.20.205)
        // ───────────────────────────────────────────────────────────────
        // Workbench, Sidekick or a second Studio can write the same
        // supervertaler.db. (The MCP tools do not need this: they run in this
        // process and refresh the index directly - see NotifyTermsEdited.)
        //   1. The database is in WAL mode, so a commit is appended to
        //      supervertaler.db-wal; supervertaler.db itself changes only at a
        //      checkpoint, and with any connection held open (pooled ones are)
        //      that can be hours later. Both files are watched. Watching only
        //      the .db is why a term added elsewhere did not show until ↻.
        //      The -shm file is ignored: every read touches it, ours included.
        //   2. Each event restarts a one-second timer, so a burst of writes
        //      (a 5,000-term import) ends in one check, not thousands.
        //   3. The check compares a snapshot of the termbase tables (COUNT +
        //      MAX(id) on termbases; COUNT + MAX(id) + MAX(modified_date) on
        //      termbase_terms) with the one recorded at the last reload or own
        //      write, so TM writes and checkpoints - same file - are skipped.
        //   4. The reload reads the terms on a background thread with its own
        //      connection and swaps them in on the UI thread, keeping the
        //      MultiTerm entries, so typing never waits for the read. Reloads
        //      never overlap: one requested while another runs makes that one
        //      go round once more.
        //   5. Own writes (NotifyTermInserted / TermsEdited / Deleted …)
        //      refresh the snapshot, so their own WAL events do not reload.
        private FileSystemWatcher _dbWatcher;
        private System.Threading.Timer _dbQuietTimer;
        private const int DbQuietMs = 1000;
        private string _watchedDbPath;
        // Snapshot tuple: (termbasesCount, termbasesMaxId, termsCount,
        // termsMaxId, termsMaxModified). Compared as-is.
        private Tuple<long, long, long, long, string> _dbSnapshot;

        // Static, like the control whose index they guard (_control).
        private static readonly object _termReloadLock = new object();
        private static bool _termReloadRunning;
        // What the reload still owes: asked while one runs, the largest request
        // waits here and that one goes round once more.
        private static ReloadKind _termReloadPending;

        /// <summary>What a requested termbase reload must do; a larger one includes the smaller.</summary>
        private enum ReloadKind
        {
            None = 0,
            /// <summary>The database may have changed elsewhere: reload only if its termbase tables did.</summary>
            IfChanged = 1,
            /// <summary>Re-read the Supervertaler terms.</summary>
            Terms = 2,
            /// <summary>Re-read the Supervertaler terms and the project's MultiTerm termbases.</summary>
            Full = 3
        }

        protected override IUIControl GetContentControl()
        {
            return _mainPanel.Value;
        }

        private bool _initialized;

        /// <summary>
        /// Runs Initialize() if Trados hasn't already (it only does so when the
        /// pane is first SHOWN). Lets the TermPicker pane guarantee that
        /// TermLens is tracking the document even when its own pane has never
        /// been opened – otherwise the picker sits empty until the user clicks
        /// the TermLens tab. Idempotent: the guard also protects against Trados
        /// calling Initialize() afterwards, which would otherwise double-wire
        /// every event subscription.
        /// </summary>
        public void EnsureInitialized()
        {
            if (!_initialized) Initialize();
        }

        protected override void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _currentInstance = this;
            _uiThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            // Translation Results covering this pane on every segment (EverTM Matches > Options; off by default).
            Core.TranslationResultsGuard.Watch(this, _mainPanel.Value);
            ProjectProfileStore.AttachUiThread();

            // Startup notices are marshalled onto this context when the TermLens
            // pane has no window handle to BeginInvoke through — which is the
            // normal case now that Initialize is forced whether or not the pane
            // is ever shown (issues #54, #56).
            Core.StartupNotices.CaptureUiContext();

            // The TermLens popup opens with Alt+L (TermLensPopupAction). The
            // Ctrl tap, retired in 186 because another program's swallowed Ctrl
            // shortcut looked exactly like one, is back in 211 as an opt-in
            // (TermLens settings) with stricter detection: CtrlTapHook, applied
            // from the settings by ApplyPopupKey below.
            if (_escapeFilter == null)
            {
                _escapeFilter = new EscapeMessageFilter(
                    () => TryCloseNumberPopup() || TryCloseTermLensPopup());
                System.Windows.Forms.Application.AddMessageFilter(_escapeFilter);

                // Escape needs a GetMessage hook, NOT the filter above: Studio's
                // editor preprocessing consumes dialog-navigation keys before
                // the WinForms filter chain ever sees them (measured - Ctrl
                // arrives there, Escape does not). Same mechanism the chat
                // input uses to intercept Enter.
                _escapeHook = new EscapeKeyHook(HandleGlobalEscape);
                _escapeHookLL = new EscapeKeyHookLL(HandleGlobalEscape);
            }
            ApplyPopupKey(_settings);

            // License check – show/hide activation overlay based on tier.
            // Named handler (not a lambda) so Dispose can unsubscribe; the
            // singletons LicenseManager.Instance / _control would otherwise
            // hold dead view-part instances alive across document reopens
            // and fan out every license-state notification to all of them.
            LicenseManager.Instance.LicenseStateChanged += OnLicenseStateChanged;

            // Check for plugin updates in the background.
            // Runs regardless of license state – even expired-trial users should
            // know about new versions.
            var ctrl = _control.Value;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    var update = await UpdateChecker.CheckForUpdateAsync(_settings);
                    if (!update.HasValue) return;

                    // Queued rather than shown directly: StartupNotices waits for
                    // the pane's handle (Initialize runs before the control is
                    // parented in the Trados docking framework), owns the dialog
                    // to Studio's window so it can't open behind it, and holds it
                    // back until any other notice is off the screen (issue #54).
                    Core.StartupNotices.Enqueue(ctrl, "update", owner =>
                        ShowUpdateDialog(update.Value.version, update.Value.url, update.Value.pluginUrl, owner,
                            update.Value.signedCopy));
                }
                catch
                {
                    // Silently ignore – network errors, parse errors, etc.
                }
            });

            // Anonymous usage statistics – opt-in dialog + background ping
            ShowUsageStatisticsOptIn(ctrl);
            System.Threading.Tasks.Task.Run(async () =>
            {
                try { await UsageStatistics.SendPingAsync(); } catch { }
            });

            // One-question dev survey (issue #43) – shown only if there's an
            // active question the user hasn't answered/dismissed yet.
            ShowSurveyPrompt(ctrl);

            // One-off SuperMemory-future announcement, targeted at users who
            // currently have SuperMemory switched on.
            ShowSuperMemoryAnnouncement(ctrl);

            // Settings load themselves on first touch via SettingsService.
            // Touched here so they are ready even when unlicensed, which is what
            // lets the settings dialog open for a user entering a licence key.
            var _ = _settings;

            // Apply global UI scale factor before any controls are created.
            // SeedSystemScale picks up the current Windows DPI (1.0 at 100%,
            // 1.5 at 150%, etc.) so plugin layouts don't squish on hi-DPI
            // displays even when the user hasn't dialled in a custom UI
            // scale via TermLens settings. UserFactor stacks on top.
            UiScale.SeedSystemScale();
            UiScale.UserFactor = _settings.UiScaleFactor;

            // Initialize prompt library and seed default prompts on first run
            _promptLibrary = new PromptLibrary();
            _promptLibrary.EnsureDefaultPrompts();

            // Wire up the gear/settings button – must be done even when
            // unlicensed so users can open Settings → License to activate.
            _mainPanel.Value.SettingsRequested += OnSettingsRequested;

            // Wire up editor controller and load termbases regardless of tier –
            // AssistantOnly users need termbase terms for AI prompt context even
            // though the TermLens UI panel is locked.
            _editorController = Core.StudioEditor.Controller;

            if (_editorController != null)
            {
                _editorController.ActiveDocumentChanged += OnActiveDocumentChanged;

                // Checks each opened document for source text outside any segment,
                // in the background; the warning shows in this panel.
                UnsegmentedTextMonitor.Attach(_editorController);

                // Fills the project's TM field values (Project, Client) when switched on, so Studio stamps them.
                TmFieldStampMonitor.Attach(_editorController);

                // Job profiles: Studio's customer list in alphabetical order, once per session (logged if it can't be).
                StudioCustomers.SortOnceThisSession();

                StartEditCapture();

                // If a document is already open, wire up to it immediately
                if (_editorController.ActiveDocument != null)
                {
                    _activeDocument = _editorController.ActiveDocument;
                    _activeDocument.ActiveSegmentChanged += OnActiveSegmentChanged;
                    _activeDocument.ActiveFilePropertiesChanged += OnActiveFilePropertiesChanged;
                    SubscribeSourceSelection(_activeDocument);

                    // Apply per-project settings if available
                    ApplyProjectSettingsFromDocument(_activeDocument);
                }
            }

            // Load termbase + project .sdltb/.ttb termbases on a background
            // thread so the editor view part can finish Initialize quickly and
            // Studio's UI becomes responsive immediately. Cold-disk SQLite reads
            // for 92K+ Supervertaler terms plus several project termbases take
            // ~2 minutes on x64 Studio 2026; doing that synchronously blocked
            // editor activation for the whole duration. After the background
            // load completes, marshal a UI refresh so chips appear on whatever
            // segment is currently active.
            //
            // While loading is in progress, _matcher is empty so segment clicks
            // simply show no term chips yet — the user can still scroll, edit,
            // and translate normally. The reload installs the database file
            // watcher once it knows which database it loaded (v4.19.113: cross-
            // process edits, typically by Workbench, then reload by themselves).
            RequestTermbaseReload(ReloadKind.Full);
            System.Threading.Tasks.Task.Run(() =>
            {
                try { MigrateGlobalAiTermbaseListIfNeeded(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[TermLens] AI termbase list migration failed: " + ex);
                }
            });

            // v4.19.113: wire the new ↻ refresh button in the TermLens
            // header to the same reload path F5 uses.
            try
            {
                _control.Value.RefreshRequested -= OnTermLensRefreshRequested;
                _control.Value.RefreshRequested += OnTermLensRefreshRequested;
            }
            catch { /* control not yet realised */ }

            // Start periodic check for MultiTerm config changes (e.g. user
            // toggles Enabled in Project Settings → Termbases mid-session)
            StartMultiTermConfigTimer();

            if (!LicenseManager.Instance.HasTier1Access)
            {
                _control.Value.ShowLicenseRequired();
                return;
            }

            // ─── TermLens UI wiring (Tier1+ only) ──────────────────────

            // Wire up term insertion – when user clicks a translation in the panel
            _control.Value.TermInsertRequested += OnTermInsertRequested;

            // Wire up right-click edit/delete/non-translatable on term blocks
            _control.Value.TermEditRequested += OnTermEditRequested;
            _control.Value.TermDeleteRequested += OnTermDeleteRequested;
            _control.Value.TermNonTranslatableToggled += OnTermNonTranslatableToggled;

            // Wire up font size changes from the A+/A- buttons in the panel header
            _control.Value.FontSizeChanged += OnFontSizeChanged;

            // 211: the active segment's Studio comments at the bottom of the pane
            WireComments();

            // Apply persisted font size
            _control.Value.SetFontSize(_settings.PanelFontSize);

            // Apply shortcut style to badge rendering
            TermBlock.UseRepeatedDigitBadges = _settings.TermShortcutStyle == "repeated";
            TermCaseAdapter.Enabled = _settings.AdaptTermCasing;

            // Display the current segment immediately (even without a termbase, show all words)
            UpdateFromActiveSegment();
        }

        /// <summary>The termbases whose Read tick is off, or null for none.</summary>
        private HashSet<long> DisabledTermbaseSet()
        {
            return _settings.DisabledTermbaseIds != null && _settings.DisabledTermbaseIds.Count > 0
                ? new HashSet<long>(_settings.DisabledTermbaseIds)
                : null;
        }

        /// <summary>
        /// The Supervertaler database TermLens reads: the one in settings if it
        /// exists, else Supervertaler's default locations. Null when there is none.
        /// </summary>
        private string ResolveTermbasePath()
        {
            if (!string.IsNullOrEmpty(_settings.TermbasePath) && File.Exists(_settings.TermbasePath))
                return _settings.TermbasePath;

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Supervertaler_Data", "resources", "supervertaler.db"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Supervertaler", "resources", "supervertaler.db"),
            };
            foreach (var path in candidates)
                if (File.Exists(path)) return path;
            return null;
        }

        /// <summary>
        /// Everything a termbase load depends on. Taken on the UI thread, which
        /// owns the settings and the active document, and taken again when the
        /// read is ready: if it differs by then - a document from another
        /// project opened, a Read tick changed - the read is for the old state
        /// and is not swapped in.
        /// </summary>
        private sealed class TermbaseLoadInputs
        {
            public string DbPath;
            public HashSet<long> Disabled;
            public bool CaseSensitive;
            public string SourceLang;

            public bool SameAs(TermbaseLoadInputs other)
            {
                return other != null
                    && string.Equals(DbPath, other.DbPath, StringComparison.OrdinalIgnoreCase)
                    && CaseSensitive == other.CaseSensitive
                    && string.Equals(SourceLang, other.SourceLang, StringComparison.Ordinal)
                    && (Disabled == null) == (other.Disabled == null)
                    && (Disabled == null || Disabled.SetEquals(other.Disabled));
            }
        }

        private TermbaseLoadInputs CaptureLoadInputs()
        {
            return new TermbaseLoadInputs
            {
                DbPath = ResolveTermbasePath(),
                Disabled = DisabledTermbaseSet(),
                CaseSensitive = _settings.CaseSensitiveMatching,
                SourceLang = GetDocumentSourceLanguage()
            };
        }

        /// <summary>
        /// Detects MultiTerm .sdltb termbases from the active Trados project
        /// and loads their terms into the TermMatcher index.
        /// </summary>
        private void LoadMultiTermTermbases()
        {
            try
            {
                // Clear previous MultiTerm entries from the index - on the UI
                // thread, which renders from it: this runs on the reload's pool
                // thread for ↻, F5, settings changes and start-up.
                UiThread.Invoke(() => _control.Value.ClearMultiTermEntries());
                DisposeFallbackProviders();
                _multiTermConfigs = null;
                _multiTermNotRead = null;
                _multiTermInfos = null;
                _multiTermFileTimestamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

                if (_activeDocument == null) return;

                var notRead = new List<MultiTermTermbaseConfig>();
                _multiTermConfigs = MultiTermProjectDetector.DetectTermbases(_activeDocument, notRead);
                _multiTermNotRead = notRead;

                if (_multiTermConfigs.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("[TermLens] No MultiTerm termbases detected in project");
                    DiagnosticLog.Log("MultiTerm", "LoadMultiTermTermbases: detector returned 0 termbases — nothing to load (TermLens MultiTerm hits will be empty).");
                    return;
                }
                System.Diagnostics.Debug.WriteLine($"[TermLens] Detected {_multiTermConfigs.Count} MultiTerm termbase(s)");
                DiagnosticLog.Log("MultiTerm", $"LoadMultiTermTermbases: detector returned {_multiTermConfigs.Count} termbase(s); attempting load.");

                // Filter out termbases disabled in Supervertaler settings
                var disabledMtIds = _settings.DisabledMultiTermIds ?? new List<long>();

                var mergedIndex = new Dictionary<string, List<TermEntry>>(StringComparer.OrdinalIgnoreCase);
                var infos = new List<MultiTermTermbaseInfo>();
                var failedConfigs = new List<MultiTermTermbaseConfig>();

                foreach (var config in _multiTermConfigs)
                {
                    if (disabledMtIds.Contains(config.SyntheticId))
                        continue;

                    try
                    {
                        using (var reader = TermbaseReaderFactory.Create(config.FilePath))
                        {
                            if (reader.Open())
                            {
                                var index = reader.LoadAllTerms(
                                    config.SourceIndexName, config.TargetIndexName,
                                    config.SyntheticId, config.TermbaseName);

                                // Merge into combined index
                                foreach (var kvp in index)
                                {
                                    if (mergedIndex.TryGetValue(kvp.Key, out var existing))
                                        existing.AddRange(kvp.Value);
                                    else
                                        mergedIndex[kvp.Key] = new List<TermEntry>(kvp.Value);
                                }

                                infos.Add(reader.GetTermbaseInfo(
                                    config.SourceIndexName, config.TargetIndexName,
                                    config.SyntheticId));

                                // Record file timestamp for change detection
                                try { _multiTermFileTimestamps[config.FilePath] = File.GetLastWriteTimeUtc(config.FilePath); }
                                catch { /* ignore timestamp errors */ }
                            }
                            else
                            {
                                // Direct access failed – try API fallback later
                                failedConfigs.Add(config);
                                infos.Add(new MultiTermTermbaseInfo
                                {
                                    SyntheticId = config.SyntheticId,
                                    FilePath = config.FilePath,
                                    Name = config.TermbaseName,
                                    SourceIndexName = config.SourceIndexName,
                                    TargetIndexName = config.TargetIndexName,
                                    LoadMode = MultiTermLoadMode.Failed
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TermLens] Failed to load MultiTerm '{config.TermbaseName}': {ex.Message}");
                        failedConfigs.Add(config);
                        infos.Add(new MultiTermTermbaseInfo
                        {
                            SyntheticId = config.SyntheticId,
                            FilePath = config.FilePath,
                            Name = config.TermbaseName,
                            SourceIndexName = config.SourceIndexName,
                            TargetIndexName = config.TargetIndexName,
                            LoadMode = MultiTermLoadMode.Failed
                        });
                    }
                }

                // Try API fallback for termbases that failed direct access
                if (failedConfigs.Count > 0)
                    SetupFallbackProviders(failedConfigs, infos);

                _multiTermInfos = infos;

                System.Diagnostics.Debug.WriteLine($"[TermLens] MultiTerm merged index: {mergedIndex.Count} keys, {infos.Count} termbases, {failedConfigs.Count} failed");
                DiagnosticLog.Log("MultiTerm",
                    $"LoadMultiTermTermbases: merged index has {mergedIndex.Count} key(s) across {infos.Count} termbase(s) " +
                    $"({failedConfigs.Count} needed the API fallback). These feed both TermLens and (if AI-enabled) the prompt.");
                if (mergedIndex.Count > 0)
                    UiThread.Invoke(() => _control.Value.MergeMultiTermEntries(mergedIndex, infos));
                else if (failedConfigs.Count > 0)
                    System.Diagnostics.Debug.WriteLine("[TermLens] All MultiTerm termbases failed direct load – relying on fallback providers");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TermLens] MultiTerm loading failed: {ex}");
                // Written even with diagnostic logging off, as the old
                // multiterm_debug.log was - but that file sat in
                // %LocalAppData%\Supervertaler.Trados, which the next Studio
                // start deletes, so it was gone before anyone could send it.
                DiagnosticLog.WriteAlways("MultiTerm", $"LoadMultiTermTermbases failed: {ex}");
            }
        }

        /// <summary>
        /// Sets up API-based fallback providers for termbases that couldn't be opened via OleDb.
        /// Uses Trados's ITerminologyProviderManager to try multiple URI schemes.
        /// </summary>
        private void SetupFallbackProviders(
            List<MultiTermTermbaseConfig> failedConfigs,
            List<MultiTermTermbaseInfo> infos)
        {
            try
            {
                var manager = ResolveTerminologyProviderManager();
                if (manager == null) return;

                var factories = DiscoverTerminologyProviderFactories(manager);

                foreach (var config in failedConfigs)
                {
                    try
                    {
                        var candidateUris = BuildCandidateUris(config);

                        Sdl.Terminology.TerminologyProvider.Core.ITerminologyProvider provider = null;

                        // Strategy 1: Check each factory's SupportsTerminologyProviderUri()
                        foreach (var factory in factories)
                        {
                            foreach (var uri in candidateUris)
                            {
                                try
                                {
                                    if (factory.SupportsTerminologyProviderUri(uri))
                                    {
                                        // Use the single-argument overload — the two-argument
                                        // (Uri, ITerminologyProviderCredentialStore) form is obsolete
                                        // in Studio 2024 and removed in Studio 2026.
#if STUDIO17
                                        // Studio 2022 has only the two-argument form, with no default
                                        // for the credential store; the 2024 build binds the call above
                                        // to that same method with null, so pass null here too.
                                        provider = factory.CreateTerminologyProvider(uri, null);
#else
                                        provider = factory.CreateTerminologyProvider(uri);
#endif
                                        if (provider != null) break;
                                    }
                                }
                                catch { }
                            }
                            if (provider != null) break;
                        }

                        // Strategy 2: Try manager.GetTerminologyProvider() with each URI
                        if (provider == null)
                        {
                            foreach (var uri in candidateUris)
                            {
                                try
                                {
                                    provider = manager.GetTerminologyProvider(uri);
                                    if (provider != null) break;
                                }
                                catch { }
                            }
                        }

                        if (provider != null)
                        {
                            var fallback = new TerminologyProviderFallback(
                                provider,
                                config.SourceIndexName,
                                config.TargetIndexName,
                                config.TermbaseName,
                                config.SyntheticId);

                            if (fallback.IsAvailable)
                            {
                                if (_fallbackProviders == null)
                                    _fallbackProviders = new List<TerminologyProviderFallback>();
                                _fallbackProviders.Add(fallback);

                                foreach (var info in infos)
                                {
                                    if (info.SyntheticId == config.SyntheticId)
                                    {
                                        info.LoadMode = MultiTermLoadMode.TerminologyProviderApi;
                                        break;
                                    }
                                }
                            }
                            else
                            {
                                fallback.Dispose();
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Discovers ITerminologyProviderFactory instances from the manager or loaded assemblies.
        /// </summary>
        private List<Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory> DiscoverTerminologyProviderFactories(
            Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager manager)
        {
            var result = new List<Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory>();
            var factoryType = typeof(Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory);

            try
            {
                var mgrType = manager.GetType();
                var flags = System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.Public |
                            System.Reflection.BindingFlags.NonPublic;

                // Search properties for factory collections
                foreach (var prop in mgrType.GetProperties(flags))
                {
                    try
                    {
                        if (prop.PropertyType.Name.Contains("IEnumerable") ||
                            prop.PropertyType.Name.Contains("List") ||
                            prop.PropertyType.Name.Contains("Collection") ||
                            prop.PropertyType.Name.Contains("Factory"))
                        {
                            var val = prop.GetValue(manager);
                            if (val is System.Collections.IEnumerable enumerable)
                            {
                                foreach (var item in enumerable)
                                {
                                    if (item != null && factoryType.IsAssignableFrom(item.GetType()))
                                        result.Add((Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory)item);
                                }
                            }
                        }
                    }
                    catch { }
                }

                // Search fields for factory collections
                foreach (var field in mgrType.GetFields(flags))
                {
                    try
                    {
                        if (field.FieldType.Name.Contains("Factory") ||
                            field.FieldType.Name.Contains("List") ||
                            field.FieldType.Name.Contains("Dictionary"))
                        {
                            var val = field.GetValue(manager);
                            if (val is System.Collections.IEnumerable enumerable)
                            {
                                foreach (var item in enumerable)
                                {
                                    if (item != null && factoryType.IsAssignableFrom(item.GetType()))
                                        result.Add((Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory)item);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // If no factories found via manager, scan loaded assemblies
            if (result.Count == 0)
            {
                try
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            if (!asm.FullName.Contains("Sdl") && !asm.FullName.Contains("MultiTerm"))
                                continue;

                            foreach (var type in asm.GetTypes())
                            {
                                if (type.IsAbstract || type.IsInterface) continue;
                                if (!factoryType.IsAssignableFrom(type)) continue;

                                try
                                {
                                    var instance = Activator.CreateInstance(type) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderFactory;
                                    if (instance != null)
                                        result.Add(instance);
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return result;
        }

        /// <summary>
        /// Builds candidate URIs for a MultiTerm termbase config.
        /// </summary>
        private List<Uri> BuildCandidateUris(MultiTermTermbaseConfig config)
        {
            var uris = new List<Uri>();
            var filePath = config.FilePath;

            // Try to extract URI from SettingsXml
            if (!string.IsNullOrEmpty(config.SettingsXml))
            {
                try
                {
                    var xml = System.Xml.Linq.XElement.Parse(config.SettingsXml);
                    foreach (var el in xml.DescendantsAndSelf())
                    {
                        if (el.Name.LocalName.Contains("Uri") || el.Name.LocalName.Contains("uri") ||
                            el.Name.LocalName.Contains("Path") || el.Name.LocalName.Contains("path") ||
                            el.Name.LocalName.Contains("Location") || el.Name.LocalName.Contains("location"))
                        {
                            var text = el.Value?.Trim();
                            if (!string.IsNullOrEmpty(text))
                            {
                                try { uris.Add(new Uri(text)); }
                                catch { }
                            }
                        }
                        foreach (var attr in el.Attributes())
                        {
                            if (attr.Name.LocalName.Contains("uri") || attr.Name.LocalName.Contains("Uri") ||
                                attr.Name.LocalName.Contains("path") || attr.Name.LocalName.Contains("Path"))
                            {
                                try { uris.Add(new Uri(attr.Value)); }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
            }

            // Try various URI formats for local .sdltb files
            var pathForward = filePath.Replace('\\', '/');
            var schemes = new[]
            {
                $"multiterm:///{pathForward}",
                $"multiterm://{pathForward}",
                $"multiterm:local:///{pathForward}",
                $"sdl-multiterm:///{pathForward}",
                $"glossary:///{pathForward}",
                $"file:///{pathForward}"
            };

            foreach (var s in schemes)
            {
                try
                {
                    var uri = new Uri(s);
                    if (!uris.Any(u => u.ToString() == uri.ToString()))
                        uris.Add(uri);
                }
                catch { }
            }

            return uris;
        }

        /// <summary>
        /// Resolves ITerminologyProviderManager via reflection (multiple strategies).
        /// </summary>
        private Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager ResolveTerminologyProviderManager()
        {
            var managerType = typeof(Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager);

            // Approach 1: Search app type hierarchy for manager properties or DI containers
            try
            {
                var app = SdlTradosStudio.Application;
                var type = app.GetType();
                var flags = System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Public |
                            System.Reflection.BindingFlags.DeclaredOnly;

                while (type != null && type != typeof(object))
                {
                    foreach (var prop in type.GetProperties(flags))
                    {
                        if (managerType.IsAssignableFrom(prop.PropertyType))
                        {
                            try
                            {
                                var val = prop.GetValue(app) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                                if (val != null) return val;
                            }
                            catch { }
                        }

                        if (prop.PropertyType.Name.Contains("Container") ||
                            prop.PropertyType.Name.Contains("ServiceProvider") ||
                            prop.PropertyType.Name.Contains("ComponentContext") ||
                            prop.PropertyType.Name.Contains("Scope"))
                        {
                            try
                            {
                                var container = prop.GetValue(app);
                                if (container != null)
                                {
                                    var mgr = TryResolveFromContainer(container, managerType);
                                    if (mgr != null) return mgr;
                                }
                            }
                            catch { }
                        }
                    }

                    foreach (var field in type.GetFields(flags))
                    {
                        if (managerType.IsAssignableFrom(field.FieldType))
                        {
                            try
                            {
                                var val = field.GetValue(app) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                                if (val != null) return val;
                            }
                            catch { }
                        }

                        if (field.FieldType.Name.Contains("Container") ||
                            field.FieldType.Name.Contains("ServiceProvider") ||
                            field.FieldType.Name.Contains("ComponentContext") ||
                            field.FieldType.Name.Contains("Scope") ||
                            field.FieldType.Name.Contains("Kernel") ||
                            field.FieldType.Name.Contains("Locator"))
                        {
                            try
                            {
                                var container = field.GetValue(app);
                                if (container != null)
                                {
                                    var mgr = TryResolveFromContainer(container, managerType);
                                    if (mgr != null) return mgr;
                                }
                            }
                            catch { }
                        }
                    }

                    type = type.BaseType;
                }
            }
            catch { }

            // Approach 2: Search loaded assemblies for singleton
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (!asm.FullName.Contains("Sdl.Terminology")) continue;

                        foreach (var t in asm.GetTypes())
                        {
                            if (t.IsAbstract || t.IsInterface) continue;
                            if (!managerType.IsAssignableFrom(t)) continue;

                            foreach (var prop in t.GetProperties(
                                System.Reflection.BindingFlags.Static |
                                System.Reflection.BindingFlags.Public |
                                System.Reflection.BindingFlags.NonPublic))
                            {
                                if (managerType.IsAssignableFrom(prop.PropertyType))
                                {
                                    try
                                    {
                                        var val = prop.GetValue(null) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                                        if (val != null) return val;
                                    }
                                    catch { }
                                }
                            }

                            foreach (var field in t.GetFields(
                                System.Reflection.BindingFlags.Static |
                                System.Reflection.BindingFlags.Public |
                                System.Reflection.BindingFlags.NonPublic))
                            {
                                if (managerType.IsAssignableFrom(field.FieldType))
                                {
                                    try
                                    {
                                        var val = field.GetValue(null) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                                        if (val != null) return val;
                                    }
                                    catch { }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // Approach 3: Try direct construction
            try
            {
                var concreteType = typeof(Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager).Assembly
                    .GetType("Sdl.Terminology.TerminologyProvider.Core.TerminologyProviderManager");

                if (concreteType != null)
                {
                    foreach (var ctor in concreteType.GetConstructors(
                        System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic))
                    {
                        if (ctor.GetParameters().Length == 0)
                        {
                            try
                            {
                                var val = ctor.Invoke(new object[0]) as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                                if (val != null) return val;
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Tries to resolve ITerminologyProviderManager from a DI container via Resolve() or GetService().
        /// </summary>
        private Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager TryResolveFromContainer(
            object container, Type serviceType)
        {
            var containerType = container.GetType();

            var resolveMethod = containerType.GetMethod("Resolve", new Type[] { typeof(Type) });
            if (resolveMethod != null)
            {
                try
                {
                    var val = resolveMethod.Invoke(container, new object[] { serviceType })
                        as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                    if (val != null) return val;
                }
                catch { }
            }

            var getServiceMethod = containerType.GetMethod("GetService", new Type[] { typeof(Type) });
            if (getServiceMethod != null)
            {
                try
                {
                    var val = getServiceMethod.Invoke(container, new object[] { serviceType })
                        as Sdl.Terminology.TerminologyProvider.Core.ITerminologyProviderManager;
                    if (val != null) return val;
                }
                catch { }
            }

            return null;
        }

        private void DisposeFallbackProviders()
        {
            if (_fallbackProviders != null)
            {
                foreach (var fb in _fallbackProviders)
                {
                    try { fb.Dispose(); }
                    catch { /* ignore */ }
                }
                _fallbackProviders = null;
            }

            // The pre-warm cache (issue #38) is only valid for the providers that
            // produced it – forget it when they go, so a new project/termbase set
            // re-queries instead of assuming the index is already populated.
            lock (_prewarmedTextsLock)
                _prewarmedTexts.Clear();
        }

        /// <summary>
        /// Returns detected MultiTerm termbase metadata for the settings dialog.
        /// </summary>
        public static List<MultiTermTermbaseInfo> GetMultiTermInfos()
        {
            return _currentInstance?._multiTermInfos ?? new List<MultiTermTermbaseInfo>();
        }

        /// <summary>The Supervertaler-settings switch for one Trados termbase:
        /// true when it is ticked off there, so TermLens, lookup_term and
        /// check_terminology do not load it.</summary>
        public static bool IsMultiTermDisabled(long syntheticId)
        {
            try { return SettingsService.Current?.DisabledMultiTermIds?.Contains(syntheticId) == true; }
            catch { return false; }
        }

        /// <summary>
        /// Like <see cref="GetMultiTermInfos"/>, but resilient for the Settings dialog:
        /// if the live editor view part hasn't loaded MultiTerm info (e.g. the Settings
        /// dialog was opened from the AI Assistant panel or with no document in the
        /// Editor, so <c>_currentInstance</c> is null/empty), it detects the active
        /// project's MultiTerm termbases directly and builds the info on the spot — so an
        /// attached .sdltb still appears in the grid (and its AI box can be ticked)
        /// regardless of how Settings was reached.
        /// </summary>
        public static List<MultiTermTermbaseInfo> GetMultiTermInfosForSettings()
        {
            // Start from the editor instance's already-loaded list (accurate term
            // counts), then reconcile against what the project actually has
            // attached. Returning `live` as-is was not enough (#38, Bug 2): if the
            // snapshot held SOME termbases but was missing one — e.g. it was taken
            // before that termbase finished loading — the missing one had no row at
            // all, not even "Failed to load", so its AI tick box was unreachable
            // even though TermLens was showing its terms. Detection below fills any
            // such gap, so every attached termbase always gets a row.
            var live = _currentInstance?._multiTermInfos;
            var result = new List<MultiTermTermbaseInfo>();
            var seenIds = new HashSet<long>();
            if (live != null)
            {
                foreach (var info in live)
                {
                    result.Add(info);
                    seenIds.Add(info.SyntheticId);
                }
            }

            try
            {
                var doc = Core.StudioEditor.Controller?.ActiveDocument;
                if (doc == null)
                {
                    if (result.Count == 0)
                        DiagnosticLog.Log("MultiTerm", "GetMultiTermInfosForSettings: no live infos and no active document → no MultiTerm rows.");
                    return result;
                }

                var notRead = new List<MultiTermTermbaseConfig>();
                var configs = MultiTermProjectDetector.DetectTermbases(doc, notRead);
                // Termbases the document cannot use still get a row, saying why:
                // leaving them out made a termbase attached in Studio simply absent.
                foreach (var config in notRead)
                {
                    if (!seenIds.Add(config.SyntheticId)) continue;
                    result.Add(new MultiTermTermbaseInfo
                    {
                        SyntheticId = config.SyntheticId,
                        FilePath = config.FilePath,
                        Name = config.TermbaseName,
                        SourceIndexName = config.SourceIndexName,
                        TargetIndexName = config.TargetIndexName,
                        LoadMode = MultiTermLoadMode.NotRead,
                        Status = config.NotReadReason
                    });
                }
                foreach (var config in configs)
                {
                    // Already represented by the live snapshot – keep that row (its
                    // term count came from the real load).
                    if (seenIds.Contains(config.SyntheticId))
                        continue;
                    try
                    {
                        using (var reader = TermbaseReaderFactory.Create(config.FilePath))
                        {
                            if (reader.Open())
                            {
                                // Load so the term count is accurate, then capture the info.
                                reader.LoadAllTerms(config.SourceIndexName, config.TargetIndexName,
                                    config.SyntheticId, config.TermbaseName);
                                result.Add(reader.GetTermbaseInfo(
                                    config.SourceIndexName, config.TargetIndexName, config.SyntheticId));
                                continue;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLog.Log("MultiTerm", $"GetMultiTermInfosForSettings: '{config.TermbaseName}' failed to open: {ex.Message}");
                    }
                    // Open/read failed — still surface the row so it's visible (and tickable).
                    result.Add(new MultiTermTermbaseInfo
                    {
                        SyntheticId = config.SyntheticId,
                        FilePath = config.FilePath,
                        Name = config.TermbaseName,
                        SourceIndexName = config.SourceIndexName,
                        TargetIndexName = config.TargetIndexName,
                        LoadMode = MultiTermLoadMode.Failed
                    });
                }
                int liveCount = live?.Count ?? 0;
                int added = result.Count - liveCount;
                if (added > 0)
                {
                    DiagnosticLog.Log("MultiTerm",
                        $"GetMultiTermInfosForSettings: live snapshot had {liveCount} termbase(s); " +
                        $"detection added {added} missing one(s) from the active project, so the grid shows all {result.Count}.");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log("MultiTerm", "GetMultiTermInfosForSettings fallback threw: " + ex);
            }
            return result;
        }

        /// <summary>
        /// Returns detected MultiTerm configs: every .ttb / .sdltb attached to the
        /// open document's project, including any switched off in Supervertaler's
        /// Termbases settings (which <see cref="GetMultiTermInfos"/> leaves out).
        /// Used by the settings dialog and by the MCP termbase tools, which name
        /// termbases from it (see TermbaseCatalog). Empty until a document is open.
        /// </summary>
        public static List<MultiTermTermbaseConfig> GetMultiTermConfigs()
        {
            return _currentInstance?._multiTermConfigs ?? new List<MultiTermTermbaseConfig>();
        }

        /// <summary>
        /// Termbases attached to the open document's project that it cannot use, each
        /// with <see cref="MultiTermTermbaseConfig.NotReadReason"/>. Not in
        /// <see cref="GetMultiTermConfigs"/> and never loaded; for list_resources and
        /// get_active_project to name. Empty until a document is open.
        /// </summary>
        public static List<MultiTermTermbaseConfig> GetMultiTermNotRead()
        {
            return _currentInstance?._multiTermNotRead ?? new List<MultiTermTermbaseConfig>();
        }

        private void OnLicenseStateChanged(object sender, EventArgs e)
        {
            // Marshal to the panel's UI thread; LicenseManager fires on
            // whichever thread updated the license state.
            if (_control.IsValueCreated && _control.Value.IsHandleCreated)
            {
                _control.Value.BeginInvoke(new Action(() =>
                {
                    if (LicenseManager.Instance.HasTier1Access)
                        _control.Value.HideLicenseRequired();
                    else
                        _control.Value.ShowLicenseRequired();
                }));
            }
        }

        private void OnSettingsRequested(object sender, EventArgs e)
        {
            // One entry point for every gear icon; the tab index is the only
            // thing this panel gets to decide. Everything that used to follow
            // inline here — font size, shortcut style, the prompt library, the
            // termbase reload, and telling the AI Assistant by hand — now lives
            // in RefreshAfterSettingsChanged, which SettingsDialog calls for
            // both panels whichever icon was clicked.
            SafeInvoke(() => SettingsDialog.Show(_control.Value.FindForm(), _promptLibrary, defaultTab: 1));
        }

        private void OnFontSizeChanged(object sender, EventArgs e)
        {
            // Persist the new font size from the A+/A- buttons
            _settings.PanelFontSize = _control.Value.Font.Size;
            SettingsService.Save();

            // Refresh the segment display with the new font
            UpdateFromActiveSegment();
        }

        private void OnActiveDocumentChanged(object sender, DocumentEventArgs e)
        {
            if (_activeDocument != null)
            {
                _activeDocument.ActiveSegmentChanged -= OnActiveSegmentChanged;
                _activeDocument.ActiveFilePropertiesChanged -= OnActiveFilePropertiesChanged;
            }
            UnsubscribeSourceSelection();

            _activeDocument = _editorController?.ActiveDocument;

            if (_activeDocument != null)
            {
                _activeDocument.ActiveSegmentChanged += OnActiveSegmentChanged;
                _activeDocument.ActiveFilePropertiesChanged += OnActiveFilePropertiesChanged;
                SubscribeSourceSelection(_activeDocument);

                // Check if the project has changed – if so, save outgoing and load incoming settings
                ApplyProjectSettingsFromDocument(_activeDocument);

                // Reload MultiTerm termbases – may have switched projects. Give the
                // new document a fresh .ttb retry budget.
                _multiTermLoadRetries = 0;
                LoadMultiTermTermbases();
                UpdateFromActiveSegment();
            }
            else
            {
                SafeInvoke(() => _control.Value.Clear());
            }
        }

        /// <summary>
        /// Detects whether the active document belongs to a different Trados project
        /// and, if so, saves outgoing project settings and loads incoming project settings.
        /// </summary>
        private void ApplyProjectSettingsFromDocument(IStudioDocument document)
        {
            try
            {
                var project = document?.Project as FileBasedProject;
                var projectPath = project?.FilePath;
                var projectName = project?.GetProjectInfo()?.Name;

                System.Diagnostics.Debug.WriteLine($"[TermLens] Project detection: path={projectPath ?? "(null)"}, name={projectName ?? "(null)"}, current={_currentProjectPath ?? "(null)"}");

                // What was read from a project's settings bundle is never served for a
                // different project that now has the same path.
                ProjectProfileStore.ProjectInEditor(projectPath, ProjectIdOf(project));

                // Same project (or no project) – nothing to do
                if (string.Equals(projectPath, _currentProjectPath, StringComparison.OrdinalIgnoreCase))
                    return;

                System.Diagnostics.Debug.WriteLine($"[TermLens] Project switch: '{_currentProjectName}' → '{projectName}'");

                // Save outgoing project settings (if we had a project active)
                SaveCurrentProjectSettings();

                // The incoming project's settings bundle is read afresh, once, below.
                ProjectProfileStore.Invalidate(projectPath);

                // Update tracking
                _currentProjectPath = projectPath;
                _currentProjectName = projectName;

                if (string.IsNullOrEmpty(projectPath))
                    return;

                // Load incoming project settings - or, for a project Studio has
                // renamed, the ones it had under its old path.
                var ps = LoadOrAdoptProjectSettings(projectPath, projectName, project);
                if (ps != null)
                {
                    // Record Studio's id for the project in files that predate it,
                    // so that a later rename can find these settings.
                    var projectId = ProjectIdOf(project);
                    if (projectId != null && string.IsNullOrEmpty(ps.ProjectId))
                    {
                        ps.ProjectId = projectId;
                        ProjectSettings.Save(projectPath, ps);
                    }

                    System.Diagnostics.Debug.WriteLine($"[TermLens] Loaded project settings: db={ps.TermbasePath}, write={ps.WriteTermbaseIds?.Count ?? 0}, disabled={ps.DisabledTermbaseIds?.Count ?? 0}");

                    // One-time migration: older project files have an empty DisabledAiTermbaseIds
                    // which was interpreted as "include all termbases". New projects default to
                    // "disable all termbases" (opt-in). Migrate existing projects on first load
                    // to match the new opt-in default.
                    // Condition: flag is false AND the disabled list is empty. A non-empty
                    // list means the user has already made deliberate AI termbase choices
                    // (even if the flag was reset by an earlier bug in ExtractProjectSettings).
                    if (!ps.AiTermbaseIdsInitialized && ps.DisabledAiTermbaseIds.Count == 0)
                    {
                        var allIds = GetAllTermbaseIds(ps.TermbasePath ?? _settings.TermbasePath);
                        ps.DisabledAiTermbaseIds = new List<long>(allIds);
                        ps.AiTermbaseIdsInitialized = true;
                        ProjectSettings.Save(projectPath, ps);
                        System.Diagnostics.Debug.WriteLine($"[TermLens] Migrated AI termbase IDs for existing project: disabled {allIds.Count} termbases");
                    }

                    // Hand over every termbase id so anything this project has never
                    // heard of is OFF here, not inherited from the previous project (#103).
                    _settings.ApplyProjectOverlay(ps, GetAllTermbaseIds(ps.TermbasePath ?? _settings.TermbasePath));
                    FollowProjectPrompt(ps, projectName);
                    // CRITICAL: persist the global settings file so that
                    // disk-based readers (QuickAddTermAction, AddTermAction)
                    // see the new project's WriteTermbaseIds / ProjectTermbaseId
                    // instead of the previous project's stale values. Pre-fix,
                    // pressing Alt+Down on a freshly-opened project would write
                    // to the previous project's Write termbase.
                    SettingsService.Save();

                    // Reload termbase with the project-specific path and
                    // languages - in the background: on the UI thread this
                    // was Studio frozen while a document opened.
                    RequestTermbaseReload(ReloadKind.Terms);
                }
                else
                {
                    // First time encountering this project – create clean defaults.
                    // We must NOT snapshot _settings here because it still carries
                    // the previous project's overlay (write IDs, project termbase, etc.).
                    System.Diagnostics.Debug.WriteLine($"[TermLens] No project settings found – creating clean defaults");

                    var newPs = NewProjectDefaults(project, projectPath, projectName, out var allIds);
                    _settings.ApplyProjectOverlay(newPs, allIds);
                    FollowProjectPrompt(newPs, projectName);
                    ProjectSettings.Save(projectPath, newPs);
                    // CRITICAL: persist the global settings file so disk-based
                    // readers see the empty WriteTermbaseIds / cleared
                    // ProjectTermbaseId. See comment on the matching call
                    // above for the bug this prevents.
                    SettingsService.Save();

                    // Reload termbase with clean state (in the background)
                    RequestTermbaseReload(ReloadKind.Terms);
                }
            }
            catch
            {
                // Never crash on project detection – fall back to global settings
            }
        }

        /// <summary>
        /// Opens the termbase database briefly and returns all termbase IDs.
        /// Used to pre-populate the disabled list when creating new project defaults.
        /// </summary>
        /// <summary>
        /// Opt-in default migration for the global AI-termbase inclusion list.
        /// Old behaviour: empty DisabledAiTermbaseIds = "include all termbases in AI
        /// prompts" — i.e. opt-out, which silently sends sensitive termbase contents
        /// to the AI provider. New behaviour: opt-in — by default nothing is included,
        /// the user explicitly enables specific termbases.
        ///
        /// This mirrors the per-project migration in OnActiveDocumentChanged: when the
        /// initialized flag is false AND the disabled list is empty, populate the
        /// disabled list with all known termbase IDs and set the flag. Users with any
        /// existing explicit choices (non-empty disabled list) or already-migrated
        /// settings (flag=true) are left untouched.
        ///
        /// Runs on the background termbase-load thread after termbase IDs are known.
        /// </summary>
        private void MigrateGlobalAiTermbaseListIfNeeded()
        {
            try
            {
                var ai = _settings?.AiSettings;
                if (ai == null) return;
                if (ai.AiTermbaseIdsInitialized) return;
                if (ai.DisabledAiTermbaseIds != null && ai.DisabledAiTermbaseIds.Count > 0)
                {
                    // User has pre-existing explicit choices; just mark as initialized
                    // so we don't keep re-evaluating on every load.
                    ai.AiTermbaseIdsInitialized = true;
                    SettingsService.Save();
                    return;
                }

                var allIds = GetAllTermbaseIds(_settings.TermbasePath);
                if (allIds == null || allIds.Count == 0)
                {
                    // No termbases loaded yet — don't migrate prematurely (we'd
                    // mark as initialized with an empty list, defeating the
                    // opt-in default on the next run). Try again next session.
                    return;
                }

                ai.DisabledAiTermbaseIds = new List<long>(allIds);
                ai.AiTermbaseIdsInitialized = true;
                SettingsService.Save();
                System.Diagnostics.Debug.WriteLine(
                    $"[TermLens] Migrated global AI termbase list: disabled {allIds.Count} termbases (opt-in default)");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[TermLens] AI termbase migration failed: " + ex);
            }
        }

        /// <summary>
        /// The settings a project gets the first time the plugin sees it - a new
        /// project, or one at a new path because Studio renamed its .sdlproj: the
        /// database in use now, every termbase OFF until the user opts in, and the
        /// MultiTerm AI choices of the project's template (#36).
        ///
        /// <para>The only definition. Everything that has to create a project's
        /// file comes here, through <see cref="LoadOrCreateProjectSettings"/>,
        /// because to the next reader a file is never "no settings yet" - it IS
        /// the project's settings. Recording a bank matched by project name used
        /// to save a new ProjectSettings holding the bank and nothing else. When
        /// that handler ran before this view part's own (the order between two
        /// view parts on one event is not guaranteed), the project opened with an
        /// empty database path and no write or project termbase, and
        /// SaveCurrentProjectSettings kept it that way.</para>
        /// </summary>
        internal static ProjectSettings NewProjectDefaults(
            FileBasedProject project, string projectPath, string projectName, out List<long> allIds)
        {
            // Not a snapshot of the global settings: they still carry the previous
            // project's overlay (write ids, project termbase). Only the database
            // carries over - it is the installation's, not the job's.
            var termbasePath = SettingsService.Current?.TermbasePath ?? "";
            allIds = GetAllTermbaseIds(termbasePath);

            // Seed the MultiTerm "AI" opt-in from the Trados project settings
            // bundle. When this project was created from a project template that
            // had MultiTerm termbases ticked for AI, that choice is carried in the
            // bundle and inherited here — so CLI/template-driven workflows don't
            // need to re-tick every new project (issue #36). Empty otherwise.
            var inheritedAiMtIds = project != null
                ? ProjectBundleSettings.ReadEnabledMultiTermIds(project)
                : new List<long>();
            if (inheritedAiMtIds.Count > 0)
                DiagnosticLog.Log("ProjectBundle",
                    $"New project '{projectName}': inherited {inheritedAiMtIds.Count} AI-enabled MultiTerm termbase(s) from its template.");

            var ps = new ProjectSettings
            {
                ProjectPath = projectPath ?? "",
                ProjectName = projectName ?? "",
                ProjectId = ProjectIdOf(project) ?? "",
                TermbasePath = termbasePath,
                WriteTermbaseIds = new List<long>(),
                ProjectTermbaseId = -1,
                DisabledTermbaseIds = new List<long>(allIds),
                DisabledMultiTermIds = new List<long>(),
                DisabledAiTermbaseIds = new List<long>(allIds),
                EnabledAiMultiTermIds = inheritedAiMtIds,
                AiTermbaseIdsInitialized = true,
            };

            // Client profiles: a project made from a template carries the template's
            // Supervertaler set-up (bank, prompts, client, termbase choices) in its
            // settings bundle. Those are its settings from the start.
            if (!string.IsNullOrEmpty(projectPath))
                ProjectProfileStore.ApplyTo(projectPath, ps);
            return ps;
        }

        /// <summary>
        /// The project's stored settings, or the new-project defaults when it has
        /// none yet, for a caller that changes one field and saves (the bank, the
        /// images folder). Never a bare <c>new ProjectSettings()</c>: see
        /// <see cref="NewProjectDefaults"/>.
        ///
        /// <para>Null when a file exists but cannot be read - a caller must then
        /// save nothing, because defaults written over it would replace the
        /// project's real settings, which is the loss this exists to prevent.</para>
        /// </summary>
        internal static ProjectSettings LoadOrCreateProjectSettings(string projectPath, string projectName,
            [System.Runtime.CompilerServices.CallerMemberName] string via = "")
        {
            if (string.IsNullOrEmpty(projectPath)) return null;

            // The project gives the id a rename is recognised by and the template's
            // MultiTerm choices, so it is looked up here rather than threaded
            // through every caller.
            var project = ProjectAt(projectPath);
            if (string.IsNullOrEmpty(projectName))
            {
                try { projectName = project?.GetProjectInfo()?.Name; } catch { }
            }

            var ps = LoadOrAdoptProjectSettings(projectPath, projectName, project, via);
            if (ps != null) return ps;

            if (ProjectSettings.HasProjectSettings(projectPath))
            {
                DiagnosticLog.Log("Overlay", "settings for " + projectPath + " exist but could not be read; "
                    + via + " left them alone");
                return null;
            }

            ps = NewProjectDefaults(project, projectPath, projectName, out var allIds);
            DiagnosticLog.Log("Overlay", "no settings yet for " + (projectName ?? projectPath)
                + ": new-project defaults for " + via + " (database " + (ps.TermbasePath.Length > 0 ? ps.TermbasePath : "(none)")
                + ", " + allIds.Count + " termbase(s) off)");
            return ps;
        }

        /// <summary>
        /// The project's stored settings, or - when nothing is stored at its path -
        /// the settings of the same Studio project under the path it had before
        /// Studio renamed or moved it, moved to the new one
        /// (<see cref="ProjectSettings.AdoptRenamed"/>). Null when there are
        /// neither, or the file there cannot be read.
        ///
        /// <para>Every reader that runs when a project opens goes through this
        /// rather than ProjectSettings.Load, or whichever view part sees the new
        /// path first would find nothing and act on that - the bank would be
        /// matched afresh by name, the termbases reset.</para>
        /// </summary>
        internal static ProjectSettings LoadOrAdoptProjectSettings(string projectPath, string projectName,
            FileBasedProject project = null,
            [System.Runtime.CompilerServices.CallerMemberName] string via = "")
        {
            if (string.IsNullOrEmpty(projectPath)) return null;

            var ps = ProjectSettings.Load(projectPath);
            if (ps != null || ProjectSettings.HasProjectSettings(projectPath)) return ps;

            project = project ?? ProjectAt(projectPath);
            if (string.IsNullOrEmpty(projectName))
            {
                try { projectName = project?.GetProjectInfo()?.Name; } catch { }
            }
            return ProjectSettings.AdoptRenamed(ProjectIdOf(project), projectPath, projectName, via);
        }

        /// <summary>Studio's own id for the project, which renaming it does not change; null when unknown.</summary>
        internal static string ProjectIdOf(FileBasedProject project)
        {
            try
            {
                var id = project?.GetProjectInfo()?.Id;
                return id.HasValue && id.Value != Guid.Empty ? id.Value.ToString("D") : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The open or selected Studio project at <paramref name="projectPath"/>, or null.</summary>
        private static FileBasedProject ProjectAt(string projectPath)
        {
            var candidates = new List<FileBasedProject> { GetActiveDocumentProject() };
            try { candidates.Add(SdlTradosStudio.Application?.GetController<ProjectsController>()?.CurrentProject); }
            catch { }

            foreach (var p in candidates)
            {
                try
                {
                    if (p != null && string.Equals(p.FilePath, projectPath, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                catch { }
            }
            return null;
        }

        private static List<long> GetAllTermbaseIds(string termbasePath)
        {
            var dbPath = termbasePath;
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                var candidates = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Supervertaler_Data", "resources", "supervertaler.db"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Supervertaler", "resources", "supervertaler.db"),
                };
                dbPath = Array.Find(candidates, p => File.Exists(p));
            }

            if (string.IsNullOrEmpty(dbPath)) return new List<long>();

            try
            {
                using (var reader = new TermbaseReader(dbPath))
                {
                    if (!reader.Open()) return new List<long>();
                    return reader.GetTermbases().ConvertAll(tb => tb.Id);
                }
            }
            catch
            {
                return new List<long>();
            }
        }

        /// <summary>
        /// #135: the prompt is a per-project choice, like the bank. The overlay
        /// carries it when one was chosen; ApplyProjectOverlay applies that. A
        /// project with none recorded used to keep whatever the previous project
        /// left in the global setting - and SaveCurrentProjectSettings then wrote
        /// that into this project's overlay at the next switch, so one client's
        /// prompt became another's, recorded and permanent. Here a project with
        /// no prompt of its own gets the default, and the dropdown is refreshed.
        /// </summary>
        private void FollowProjectPrompt(ProjectSettings ps, string projectName)
        {
            try
            {
                if (_settings.AiSettings == null) return;
                foreach (var proofread in new[] { false, true })
                {
                    var wanted = ps?.GetBatchPrompt(proofread) ?? "";
                    var current = _settings.AiSettings.GetBatchPrompt(proofread);
                    if (string.Equals(current, wanted, StringComparison.Ordinal)) continue;
                    _settings.AiSettings.SetBatchPrompt(proofread, wanted);
                    DiagnosticLog.Log("Prompt", "project " + (projectName ?? "?") + ": " + (proofread ? "proofread" : "translate")
                        + " prompt '" + current + "' -> '" + (wanted.Length > 0 ? wanted : "(default)") + "'"
                        + (wanted.Length > 0 ? "" : " (none recorded for this project; the previous project's is not carried over)"));
                }
                AiAssistantViewPart.RefreshBatchPromptDropdown();
            }
            catch { }
        }

        /// <summary>
        /// Saves the current per-project settings to disk (if a project is active).
        /// Called on project switch and when the settings dialog is closed.
        /// </summary>
        private void SaveCurrentProjectSettings()
        {
            if (string.IsNullOrEmpty(_currentProjectPath)) return;

            try
            {
                var ps = _settings.ExtractProjectSettings(_currentProjectPath, _currentProjectName);
                ProjectSettings.Save(_currentProjectPath, ps);
            }
            catch
            {
                // Silently ignore save failures
            }
        }

        /// <summary>
        /// Returns the .sdlproj path of the currently active Trados project, or null.
        /// Used by the settings dialog to save project-specific settings on OK.
        /// </summary>
        public static string GetCurrentProjectPath()
        {
            var tracked = _currentInstance?._currentProjectPath;
            if (!string.IsNullOrEmpty(tracked))
                return tracked;
            // Fallback: resolve straight from the editor's ActiveDocument. This
            // view part only tracks the project once OnActiveDocumentChanged has
            // fired for it, but a document can be open (and a MultiTerm "AI" box
            // tickable in Settings) before that — e.g. Settings opened from the
            // AI Assistant panel. Without this fallback the per-project save in
            // ApplySettings was skipped, so the tick lived only in the global
            // settings and got clobbered by the empty per-project overlay on the
            // next Trados restart (issue #36).
            return GetActiveDocumentProject()?.FilePath;
        }

        /// <summary>
        /// Returns the name of the currently active Trados project, or null.
        /// </summary>
        public static string GetCurrentProjectName()
        {
            var tracked = _currentInstance?._currentProjectName;
            if (!string.IsNullOrEmpty(tracked))
                return tracked;
            return GetActiveDocumentProject()?.GetProjectInfo()?.Name;
        }

        /// <summary>
        /// Resolves the FileBasedProject backing the editor's ActiveDocument,
        /// or null when no document is open. Used as a fallback for the
        /// current-project getters so per-project settings still resolve before
        /// this view part has tracked the project (issue #36).
        /// </summary>
        private static FileBasedProject GetActiveDocumentProject()
        {
            try
            {
                var doc = Core.StudioEditor.Controller?.ActiveDocument;
                return doc?.Project as FileBasedProject;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Returns the active document's source-language display name (e.g.
        /// "English (United States)"), or null when no document is open.
        /// Used by the Settings dialog to warn when the user ticks Write or
        /// Project on a termbase whose language pair doesn't match the
        /// active project.
        /// </summary>
        public static string GetCurrentProjectSourceLanguage()
        {
            return _currentInstance?.GetDocumentSourceLanguage();
        }

        /// <summary>
        /// #127: the source language as a culture name ("nl-NL"), which is what picks
        /// a Vosk model. The display-name version above is for showing to people.
        /// </summary>
        internal static string VoiceSourceCultureName()
        {
            try
            {
                var lang = _currentInstance?._activeDocument?.ActiveFile?.SourceFile?.Language;
                return lang?.CultureInfo?.Name;
            }
            catch { return null; }
        }

        /// <summary>
        /// Returns the active document's target-language display name (e.g.
        /// "Chinese (Simplified)"), or null when no document is open. Used by the
        /// Add / Quick-Add term actions to decide whether a target selection may
        /// be auto-expanded to the whitespace token — it must not be for no-space
        /// scripts (Chinese, Korean, Japanese), or the whole segment is saved.
        /// </summary>
        public static string GetCurrentProjectTargetLanguage()
        {
            return _currentInstance?.GetDocumentTargetLanguage();
        }

        /// <summary>
        /// Best-effort snapshot of the active project / file / language pair / client
        /// for token-usage attribution, read at log time by <see cref="Core.UsageLogger"/>.
        /// Every field is optional; any failure yields nulls and never throws.
        /// </summary>
        public static Core.UsageContextSnapshot GetCurrentUsageContext()
        {
            // The Trados document model is thread-affine: reading it off the UI
            // thread can throw or fault natively (the batch-translation path fires
            // PromptCompleted on a background thread). So we only build a fresh
            // snapshot when we're on the UI thread, cache it, and hand the cached
            // copy back to off-thread callers. Worst case off-thread is slightly
            // stale/empty attribution — never a crash.
            var inst = _currentInstance;
            if (inst == null)
                return _cachedUsageContext ?? new Core.UsageContextSnapshot();

            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _uiThreadId)
                return _cachedUsageContext ?? new Core.UsageContextSnapshot();

            var snap = new Core.UsageContextSnapshot();
            try
            {
                var doc = inst._activeDocument;
                if (doc != null)
                {
                    snap.Project = Core.DocumentContextHelper.GetProjectName(doc);
                    snap.File = Core.DocumentContextHelper.GetDocumentName(doc);
                }
                snap.SrcLang = inst.GetDocumentSourceLanguage();
                snap.TgtLang = inst.GetDocumentTargetLanguage();

                var projPath = inst._currentProjectPath;
                if (!string.IsNullOrEmpty(projPath))
                {
                    snap.ProjectKey = Settings.ProjectSettings.GetProjectKey(projPath);
                    var ps = Settings.ProjectSettings.Load(projPath);
                    if (ps != null)
                    {
                        snap.Client = ps.Client;
                        if (string.IsNullOrEmpty(snap.Project)) snap.Project = ps.ProjectName;
                    }
                }
            }
            catch { /* best-effort attribution */ }

            _cachedUsageContext = snap;
            return snap;
        }

        private void OnActiveFilePropertiesChanged(object sender, EventArgs e)
        {
            // Fired when file/project properties change – reload MultiTerm
            // termbases in case the user toggled termbases in Project Settings.
            if (HasMultiTermConfigChanged())
            {
                LoadMultiTermTermbases();
                UpdateFromActiveSegment();
            }
        }

        // ─── Periodic MultiTerm config check ─────────────────────

        private System.Windows.Forms.Timer _multiTermConfigTimer;

        /// <summary>
        /// Starts a lightweight timer that checks every 2 seconds whether the
        /// set of enabled MultiTerm termbases in the Trados project has changed
        /// (e.g. user toggled the Enabled checkbox in Project Settings → Termbases).
        /// DetectTermbases() reads an in-memory object – no DB access, and one
        /// File.Exists per termbase. Measured 2026-10-16 outside Studio on the
        /// example project: 0.18 ms a tick (median; 0.5 ms worst of 500), so the
        /// poll is cheap. What was not cheap was its logging - see DetectTermbases.
        /// </summary>
        private void StartMultiTermConfigTimer()
        {
            if (_multiTermConfigTimer != null) return;
            _multiTermConfigTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _multiTermConfigTimer.Tick += OnMultiTermConfigTimerTick;
            _multiTermConfigTimer.Start();
        }

        private void StopMultiTermConfigTimer()
        {
            if (_multiTermConfigTimer == null) return;
            _multiTermConfigTimer.Stop();
            _multiTermConfigTimer.Dispose();
            _multiTermConfigTimer = null;
        }

        private int _multiTermLoadRetries;
        private const int MaxMultiTermLoadRetries = 5;

        private void OnMultiTermConfigTimerTick(object sender, EventArgs e)
        {
            if (_activeDocument == null) return;

            if (HasMultiTermConfigChanged())
            {
                // A termbase was attached / removed / toggled – reload, and give
                // any fresh load its full retry budget again.
                _multiTermLoadRetries = 0;
                LoadMultiTermTermbases();
                UpdateFromActiveSegment();
            }
            else if (_multiTermLoadRetries < MaxMultiTermLoadRetries && HasFailedTtbLoad())
            {
                // A just-attached .ttb (SQLite, no API fallback) can fail its first
                // direct read while Trados is still wiring it up. Retry a few times
                // so it self-heals within seconds instead of needing a manual
                // Enabled toggle. Bounded so a genuinely broken file doesn't loop.
                _multiTermLoadRetries++;
                DiagnosticLog.Log("MultiTerm",
                    $"OnMultiTermConfigTimerTick: retrying failed .ttb load " +
                    $"(attempt {_multiTermLoadRetries}/{MaxMultiTermLoadRetries}).");
                LoadMultiTermTermbases();
                UpdateFromActiveSegment();
            }
        }

        /// <summary>True if a .ttb termbase failed its direct load. .ttb has no
        /// API fallback (unlike .sdltb), so a failed one produces no hits until
        /// it's reloaded – worth a bounded retry.</summary>
        private bool HasFailedTtbLoad()
        {
            var infos = _multiTermInfos;
            if (infos == null) return false;
            foreach (var i in infos)
            {
                if (i.LoadMode == MultiTermLoadMode.Failed
                    && (i.FilePath ?? "").EndsWith(".ttb", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void OnActiveSegmentChanged(object sender, EventArgs e)
        {
            // Reload MultiTerm terms if any .sdltb file has been modified since last load
            // (e.g., user added terms via Trados's native MultiTerm interface)
            // or if the user toggled termbases in Trados Project Settings
            if (HasMultiTermFileChanged() || HasMultiTermConfigChanged())
                LoadMultiTermTermbases();

            UpdateFromActiveSegment();
            PushVoiceSegmentWords();   // #125
            VoiceForgetLastSelection();
        }

        /// <summary>
        /// #125: deletes whatever is selected in the target.
        ///
        /// <para>"select the duty cycle", "delete that" - the pair that makes voice
        /// selection worth having on its own, before any dictation is involved.</para>
        ///
        /// <para><b>The spacing problem.</b> Deleting "foo" from "a foo b" leaves
        /// "a  b", and from "a foo, b" leaves "a , b". Both want the space before the
        /// deleted words to go as well. The selection cannot be widened - there is no
        /// API for it - so where the selected text occurs exactly once, the space and
        /// the words are deleted together as one span, found by text.</para>
        ///
        /// <para>Where it occurs more than once that is not safe: FindTextInSegment
        /// takes the first match, which may not be the one selected, and deleting the
        /// wrong words is far worse than leaving a double space. There the live
        /// selection is deleted exactly as it stands and the spacing is left to the
        /// translator, who can see it.</para>
        /// </summary>
        internal static void VoiceDeleteSelection()
        {
            var inst = _currentInstance;
            var doc = inst?._activeDocument;
            var pair = doc?.ActiveSegmentPair;
            if (doc == null || pair == null) return;

            // #127: never delete from the source. Source editing is off by default but
            // can be switched on, and deleting source text damages the segment, its TM
            // match and the document's alignment - for what sounded like an ordinary
            // editing command. Everything worth doing to a source selection is
            // read-only, so refusing costs nothing.
            if (VoiceSelectionIsSourceOnly())
            {
                VoiceControl.VoiceControlManager.Instance?.Announce(
                    "that is source text - not deleting it");
                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                    "delete refused: the current selection was made in the source");
                return;
            }

            try
            {
                var sel = doc.Selection?.Target;
                if (sel == null || sel.IsEmpty)
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce("nothing selected");
                    Core.DiagnosticLog.WriteAlways("VoiceSelect", "delete: nothing was selected");
                    return;
                }

                var selected = sel.ToString() ?? "";
                var plain = SegmentTagHandler.GetEditorText(pair.Target);
                var start = (int)sel.From.CursorPosition;

                var widened = false;
                if (selected.Length > 0
                    && start > 0 && start + selected.Length <= plain.Length
                    && plain[start - 1] == ' '
                    && string.Equals(plain.Substring(start, selected.Length), selected,
                                     StringComparison.Ordinal))
                {
                    var withSpace = plain.Substring(start - 1, selected.Length + 1);
                    if (VoiceControl.PhraseMatcher.CountOccurrences(plain, withSpace) == 1)
                    {
                        var segNo = pair.Properties.Id.Id;
                        widened = doc.FindTextInSegment(segNo, withSpace, true, false);
                    }
                }

                doc.Selection.Target.Replace("", "Voice: delete");
                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                    "deleted \"" + selected + "\""
                    + (widened ? " and the space before it" : " (spacing left alone - the words repeat)"));
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.WriteAlways("VoiceSelect", "delete failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// #125: waits for the dictation tool's paste to land, then removes the stop
        /// marker it carried.
        ///
        /// <para>Polls rather than sleeps. The tool transcribes and pastes AFTER it
        /// stops listening, and how long that takes depends on how much was said and
        /// on the network - a fixed delay would fire early and do nothing, or late
        /// and still do nothing. Polling stops the moment the marker appears, and
        /// gives up quietly after a few seconds: a marker left in the text is
        /// visible and can be removed by hand, so the failure is obvious rather than
        /// silent.</para>
        ///
        /// <para>Whitespace before the marker goes with it, so "words ZZEND" does not
        /// become "words ". Punctuation is left alone deliberately - a full stop
        /// before the marker may well belong to the dictated sentence, and deleting
        /// the translator's punctuation to tidy our own artefact is the wrong
        /// trade.</para>
        /// </summary>
        internal static void VoiceAwaitAndRemoveMarker(string marker)
        {
            var inst = _currentInstance;
            var ctrl = _control?.Value;
            if (inst == null || ctrl == null || string.IsNullOrWhiteSpace(marker)) return;

            Action attempt = () =>
            {
                var ticks = 0;
                var timer = new System.Windows.Forms.Timer { Interval = 200 };
                timer.Tick += (s2, e2) =>
                {
                    ticks++;
                    bool done = false;
                    try { done = inst.TryRemoveMarkerOnce(marker); } catch { }

                    if (done || ticks >= 25)   // five seconds
                    {
                        timer.Stop();
                        timer.Dispose();
                        if (!done)
                            Core.DiagnosticLog.WriteAlways("Dictation",
                                "stop marker \"" + marker + "\" never appeared - nothing removed");
                    }
                };
                timer.Start();
            };

            if (ctrl.InvokeRequired) ctrl.BeginInvoke(attempt); else attempt();
        }

        /// <summary>One look for the marker. True when it was found and removed.</summary>
        private bool TryRemoveMarkerOnce(string marker)
        {
            var doc = _activeDocument;
            var pair = doc?.ActiveSegmentPair;
            if (doc == null || pair == null) return false;

            var plain = SegmentTagHandler.GetEditorText(pair.Target);
            var at = plain.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;

            // Take the whitespace immediately before it as well.
            var from = at;
            while (from > 0 && char.IsWhiteSpace(plain[from - 1])) from--;

            // And the sentence-final punctuation the dictation tool put there. It
            // punctuates the end of an utterance, and the utterance ended at the stop
            // phrase - so that full stop exists BECAUSE of our marker, not because
            // the translator dictated one. Measured: "the birthday. ZZEND".
            //
            // Except at the very end of the segment, where a closing full stop is
            // just as likely to be wanted. Mid-segment there is text after the
            // marker, and a stop in the middle of a sentence is ours to clean up;
            // with nothing after it, it may be the translator's and is left alone.
            var after = at + marker.Length;
            var midSentence = plain.Skip(after).Any(ch => !char.IsWhiteSpace(ch));
            if (midSentence && from > 0 && ".,;:!?".IndexOf(plain[from - 1]) >= 0)
            {
                from--;
                while (from > 0 && char.IsWhiteSpace(plain[from - 1])) from--;
            }

            var span = plain.Substring(from, (at - from) + marker.Length);

            var segNo = pair.Properties.Id.Id;
            if (!doc.FindTextInSegment(segNo, span, true, false))
            {
                Core.DiagnosticLog.WriteAlways("Dictation",
                    "marker \"" + marker + "\" is in the text but FindTextInSegment would not select it");
                return true;   // stop polling: looking again will not help
            }

            try { doc.Selection.Target.Replace("", "Voice: remove dictation marker"); }
            catch (Exception ex)
            {
                Core.DiagnosticLog.WriteAlways("Dictation", "removing the marker threw: " + ex.Message);
                return true;
            }

            Core.DiagnosticLog.WriteAlways("Dictation", "stop marker removed");
            return true;
        }

        /// <summary>
        /// #125: hands the voice recogniser the words of this segment's TARGET, so a
        /// slot command can name them. Vosk runs in grammar mode and can only hear
        /// what is in its vocabulary, so the words have to be there before they can
        /// be spoken - which is also what makes recognition of them fast and exact.
        ///
        /// <para>The target, not the source: selection acts on the target cell, and
        /// on an untranslated segment there is nothing to select yet. Cheap on every
        /// segment change - SetSegmentWords no-ops when the words have not changed,
        /// which in a repetitive document is most of the time.</para>
        /// </summary>
        /// <summary>
        /// #125: selects the spoken phrase in the active segment's target.
        ///
        /// <para>Almost nothing happens here, and that is the finding. Vosk runs on a
        /// grammar built from this segment's own words, so what comes back is already
        /// a literal run of them - "the duty cycle", "the cockpit", "display", all
        /// heard exactly. The design brief expected to need phonetic matching
        /// (Metaphone plus Levenshtein) because it assumed open-vocabulary
        /// recognition that would mishear "sealing ring" as "seal the ring".
        /// Constrained decoding removes that problem rather than solving it.</para>
        ///
        /// <para>The one adjustment is case. The recogniser returns lower case; the
        /// target has "Most preferably". So the phrase is located case-insensitively
        /// in the plain target and the segment's OWN spelling is what gets searched
        /// for, because FindTextInSegment matches text values.</para>
        /// </summary>
        /// <summary>
        /// #125: the last phrase selected, and where. Repeating a phrase steps to the
        /// next occurrence of it, so this is what "again" means.
        ///
        /// <para>Cleared whenever the active segment changes or voice stops. Without
        /// that, a stale offset from a previous segment would make the FIRST "select
        /// the" in a new one land on the second occurrence.</para>
        /// </summary>
        private static string _lastSelectPhrase;
        private static string _lastSelectSegment;
        private static int _lastSelectStart = -1;
        private static string _lastSelectText;

        internal static void VoiceForgetLastSelection()
        {
            _lastSelectPhrase = null;
            _lastSelectSegment = null;
            _lastSelectStart = -1;
            _lastSelectText = null;
        }

        /// <summary>
        /// Where the target selection currently starts, or -1 when that cannot be
        /// read. Plain-text offset: inline tags cost zero characters, measured -
        /// so whatever it is compared with must come from
        /// <see cref="SegmentTagHandler.GetEditorText"/>, never ToString(), which
        /// writes the tags out as markup (2026-10-16).
        /// </summary>
        /// <summary>
        /// #127: the SIDE matters. Reading Target after a source search compares the
        /// new source offset against a stale target one, so every source selection was
        /// refused - and, because the offset check gates it, the Shift+Left that trims
        /// the search padding never ran, leaving the trailing full stop selected.
        /// Measured 2026-09-12: three different source words all "stopped at 108",
        /// which was where the previous TARGET selection had been.
        /// </summary>
        private static int SelectionStart(Sdl.TranslationStudioAutomation.IntegrationApi.IStudioDocument doc,
                                          bool inSource)
        {
            try
            {
                var sel = doc.Selection;
                if (sel == null) return -1;
                var side = inSource
                    ? (Sdl.TranslationStudioAutomation.IntegrationApi.AbstractContentSelection)sel.Source
                    : sel.Target;
                return (int)(side?.From?.CursorPosition ?? -1);
            }
            catch { return -1; }
        }

        /// <summary>
        /// How many characters the current selection spans on that side, or -1 when it
        /// cannot be read. Used to check that trimming the search padding worked.
        /// </summary>
        private static int SelectionLength(Sdl.TranslationStudioAutomation.IntegrationApi.IStudioDocument doc,
                                           bool inSource)
        {
            try
            {
                var sel = doc.Selection;
                if (sel == null) return -1;
                var side = inSource
                    ? (Sdl.TranslationStudioAutomation.IntegrationApi.AbstractContentSelection)sel.Source
                    : sel.Target;
                if (side == null || side.IsEmpty) return -1;
                var from = (int)(side.From?.CursorPosition ?? -1);
                var upto = (int)(side.UpTo?.CursorPosition ?? -1);
                if (from < 0 || upto < 0) return -1;
                return Math.Abs(upto - from);
            }
            catch { return -1; }
        }

        /// <summary>Collapses whichever side was searched, not always the target.</summary>
        private static void CollapseSelection(Sdl.TranslationStudioAutomation.IntegrationApi.IStudioDocument doc,
                                              bool inSource)
        {
            try
            {
                if (inSource) doc.Selection.Source.Collapse(false);
                else doc.Selection.Target.Collapse(false);
            }
            catch { }
        }

        /// <summary>
        /// The shortest extension of <paramref name="text"/> with the characters that
        /// follow it in the segment whose first SUBSTRING hit is <paramref name="at"/>
        /// - or null when no extension disambiguates it.
        ///
        /// <para>This is what makes a word that is buried in an earlier word
        /// selectable at all. Studio's search takes the first substring hit and cannot
        /// be told to skip one, so the only lever left is the needle itself: "the"
        /// finds the letters inside "further", "the " does not.</para>
        ///
        /// <para>Null happens when the word is buried earlier AND sits at the very end
        /// of the segment, leaving nothing to extend into. Refusing is then correct:
        /// there is no string that selects it.</para>
        /// </summary>
        private static string DisambiguatingSuffix(string plain, string text, int at)
        {
            if (string.IsNullOrEmpty(plain) || string.IsNullOrEmpty(text)) return null;

            // Bounded because the payment is a Shift+Left per character, and a word
            // needing more than this is one the translator can name more precisely in
            // a single further utterance.
            var max = Math.Min(12, plain.Length - (at + text.Length));
            for (int k = 1; k <= max; k++)
            {
                var candidate = plain.Substring(at, text.Length + k);
                if (plain.IndexOf(candidate, StringComparison.OrdinalIgnoreCase) == at)
                    return candidate;
            }
            return null;
        }

        internal static void VoiceSelectPhrase(string heard)
        {
            VoiceSelectCore(heard, inSource: false);
        }

        /// <summary>
        /// #127: the same, in the SOURCE segment. Reached by "select source …", whose
        /// phrase has already been re-recognised against the source-language model -
        /// the command model cannot pronounce those words at all.
        /// </summary>
        internal static void VoiceSelectSourcePhrase(string heard)
        {
            VoiceSelectCore(heard, inSource: true);
        }

        /// <summary>
        /// #127: which side the last voice selection was made on.
        ///
        /// <para>Everything worth doing to a source selection is read-only - look a
        /// term up, run a concordance, add the pair to a termbase. Nothing writes. So
        /// "delete that" and the dictation hand-off refuse while a source selection is
        /// current: source editing is off by default but CAN be switched on, and
        /// deleting source text damages the segment, its TM match and the document's
        /// alignment, for what felt like an ordinary editing command.</para>
        /// </summary>
        /// <summary>
        /// Whether the ONLY thing selected right now is source text.
        ///
        /// <para>This asks the document rather than remembering. A remembered flag was
        /// tried first and was wrong within the hour: it recorded the last SUCCESSFUL
        /// selection, so a source selection made minutes earlier went on blocking
        /// dictation after a later target select had silently failed. The translator
        /// saw a refusal that made no sense, because by then they had asked for a
        /// target selection and believed they had one.</para>
        ///
        /// <para>An empty target selection with nothing in the source is NOT source-
        /// only: dictating at the caret with nothing selected is ordinary use and must
        /// not be blocked.</para>
        /// </summary>
        /// <summary>
        /// #127: makes the target the only selection, just before dictation starts.
        ///
        /// <para>Measured 2026-09-12: dictation overwrites a target selection when
        /// that is the ONLY selection, and does nothing when the source is also
        /// selected - which is the state left by the termbase workflow, "select source
        /// X" then "select Y". The external tool types into whatever Studio considers
        /// active, and with both cells selected that is evidently not the target.</para>
        ///
        /// <para>There is no focus or activate method on IStudioDocument - checked -
        /// and DocumentSelection.Current has a non-public setter, so it cannot be
        /// pointed at the target either. What is left is the selection itself:
        /// collapse the source, then re-assert the target selection by searching for
        /// it again, which is exactly the path that works when the source was never
        /// selected.</para>
        ///
        /// <para>Re-asserting only when the text occurs once. Studio's search takes
        /// the first hit, so on a repeated phrase a second search could land somewhere
        /// else and hand dictation the wrong words to overwrite - worse than the
        /// problem being solved.</para>
        /// </summary>
        internal static void VoicePrepareTargetForDictation()
        {
            try
            {
                var sel = _currentInstance?._activeDocument?.Selection;
                if (sel == null) return;

                // Nothing selected in the target: dictating at the caret is ordinary
                // use, and there is nothing to protect.
                if (sel.Target == null || sel.Target.IsEmpty) return;

                var hadSource = sel.Source != null && !sel.Source.IsEmpty;

                // The selected words are deleted here rather than left for the
                // dictation tool to overwrite.
                //
                // Measured 2026-09-12, in this order. With only the target selected,
                // the tool pasted and the stop marker came back. With the source ALSO
                // selected, nothing was pasted at all. Collapsing the source first
                // made it worse, not better - the marker stopped appearing entirely -
                // which fits Collapse leaving a caret in the SOURCE cell: focus moves
                // there, a target re-select only highlights, and the tool ends up
                // typing into a read-only cell.
                //
                // Influencing focus through selection state was guesswork. Deleting
                // the target selection is not: it necessarily leaves the caret in the
                // target, which is where the text has to go. It also reduces the job
                // to inserting at a caret, which is the case already known to work.
                //
                // The words vanish when "dictate" is said rather than when the
                // replacement arrives. That is a visible change and an honest one -
                // and "undo that" brings them back.
                var before = FocusedContentName();

                var doc = _currentInstance?._activeDocument;
                var pair = doc?.ActiveSegmentPair;
                if (doc == null || pair == null) return;

                // Capture the selected words BEFORE anything moves, so the selection
                // can be put back once focus is where it belongs.
                var plain = SegmentTagHandler.GetEditorText(pair.Target);
                var f = (int)(sel.Target.From?.CursorPosition ?? -1);
                var u = (int)(sel.Target.UpTo?.CursorPosition ?? -1);
                var selStart = Math.Min(f, u);
                var selLen = Math.Abs(u - f);
                string text = null;
                if (selStart >= 0 && selLen > 0 && selStart + selLen <= plain.Length)
                    text = plain.Substring(selStart, selLen);

                // THE fix, rather than another way round it. FindTextInSegment
                // highlights without moving the caret - the translator confirmed it by
                // pressing an arrow key after a target select and finding the cursor
                // still in the source - so focus stayed wherever the last SOURCE find
                // had put it, and the dictation tool pasted into a read-only cell.
                // Its text reached the clipboard and nothing else.
                //
                // SetActiveSegmentPair takes setFocusOnSegment, which is a focus call
                // rather than a side effect of one.
                try
                {
                    var puId = doc.GetParentParagraphUnit(pair)?.Properties?.ParagraphUnitId.Id ?? "";
                    var segId = pair.Properties?.Id.Id ?? "";
                    if (puId.Length > 0 && segId.Length > 0)
                        doc.SetActiveSegmentPair(puId, segId, true);
                }
                catch (Exception ex)
                {
                    Core.DiagnosticLog.WriteAlways("Dictation", "SetActiveSegmentPair failed: " + ex.Message);
                }

                // Now that focus is in the target, put the selection back so the tool
                // overwrites the words rather than inserting beside them. Only when
                // the text occurs once: Studio's search takes the first hit, and on a
                // repeated phrase this would hand dictation the wrong words.
                var restored = "no selection to restore";
                if (text != null)
                {
                    if (VoiceControl.PhraseMatcher.CountOccurrences(plain, text) == 1)
                    {
                        var ok = doc.FindTextInSegment(pair.Properties.Id.Id, text, true, false);
                        restored = ok ? "re-selected \"" + text + "\"" : "re-select FAILED";
                    }
                    else restored = "\"" + text + "\" occurs more than once - left to the caret";
                }

                // The dictation tool pastes through the CLIPBOARD into whatever has
                // keyboard focus. Measured 2026-09-12: the dictated text reached the
                // clipboard and never reached the segment, which means focus was not
                // in the target cell. Changing the document through the API does not
                // move keyboard focus - nothing in IStudioDocument does.
                //
                // EditorController.Activate(document) is the one lever the API offers.
                // Whether it reaches the target CELL rather than the editor in general
                // is what the logged focus tells us.
                try
                {
                    var ec = Core.StudioEditor.Controller;
                    if (ec != null) ec.Activate(_currentInstance._activeDocument);
                }
                catch (Exception ex)
                {
                    Core.DiagnosticLog.WriteAlways("Dictation", "Activate failed: " + ex.Message);
                }

                Core.DiagnosticLog.WriteAlways("Dictation",
                    "prepared the target: focus was " + before + ", now " + FocusedContentName()
                    + "; " + restored
                    + (hadSource ? "; a source selection was also present" : ""));
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.WriteAlways("Dictation", "preparing the target failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Which cell the editor thinks has focus - None, Source or Target. The one
        /// direct answer the API gives to the question that has cost the most guessing
        /// today.
        /// </summary>
        private static string FocusedContentName()
        {
            try { return (_currentInstance?._activeDocument?.FocusedDocumentContent)?.ToString() ?? "(unknown)"; }
            catch { return "(unreadable)"; }
        }

        /// <summary>
        /// Whether starting dictation now would type into the SOURCE cell. Asks the
        /// editor which cell has focus - the one direct answer the API gives - and
        /// falls back to the selection test only when it gives none.
        ///
        /// <para>The selection test alone was wrong in the ordinary case (2026-09-17):
        /// a "source select" leaves a highlight in the source that stays after the
        /// caret has moved back to the target, and every "dictate" after that was
        /// refused with "that is source text" while the caret sat, visibly, in the
        /// target. Four refusals in a row. The dictation tool types where focus is,
        /// so focus is the question.</para>
        /// </summary>
        internal static bool VoiceDictationWouldGoToSource()
        {
            try
            {
                var focus = FocusedContentName();
                if (string.Equals(focus, "Source", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(focus, "Target", StringComparison.OrdinalIgnoreCase)) return false;
                return VoiceSelectionIsSourceOnly();   // no answer from the editor: the old test
            }
            catch { return VoiceSelectionIsSourceOnly(); }
        }

        internal static bool VoiceSelectionIsSourceOnly()
        {
            try
            {
                var sel = _currentInstance?._activeDocument?.Selection;
                if (sel == null) return false;

                var target = sel.Target;
                var source = sel.Source;
                var targetEmpty = target == null || target.IsEmpty;
                var sourceActive = source != null && !source.IsEmpty;
                return targetEmpty && sourceActive;
            }
            catch { return false; }
        }

        private static void VoiceSelectCore(string heard, bool inSource)
        {
            try
            {
                var inst = _currentInstance;
                var doc = inst?._activeDocument;
                var pair = doc?.ActiveSegmentPair;
                if (doc == null || pair == null) return;

                var spoken = (heard ?? "").Trim();
                if (spoken.Length == 0) return;

                var side = inSource ? "source" : "target";
                var plain = SegmentTagHandler.GetEditorText(inSource ? pair.Source : pair.Target);
                var found = VoiceControl.PhraseMatcher.Find(plain, spoken);
                if (found == null)
                {
                    Core.DiagnosticLog.WriteAlways("VoiceSelect",
                        "no match for \"" + spoken + "\" in the " + side + ": " + plain);
                    // Say so. Silence here is indistinguishable from the voice
                    // control having died, and the translator's next move is to
                    // repeat themselves rather than to say something else.
                    // #126: when the real reason is that the model cannot hear the
                    // word, say that. "no 'add' in the target" was true - and useless,
                    // because nobody said "add": the recogniser matched the sound of
                    // "adsorbent" to the nearest word it knew, and the word it was
                    // asked for is one the model has never contained.
                    var modelDir = inSource
                        ? VoiceControl.VoiceRuntimeInstaller.SourceModelDir(VoiceSourceCultureName())
                        : VoiceControl.VoiceRuntimeInstaller.ModelDir;
                    var why = VoiceControl.VoiceVocabulary.ExplainMiss(
                        modelDir, spoken, VoiceWordsOf(plain),
                        inSource ? "the source voice model" : "the voice model");
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        why ?? "no \"" + spoken + "\" in the " + side,
                        why != null ? VoiceControl.VoiceActivityLog.Outcome.Refused
                                    : VoiceControl.VoiceActivityLog.Outcome.Missed);
                    // #128: a word the model cannot hear is exactly what the numbers
                    // are for. Open them, with the reason as the title.
                    if (why != null) VoiceShowNumbers(inSource, why);
                    return;
                }

                var segNo = pair.Properties.Id.Id;

                // The occurrence cycle is per segment AND per side: "select the" in
                // the target and "select source the" name different text, and must not
                // step each other along.
                var cycleKey = segNo + (inSource ? ":src" : "");

                // #125: saying the same phrase again steps to the next occurrence.
                // A phrase occurring more than once used to select the first and warn,
                // leaving the translator to name more words - which is fine when there
                // are more words to name and useless when the two occurrences read
                // identically. Repeating is the cheapest possible way to say "not that
                // one, the next one", and it needs no new command.
                var repeated = string.Equals(spoken, _lastSelectPhrase, StringComparison.OrdinalIgnoreCase)
                               && cycleKey == _lastSelectSegment;

                // #127: repeating when there is no other occurrence widens to the
                // whole hyphenated compound. "infrarood-emitters" splits on the
                // hyphen, so "infrarood" selects that half - and the other half,
                // "emitters", is an English loan the Dutch model does not know, so no
                // phrasing reaches the compound. Saying it again is the way in.
                // #127: rival WORDS that the same spoken part names equally well -
                // "periode" ends both "weergaveperiode" and "aftastperiode", and
                // neither compound can be said whole. Repeating steps between them,
                // the same gesture that steps between repeated text.
                // ONE cycle, not two. Repeated text and rival compounds used to have
                // separate ones that knew nothing of each other, so in a segment
                // holding "periode", "aftastperiode" and "weergaveperiode" the
                // standalone word won every time and the compounds could not be
                // reached at all. Saying a single word now walks every word it could
                // mean, in document order.
                var rivalNote = (string)null;
                if (spoken.IndexOf(' ') < 0)
                {
                    var cands = VoiceControl.PhraseMatcher.Candidates(plain, spoken);
                    if (cands.Count > 1)
                    {
                        var prev = repeated ? cands.FindIndex(c => c.Start == _lastSelectStart) : -1;
                        var pick = prev >= 0 ? (prev + 1) % cands.Count
                                             : Math.Max(0, cands.FindIndex(c => c.Start == found.Start));
                        found = cands[pick];
                        rivalNote = (pick + 1) + " of " + cands.Count + " - say again for the next";

                        Core.DiagnosticLog.WriteAlways("VoiceSelect",
                            "\"" + spoken + "\" could mean " + cands.Count + " words; taking "
                            + (pick + 1) + ", \"" + found.Text + "\"");
                    }
                }

                var spots0 = VoiceControl.PhraseMatcher.Occurrences(plain, found.Text);
                if (repeated && spots0.Count <= 1)
                {
                    var wider = VoiceControl.PhraseMatcher.Enclosing(plain, found.Start, found.Text.Length);
                    if (wider != null && !string.Equals(wider.Text, _lastSelectText, StringComparison.Ordinal))
                        found = wider;
                }

                var spots = VoiceControl.PhraseMatcher.Occurrences(plain, found.Text);
                var index = spots.IndexOf(found.Start);
                // The unified cycle above has already chosen, for a single word.
                if (rivalNote == null && spots.Count > 1 && index >= 0 && repeated)
                {
                    // Wraps, so a repeat never dead-ends on the last occurrence.
                    var next = spots.IndexOf(_lastSelectStart);
                    index = next < 0 ? 0 : (next + 1) % spots.Count;
                    found.Start = spots[index];
                }
                else if (index < 0)
                {
                    index = 0;
                }

                // Remembered even when the selection below fails, so that a repeat
                // after a refusal still advances rather than retrying the occurrence
                // that just refused.
                _lastSelectPhrase = spoken;
                _lastSelectSegment = cycleKey;
                _lastSelectStart = found.Start;
                _lastSelectText = found.Text;

                int landed, padded;
                var okN = SelectMatchInDocument(doc, segNo, plain, found, inSource, spoken, out landed, out padded);
                if (okN == null) return;   // refused, and already said why
                var ok = okN.Value;

                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                    "heard \"" + spoken + "\" -> selecting \"" + found.Text + "\" at " + found.Start
                    + (found.Exact ? "" : " (words were dropped; span widened)")
                    + (found.Occurrences > 1 ? " [" + found.Occurrences + " occurrences]" : "")
                    + " in segment " + segNo + ": " + (ok ? "selected" : "FindTextInSegment said no")
                    + " (landed " + landed
                    + (padded > 0 ? ", via +" + padded + " chars of padding" : "") + ")");

                // An ambiguous phrase says WHICH occurrence it took, not just that
                // there were several. "2 of 4" tells the translator both that the
                // repeat worked and where they are in the cycle; "4 matches" told them
                // neither, and gave no hint that saying it again would move.
                if (!ok)
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "could not select \"" + found.Text + "\"");
                }
                else
                {
                    // The row in the SuperVoice pane says what was selected, where,
                    // and - when it is one of several - which. Until now a successful
                    // selection wrote nothing here and the pane showed the command's
                    // settings description instead, so a selection of the WRONG word
                    // looked exactly like a selection of the right one.
                    //
                    // Rival WORDS take precedence over repeated text: the translator
                    // is choosing between candidates, not between copies.
                    var note = rivalNote != null ? rivalNote
                             : spots.Count > 1 ? (index + 1) + " of " + spots.Count + " - say again for the next"
                             : null;
                    // A match made through a compound PART - "select" landing on
                    // "selectiviteit" - is named as one. The part mechanism exists
                    // for "aftast" to reach "aftastperiode"; it also lets a word the
                    // model could not hear, mapped onto whatever part it sounded
                    // like, select something the translator never said. The row
                    // cannot tell the two apart, but it can show which it did.
                    var heardWords = spoken.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var viaPart = heardWords.FirstOrDefault(h => h.Length >= 3
                        && found.Text.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0
                        && !System.Text.RegularExpressions.Regex.IsMatch(found.Text,
                               @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(h) + @"(?![\p{L}])",
                               System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "selected \"" + found.Text + "\"" + (inSource ? " in the source" : "")
                        + (viaPart != null ? " (via the part \"" + viaPart + "\")" : found.Exact ? "" : " (some words dropped)")
                        + (note != null ? " - " + note : ""),
                        VoiceControl.VoiceActivityLog.Outcome.Done);
                    // #128: a selection made by saying the word, with the number
                    // popup open, is a selection all the same - the popup's job is
                    // done. Found within the hour: a white word said aloud was
                    // selected and the numbers stayed on screen.
                    if (Controls.NumberPopupForm.IsOpen) VoiceHideNumbers();
                }
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.Log("VoiceSelect", "select failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Moves Studio's selection to <paramref name="found"/> - the padding trick,
        /// the Shift+Left shrink, the two refusals. Lifted out of VoiceSelectCore
        /// (#128) so that selecting by NUMBER drives exactly the same mechanics as
        /// selecting by word rather than a second copy of them.
        ///
        /// <para>Returns true when selected at the right offset, false when Studio's
        /// search found nothing (the caller says so), and null when the selection
        /// landed somewhere else and was refused - already announced here.</para>
        /// </summary>
        private static bool? SelectMatchInDocument(Sdl.TranslationStudioAutomation.IntegrationApi.IStudioDocument doc, string segNo, string plain,
            VoiceControl.PhraseMatcher.Match found, bool inSource, string spoken,
            out int landed, out int padded)
        {
            landed = -1; padded = 0;
                // Studio selects by TEXT, not by offset, and its search is a plain
                // substring one: "the" lands inside "further" however carefully the
                // matcher resolved it to the standalone word further along. There is
                // no offset-based selection to fall back on.
                //
                // The search does NOT resume from the current selection - measured on
                // 2026-09-12, two consecutive searches for "the" both landed at 8,
                // inside "further" - so the hits cannot be walked.
                //
                // What works instead is to hand the substring search a string whose
                // FIRST hit is already the right one. The word plus the character
                // following it in the segment is usually enough: "the " skips the one
                // inside "further", because that one is followed by "r". The extra
                // characters are then shrunk off the selection with Shift+Left, which
                // is why only a SUFFIX will do - a prefix would need the anchor moved,
                // and only the moving end of a selection can be shrunk.
                var ok = doc.FindTextInSegment(segNo, found.Text, true, inSource);
                landed = ok ? SelectionStart(doc, inSource) : -1;
                padded = 0;

                if (ok && landed >= 0 && landed != found.Start)
                {
                    var pad = DisambiguatingSuffix(plain, found.Text, found.Start);
                    if (pad != null)
                    {
                        padded = pad.Length - found.Text.Length;
                        ok = doc.FindTextInSegment(segNo, pad, true, inSource);
                        landed = ok ? SelectionStart(doc, inSource) : -1;

                        // Shrink the padding back off. Only after the offset is
                        // confirmed: shrinking a selection that landed somewhere
                        // unexpected would leave a wrong selection one character
                        // shorter rather than no selection at all.
                        if (ok && landed == found.Start)
                        {
                            for (int i = 0; i < padded; i++)
                                System.Windows.Forms.SendKeys.SendWait("+{LEFT}");
                            // SendWait returns when the keys are queued to the editor,
                            // not when the editor has applied them. Read the length
                            // straight away and a shrink still in flight reads as no
                            // shrink at all. Poll briefly before concluding.
                            for (int wait = 0; wait < 10 && SelectionLength(doc, inSource) != found.Text.Length; wait++)
                            {
                                System.Windows.Forms.Application.DoEvents();
                                System.Threading.Thread.Sleep(30);
                            }

                            // Did it actually shrink? Keyboard selection in the SOURCE
                            // cell is not something to take on trust - the cell is
                            // read-only by default and may not accept it. An unshrunk
                            // selection carries the padding, which for a word at the
                            // end of a segment is the full stop - and that would go
                            // into the termbase with a quick-add.
                            var length = SelectionLength(doc, inSource);
                            if (length >= 0 && length != found.Text.Length)
                            {
                                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                                    "padding not trimmed: selected " + length + " chars, wanted "
                                    + found.Text.Length + " (Shift+Left did not shrink"
                                    + (inSource ? " the source cell)" : ")"));
                                CollapseSelection(doc, inSource);
                                VoiceControl.VoiceControlManager.Instance?.Announce(
                                    "could not select \"" + found.Text + "\" cleanly");
                                return null;
                            }
                        }
                    }
                }

                // Still in the wrong place. A selection somewhere the translator did
                // not name is worse than none, because "delete that" would act on it.
                if (ok && landed >= 0 && landed != found.Start)
                {
                    CollapseSelection(doc, inSource);
                    Core.DiagnosticLog.WriteAlways("VoiceSelect",
                        "heard \"" + spoken + "\" -> wanted \"" + found.Text + "\" at " + found.Start
                        + " but Studio's search stopped at " + landed
                        + " (padding " + (padded > 0 ? "+" + padded + " chars did not help" : "found none")
                        + ") - refused");
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "\"" + found.Text + "\" is inside another word - say more words");
                    return null;
                }
            return ok;
        }

        /// <summary>
        /// #128: selects a span chosen by NUMBER from the popup. The span's text is
        /// the segment text between the first and last chosen word, so a range keeps
        /// what lies between; Studio's search is then driven exactly as for a spoken
        /// phrase, padding and all.
        /// </summary>
        internal static void VoiceSelectByNumber(bool inSource, int from, int to)
        {
            try
            {
                var inst = _currentInstance;
                var doc = inst?._activeDocument;
                var pair = doc?.ActiveSegmentPair;
                if (doc == null || pair == null) return;
                var plain = SegmentTagHandler.GetEditorText(inSource ? pair.Source : pair.Target);
                var span = Controls.NumberPopupForm.Span(from, to, plain);
                if (span == null)
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "no word " + (from == to ? from.ToString() : from + " to " + to)
                        + " - the popup numbers " + Controls.NumberPopupForm.WordCount);
                    return;
                }
                var segNo = pair.Properties.Id.Id;
                var found = new VoiceControl.PhraseMatcher.Match { Text = span.Text, Start = span.Start, Exact = true };

                // The popup closes BEFORE the selection is driven, not after. A word
                // that occurs six times in the segment needs a long padded search
                // and a Shift+Left shrink to follow - and with the popup still on
                // screen the shrink never took (segment 101, 2026-09-17: "selected
                // 21 chars, wanted 10", twice). A top-level window in front, even
                // one that does not activate, is not where those keys should go.
                VoiceHideNumbers();

                int landed, padded;
                var okN = SelectMatchInDocument(doc, segNo, plain, found, inSource,
                                                "#" + (from == to ? from.ToString() : from + "-" + to),
                                                out landed, out padded);
                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                    "by number " + from + (to != from ? "-" + to : "") + " -> \"" + span.Text + "\" at " + span.Start
                    + (inSource ? " in the source" : "") + ": "
                    + (okN == true ? "selected" : okN == false ? "FindTextInSegment said no" : "refused")
                    + " (landed " + landed + (padded > 0 ? ", via +" + padded + " chars of padding" : "") + ")");
                if (okN == null) return;
                if (okN.Value)
                {
                    _lastSelectPhrase = null;   // a number is not a phrase to repeat
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "selected \"" + span.Text + "\"" + (inSource ? " in the source" : "") + " (by number)",
                        VoiceControl.VoiceActivityLog.Outcome.Done);
                    VoiceHideNumbers();
                }
                else
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce("could not select \"" + span.Text + "\"");
                }
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.Log("VoiceSelect", "select by number failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// #128: numbers the words of one side of the active segment in a popup and
        /// puts the number words into the recogniser's grammar for as long as it is
        /// open. <paramref name="reason"/> is the failure that opened it, or null
        /// for the explicit command.
        /// </summary>
        internal static void VoiceShowNumbers(bool inSource, string reason)
        {
            try
            {
                // An automatic open (reason != null) must not interrupt anything.
                // Free dictation with commands live produces stray "select"s, and
                // before today those cost a stray selection; a popup that pops up
                // over a screencast is worse. The explicit command is gated by the
                // executor already; this gates the automatic one the same way, and
                // on dictation mode besides.
                if (reason != null
                    && (VoiceControl.DictationMode.Active || !VoiceControl.VoiceCommandExecutor.IsStudioForeground()))
                {
                    Core.DiagnosticLog.WriteAlways("VoiceSelect", "numbers not opened automatically: "
                        + (VoiceControl.DictationMode.Active ? "dictating" : "Studio is not the active window"));
                    return;
                }

                var inst = _currentInstance;
                var pair = inst?._activeDocument?.ActiveSegmentPair;
                if (pair == null)
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce("open a segment first");
                    return;
                }
                // The tags come along so the popup can show where they are - as
                // markers, not as numbered words.
                var tags = new List<SegmentTagHandler.TagMark>();
                var plain = SegmentTagHandler.GetEditorText(inSource ? pair.Source : pair.Target, tags);
                var words = NumberedWordsOf(plain);
                if (words.Count == 0)
                {
                    VoiceControl.VoiceControlManager.Instance?.Announce(
                        "nothing to number" + (inSource ? " in the source" : ""));
                    return;
                }

                // Mark what the model cannot hear: those are the words the numbers
                // exist for. Hyphenated compounds are one chip, checked by their parts.
                var modelDir = inSource
                    ? VoiceControl.VoiceRuntimeInstaller.SourceModelDir(VoiceSourceCultureName())
                    : VoiceControl.VoiceRuntimeInstaller.ModelDir;
                var parts = words.SelectMany(w => w.Text.Split(new[] { '-', '\u2010', '\u2011', '\u2013' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
                var unheard = new HashSet<string>(VoiceControl.VoiceVocabulary.Unhearable(modelDir, parts), StringComparer.OrdinalIgnoreCase);
                foreach (var w in words)
                    w.Unhearable = w.Text.Split(new[] { '-', '\u2010', '\u2011', '\u2013' }, StringSplitOptions.RemoveEmptyEntries)
                                          .Any(p => unheard.Contains(p));

                var title = reason == null
                    ? (inSource ? "Source words - say a number" : "Target words - say a number")
                    : reason.Split(new[] { " - " }, 2, StringSplitOptions.None)[0] + " - say its number";
                Controls.NumberPopupForm.ShowFor(inSource, title, words, plain, tags);
                VoiceControl.VoiceControlManager.Instance?.SetNumberPopup(words.Count);
                Core.DiagnosticLog.WriteAlways("VoiceSelect",
                    "numbers shown: " + words.Count + (inSource ? " source" : " target") + " words, "
                    + words.Count(w => w.Unhearable) + " unhearable");
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.Log("VoiceSelect", "show numbers failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Escape closes the number popup. The popup never has keyboard focus - it
        /// must not, or the selection it exists for would break - so the key
        /// reaches it through the application message filter, the same route the
        /// TermLens popup uses. True when there was one to close.
        /// </summary>
        private static bool TryCloseNumberPopup()
        {
            if (!Controls.NumberPopupForm.IsOpen) return false;
            VoiceHideNumbers();
            return true;
        }

        /// <summary>Closes the number popup and takes the number words back out of the grammar.</summary>
        internal static void VoiceHideNumbers()
        {
            try
            {
                Controls.NumberPopupForm.CloseIt();
                VoiceControl.VoiceControlManager.Instance?.ClearNumberPopup();
            }
            catch { }
        }

        /// <summary>
        /// Every token of the segment with its offset, for numbering. Unlike
        /// <see cref="VoiceWordsOf"/> this keeps a hyphenated compound as ONE unit -
        /// "night-vision" gets one number - and keeps numbers and measurements,
        /// because a range may need to run across them.
        /// </summary>
        private static List<Controls.NumberPopupForm.Word> NumberedWordsOf(string plain)
        {
            var list = new List<Controls.NumberPopupForm.Word>();
            if (string.IsNullOrEmpty(plain)) return list;
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(plain, @"[\p{L}\p{N}]+(?:[-\u2010\u2011\u2013][\p{L}\p{N}]+)*"))
                list.Add(new Controls.NumberPopupForm.Word { Text = m.Value, Start = m.Index });
            return list;
        }

        /// <summary>
        /// #125: the same push, callable when voice STARTS. Without it the grammar
        /// holds no segment words until the translator moves to another segment,
        /// which looks exactly like the feature not working.
        /// </summary>
        internal static void PushVoiceSegmentWordsNow()
        {
            try { _currentInstance?.PushVoiceSegmentWords(); } catch { }
        }

        /// <summary>
        /// The words of a segment that are worth putting in a recogniser's grammar.
        /// Vosk's vocabulary is words, not punctuation or figures: a token with a digit
        /// in it is a reference numeral or a measurement, and nobody selects one by
        /// saying it.
        /// </summary>
        private static List<string> VoiceWordsOf(string segmentText)
        {
            return (segmentText ?? "")
                // Hyphens and slashes SPLIT. A compound is spoken as its parts -
                // "night-vision device" is said "night vision device" - and the
                // recogniser has no way to return a hyphen. Before this, the
                // all-letters test below rejected "night-vision" whole, so neither
                // half reached the vocabulary and the phrase could not be heard at
                // all, with no clue as to why.
                .Split(new[] { ' ', '\t', '\r', '\n', ' ', '-', '‑', '–', '/' },
                       StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim('.', ',', ';', ':', '(', ')', '"', '\'', '!', '?'))
                .Where(w => w.Length > 1 && w.All(char.IsLetter))
                .ToList();
        }

        /// <summary>
        /// #127: the halves of a long word, offered to the recogniser so a compound
        /// can be heard even though the compound itself is unknown to it.
        ///
        /// <para><b>Why.</b> Dutch and German build words on demand, so no fixed
        /// lexicon can hold them. Measured against the small Dutch model on
        /// 2026-09-12: "beschermingsperiode", "nachtzichttoestel" and
        /// "werkingsvolgorde" were all dropped from the grammar - while
        /// "beschermings", "periode", "nacht", "zicht", "toestel", "werking" and
        /// "volgorde" were every one of them accepted. In patent Dutch the compound is
        /// exactly the word a translator wants to select, so this is not an edge
        /// case.</para>
        ///
        /// <para><b>Why every split rather than a clever one.</b> Finding the real
        /// boundary needs a morphology the plugin has no business carrying. It does not
        /// need one: Vosk silently drops the parts that are not words, so offering
        /// every split and letting the lexicon decide is both simpler and more accurate
        /// than guessing. The parts are 4 characters or more, which keeps the short
        /// fragments that would compete with real speech out of the grammar.</para>
        ///
        /// <para><b>Source only.</b> These parts are fragments, and the target grammar
        /// is shared with the command phrases - anything added there competes for every
        /// sound in every segment, which is the collision problem that cost an
        /// afternoon. The source grammar carries no commands, so fragments there can
        /// only compete with source words.</para>
        /// </summary>
        /// <summary>
        /// 8 rather than 10, so an ordinary long word contributes its own beginnings:
        /// "valideert" is 9 and offered none, which left the recogniser reaching for a
        /// fragment of a different word entirely.
        /// </summary>
        private const int CompoundMinLength = 8;
        private const int CompoundMinPart = 4;

        /// <summary>
        /// A word's END is only offered when it is long enough to identify a word.
        /// Shorter endings are inflections - "eert" is the tail of "genereert",
        /// "valideert" AND "distribueert" - and offering one lets the recogniser
        /// return something that names three words at once and therefore none.
        /// Matches PhraseMatcher's own suffix minimum; change either and change both.
        /// </summary>
        private const int CompoundMinEnd = 6;

        internal static List<string> CompoundParts(IEnumerable<string> words)
        {
            var parts = new List<string>();
            foreach (var w in words ?? Enumerable.Empty<string>())
            {
                if (w == null || w.Length < CompoundMinLength) continue;
                for (int k = CompoundMinPart; k <= w.Length - CompoundMinPart; k++)
                {
                    parts.Add(w.Substring(0, k));
                    if (w.Length - k >= CompoundMinEnd) parts.Add(w.Substring(k));
                }
            }
            return parts.Distinct().ToList();
        }

        private void PushVoiceSegmentWords()
        {
            try
            {
                var mgr = VoiceControl.VoiceControlManager.Instance;
                if (mgr == null || !mgr.IsRunning) return;

                var pair = _activeDocument?.ActiveSegmentPair;

                // #128: the numbers belong to the segment they were made for.
                if (Controls.NumberPopupForm.IsOpen) VoiceHideNumbers();
                mgr.SetSegmentWords(VoiceWordsOf(SegmentTagHandler.GetEditorText(pair?.Target)));
                var sourceWords = VoiceWordsOf(SegmentTagHandler.GetEditorText(pair?.Source));
                // #127: the source's words go to a different grammar, used only by the
                // source-language model. They must NOT join the command grammar - the
                // command model cannot pronounce them, and Vosk drops them silently.
                mgr.SetSourceWords(sourceWords.Concat(CompoundParts(sourceWords)).Distinct().ToList(),
                                   sourceWords);   // #126: whole words apart from the parts
            }
            catch { /* never break segment navigation over a voice feature */ }
        }

        // --- Editor-selection → TermLens highlight ---------------------------

        private void SubscribeSourceSelection(IStudioDocument doc)
        {
            try
            {
                var docSel = doc?.Selection;
                var src = docSel?.Source;
                if (src != null)
                {
                    src.Changed += OnSourceSelectionChanged;
                    _subscribedSourceSelection = src;
                }
                var tgt = docSel?.Target;
                if (tgt != null)
                {
                    tgt.Changed += OnSourceSelectionChanged;
                    _subscribedTargetSelection = tgt;
                }
            }
            catch
            {
                // Selection tracking is a nicety – never let it break wiring.
                _subscribedSourceSelection = null;
                _subscribedTargetSelection = null;
            }
        }

        private void UnsubscribeSourceSelection()
        {
            var src = _subscribedSourceSelection;
            var tgt = _subscribedTargetSelection;
            _subscribedSourceSelection = null;
            _subscribedTargetSelection = null;
            if (src != null)
                try { src.Changed -= OnSourceSelectionChanged; } catch { }
            if (tgt != null)
                try { tgt.Changed -= OnSourceSelectionChanged; } catch { }
            if (src == null && tgt == null) return;
            // The outgoing document's highlight would otherwise linger until
            // the next segment render.
            try { SafeInvoke(() => { if (_control.IsValueCreated) _control.Value.ClearEditorSelectionHighlight(); }); } catch { }
        }

        private void OnSourceSelectionChanged(object sender, EventArgs e)
        {
            // Fires once per caret step while the user drags – debounce on the
            // UI thread rather than re-render the panel dozens of times.
            SafeInvoke(RestartSelectionHighlightTimer);
        }

        private void RestartSelectionHighlightTimer()
        {
            if (_selectionHighlightTimer == null)
            {
                _selectionHighlightTimer = new System.Windows.Forms.Timer { Interval = 120 };
                _selectionHighlightTimer.Tick += OnSelectionHighlightTimerTick;
            }
            _selectionHighlightTimer.Stop();
            _selectionHighlightTimer.Start();
        }

        private void OnSelectionHighlightTimerTick(object sender, EventArgs e)
        {
            _selectionHighlightTimer.Stop();
            try
            {
                if (!_control.IsValueCreated) return;

                // Current is whichever side the user last selected in, so a
                // stale selection on the other side never drives the panel.
                var cur = _activeDocument?.Selection?.Current;
                if (cur == null || !cur.IsValid || cur.IsEmpty)
                {
                    _control.Value.ClearEditorSelectionHighlight();
                    return;
                }

                if (cur is TargetSelection)
                {
                    // Reverse lookup: light up the chips whose translation the
                    // target selection covers. No alignment data exists for the
                    // rest of the words, so chips are all that can light up.
                    _control.Value.HighlightTargetSelection(cur.ToString());
                    return;
                }

                string text = cur.ToString();
                int offset = 0;
                try
                {
                    long f = cur.From != null ? cur.From.CursorPosition : 0;
                    long u = cur.UpTo != null ? cur.UpTo.CursorPosition : f;
                    offset = (int)Math.Max(0, Math.Min(Math.Min(f, u), int.MaxValue));
                }
                catch { /* occurrence hint only – zero is a fine fallback */ }
                _control.Value.HighlightEditorSelection(text, offset);
            }
            catch
            {
                // Reading the selection during document transitions can throw;
                // skipping one highlight update is harmless.
            }
        }

        /// <summary>
        /// Checks whether any loaded .sdltb file has been modified since we last read it.
        /// Uses File.GetLastWriteTimeUtc() which is a fast stat call.
        /// </summary>
        private bool HasMultiTermFileChanged()
        {
            if (_multiTermFileTimestamps == null || _multiTermFileTimestamps.Count == 0)
                return false;

            foreach (var kvp in _multiTermFileTimestamps)
            {
                try
                {
                    if (!File.Exists(kvp.Key)) continue;
                    var currentMtime = File.GetLastWriteTimeUtc(kvp.Key);
                    if (currentMtime > kvp.Value)
                        return true;
                }
                catch { /* ignore errors checking file times */ }
            }
            return false;
        }

        /// <summary>
        /// Checks whether the set of enabled MultiTerm termbases in the Trados project
        /// settings has changed since we last loaded (e.g., user toggled the Enabled
        /// checkbox in Project Settings → Termbases). Lightweight – reads only the
        /// project config, no database access.
        /// </summary>
        private bool HasMultiTermConfigChanged()
        {
            try
            {
                var currentNotRead = new List<MultiTermTermbaseConfig>();
                var current = MultiTermProjectDetector.DetectTermbases(_activeDocument, currentNotRead);
                var loaded = _multiTermConfigs;

                // A termbase that became readable or unreadable (the user changed
                // Studio's language mapping) is a change even at the same count.
                if (currentNotRead.Count != (_multiTermNotRead?.Count ?? 0)) return true;

                // Both null/empty → no change
                var currentCount = current?.Count ?? 0;
                var loadedCount = loaded?.Count ?? 0;
                if (currentCount == 0 && loadedCount == 0) return false;

                // Different count → changed
                if (currentCount != loadedCount) return true;

                // Same count – compare file paths (order-sensitive)
                for (int i = 0; i < currentCount; i++)
                {
                    if (!string.Equals(current[i].FilePath, loaded[i].FilePath, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (!string.Equals(current[i].SourceIndexName, loaded[i].SourceIndexName, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(current[i].TargetIndexName, loaded[i].TargetIndexName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateFromActiveSegment()
        {
            if (_activeDocument?.ActiveSegmentPair == null)
            {
                SafeInvoke(() => _control.Value.Clear());
                return;
            }

            try
            {
                var sourceSegment = _activeDocument.ActiveSegmentPair.Source;
                var sourceText = GetPlainText(sourceSegment);

                // If we have fallback providers (API-based), search them for this segment
                // and merge results into the index before updating the display
                if (_fallbackProviders != null && _fallbackProviders.Count > 0
                    && !string.IsNullOrWhiteSpace(sourceText))
                {
                    try
                    {
                        foreach (var fb in _fallbackProviders)
                        {
                            var results = fb.SearchSegment(sourceText);
                            if (results.Count > 0)
                            {
                                // Temporarily merge these results for this segment
                                SafeInvoke(() => _control.Value.MergeMultiTermEntries(results, null));
                            }
                        }
                    }
                    catch
                    {
                        // Swallow – fallback search should never crash the plugin
                    }
                }

                QueueRender();
            }
            catch (Exception)
            {
                // Silently handle – segment may not be available during transitions
            }
        }

        // #95: 1 while a render is posted and not yet run. Calls arriving in that
        // window are folded into the pending one - a caller that loops (the range
        // delete did, per row) costs one render, not one per iteration, and the
        // panel's layout is never re-entered from a queue of stale requests.
        private int _renderQueued;

        /// <summary>
        /// Renders the active segment into the panel, once, on the UI thread. The
        /// render reads the active segment when it runs, so the latest state wins
        /// however many requests were folded into it. Synchronous when the control
        /// has no window handle yet (BeginInvoke needs one).
        /// </summary>
        private void QueueRender()
        {
            var ctrl = _control.Value;
            if (!ctrl.IsHandleCreated || ctrl.IsDisposed)
            {
                RenderActiveSegment();
                return;
            }
            if (System.Threading.Interlocked.Exchange(ref _renderQueued, 1) != 0) return;
            try
            {
                ctrl.BeginInvoke((Action)(() =>
                {
                    System.Threading.Interlocked.Exchange(ref _renderQueued, 0);
                    RenderActiveSegment();
                }));
            }
            catch
            {
                // Handle went away between the check and the post; the next
                // segment change renders again. Do not leave the flag set.
                System.Threading.Interlocked.Exchange(ref _renderQueued, 0);
            }
        }

        private void RenderActiveSegment()
        {
            try
            {
                var pair = _activeDocument?.ActiveSegmentPair;
                var text = pair != null ? GetPlainText(pair.Source) : "";
                _control.Value.UpdateSegment(text);
                RenderActiveComments();   // 211
                // Keep the dockable TermPicker pane in step with the panel.
                // No-op unless the user has actually opened that pane.
                try { TermPickerViewPart.RefreshIfOpen(); } catch { }
            }
            catch
            {
                // Segment may not be available during transitions.
            }
        }

        /// <summary>
        /// Extracts only the human-readable text from a Trados segment,
        /// skipping inline tag metadata (URLs, tag attributes, etc.).
        /// Falls back to ToString() if the bilingual API iteration fails.
        /// </summary>
        internal static string GetPlainText(ISegment segment)
        {
            if (segment == null) return "";
            try
            {
                var sb = new StringBuilder();
                foreach (var item in segment.AllSubItems)
                {
                    if (item is IText textItem)
                        sb.Append(textItem.Properties.Text);
                }
                var result = sb.ToString();
                // If we got text, use it; otherwise fall back to ToString()
                return !string.IsNullOrEmpty(result) ? result : segment.ToString() ?? "";
            }
            catch
            {
                return segment.ToString() ?? "";
            }
        }

        private void SafeInvoke(Action action)
        {
            var ctrl = _control.Value;
            if (ctrl.InvokeRequired)
                ctrl.BeginInvoke(action);
            else
                action();
        }

        private void OnTermInsertRequested(object sender, TermInsertEventArgs e)
        {
            if (_activeDocument == null || string.IsNullOrEmpty(e.TargetTerm))
                return;

            try
            {
                _activeDocument.Selection.Target.Replace(Core.SegmentTagHandler.NormaliseLineBreaks(e.TargetTerm), "TermLens");
            }
            catch (Exception)
            {
                // Silently handle – editor may not allow insertion at this moment
            }
        }

        private void OnTermEditRequested(object sender, TermEditEventArgs e)
        {
            if (e.Entry == null || e.Entry.IsMultiTerm) return;

            SafeInvoke(() =>
            {
                var dbPath = _settings.TermbasePath;
                if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath)) return;

                // Multi-entry mode: look up termbase info for ALL entries
                var allEntries = e.AllEntries;
                if (allEntries != null && allEntries.Count > 1)
                {
                    var entryTermbases = new List<KeyValuePair<TermEntry, TermbaseInfo>>();
                    using (var reader = new TermbaseReader(dbPath))
                    {
                        if (reader.Open())
                        {
                            foreach (var entry in allEntries)
                            {
                                var tb = reader.GetTermbaseById(entry.TermbaseId);
                                if (tb != null)
                                    entryTermbases.Add(new KeyValuePair<TermEntry, TermbaseInfo>(entry, tb));
                            }
                        }
                    }

                    if (entryTermbases.Count == 0) return;

                    using (var dlg = new TermEntryEditorDialog(entryTermbases, dbPath, GetDocumentSourceLanguage()))
                    {
                        var parent = _control.Value.FindForm();
                        var result = parent != null ? dlg.ShowDialog(parent) : dlg.ShowDialog();
                        ApplyEditorOutcome(dlg, result);
                    }
                    return;
                }

                // Single-entry mode (fallback)
                TermbaseInfo termbase = null;
                using (var reader = new TermbaseReader(dbPath))
                {
                    if (reader.Open())
                        termbase = reader.GetTermbaseById(e.Entry.TermbaseId);
                }

                using (var dlg = new TermEntryEditorDialog(e.Entry, dbPath, termbase, GetDocumentSourceLanguage()))
                {
                    var parent = _control.Value.FindForm();
                    var result = parent != null ? dlg.ShowDialog(parent) : dlg.ShowDialog();
                    ApplyEditorOutcome(dlg, result);
                }
            });
        }

        /// <summary>
        /// Brings TermLens up to date with what an edit-mode Term Entry Editor
        /// wrote: the deleted entry out, the saved ones refreshed. Incremental in
        /// both cases. Looked at whatever the dialog result, because a
        /// multi-entry Save can write some entries and then fail on another,
        /// leaving the dialog open to be cancelled.
        /// </summary>
        internal static void ApplyEditorOutcome(TermEntryEditorDialog dlg, DialogResult result)
        {
            if (dlg == null) return;
            if (result == DialogResult.Abort)
                NotifyTermDeleted(dlg.TermId);
            NotifyTermsEdited(dlg.SavedTermIds);
        }

        /// <summary>
        /// Deletes a term through the same path (and confirmation) as the
        /// TermLens chip's right-click menu. Used by the TermPicker surfaces,
        /// which have no chip to raise the event from.
        /// </summary>
        public static void HandleDeleteTerm(TermEntry entry)
        {
            var instance = _currentInstance;
            if (instance == null || entry == null) return;
            instance.OnTermDeleteRequested(null, new TermEditEventArgs { Entry = entry });
        }

        /// <summary>
        /// Toggles a term's non-translatable flag through the same path as the
        /// TermLens chip's right-click menu. Used by the TermPicker surfaces.
        /// </summary>
        public static void HandleToggleNonTranslatable(TermEntry entry)
        {
            var instance = _currentInstance;
            if (instance == null || entry == null) return;
            instance.OnTermNonTranslatableToggled(null, new TermEditEventArgs { Entry = entry });
        }

        private void OnTermDeleteRequested(object sender, TermEditEventArgs e)
        {
            if (e.Entry == null || e.Entry.IsMultiTerm) return;

            SafeInvoke(() =>
            {
                var confirmResult = MessageBox.Show(
                    $"Delete the term \u201c{e.Entry.SourceTerm} \u2192 {e.Entry.TargetTerm}\u201d?\n\n" +
                    "This cannot be undone.",
                    "TermLens \u2013 Delete Term",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (confirmResult != DialogResult.Yes) return;

                try
                {
                    bool deleted = TermbaseReader.DeleteTerm(
                        _settings.TermbasePath,
                        e.Entry.Id);

                    if (deleted)
                        NotifyTermDeleted(e.Entry.Id);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"Failed to delete term: {ex.Message}\n\n" +
                        "The database may be locked by another application.",
                        "TermLens \u2013 Delete Term",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        }

        private void OnTermNonTranslatableToggled(object sender, TermEditEventArgs e)
        {
            if (e.Entry == null || e.Entry.IsMultiTerm) return;

            SafeInvoke(() =>
            {
                bool newState = !e.Entry.IsNonTranslatable;

                try
                {
                    bool updated = TermbaseReader.SetNonTranslatable(
                        _settings.TermbasePath, e.Entry.Id, newState, e.Entry.SourceTerm);

                    if (updated)
                    {
                        // Incremental update: remove old entry, add updated one
                        _control.Value.RemoveTermFromIndex(e.Entry.Id);
                        var updatedEntry = new TermEntry
                        {
                            Id = e.Entry.Id,
                            SourceTerm = e.Entry.SourceTerm,
                            TargetTerm = newState ? e.Entry.SourceTerm : e.Entry.TargetTerm,
                            SourceLang = e.Entry.SourceLang,
                            TargetLang = e.Entry.TargetLang,
                            TermbaseId = e.Entry.TermbaseId,
                            TermbaseName = e.Entry.TermbaseName,
                            IsProjectTermbase = e.Entry.IsProjectTermbase,
                            Ranking = e.Entry.Ranking,
                            Definition = e.Entry.Definition ?? "",
                            Domain = e.Entry.Domain,
                            Notes = e.Entry.Notes,
                            Forbidden = e.Entry.Forbidden,
                            CaseSensitive = e.Entry.CaseSensitive,
                            IsNonTranslatable = newState,
                            TargetSynonyms = e.Entry.TargetSynonyms
                        };
                        _control.Value.AddTermToIndex(updatedEntry);
                        UpdateFromActiveSegment();
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"Failed to toggle non-translatable: {ex.Message}\n\n" +
                        "The database may be locked by another application.",
                        "TermLens \u2013 Non-Translatable",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        }

        /// <summary>
        /// Brings this panel into line with the settings after the dialog has
        /// committed. Called by <see cref="SettingsDialog"/> for every gear
        /// icon, including ones in other panels — which is why it is static and
        /// tolerates never having been opened.
        ///
        /// <para>There is no reload from disk any more. The dialog wrote the
        /// shared instance, so re-reading the file would at best return what is
        /// already in memory; the reload only existed because this panel used to
        /// hold a copy that the dialog's save had made stale.</para>
        ///
        /// <para>This absorbed the near-identical block that used to sit inline
        /// in <c>OnSettingsRequested</c>. The two had drifted: the inline one
        /// reloaded termbases in the background while this one did it on the UI
        /// thread, so whether Studio froze for ~2 minutes on a cold Studio 2026
        /// cache depended on which gear icon you had clicked. The background
        /// version won.</para>
        /// </summary>
        public static void RefreshAfterSettingsChanged()
        {
            var instance = _currentInstance;
            if (instance == null) return;

            // Re-detect system DPI in case the user moved Trados to a
            // different monitor since startup, then re-apply user scale.
            UiScale.SeedSystemScale();
            UiScale.UserFactor = instance._settings.UiScaleFactor;
            _control.Value.SetFontSize(instance._settings.PanelFontSize);
            TermBlock.UseRepeatedDigitBadges = instance._settings.TermShortcutStyle == "repeated";
            TermCaseAdapter.Enabled = instance._settings.AdaptTermCasing;
            ApplyPopupKey(instance._settings);

            // Re-apply per-project overlay so reload doesn't clobber project-specific values
            if (!string.IsNullOrEmpty(instance._currentProjectPath))
            {
                var ps = ProjectSettings.Load(instance._currentProjectPath);
                if (ps != null)
                {
                    instance._settings.ApplyProjectOverlay(ps,
                        GetAllTermbaseIds(ps.TermbasePath ?? instance._settings.TermbasePath));
                    // Keep the global settings file in sync so disk-based
                    // readers (QuickAddTermAction, AddTermAction) see the
                    // current project's effective Write/Project termbase IDs.
                    SettingsService.Save();
                }
            }

            instance.ReloadAllInBackground();
        }

        /// <summary>
        /// The full reload (Supervertaler terms and MultiTerm termbases), off the
        /// UI thread: a forced reload can take ~2 min on a cold Studio 2026 cache,
        /// and on the UI thread that is Studio "Not Responding" for the whole
        /// time. Returns at once; see <see cref="RequestTermbaseReload"/>.
        /// </summary>
        private void ReloadAllInBackground() => RequestTermbaseReload(ReloadKind.Full);

        /// <summary>Above this many edited terms, reload in the background instead.</summary>
        private const int MaxIncrementalRefresh = 500;

        /// <summary>
        /// Called after terms have been written - saved in the Term Entry Editor,
        /// or edited or added in the Termbase Editor. Swaps just those entries in
        /// the index for fresh copies from the database (a new id simply comes
        /// in), instead of reloading the whole termbase.
        ///
        /// Every editor route used to call <see cref="NotifyTermAdded"/> here: a
        /// full reload of every term plus every MultiTerm termbase, on the UI
        /// thread - twice, since the Save also changed the database under the
        /// file watcher, which then reloaded everything again. Up to a minute of
        /// "Not Responding" per Save (Michael, 12 Oct 2026). Measured on his
        /// 38,764-term database outside Studio: the reload alone 2.0 s warm,
        /// this refresh 11 ms.
        ///
        /// Empty or null ids (a Save with nothing changed) do nothing at all. If
        /// the fresh read fails, the full reload still runs, but in the
        /// background, so the worst case is stale chips for a while rather than
        /// a frozen Studio.
        /// </summary>
        public static void NotifyTermsEdited(IReadOnlyCollection<long> termIds)
        {
            var instance = _currentInstance;
            if (instance == null || termIds == null || termIds.Count == 0) return;

            // A batch this large (a bulk paste of non-translatables, say) is
            // past the point where re-reading it row by row beats a reload, and
            // its id list would strain SQLite's parameter limit.
            if (termIds.Count > MaxIncrementalRefresh)
            {
                instance.ReloadAllInBackground();
                return;
            }

            bool refreshed = false;
            try
            {
                refreshed = _control.Value.RefreshTermsInIndex(
                    new List<long>(termIds), instance.DisabledTermbaseSet(),
                    instance._settings.CaseSensitiveMatching, instance.GetDocumentSourceLanguage());
            }
            catch (Exception ex)
            {
                Core.DiagnosticLog.Log("TermLens",
                    "Refreshing edited terms failed, reloading in the background: " + ex.Message);
            }

            if (!refreshed)
            {
                instance.ReloadAllInBackground();
                return;
            }

            instance.UpdateFromActiveSegment();

            // Own-write snapshot refresh (see NotifyTermInserted): otherwise the
            // watcher sees the Save 2 s later and reloads everything anyway.
            try { instance.RefreshTermbaseDbSnapshot(); } catch { }
        }

        /// <summary>
        /// The full refresh: ↻, F5, and the editors' bulk operations. Re-reads
        /// the settings here (cheap), then reloads every term and the MultiTerm
        /// termbases in the background; the chips follow when the read is in.
        /// Returns at once.
        ///
        /// Until 18.20.205 the reload itself ran here, on the UI thread: Studio
        /// froze for the whole read, about a minute on a real project.
        /// </summary>
        public static void NotifyTermAdded()
        {
            var instance = _currentInstance;
            if (instance == null) return;

            instance.ReloadSettingsWithProjectOverlay();
            // ↻ has just rebuilt the panel: fill it from the index as it is.
            instance.UpdateFromActiveSegment();
            // The reload records the database snapshot it read and follows a
            // changed database path with the file watcher, so this own write
            // does not reload a second time.
            instance.RequestTermbaseReload(ReloadKind.Full);
        }

        /// <summary>
        /// The settings half of <see cref="NotifyTermAdded"/>: re-read in case
        /// WriteTermbaseId or the disabled list changed on disk, then re-apply
        /// the project overlay over the top - which also decides whether a
        /// termbase created since the project's settings were saved is read in
        /// this project (#103). Cheap: two small files and one id query.
        /// </summary>
        private void ReloadSettingsWithProjectOverlay()
        {
            SettingsService.Reload();

            // Re-apply per-project overlay so the reload doesn't clobber project-specific values
            if (!string.IsNullOrEmpty(_currentProjectPath))
            {
                var ps = ProjectSettings.Load(_currentProjectPath);
                if (ps != null)
                {
                    _settings.ApplyProjectOverlay(ps,
                        GetAllTermbaseIds(ps.TermbasePath ?? _settings.TermbasePath));
                    // Keep the global settings file in sync (see notes above).
                    SettingsService.Save();
                }
            }
        }

        // ───────────────────────────────────────────────────────────────
        // v4.19.113: ↻ refresh button handler (wired in Initialize)
        // ───────────────────────────────────────────────────────────────
        private void OnTermLensRefreshRequested(object sender, EventArgs e)
        {
            // Same code path as the F5 keyboard shortcut and AddTermAction.
            // Static so it can be reused; instance method here just defers
            // to it. Wrapped in try/catch so a click on the button can
            // never tear down the panel.
            try
            {
                // #95: a fresh panel first, so refresh is a way out of any display
                // state - not a re-render into whatever the old panel was left in.
                _control.Value.RebuildFlowPanel();
                NotifyTermAdded();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TermLens] Refresh button failed: {ex.Message}");
            }
        }

        // ───────────────────────────────────────────────────────────────
        // v4.19.113: Termbase DB file watcher implementation
        // ───────────────────────────────────────────────────────────────

        // Setup and teardown can now run on the background load's thread as
        // well as the UI thread; one at a time, so a watcher is never
        // replaced without being disposed. Static for the same reason as
        // _termReloadLock.
        private static readonly object _dbWatcherLock = new object();

        /// <summary>
        /// Install (or re-install on path change) a FileSystemWatcher on
        /// the currently-loaded supervertaler.db. Called after every load
        /// (<see cref="RunTermbaseReload"/>), so it follows a database path
        /// changed in settings or by a project. Any thread.
        ///
        /// Until 18.20.205 Initialize called this straight after STARTING the
        /// background load, before the control knew its database path, so no
        /// watcher was installed at all until the first ↻.
        ///
        /// It leaves the snapshot alone: the load records the one it took
        /// BEFORE its read, and one taken here, after it, would let a write
        /// that landed in between pass for already loaded.
        /// </summary>
        private void SetupTermbaseDbWatcher()
        {
            lock (_dbWatcherLock)
            {
                // Resolve the path the TermLensControl is actually using right
                // now (set when a load is swapped in). If empty, no termbase
                // loaded yet → nothing to watch; we'll be called again the
                // next time a load finishes.
                var path = _control.Value.CurrentDbPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    TeardownTermbaseDbWatcher();
                    _watchedDbPath = null;
                    return;
                }

                // Already watching this exact path? Nothing to do.
                if (string.Equals(_watchedDbPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _dbWatcher != null)
                    return;

                TeardownTermbaseDbWatcher();

                var dir = Path.GetDirectoryName(path);
                var name = Path.GetFileName(path);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return;

                try
                {
                    // A thread-pool timer: the watcher's events arrive on pool
                    // threads, and the check that follows is a database query
                    // that has no business on the UI thread.
                    var timer = new System.Threading.Timer(_ => OnDbQuiet(), null,
                        System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
                    _dbQuietTimer = timer;
                    Action restart = () =>
                    {
                        try { timer.Change(DbQuietMs, System.Threading.Timeout.Infinite); }
                        catch (ObjectDisposedException) { /* torn down meanwhile */ }
                    };

                    // "supervertaler.db*" also matches -wal and -shm; the
                    // handler keeps the two files a commit writes.
                    _dbWatcher = new FileSystemWatcher(dir, name + "*")
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        IncludeSubdirectories = false
                    };
                    FileSystemEventHandler trigger = (s, e) =>
                    {
                        if (IsTermbaseCommitFile(e.Name, name)) restart();
                    };
                    _dbWatcher.Changed += trigger;
                    _dbWatcher.Created += trigger;
                    _dbWatcher.Renamed += (s, e) => trigger(s, e);
                    // Events dropped (buffer overflow in a large import): check anyway.
                    _dbWatcher.Error += (s, e) => restart();
                    _dbWatcher.EnableRaisingEvents = true;

                    _watchedDbPath = path;
                    System.Diagnostics.Debug.WriteLine(
                        $"[TermLens] DB auto-refresh: watching {name} and its -wal ({DbQuietMs} ms quiet)");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[TermLens] DB auto-refresh setup failed: {ex.Message} – F5 / ↻ still work");
                    TeardownTermbaseDbWatcher();
                }
            }
        }

        /// <summary>
        /// The database file or its write-ahead log - the files a commit or a
        /// checkpoint writes. Not -shm, which every read writes to as well.
        /// </summary>
        internal static bool IsTermbaseCommitFile(string changedName, string dbFileName)
        {
            return string.Equals(changedName, dbFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(changedName, dbFileName + "-wal", StringComparison.OrdinalIgnoreCase);
        }

        private void TeardownTermbaseDbWatcher()
        {
            lock (_dbWatcherLock)
            {
                try
                {
                    if (_dbWatcher != null)
                    {
                        _dbWatcher.EnableRaisingEvents = false;
                        _dbWatcher.Dispose();
                        _dbWatcher = null;
                    }
                }
                catch { }
                try
                {
                    // A check already running finishes harmlessly: the control
                    // outlives this panel controller.
                    _dbQuietTimer?.Dispose();
                    _dbQuietTimer = null;
                }
                catch { }
            }
        }

        /// <summary>
        /// The database's commit files have been quiet for <see cref="DbQuietMs"/>.
        /// Thread-pool thread. Asks for a reload that first checks whether the
        /// termbase tables changed, so TM writes and checkpoints - same file -
        /// cause no reload. The check runs in the reload's turn, after any
        /// reload already running: a change that reload has already read then
        /// costs nothing, where checking here would have queued a second one.
        /// </summary>
        private void OnDbQuiet()
        {
            try { RequestTermbaseReload(ReloadKind.IfChanged); }
            catch (Exception ex)
            {
                DiagnosticLog.Log("TermLens", "Termbase change check failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Whether the termbase tables differ from the snapshot the last load
        /// recorded. True, and logged, when they do or cannot be read (locked
        /// mid-write?): reloading is the safe side, and a reload that cannot read
        /// either leaves the index as it is.
        /// </summary>
        private bool TermbaseDbChangedSinceLastLoad()
        {
            var path = _watchedDbPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

            var fresh = SnapshotTermbaseDb(path);
            if (fresh != null && Equals(fresh, _dbSnapshot)) return false;

            DiagnosticLog.Log("TermLens", fresh == null
                ? "Termbase database changed but could not be checked; reloading its terms."
                : $"Termbase database changed outside TermLens (termbases " +
                  $"{_dbSnapshot?.Item1.ToString() ?? "?"}→{fresh.Item1}, terms " +
                  $"{_dbSnapshot?.Item3.ToString() ?? "?"}→{fresh.Item3}); reloading its terms.");
            return true;
        }

        /// <summary>
        /// Every termbase (re)load goes through here: start-up, a document from
        /// another project, ↻ / F5, a settings change, a bulk import, a change
        /// made in Workbench. Any thread; returns at once. The read runs on a
        /// pool thread and only the swap touches the UI thread.
        ///
        /// Never two at a time, and requests coalesce: asked while one runs, the
        /// largest request waits and that one goes round once more, however
        /// often it is asked. So a burst of Workbench edits during a load costs
        /// one more load at most, not one per edit.
        /// </summary>
        private void RequestTermbaseReload(ReloadKind kind)
        {
            lock (_termReloadLock)
            {
                if (kind > _termReloadPending) _termReloadPending = kind;
                if (_termReloadRunning) return;
                _termReloadRunning = true;
            }
            try
            {
                System.Threading.Tasks.Task.Run(() => RunTermbaseReloads());
            }
            catch (Exception ex)
            {
                // Could not even start: release the flag, or no reload would
                // ever run again this session.
                lock (_termReloadLock) { _termReloadRunning = false; _termReloadPending = ReloadKind.None; }
                DiagnosticLog.Log("TermLens", "Termbase reload could not start: " + ex.Message);
            }
        }

        /// <summary>The reload loop: runs what is owed until nothing is.</summary>
        private void RunTermbaseReloads()
        {
            while (true)
            {
                ReloadKind kind;
                lock (_termReloadLock)
                {
                    kind = _termReloadPending;
                    _termReloadPending = ReloadKind.None;
                    if (kind == ReloadKind.None) { _termReloadRunning = false; return; }
                }
                // RunTermbaseReload never throws; this catch is what keeps the
                // flag from staying set for good if that ever stops being true.
                try { RunTermbaseReload(kind); }
                catch (Exception ex) { DiagnosticLog.Log("TermLens", "Termbase reload failed: " + ex.Message); }
            }
        }

        private void RunTermbaseReload(ReloadKind kind)
        {
            if (kind == ReloadKind.IfChanged && !TermbaseDbChangedSinceLastLoad()) return;

            // A full request the read took over makes this round a full one.
            if (ReloadSupervertalerTerms() == ReloadKind.Full) kind = ReloadKind.Full;
            // Follows a database path changed in settings or by a project.
            try { SetupTermbaseDbWatcher(); }
            catch { /* watcher is best-effort; F5 + ↻ still work */ }

            if (kind == ReloadKind.Full)
            {
                LoadMultiTermTermbases();
                UiThread.Invoke(UpdateFromActiveSegment);
            }
        }

        /// <summary>How often a read may be overtaken before the reload waits for the next change.</summary>
        private const int MaxReloadAttempts = 5;

        /// <summary>
        /// One load: reads every Supervertaler term on a connection of its own,
        /// then swaps them in on the UI thread (MultiTerm entries kept). A read
        /// that an add or edit overtook, or that was made for a document or
        /// settings that have changed since, is not swapped in but read again;
        /// the first read nothing overtakes is used. Never throws; on any
        /// failure the terms already shown stay.
        ///
        /// Each read takes over the requests still waiting when it takes its
        /// inputs: it serves them, since it reads everything as it is from that
        /// moment on. Without that, a document switch during a read cost two
        /// more reads - the retry, then the switch's own request. Returns the
        /// largest request it took over, so a full one still gets its MultiTerm
        /// half.
        /// </summary>
        private ReloadKind ReloadSupervertalerTerms()
        {
            var absorbed = ReloadKind.None;
            try
            {
                var control = _control.Value;
                for (int attempt = 1; attempt <= MaxReloadAttempts; attempt++)
                {
                    // On the UI thread, so a change made there and the request
                    // that goes with it are either both in this read or both
                    // left for the next.
                    var inputs = UiThread.Invoke(() =>
                    {
                        lock (_termReloadLock)
                        {
                            if (_termReloadPending > absorbed) absorbed = _termReloadPending;
                            _termReloadPending = ReloadKind.None;
                        }
                        return CaptureLoadInputs();
                    });
                    if (inputs.DbPath == null)
                    {
                        DiagnosticLog.Log("TermLens", "Termbase load: no Supervertaler database found; nothing to load.");
                        return absorbed;
                    }

                    int version = control.IndexVersion;
                    // Taken BEFORE the read, so a write landing during it still
                    // differs from the recorded snapshot and is picked up by the
                    // next check instead of being taken as already loaded.
                    var before = SnapshotTermbaseDb(inputs.DbPath);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string error;
                    using (var read = TermLensControl.ReadTermbase(inputs.DbPath, inputs.Disabled,
                        inputs.CaseSensitive, inputs.SourceLang, out error))
                    {
                        if (read == null)
                        {
                            DiagnosticLog.Log("TermLens",
                                $"Termbase load: could not open the database ({error}); keeping the terms shown.");
                            UiThread.Invoke(() => control.ShowTermbaseProblem("Failed to open termbase"));
                            return absorbed;
                        }
                        long readMs = sw.ElapsedMilliseconds;
                        int keys = read.Index.Count;

                        bool swapped = UiThread.Invoke(() =>
                        {
                            if (!inputs.SameAs(CaptureLoadInputs())) return false;
                            if (!control.SwapInTermbase(read, version)) return false;
                            // Pink/blue colouring and Korean/Japanese suffix
                            // matching follow the settings and language just loaded.
                            control.SetProjectTermbaseId(_settings.ProjectTermbaseId);
                            control.SetSuffixTolerant(_settings.ResolveSuffixTolerant(inputs.SourceLang));
                            _dbSnapshot = before;
                            UpdateFromActiveSegment();
                            return true;
                        });
                        if (swapped)
                        {
                            DiagnosticLog.Log("Termbase",
                                $"Loaded Supervertaler .db index: {keys} headword key(s), read in {readMs} ms " +
                                $"off the UI thread{(attempt > 1 ? $" (attempt {attempt})" : "")}.");
                            return absorbed;
                        }
                    }
                    DiagnosticLog.Log("TermLens",
                        "Termbase load: an edit, a document switch or a settings change came in during the read; reading again.");
                }
                DiagnosticLog.Log("TermLens",
                    $"Termbase load: overtaken {MaxReloadAttempts} times in a row; keeping the terms shown until the next change.");
                return absorbed;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log("TermLens", "Termbase load failed: " + ex.Message + "; keeping the terms shown.");
                try { UiThread.Invoke(() => _control.Value.ShowTermbaseProblem("Failed to load termbase")); }
                catch { /* the status line is a courtesy */ }
                return absorbed;
            }
        }

        /// <summary>
        /// After a bulk write in this process - an import of thousands of terms,
        /// perhaps into a termbase it just created. The settings step of
        /// <see cref="NotifyTermAdded"/> runs here (it decides whether a new
        /// termbase is read in this project); the terms are reloaded once, in
        /// the background, however many arrived. Returns at once.
        /// </summary>
        public static void NotifyTermsImported()
        {
            var instance = _currentInstance;
            if (instance == null) return;
            try { instance.ReloadSettingsWithProjectOverlay(); }
            catch (Exception ex) { DiagnosticLog.Log("TermLens", "Settings refresh after import failed: " + ex.Message); }
            instance.RequestTermbaseReload(ReloadKind.Terms);
        }

        /// <summary>
        /// Refresh the cached snapshot in-place (used after an own-write
        /// reload so the watcher's pending fire sees no change and skips).
        /// </summary>
        private void RefreshTermbaseDbSnapshot()
        {
            var path = _watchedDbPath;
            if (string.IsNullOrEmpty(path)) path = _control.Value.CurrentDbPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            _dbSnapshot = SnapshotTermbaseDb(path);
        }

        /// <summary>
        /// Cheap aggregate query against the termbase tables. Returns
        /// (termbasesCount, termbasesMaxId, termsCount, termsMaxId,
        /// termsMaxModified). The tuple is value-compared by the watcher
        /// to decide whether the termbase data actually changed (vs the
        /// file mtime just ticking because of an unrelated TM / project
        /// write that also lives in the same .db).
        /// </summary>
        private static Tuple<long, long, long, long, string> SnapshotTermbaseDb(string dbPath)
        {
            try
            {
                var connStr = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
                }.ToString();
                using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(connStr))
                {
                    conn.Open();
                    long tbCount = 0, tbMaxId = 0, termsCount = 0, termsMaxId = 0;
                    string termsMaxMod = "";
                    using (var cmd = new Microsoft.Data.Sqlite.SqliteCommand(
                        "SELECT COUNT(*), COALESCE(MAX(id), 0) FROM termbases", conn))
                    using (var r = cmd.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            tbCount = r.GetInt64(0);
                            tbMaxId = r.GetInt64(1);
                        }
                    }
                    using (var cmd = new Microsoft.Data.Sqlite.SqliteCommand(
                        "SELECT COUNT(*), COALESCE(MAX(id), 0), COALESCE(MAX(modified_date), '') FROM termbase_terms", conn))
                    using (var r = cmd.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            termsCount = r.GetInt64(0);
                            termsMaxId = r.GetInt64(1);
                            termsMaxMod = r.IsDBNull(2) ? "" : r.GetString(2);
                        }
                    }
                    return Tuple.Create(tbCount, tbMaxId, termsCount, termsMaxId, termsMaxMod);
                }
            }
            catch
            {
                return null;
            }
        }

        // ─── Context sharing for AI Assistant ─────────────────────

        /// <summary>
        /// Returns all loaded termbase terms for the AI Assistant context.
        /// Returns already-computed data – no DB queries.
        /// </summary>
        public static List<TermEntry> GetCurrentTermbaseTerms()
        {
            if (_currentInstance == null)
            {
                // Should no longer happen: AppInitializer.ForceTermLensPane runs
                // Initialize at Studio startup precisely so the AI never has to
                // ask an uninitialised TermLens for terms (issue #56). Left
                // audible rather than silent, because the failure mode is a
                // prompt that goes out with no terminology and says nothing
                // about it — the one thing that made #56 hard to spot.
                try
                {
                    Core.DiagnosticLog.WriteAlways("TermLens",
                        "GetCurrentTermbaseTerms called before Initialize – returning NO terms. " +
                        "The prompt this feeds will carry no terminology.");
                }
                catch { }
                return new List<TermEntry>();
            }
            try { return _control.Value.GetAllLoadedTerms() ?? new List<TermEntry>(); }
            catch { return new List<TermEntry>(); }
        }

        /// <summary>
        /// Ensures fallback-served MultiTerm terms for the given source texts are
        /// present in the shared term index, so <see cref="GetCurrentTermbaseTerms"/>
        /// returns them to the AI (issue #38, Bug 1).
        ///
        /// Why this is needed: a `.sdltb` that cannot be read directly (no ACE/JET
        /// driver, 64-bit host, Studio 2026) is served by
        /// <see cref="TerminologyProviderFallback"/>, which only supports
        /// per-segment lookups – there is no bulk load. TermLens queries it for the
        /// segment the user is *looking at* and merges the hits into the shared
        /// index, so those terms do reach the AI. But a batch job translates
        /// segments the user has never visited, so their terms were never queried
        /// and silently never reached the prompt – while TermLens still showed hits
        /// for the current segment, making it look as though terminology was being
        /// sent. Call this with the batch's source texts before assembling terms.
        ///
        /// Already-queried texts are remembered for the life of the document, so
        /// repeat batches over the same segments cost nothing. Safe to call from a
        /// background thread; never throws.
        /// </summary>
        /// <returns>The number of source texts newly queried (0 when no fallback
        /// provider is in play, i.e. every termbase was bulk-loaded).</returns>
        public static int PrewarmFallbackTermsFor(IEnumerable<string> sourceTexts)
        {
            var inst = _currentInstance;
            if (inst == null || sourceTexts == null) return 0;

            var providers = inst._fallbackProviders;
            if (providers == null || providers.Count == 0) return 0;

            int queried = 0;
            try
            {
                foreach (var text in sourceTexts)
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    lock (inst._prewarmedTextsLock)
                    {
                        if (!inst._prewarmedTexts.Add(text)) continue;   // already queried
                    }
                    queried++;

                    foreach (var fb in providers)
                    {
                        try
                        {
                            var results = fb.SearchSegment(text);
                            if (results != null && results.Count > 0)
                                inst.SafeInvoke(() => _control.Value.MergeMultiTermEntries(results, null));
                        }
                        catch
                        {
                            // One bad lookup must not abort the rest of the batch.
                        }
                    }
                }

                if (queried > 0)
                    Core.BridgeLog.Write($"[TermLens] Prewarmed fallback MultiTerm lookups for {queried} segment text(s) so their terms reach the AI prompt.");
            }
            catch
            {
                // Never let term pre-warming break a translation run.
            }
            return queried;
        }

        /// <summary>
        /// Returns the matched terms for the active segment.
        /// Used by the AI Assistant to inject terminology context into prompts.
        /// Returns already-computed data – no DB queries.
        /// </summary>
        public static List<TermPickerMatch> GetCurrentSegmentMatches()
        {
            if (_currentInstance == null) return new List<TermPickerMatch>();
            try { return _control.Value.GetCurrentMatches() ?? new List<TermPickerMatch>(); }
            catch { return new List<TermPickerMatch>(); }
        }

        /// <summary>
        /// Called after a term is inserted via quick-add. Incrementally updates the
        /// in-memory index and refreshes the segment display, without reloading the
        /// entire database. Much faster than NotifyTermAdded() for single inserts.
        /// </summary>
        public static void NotifyTermInserted(List<TermEntry> newEntries)
        {
            var instance = _currentInstance;
            if (instance == null) return;

            foreach (var entry in newEntries)
                _control.Value.AddTermToIndex(entry);

            instance.UpdateFromActiveSegment();

            // v4.19.113: keep the file-watcher snapshot in sync so the
            // own-write fileChanged event that's about to fire doesn't
            // cause a redundant full reload. Without this we'd run the
            // full LoadTermbase ~2 s after every Ctrl+E quick-add.
            try { instance.RefreshTermbaseDbSnapshot(); } catch { }
        }

        /// <summary>
        /// The TermLens control as a host for the voice indicator, or null when
        /// it hasn't been created yet (VoiceControlManager then falls back to
        /// the floating status strip).
        /// </summary>
        internal static Controls.TermLensControl TryGetVoiceHost()
        {
            try
            {
                if (_currentInstance == null || !_control.IsValueCreated) return null;
                var control = _control.Value;
                return control != null && control.IsHandleCreated && !control.IsDisposed ? control : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Inserts text at the cursor in the active target segment, through the
        /// same path as the TermLens chips (so the origin shows as "TermLens").
        /// Used by the dockable TermPicker pane.
        /// </summary>
        public static void InsertTargetText(string text)
        {
            var instance = _currentInstance;
            if (instance?._activeDocument == null || string.IsNullOrEmpty(text)) return;
            try
            {
                instance._activeDocument.Selection.Target.Replace(Core.SegmentTagHandler.NormaliseLineBreaks(text), "TermLens");
            }
            catch (Exception)
            {
                // Editor may not allow insertion at this moment
            }
        }

        /// <summary>
        /// Voice-command navigation: moves the active segment forward/backward
        /// by one, without confirming. Enumerates SegmentPairs to find the
        /// active pair's neighbour (same pattern as the AI assistant's
        /// active-segment matching), then navigates via SetActiveSegmentPair.
        /// </summary>
        public static void VoiceNavigateSegment(bool forward)
        {
            var instance = _currentInstance;
            var doc = instance?._activeDocument;
            if (doc == null) return;

            try
            {
                var activePair = doc.ActiveSegmentPair;
                if (activePair == null) return;

                var activeSegId = activePair.Properties.Id.Id;
                var activePuId = doc.GetParentParagraphUnit(activePair).Properties.ParagraphUnitId.Id;

                string prevPuId = null, prevSegId = null;
                bool takeNext = false;
                foreach (var pair in doc.SegmentPairs)
                {
                    var puId = doc.GetParentParagraphUnit(pair).Properties.ParagraphUnitId.Id;
                    var segId = pair.Properties.Id.Id;

                    if (takeNext)
                    {
                        doc.SetActiveSegmentPair(puId, segId, true);
                        return;
                    }

                    if (puId == activePuId && segId == activeSegId)
                    {
                        if (forward) { takeNext = true; continue; }
                        if (prevPuId != null)
                            doc.SetActiveSegmentPair(prevPuId, prevSegId, true);
                        return;
                    }

                    prevPuId = puId; prevSegId = segId;
                }
            }
            catch
            {
                // Document may be mid-transition – navigation is best-effort
            }
        }

        /// <summary>
        /// Called after the merge-as-synonym flow adds a synonym to an existing
        /// entry. Incrementally updates the in-memory index and refreshes the
        /// segment display; falls back to the full reload only when the entry
        /// is not in the index (e.g. its termbase is disabled).
        /// </summary>
        public static void NotifyTermSynonymAdded(long termId, string text, bool isSourceSynonym)
        {
            var instance = _currentInstance;
            if (instance == null) return;

            if (!_control.Value.AddSynonymToIndex(termId, text, isSourceSynonym))
            {
                NotifyTermAdded();
                return;
            }

            instance.UpdateFromActiveSegment();

            // Own-write snapshot refresh (see NotifyTermInserted).
            try { instance.RefreshTermbaseDbSnapshot(); } catch { }
        }

        /// <summary>
        /// Called after a term is deleted. Removes it from the in-memory index
        /// and refreshes the segment display, without reloading the database.
        /// </summary>
        /// <summary>
        /// The batch counterpart of <see cref="NotifyTermDeleted"/>: drops every id
        /// from the in-memory index, then re-renders and refreshes the snapshot
        /// ONCE.
        ///
        /// Calling the single-term version in a loop re-entered the panel's layout
        /// once per row. At a few hundred rows that froze the UI thread and left the
        /// panel drawing only the first word or two of a segment - a state that
        /// survived a refresh and a panel close, because the control is a lazy
        /// singleton and only a restart replaces it.
        /// </summary>
        public static void NotifyTermsDeleted(IEnumerable<long> termIds)
        {
            if (termIds == null) return;
            var instance = _currentInstance;
            if (instance == null) return;

            var control = _control.Value;
            foreach (var id in termIds)
                control.RemoveTermFromIndex(id);

            instance.UpdateFromActiveSegment();
            try { instance.RefreshTermbaseDbSnapshot(); } catch { }
        }

        public static void NotifyTermDeleted(long termId)
        {
            var instance = _currentInstance;
            if (instance == null) return;

            _control.Value.RemoveTermFromIndex(termId);
            instance.UpdateFromActiveSegment();

            // v4.19.113: own-delete snapshot refresh (see NotifyTermInserted).
            try { instance.RefreshTermbaseDbSnapshot(); } catch { }
        }

        /// <summary>
        /// Returns the prompt library for sharing with other ViewParts (e.g., AiAssistantViewPart).
        /// </summary>
        public static PromptLibrary GetPromptLibrary()
        {
            return _currentInstance?._promptLibrary;
        }

        private string GetDocumentSourceLanguage()
        {
            try
            {
                var file = _activeDocument?.ActiveFile;
                if (file != null)
                {
                    var lang = file.SourceFile?.Language;
                    if (lang != null)
                        return lang.DisplayName;
                }
            }
            catch (Exception) { }
            return null;
        }

        private string GetDocumentTargetLanguage()
        {
            try
            {
                var file = _activeDocument?.ActiveFile;
                if (file != null)
                {
                    var lang = file.Language;
                    if (lang != null)
                        return lang.DisplayName;
                }
            }
            catch (Exception) { }
            return null;
        }

        // ─── Alt+digit term insertion ────────────────────────────────
        // Two modes controlled by TermShortcutStyle setting:
        //   "sequential" – Alt+4,5 = term 45 (timer waits for next digit)
        //   "repeated"   – Alt+5,5 = term 14 (same digit = next tier)

        private static bool IsRepeatedMode =>
            _currentInstance?._settings?.TermShortcutStyle == "repeated";

        /// <summary>
        /// Called by TermInsertDigitNAction when Alt+digit is pressed.
        /// Dispatches to repeated-digit or sequential handler based on settings.
        /// </summary>
        public static void HandleDigitPress(int digit)
        {
            var instance = _currentInstance;
            if (instance == null) return;

            if (IsRepeatedMode)
                HandleDigitPressRepeated(digit);
            else
                HandleDigitPressSequential(digit);
        }

        // ── Sequential mode: Alt+4,5 = term 45 ──────────────────────

        private static void HandleDigitPressSequential(int digit)
        {
            var instance = _currentInstance;
            if (instance == null) return;

            int matchCount = _control.Value.MatchCount;

            if (_pendingDigit.HasValue)
            {
                // Second (or third) digit in the sequence
                StopChordTimer();
                int accumulated = _pendingAccumulated * 10 + digit;

                // How many digits could the highest term need?
                int maxDigits = matchCount.ToString().Length;
                int currentDigits = accumulated.ToString().Length;

                if (currentDigits >= maxDigits)
                {
                    // We have enough digits – insert immediately
                    _pendingDigit = null;
                    _pendingAccumulated = 0;
                    int number = accumulated == 0 ? 10 : accumulated;
                    instance.InsertTermByIndex(number);
                }
                else
                {
                    // Could still have more digits – keep waiting
                    _pendingDigit = digit;
                    _pendingAccumulated = accumulated;
                    StartChordTimer();
                }
            }
            else
            {
                // First digit pressed
                if (matchCount <= 9)
                {
                    // ≤9 terms: insert immediately, no ambiguity
                    int number = digit == 0 ? 10 : digit;
                    instance.InsertTermByIndex(number);
                }
                else
                {
                    _pendingDigit = digit;
                    _pendingAccumulated = digit;
                    _pendingRepeatCount = 0;
                    StartChordTimer();
                }
            }
        }

        // ── Repeated-digit mode: Alt+5,5 = term 14 ─────────────────

        private static void HandleDigitPressRepeated(int digit)
        {
            var instance = _currentInstance;
            if (instance == null) return;
            if (digit == 0) return; // Alt+0 not used in repeated mode

            int matchCount = _control.Value.MatchCount;

            if (_pendingDigit.HasValue && _pendingDigit.Value == digit)
            {
                // Same digit repeated
                StopChordTimer();
                _pendingRepeatCount++;

                int maxTiers = TermBlock.MaxTiers;
                if (_pendingRepeatCount >= maxTiers || matchCount <= _pendingRepeatCount * 9)
                {
                    // Max tier reached, or no higher tier needed given match count
                    int oneBasedIndex = (_pendingRepeatCount - 1) * 9 + digit;
                    _pendingDigit = null;
                    _pendingRepeatCount = 0;
                    instance.InsertTermByIndex(oneBasedIndex);
                }
                else
                {
                    // Wait for potential further repeat
                    StartChordTimer();
                }
            }
            else if (_pendingDigit.HasValue)
            {
                // Different digit pressed – insert the pending one first,
                // then start tracking the new digit
                StopChordTimer();
                int oneBasedIndex = (_pendingRepeatCount - 1) * 9 + _pendingDigit.Value;
                instance.InsertTermByIndex(oneBasedIndex);

                // Now handle the new digit
                if (matchCount <= 9)
                {
                    instance.InsertTermByIndex(digit);
                }
                else
                {
                    _pendingDigit = digit;
                    _pendingRepeatCount = 1;
                    StartChordTimer();
                }
            }
            else
            {
                // First digit pressed
                if (matchCount <= 9)
                {
                    // ≤9 terms: insert immediately
                    instance.InsertTermByIndex(digit);
                }
                else
                {
                    _pendingDigit = digit;
                    _pendingRepeatCount = 1;
                    StartChordTimer();
                }
            }
        }

        // ── Shared timer ────────────────────────────────────────────

        private static void StartChordTimer()
        {
            StopChordTimer();
            int delay = _currentInstance?._settings?.ChordDelayMs ?? 1100;
            if (delay < 300) delay = 300;
            if (delay > 3000) delay = 3000;
            _chordTimer = new System.Windows.Forms.Timer { Interval = delay };
            _chordTimer.Tick += OnChordTimerTick;
            _chordTimer.Start();
        }

        private static void StopChordTimer()
        {
            if (_chordTimer != null)
            {
                _chordTimer.Stop();
                _chordTimer.Tick -= OnChordTimerTick;
                _chordTimer.Dispose();
                _chordTimer = null;
            }
        }

        private static void OnChordTimerTick(object sender, EventArgs e)
        {
            StopChordTimer();

            var instance = _currentInstance;
            if (instance == null || !_pendingDigit.HasValue) return;

            if (IsRepeatedMode)
            {
                int digit = _pendingDigit.Value;
                int repeats = _pendingRepeatCount;
                _pendingDigit = null;
                _pendingRepeatCount = 0;
                int oneBasedIndex = (repeats - 1) * 9 + digit;
                instance.InsertTermByIndex(oneBasedIndex);
            }
            else
            {
                // Sequential mode: insert whatever has accumulated
                int accumulated = _pendingAccumulated;
                _pendingDigit = null;
                _pendingAccumulated = 0;
                int number = accumulated == 0 ? 10 : accumulated;
                instance.InsertTermByIndex(number);
            }
        }

        private void InsertTermByIndex(int oneBasedIndex)
        {
            if (_activeDocument == null) return;

            var (entry, matchedViaAbbreviation, matchedSourceText) = _control.Value.GetTermByIndex(oneBasedIndex);
            if (entry == null) return;

            try
            {
                var textToInsert = matchedViaAbbreviation && !string.IsNullOrEmpty(entry.PrimaryTargetAbbreviation)
                    ? entry.PrimaryTargetAbbreviation
                    : TermCaseAdapter.Adapt(matchedSourceText, entry.SourceTerm, entry.TargetTerm);
                _activeDocument.Selection.Target.Replace(Core.SegmentTagHandler.NormaliseLineBreaks(textToInsert), "TermLens");
            }
            catch (Exception)
            {
                // Silently handle – editor may not allow insertion at this moment
            }
        }

        // ─── TermPicker ─────────────────────────────────────────────

        /// <summary>
        /// Called by TermPickerAction (Ctrl+Alt+G).
        /// Opens a dialog showing all matched terms for the current segment.
        /// </summary>
        public static void HandleTermPicker()
        {
            var instance = _currentInstance;
            if (instance == null || instance._activeDocument == null) return;

            var matches = _control.Value.GetCurrentMatches();
            if (matches.Count == 0) return;

            instance.SafeInvoke(() =>
            {
                using (var dlg = new TermPickerDialog(matches))
                {
                    var parent = _control.Value.FindForm();
                    var result = parent != null
                        ? dlg.ShowDialog(parent)
                        : dlg.ShowDialog();

                    if (result == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedTargetTerm))
                    {
                        try
                        {
                            instance._activeDocument.Selection.Target.Replace(
                                Core.SegmentTagHandler.NormaliseLineBreaks(dlg.SelectedTargetTerm), "TermLens");
                        }
                        catch (Exception)
                        {
                            // Silently handle
                        }
                    }
                }
            });
        }

        // ─── TermLens Popup (Alt+L / opt-in Ctrl tap) ───────────────

        private static TermLensPopupForm _currentPopup;

        /// <summary>
        /// Called by TermLensPopupAction (Alt+L), the opt-in Ctrl tap
        /// (HandleCtrlTap) and the "term popup" voice command.
        /// Opens a borderless floating version of the docked TermLens panel
        /// for the active segment. Acts as a toggle: if the popup is already
        /// open, pressing the key again closes it. Cycling between matches is
        /// done with Left / Right / Tab inside the popup, not by re-pressing
        /// the open shortcut.
        /// </summary>
        /// <summary>
        /// Closes the floating TermLens popup if it is open. Returns true when
        /// there was one to close - the EscapeMessageFilter uses that to decide
        /// whether the Escape that triggered this should be consumed or passed
        /// through to Studio. Needed because the popup is WS_EX_NOACTIVATE:
        /// it never owns the keyboard, so its own Escape handler only ever
        /// fires in the rare case the user clicked into it first.
        /// </summary>
        /// <summary>
        /// One Escape dispatcher for every Supervertaler pop-up surface, called
        /// from the EscapeKeyHook for each Escape key-down on the UI thread.
        /// Returns true when something was dismissed (the hook then eats the
        /// keypress); false lets Escape reach Studio untouched.
        /// </summary>
        private static bool HandleGlobalEscape()
        {
            // Escape peels ONE layer per press, innermost first (#49).

            // 0a. The Edit Term dialog. It sets CancelButton and by WinForms
            // rules must close on Escape - but Studio consumes the key before
            // the dialog ever sees it, which is the whole reason this hook
            // exists. Active-form test, so it only fires for the dialog the
            // user is actually in.
            if (System.Windows.Forms.Form.ActiveForm is Controls.TermEntryEditorDialog editDlg)
            {
                try
                {
                    editDlg.DialogResult = System.Windows.Forms.DialogResult.Cancel;
                    editDlg.Close();
                    return true;
                }
                catch { }
            }

            // 0b. The term-details window (the metadata popup opened with I),
            // whichever surface it hangs off. Checked BEFORE the TermPicker
            // dialog below, so Escape inside the picker closes the details and
            // leaves the picker standing rather than tearing down both.
            if (Controls.TermPopup.TryHideVisible())
            {
                return true;
            }

            // 1. The floating TermLens popup (Alt+L, or the Ctrl tap).
            if (TryCloseTermLensPopup())
            {
                return true;
            }

            // 2. The Alt+P TermPicker dialog, whatever its focus state.
            var dlg = Controls.TermPickerDialog.OpenInstance;
            if (dlg != null && !dlg.IsDisposed && dlg.Visible)
            {
                try
                {
                    dlg.DialogResult = System.Windows.Forms.DialogResult.Cancel;
                    dlg.Close();
                }
                catch { }
                return true;
            }

            // 3. The docked/floating TermPicker pane, when it owns the keyboard.
            if (TermPickerViewPart.TryEscapeDismiss())
            {
                return true;
            }

            return false;
        }

        public static bool TryCloseTermLensPopup()
        {
            var popup = _currentPopup;
            if (popup == null || popup.IsDisposed || !popup.Visible) return false;
            try { popup.Close(); } catch { return false; }
            return true;
        }

        /// <summary>
        /// Installs or removes the Ctrl tap hook to match the "TermLens popup
        /// key" setting. UI thread only (Initialize and the settings refresh
        /// both run there), so the field needs no lock. Off - the default -
        /// means no hook at all.
        /// </summary>
        private static void ApplyPopupKey(TermLensSettings settings)
        {
            bool want = settings != null && settings.PopupOnCtrlTap;
            if (want && _ctrlTapHook == null)
            {
                try { _ctrlTapHook = new CtrlTapHook(HandleCtrlTap); }
                catch (Exception ex)
                {
                    _ctrlTapHook = null;
                    try { DiagnosticLog.WriteAlways("CtrlTap", "not started: " + ex.Message); } catch { }
                }
            }
            else if (!want && _ctrlTapHook != null)
            {
                var hook = _ctrlTapHook;
                _ctrlTapHook = null;
                try { hook.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// A confirmed Ctrl tap, on the UI thread. CtrlTapHook has already
        /// checked that Studio was in front for the whole tap; here it must
        /// also be Studio's main window that is active, not a dialog - unless
        /// the TermLens popup itself is open, which the tap then closes.
        /// </summary>
        private static void HandleCtrlTap()
        {
            var instance = _currentInstance;
            if (instance?._settings == null || !instance._settings.PopupOnCtrlTap) return;

            bool popupOpen = _currentPopup != null && !_currentPopup.IsDisposed;
            if (!popupOpen)
            {
                // Studio's main window: the pane's form, or - when the pane is
                // floated - the window that owns that float window. Any other
                // active form (a dialog, Find and Replace) means no popup.
                var main = _control.Value.FindForm();
                while (main?.Owner != null) main = main.Owner;
                if (main == null || System.Windows.Forms.Form.ActiveForm != main) return;
                // No licence prompt from a bare Ctrl press: Alt+L shows that one.
                if (!LicenseManager.Instance.HasTier1Access) return;
            }
            HandleTermLensPopup();
        }

        public static void HandleTermLensPopup()
        {
            var instance = _currentInstance;
            if (instance == null || instance._activeDocument == null) return;

            // Already open → close (toggle behaviour). Use Left / Right / Tab
            // inside the popup to cycle the highlighted match.
            if (_currentPopup != null && !_currentPopup.IsDisposed)
            {
                _currentPopup.Close();
                return;
            }

            // Same source-text extraction the QuickAdd actions use.
            string sourceText = instance._activeDocument.ActiveSegmentPair?.Source != null
                ? SegmentTagHandler.GetFinalText(instance._activeDocument.ActiveSegmentPair.Source)
                : "";
            if (string.IsNullOrWhiteSpace(sourceText)) return;

            // 211: the popup also shows the segment's Studio comments, so a
            // segment with comments but no term matches still gets one.
            var comments = instance.ReadActiveComments();

            // No matches and no comments → no popup, matching HandleTermPicker's behaviour.
            if (_control.Value.MatchCount == 0 && comments.Count == 0)
            {
                // MatchCount reflects what's currently rendered in the docked
                // panel for the active segment, so we can short-circuit without
                // running the matcher again.
                return;
            }

            instance.SafeInvoke(() =>
            {
                // Find the WinForms Form that hosts the docked TermLens panel –
                // this is the Trados main window from a Win32 perspective. Used
                // for two things: (a) Show(owner) so the popup is owned by it
                // and the Z-order / focus-return relationship is well-defined;
                // (b) re-activated explicitly just before the insert runs so
                // focus lands back on the target cell instead of getting lost
                // during the popup's teardown.
                var ownerForm = _control.Value.FindForm();

                Action<int> insertWithFocusReturn = oneBasedIndex =>
                {
                    if (ownerForm != null && ownerForm.IsHandleCreated && !ownerForm.IsDisposed)
                        ownerForm.Activate();
                    instance.InsertTermByIndex(oneBasedIndex);
                };

                var popup = new TermLensPopupForm(
                    _control.Value, sourceText, insertWithFocusReturn, comments);

                _currentPopup = popup;
                popup.FormClosed += (s, e) =>
                {
                    if (_currentPopup == popup) _currentPopup = null;
                };

                popup.PositionNear(Cursor.Position);
                if (ownerForm != null)
                    popup.Show(ownerForm);
                else
                    popup.Show();
                // Show(owner) activates the popup – no need for an extra Activate().
            });
        }

        /// <summary>
        /// Called by TermLensPopupForm when the user presses "E" on a
        /// highlighted match. Opens the term-entry editor through the same
        /// code path as the docked panel's right-click "Edit Term…" menu –
        /// the popup snapshots the entry data before it disposes itself, so
        /// this just re-uses OnTermEditRequested with synthesized event args.
        /// </summary>
        public static void HandleEditCurrentTerm(TermEntry entry, IReadOnlyList<TermEntry> allEntries)
        {
            var instance = _currentInstance;
            if (instance == null || entry == null) return;
            instance.OnTermEditRequested(null, new TermEditEventArgs
            {
                Entry = entry,
                AllEntries = allEntries
            });
        }

        // ─────────────────────────────────────────────────────────────

        /// <summary>
        /// EditLens: start edit capture when the user has switched it on and the
        /// location is not synchronised. Off by default, and any failure here
        /// leaves capture off rather than surfacing to the translator.
        /// </summary>
        private void StartEditCapture()
        {
            try
            {
                if (_settings == null || !_settings.EditCapture) return;

                var refusal = Core.EditCapture.CapturePaths.RefusalReason();
                if (refusal != null)
                {
                    DiagnosticLog.Log("EditCapture", "not started: " + refusal);
                    return;
                }
                if (!Core.EditCapture.CapturePaths.EnsureDir()) return;

                var store = new Core.EditCapture.CaptureStore(Core.EditCapture.CapturePaths.DatabasePath);
                if (!store.Start()) { store.Dispose(); return; }

                _captureStore = store;
                _capture = new Core.EditCapture.CaptureController(store);
                _capture.Start(_editorController);
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.Log("EditCapture", "start failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>Stops capture and flushes the tail. Runs whether or not anything above threw.</summary>
        private void StopEditCapture()
        {
            try { _capture?.Dispose(); } catch { }
            try { _captureStore?.Dispose(); } catch { }
            _capture = null;
            _captureStore = null;
        }

        public override void Dispose()
        {
            StopEditCapture();

            // Save per-project settings before shutting down
            SaveCurrentProjectSettings();

            // Persist the dockable TermPicker pane's column widths (no-op when
            // the pane was never opened).
            try { TermPickerViewPart.SaveState(); } catch { }

            if (_currentInstance == this)
                _currentInstance = null;

            StopChordTimer();
            StopMultiTermConfigTimer();
            DisposeFallbackProviders();
            UnwireComments();   // 211

            if (_activeDocument != null)
            {
                _activeDocument.ActiveSegmentChanged -= OnActiveSegmentChanged;
                _activeDocument.ActiveFilePropertiesChanged -= OnActiveFilePropertiesChanged;
            }
            UnsubscribeSourceSelection();
            if (_selectionHighlightTimer != null)
            {
                _selectionHighlightTimer.Stop();
                _selectionHighlightTimer.Dispose();
                _selectionHighlightTimer = null;
            }

            if (_editorController != null)
                _editorController.ActiveDocumentChanged -= OnActiveDocumentChanged;

            // Unsubscribe everything wired to a static singleton in Initialize.
            // Without this, dead view-part instances stay reachable through the
            // singleton's invocation lists across document close/reopen cycles,
            // and every term-insert / right-click action gets dispatched to all
            // of them – i.e. the term gets inserted N times instead of once
            // (root cause of the v4.19.30 popup-double-insert bug, which the
            // popup fix sidestepped by skipping the bubble entirely; the docked
            // panel still went through this code path until now).
            //
            // IsValueCreated checks avoid forcing the Lazy<T> singletons into
            // existence here purely to call -= on something we never subscribed
            // to. The -= operator itself is a safe no-op when the delegate
            // isn't in the invocation list, so the early-return-on-unlicensed
            // path in Initialize doesn't need a parallel branch here.
            LicenseManager.Instance.LicenseStateChanged -= OnLicenseStateChanged;

            if (_mainPanel.IsValueCreated)
                _mainPanel.Value.SettingsRequested -= OnSettingsRequested;

            if (_control.IsValueCreated)
            {
                _control.Value.TermInsertRequested -= OnTermInsertRequested;
                _control.Value.TermEditRequested -= OnTermEditRequested;
                _control.Value.TermDeleteRequested -= OnTermDeleteRequested;
                _control.Value.TermNonTranslatableToggled -= OnTermNonTranslatableToggled;
                _control.Value.FontSizeChanged -= OnFontSizeChanged;
                _control.Value.RefreshRequested -= OnTermLensRefreshRequested; // v4.19.113
            }

            // v4.19.113: tear down the DB file watcher so we don't leak it
            // across document close/reopen cycles.
            try { TeardownTermbaseDbWatcher(); } catch { }

            base.Dispose();
        }

        // ─── Update checker dialog ──────────────────────────────────

        /// <summary>
        /// Shows the one-time usage statistics opt-in dialog if the user hasn't
        /// been asked yet, through the shared startup-notice queue.
        /// </summary>
        private void ShowUsageStatisticsOptIn(TermLensControl ctrl)
        {
            // Read-only: the shared instance is already current.
            var settings = SettingsService.Current;
            // Use the v2 flag so users who answered the old opt-in dialog get
            // shown the rewritten (informational, default-on) dialog once.
            if (settings.UsageStatisticsAskedV2)
                return;

            Core.StartupNotices.Enqueue(ctrl, "usage-statistics", owner =>
            {
                using (var dlg = new UsageStatisticsDialog())
                {
                    var result = Core.StartupNotices.ShowOwned(dlg, owner);
                    settings.UsageStatisticsAsked = true;
                    settings.UsageStatisticsAskedV2 = true;
                    // Default-on: anything except an explicit "Turn it off"
                    // (DialogResult.No) is treated as keeping stats enabled.
                    // This covers Yes, Enter, Esc, and the X-close button.
                    settings.UsageStatisticsEnabled = (result != DialogResult.No);
                    if (settings.UsageStatisticsEnabled && string.IsNullOrEmpty(settings.UsageStatisticsId))
                        settings.UsageStatisticsId = Guid.NewGuid().ToString("D");
                    settings.Save();

                    // Sync the choice into the ViewPart's live _settings so the
                    // settings form shows the correct checkbox state without
                    // needing a Trados restart.
                    if (_settings != null)
                    {
                        _settings.UsageStatisticsAsked   = settings.UsageStatisticsAsked;
                        _settings.UsageStatisticsAskedV2 = settings.UsageStatisticsAskedV2;
                        _settings.UsageStatisticsEnabled = settings.UsageStatisticsEnabled;
                        _settings.UsageStatisticsId      = settings.UsageStatisticsId;
                    }

                    // If they opted in, send the first ping now
                    if (settings.UsageStatisticsEnabled)
                    {
                        System.Threading.Tasks.Task.Run(async () =>
                        {
                            try { await UsageStatistics.SendPingAsync(); } catch { }
                        });
                    }
                }
            });
        }

        /// <summary>
        /// Shows the one-question dev survey (issue #43) if the worker has an
        /// active question this user hasn't answered or dismissed. Non-blocking,
        /// fails silent, and never nags: a question is re-asked on at most 3
        /// startups until answered, and "Don't ask again" ends surveys for good.
        /// Anonymous — only the existing usage-stats UUID and a coarse licence
        /// tier are sent.
        ///
        /// Everything persistent here lives in <see cref="Settings.SurveyState"/>,
        /// not in settings.json. That file is written back wholesale from ~29 call
        /// sites by holders of a startup copy, which erased the record of an
        /// answered survey often enough for one user to report the same question
        /// three times across three builds (issue #55).
        /// </summary>
        private void ShowSurveyPrompt(TermLensControl ctrl)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    if (Settings.SurveyState.IsOptedOut()) return;

                    var survey = await SurveyClient.GetActiveSurveyAsync("trados");
                    if (survey == null) return;

                    if (Settings.SurveyState.HasBeenAnswered(survey.SurveyId)) return;

                    // Re-ask at most 3 startups until answered / dismissed.
                    int shown = Settings.SurveyState.ShownCount(survey.SurveyId);
                    if (shown >= Settings.SurveyState.MaxImpressions) return;

                    // Record the impression now, so an unanswered close still
                    // counts toward the cap.
                    Settings.SurveyState.RecordShown(survey.SurveyId);

                    Core.StartupNotices.Enqueue(ctrl, "survey", owner =>
                    {
                        using (var dlg = new SurveyDialog(survey.Question, survey.YesLabel, survey.NoLabel, survey.Kind))
                        {
                            Core.StartupNotices.ShowOwned(dlg, owner);

                            var answer = dlg.Answer;               // yes | no | answered | ignored
                            var comment = dlg.Comment;
                            var dontAsk = dlg.DontAskAgain;
                            bool answered = (answer == "yes" || answer == "no" || answer == "answered");

                            // "Don't ask again" carries no qualifier on the
                            // checkbox, so it retires the whole survey mechanism
                            // rather than this one question — which is what a user
                            // who ticks it has asked for. Previously the next
                            // question published simply asked them again.
                            if (dontAsk) Settings.SurveyState.OptOut();

                            // This question is finished with once answered or
                            // shown its full allowance.
                            if (answered || (shown + 1) >= Settings.SurveyState.MaxImpressions)
                                Settings.SurveyState.MarkAnswered(survey.SurveyId);

                            // Ensure an anonymous id exists. Reuse the usage-stats
                            // UUID — it's just a random id, not tied to the stats
                            // opt-in — generating one here if the user never opted
                            // in. This one field does still live in settings.json;
                            // losing it costs nothing but a new random id.
                            SettingsService.UpdateIf(s =>
                            {
                                if (!string.IsNullOrEmpty(s.UsageStatisticsId)) return false;
                                s.UsageStatisticsId = Guid.NewGuid().ToString("D");
                                return true;
                            });

                            // Send a response when they actually answered, or when
                            // they closed it but left a comment worth capturing.
                            if (answered || !string.IsNullOrEmpty(comment))
                            {
                                var response = new SurveyResponse
                                {
                                    SurveyId = survey.SurveyId,
                                    AnonymousId = SettingsService.Current.UsageStatisticsId,
                                    Answer = answered ? answer : "ignored",
                                    Text = comment ?? "",
                                    Tier = SurveyTierString(),
                                    Product = "trados",
                                    PluginVersion = UpdateChecker.GetCurrentVersion() ?? "unknown",
                                };
                                System.Threading.Tasks.Task.Run(async () =>
                                {
                                    try { await SurveyClient.SendResponseAsync(response); } catch { }
                                });
                            }
                        }
                    });
                }
                catch
                {
                    // Silent – the survey must never disrupt startup.
                }
            });
        }

        /// <summary>
        /// One-off in-app notice pointing users who currently have SuperMemory
        /// enabled at the SuperMemory's-future Discussions post (#245). Targeted
        /// specifically at that population – it is the one group who actually
        /// cares whether the feature is being reworked, and the one group least
        /// likely to stumble on a GitHub Discussion on their own. Shown at most
        /// once, ever, no server round-trip, no re-ask logic: closing it by any
        /// means marks <see cref="AnnouncementId"/> as shown for good.
        ///
        /// Update <see cref="AnnouncementId"/>/<see cref="AnnouncementMessage"/>/
        /// <see cref="AnnouncementUrl"/> (or copy this method) for the next
        /// one-off notice rather than growing a general announcement system –
        /// there is no evidence yet this needs to be more than "one static
        /// message with a link", and building for that now would be exactly the
        /// kind of premature generality this whole redesign is reacting against.
        /// </summary>
        private const string AnnouncementId = "supermemory-future-2026-07";
        private const string AnnouncementUrl = "https://github.com/orgs/Supervertaler/discussions/245";

        private void ShowSuperMemoryAnnouncement(TermLensControl ctrl)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var settings = SettingsService.Current;

                    // Targeting: only translators who currently have SuperMemory
                    // switched on. Everyone else has no reason to see this.
                    if (settings.AiSettings?.IncludeSuperMemoryContext != true)
                        return;

                    if (Settings.AnnouncementState.HasBeenShown(AnnouncementId))
                        return;

                    // Record the impression before showing it: closing via Esc/X
                    // still counts, matching the "shown at most once" contract.
                    //
                    // Written to its own file, NOT settings.json. This used to do
                    // a load-mutate-save of the whole settings file, which loses
                    // the flag whenever another holder of a stale settings object
                    // saves afterwards - and AiAssistantViewPart caches one from
                    // startup and saves it on bank switches, prompt changes and
                    // chat turns. The result was an announcement that reappeared
                    // on some restarts and not others, depending on what the user
                    // happened to do that session. See AnnouncementState.
                    Settings.AnnouncementState.MarkShown(AnnouncementId);

                    Core.StartupNotices.Enqueue(ctrl, "announcement", owner =>
                    {
                        using (var dlg = new AnnouncementDialog(
                            introText: "A quick heads-up about SuperMemory.",
                            messageText: "I've been testing whether SuperMemory's memory banks actually " +
                                "improve translations, and I want to share what I found – and what I'm " +
                                "considering building instead – before I change anything.",
                            linkUrl: AnnouncementUrl,
                            linkLabel: "Read the full post →"))
                        {
                            Core.StartupNotices.ShowOwned(dlg, owner);
                        }
                    });
                }
                catch
                {
                    // Silent – an announcement must never disrupt startup.
                }
            });
        }

        /// <summary>Coarse, non-identifying licence tier for a survey response.</summary>
        private static string SurveyTierString()
        {
            try
            {
                switch (LicenseManager.Instance.CurrentTier)
                {
                    case LicenseTier.Trial: return "trial";
                    case LicenseTier.None: return "unlicensed";
                    case LicenseTier.Unknown: return "unknown";
                    default: return "licensed"; // Licensed + legacy paid tiers
                }
            }
            catch { return "unknown"; }
        }

        /// <param name="signedCopy">The App Store holds the version already running,
        /// and this copy is unsigned (UpdateChecker.Classify): offered as the signed
        /// copy rather than as a new version. Installing works the same way.</param>
        private void ShowUpdateDialog(string newVersion, string releaseUrl, string pluginDownloadUrl,
            IWin32Window owner = null, bool signedCopy = false)
        {
            var currentVersion = UpdateChecker.GetCurrentVersion();
            // Installs in place of the package this copy was unpacked from - the
            // right Studio, scope and file name - so it needs to know which that is.
            var install = UpdateChecker.RunningInstall();
            bool canOneClick = !string.IsNullOrEmpty(pluginDownloadUrl) && install != null;

            using (var form = new Form())
            {
                form.Text = signedCopy ? "Signed Copy Available" : "Update Available";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.Size = new System.Drawing.Size(440, 260);
                form.Font = new System.Drawing.Font("Segoe UI", 9f);

                var lbl = new Label
                {
                    Text = signedCopy
                        ? $"RWS has now published the signed copy of your version.\n\n" +
                          $"Version:   v{newVersion}\n" +
                          $"Your copy came before RWS approval and is not signed."
                        : $"A new version of Supervertaler for Trados is available.\n\n" +
                          $"Latest version:   v{newVersion}\n" +
                          $"Your version:      v{currentVersion}",
                    Location = new System.Drawing.Point(16, 16),
                    Size = new System.Drawing.Size(400, 80),
                    AutoSize = false
                };

                // Status label – used to show download progress / success
                var lblStatus = new Label
                {
                    Text = "",
                    Location = new System.Drawing.Point(16, 96),
                    Size = new System.Drawing.Size(400, 18),
                    ForeColor = System.Drawing.SystemColors.GrayText,
                    AutoSize = false,
                    Visible = false
                };

                // Link to open the Unpacked plugins folder – fallback for
                // Mac/Parallels users or if automatic install fails. The folder
                // this copy runs from, so the right Studio and install scope.
                var unpackedPath = install != null ? System.IO.Path.GetDirectoryName(install.UnpackedDir) : null;
                var lnkFolder = new LinkLabel
                {
                    Text = "Open Plugins folder (manual install)",
                    Location = new System.Drawing.Point(16, 118),
                    Size = new System.Drawing.Size(400, 18),
                    AutoSize = false,
                    Visible = unpackedPath != null
                };
                lnkFolder.LinkClicked += (s, ev) =>
                {
                    try
                    {
                        if (System.IO.Directory.Exists(unpackedPath))
                            System.Diagnostics.Process.Start("explorer.exe", unpackedPath);
                        else
                            System.Diagnostics.Process.Start("explorer.exe",
                                System.IO.Path.GetDirectoryName(unpackedPath));
                    }
                    catch { }
                };

                // Everything released since the installed version, not just the
                // offered release: releaseUrl (its GitHub page) is kept for the
                // Download fallbacks below, since it explains where to install.
                var lnkNotes = new LinkLabel
                {
                    Text = "What's new since your version?",
                    Location = new System.Drawing.Point(16, 140),
                    Size = new System.Drawing.Size(400, 18),
                    AutoSize = false,
                    Visible = !signedCopy   // the same version: nothing is new
                };
                lnkNotes.LinkClicked += (s, ev) =>
                {
                    try { System.Diagnostics.Process.Start(UpdateChecker.ChangelogUrl(currentVersion)); }
                    catch { }
                };

                var btnInstall = new Button
                {
                    Text = canOneClick ? "Install Update" : "Download",
                    DialogResult = DialogResult.None, // handled manually for one-click
                    Location = new System.Drawing.Point(16, 172),
                    Width = 120,
                    Height = 30,
                    FlatStyle = FlatStyle.System
                };

                var btnSkip = new Button
                {
                    Text = "Not Now",
                    DialogResult = DialogResult.Ignore,
                    Location = new System.Drawing.Point(144, 172),
                    Width = 130,
                    Height = 30,
                    FlatStyle = FlatStyle.System
                };

                var btnLater = new Button
                {
                    Text = "Remind Me Later",
                    DialogResult = DialogResult.Cancel,
                    Location = new System.Drawing.Point(282, 172),
                    Width = 130,
                    Height = 30,
                    FlatStyle = FlatStyle.System
                };

                btnInstall.Click += async (s, ev) =>
                {
                    if (!canOneClick)
                    {
                        // Fallback: open the release page in the browser
                        try { System.Diagnostics.Process.Start(releaseUrl); }
                        catch { }
                        form.DialogResult = DialogResult.Yes;
                        return;
                    }

                    // A user who may not replace the package - anyone but the
                    // administrator on a "for all users" install - is told who
                    // can, instead of a failed download and a web page.
                    void ExplainNotAllowed()
                    {
                        lblStatus.Visible = true;
                        lblStatus.ForeColor = System.Drawing.SystemColors.GrayText;
                        lblStatus.Text = install.AllUsers ? "Installed for all users – ask your administrator." : "This update cannot be installed from here.";
                        btnInstall.Enabled = false;
                        btnSkip.Enabled = true;
                        btnLater.Enabled = true;
                        MessageBox.Show(form,
                            install.AllUsers
                                ? "Supervertaler is installed for all users of this computer, so updates are installed by " +
                                  "whoever looks after it – usually your IT administrator.\n\n" +
                                  $"Please ask them to install version {newVersion}. Everyone gets it the next time they " +
                                  "start Trados Studio."
                                : "Supervertaler cannot replace its own plugin file:\n" + install.PackagePath + "\n\n" +
                                  $"Please install version {newVersion} from the RWS App Store in Trados Studio instead " +
                                  "(Add-Ins → RWS App Store).",
                            "Update Available", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }

                    if (!UpdateChecker.CanReplace(install.PackagePath))
                    {
                        ExplainNotAllowed();
                        return;
                    }

                    // One-click install: download, clean up, prompt restart
                    btnInstall.Enabled = false;
                    btnSkip.Enabled = false;
                    btnLater.Enabled = false;
                    lblStatus.Visible = true;
                    lblStatus.Text = "Downloading update...";

                    var downloadPath = install.PackagePath + ".download";
                    try
                    {
                        // 1. Download beside the package, then swap it in: the
                        // package this copy came from, so the same Studio, scope
                        // and file name (a second copy under another name would
                        // load the plugin twice). Downloading straight over it
                        // left a truncated package behind when a download failed.
                        System.IO.Directory.CreateDirectory(install.PackagesDir);
                        await UpdateChecker.DownloadFileAsync(pluginDownloadUrl, downloadPath);
                        if (System.IO.File.Exists(install.PackagePath))
                            System.IO.File.Replace(downloadPath, install.PackagePath, null);
                        else
                            System.IO.File.Move(downloadPath, install.PackagePath);

                        // 2. Rename current Unpacked folder to .old so Trados
                        //    re-extracts from the new package on next start
                        lblStatus.Text = "Preparing update...";
                        var unpackedDir = install.UnpackedDir;
                        var oldDir = unpackedDir + ".old";

                        // Clean up any leftover .old folder from a previous update
                        if (System.IO.Directory.Exists(oldDir))
                        {
                            try { System.IO.Directory.Delete(oldDir, true); } catch { }
                        }

                        // Rename current folder – Windows allows this even with
                        // locked DLLs, the files stay accessible via open handles
                        if (System.IO.Directory.Exists(unpackedDir))
                        {
                            try { System.IO.Directory.Move(unpackedDir, oldDir); } catch { }
                        }

                        // 3. Done – auto-restart Trados
                        lblStatus.ForeColor = System.Drawing.Color.FromArgb(0, 128, 0);
                        lblStatus.Text = "Update installed successfully.";
                        lnkFolder.Visible = false;
                        lnkNotes.Visible = false;

                        var restartResult = MessageBox.Show(
                            $"Supervertaler for Trados v{newVersion} has been installed.\n\n" +
                            "Trados Studio needs to restart to load the new version.\n" +
                            "Restart now?",
                            "Update Installed",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Information);

                        if (restartResult == DialogResult.Yes)
                        {
                            // Find and launch Trados executable, then close current instance
                            try
                            {
                                var tradosExe = FindTradosExecutable();
                                if (tradosExe != null)
                                {
                                    // Launch a cmd process that waits for the current Trados
                                    // to fully exit before starting the new instance.
                                    // This prevents the race condition of two instances running.
                                    var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                                    var cmd = $"/c taskkill /PID {pid} /F >nul 2>&1 & " +
                                              $"ping -n 3 127.0.0.1 >nul 2>&1 & " +
                                              $"\"{tradosExe}\"";
                                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                    {
                                        FileName = "cmd.exe",
                                        Arguments = cmd,
                                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                                        CreateNoWindow = true
                                    });
                                    form.DialogResult = DialogResult.Yes;
                                    // Exit immediately – cmd will wait, then relaunch
                                    System.Threading.SynchronizationContext.Current?.Post(_ =>
                                    {
                                        System.Windows.Forms.Application.Exit();
                                    }, null);
                                }
                                else
                                {
                                    MessageBox.Show(
                                        "Could not find Trados Studio executable.\n" +
                                        "Please close and restart Trados Studio manually.",
                                        "Restart",
                                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                                    form.DialogResult = DialogResult.Yes;
                                }
                            }
                            catch
                            {
                                MessageBox.Show(
                                    "Could not restart Trados Studio automatically.\n" +
                                    "Please close and restart Trados Studio manually.",
                                    "Restart",
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                                form.DialogResult = DialogResult.Yes;
                            }
                        }
                        else
                        {
                            form.DialogResult = DialogResult.Yes;
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Refused after all (the check above opens the package,
                        // the swap also needs the folder): same answer.
                        ExplainNotAllowed();
                    }
                    catch (Exception ex)
                    {
                        // Download failed – fall back to opening the release page
                        Core.DiagnosticLog.Log("UpdateChecker", "One-click update failed: " + ex.Message);
                        lblStatus.ForeColor = System.Drawing.Color.FromArgb(192, 0, 0);
                        lblStatus.Text = "Download failed. Opening release page instead...";
                        btnInstall.Enabled = true;
                        btnSkip.Enabled = true;
                        btnLater.Enabled = true;

                        try { System.Diagnostics.Process.Start(releaseUrl); }
                        catch { }
                    }
                    finally
                    {
                        // A failed or refused download leaves no half-written file.
                        try { if (System.IO.File.Exists(downloadPath)) System.IO.File.Delete(downloadPath); } catch { }
                    }
                };

                form.Controls.AddRange(new Control[] { lbl, lblStatus, lnkFolder, lnkNotes, btnInstall, btnSkip, btnLater });
                form.AcceptButton = btnInstall;
                form.CancelButton = btnLater;

                var result = Core.StartupNotices.ShowOwned(form, owner);

                if (result == DialogResult.Ignore)
                {
                    // "Not now" = quiet for a week, regardless of version.
                    // Skipping a single version stopped working once releases
                    // became frequent: the next build is a different version,
                    // so the dialog came back the next day.
                    SettingsService.Update(s => s.SnoozeUpdatePrompts());
                }
                // Remind Me Later – do nothing, will check again next session
            }
        }

        /// <summary>
        /// Locates the Trados Studio executable. Tries the running process first,
        /// then falls back to common install paths.
        /// </summary>
        private static string FindTradosExecutable()
        {
            // Try to find it from the currently running process
            try
            {
                foreach (var proc in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        if (proc.ProcessName.IndexOf("SDLTradosStudio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            proc.ProcessName.IndexOf("TradosStudio", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var path = proc.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                                return path;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // Fallback: well-known install paths
            var candidates = new[]
            {
                @"C:\Program Files (x86)\Trados\Trados Studio\Studio18\SDLTradosStudio.exe",
                @"C:\Program Files\Trados\Trados Studio\Studio18\SDLTradosStudio.exe",
            };

            foreach (var path in candidates)
            {
                if (System.IO.File.Exists(path))
                    return path;
            }

            return null;
        }

    }
}
