using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sdl.Core.Globalization;
using Sdl.ProjectAutomation.Core;
using Sdl.ProjectAutomation.FileBased;
using Sdl.TranslationStudioAutomation.IntegrationApi;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// MCP <c>open_project</c>, the part that needs Studio: opens a project from
    /// Studio's Projects list as the current project and, if asked, opens its
    /// target files in the Editor.
    ///
    /// <para>Studio's API (same signatures in 2022, 2024 and 2026):
    /// <c>ProjectsController.Open(FileBasedProject)</c> calls Studio's own
    /// <c>IProjectsViewService.OpenProject</c> - what double-clicking a project in
    /// the Projects view does (decompiled with REA from the 2026 DLL, 10 Nov 2026;
    /// <c>ActivateProject</c> ends in the same call).
    /// <c>EditorController.Open(IEnumerable&lt;ProjectFile&gt;, EditingMode)</c>
    /// opens several files as one document, as "Open for Translation" does with
    /// several files selected; <c>Open(ProjectFile, EditingMode)</c> one per
    /// call, each in its own tab (merged: false, issue #140).
    /// <c>ProjectsController.Add(string)</c> adds a .sdlproj to the Projects list
    /// (register: true, issue #140).</para>
    ///
    /// <para>Runs on a pool thread (a background job). The lookup and the file
    /// choice happen off the UI thread; only the Studio calls go to it, through
    /// <see cref="StudioUiCall"/>. While a UI step runs, progress counts the
    /// seconds ("opening 2 file(s) in the Editor (8 s)"). A window Studio shows
    /// that waits for a person (upgrade an old project, project in use) is
    /// detected and named in progress and through <c>onDialog</c>, so the tool
    /// can fail at once instead of the assistant guessing. Past
    /// <see cref="Patience"/> with no such window found, progress still says one
    /// may be open (a WPF or custom window can escape detection): opening is
    /// legitimately slow - two small files took 12 s in Studio 2022 on
    /// 10 Nov 2026 with no message at all - so a short threshold cried wolf.</para>
    /// </summary>
    internal static class ProjectOpenerStudio
    {
        internal sealed class Result
        {
            public bool Ok;
            public string Error;
            public string ProjectName;
            public string ProjectFile;
            public string Language;
            public bool Registered;
            public bool Separate;
            public List<string> OpenedFiles = new List<string>();
            /// <summary>Asked-for files Studio had not shown in a document when the wait ended.</summary>
            public List<string> NotLoaded = new List<string>();
            /// <summary>What is open afterwards (null if it could not be read).</summary>
            public List<EditorDocuments.Doc> Documents;
            public string ActiveProjectName;
            public string ActiveProjectFile;
        }

        /// <summary>How long a UI step may take before progress says a message may
        /// be open in Studio: 30 s, plus 2 s per file opened in the Editor.</summary>
        internal static TimeSpan Patience(int files) => TimeSpan.FromSeconds(30 + 2 * Math.Max(0, files));

        internal static Result Run(string projectQuery, bool allFiles, IList<string> fileNames, string language,
            Action<string> progress, bool register = false, bool merged = true, Action<string> onDialog = null)
        {
            var result = new Result { Separate = !merged };
            try
            {
                progress?.Invoke("finding the project");

                // 1. Which project: this Studio's projects.xml, read off the UI thread.
                var studioDocs = ProjectCreator.RunningStudioDocumentsFolder();
                var xml = studioDocs != null ? Path.Combine(studioDocs, "Projects", "projects.xml") : null;
                // projects.xml can lag behind Studio's live list (a project added
                // moments ago). Only on a miss: ask Studio itself - for a .sdlproj
                // path as for a name (see ProjectOpener.Find).
                var match = ProjectOpener.Find(projectQuery, ProjectOpener.ReadProjectList(xml),
                    () => OnUi(() => LiveProjectList(), progress, onDialog, "looking in Studio's Projects list", 0));
                string projectFile;
                if (match.Project != null)
                    projectFile = match.Project.ProjectFile;
                else
                {
                    // Not in the list. register: true adds an existing .sdlproj -
                    // a change to Studio's list, so only when asked for.
                    projectFile = register ? ProjectOpener.RegistrablePath(projectQuery) : null;
                    if (projectFile == null)
                    {
                        result.Error = match.Error + OtherStudioHint(projectQuery, studioDocs);
                        return result;
                    }
                    RegisterProject(projectFile, progress, onDialog);
                    result.Registered = true;
                }
                result.ProjectFile = projectFile;

                // 2. Studio's own object for it (never a second FileBasedProject on
                // the same file - Studio would then hold two copies of the project).
                progress?.Invoke("opening the project");
                var project = FindLoaded(projectFile, progress, onDialog);
                if (project == null && register && !result.Registered)
                {
                    // projects.xml names it but Studio has not loaded it: adding it
                    // again is how Studio's own File > Open > Open Project recovers.
                    RegisterProject(projectFile, progress, onDialog);
                    result.Registered = true;
                    project = FindLoaded(projectFile, progress, onDialog);
                }
                if (project == null)
                {
                    result.Error = result.Registered
                        ? $"Studio did not list {projectFile} after adding it. Nothing was opened."
                        : $"Studio's Projects list names \"{match.Project.Name}\" but Studio has not loaded it " +
                          $"({projectFile}). Ask again with register: true to add it again, or open it once from the Projects view.";
                    return result;
                }
                result.ProjectName = OnUi(() => SafeName(project), progress, onDialog, "reading the project", 0)
                                     ?? match.Project?.Name ?? Path.GetFileNameWithoutExtension(projectFile);

                // 3. Pick the files before anything visible happens, so a bad file
                // name refuses without opening even the project.
                ProjectOpener.FilePick pick = null;
                if (allFiles || (fileNames != null && fileNames.Count > 0))
                {
                    var refs = TargetFiles(project);
                    pick = ProjectOpener.PickFiles(refs, allFiles, fileNames, language);
                    if (pick.Error != null)
                    {
                        result.Error = "Nothing was opened" + (result.Registered ? " (the project was added to Studio's Projects list)" : "") +
                                       ". " + pick.Error;
                        return result;
                    }
                }

                OnUi(() => { Projects().Open(project); return true; }, progress, onDialog, "opening the project", 0);

                if (pick != null && pick.Files.Count > 0)
                {
                    var files = pick.Files.Select(f => (ProjectFile)f.Tag).ToList();
                    if (merged || files.Count == 1)
                    {
                        OnUi(() =>
                        {
                            var editor = EditorWithView();
                            if (files.Count == 1) editor.Open(files[0], EditingMode.Translation);
                            else editor.Open(files, EditingMode.Translation);
                            return true;
                        }, progress, onDialog, $"opening {files.Count} file(s) in the Editor", files.Count);
                    }
                    else
                    {
                        for (int i = 0; i < files.Count; i++)
                        {
                            var f = files[i];
                            OnUi(() => { EditorWithView().Open(f, EditingMode.Translation); return true; },
                                progress, onDialog, $"opening file {i + 1} of {files.Count} in its own Editor tab ({pick.Files[i].Display})", 1);
                        }
                    }
                    result.Language = pick.Language;
                    result.OpenedFiles = pick.Files.Select(f => f.Display).ToList();

                    // 4. Answer once Studio shows them, so get_active_project and the
                    // editor tools called next see the new document(s).
                    result.NotLoaded = WaitUntilOpen(pick.Files, progress, onDialog);
                }

                ReadState(result, progress, onDialog);
                result.Ok = true;
                return result;
            }
            catch (Exception ex)
            {
                var inner = (ex as AggregateException)?.InnerException ?? ex;
                result.Error = "Opening the project failed: " + inner.Message +
                               ProjectOpener.NotBilingualHint(inner.Message) +
                               (result.Registered ? " (the project was added to Studio's Projects list)" : "");
                try { DiagnosticLog.WriteAlways("OpenProject", "failed for " + projectQuery + ": " + ex); } catch { }
                return result;
            }
        }

        private static void RegisterProject(string projectFile, Action<string> progress, Action<string> onDialog) =>
            OnUi(() => { Projects().Add(projectFile); return true; }, progress, onDialog,
                "adding the project to Studio's Projects list", 0);

        private static FileBasedProject FindLoaded(string projectFile, Action<string> progress, Action<string> onDialog)
        {
            var wanted = ProjectOpener.NormalPath(projectFile);
            return OnUi(() => Projects().GetAllProjects()
                .FirstOrDefault(p => ProjectOpener.NormalPath(SafePath(p)) == wanted), progress, onDialog, "finding the project in Studio", 0);
        }

        /// <summary>
        /// Waits until every file opened is in one of Studio's Editor documents,
        /// up to <see cref="Patience"/>; returns those that are not. A UI call
        /// every half second, each a few milliseconds, so Studio stays responsive.
        /// </summary>
        private static List<string> WaitUntilOpen(IList<ProjectOpener.FileRef> files, Action<string> progress, Action<string> onDialog)
        {
            var want = files.ToDictionary(f => ((ProjectFile)f.Tag).Id, f => f.Display);
            var patience = Patience(files.Count);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var missing = want.Keys.ToList();
            while (true)
            {
                var open = OnUi(() => OpenFileIds(), null, onDialog, "waiting for Studio to show the document(s)", files.Count);
                missing = want.Keys.Where(id => !open.Contains(id)).ToList();
                if (missing.Count == 0 || sw.Elapsed >= patience) break;
                progress?.Invoke(ProgressText($"waiting for Studio to load {missing.Count} of {want.Count} file(s)", sw.Elapsed, patience));
                System.Threading.Thread.Sleep(500);
            }
            return missing.Select(id => want[id]).ToList();
        }

        private static HashSet<Guid> OpenFileIds()
        {
            var ids = new HashSet<Guid>();
            var editor = StudioEditor.Controller;
            if (editor == null) return ids;
            foreach (var d in editor.GetDocuments() ?? Enumerable.Empty<IStudioDocument>())
            {
                try { foreach (var f in d.Files) if (f != null) ids.Add(f.Id); }
                catch { }
            }
            return ids;
        }

        private static void ReadState(Result result, Action<string> progress, Action<string> onDialog)
        {
            try
            {
                OnUi(() =>
                {
                    result.Documents = EditorDocumentsStudio.Snapshot();
                    var (name, file) = EditorDocumentsStudio.ActiveProject();
                    result.ActiveProjectName = name;
                    result.ActiveProjectFile = file;
                    return true;
                }, progress, onDialog, "reading what is open", 0);
            }
            catch { /* the open worked; only the report of it is missing */ }
        }

        // Not StudioEditor.Controller: Open needs the Editor view (see ControllerWithView).
        private static EditorController EditorWithView() =>
            StudioEditor.ControllerWithView ?? throw new InvalidOperationException("Studio's Editor is not available.");

        private static ProjectsController Projects() =>
            SdlTradosStudio.Application?.GetController<ProjectsController>()
            ?? throw new InvalidOperationException("Studio's Projects list is not available.");

        /// <summary>Studio's live list, name + file. UI thread. One GetProjectInfo
        /// per project - only used when projects.xml did not find it.</summary>
        internal static IList<ProjectOpener.Entry> LiveProjectList()
        {
            var list = new List<ProjectOpener.Entry>();
            foreach (var p in Projects().GetAllProjects())
            {
                try
                {
                    var path = SafePath(p);
                    var name = p.GetProjectInfo()?.Name;
                    if (!string.IsNullOrWhiteSpace(name) && path != null)
                        list.Add(new ProjectOpener.Entry { Name = name, ProjectFile = path });
                }
                catch { /* a project Studio cannot read is not one we can open */ }
            }
            return list;
        }

        /// <summary>The project's target-language translatable files. Reads the
        /// project's file list, not the files themselves; off the UI thread.</summary>
        private static List<ProjectOpener.FileRef> TargetFiles(FileBasedProject project)
        {
            var refs = new List<ProjectOpener.FileRef>();
            var info = project.GetProjectInfo();
            foreach (var lang in info.TargetLanguages ?? new Language[0])
            {
                foreach (var f in project.GetTargetLanguageFiles(lang).Where(f => f.Role == FileRole.Translatable))
                {
                    refs.Add(new ProjectOpener.FileRef
                    {
                        Name = f.Name,
                        Folder = f.Folder,
                        Language = lang.IsoAbbreviation,
                        Tag = f
                    });
                }
            }
            return refs;
        }

        /// <summary>" It is in Studio 2024's list, not this Studio's." when another
        /// installed Studio knows the name; else "".</summary>
        private static string OtherStudioHint(string query, string runningStudioDocs)
        {
            try
            {
                var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                foreach (var dir in Directory.GetDirectories(docs, "Studio *"))
                {
                    if (runningStudioDocs != null && string.Equals(dir, runningStudioDocs, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = ProjectOpener.Match(query, ProjectOpener.ReadProjectList(Path.Combine(dir, "Projects", "projects.xml")));
                    if (m.Project != null)
                        return $" \"{m.Project.Name}\" is in the Projects list of {Path.GetFileName(dir)}, not of this Studio: " +
                               "open it in that Studio (list_trados_instances / select_trados_instance if it is running).";
                }
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Runs <paramref name="f"/> on the UI thread; meanwhile progress says
        /// <paramref name="step"/> with the seconds so far. A window that waits for
        /// a person is reported through <paramref name="onDialog"/> once and named
        /// in progress; the call keeps waiting (it cannot be cancelled) and the job
        /// finishes if someone answers it. Without one, past <see cref="Patience"/>
        /// progress says a message may be open in Studio.
        /// </summary>
        private static T OnUi<T>(Func<T> f, Action<string> progress, Action<string> onDialog, string step, int files)
        {
            if (progress != null) progress(step);
            var patience = Patience(files);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string dialog = null;
            var r = StudioUiCall.Run(f, TimeSpan.MaxValue, stopOnDialog: false,
                onDialog: d =>
                {
                    dialog = d?.Describe();   // null: the window has gone
                    progress?.Invoke(ProgressWithDialog(step, sw.Elapsed, patience, dialog));
                    onDialog?.Invoke(dialog);
                },
                onTick: elapsed => progress?.Invoke(ProgressWithDialog(step, elapsed, patience, dialog)));
            if (r.Outcome == StudioUiCall.Outcome.Failed) throw r.Error;
            return r.Value;
        }

        /// <summary>"opening 2 file(s) in the Editor (12 s)"; past the patience,
        /// "… (45 s) – this is taking long: Studio may be showing a message".</summary>
        internal static string ProgressText(string step, TimeSpan elapsed, TimeSpan patience) =>
            ProgressWithDialog(step, elapsed, patience, null);

        /// <summary>As above; with a window found, "… (8 s) – waiting for a window
        /// in Studio: \"Title\": text | OK" at once.</summary>
        internal static string ProgressWithDialog(string step, TimeSpan elapsed, TimeSpan patience, string dialog)
        {
            var text = $"{step} ({(int)elapsed.TotalSeconds} s)";
            if (dialog != null) return text + " – waiting for a window in Studio: " + dialog;
            return elapsed < patience
                ? text
                : text + " – this is taking long: Studio may be showing a message (answer it there)";
        }

        private static string SafeName(FileBasedProject p)
        {
            try { return p?.GetProjectInfo()?.Name; } catch { return null; }
        }

        private static string SafePath(FileBasedProject p)
        {
            try { return p?.FilePath; } catch { return null; }
        }
    }
}
