using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Supervertaler.Core;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The requests and replies of a Revise run on the Batch Operations tab: the
    /// translator's prompt describes a change to make to translations that exist
    /// (a form of address, a spelling convention, a client rule that changed, a
    /// term whose change reaches the grammar), and the reply proposes a revised
    /// target for each segment the change applies to.
    ///
    /// <para>Asked for by a paying user (Dec 2026): Translate works from the
    /// source and ignores the target, and Proofread's reviewer persona, fixed
    /// checks and "do not flag stylistic preferences" rule fight a prompt whose
    /// whole point is a stylistic change. So the system prompt here has no
    /// persona and no checks of its own: the prompt is the task. What stays with
    /// Supervertaler is the technical side: the [SEGMENT NNNN] numbering shared
    /// with Proofread, the tags as placeholders, and the reply format, fixed in
    /// core's <see cref="OutputContract.ReviseText"/> at the very end where a
    /// prompt cannot override it.</para>
    ///
    /// <para>Nothing a reply says is written by this class or by the run: each
    /// REVISED segment becomes a proposal on the Reports tab, written only by
    /// Apply, through the same checks as a proofreading correction.</para>
    /// </summary>
    public static class RevisePrompt
    {
        /// <summary>
        /// The system prompt: instructions, then the translator's prompt, the
        /// termbase, SuperMemory and the document, then the output contract.
        /// The same for every request of a run, so it is read from the
        /// provider's prompt cache after the first.
        /// </summary>
        /// <param name="targetOnly">Send the translation alone: no source in the
        /// segments or the document, and no termbase (its entries pair a source
        /// term with a target term).</param>
        public static string BuildSystemPrompt(string sourceLang, string targetLang,
            List<TermEntry> terms, string customPromptContent,
            IList<ReviewDocumentSegment> documentSegments,
            bool includeTermMetadata, string kbContext, bool targetOnly)
        {
            var hasBank = !string.IsNullOrWhiteSpace(kbContext);
            // "# SUPERMEMORY", or "# PROJECT INSTRUCTIONS" when only those are sent.
            var bankHeading = Supervertaler.Core.ProjectInstructions.HeadingOf(kbContext);
            var sb = new StringBuilder(4096);

            sb.AppendLine("You revise existing " + targetLang + " translations" +
                (targetOnly ? " (translated from " + sourceLang + "; the source is not given)" : " of " + sourceLang + " text") +
                " as the instructions below describe.");
            sb.AppendLine();
            sb.AppendLine("**YOUR TASK**: For each segment below, make the change the # INSTRUCTIONS section describes, where it applies. " +
                "Leave every segment it does not apply to exactly as it is.");
            sb.AppendLine();
            sb.AppendLine("**RULES**:");
            sb.AppendLine("- Answer in the format set out in the OUTPUT CONTRACT at the end of these instructions.");
            sb.AppendLine("- Make the change completely, including what it forces on the words around it: articles, agreement, verb forms, possessives.");
            sb.AppendLine("- Do not correct, improve or rephrase anything the instructions do not ask about. This is not a proofread.");
            sb.AppendLine("- Segment numbers in your answers refer to the numbers shown in the [SEGMENT XXXX] headers, NOT to positions within the batch.");
            sb.AppendLine("- Segments show their inline tags as numbered placeholders: <t1>...</t1> around formatted text, <t2/> for a standalone code. " +
                "Tags are formatting, not words: keep every one exactly as written, around the same words.");
            sb.AppendLine(OriginRule);
            if (targetOnly)
                sb.AppendLine("- Without the source, do not make a change that depends on what the source says.");
            if (hasBank)
                sb.AppendLine("- The " + bankHeading + " section holds " + WhatTheBankHolds(bankHeading) + ". A revision must not break them, " +
                    "unless the # INSTRUCTIONS say the change replaces one of them.");

            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("# INSTRUCTIONS");
            sb.AppendLine();
            // The prompt's own headings go under # INSTRUCTIONS: a "# The change to
            // make" (the Default Revise Prompt as 213 shipped it, and every copy
            // cloned from it) read as a section of the request beside it.
            sb.AppendLine(string.IsNullOrWhiteSpace(customPromptContent) ? "(none)"
                : MarkdownHeadings.NestUnder(customPromptContent.TrimEnd(), 2));

            if (!targetOnly)
            {
                var termBlock = ProofreadingPrompt.TermbaseBlock(terms, includeTermMetadata,
                    "Approved terms for this work. Keep them in every revision, unless the instructions above are about one of them:");
                if (termBlock != null)
                {
                    sb.AppendLine();
                    sb.AppendLine();
                    sb.AppendLine(termBlock);
                }
            }

            if (hasBank)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine(kbContext.TrimEnd());
            }

            var doc = DocumentBlock(documentSegments, targetOnly);
            if (doc != null)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append(doc);
            }

            sb.AppendLine();
            sb.AppendLine();
            sb.Append(targetOnly ? OutputContract.ReviseTargetOnlyText : OutputContract.ReviseText);
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// What the block <paramref name="bankHeading"/> names holds, for a
        /// prompt's rule about it: a memory bank holds the client's decisions and
        /// the translator's standing rules; # PROJECT INSTRUCTIONS on their own
        /// (no bank) hold the instructions written for this project, and a rule
        /// that spoke of the memory bank there named something that was not sent.
        /// </summary>
        internal static string WhatTheBankHolds(string bankHeading) =>
            IsInstructionsOnly(bankHeading)
                ? "the instructions written for this project before the work started"
                : "the client's decisions and the translator's standing rules";

        /// <summary>"the memory bank says nothing", or "the project instructions
        /// say nothing" when only they are sent: the rule names what is sent.</summary>
        internal static string BankSaysNothing(string bankHeading) =>
            IsInstructionsOnly(bankHeading) ? "the project instructions say nothing" : "the memory bank says nothing";

        private static bool IsInstructionsOnly(string bankHeading) =>
            string.Equals(bankHeading, "# PROJECT INSTRUCTIONS", StringComparison.Ordinal);

        /// <summary>
        /// What a segment's Origin line is, for Revise's and Proofread's system
        /// prompts. In every prompt, whether or not a request carries one, so the
        /// system prompt stays the same bytes for every request of a run.
        /// </summary>
        internal const string OriginRule =
            "- A segment's \"Origin:\" line, where it has one, says where its current translation came from, as Trados records it: "
            + "a translation memory match with its score (100%, a context match (CM), or a fuzzy match below 100%), "
            + "machine translation, or work done in Trados itself, with what the segment was before it was edited. "
            + "Use it where the instructions refer to it, for example a rule for fuzzy matches only. It is information about the segment, "
            + "not part of it, and never goes in an answer.";

        /// <summary>The whole document, so a change can be made consistently
        /// (a form of address that must agree with a sentence three segments
        /// back), numbered as the batch is (<see cref="ReviewNumber"/>).
        /// Untranslated segments are left out: there is nothing to revise in
        /// them. Null when there is nothing to show.</summary>
        private static string DocumentBlock(IList<ReviewDocumentSegment> documentSegments, bool targetOnly)
        {
            var body = new StringBuilder();
            if (!ReviewDocument.AppendSegments(body, documentSegments, targetOnly, translatedOnly: true)) return null;

            var sb = new StringBuilder(body.Length + 512);
            sb.AppendLine("# DOCUMENT CONTENT");
            sb.AppendLine(targetOnly
                ? "The translation of the whole document, without the source, for reference: use it to make the change consistently."
                : "The whole document, source and translation, for reference: use it to make the change consistently.");
            sb.AppendLine("Only the segments in the batch are revised. Untranslated segments are left out. "
                + "The numbers are the ones the batch's [SEGMENT XXXX] headers carry.");
            sb.AppendLine();
            sb.Append(body);
            return sb.ToString();
        }

        /// <summary>
        /// The user prompt for one request: the segments, numbered as Studio
        /// numbers them, in the same [SEGMENT NNNN] format as Proofread.
        /// <paramref name="file"/> names the file in a document of several files
        /// (a request never spans two), null otherwise.
        /// </summary>
        public static string BuildBatchUserPrompt(List<(string number, string source, string target)> segments,
            bool targetOnly, string file, IList<string> origins = null, string memoryBlock = null,
            bool wholeDocument = false)
        {
            var sb = new StringBuilder(segments.Count * (targetOnly ? 150 : 300) + (memoryBlock?.Length ?? 0));
            AppendMemoryBlock(sb, memoryBlock);
            sb.AppendLine("**SEGMENTS TO REVISE (" + segments.Count + " segments" +
                (targetOnly ? ", translation only" : "") + "):**");
            sb.AppendLine();
            AppendWholeDocumentLine(sb, wholeDocument, translatedOnly: true);
            if (!string.IsNullOrEmpty(file))
            {
                sb.AppendLine("All of these segments are in the file \"" + file + "\", numbered as in that file. "
                    + "Answer for each with its number as given here.");
                sb.AppendLine();
            }
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                AppendSegment(sb, "[SEGMENT " + ReviewNumber.Header(seg.number) + "]", OriginAt(origins, i),
                    seg.source, seg.target, targetOnly);
            }
            sb.Append("**YOUR ANSWER (one per segment):**");
            return sb.ToString();
        }

        /// <summary>
        /// The user prompt for a request that holds segments of several files of
        /// a merged document - only Clipboard Mode sends one, as its single
        /// request covers the whole scope (an API run splits per file). Studio
        /// numbers each file from 1, so every header also names its file:
        /// [SEGMENT 0012, FILE 2], file k being <paramref name="files"/>[k - 1].
        /// The output contract asks for each header exactly as given, and
        /// <see cref="ParseBatchResponse"/> reads the file back.
        /// </summary>
        public static string BuildMultiFileUserPrompt(
            List<(string number, int file, string source, string target)> segments,
            bool targetOnly, IList<string> files, IList<string> origins = null, string memoryBlock = null,
            bool wholeDocument = false)
        {
            var sb = new StringBuilder(segments.Count * (targetOnly ? 160 : 310) + 512 + (memoryBlock?.Length ?? 0));
            AppendMemoryBlock(sb, memoryBlock);
            sb.AppendLine("**SEGMENTS TO REVISE (" + segments.Count + " segments" +
                (targetOnly ? ", translation only" : "") + "):**");
            sb.AppendLine();
            sb.AppendLine("These segments come from " + files.Count + " files of one document, and each file is numbered "
                + "from 1, so one number can occur in several files. Every header names its file, as in [SEGMENT 0012, FILE 2]. "
                + "Answer for each with its header exactly as given, the file included: an answer without its file cannot be used.");
            sb.AppendLine("The files:");
            for (int k = 0; k < files.Count; k++)
                sb.AppendLine("  File " + (k + 1) + ": " + files[k]);
            sb.AppendLine();
            AppendWholeDocumentLine(sb, wholeDocument, translatedOnly: true);
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                AppendSegment(sb, "[SEGMENT " + ReviewNumber.Header(seg.number) + ", FILE " + seg.file + "]",
                    OriginAt(origins, i), seg.source, seg.target, targetOnly);
            }
            sb.Append("**YOUR ANSWER (one per segment):**");
            return sb.ToString();
        }

        /// <summary>
        /// One segment of a Revise or Proofread request: its header, the Origin
        /// line when Studio records one (<see cref="SegmentOriginLabel"/>), the
        /// source unless <paramref name="targetOnly"/>, and the target. The
        /// Origin line sits under the header, never in it: the output contract
        /// asks for each header exactly as given.
        /// </summary>
        internal static void AppendSegment(StringBuilder sb, string header, string origin,
            string source, string target, bool targetOnly)
        {
            sb.AppendLine(header);
            if (!string.IsNullOrWhiteSpace(origin)) sb.Append(OriginPrefix).AppendLine(origin);
            if (!targetOnly) sb.Append("Source: ").AppendLine(source);
            sb.Append("Target: ").AppendLine(target);
            sb.AppendLine();
        }

        /// <summary>
        /// Item 5 of 214: a request that holds every segment # DOCUMENT CONTENT
        /// would list is sent without that block (<see cref="ReviewDocument.RequestHoldsWholeDocument"/>),
        /// and says so here instead, once, above its segments.
        /// <paramref name="translatedOnly"/>: only translated segments counted
        /// (Revise, Proofread's Translation only), so the line says "all the
        /// translated segments", never "the whole document".
        /// </summary>
        internal static void AppendWholeDocumentLine(StringBuilder sb, bool wholeDocument, bool translatedOnly)
        {
            if (!wholeDocument) return;
            sb.AppendLine(ReviewDocument.WholeLine(translatedOnly));
            sb.AppendLine();
        }

        /// <summary>The label that opens a segment's origin line.</summary>
        internal const string OriginPrefix = "Origin: ";

        private static string OriginAt(IList<string> origins, int i) =>
            origins != null && i < origins.Count ? origins[i] : null;

        private static void AppendMemoryBlock(StringBuilder sb, string memoryBlock)
        {
            if (string.IsNullOrWhiteSpace(memoryBlock)) return;
            sb.Append(memoryBlock.TrimEnd());
            sb.AppendLine();
            sb.AppendLine();
        }

        /// <summary>A translation memory match found for one segment of a
        /// request, for <see cref="BuildMemoryBlock"/>.</summary>
        internal sealed class MemoryEntry
        {
            /// <summary>How the block names the segment: "Segment 0012", or
            /// "Segment 0012, file 2" in a request of several files. Never with a
            /// square bracket, so a reply parser cannot take it for a header.</summary>
            public string Label;
            public string Source;
            public string Target;
            public string TmSource;
            public string TmTarget;
            public int Percent;
            public FuzzyNumberDifference Numbers;
        }

        /// <summary>
        /// Revise and Proofread: the translation memory's matches for the
        /// segments of one request, under the instruction that says what they
        /// are for; "" when none is worth sending. The layout is Translate's
        /// (core's TranslationPrompt.BuildMemoryBlock: the heading, "this
        /// segment" above "source in memory" below 100%), and so is the stance -
        /// evidence, not authority. The words are not: Translate's block ends
        /// with "return a translation for every segment", which is not what a
        /// Revise or Proofread reply is.
        ///
        /// <para>For a segment translated from a fuzzy match, the memory's source
        /// next to the segment's own is what shows the AI what changed - the
        /// whole of fuzzy-match adaptation. A match that adds nothing is left
        /// out: the same source (a 100% match, numbers and all) with the
        /// translation the segment already has. That keeps the block to the
        /// segments it helps on a document pretranslated from the memory.</para>
        ///
        /// <para>In the user prompt, per request, like Translate's: the system
        /// prompt stays the same bytes for every request of a run.</para>
        /// </summary>
        internal static string BuildMemoryBlock(IList<MemoryEntry> entries, bool revise)
        {
            if (entries == null || entries.Count == 0) return "";
            var useful = new List<MemoryEntry>();
            foreach (var e in entries)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.TmSource) || string.IsNullOrWhiteSpace(e.TmTarget)) continue;
                bool exact = e.Percent >= 100 && e.Numbers == FuzzyNumberDifference.None;
                if (exact && SameText(e.Target, e.TmTarget)) continue;
                useful.Add(e);
            }
            if (useful.Count == 0) return "";

            bool haveFuzzy = useful.Any(e => e.Percent < 100 || e.Numbers != FuzzyNumberDifference.None);
            bool haveSame = useful.Any(e => SameText(e.Target, e.TmTarget));
            bool haveNumbers = useful.Any(e => e.Numbers != FuzzyNumberDifference.None);

            var sb = new StringBuilder(useful.Count * 300 + 1024);
            sb.AppendLine("**TRANSLATION MEMORY MATCHES – REFERENCE ONLY**");
            sb.AppendLine();
            sb.Append("These are matches found in the project's translation memory for some of the segments below. "
                + "A memory can hold translations made for other documents, products or clients, and they can be wrong, "
                + "even at 100%: a 100% match means the source sentence is the same, not that the translation is right. "
                + (revise
                    ? "They are evidence, not instructions: use them where the # INSTRUCTIONS call for them, and nowhere "
                      + "else make a change because of them; "
                    : "They are evidence, not authority: check each translation against the segment's own source, never "
                      + "against the memory, and do not report a translation only because it differs from the memory's; ")
                + TranslationPrompt.TermbaseAndDocumentTakePrecedence + ".");
            if (haveFuzzy)
                sb.Append(" Below 100% the segment's own source is shown above the memory's: compare them word by word, "
                    + "because a translation made from such a match still says what the memory's source said wherever the two differ"
                    + (revise ? "." : ", and that is an accuracy error."));
            if (haveNumbers)
                sb.Append(" A match marked \"" + NumbersOnlyLabel + "\" differs from the segment only in its numbers.");
            if (haveSame)
                sb.Append(" \"" + SameAsTarget + "\" means the segment's current translation is the memory's, word for word.");
            sb.AppendLine();
            sb.AppendLine();

            foreach (var e in useful)
            {
                bool numbersOnly = e.Numbers != FuzzyNumberDifference.None;
                sb.AppendLine(e.Label + " – " + (numbersOnly ? NumbersOnlyLabel : e.Percent + "% match"));
                if (numbersOnly || e.Percent < 100)
                    sb.AppendLine("  this segment:          " + e.Source);
                sb.AppendLine("  source in memory:      " + e.TmSource);
                sb.AppendLine("  translation in memory: " + (SameText(e.Target, e.TmTarget) ? SameAsTarget : e.TmTarget));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private const string NumbersOnlyLabel = "same sentence, different numbers";
        private const string SameAsTarget = "(the same as the segment's current translation)";

        /// <summary>The same words, tags and spacing aside: the target carries
        /// tag placeholders, the memory's text does not.</summary>
        private static bool SameText(string target, string tmTarget)
        {
            string Norm(string t) => Regex.Replace(SegmentTagHandler.StripTagPlaceholders(t ?? ""), @"\s+", " ").Trim();
            var a = Norm(target);
            return a.Length > 0 && a == Norm(tmTarget);
        }

        /// <summary>One answer read from a reply.</summary>
        public sealed class Answer
        {
            /// <summary>The segment's number as the header gave it, as a key
            /// (<see cref="ReviewNumber.Key"/>): "12", "331a".</summary>
            public string Number;
            /// <summary>The file the header named ([SEGMENT 0012, FILE 2]), or 0
            /// when it named none.</summary>
            public int File;
            /// <summary>The reply said REVISED.</summary>
            public bool Revised;
            /// <summary>The Change line, or null.</summary>
            public string Change;
            /// <summary>The Revised line as written (several lines joined with
            /// LF), or null when the answer gave none.</summary>
            public string Text;
        }

        private static readonly Regex Header = new Regex(
            @"^\s*\**\s*\[SEGMENT\s+(" + ReviewNumber.Pattern + @")(?:\s*,\s*FILE\s+(\d+))?\]\s*\**\s*[:\-–]?\s*\**\s*(UNCHANGED|NO\s+CHANGE|OK|REVISED|CHANGED)\b\**\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HeaderOnly = new Regex(
            @"^\s*\**\s*\[SEGMENT\s+(" + ReviewNumber.Pattern + @")(?:\s*,\s*FILE\s+(\d+))?\]\s*\**\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VerdictOnly = new Regex(
            @"^\s*\**\s*(UNCHANGED|NO\s+CHANGE|OK|REVISED|CHANGED)\s*\**\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ChangeLine = new Regex(@"^\s*\**Change\**\s*:\**\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RevisedLine = new Regex(@"^\s*\**Revised\**\s*:\**[ \t]*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Reads a reply. Tolerant of what models do to a format: bold around
        /// the header, the verdict on the line after a bare header (Claude did
        /// that to Proofread's format on 18 Oct 2026, and not one verdict was
        /// read), CR LF endings. A Revised line runs over the following lines
        /// until the next header or labelled line, keeping the translation's
        /// own line breaks. Anything it cannot read is left out, never guessed:
        /// a segment with no answer here is "not answered", not "unchanged".
        /// </summary>
        public static List<Answer> ParseBatchResponse(string response)
        {
            var results = new List<Answer>();
            if (string.IsNullOrWhiteSpace(response)) return results;

            var lines = response.Split('\n');
            Answer current = null;
            List<string> text = null;
            bool textOpen = false;

            void Flush()
            {
                if (current == null) return;
                if (text != null)
                {
                    int end = text.Count;
                    while (end > 0 && text[end - 1].Trim().Length == 0) end--;
                    var joined = string.Join("\n", text.Take(end));
                    current.Text = joined.Trim().Length == 0 ? null : joined;
                }
                results.Add(current);
                current = null;
                text = null;
                textOpen = false;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                string number = null, verdict = null, fileNo = null;
                var m = Header.Match(line);
                if (m.Success)
                {
                    number = m.Groups[1].Value;
                    fileNo = m.Groups[2].Value;
                    verdict = m.Groups[3].Value;
                }
                else
                {
                    var h = HeaderOnly.Match(line);
                    if (h.Success)
                    {
                        int next = i + 1;
                        while (next < lines.Length && (lines[next].Trim().Length == 0
                                || SegmentOriginLabel.IsLabelLine(lines[next].TrimEnd('\r')))) next++;
                        var v = next < lines.Length ? VerdictOnly.Match(lines[next].TrimEnd('\r')) : Match.Empty;
                        if (v.Success)
                        {
                            number = h.Groups[1].Value;
                            fileNo = h.Groups[2].Value;
                            verdict = v.Groups[1].Value;
                            i = next;
                        }
                        else
                        {
                            // A header with nothing to read: it still ends the
                            // answer before it, whose Revised text would
                            // otherwise take it in.
                            Flush();
                            continue;
                        }
                    }
                }

                if (number != null)
                {
                    Flush();
                    var n = ReviewNumber.Key(number);
                    if (n.Length == 0) continue;
                    int f = 0;
                    if (fileNo.Length > 0 && !int.TryParse(fileNo, out f)) continue;
                    var word = Regex.Replace(verdict.ToUpperInvariant(), @"\s+", " ");
                    current = new Answer { Number = n, File = f, Revised = word == "REVISED" || word == "CHANGED" };
                    continue;
                }
                if (current == null) continue;

                // A segment's Origin line, copied from the request: not the answer's.
                if (SegmentOriginLabel.IsLabelLine(line)) continue;

                var c = ChangeLine.Match(line);
                if (c.Success)
                {
                    current.Change = c.Groups[1].Value.Trim().Trim('*').Trim();
                    textOpen = false;
                    continue;
                }
                var r = RevisedLine.Match(line);
                if (r.Success)
                {
                    text = new List<string>();
                    textOpen = true;
                    if (r.Groups[1].Value.Length > 0) text.Add(r.Groups[1].Value);
                    continue;
                }
                if (textOpen && (text.Count > 0 || line.Trim().Length > 0))
                    text.Add(line);
            }
            Flush();
            return results;
        }
    }
}
