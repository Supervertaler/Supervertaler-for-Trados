using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// MCP list_open_documents / activate_document / close_document /
    /// close_project (issue #140), the part that needs no Studio: which open
    /// document a request means, and whether closing it could lose work.
    /// Studio types stay out of this file so tools\document_tools_test.ps1 can
    /// test it against the built DLL. The Studio part is
    /// <see cref="EditorDocumentsStudio"/>.
    /// </summary>
    internal static class EditorDocuments
    {
        /// <summary>File names listed per document; the count is always given.</summary>
        internal const int FilesListed = 20;

        /// <summary>One Editor tab, as the tools report it.</summary>
        internal sealed class Doc
        {
            /// <summary>Stable while the tab is open: the smallest Studio file id
            /// among its files (a file is open in one tab at most).</summary>
            public string Id;
            public string ProjectName;
            public string ProjectFile;
            public string Language;
            /// <summary>All its files, folder\name.sdlxliff.</summary>
            public List<string> Files = new List<string>();
            public bool Unsaved;
            public bool Active;
            /// <summary>The Studio document, carried through untouched.</summary>
            public object Tag;

            public string Label => Files.Count == 0 ? "(no files)"
                : Files.Count == 1 ? "\"" + Files[0] + "\""
                : $"\"{Files[0]}\" and {Files.Count - 1} more file(s)";
        }

        internal sealed class MatchResult
        {
            public Doc Doc;
            public string Error;
        }

        /// <summary>The id of a document from its files' Studio ids: the smallest,
        /// so the order Studio lists them in does not matter. Null for none.</summary>
        internal static string IdFor(IEnumerable<Guid> fileIds)
        {
            var ids = (fileIds ?? Enumerable.Empty<Guid>()).Select(g => g.ToString("N")).ToList();
            return ids.Count == 0 ? null : ids.OrderBy(x => x, StringComparer.Ordinal).First();
        }

        /// <summary>
        /// The open document <paramref name="query"/> means: its id (from
        /// list_open_documents), else the name of one of its files (with or
        /// without .sdlxliff, with or without its folder, ignoring case).
        /// A file name in several open documents is refused with their ids.
        /// No partial names: closing the wrong tab is worse than asking.
        /// </summary>
        internal static MatchResult Match(string query, IList<Doc> docs)
        {
            query = (query ?? "").Trim().Trim('"').Trim();
            docs = docs ?? new List<Doc>();
            if (docs.Count == 0)
                return new MatchResult { Error = "No document is open in Studio's Editor." };
            if (query.Length == 0)
                return new MatchResult { Error = "Say which document: its id from list_open_documents, or the name of one of its files. " + Listing(docs) };

            var byId = docs.FirstOrDefault(d => string.Equals(d.Id, query, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return new MatchResult { Doc = byId };

            var hits = docs.Where(d => d.Files.Any(f => FileMatches(f, query))).ToList();
            if (hits.Count == 1) return new MatchResult { Doc = hits[0] };
            if (hits.Count > 1)
                return new MatchResult
                {
                    Error = $"{hits.Count} open documents have a file called \"{query}\". Give the document id: " +
                            string.Join("; ", hits.Select(d => d.Id + " (" + d.Label + ", " + d.ProjectName + ")")) + "."
                };
            return new MatchResult { Error = $"No open document has the id or a file called \"{query}\". " + Listing(docs) };
        }

        private static bool FileMatches(string file, string q)
        {
            q = q.Replace('/', '\\').TrimStart('\\');
            bool Eq(string a) => string.Equals(a, q, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(a, q + ".sdlxliff", StringComparison.OrdinalIgnoreCase);
            return Eq(file) || Eq(Path.GetFileName(file));
        }

        /// <summary>"Open: id1 (label), id2 (label)." - at most 10.</summary>
        internal static string Listing(IList<Doc> docs) =>
            "Open documents: " + string.Join("; ", docs.Take(10).Select(d => d.Id + " " + d.Label)) +
            (docs.Count > 10 ? $" and {docs.Count - 10} more" : "") + ".";

        /// <summary>
        /// Why closing <paramref name="d"/> must not go ahead, or null when it may.
        /// Unsaved changes need save: true. save: false cannot be honoured on an
        /// unsaved document: Studio's Close asks the user whether to save
        /// (AbstractInternalDocument.Close, in Studio 2022, 2024 and 2026), and
        /// its API has no way to throw the changes away without that question.
        /// </summary>
        internal static string CloseRefusal(Doc d, bool? save)
        {
            if (d == null || !d.Unsaved || save == true) return null;
            if (save == null)
                return $"{d.Label} has unsaved changes. Nothing was closed. Pass save: true to save and close it, " +
                       "or ask the user what to do with the changes.";
            return $"{d.Label} has unsaved changes, and Studio cannot close a document without asking the user " +
                   "whether to save them - its API has no way to discard them silently. Nothing was closed. " +
                   "Pass save: true, or ask the user to close it in Studio.";
        }

        /// <summary>
        /// Why close_project must not go ahead, or null: the same rule as
        /// <see cref="CloseRefusal"/> over every open document of the project,
        /// naming the unsaved ones (at most 10).
        /// </summary>
        internal static string ProjectCloseRefusal(string projectName, IList<Doc> projectDocs, bool? save)
        {
            var unsaved = (projectDocs ?? new List<Doc>()).Where(d => d.Unsaved).ToList();
            if (unsaved.Count == 0 || save == true) return null;
            var which = string.Join("; ", unsaved.Take(10).Select(d => d.Label)) + (unsaved.Count > 10 ? $" and {unsaved.Count - 10} more" : "");
            var head = $"{unsaved.Count} open document(s) of project \"{projectName}\" have unsaved changes ({which}). Nothing was closed. ";
            return save == null
                ? head + "Pass save: true to save them and close the project, or ask the user what to do with the changes."
                : head + "Studio cannot close a document without asking the user whether to save it - its API has no way to discard " +
                         "the changes silently. Pass save: true, or ask the user to close those documents in Studio.";
        }

        /// <summary>The documents of one project (compared by .sdlproj path).</summary>
        internal static List<Doc> OfProject(IList<Doc> docs, string projectFile)
        {
            var want = ProjectOpener.NormalPath(projectFile);
            return (docs ?? new List<Doc>()).Where(d => want != null && ProjectOpener.NormalPath(d.ProjectFile) == want).ToList();
        }

        /// <summary>The longest Studio may take to save before a close gives up:
        /// 30 s plus 1 s per file, at most 120 s (the tool answers within the MCP
        /// server's 5-minute limit with room to spare).</summary>
        internal static TimeSpan SavePatience(int files) =>
            TimeSpan.FromSeconds(Math.Min(120, 30 + Math.Max(0, files)));
    }
}
