using System;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using Supervertaler.Trados.Core.Export;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The number Proofread and Revise give a segment, in the request, in
    /// # DOCUMENT CONTENT, in the reply they read back and on the Reports tab:
    /// the one Trados Studio shows in its grid (<see cref="BatchSegment.Number"/>),
    /// as Translate has used since 213.
    ///
    /// <para>Until 214 they used a number of their own: the segment's id where
    /// it was a whole number, and a running count otherwise, while # DOCUMENT
    /// CONTENT counted 1, 2, 3 down the whole document. A merge leaves a gap in
    /// Studio's numbers and a split gives "331 a", so after either the two
    /// disagreed, and a citation in an Evidence line pointed at the wrong
    /// segment; in a document of several files the document block ran on
    /// through all of them while the requests started again at 1.</para>
    /// </summary>
    public static class ReviewNumber
    {
        /// <summary>What a request's [SEGMENT ...] header and a reply parser
        /// accept as a number: digits, and a letter for a split segment.</summary>
        internal const string Pattern = @"\d+(?:\s?[a-zA-Z])?";

        /// <summary>The segment's number as Studio shows it ("12", "331 a"), or
        /// its position when Studio's is not known.</summary>
        public static string Of(BatchSegment segment) =>
            segment == null ? "" :
            !string.IsNullOrWhiteSpace(segment.Number) ? segment.Number.Trim()
                : (segment.Index + 1).ToString(CultureInfo.InvariantCulture);

        /// <summary>The number as a [SEGMENT ...] header writes it: padded to four
        /// digits, any split letter kept ("0012", "0331a").</summary>
        public static string Header(string number) => SegmentNumber.Display(SegmentNumber.Canonical(number), 4);

        /// <summary>The number as a lookup key: "331 a", "0331A" and "331a" are
        /// one segment.</summary>
        public static string Key(string number) => SegmentNumber.Canonical(number);

        /// <summary>The whole-number part ("331" of "331 a"), for sorting; 0
        /// when there is none.</summary>
        public static int Numeric(string number)
        {
            var key = Key(number);
            int i = 0;
            while (i < key.Length && char.IsDigit(key[i])) i++;
            return i > 0 && int.TryParse(key.Substring(0, i), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        }
    }

    /// <summary>
    /// One segment of the document as Proofread's and Revise's # DOCUMENT
    /// CONTENT shows it: its number as Studio shows it, its file in a document
    /// of several, and both sides with their tags as placeholders.
    /// </summary>
    public sealed class ReviewDocumentSegment
    {
        public ReviewDocumentSegment(string number, string file, string source, string target)
        {
            Number = number ?? "";
            File = string.IsNullOrEmpty(file) ? null : file;
            Source = source ?? "";
            Target = target ?? "";
        }

        /// <summary>The number Studio shows: "12", "331 a".</summary>
        public string Number { get; }

        /// <summary>The file, in a document of several files; null otherwise.</summary>
        public string File { get; }

        public string Source { get; }
        public string Target { get; }

        /// <summary>Segments numbered 1..N in one file, for a caller (a test)
        /// that has only the texts.</summary>
        public static List<ReviewDocumentSegment> Sequential(IList<(string source, string target)> pairs)
        {
            var list = new List<ReviewDocumentSegment>(pairs?.Count ?? 0);
            if (pairs == null) return list;
            for (int i = 0; i < pairs.Count; i++)
                list.Add(new ReviewDocumentSegment((i + 1).ToString(CultureInfo.InvariantCulture), null, pairs[i].source, pairs[i].target));
            return list;
        }
    }

    /// <summary>
    /// The segments of Proofread's and Revise's # DOCUMENT CONTENT, and whether
    /// a request leaves it nothing to add.
    /// </summary>
    public static class ReviewDocument
    {
        /// <summary>
        /// The document's segments as [SEGMENT NNNN] blocks, numbered as Studio
        /// numbers them - the numbers the request's headers carry - with a
        /// heading where each file of a merged document starts, since Studio
        /// numbers each file from 1. <paramref name="translatedOnly"/> leaves out
        /// segments with no translation; <paramref name="targetOnly"/> writes
        /// the translation alone. Returns false when nothing was written.
        /// </summary>
        public static bool AppendSegments(StringBuilder sb, IList<ReviewDocumentSegment> segments,
            bool targetOnly, bool translatedOnly)
        {
            if (segments == null || segments.Count == 0) return false;
            var files = Files(segments);
            var body = new StringBuilder(segments.Count * (targetOnly ? 80 : 160));
            string headed = null;
            foreach (var s in segments)
            {
                if (s == null) continue;
                if (translatedOnly && IsBlank(s.Target)) continue;
                if (files.Count > 1 && s.File != null && s.File != headed)
                {
                    body.Append("## File ").Append(files.IndexOf(s.File) + 1).Append(" of ").Append(files.Count)
                        .Append(": ").AppendLine(s.File);
                    body.AppendLine();
                    headed = s.File;
                }
                body.Append("[SEGMENT ").Append(ReviewNumber.Header(s.Number)).AppendLine("]");
                if (!targetOnly) body.Append("Source: ").AppendLine(s.Source);
                body.Append(targetOnly ? "" : "Target: ").AppendLine(s.Target);
                body.AppendLine();
            }
            if (body.Length == 0) return false;
            if (files.Count > 1)
            {
                sb.Append("This document is made up of ").Append(files.Count)
                  .AppendLine(" files. Studio numbers the segments of each file separately, starting again at 1,");
                sb.AppendLine("and so does this list: a segment is identified by its file and its number.");
                sb.AppendLine();
            }
            sb.Append(body);
            return true;
        }

        /// <summary>The files the segments name, each once, in document order.</summary>
        public static List<string> Files(IList<ReviewDocumentSegment> segments)
        {
            var files = new List<string>();
            if (segments == null) return files;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in segments)
                if (s?.File != null && seen.Add(s.File)) files.Add(s.File);
            return files;
        }

        /// <summary>
        /// True when <paramref name="request"/> holds every segment # DOCUMENT
        /// CONTENT would list (by file and number), so the block would only
        /// repeat the request: Clipboard Mode's one request, or an API run of
        /// one request on a short document. <paramref name="translatedOnly"/>:
        /// the block lists only translated segments (Revise, and Proofread's
        /// check of the translation alone). Linear in the document's size.
        /// </summary>
        public static bool RequestHoldsWholeDocument(IList<BatchSegment> request,
            IList<ReviewDocumentSegment> document, bool translatedOnly)
        {
            if (request == null || request.Count == 0 || document == null || document.Count == 0) return false;
            var inRequest = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in request)
                if (s != null) inRequest.Add(KeyOf(s.File, ReviewNumber.Of(s)));
            int listed = 0;
            foreach (var d in document)
            {
                if (d == null || (translatedOnly && IsBlank(d.Target))) continue;
                listed++;
                if (!inRequest.Contains(KeyOf(d.File, d.Number))) return false;
            }
            return listed > 0;
        }

        /// <summary>What a request says in place of # DOCUMENT CONTENT when it
        /// holds the whole document: every segment counted (Proofread).</summary>
        public const string WholeDocumentLine = "The segments below are the whole document, in reading order.";

        /// <summary>The same when only translated segments counted (Revise, and
        /// Proofread's Translation only): segments not yet translated are not in
        /// the request, so it must not call itself the whole document.</summary>
        public const string AllTranslatedLine = "These are all the translated segments of the document, in reading order.";

        /// <summary>The line for a request that holds the whole document, as
        /// <see cref="RequestHoldsWholeDocument"/> decided it.</summary>
        public static string WholeLine(bool translatedOnly) => translatedOnly ? AllTranslatedLine : WholeDocumentLine;

        private static string KeyOf(string file, string number) =>
            (file ?? "").ToLowerInvariant() + "|" + ReviewNumber.Key(number);

        private static bool IsBlank(string target) =>
            string.IsNullOrWhiteSpace(SegmentTagHandler.StripTagPlaceholders(target ?? ""));
    }
}
