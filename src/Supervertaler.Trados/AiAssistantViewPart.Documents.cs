using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados
{
    /// <summary>
    /// MCP list_open_documents, activate_document, close_document and
    /// close_project (issue #140): drive Studio's Editor tabs for an unattended
    /// pipeline. Static: they need Studio's editor service, not the AI Assistant
    /// pane, so they work in a Studio where no document was opened yet.
    ///
    /// <para><b>Never a dialogue, never lost work.</b> Each tool first refuses if
    /// Studio already shows a window that waits for an answer. A document with
    /// unsaved changes is closed only with save: true (saved, then closed once
    /// Studio reports it clean); anything else is refused, because Studio's
    /// Close would ask the user. Every Studio call runs through
    /// <see cref="StudioUiCall"/>: if Studio puts up a window anyway, the tool
    /// answers with what the window says instead of waiting.</para>
    ///
    /// <para><b>One at a time.</b> The three that change something take
    /// <see cref="DocumentGate"/>, under <see cref="_jobStartLock"/> so that no
    /// batch task or open_project starts between their check and their start.
    /// The gate is released when Studio has returned from the last call - after
    /// the tool has answered, when that call is stuck behind a window - on every
    /// path (<c>handedOff</c>). Documents are looked up again by id inside each
    /// UI call: a tab the user closed meanwhile is "no longer open", never a
    /// stale object.</para>
    /// </summary>
    public partial class AiAssistantViewPart
    {
        private static readonly TimeSpan DocUiTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan DocCloseTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan ProjectCloseTimeout = TimeSpan.FromSeconds(120);

        // ─── list_open_documents ───────────────────────────────────────────

        private static BridgeDocumentsResponse BridgeListDocuments()
        {
            var response = new BridgeDocumentsResponse { Ok = true };
            var waiting = StudioDialogs.Find();
            if (!ReadState(response, out var docs)) return response;
            response.Note = docs.Count == 0
                ? "No document is open in Studio's Editor."
                : $"{docs.Count} document(s) open in Studio's Editor" +
                  (docs.Any(d => d.Unsaved) ? $", {docs.Count(d => d.Unsaved)} with unsaved changes" : "") + ".";
            if (waiting != null)
            {
                response.Dialog = waiting.Describe();
                response.Note += " Studio is showing a window that waits for an answer, so the document tools that change something are refused until someone answers it.";
            }
            return response;
        }

        // ─── activate_document ─────────────────────────────────────────────

        private static BridgeDocumentsResponse BridgeActivateDocument(BridgeDocumentRequest req)
        {
            req = req ?? new BridgeDocumentRequest();
            var refusal = StartDocumentOperation("activate_document", refuseDuringAnyJob: false);
            if (refusal != null) return refusal;
            bool handedOff = false;
            try
            {
                var response = new BridgeDocumentsResponse();
                if (!ReadState(response, out var docs)) return response;
                var match = EditorDocuments.Match(req.Document, docs);
                if (match.Doc == null) return Fail(response, match.Error);
                if (match.Doc.Active)
                {
                    response.Ok = true;
                    response.Note = $"{match.Doc.Label} is already the active document.";
                    return response;
                }

                var id = match.Doc.Id;
                var r = StudioUiCall.Run(() => EditorDocumentsStudio.Activate(id), DocUiTimeout);
                if (!r.Finished) { handedOff = true; DocumentGate.ExitWhen(r.Pending); return Stuck(r, $"activating {match.Doc.Label}"); }
                if (r.Outcome == StudioUiCall.Outcome.Failed) return Fail(response, "Studio could not activate it: " + r.Error.Message);
                if (!r.Value) return Fail(RefreshDocuments(), $"{match.Doc.Label} is no longer open (it was closed meanwhile).");

                response = RefreshDocuments();
                response.Note = $"{match.Doc.Label} is now the active document; the editor tools work on it.";
                return response;
            }
            finally
            {
                if (!handedOff) DocumentGate.Exit();
            }
        }

        // ─── close_document ────────────────────────────────────────────────

        private static BridgeDocumentsResponse BridgeCloseDocument(BridgeDocumentRequest req)
        {
            req = req ?? new BridgeDocumentRequest();
            var refusal = StartDocumentOperation("close_document", refuseDuringAnyJob: true);
            if (refusal != null) return refusal;
            bool handedOff = false;
            try
            {
                var response = new BridgeDocumentsResponse();
                if (!ReadState(response, out var docs)) return response;
                var match = EditorDocuments.Match(req.Document, docs);
                if (match.Doc == null) return Fail(response, match.Error);
                var doc = match.Doc;
                var why = EditorDocuments.CloseRefusal(doc, req.Save);
                if (why != null) return Fail(response, why);

                bool saved = false;
                if (doc.Unsaved)
                {
                    var saveError = SaveAndWait(doc, ref handedOff);
                    if (saveError != null) return Fail(RefreshDocuments(), saveError);
                    saved = true;
                }

                var id = doc.Id;
                var r = StudioUiCall.Run(() => EditorDocumentsStudio.Close(id), DocCloseTimeout);
                if (!r.Finished) { handedOff = true; DocumentGate.ExitWhen(r.Pending); return Stuck(r, $"closing {doc.Label}"); }
                if (r.Outcome == StudioUiCall.Outcome.Failed) return Fail(RefreshDocuments(), "Studio could not close it: " + r.Error.Message);
                if (r.Value != null) return Fail(RefreshDocuments(), $"{doc.Label}: {r.Value}.");

                response = RefreshDocuments();
                if (response.OpenDocuments != null && response.OpenDocuments.Any(d => d.Id == id))
                    return Fail(response, $"Studio did not close {doc.Label}; it is still open.");
                response.Note = $"{doc.Label} " + (saved ? "was saved and closed." : "was closed (it had no unsaved changes).");
                return response;
            }
            finally
            {
                if (!handedOff) DocumentGate.Exit();
            }
        }

        // ─── close_project ─────────────────────────────────────────────────

        private static BridgeDocumentsResponse BridgeCloseProject(BridgeDocumentRequest req)
        {
            req = req ?? new BridgeDocumentRequest();
            if (string.IsNullOrWhiteSpace(req.Project))
                return new BridgeDocumentsResponse { Ok = false, Error = "Say which project to close: its name or its .sdlproj file." };
            var refusal = StartDocumentOperation("close_project", refuseDuringAnyJob: true);
            if (refusal != null) return refusal;
            bool handedOff = false;
            try
            {
                var response = new BridgeDocumentsResponse();
                var project = FindListedProject(req.Project, "close", "closed", out var findError);
                if (project == null) return Fail(response, findError);

                if (!ReadState(response, out var docs)) return response;
                var ofProject = EditorDocuments.OfProject(docs, project.ProjectFile);
                var why = EditorDocuments.ProjectCloseRefusal(project.Name, ofProject, req.Save);
                if (why != null) return Fail(response, why);

                int saved = 0;
                foreach (var doc in ofProject.Where(d => d.Unsaved))
                {
                    var saveError = SaveAndWait(doc, ref handedOff);
                    if (saveError != null)
                        return Fail(RefreshDocuments(), saveError + (saved > 0 ? $" {saved} other document(s) of the project were saved first." : ""));
                    saved++;
                }

                if (ofProject.Count == 0)
                {
                    response.Ok = true;
                    response.Note = $"No document of project \"{project.Name}\" is open in the Editor, so there was nothing to close. " +
                                    "The project stays in Studio's Projects list, unchanged.";
                    return response;
                }

                var file = project.ProjectFile;
                var r = StudioUiCall.Run(() => EditorDocumentsStudio.CloseProjectDocuments(file), ProjectCloseTimeout);
                if (!r.Finished) { handedOff = true; DocumentGate.ExitWhen(r.Pending); return Stuck(r, $"closing the documents of project \"{project.Name}\""); }
                if (r.Outcome == StudioUiCall.Outcome.Failed) return Fail(RefreshDocuments(), "Studio could not close the project's documents: " + r.Error.Message);
                if (r.Value != null) return Fail(RefreshDocuments(), $"Project \"{project.Name}\": {r.Value}.");

                response = RefreshDocuments();
                var left = EditorDocuments.OfProject(
                    (response.OpenDocuments ?? new List<BridgeOpenDocument>()).Select(d => new EditorDocuments.Doc { ProjectFile = d.ProjectFile }).ToList(),
                    file).Count;
                if (left > 0)
                    return Fail(response, $"Studio did not close {left} of the {ofProject.Count} document(s) of project \"{project.Name}\"; they are still open.");
                response.Note = $"Project \"{project.Name}\" is closed: its {ofProject.Count} Editor document(s) were closed" +
                                (saved > 0 ? $" ({saved} saved first)" : "") +
                                ". The project itself stays in Studio's Projects list with its status unchanged.";
                return response;
            }
            finally
            {
                if (!handedOff) DocumentGate.Exit();
            }
        }

        /// <summary>The project in this Studio's Projects list that a tool's
        /// <c>project</c> means (projects.xml, then Studio's live list), as
        /// open_project matches it; or null and why. <paramref name="verb"/> /
        /// <paramref name="done"/> word the refusal ("close" / "closed").
        /// Not on the UI thread: Studio's list is read through the watchdog.</summary>
        internal static ProjectOpener.Entry FindListedProject(string query, string verb, string done, out string error)
        {
            var studioDocs = ProjectCreator.RunningStudioDocumentsFolder();
            var xml = studioDocs != null ? Path.Combine(studioDocs, "Projects", "projects.xml") : null;
            string liveError = null;
            var match = ProjectOpener.Find(query, ProjectOpener.ReadProjectList(xml), () =>
            {
                var r = StudioUiCall.Run(() => ProjectOpenerStudio.LiveProjectList(), DocUiTimeout);
                if (r.Outcome == StudioUiCall.Outcome.Done) return r.Value;
                liveError = r.Outcome == StudioUiCall.Outcome.Dialog
                    ? StudioUiCall.AlreadyWaiting(r.Dialog?.Describe())
                    : "Studio did not answer in time.";
                return new List<ProjectOpener.Entry>();
            });
            error = null;
            if (match.Project != null) return match.Project;
            error = ProjectOpener.RegistrablePath(query) != null
                ? $"\"{query}\" is not in this Studio's Projects list, so there is nothing to {verb}."
                : $"Nothing was {done}. " + match.Error;
            if (liveError != null) error += " (Studio's live list could not be read: " + liveError + ")";
            return null;
        }

        // ─── save_document ─────────────────────────────────────────────────

        /// <summary>
        /// save_document from the bridge (never the UI thread): the active
        /// document, saved through <see cref="SaveAndWait"/> - refused without
        /// asking Studio when Studio would show a Save As window, a Studio window
        /// reported within about 2 s instead of waited on, and success only once
        /// Studio reports it clean and a file of it was written on disk.
        /// </summary>
        private static BridgeResultResponse BridgeSaveActiveDocument()
        {
            var refusal = StartDocumentOperation("save_document", refuseDuringAnyJob: true);
            if (refusal != null) return new BridgeResultResponse { Ok = false, Error = refusal.Error };
            bool handedOff = false;
            try
            {
                var state = new BridgeDocumentsResponse();
                if (!ReadState(state, out var docs)) return new BridgeResultResponse { Ok = false, Error = state.Error };
                var doc = docs.FirstOrDefault(d => d.Active);
                if (doc == null)
                    return new BridgeResultResponse { Ok = false, Error = "No document is open in the Trados editor, so there is nothing to save." };
                if (!doc.Unsaved)
                    return new BridgeResultResponse { Ok = true, Note = $"{doc.Label} has no unsaved changes; nothing needed saving." };

                var error = SaveAndWait(doc, ref handedOff, closing: false);
                if (error != null) return new BridgeResultResponse { Ok = false, Error = error };
                return new BridgeResultResponse
                {
                    Ok = true,
                    Note = $"{doc.Label} was saved (all files of a merged document) and its file on disk was written. " +
                           "Batch tasks and exports now see the current state."
                };
            }
            finally
            {
                if (!handedOff) DocumentGate.Exit();
            }
        }

        // ─── shared ────────────────────────────────────────────────────────

        /// <summary>
        /// Saves <paramref name="doc"/> and waits until Studio reports it clean
        /// (Save only schedules a save job), then checks the disk: at least one
        /// of its files must have been written. Refuses up front, without asking
        /// Studio to save, when Studio would answer with a Save As window (a file
        /// whose current version is not an SDLXLIFF - see <see cref="DocumentSave"/>).
        /// Null when saved, else why not. On a window or a stuck call the gate is
        /// handed to that call.
        /// </summary>
        private static string SaveAndWait(EditorDocuments.Doc doc, ref bool handedOff, bool closing = true)
        {
            var tail = closing ? " Nothing was closed." : "";
            var id = doc.Id;

            var t = StudioUiCall.Run(() => EditorDocumentsStudio.SaveTargets(id), DocUiTimeout);
            if (!t.Finished) { handedOff = true; DocumentGate.ExitWhen(t.Pending); return StuckText(t, $"reading where {doc.Label} is saved"); }
            if (t.Outcome == StudioUiCall.Outcome.Failed) return $"Studio could not say where {doc.Label} is saved: {t.Error.Message}. Nothing was saved.{tail}";
            if (t.Value == null) return $"{doc.Label} is no longer open (it was closed meanwhile).";
            var refusal = DocumentSave.PathRefusal(doc.Label, t.Value);
            if (refusal != null) return refusal + tail;
            var before = DocumentSave.WriteTimes(t.Value);

            var r = StudioUiCall.Run(() => EditorDocumentsStudio.Save(id), DocUiTimeout);
            if (!r.Finished) { handedOff = true; DocumentGate.ExitWhen(r.Pending); return StuckText(r, $"saving {doc.Label}"); }
            if (r.Outcome == StudioUiCall.Outcome.Failed) return $"Studio could not save {doc.Label}: {r.Error.Message}.{tail}";
            if (!r.Value) return $"{doc.Label} is no longer open (it was closed meanwhile).";

            var patience = EditorDocuments.SavePatience(doc.Files.Count);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var d = StudioDialogs.Find();
                if (d != null)
                {
                    // Save failures are reported in a message box; it may be up already.
                    System.Threading.Thread.Sleep(StudioUiCall.DialogPatience);
                    d = StudioDialogs.Find();
                    if (d != null) return StudioUiCall.DialogError($"saving {doc.Label}", d) + tail;
                }
                var c = StudioUiCall.Run(() => EditorDocumentsStudio.IsUnsaved(id), DocUiTimeout);
                if (!c.Finished) { handedOff = true; DocumentGate.ExitWhen(c.Pending); return StuckText(c, $"saving {doc.Label}"); }
                if (c.Outcome == StudioUiCall.Outcome.Failed) return $"Studio could not say whether {doc.Label} was saved: {c.Error.Message}.{tail}";
                if (c.Value == null) return $"{doc.Label} is no longer open (it was closed meanwhile).";
                if (c.Value == false)
                {
                    // Clean in memory; give the disk up to 2 s to show the write.
                    for (int k = 0; ; k++)
                    {
                        var unconfirmed = DocumentSave.Unconfirmed(doc.Label, before, DocumentSave.WriteTimes(t.Value));
                        if (unconfirmed == null) return null;
                        if (k >= 4) return unconfirmed + tail;
                        System.Threading.Thread.Sleep(500);
                    }
                }
                if (sw.Elapsed >= patience)
                    return $"Studio had not finished saving {doc.Label} after {(int)patience.TotalSeconds} s." + (closing ? " Nothing was closed; try again later." : " Check list_open_documents in a moment rather than saving again.");
                System.Threading.Thread.Sleep(500);
            }
        }

        /// <summary>
        /// The checks every changing document tool makes before it starts:
        /// no window waiting in Studio, no batch task or open_project running
        /// (close tools; activate only minds open_project), no other document
        /// operation. Null = go ahead, with <see cref="DocumentGate"/> held.
        /// </summary>
        private static BridgeDocumentsResponse StartDocumentOperation(string tool, bool refuseDuringAnyJob)
        {
            var waiting = StudioDialogs.Find();
            if (waiting != null)
                return new BridgeDocumentsResponse
                {
                    Ok = false,
                    Error = "Nothing was done. " + StudioUiCall.AlreadyWaiting(waiting.Describe()),
                    Dialog = waiting.Describe()
                };
            lock (_jobStartLock)
            {
                var busy = GetRunningJob();
                if (busy != null && (refuseDuringAnyJob || busy.Task == "open-project"))
                    return new BridgeDocumentsResponse
                    {
                        Ok = false,
                        Error = $"{busy.Friendly} (jobId \"{busy.Id}\") is still running - wait for it to finish " +
                                $"(poll get_task_status) before {tool}. Nothing was done."
                    };
                if (!DocumentGate.TryEnter(tool))
                    return new BridgeDocumentsResponse { Ok = false, Error = DocumentGateBusy(DocumentGate.Holder) };
            }
            return null;
        }

        internal static string DocumentGateBusy(string holder) =>
            $"Another document operation ({holder ?? "unknown"}) has not finished in Studio yet - usually because Studio " +
            "is waiting for someone to answer a window. Nothing was done; try again once it has (list_open_documents shows the state).";

        /// <summary>Fills <paramref name="response"/> with what is open; false (and
        /// the response says why) when Studio did not answer.</summary>
        private static bool ReadState(BridgeDocumentsResponse response, out List<EditorDocuments.Doc> docs)
        {
            docs = null;
            List<EditorDocuments.Doc> found = null;
            (string Name, string File) active = (null, null);
            var r = StudioUiCall.Run(() =>
            {
                found = EditorDocumentsStudio.Snapshot();
                active = EditorDocumentsStudio.ActiveProject();
                return true;
            }, DocUiTimeout);
            if (r.Outcome == StudioUiCall.Outcome.Done)
            {
                docs = found;
                response.OpenDocuments = ToBridge(found);
                response.ActiveProject = active.Name;
                response.ActiveProjectFile = active.File;
                return true;
            }
            response.Ok = false;
            response.Dialog = r.Dialog?.Describe();
            response.Error = r.Outcome == StudioUiCall.Outcome.Failed
                ? "Could not read Studio's Editor: " + r.Error.Message
                : r.Outcome == StudioUiCall.Outcome.Dialog
                    ? StudioUiCall.AlreadyWaiting(response.Dialog)
                    : $"Studio did not answer within {(int)DocUiTimeout.TotalSeconds} s (busy). Nothing was done; try again.";
            return false;
        }

        private static BridgeDocumentsResponse RefreshDocuments()
        {
            var response = new BridgeDocumentsResponse { Ok = true };
            ReadState(response, out _);
            response.Ok = true;    // the action's own result decides; a missing listing is only missing
            response.Error = null;
            return response;
        }

        private static BridgeDocumentsResponse Fail(BridgeDocumentsResponse response, string error)
        {
            response = response ?? new BridgeDocumentsResponse();
            response.Ok = false;
            response.Error = error;
            response.Note = null;
            return response;
        }

        private static BridgeDocumentsResponse Stuck<T>(StudioUiCall.Result<T> r, string what) =>
            new BridgeDocumentsResponse { Ok = false, Error = StuckText(r, what), Dialog = r.Dialog?.Describe() };

        private static string StuckText<T>(StudioUiCall.Result<T> r, string what) =>
            r.Outcome == StudioUiCall.Outcome.Dialog
                ? StudioUiCall.DialogError(what, r.Dialog)
                : $"Studio has not finished {what} after waiting; it is still busy with it. " +
                  "Check list_open_documents in a moment rather than repeating the request.";

        internal static List<BridgeOpenDocument> ToBridge(IList<EditorDocuments.Doc> docs) =>
            (docs ?? new List<EditorDocuments.Doc>()).Select(d => new BridgeOpenDocument
            {
                Id = d.Id,
                Active = d.Active,
                Unsaved = d.Unsaved,
                Project = d.ProjectName,
                ProjectFile = d.ProjectFile,
                Language = d.Language,
                FileCount = d.Files.Count,
                Files = d.Files.Take(EditorDocuments.FilesListed).ToList()
            }).ToList();
    }
}
