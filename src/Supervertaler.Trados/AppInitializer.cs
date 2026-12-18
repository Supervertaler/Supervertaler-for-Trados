using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi;
using Sdl.Desktop.IntegrationApi.Extensions;
using Sdl.TranslationStudioAutomation.IntegrationApi;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Runs before any ViewPart is instantiated.
    ///
    ///  1. Pre-loads e_sqlite3.dll (the native SQLite library used by
    ///     SQLitePCLRaw / Microsoft.Data.Sqlite) by full path so that
    ///     Windows finds it before any other copy on the DLL search path.
    ///
    ///  2. Registers an AssemblyResolve handler so all managed DLLs we ship
    ///     (Microsoft.Data.Sqlite, SQLitePCLRaw, System.Memory, etc.) are
    ///     resolved from our plugin directory.  Trados Studio ships older
    ///     versions of several System.* polyfill DLLs; our handler ensures
    ///     Microsoft.Data.Sqlite gets the versions it was compiled against.
    /// </summary>
    [ApplicationInitializer]
    public class AppInitializer : IApplicationInitializer
    {
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibrary(string fileName);

        public void Execute()
        {
            // Install global crash handlers FIRST, so any fatal/unhandled exception
            // from here on is captured to the diagnostic log even when verbose
            // diagnostic logging is switched off. A silent, no-dialog crash with an
            // empty log is otherwise impossible to diagnose.
            InstallCrashHandlers();

            // Capture the UI thread and a handle-backed marshalling target while
            // we are demonstrably ON that thread. Bridge (MCP) requests arrive on
            // HttpListener threads and must marshal Studio API calls here; they
            // cannot rely on a panel's Control.InvokeRequired, which lies
            // (returns false) until that panel's handle exists. See Core/UiThread.
            Core.UiThread.Install();

            // Supervertaler for Trados keeps its prompts in prompt_library_Trados, beside
            // the folder all products used to share (21-22 Nov 2026). Said before
            // anything reads a prompt; it touches no disk.
            Supervertaler.Core.SupervertalerPaths.SetProduct("Trados");

            try
            {
                Core.DiagnosticLog.WriteAlways("Startup",
                    "Supervertaler for Trados v" + (UpdateChecker.GetCurrentVersion() ?? "?") + " starting.");
            }
            catch { }

            // Check for stale Unpacked folder (user installed a newer .sdlplugin
            // but Trados didn't re-extract).  If detected, rename the old folder
            // and prompt for restart.
            if (HandlePendingUpdate())
                return;

            // A copy of this Studio still running without a window holds the plugin
            // folders, so the next update can't finish (two users, 23-24 Nov 2026).
            // Checked once, a little after startup, and only said, never acted on.
            ScheduleHiddenStudioCheck();

            // The first start with its own prompt library carries over a pre-release
            // prompt_library\Trados if there is one, then copies the prompts meant
            // for Trados from the shared folder (once; see ProductPromptLibrary).
            // Done here, before any panel opens, so the copy happens at a known
            // moment and its outcome is logged. Never fatal: the library opens
            // either way.
            try
            {
                var promptDir = Supervertaler.Core.SupervertalerPaths.PromptLibraryDir;
                var copy = Supervertaler.Core.ProductPromptLibrary.LastResult;
                if (copy != null)
                {
                    Core.DiagnosticLog.WriteAlways("Prompts",
                        "Own prompt library " + promptDir + ": " + copy +
                        (copy.Failed.Count > 0 ? ". Failed: " + string.Join(" | ", copy.Failed) : ""));
                }
            }
            catch (Exception ex)
            {
                try { Core.DiagnosticLog.WriteAlways("Prompts", "Own prompt library not set up: " + ex.Message); } catch { }
            }

            // Enable TLS 1.2+ for HTTPS API calls (OpenAI, Anthropic, Google)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            // #115: encrypt any API key still sitting in settings.json as plain
            // text. One-way and idempotent, and UpdateIf saves only when it
            // actually changed something - so this is a no-op on every startup
            // after the first.
            //
            // Deliberately non-fatal. If DPAPI is unavailable the keys keep
            // working from the plaintext field and we try again next time; a
            // failure here must never stop the plugin loading.
            try
            {
                if (SettingsService.UpdateIf(s =>
                        s.AiSettings != null
                        && s.AiSettings.ApiKeys != null
                        && s.AiSettings.ApiKeys.MigrateToProtected()))
                {
                    Core.DiagnosticLog.WriteAlways("Startup",
                        "API keys migrated to encrypted storage (DPAPI, issue #115).");
                }
            }
            catch { }

            // A provider's refusal is shown in plain words; its status, error type
            // and request id go to the diagnostic log (never the body or a key).
            try { Supervertaler.Core.ProviderErrorMessage.Log = line => DiagnosticLog.WriteAlways("AI", line); } catch { }

            // Record token usage for EVERY AI call, independent of the Assistant
            // pane. The pane's own handler only updates the Reports-tab UI now, so
            // usage logging works even if the pane is never opened this session.
            try { UsageLogger.EnsureSubscribed(); } catch { }
            // Lines the team folder missed (it was offline, or Studio closed
            // first) are added now, on a thread of their own.
            try { TeamUsageLog.Signal(); } catch { }
            // A trial check-in after the session's first AI request (TrialAiUse).
            try { LlmClient.PromptCompleted += (s, e) => Licensing.LicenseManager.Instance.NoteAiRequest(e); } catch { }
            // The running cost in the Reports tab (item 7, 198). After the usage
            // logger, so a call is in the log before the tab is told about it.
            try { SessionCost.EnsureSubscribed(); } catch { }
            // #98: the prompt/response log on disk, same global-subscriber shape.
            try { PromptFileLogger.EnsureSubscribed(); } catch { }

            // Execute runs on the UI thread (it shows WinForms dialogs), so this is
            // a good place to record the context startup notices are marshalled on
            // when they have no pane handle to go through. Idempotent; the TermLens
            // ViewPart captures it too, whichever runs first.
            try { Core.StartupNotices.CaptureUiContext(); } catch { }

            // Sample the Trados main window now, while ours is the only plugin
            // code running and none of our forms exist yet. SuperSearch's embedded
            // web window is owned by it, which is what keeps that window above
            // Trados instead of sinking behind it.
            try { Core.ForegroundWindow.CaptureHostMainWindow(); } catch { }

            // Load the AI Assistant and TermLens panes independent of their
            // layout. Both live in ViewParts, which Trados instantiates lazily only
            // when the pane is first activated – so a user who never opens them
            // would have no Editor-side MCP tools and no terminology in any AI
            // prompt (issue #56). Here we force both controllers to load, which
            // runs their Initialize() regardless of layout. (The bridge itself no
            // longer depends on this: it is started at the end of Execute. Until
            // the AI Assistant pane is up - in Studio 2022 not before a document
            // is opened - its Editor tools answer "open a document first".)
            try { EnsureBridgeViewPartLoads(); } catch { }

            // Order matters:
            // 1. AssemblyResolve first - so managed SQLitePCLRaw DLLs can be found
            // 2. PreloadNativeSQLite - pins e_sqlite3.dll in the Windows module table
            // 3. Explicit Batteries init - ensures the provider is set up before
            //    any SqliteConnection is created (its static constructor does the
            //    same, but by that point the native DLL search may have already failed
            //    on non-standard environments like Windows on ARM / Parallels)
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
            PreloadNativeSQLite();

            // Call SQLitePCL.Batteries_V2.Init() via reflection (no compile-time
            // dependency on the transitive package).
            //
            // The TYPE LIVES IN THE `SQLitePCL` NAMESPACE, not `SQLitePCLRaw`.
            // The package name and the namespace differ — easy to get wrong.
            // Init() loads e_sqlite3, calls Setup on the dynamic_cdecl provider,
            // and calls raw.SetProvider in one shot — everything Microsoft.Data.Sqlite
            // needs before its first Open(). Under Studio 2024 (x86) this Init()
            // call silently no-op'd because of the wrong namespace, but some other
            // Trados-loaded assembly transitively triggered SQLite init. Studio 2026
            // (x64) doesn't have that lucky side-effect, so the typo surfaced.
            // SQLite provider registration via reflection. CRITICAL: load
            // SQLitePCLRaw.batteries_v2 by ABSOLUTE PATH from the plugin folder, not
            // by short name. Assembly.Load("SQLitePCLRaw.batteries_v2") returns
            // whatever Trados already has loaded (Studio 2026 has its own SQLitePCL
            // 2.1.2 loaded by startup), but Microsoft.Data.Sqlite is bound via our
            // AssemblyResolve handler to OUR plugin-folder SQLitePCLRaw copy.
            // Calling Batteries_V2.Init() on Trados's instance sets the provider on
            // Trados's `raw` static state — invisible to our Microsoft.Data.Sqlite,
            // which then errors with "You need to call SQLitePCL.raw.SetProvider()".
            // LoadFrom() with the explicit plugin path forces our instance, so Init()
            // runs against the SAME core SQLitePCLRaw that Microsoft.Data.Sqlite uses.
            //
            // The namespace is "SQLitePCL.Batteries_V2" — NOT "SQLitePCLRaw.Batteries_V2".
            // Easy trap: the NuGet package is SQLitePCLRaw.* but the classes live in
            // the SQLitePCL namespace.
            try
            {
                var pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                var batteriesPath = Path.Combine(pluginDir, "SQLitePCLRaw.batteries_v2.dll");
                if (File.Exists(batteriesPath))
                {
                    // Pre-load our SQLitePCLRaw.core so Init's typeref to `raw` resolves
                    // to the same instance Microsoft.Data.Sqlite ends up using.
                    var corePath = Path.Combine(pluginDir, "SQLitePCLRaw.core.dll");
                    if (File.Exists(corePath))
                        Assembly.LoadFrom(corePath);

                    var asm = Assembly.LoadFrom(batteriesPath);
                    var type = asm?.GetType("SQLitePCL.Batteries_V2");
                    var init = type?.GetMethod("Init", BindingFlags.Public | BindingFlags.Static);
                    init?.Invoke(null, null);
                }
            }
            catch
            {
                // SqliteConnection.Open() will surface a descriptive error if the
                // provider truly isn't registered.
            }

            // First-run setup: show folder-selection dialog when no config.json exists yet
            if (UserDataPath.NeedsFirstRunSetup)
            {
                using (var dlg = new SetupDialog())
                    ShowAtStartup(dlg);
                // If the user cancelled, SetRoot was never called; Root falls back to
                // ~/Supervertaler/ which is the correct default anyway.
            }

            // One-time migration from %LocalAppData%\Supervertaler.Trados\ -> new location
            UserDataPath.MigrateIfNeeded();

            // Multi-memory-bank migration: if a legacy single-bank folder exists and
            // the new memory-banks/ root does not, ask the user to name their existing
            // bank so it can be moved into the new layout. Silently skipped on fresh
            // installs or installations that already use the multi-bank layout (e.g.
            // because the Python Supervertaler Assistant migrated first).
            MigrateLegacyMemoryBankIfNeeded();

            // The shared memory bank, so nobody has to make the folder by hand
            // (see UserDataPath.EnsureSharedMemoryBank). After the migration
            // above, which it must not pre-empt. File work, possibly on a team
            // folder on a network share, so in the background: Studio's start
            // must not wait on it.
            System.Threading.Tasks.Task.Run(() => UserDataPath.EnsureSharedMemoryBank());

            // Initialize licensing - loads cached state, triggers background validation
            LicenseManager.Instance.InitializeAsync();

            // Start the Supervertaler bridge (MCP / Workbench) now, in every Studio
            // version, with no document open: the tools that need no Editor (list
            // projects/templates/banks, create/open project) must work straight
            // away, and in Studio 2022 the AI Assistant pane - which used to start
            // the bridge - does not exist until a document is opened. Last in
            // Execute: it needs the data folder (first-run setup, migration) and
            // the licence state above. Opens a localhost port and writes the
            // handshake, milliseconds. Never throws; a failure is logged once and
            // Studio carries on without a bridge. See AiAssistantViewPart.Bridge.cs.
            AiAssistantViewPart.EnsureBridgeStarted("studio-startup");
        }

        // ── Windows shown during Execute ─────────────────────────────

        /// <summary>
        /// Shows a modal from <see cref="Execute"/>, which runs while Studio's
        /// splash says "Start extensions are being executed...". Studio's main
        /// window does not exist yet, so the dialog has no owner, and our
        /// dialogs set ShowInTaskbar = false: one that opens behind the splash
        /// leaves Studio looking hung, with nothing on screen or in the taskbar
        /// to click. A user reported exactly that hang right after installing,
        /// which is when SetupDialog appears. So these are in the taskbar and
        /// on top for as long as they are open. The later notices had the same
        /// problem (issue #54, StartupNotices.ShowOwned), but their brief
        /// TopMost flip is not enough here: a window that drops TopMost goes
        /// back beneath a topmost splash.
        /// </summary>
        private static DialogResult ShowAtStartup(Form dlg)
        {
            dlg.ShowInTaskbar = true;
            dlg.TopMost = true;
            dlg.Shown += (s, e) => { try { dlg.Activate(); } catch { } };
            return dlg.ShowDialog();
        }

        /// <summary>
        /// A message box from <see cref="Execute"/>, kept above the splash the
        /// same way (see <see cref="ShowAtStartup"/>): owned by an invisible
        /// topmost window, since a window owned by a topmost one is topmost too.
        /// The owner sits at the centre of the screen, fully transparent: a
        /// message box is centred on its owner, so an owner parked off-screen
        /// would take the message off-screen with it.
        /// </summary>
        // Held so the one-shot timer isn't collected before it fires; released when it has.
        private static System.Threading.Timer _hiddenStudioTimer;

        /// <summary>
        /// Once per Studio session, <see cref="HiddenStudioCheck.DelaySeconds"/> after
        /// startup: if another copy of this Studio runs without a window, log it and tell
        /// the user (see <see cref="HiddenStudioCheck"/>). Never throws, never ends a
        /// process: closing it is the user's decision.
        /// </summary>
        private static void ScheduleHiddenStudioCheck()
        {
            try
            {
                if (_hiddenStudioTimer != null) return;
                _hiddenStudioTimer = new System.Threading.Timer(_ =>
                {
                    try
                    {
                        int ownId;
                        using (var self = System.Diagnostics.Process.GetCurrentProcess()) ownId = self.Id;
                        var hidden = HiddenStudioCheck.FindHidden(
                            ownId, HiddenStudioCheck.OwnPath(), HiddenStudioCheck.Snapshot());
                        var text = HiddenStudioCheck.Message(hidden);
                        if (text == null) return;
                        DiagnosticLog.WriteAlways("Startup", "Studio running in the background without a window: process "
                            + string.Join(", ", hidden.ConvertAll(p => p.Id.ToString())) + ". User told.");
                        // Only through the UI thread: a message box from a timer thread could open behind Studio.
                        if (!UiThread.IsAvailable) return;
                        UiThread.Invoke(() => MessageAtStartup(text,
                            "Supervertaler - Trados Studio running in the background", MessageBoxIcon.Warning));
                    }
                    catch (Exception ex)
                    {
                        try { DiagnosticLog.WriteAlways("Startup", "Background-Studio check failed: " + ex.Message); } catch { }
                    }
                    finally
                    {
                        var t = _hiddenStudioTimer;
                        _hiddenStudioTimer = null;
                        try { t?.Dispose(); } catch { }
                    }
                }, null, HiddenStudioCheck.DelaySeconds * 1000, System.Threading.Timeout.Infinite);
            }
            catch { }
        }

        private static void MessageAtStartup(string text, string caption, MessageBoxIcon icon)
        {
            using (var owner = new Form
            {
                TopMost = true,
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterScreen,
                Size = new System.Drawing.Size(1, 1),
                Opacity = 0
            })
            {
                owner.Show();
                MessageBox.Show(owner, text, caption, MessageBoxButtons.OK, icon);
            }
        }

        // ── Global crash handlers ────────────────────────────────────

        private static bool _crashHandlersInstalled;
        private static bool _bridgeLoaderArmed;

        private static System.Threading.Timer _bridgeLoaderTimer;
        private static int _bridgeLoaderTicks;
        private static bool _bridgeHooked;

        /// <summary>
        /// Ensures AiAssistantViewPart (which hosts the Supervertaler bridge) is
        /// instantiated once a document is open, independent of whether the user
        /// ever activates the Assistant pane.
        ///
        /// v1 used WinForms Application.Idle, which never fires in Studio's WPF
        /// message loop, so it was a no-op. This version captures the UI-thread
        /// SynchronizationContext here (Execute runs on the UI thread – it shows
        /// WinForms dialogs), then polls from a background timer that hops onto
        /// that context each tick until the EditorController exists. Once it does,
        /// it subscribes to ActiveDocumentChanged and, on document-open (or
        /// immediately if one is already open), calls AiAssistantViewPart's public
        /// EnsureInitialized(). NOTE: GetController returns an *uninitialised*
        /// controller – Trados only runs Initialize() when the pane is shown – so
        /// forcing init explicitly is required; merely retrieving it does nothing.
        /// Everything is idempotent and logged so a failed run tells us where it
        /// stalled. Verified: bridge now starts with no pane activation.
        ///
        /// The editor controller and both panes come from <see cref="Core.StudioEditor"/>,
        /// never from GetController directly. This runs before Studio has shown its
        /// Editor view, and until 20.204 it got the panes by first asking for the
        /// EditorController, which made Studio set that view up half-way: Studio then
        /// failed to open the session's first document whenever it reported
        /// file-parsing messages. The two panes' Initialize methods get the editor
        /// controller the same way, for the same reason.
        /// </summary>
        private static void EnsureBridgeViewPartLoads()
        {
            if (_bridgeLoaderArmed) return;
            _bridgeLoaderArmed = true;

            var ui = System.Threading.SynchronizationContext.Current;
            try { Core.DiagnosticLog.WriteAlways("BridgeLoader",
                "arming; SynchronizationContext=" + (ui?.GetType().Name ?? "null")); }
            catch { }

            if (ui == null)
            {
                // No UI context to marshal onto – fall back to prior behaviour
                // (bridge starts when the user opens the Assistant pane).
                return;
            }

            _bridgeLoaderTimer = new System.Threading.Timer(_ =>
            {
                ui.Post(__ =>
                {
                    try
                    {
                        _bridgeLoaderTicks++;
                        EditorController editor = null;
                        try { editor = Core.StudioEditor.Controller; }
                        catch (Exception ex) { Core.DiagnosticLog.WriteAlways("BridgeLoader", "StudioEditor.Controller threw: " + ex.Message); }

                        if (editor == null)
                        {
                            if (_bridgeLoaderTicks >= 60)
                            {
                                try { _bridgeLoaderTimer?.Dispose(); } catch { }
                                Core.DiagnosticLog.WriteAlways("BridgeLoader", "gave up: EditorController never appeared (60 ticks)");
                            }
                            return;
                        }

                        // Queued ticks can run several Posts before the timer is
                        // disposed – hook exactly once.
                        if (_bridgeHooked) return;
                        _bridgeHooked = true;
                        try { _bridgeLoaderTimer?.Dispose(); } catch { }
                        Core.DiagnosticLog.WriteAlways("BridgeLoader",
                            $"EditorController found after {_bridgeLoaderTicks} tick(s); subscribing to ActiveDocumentChanged");

                        try { editor.ActiveDocumentChanged += (s2, e2) => ForceBridgePane("ActiveDocumentChanged"); }
                        catch (Exception ex) { Core.DiagnosticLog.WriteAlways("BridgeLoader", "subscribe threw: " + ex.Message); }

                        // Start the bridge as soon as Studio is up - do NOT wait for a
                        // document. The machine-wide MCP tools (list projects/TMs/
                        // templates, prompt library, help) are pure disk reads and must
                        // work with Studio open on the Projects view and nothing in the
                        // editor; document-dependent tools already answer gracefully
                        // ("no document is open") until one is. The ActiveDocumentChanged
                        // subscription above stays as a belt-and-braces re-trigger
                        // (EnsureInitialized is idempotent).
                        var doc = editor.ActiveDocument;
                        Core.DiagnosticLog.WriteAlways("BridgeLoader", "ActiveDocument at hook time = " + (doc == null ? "null" : "present"));
                        ForceBridgePane(doc != null ? "already-open" : "studio-startup");
                    }
                    catch (Exception ex)
                    {
                        try { Core.DiagnosticLog.WriteAlways("BridgeLoader", "tick threw: " + ex.Message); } catch { }
                    }
                }, null);
            }, null, 1500, 1500);
        }

        /// <summary>Force the Assistant pane's controller to instantiate (which
        /// runs its Initialize and starts the bridge). Logs whether GetController
        /// returned an instance so we can tell, from the log, whether this path
        /// actually triggers the pane's Initialize.</summary>
        private static void ForceBridgePane(string reason)
        {
            try
            {
                var vp = Core.StudioEditor.Pane<AiAssistantViewPart>();
                if (vp == null)
                {
                    Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForcePane ({reason}): controller is null");
                    return;
                }
                // GetController returns an UNINITIALISED controller – Trados only
                // runs Initialize() when the pane is shown. Force it (idempotent).
                vp.EnsureInitialized();
                Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForcePane ({reason}): EnsureInitialized() called");
            }
            catch (Exception ex)
            {
                Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForcePane ({reason}) threw: " + ex.Message);
            }

            ForceTermLensPane(reason);
        }

        /// <summary>
        /// Force the TermLens pane's controller to instantiate, for the same
        /// reason and by the same (idempotent) trick as <see cref="ForceBridgePane"/>.
        ///
        /// TermLens's Initialize is what sets `_currentInstance`, follows the
        /// active document and loads the termbases – and every AI path takes its
        /// glossary from `TermLensEditorViewPart.GetCurrentTermbaseTerms()`,
        /// which returns an empty list while `_currentInstance` is null. So a
        /// user who never showed the pane got prompts with **no terminology at
        /// all**, silently: batch translation, proofreading, AutoPrompt,
        /// QuickLauncher and the chat alike (issue #56). TermPicker hit the same
        /// wall in 20.139 and fixed it the same way.
        ///
        /// Safe with no document open: Initialize subscribes to
        /// ActiveDocumentChanged and wires up whenever one arrives.
        /// </summary>
        private static void ForceTermLensPane(string reason)
        {
            try
            {
                var vp = Core.StudioEditor.Pane<TermLensEditorViewPart>();
                if (vp == null)
                {
                    Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForceTermLens ({reason}): controller is null");
                    return;
                }
                vp.EnsureInitialized();
                Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForceTermLens ({reason}): EnsureInitialized() called");
            }
            catch (Exception ex)
            {
                Core.DiagnosticLog.WriteAlways("BridgeLoader", $"ForceTermLens ({reason}) threw: " + ex.Message);
            }
        }

        /// <summary>
        /// Subscribe to the process-wide unhandled-exception events and write any
        /// terminating exception to the diagnostic log, regardless of the verbose
        /// "Enable diagnostic logging" toggle. Idempotent. Managed exceptions are
        /// captured here; a native AccessViolation / StackOverflow can still bypass
        /// these (the host exe.config governs corrupted-state policy), in which case
        /// Windows Event Viewer remains the source of truth — but "log still empty
        /// even with handlers installed" is itself a useful diagnostic signal.
        /// </summary>
        private static void InstallCrashHandlers()
        {
            if (_crashHandlersInstalled) return;
            _crashHandlersInstalled = true;
            try
            {
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
                {
                    try { Core.DiagnosticLog.WriteCrash("TaskScheduler.UnobservedTaskException", e.Exception); } catch { }
                    e.SetObserved();
                };

                // NOTE: we deliberately do NOT subscribe to Application.ThreadException.
                // Handling it makes WinForms SWALLOW the host's own UI-thread exceptions
                // and keep pumping the message loop — which turned Trados's fatal paint
                // failures (under memory pressure) into an unkillable hang instead of a
                // clean exit. Terminating cases are still captured by
                // AppDomain.UnhandledException above, without altering host behaviour.
            }
            catch { /* never let crash-handler setup break startup */ }
        }

        [System.Runtime.ExceptionServices.HandleProcessCorruptedStateExceptions]
        [System.Security.SecurityCritical]
        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                Core.DiagnosticLog.WriteCrash(
                    "AppDomain.UnhandledException (terminating=" + e.IsTerminating + ")",
                    e.ExceptionObject);
            }
            catch { }
        }

        // ── Multi-memory-bank migration ─────────────────────────────

        /// <summary>
        /// If <see cref="UserDataPath.NeedsLegacyBankMigration"/> reports true,
        /// show the <see cref="LegacyMemoryBankMigrationDialog"/> and persist the
        /// chosen bank name to <c>AiSettings.ActiveMemoryBankName</c> on success.
        /// Wrapped in a try/catch so a misbehaving dialog never blocks plugin startup.
        /// </summary>
        private static void MigrateLegacyMemoryBankIfNeeded()
        {
            try
            {
                if (!UserDataPath.NeedsLegacyBankMigration)
                    return;

                using (var dlg = new LegacyMemoryBankMigrationDialog())
                {
                    if (ShowAtStartup(dlg) != DialogResult.OK)
                        return; // User hit "Skip for now" - legacy folder stays put.

                    var chosen = dlg.ChosenBankName;
                    if (string.IsNullOrWhiteSpace(chosen))
                        return;

                    // Persist the chosen bank as the active one so every AI feature
                    // that opens later in this session finds the right vault.
                    SettingsService.Update(settings =>
                    {
                        if (settings.AiSettings == null)
                            settings.AiSettings = new AiSettings();
                        settings.AiSettings.ActiveMemoryBankName = chosen;
                    });
                }
            }
            catch
            {
                // Non-fatal - the user can still rename the folder manually and set
                // the active bank from the settings dialog on a future session.
            }
        }

        // ── Stale-plugin detection ───────────────────────────────────

        private const string PluginFilePattern = "Supervertaler*.sdlplugin";

        /// <summary>
        /// Detects if a newer .sdlplugin package has been installed but Trados
        /// is still running the old Unpacked copy.  If so, renames the stale
        /// Unpacked folder (so Trados re-extracts on next start) and prompts
        /// the user to restart.
        /// Returns true if a restart is needed (caller should skip init).
        /// </summary>
        private static bool HandlePendingUpdate()
        {
            try
            {
                var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (asmDir == null) return false;

                var unpackedRoot = Path.GetDirectoryName(asmDir);   // ...\Plugins\Unpacked\
                if (unpackedRoot == null) return false;

                // 1. Clean up .old folder from a previous update cycle - named
                //    after the folder we run from, as the update dialog names it
                var oldDir = asmDir + ".old";
                if (Directory.Exists(oldDir))
                {
                    try { Directory.Delete(oldDir, true); } catch { }
                }

                // 2. Get our running version
                var currentVersion = UpdateChecker.GetCurrentVersion();
                if (string.IsNullOrEmpty(currentVersion)) return false;

                // 3. Find the newest .sdlplugin across all plugin locations
                var newestPackage = FindNewestPackage();
                if (newestPackage == null) return false;

                // 4. Read version from the .sdlplugin (ZIP/OPC) manifest
                var packageVersion = ReadPackageVersion(newestPackage);
                if (string.IsNullOrEmpty(packageVersion)) return false;

                // Normalize: manifest has 4-part (4.12.3.0), strip trailing ".0"
                if (packageVersion.EndsWith(".0"))
                    packageVersion = packageVersion.Substring(0, packageVersion.Length - 2);

                // 5. Compare - if package is not newer, we're up to date
                if (UpdateChecker.CompareVersions(packageVersion, currentVersion) <= 0)
                    return false;

                // 6. Package is newer - rename Unpacked folder and prompt restart.
                //    If it cannot be set aside, carry on with the running copy:
                //    a restart would load it again, so prompting for one (and
                //    skipping init, which returning true does) would lock the
                //    user out of a working version at every start. On a "for
                //    all users" install that is what happens to anyone without
                //    write access to the shared folder.
                try
                {
                    Directory.Move(asmDir, oldDir);
                }
                catch (Exception ex)
                {
                    Core.DiagnosticLog.WriteAlways("Update",
                        "v" + packageVersion + " is installed but the running v" + currentVersion +
                        " could not be set aside (" + ex.Message + "); carrying on with v" + currentVersion + ".");
                    return false;
                }

                MessageAtStartup(
                    "Supervertaler for Trados has been updated to v" + packageVersion + ".\n\n" +
                    "Please close and restart Trados Studio to load the new version.",
                    "Supervertaler - Update Installed",
                    MessageBoxIcon.Information);

                return true;
            }
            catch
            {
                return false;  // Any failure -> continue normally
            }
        }

        /// <summary>
        /// Searches the three Packages folders (Roaming, Local, ProgramData) of
        /// the Studio we run in for our .sdlplugin and returns the newest. The
        /// Studio version folder comes from where we run ("18" was hard-coded, so
        /// Studio 2026 never looked in its own "19"), and the file is matched by
        /// prefix: the App Store and build.sh name it differently.
        /// </summary>
        private static string FindNewestPackage()
        {
            var studioKey = UpdateChecker.RunningInstall()?.StudioKey ?? UpdateChecker.BuildStudioKey();

            string bestPath = null;
            string bestVersion = null;

            foreach (var dir in UpdateChecker.PackagesDirs(studioKey))
            foreach (var pkg in Directory.Exists(dir) ? Directory.GetFiles(dir, PluginFilePattern) : new string[0])
            {
                var ver = ReadPackageVersion(pkg);
                if (string.IsNullOrEmpty(ver)) continue;

                var normalizedVer = ver.EndsWith(".0") ? ver.Substring(0, ver.Length - 2) : ver;
                if (bestVersion == null || UpdateChecker.CompareVersions(normalizedVer, bestVersion) > 0)
                {
                    bestVersion = normalizedVer;
                    bestPath = pkg;
                }
            }

            return bestPath;
        }

        /// <summary>
        /// Opens the .sdlplugin (OPC/ZIP) and reads the &lt;Version&gt; element
        /// from pluginpackage.manifest.xml inside it.
        /// </summary>
        private static string ReadPackageVersion(string sdlpluginPath)
        {
            try
            {
                using (var stream = File.OpenRead(sdlpluginPath))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var entry = zip.GetEntry("pluginpackage.manifest.xml");
                    if (entry == null) return null;

                    using (var reader = new StreamReader(entry.Open()))
                    {
                        var xml = reader.ReadToEnd();
                        var match = Regex.Match(xml, @"<Version>([^<]+)</Version>");
                        return match.Success ? match.Groups[1].Value : null;
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        // ── Native SQLite preloading ────────────────────────────────

        /// <summary>
        /// Loads e_sqlite3.dll from our plugin's runtimes/ folder by absolute path,
        /// pinning it in the Windows module table before SQLitePCLRaw initialises.
        /// Unlike System.Data.SQLite's "SQLite.Interop.dll" this uses standard
        /// SQLite C entry points - no version-hash matching issues.
        ///
        /// Detects the process architecture using PROCESSOR_ARCHITECTURE env var
        /// to handle ARM64 (Windows on ARM / Parallels on Apple Silicon) in addition
        /// to x86 and x64.
        /// </summary>
        private static void PreloadNativeSQLite()
        {
            var pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (pluginDir == null) return;

            // Determine runtime identifier from actual process architecture.
            // PROCESSOR_ARCHITECTURE reflects the process, not the machine:
            //   x86 process (even on ARM64 machine) -> "x86"
            //   x64 process -> "AMD64"
            //   ARM64 native process -> "ARM64"
            var rid = GetProcessRid();

            // Try the detected architecture first, then fall back to alternatives.
            // This handles edge cases like running in Parallels on Apple Silicon
            // where the process might be ARM64 but we only have x64/x86 binaries,
            // or vice versa.
            var candidates = new[] { rid, "win-arm64", "win-x64", "win-x86", "win-arm" };

            foreach (var candidate in candidates)
            {
                var path = Path.Combine(pluginDir, "runtimes", candidate, "native", "e_sqlite3.dll");
                if (File.Exists(path))
                {
                    var handle = LoadLibrary(path);
                    if (handle != IntPtr.Zero)
                    {
                        // CRITICAL: Also copy to root plugin dir so SQLitePCLRaw's
                        // own NativeLibrary.TryLoad() finds it.  On Windows on ARM,
                        // SQLitePCLRaw detects the MACHINE architecture (ARM64) rather
                        // than the PROCESS architecture (x86), so its runtimes/ search
                        // picks the wrong binary.  Its fallback is {pluginDir}/e_sqlite3.dll.
                        //
                        // Replaced whenever it differs, not only when missing: the
                        // copy is not in the package, so a plugin update that
                        // re-extracts without emptying this folder would otherwise
                        // leave the previous SQLite engine here, still loadable,
                        // after the update that replaced it (CVE-2025-6965).
                        try
                        {
                            var rootCopy = Path.Combine(pluginDir, "e_sqlite3.dll");
                            if (!SameBytes(path, rootCopy))
                                File.Copy(path, rootCopy, overwrite: true);
                        }
                        catch
                        {
                            // Non-fatal - our LoadLibrary already pinned it in the
                            // module table.  If Batteries_V2.Init() also fails, the
                            // user gets a descriptive error on first database access.
                        }

                        return; // Successfully loaded
                    }
                }
            }
        }

        /// <summary>
        /// True when both files exist with identical contents. Reads both in full:
        /// they are the ~2 MB SQLite engine, compared once per Studio start.
        /// </summary>
        private static bool SameBytes(string a, string b)
        {
            if (!File.Exists(a) || !File.Exists(b)) return false;
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            var x = File.ReadAllBytes(a);
            var y = File.ReadAllBytes(b);
            for (int i = 0; i < x.Length; i++)
                if (x[i] != y[i]) return false;
            return true;
        }

        /// <summary>
        /// Maps PROCESSOR_ARCHITECTURE to a .NET runtime identifier (RID).
        /// </summary>
        private static string GetProcessRid()
        {
            var arch = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "")
                .ToUpperInvariant();

            switch (arch)
            {
                case "ARM64": return "win-arm64";
                case "ARM":   return "win-arm";
                case "AMD64": return "win-x64";
                default:      return "win-x86";
            }
        }

        /// <summary>
        /// Assemblies we ship alongside TermLens.dll.  When the CLR cannot resolve
        /// one of these from Trados Studio's probing paths (or finds a version that
        /// is too old), this handler loads our copy from the plugin directory.
        /// </summary>
        private static readonly string[] ManagedAssemblies = new[]
        {
            "Microsoft.Data.Sqlite",
            "SQLitePCLRaw.core",
            "SQLitePCLRaw.batteries_v2",
            "SQLitePCLRaw.provider.dynamic_cdecl",
            "System.Memory",
            "System.Buffers",
            "System.Numerics.Vectors",
            "System.Runtime.CompilerServices.Unsafe",
            // SuperVault's index
            "Lucene.Net",
            "Lucene.Net.Analysis.Common",
            "J2N",
            "Microsoft.Extensions.Configuration.Abstractions",
            "Microsoft.Extensions.Primitives",
            // The chat's PDF text reader (PdfPig) and its helper
            "UglyToad.PdfPig",
            "UglyToad.PdfPig.Core",
            "UglyToad.PdfPig.DocumentLayoutAnalysis",
            "UglyToad.PdfPig.Fonts",
            "UglyToad.PdfPig.Package",
            "UglyToad.PdfPig.Tokenization",
            "UglyToad.PdfPig.Tokens",
            "Microsoft.Bcl.HashCode",
        };

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;

            bool isOurs = false;
            foreach (var asm in ManagedAssemblies)
            {
                if (string.Equals(name, asm, StringComparison.OrdinalIgnoreCase))
                {
                    isOurs = true;
                    break;
                }
            }
            if (!isOurs) return null;

            var pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (pluginDir == null) return null;

            var dllPath = Path.Combine(pluginDir, name + ".dll");
            if (File.Exists(dllPath))
                return Assembly.LoadFrom(dllPath);

            return null;
        }
    }
}
