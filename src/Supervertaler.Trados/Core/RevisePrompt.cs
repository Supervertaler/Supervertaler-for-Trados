using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
            List<(string source, string target)> documentSegments,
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
            if (targetOnly)
                sb.AppendLine("- Without the source, do not make a change that depends on what the source says.");
            if (hasBank)
                sb.AppendLine("- The " + bankHeading + " section holds the client's decisions and the translator's standing rules. A revision must not break them, " +
                    "unless the instructions say the change replaces one of them.");

            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("# INSTRUCTIONS");
            sb.AppendLine();
            sb.AppendLine(string.IsNullOrWhiteSpace(customPromptContent) ? "(none)" : customPromptContent.TrimEnd());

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

        /// <summary>The whole document, so a change can be made consistently
        /// (a form of address that must agree with a sentence three segments
        /// back). Untranslated segments are left out: there is nothing to
        /// revise in them. Null when there is nothing to show.</summary>
        private static string DocumentBlock(List<(string source, string target)> documentSegments, bool targetOnly)
        {
            if (documentSegments == null || documentSegments.Count == 0) return null;
            var body = new StringBuilder();
            for (int i = 0; i < documentSegments.Count; i++)
            {
                var (source, target) = documentSegments[i];
                if (string.IsNullOrWhiteSpace(SegmentTagHandler.StripTagPlaceholders(target ?? ""))) continue;
                body.Append("[SEGMENT ").Append((i + 1).ToString("D4")).AppendLine("]");
                if (!targetOnly) body.Append("Source: ").AppendLine(source ?? "");
                body.Append(targetOnly ? "" : "Target: ").AppendLine(target);
                body.AppendLine();
            }
            if (body.Length == 0) return null;

            var sb = new StringBuilder(body.Length + 512);
            sb.AppendLine("# DOCUMENT CONTENT");
            sb.AppendLine(targetOnly
                ? "The translation of the whole document, without the source, for reference: use it to make the change consistently."
                : "The whole document, source and translation, for reference: use it to make the change consistently.");
            sb.AppendLine("Only the segments in the batch are revised. Untranslated segments are left out.");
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
        public static string BuildBatchUserPrompt(List<(int number, string source, string target)> segments,
            bool targetOnly, string file)
        {
            var sb = new StringBuilder(segments.Count * (targetOnly ? 150 : 300));
            sb.AppendLine("**SEGMENTS TO REVISE (" + segments.Count + " segments" +
                (targetOnly ? ", translation only" : "") + "):**");
            sb.AppendLine();
            if (!string.IsNullOrEmpty(file))
            {
                sb.AppendLine("All of these segments are in the file \"" + file + "\", numbered as in that file. "
                    + "Answer for each with its number as given here.");
                sb.AppendLine();
            }
            foreach (var seg in segments)
            {
                sb.AppendLine("[SEGMENT " + seg.number.ToString("D4") + "]");
                if (!targetOnly) sb.AppendLine("Source: " + seg.source);
                sb.AppendLine("Target: " + seg.target);
                sb.AppendLine();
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
            List<(int number, int file, string source, string target)> segments,
            bool targetOnly, IList<string> files)
        {
            var sb = new StringBuilder(segments.Count * (targetOnly ? 160 : 310) + 512);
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
            foreach (var seg in segments)
            {
                sb.AppendLine("[SEGMENT " + seg.number.ToString("D4") + ", FILE " + seg.file + "]");
                if (!targetOnly) sb.AppendLine("Source: " + seg.source);
                sb.AppendLine("Target: " + seg.target);
                sb.AppendLine();
            }
            sb.Append("**YOUR ANSWER (one per segment):**");
            return sb.ToString();
        }

        /// <summary>One answer read from a reply.</summary>
        public sealed class Answer
        {
            public int Number;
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
            @"^\s*\**\s*\[SEGMENT\s+(\d+)(?:\s*,\s*FILE\s+(\d+))?\]\s*\**\s*[:\-–]?\s*\**\s*(UNCHANGED|NO\s+CHANGE|OK|REVISED|CHANGED)\b\**\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HeaderOnly = new Regex(
            @"^\s*\**\s*\[SEGMENT\s+(\d+)(?:\s*,\s*FILE\s+(\d+))?\]\s*\**\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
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
                        while (next < lines.Length && lines[next].Trim().Length == 0) next++;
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
                    if (!int.TryParse(number, out var n)) continue;
                    int f = 0;
                    if (fileNo.Length > 0 && !int.TryParse(fileNo, out f)) continue;
                    var word = Regex.Replace(verdict.ToUpperInvariant(), @"\s+", " ");
                    current = new Answer { Number = n, File = f, Revised = word == "REVISED" || word == "CHANGED" };
                    continue;
                }
                if (current == null) continue;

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
