using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Supervertaler.Core;

namespace Supervertaler.Trados.Core
{
    /// <summary>What to do when the chosen folder already holds other images.</summary>
    internal enum OtherImagesAnswer { ExtractAnyway, ChooseAnother, Cancel }

    /// <summary>One run of FigureLens step 1, as it ended.</summary>
    internal sealed class FigureExtractionResult
    {
        /// <summary>Null when it ran (or the user cancelled); otherwise why nothing was extracted.</summary>
        public string Error;
        /// <summary>The user chose Cancel or "Choose another folder" when asked about other images: nothing was written.</summary>
        public bool NotRun;
        public OtherImagesAnswer? Answer;
        public string Folder;
        public int Total;
        /// <summary>Per document: its file name, how many files, the subfolder (null when the folder itself), labels refused.</summary>
        public List<(string Document, int Files, string Subfolder, bool LabelsRefused)> Documents =
            new List<(string, int, string, bool)>();
    }

    /// <summary>
    /// FigureLens step 1: the images of the project's Word documents into its
    /// images folder, without ever silently mixing them with images that were
    /// already there.
    ///
    /// <para>Extracted into a temporary folder first, so the names that will be
    /// written are known before anything is touched: an image already in the
    /// target under one of those names is an earlier extraction (replaced, as
    /// before); any other image is not ours, and step 2 would describe it with
    /// the rest, so the user is asked. The temporary folder is deleted however
    /// the run ends.</para>
    ///
    /// <para>Scale: the files are copied twice. For a patent's 50 drawings of a
    /// few hundred KB each that is a few seconds at most; a document's images
    /// are already in memory-sized parts.</para>
    /// </summary>
    internal static class FigureExtraction
    {
        /// <summary>The folder offered when the project has none: "Images" next to its .sdlproj.</summary>
        public static string DefaultFolder(string projectFilePath)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath)) return null;
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(projectFilePath));
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "Images");
            }
            catch { return null; }
        }

        /// <summary>
        /// Extracts every document's images into <paramref name="folder"/> (one
        /// subfolder per document when more than one holds images). When the
        /// folder already holds image files that this run would not write,
        /// <paramref name="ask"/> is called with the folder and how many, before
        /// anything is written. <paramref name="ask"/> may be null only when the
        /// caller accepts mixing (never in the plugin).
        /// </summary>
        public static FigureExtractionResult Run(IList<string> docxWithImages, string folder,
            Func<string, int, OtherImagesAnswer> ask)
        {
            var result = new FigureExtractionResult { Folder = folder };
            if (string.IsNullOrWhiteSpace(folder)) { result.Error = "No images folder."; return result; }
            if (docxWithImages == null || docxWithImages.Count == 0) { result.Error = "No images found in this project's Word documents."; return result; }

            var temp = Path.Combine(Path.GetTempPath(), "sv-figurelens-" + Guid.NewGuid().ToString("N"));
            try
            {
                // 1. Into the temporary folder, laid out as the target will be.
                bool several = docxWithImages.Count > 1;
                var planned = new List<(string Doc, string Sub, DocxImageSet Set)>();
                foreach (var f in docxWithImages)
                {
                    var sub = several ? SafeName(Path.GetFileNameWithoutExtension(f)) : null;
                    var t = sub == null ? temp : Path.Combine(temp, sub);
                    Directory.CreateDirectory(t);
                    var set = DocxImageExtractor.Extract(f, false, t);
                    // The caller counted images in it a moment ago; none saved now
                    // means it has gone or cannot be read. Said, and nothing made.
                    if (set.SavedFiles.Count == 0)
                    {
                        result.Error = "No images could be taken out of " + Path.GetFileName(f)
                            + " (it may have been moved, or be open elsewhere). Nothing was extracted.";
                        return result;
                    }
                    planned.Add((f, sub, set));
                }

                // 2. What is in the target that this run would not write.
                int others = CountOtherImages(folder, temp, planned.Select(p => p.Sub).ToList());
                if (others > 0)
                {
                    var answer = ask?.Invoke(folder, others) ?? OtherImagesAnswer.ExtractAnyway;
                    result.Answer = answer;
                    if (answer != OtherImagesAnswer.ExtractAnyway) { result.NotRun = true; return result; }
                }

                // 3. Copy across, replacing an earlier extraction's files.
                foreach (var p in planned)
                {
                    var from = p.Sub == null ? temp : Path.Combine(temp, p.Sub);
                    var to = p.Sub == null ? folder : Path.Combine(folder, p.Sub);
                    Directory.CreateDirectory(to);
                    int n = 0;
                    foreach (var file in Directory.EnumerateFiles(from))
                    {
                        File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
                        n++;
                    }
                    result.Total += n;
                    result.Documents.Add((Path.GetFileName(p.Doc), n, p.Sub, p.Set.Method == LabelingMethod.Refused));
                }
                return result;
            }
            catch (Exception ex)
            {
                result.Error = "The images could not be extracted to " + folder + ": " + ex.Message;
                return result;
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>
        /// Image files in <paramref name="folder"/> (and in the subfolders this run
        /// writes to) whose names this run would not write. A folder that does
        /// not exist yet holds none.
        /// </summary>
        internal static int CountOtherImages(string folder, string staged, IList<string> subfolders)
        {
            if (!Directory.Exists(folder)) return 0;
            int count = 0;
            bool several = subfolders.Any(s => s != null);
            // The folder itself: with several documents nothing is written there,
            // so every image in it is someone else's.
            count += Others(folder, several ? null : staged);
            if (several)
                foreach (var s in subfolders.Distinct(StringComparer.OrdinalIgnoreCase))
                    count += Others(Path.Combine(folder, s), Path.Combine(staged, s));
            return count;
        }

        private static int Others(string folder, string staged)
        {
            if (!Directory.Exists(folder)) return 0;
            var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (staged != null && Directory.Exists(staged))
                foreach (var f in Directory.EnumerateFiles(staged)) ours.Add(Path.GetFileName(f));
            return ReferenceImages.List(folder).Count(i => !ours.Contains(Path.GetFileName(i.Path)));
        }

        private static string SafeName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? "document" : name;
        }
    }
}
