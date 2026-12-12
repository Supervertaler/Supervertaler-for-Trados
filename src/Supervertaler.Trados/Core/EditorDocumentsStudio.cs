using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sdl.ProjectAutomation.FileBased;
using Sdl.TranslationStudioAutomation.IntegrationApi;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The Studio side of the document tools (issue #140). Every member runs on
    /// Studio's UI thread (through <see cref="StudioUiCall"/>), and a document
    /// is looked up again by its id in every call, never kept between calls:
    /// a tab can be closed by the user between two MCP requests, and a kept
    /// <see cref="IStudioDocument"/> would then be a closed one.
    ///
    /// <para>Studio's API, the same in 2022, 2024 and 2026 (read from the
    /// IntegrationApi and Editor DLLs, 12 Dec 2026): <c>GetDocuments</c>,
    /// <c>Activate</c>, <c>Save</c> and <c>Close</c> go to Studio's editor
    /// service and need no Editor view, so <see cref="StudioEditor.Controller"/>
    /// serves. <c>Save</c> schedules a save job: the document is saved when
    /// <c>IsDirty</c> turns false, not when Save returns. <c>Close</c> on a dirty
    /// document asks the user whether to save, which is why
    /// <see cref="EditorDocuments.CloseRefusal"/> exists.</para>
    /// </summary>
    internal static class EditorDocumentsStudio
    {
        private static EditorController Editor() =>
            StudioEditor.Controller ?? throw new InvalidOperationException("Studio's Editor is not available.");

        /// <summary>What is open: one entry per Editor tab, in Studio's order. UI thread.
        /// Reads the documents' file lists only, never their segments.</summary>
        internal static List<EditorDocuments.Doc> Snapshot()
        {
            var editor = Editor();
            var activeId = IdOf(editor.ActiveDocument);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<EditorDocuments.Doc>();
            foreach (var d in editor.GetDocuments() ?? Enumerable.Empty<IStudioDocument>())
            {
                var files = SafeFiles(d);
                var doc = new EditorDocuments.Doc
                {
                    Id = EditorDocuments.IdFor(files.Select(f => f.Id)),
                    Files = files.Select(f => Path.Combine(f.Folder ?? "", f.Name ?? "").TrimStart('\\')).ToList(),
                    Language = files.Select(f => f.Language?.IsoAbbreviation).FirstOrDefault(l => !string.IsNullOrEmpty(l)),
                    Tag = d
                };
                try { doc.Unsaved = d.IsDirty; } catch { doc.Unsaved = true; /* unknown: assume work to lose */ }
                doc.Active = doc.Id != null && doc.Id == activeId;
                var project = SafeProject(d);
                doc.ProjectFile = SafePath(project);
                if (doc.ProjectFile != null)
                {
                    if (!names.TryGetValue(doc.ProjectFile, out var name))
                    {
                        try { name = project.GetProjectInfo()?.Name; } catch { name = null; }
                        names[doc.ProjectFile] = name;
                    }
                    doc.ProjectName = name;
                }
                if (doc.Id != null) list.Add(doc);
            }
            return list;
        }

        /// <summary>The current project in Studio's Projects view: name and .sdlproj, or nulls. UI thread.</summary>
        internal static (string Name, string File) ActiveProject()
        {
            try
            {
                var p = SdlTradosStudio.Application?.GetController<ProjectsController>()?.CurrentProject;
                if (p == null) return (null, null);
                string name = null;
                try { name = p.GetProjectInfo()?.Name; } catch { }
                return (name, SafePath(p));
            }
            catch { return (null, null); }
        }

        /// <summary>The open document with this id, or null if it has been closed. UI thread.</summary>
        internal static IStudioDocument Find(string id) =>
            id == null ? null : (Editor().GetDocuments() ?? Enumerable.Empty<IStudioDocument>()).FirstOrDefault(d => IdOf(d) == id);

        /// <summary>Activates the document; false if it is no longer open. UI thread.</summary>
        internal static bool Activate(string id)
        {
            var d = Find(id);
            if (d == null) return false;
            Editor().Activate(d);
            return true;
        }

        /// <summary>Starts saving the document; false if it is no longer open. UI thread.
        /// Saved once <see cref="IsUnsaved"/> says false.</summary>
        internal static bool Save(string id)
        {
            var d = Find(id);
            if (d == null) return false;
            Editor().Save(d);
            return true;
        }

        /// <summary>Where Studio will save each file of the document (its current
        /// version in the project), or null if it is no longer open. UI thread.
        /// See <see cref="DocumentSave"/> for why this can be a native file.</summary>
        internal static List<DocumentSave.Target> SaveTargets(string id)
        {
            var d = Find(id);
            if (d == null) return null;
            return SafeFiles(d).Select(f =>
            {
                string path;
                try { path = f.LocalFilePath; } catch { path = null; }
                return new DocumentSave.Target
                {
                    Display = Path.Combine(f.Folder ?? "", f.Name ?? "").TrimStart('\\'),
                    Path = path
                };
            }).ToList();
        }

        /// <summary>True/false = unsaved or not; null = no longer open. UI thread.</summary>
        internal static bool? IsUnsaved(string id)
        {
            var d = Find(id);
            if (d == null) return null;
            try { return d.IsDirty; } catch { return true; }
        }

        /// <summary>
        /// Closes the document, unless it has unsaved changes again (the user
        /// typed in it since the check): then it refuses rather than let Studio
        /// ask. Returns null when closed or already gone, else why not. UI thread.
        /// </summary>
        internal static string Close(string id)
        {
            var d = Find(id);
            if (d == null) return null;
            bool dirty;
            try { dirty = d.IsDirty; } catch { dirty = true; }
            if (dirty) return "the document has unsaved changes again (it was edited meanwhile); nothing was closed";
            Editor().Close(d);
            return null;
        }

        /// <summary>
        /// close_project: closes every Editor document of the project, the way
        /// clicking each tab's X does, and nothing else. Deliberately NOT
        /// <c>ProjectsController.Close</c>: that one also calls
        /// <c>IProject.Archive</c>, which marks the project archived and drops it
        /// from the Projects list - not what anyone means by "close" (Michael,
        /// 12 Dec 2026). The project, its status and the list stay as they are.
        /// Refuses (returns why), closing nothing, if one of its documents has
        /// unsaved changes again, so Studio never asks. Null = all closed. UI thread.
        /// </summary>
        internal static string CloseProjectDocuments(string projectFile)
        {
            var ofProject = EditorDocuments.OfProject(Snapshot(), projectFile);
            var dirty = ofProject.Where(d => d.Unsaved).ToList();
            if (dirty.Count > 0)
                return "these documents of the project have unsaved changes again (edited meanwhile): " +
                       string.Join(", ", dirty.Select(d => d.Label)) + "; nothing was closed";
            var editor = Editor();
            foreach (var doc in ofProject)
            {
                // Looked up again: closing one tab can close or change another.
                var d = Find(doc.Id);
                if (d != null) editor.Close(d);
            }
            return null;
        }

        internal static string IdOf(IStudioDocument d) =>
            d == null ? null : EditorDocuments.IdFor(SafeFiles(d).Select(f => f.Id));

        private static List<Sdl.ProjectAutomation.Core.ProjectFile> SafeFiles(IStudioDocument d)
        {
            try { return (d?.Files ?? Enumerable.Empty<Sdl.ProjectAutomation.Core.ProjectFile>()).Where(f => f != null).ToList(); }
            catch { return new List<Sdl.ProjectAutomation.Core.ProjectFile>(); }
        }

        private static FileBasedProject SafeProject(IStudioDocument d)
        {
            try { return d?.Project as FileBasedProject; } catch { return null; }
        }

        private static string SafePath(FileBasedProject p)
        {
            try { return p?.FilePath; } catch { return null; }
        }
    }
}
