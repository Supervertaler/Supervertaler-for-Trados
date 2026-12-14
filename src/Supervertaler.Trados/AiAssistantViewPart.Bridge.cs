using System;
using System.Collections.Generic;
using System.Linq;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;

namespace Supervertaler.Trados
{
    /// <summary>
    /// The Supervertaler bridge (MCP / Workbench), owned by the plugin rather than
    /// by the AI Assistant pane.
    ///
    /// <para><b>Why.</b> The bridge used to start inside the pane, and the pane
    /// only exists once Studio sets up its Editor view. In Studio 2024/2026 the
    /// bridge loader forces the pane into being at startup, but in Studio 2022 it
    /// cannot (GetController returns null until the view is shown), so there the
    /// MCP tools failed with "handshake file not found" until a document was
    /// opened - even tools that only read disk (list_projects, templates, banks)
    /// or create a project. Now <see cref="AppInitializer"/> starts the bridge as
    /// Studio starts, in every version.</para>
    ///
    /// <para><b>How.</b> One bridge per Studio process, in <see cref="_bridge"/>.
    /// Its pane handlers call the pane through <see cref="_currentInstance"/> at
    /// request time; until the pane has finished initialising, the bridge's gate
    /// (<see cref="SupervertalerBridge.NeedsNoEditor"/>) answers those endpoints
    /// with <see cref="SupervertalerBridge.EditorNotReadyMessage"/>. Handlers that
    /// need no pane (create/open project, task status, banks, term DB path) are
    /// static and work at once. When the pane initialises it finds the bridge
    /// running and only refreshes the handshake (project/document name).</para>
    ///
    /// <para><b>Failure.</b> Starting is attempted once per session (plus once more
    /// if the licence was missing at startup and is activated later). Any
    /// exception is caught and written to the diagnostic log once; Studio and the
    /// rest of the plugin carry on without a bridge, as before.</para>
    /// </summary>
    public partial class AiAssistantViewPart
    {
        private static readonly object _bridgeLock = new object();
        private static SupervertalerBridge _bridge;
        private static bool _bridgeStartAttempted;
        private static bool _bridgeLicenceHooked;

        /// <summary>
        /// Starts the bridge if it is not running yet. Idempotent and safe to call
        /// from Studio startup, from the pane, and on a licence change. Never throws.
        /// Call on the UI thread: the handshake reads the open document's name.
        /// </summary>
        internal static void EnsureBridgeStarted(string reason)
        {
            try
            {
                lock (_bridgeLock)
                {
                    if (_bridge != null)
                    {
                        // Already up (from Studio startup): the pane has just appeared,
                        // so the handshake can now name the project and document.
                        try { _bridge.RefreshInstanceFile(); } catch { }
                        return;
                    }
                    if (_bridgeStartAttempted)
                        return;   // one attempt per session; its failure is already logged

                    if (!LicenseManager.Instance.HasAssistantAccess)
                    {
                        // Noted once: the pane asks again on every licence change.
                        if (!_bridgeLicenceHooked)
                            BridgeLog.Write($"EnsureBridgeStarted({reason}): HasAssistantAccess=false (tier={LicenseManager.Instance.CurrentTier}) – bridge not started until a licence or trial is active");
                        HookLicenceChange();
                        return;
                    }

                    _bridgeStartAttempted = true;
                    BridgeLog.Write($"EnsureBridgeStarted({reason}): starting (tier={LicenseManager.Instance.CurrentTier})");
                    var bridge = CreateBridge();
                    bridge.Start();
                    if (bridge.IsRunning)
                    {
                        _bridge = bridge;
                        DiagnosticLog.WriteAlways("Bridge", $"started ({reason}) on port {bridge.Port}");
                    }
                    else
                    {
                        try { bridge.Dispose(); } catch { }
                        DiagnosticLog.WriteAlways("Bridge",
                            $"could not start ({reason}); MCP tools will not reach this Studio this session. Details in bridge.log.");
                    }
                }
            }
            catch (Exception ex)
            {
                try
                {
                    BridgeLog.Write($"EnsureBridgeStarted({reason}) THREW: {ex.GetType().Name}: {ex.Message}\r\n{ex.StackTrace}");
                    DiagnosticLog.WriteAlways("Bridge", $"could not start ({reason}): {ex.GetType().Name}: {ex.Message}");
                }
                catch { }
            }
        }

        /// <summary>The licence was missing when the bridge was first wanted: start it
        /// once access appears. Hooked once.</summary>
        private static void HookLicenceChange()
        {
            if (_bridgeLicenceHooked) return;
            _bridgeLicenceHooked = true;
            LicenseManager.Instance.LicenseStateChanged += (s, e) =>
            {
                if (!LicenseManager.Instance.HasAssistantAccess) return;
                try
                {
                    if (UiThread.InvokeRequired && UiThread.IsAvailable)
                        UiThread.Invoke(() => EnsureBridgeStarted("licence activated"));
                    else
                        EnsureBridgeStarted("licence activated");
                }
                catch { }
            };
        }

        /// <summary>Stops the bridge (pane Dispose at Studio shutdown).</summary>
        private static void StopBridge()
        {
            lock (_bridgeLock)
            {
                if (_bridge == null) return;
                try { _bridge.Dispose(); } catch { /* never let bridge cleanup break Dispose */ }
                _bridge = null;
            }
        }

        /// <summary>True once the pane has wired itself to the Editor - what the
        /// gated endpoints need.</summary>
        internal static bool PaneReady
        {
            get
            {
                var p = _currentInstance;
                return p != null && p._fullyInitialized;
            }
        }

        /// <summary>The pane, for a gated endpoint. The gate has checked
        /// <see cref="PaneReady"/>; this throws only in the moment it might change.</summary>
        private static AiAssistantViewPart Pane =>
            _currentInstance ?? throw new InvalidOperationException(SupervertalerBridge.EditorNotReadyMessage);

        private static SupervertalerBridge CreateBridge() => new SupervertalerBridge(
            getContext: () => Pane.BuildBridgeContextSnapshot(),
            insertText: t => Pane.BridgeInsertTranslation(t),
            getProject: () => Pane.BuildBridgeProjectSnapshot(),
            getSegments: q => Pane.BuildBridgeSegments(q),
            getDbPath: ResolveSupervertalerDbPath,
            updateSegments: r => Pane.BridgeUpdateSegments(r),
            addTerm: r => Pane.BridgeAddTerm(r),
            getFiles: () => Pane.BuildBridgeFiles(),
            findInconsistencies: (a, b) => Pane.BuildBridgeInconsistencies(a, b),
            searchStudioTm: q => Pane.BridgeSearchStudioTm(q),
            runQaCheck: q => Pane.BridgeRunQaCheck(q),
            compareTm: q => Pane.BridgeCompareTm(q),
            listResources: () => Pane.BridgeListResources(),
            goToSegment: r => Pane.BridgeGoToSegment(r),
            mergeSegments: r => Pane.BridgeMergeSegments(r),
            splitSegment: r => Pane.BridgeSplitSegment(r),
            getComments: id => Pane.BridgeGetComments(id),
            addComment: r => Pane.BridgeAddComment(r),
            updateComment: r => Pane.BridgeUpdateComment(r),
            deleteComment: r => Pane.BridgeDeleteComment(r),
            runVerification: () => Pane.BridgeRunVerification(),
            findReplace: r => Pane.BridgeFindReplace(r),
            runTask: r => Pane.BridgeRunTask(r),
            getTaskStatus: BridgeGetTaskStatus,
            getPromptContext: n => Pane.BuildPromptContext(n),
            updateTerm: r => Pane.BridgeUpdateTerm(r),
            deleteTerm: r => Pane.BridgeDeleteTerm(r),
            saveDocument: () => Pane.BridgeSaveDocument(),
            getSuperMemoryContext: q => Pane.BridgeGetSuperMemoryContext(q),
            searchSuperMemory: BridgeSearchSuperMemory,
            listSuperMemoryBanks: BridgeListSuperMemoryBanks,
            markReviewed: r => Pane.BridgeMarkReviewed(r),
            getCoverage: () => Pane.BridgeGetCoverage(),
            getTrackedChanges: q => Pane.BridgeGetTrackedChanges(q),
            importTermbase: r => Pane.BridgeImportTermbase(r),
            // Handshake identity: no pane yet = no project/document to name.
            getInstanceInfo: () => _currentInstance?.BuildBridgeInstanceInfo(),
            createProject: BridgeCreateProject,
            openProject: BridgeOpenProject,
            editorReady: () => PaneReady,
            getActivePrompt: () => Pane.BridgeGetActivePrompt(),
            setActivePrompt: r => Pane.BridgeSetActivePrompt(r),
            // Document tools (#140): static, they need Studio's editor service, not the pane.
            listDocuments: BridgeListDocuments,
            activateDocument: BridgeActivateDocument,
            closeDocument: BridgeCloseDocument,
            closeProject: BridgeCloseProject);

        // ─── open_project ──────────────────────────────────────────────────────

        /// <summary>How long the request waits for the open to finish before it
        /// answers with the jobId instead. Two small files took 12 s in Studio 2022
        /// (10 Nov 2026), so most opens answer within this.</summary>
        private static readonly TimeSpan OpenProjectWait = TimeSpan.FromSeconds(25);

        /// <summary>
        /// Bridge: POST /v1/open-project. Runs as a job (get_task_status reports
        /// it) so a Studio message box cannot hold the request: the reply comes
        /// when the open is done, or after <see cref="OpenProjectWait"/> with the
        /// jobId and what Studio is doing.
        /// </summary>
        private static BridgeTaskStatusResponse BridgeOpenProject(BridgeOpenProjectRequest req)
        {
            const string task = "open-project";
            req = req ?? new BridgeOpenProjectRequest();
            if (string.IsNullOrWhiteSpace(req.Project))
                return new BridgeTaskStatusResponse { Ok = false, Task = task, Error = "Say which project to open: its name or its .sdlproj file." };

            // A window already waiting in Studio would swallow the open (#140): say so first.
            var waiting = StudioDialogs.Find();
            if (waiting != null)
                return new BridgeTaskStatusResponse
                {
                    Ok = false,
                    Task = task,
                    Error = "Nothing was opened. " + StudioUiCall.AlreadyWaiting(waiting.Describe()),
                    Dialog = waiting.Describe()
                };

            RunTaskJob job;
            lock (_jobStartLock)
            {
                var busy = GetRunningJob();
                if (busy != null)
                    return new BridgeTaskStatusResponse
                    {
                        Ok = false,
                        Task = task,
                        Error = $"a batch task ({busy.Friendly}, jobId \"{busy.Id}\") is still running – " +
                                "wait for it to finish (poll get_task_status) before opening a project."
                    };
                if (DocumentGate.IsHeld)
                    return new BridgeTaskStatusResponse
                    {
                        Ok = false,
                        Task = task,
                        Error = DocumentGateBusy(DocumentGate.Holder)
                    };
                job = new RunTaskJob
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                    Task = task,
                    Friendly = "Open project",
                    Status = "running",
                    StartedUtc = DateTime.UtcNow,
                    Progress = "starting"
                };
                RegisterJob(job);
            }

            // Two events, not disposed: the job may still Set() them after we stop waiting.
            var done = new System.Threading.ManualResetEvent(false);
            var dialog = new System.Threading.ManualResetEvent(false);
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { OpenProjectJobBody(job, req, dialog); }
                finally { done.Set(); }
            });
            System.Threading.WaitHandle.WaitAny(new System.Threading.WaitHandle[] { done, dialog }, OpenProjectWait);

            var status = BridgeGetTaskStatus(job.Id);
            if (status.Running && status.Dialog != null)
            {
                // Unattended use (#140): an error now, not a jobId to poll for ever.
                status.Ok = false;
                status.Error = StudioUiCall.DialogError($"open_project (jobId \"{job.Id}\")", status.Dialog) +
                               " get_task_status reports when it finishes.";
                status.Note = null;
                return status;
            }
            if (status.Running)
                status.Note = OpenProjectRunningNote(status.Progress, job.Id);
            if (status.Status == "failed") status.Ok = false;
            if (status.Status == "failed" && status.Error == null) status.Error = status.Note;
            return status;
        }

        /// <summary>The note on a finished open_project: what is open, how, and
        /// what Studio had not shown yet when the wait ended.</summary>
        internal static string OpenProjectDoneNote(string project, bool registered, int files, string language,
            bool separate, IList<string> notLoaded)
        {
            var note = $"Project \"{project}\" is open in Studio" +
                       (registered ? " (it was added to Studio's Projects list)" : "");
            if (files == 0)
                return note + ". No files were opened in the Editor; ask for them by name, or all of them, to translate.";
            note += files == 1
                ? $", with its {language} file open in the Editor."
                : separate
                    ? $", with {files} {language} files open in the Editor, each in its own tab."
                    : $", with {files} {language} files open in the Editor as one document.";
            note += separate && files > 1
                ? " The editor tools (get_segments, update_segments …) work on the active tab; switch with activate_document."
                : " The editor tools (get_segments, update_segments …) now work on it.";
            if (notLoaded != null && notLoaded.Count > 0)
                note += $" But Studio had not shown {notLoaded.Count} of them in a document yet when Supervertaler stopped waiting " +
                        $"({string.Join(", ", notLoaded.Take(10))}{(notLoaded.Count > 10 ? " …" : "")}): check list_open_documents before working on them.";
            return note;
        }

        /// <summary>The note on an open that is still running: progress as is,
        /// never wrapped in a sentence it could garble.</summary>
        internal static string OpenProjectRunningNote(string progress, string jobId) =>
            "Not finished yet: " + (string.IsNullOrWhiteSpace(progress) ? "Studio is busy" : progress) +
            ". Poll get_task_status with jobId \"" + jobId + "\" until it is done.";

        private static void OpenProjectJobBody(RunTaskJob job, BridgeOpenProjectRequest req,
            System.Threading.ManualResetEvent dialogSeen)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool merged = req.Merged != false;
            BridgeLog.Write($"[open-project] job {job.Id} started: \"{req.Project}\"" +
                            (req.AllFiles ? " + all files" : req.Files != null && req.Files.Count > 0 ? $" + {req.Files.Count} named file(s)" : "") +
                            (merged ? "" : ", separate tabs") + (req.Register ? ", register" : ""));
            ProjectOpenerStudio.Result result;
            try
            {
                result = ProjectOpenerStudio.Run(req.Project, req.AllFiles, req.Files ?? new List<string>(),
                    req.TargetLanguage, p => { lock (job.Sync) job.Progress = p; },
                    register: req.Register, merged: merged,
                    onDialog: d =>
                    {
                        lock (job.Sync) job.Dialog = d;
                        if (d != null)
                        {
                            BridgeLog.Write($"[open-project] job {job.Id}: Studio shows a window that waits for an answer: {d}");
                            try { dialogSeen.Set(); } catch { }
                        }
                    });
            }
            catch (Exception ex)
            {
                result = new ProjectOpenerStudio.Result { Ok = false, Error = "Opening the project failed: " + ex.Message + ProjectOpener.NotBilingualHint(ex.Message) };
            }
            sw.Stop();
            lock (job.Sync)
            {
                job.FinishedUtc = DateTime.UtcNow;
                job.ProjectFile = result.ProjectFile;
                job.Dialog = null;
                if (result.Documents != null)
                {
                    job.OpenDocuments = ToBridge(result.Documents);
                    job.ActiveProject = result.ActiveProjectName;
                    job.ActiveProjectFile = result.ActiveProjectFile;
                }
                if (result.Ok)
                {
                    job.Status = "done";
                    job.Files = result.OpenedFiles;
                    job.FileCount = result.OpenedFiles.Count;
                    job.Note = OpenProjectDoneNote(result.ProjectName, result.Registered, result.OpenedFiles.Count,
                        result.Language, result.Separate, result.NotLoaded);
                }
                else
                {
                    job.Status = "failed";
                    job.Error = result.Error;
                }
            }
            BridgeLog.Write($"[open-project] job {job.Id} {job.Status} in {sw.Elapsed.TotalSeconds:F1}s" +
                            (result.Ok ? "" : ": " + result.Error));
        }
    }
}
