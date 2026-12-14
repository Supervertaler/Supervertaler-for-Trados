using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// save_document's checks, without Studio (testable offline).
    ///
    /// <para><b>Why Studio sometimes asks "Save As".</b> Studio saves each file of
    /// a document to the path it gets from <c>TranslatableDocument.GetBilingualFilePath</c>
    /// (Studio 2022, 2024 and 2026 alike, read from Sdl.TranslationStudio.Editor):
    /// the file's current path in the project when that is an SDLXLIFF and the
    /// project is not an "in place" one; otherwise it proposes
    /// <c>&lt;file&gt;_&lt;source&gt;_&lt;target&gt;.sdlxliff</c> and opens a modal Save
    /// As window. A file's current path is its newest version, and Studio's
    /// Generate Target Translations (MCP export_target) adds the generated native
    /// file - e.g. <c>en-GB\page.html</c> - as a new version of the target file
    /// (<c>GenerateTargetTranslationTask</c> calls <c>ILanguageFile.UploadNewVersion</c>).
    /// A document still open in the Editor then has no SDLXLIFF to save to, and
    /// its next save asks where to (issue seen 12 Dec 2026, an unattended pipeline:
    /// the MCP call timed out behind the window).</para>
    /// </summary>
    internal static class DocumentSave
    {
        internal sealed class Target
        {
            /// <summary>The file as list_open_documents names it (folder\name).</summary>
            public string Display;
            /// <summary>Where Studio will save it: the file's current version in the project.</summary>
            public string Path;
        }

        internal static bool IsSdlxliff(string path) =>
            !string.IsNullOrEmpty(path) && path.EndsWith(".sdlxliff", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Null when Studio can save every file of the document without asking;
        /// otherwise why not, as a sentence that says nothing was saved.
        /// </summary>
        internal static string PathRefusal(string docLabel, IList<Target> files)
        {
            var bad = (files ?? new List<Target>()).Where(f => !IsSdlxliff(f.Path)).ToList();
            if (bad.Count == 0) return null;
            var first = bad[0];
            var name = string.IsNullOrEmpty(first.Path) ? "no file" : System.IO.Path.GetFileName(first.Path);
            var more = bad.Count > 1 ? $" (and {bad.Count - 1} more of its files)" : "";
            return $"Nothing was saved. Studio has no SDLXLIFF file to save {docLabel} to: the project now lists " +
                   $"\"{name}\" as the current version of {first.Display}{more}. Studio's Generate Target Translations " +
                   "(export_target) does that when it runs while the document is open. Saving now would make Studio ask " +
                   "where to save it, in a window no one here can answer. The changes are still in the Editor: someone in " +
                   "Studio has to save them with File > Save As" +
                   (SdlxliffBeside(first.Path) is string s ? $", choosing {s}" : "") + ".";
        }

        /// <summary>The SDLXLIFF next to a native target file ("page.html" -> "page.html.sdlxliff"), if it exists.</summary>
        internal static string SdlxliffBeside(string nativePath)
        {
            if (string.IsNullOrEmpty(nativePath) || IsSdlxliff(nativePath)) return null;
            var candidate = nativePath + ".sdlxliff";
            try { return File.Exists(candidate) ? candidate : null; } catch { return null; }
        }

        /// <summary>
        /// Null when export_target may run; otherwise why not: a document of the
        /// project is open in the Editor. Generate Target Translations makes the
        /// generated file the newest version of each target file, so an open
        /// document could not be saved afterwards (Studio would show Save As).
        /// </summary>
        internal static string ExportRefusal(string projectName, IList<EditorDocuments.Doc> openOfProject)
        {
            var open = openOfProject ?? new List<EditorDocuments.Doc>();
            if (open.Count == 0) return null;
            var which = string.Join("; ", open.Take(5).Select(d => d.Label)) + (open.Count > 5 ? $" and {open.Count - 5} more" : "");
            var unsaved = open.Count(d => d.Unsaved);
            return $"export_target was not started: {open.Count} document(s) of project \"{projectName}\" are open in the Editor ({which})" +
                   (unsaved > 0 ? $", {unsaved} with unsaved changes" : "") + ". Studio's Generate Target Translations records " +
                   "each generated file as the newest version of its file, and a document still open can then no longer be " +
                   "saved (Studio would ask where to save it). Close them first - close_project with save: true saves and " +
                   "closes them all - then run export_target (with project, if another project's document is still open).";
        }

        /// <summary>Last-write times, UTC; a missing or unreadable file gives DateTime.MinValue.</summary>
        internal static Dictionary<string, DateTime> WriteTimes(IEnumerable<Target> files)
        {
            var d = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files ?? Enumerable.Empty<Target>())
            {
                if (string.IsNullOrEmpty(f.Path) || d.ContainsKey(f.Path)) continue;
                try { d[f.Path] = File.Exists(f.Path) ? File.GetLastWriteTimeUtc(f.Path) : DateTime.MinValue; }
                catch { d[f.Path] = DateTime.MinValue; }
            }
            return d;
        }

        /// <summary>
        /// Null when the save reached the disk: at least one of the document's
        /// files was written after <paramref name="before"/> was taken. (Studio
        /// may leave an unchanged file of a merged document alone.) Otherwise why
        /// the save cannot be confirmed.
        /// </summary>
        internal static string Unconfirmed(string docLabel, IDictionary<string, DateTime> before, IDictionary<string, DateTime> after)
        {
            if (before == null || before.Count == 0) return $"Studio reported {docLabel} saved, but none of its files could be checked on disk.";
            foreach (var kv in before)
                if (after != null && after.TryGetValue(kv.Key, out var t) && t > kv.Value) return null;
            return $"Studio reported {docLabel} saved, but none of its files on disk changed " +
                   $"({string.Join(", ", before.Keys.Take(3).Select(System.IO.Path.GetFileName))}). Treat it as not saved; " +
                   "check in Studio.";
        }

        /// <summary>
        /// The handshake's "activeFile" for a document: the file of the active
        /// segment, else - a document opened through the API has no active segment
        /// until someone clicks in it - its file, or its first file "(+N more)".
        /// </summary>
        internal static string ActiveFileName(string activeSegmentFile, IList<string> fileNames)
        {
            if (!string.IsNullOrEmpty(activeSegmentFile)) return activeSegmentFile;
            var names = (fileNames ?? new List<string>()).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (names.Count == 0) return null;
            return names.Count == 1 ? names[0] : $"{names[0]} (+{names.Count - 1} more)";
        }
    }
}
