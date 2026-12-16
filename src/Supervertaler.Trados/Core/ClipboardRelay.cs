using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Clipboard Mode: formats segments for manual copy/paste to external web-based LLMs
    /// (ChatGPT, Claude, Gemini, etc.) and parses responses back.
    /// Reuses existing prompt building, tag serialisation, and response parsing infrastructure.
    /// </summary>
    public static class ClipboardRelay
    {
        // ─── Translate: format for clipboard ─────────────────────────

        /// <summary>
        /// Builds the full clipboard text for translation: system prompt + numbered
        /// bilingual segment blocks. The user pastes this into any web-based LLM.
        /// </summary>
        public static string FormatForTranslation(
            List<BatchSegment> segments,
            string sourceLang,
            string targetLang,
            string customPromptContent = null,
            List<TermEntry> termbaseTerms = null,
            string customSystemPrompt = null,
            IList<Supervertaler.Core.DocumentSegment> documentSegments = null,
            int maxDocumentSegments = 500,
            bool includeTermMetadata = true,
            Supervertaler.Core.StructureContextMode structureContext = Supervertaler.Core.StructureContextMode.Off,
            ClipboardLabels labels = null,
            string kbContext = null)
        {
            // One number per segment throughout: the block headers, the TM match
            // headers and DOCUMENT CONTENT all use the number Studio shows. Until
            // 213 the blocks and the TM headers counted 1, 2, 3 down the copied
            // list while DOCUMENT CONTENT used Studio's numbers, so in the second
            // file of a project "175." there was "Segment 1" here.
            labels = labels ?? BlockLabels(segments, documentSegments);
            var sb = new StringBuilder(segments.Count * 300 + 4096);

            // Build system prompt (reuses existing infrastructure)
            var systemPrompt = TranslationPrompt.BuildSystemPrompt(
                sourceLang, targetLang,
                customPromptContent, termbaseTerms, customSystemPrompt,
                null, maxDocumentSegments, includeTermMetadata,
                kbContext: kbContext, structureContext: structureContext, numberedSegments: documentSegments);

            sb.AppendLine(systemPrompt);
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();

            // #116: the TM matches, in the block and the words a ▶ Translate run
            // sends them in, from the same function. Ahead of the segment list
            // rather than inside it: the blocks below are what the web LLM is told
            // to reproduce and what Paste from Clipboard parses. A match's
            // "Segment N – 70% match" line has no colon after the number, so the
            // parser cannot take it for a segment header even if a model echoes it.
            var promptInputs = new List<BatchSegmentInput>(segments.Count);
            for (int i = 0; i < segments.Count; i++)
                promptInputs.Add(BatchTranslator.ToPromptInput(segments[i], i + 1, structureContext));
            sb.Append(RelabelMemoryHeaders(TranslationPrompt.BuildMemoryBlock(promptInputs), labels.Labels));

            // Use short language labels for per-segment lines to save tokens.
            // The full names (with region) are already stated in the system prompt.
            var srcLabel = LanguageUtils.GetBaseLanguageName(sourceLang);
            var tgtLabel = LanguageUtils.GetBaseLanguageName(targetLang);

            // Instructions for the bilingual format. These are deliberately
            // emphatic: some web LLMs (notably DeepSeek's web chat) otherwise
            // reformat the reply into a bare list and drop the "Segment N"
            // headers, which makes the result impossible to re-import.
            sb.Append("Translate the following segments from ").Append(sourceLang)
              .Append(" into ").Append(targetLang).AppendLine(".");
            sb.AppendLine();
            sb.AppendLine("OUTPUT FORMAT – follow EXACTLY; this is critical:");
            sb.AppendLine("- Reproduce every block in the SAME structure shown below, in the SAME order.");
            sb.AppendLine("- Keep the literal \"Segment <n>\" header line for EVERY segment, with the SAME "
                + "number. Do NOT renumber, merge, split, omit, or reorder segments.");
            // The source line comes back only to check that each translation goes to
            // the right segment, and its start is enough for that (SourceAgrees).
            // Repeated whole it was half of a reply too long for one chat answer
            // (110,000 characters for 1,002 segments). A reply that does repeat it
            // whole is read the same way.
            sb.AppendLine("- On the \"" + srcLabel + ":\" line, repeat only the first few words of the source "
                + "(about 30 characters), exactly as given; they are used to check that each translation "
                + "goes back to the right segment. Put your translation on the \"" + tgtLabel + ":\" line.");
            sb.AppendLine("- Do NOT reformat the output into a plain list, a table, or prose, and do NOT drop "
                + "the segment numbers. The result is parsed by its \"Segment <n>\" headers to import it back "
                + "into the CAT tool, so losing them breaks re-import.");
            // The API path's output contract in the one form this layout allows: its
            // own text says "never the source text again", and this format asks for
            // the source line back, so the contract itself is not appended here. The
            // paste is checked the same way (ReplyCheck), without the second chance.
            sb.AppendLine("- Do NOT add commentary, explanations, or notes, with one exception: if something must be "
                + "brought to the translator's attention (a defect in the source, a real ambiguity, an error you "
                + "corrected in a 100% translation memory match), end that "
                + "segment's translation with ONE marker on the same line, [[TC: <text>]], 5 to 20 words written "
                + "as the translator's comment to the client, in English unless the instructions above say otherwise. "
                + "A segment with nothing to flag gets no marker. "
                + "A translation with anything else added is not imported.");
            sb.AppendLine("- Preserve ALL tag placeholders (<t1>, </t1>, <t2/>, etc.) exactly as they appear.");
            if (!labels.ByPosition)
            {
                sb.AppendLine("- The segment numbers are the ones the CAT tool shows, the same as in DOCUMENT CONTENT and "
                    + "TRANSLATION MEMORY MATCHES, and they need not start at 1 or run without gaps. "
                    + "Use them whenever you refer to a segment, including in a [[TC: ...]] marker.");
                if (labels.Merged)
                {
                    sb.AppendLine("- This document is made up of several files, and the CAT tool numbers each file from 1, "
                        + "so a segment is named by its number and its file (\"Segment 12, file 2\"). "
                        + "Keep the file in every header. The files:");
                    for (int f = 0; f < labels.Files.Count; f++)
                        sb.Append("  File ").Append(f + 1).Append(": ").AppendLine(labels.Files[f]);
                }
            }
            sb.AppendLine();

            // Numbered bilingual segments
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var status = GetSegmentStatus(seg);

                sb.Append("Segment ").Append(labels.Labels[i]);
                if (!string.IsNullOrEmpty(status))
                    sb.Append(" [").Append(status).Append("]");
                sb.AppendLine(":");

                sb.Append(srcLabel).Append(": ").AppendLine(SourceAsCopied(seg, structureContext));
                sb.Append(tgtLabel).Append(": ");

                // Include existing target for fuzzy/translated segments
                if (!string.IsNullOrWhiteSpace(seg.ExistingTarget))
                    sb.AppendLine(seg.ExistingTarget);
                else
                    sb.AppendLine();

                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }

        // ─── Proofread: format for clipboard ─────────────────────────

        /// <summary>
        /// Builds the full clipboard text for proofreading: system prompt + numbered
        /// bilingual segment blocks with both source and target filled in, or the
        /// target alone when <paramref name="targetOnly"/>
        /// (<see cref="ProofreadingPrompt.BuildTargetOnlySystemPrompt"/>).
        /// </summary>
        public static string FormatForProofreading(
            List<BatchSegment> segments,
            string sourceLang,
            string targetLang,
            string customPromptContent = null,
            List<TermEntry> termbaseTerms = null,
            string customSystemPrompt = null,
            IList<ReviewDocumentSegment> documentSegments = null,
            bool includeTermMetadata = true,
            bool targetOnly = false,
            string kbContext = null)
        {
            var sb = new StringBuilder(segments.Count * 400 + 4096);

            // One request: when it holds the whole document, the document is not
            // sent a second time (BatchProofreader.DocumentFor).
            documentSegments = BatchProofreader.DocumentFor(segments, documentSegments, 1, false, targetOnly, out var wholeDocument);

            // Build system prompt using proofreading base. Document context is
            // bilingual (source + target) and untruncated — matches the API path so
            // a "what gets sent to the AI" preview is faithful for both modes.
            var systemPrompt = ProofreadingPrompt.BuildSystemPrompt(
                sourceLang, targetLang,
                termbaseTerms, customPromptContent,
                documentSegments, includeTermMetadata, kbContext, targetOnly);

            sb.AppendLine(systemPrompt);
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();

            // The batch below deliberately reuses the SAME format and the SAME
            // numbering as the API path (ProofreadingPrompt.BuildBatchUserPrompt)
            // and as # DOCUMENT CONTENT: [SEGMENT NNNN] with the document-absolute
            // number.
            //
            // It previously emitted its own "Segment N:" list numbered 1..N over
            // the FILTERED batch, plus a second, contradictory output-format
            // block. Two bugs came out of that:
            //   * the numbers drifted from the document-absolute ones as soon as
            //     any segment was filtered out (a tag-only segment, say), so the
            //     model's verdicts landed on the wrong segments – silently, since
            //     the output still parsed;
            //   * the system prompt above already specifies the output format
            //     ([SEGMENT NNNN] / Issue: / Evidence: / Suggestion:), so a
            //     second spec here just told the model something different, and
            //     a model obeying the last thing it read dropped Evidence:.
            // Both are gone: the numbering is Studio's (ReviewNumber, from 214:
            // seg.Index before, which drifted from # DOCUMENT CONTENT after a
            // merge or a split) and the format is defined exactly once, in the
            // system prompt.
            sb.AppendLine("Review the translated segments below.");
            sb.AppendLine();
            sb.AppendLine("Segment numbers are the ones the CAT tool shows, and need not be contiguous: segments with");
            sb.AppendLine("no translatable content are omitted from this batch but still occupy their number.");
            sb.AppendLine("Answer in the format of the OUTPUT CONTRACT above, and cite these same numbers in Evidence lines.");
            sb.AppendLine();

            // 214: the translation memory's matches and each segment's origin, as
            // an API run sends them (BatchProofreader.UserPromptFor).
            var memoryBlock = BatchProofreader.MemoryBlockFor(segments, 0, segments.Count, targetOnly, false, null);
            if (!string.IsNullOrWhiteSpace(memoryBlock))
            {
                sb.AppendLine(memoryBlock.TrimEnd());
                sb.AppendLine();
            }

            sb.AppendLine("**SEGMENTS TO REVIEW (" + segments.Count + " segments" +
                (targetOnly ? ", translation only" : "") + "):**");
            sb.AppendLine();
            RevisePrompt.AppendWholeDocumentLine(sb, wholeDocument, translatedOnly: targetOnly);

            foreach (var seg in segments)
                RevisePrompt.AppendSegment(sb, "[SEGMENT " + ReviewNumber.Header(ReviewNumber.Of(seg)) + "]", seg.Origin,
                    seg.SourceText, seg.ExistingTarget ?? "", targetOnly);

            sb.Append("**YOUR REVIEW (one verdict per segment):**");

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Revise, Clipboard Mode: the whole request in one text, the system
        /// prompt as an API run sends it (Core/RevisePrompt, with the memory bank
        /// and project instructions block in <paramref name="kbContext"/>, made
        /// without an AI call), then every segment in scope in the same
        /// [SEGMENT NNNN] format, so Paste reads the reply with the same parser.
        /// </summary>
        public static string FormatForRevise(
            List<BatchSegment> segments, string sourceLang, string targetLang,
            string customPromptContent, List<TermEntry> termbaseTerms,
            IList<ReviewDocumentSegment> documentSegments,
            bool includeTermMetadata, bool targetOnly, string kbContext = null)
        {
            var sb = new StringBuilder(segments.Count * 400 + 4096);
            // One request: when it holds the whole document, the document is not
            // sent a second time (BatchProofreader.DocumentFor).
            documentSegments = BatchProofreader.DocumentFor(segments, documentSegments, 1, true, targetOnly, out var wholeDocument);
            sb.AppendLine(RevisePrompt.BuildSystemPrompt(sourceLang, targetLang, termbaseTerms, customPromptContent,
                documentSegments, includeTermMetadata, kbContext, targetOnly));
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
            sb.Append(BatchProofreader.UserPromptFor(segments, 0, segments.Count, targetOnly, revise: true, wholeDocument: wholeDocument));
            return sb.ToString().TrimEnd();
        }

        // ─── Translate: segment labels ───────────────────────────────

        /// <summary>
        /// The label each copied segment carries in the clipboard text, and the files
        /// of a document made of several. Kept with the copy: Paste from Clipboard
        /// matches the reply's headers against these and nothing else.
        /// </summary>
        public sealed class ClipboardLabels
        {
            /// <summary>One per copied segment, in order: "175", "331 a", or
            /// "12, file 2" in a document of several files.</summary>
            public List<string> Labels { get; } = new List<string>();

            /// <summary>The files, in document order (file 1 first); empty for a
            /// one-file document.</summary>
            public List<string> Files { get; } = new List<string>();

            /// <summary>True in a document of several files: a label names the file.</summary>
            public bool Merged { get; set; }

            /// <summary>True when Studio's numbers could not be used (one was not
            /// known, or two were the same) and the labels count 1, 2, 3 down the
            /// copied list, as before 213.</summary>
            public bool ByPosition { get; set; }

            /// <summary>True when every label is its position ("1", "2", ...): the
            /// two numberings agree, so a bare numbered list can be read safely.</summary>
            public bool LabelsArePositions
            {
                get
                {
                    for (int i = 0; i < Labels.Count; i++)
                        if (Labels[i] != (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)) return false;
                    return true;
                }
            }
        }

        /// <summary>
        /// The labels for <paramref name="segments"/>: Studio's own number for each
        /// (<see cref="BatchSegment.Number"/>, the one the grid, DOCUMENT CONTENT and
        /// the MCP tools use), with its file in a document of several files, where
        /// Studio numbers each file from 1. The files are numbered as DOCUMENT
        /// CONTENT numbers them when <paramref name="documentSegments"/> is given.
        /// Falls back to 1, 2, 3 down the list when a number is missing or two
        /// labels would be the same, since a label must name one segment.
        /// </summary>
        public static ClipboardLabels BlockLabels(
            IList<BatchSegment> segments, IList<Supervertaler.Core.DocumentSegment> documentSegments = null)
        {
            var result = new ClipboardLabels();
            if (segments == null) return result;

            foreach (var f in Supervertaler.Core.DocumentContent.Files(documentSegments))
                result.Files.Add(f);
            foreach (var s in segments)
                if (s?.File != null && !result.Files.Contains(s.File)) result.Files.Add(s.File);
            result.Merged = result.Files.Count > 1 || segments.Any(s => s?.File != null);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in segments)
            {
                var number = s?.Number?.Trim();
                if (string.IsNullOrEmpty(number) || !NumberPattern.IsMatch(number)) { result.ByPosition = true; break; }
                var label = result.Merged && s.File != null
                    ? number + ", file " + (result.Files.IndexOf(s.File) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : number;
                if (!seen.Add(Key(label))) { result.ByPosition = true; break; }
                result.Labels.Add(label);
            }

            if (result.ByPosition)
            {
                result.Labels.Clear();
                for (int i = 0; i < segments.Count; i++)
                    result.Labels.Add((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return result;
        }

        // Studio's number: digits, then a letter for a split segment ("331 a").
        private static readonly Regex NumberPattern = new Regex(@"^\d+(?:\s?[a-z])?$", RegexOptions.IgnoreCase);

        /// <summary>A label as a lookup key: case and spaces do not count.</summary>
        internal static string Key(string label)
        {
            if (label == null) return "";
            var sb = new StringBuilder(label.Length);
            foreach (var c in label)
                if (!char.IsWhiteSpace(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        /// <summary>
        /// Core's TM block numbers its headers with <c>BatchSegmentInput.Number</c>,
        /// an int; the clipboard gives it the position (1, 2, 3) and the header is
        /// given the segment's label here. Only lines starting "Segment &lt;n&gt;" at the
        /// left margin are headers: every other line of the block is indented.
        /// </summary>
        internal static string RelabelMemoryHeaders(string block, IList<string> labels)
        {
            if (string.IsNullOrEmpty(block) || labels == null) return block;
            return MemoryHeader.Replace(block, m =>
            {
                int pos;
                if (!int.TryParse(m.Groups[1].Value, out pos) || pos < 1 || pos > labels.Count) return m.Value;
                return "Segment " + labels[pos - 1];
            });
        }

        private static readonly Regex MemoryHeader = new Regex(@"^Segment (\d+)(?= –|\r?$)", RegexOptions.Multiline);

        /// <summary>The source line a block carries: with the list marker in its
        /// sentinel when markers are sent (#109), exactly as the API path sends it.</summary>
        internal static string SourceAsCopied(BatchSegment seg, Supervertaler.Core.StructureContextMode structureContext) =>
            BatchTranslator.PromptSource(seg, structureContext);

        // ─── Translate: parse clipboard response ─────────────────────

        /// <summary>One "Segment ..." block of a reply.</summary>
        public sealed class ReplyBlock
        {
            /// <summary>The label as the reply wrote it ("175", "12, file 2").</summary>
            public string Label { get; set; }
            public string Translation { get; set; }
            /// <summary>The source line the reply repeated, or null when it has none.</summary>
            public string EchoedSource { get; set; }
        }

        /// <summary>
        /// Parses the bilingual segment format:
        ///   Segment N [status]:            (or "Segment 331 a", "Segment 12, file 2")
        ///   {lang}: source text
        ///   {lang}: target text
        /// A block with no target line, or an empty one, is left out.
        /// </summary>
        public static List<ReplyBlock> ParseBlocks(string response, string targetLang, string sourceLang = null)
        {
            var results = new List<ReplyBlock>();
            if (string.IsNullOrWhiteSpace(response)) return results;

            var matches = BlockHeader.Matches(response);
            if (matches.Count == 0)
                return results;

            // Build a target language prefix pattern that matches both the short
            // label ("English:") and the full label ("English (United Kingdom):").
            var baseLang = LanguageUtils.GetBaseLanguageName(targetLang);
            var targetPrefix = new Regex(
                @"^\s*" + Regex.Escape(baseLang) + @"(?:\s*\([^)]*\))?\s*:\s*(.*)",
                RegexOptions.IgnoreCase);

            // The ONLY line that legitimately ends a translation inside a block:
            // the source-language label, in case a model emits the pair the other
            // way round. Everything else in the block belongs to the translation.
            // Before the target line it is the source the reply repeated, which
            // Paste from Clipboard checks against the segment the number names.
            Regex sourcePrefix = null;
            if (!string.IsNullOrWhiteSpace(sourceLang))
            {
                var baseSource = LanguageUtils.GetBaseLanguageName(sourceLang);
                if (!string.IsNullOrWhiteSpace(baseSource) &&
                    !baseSource.Equals(baseLang, StringComparison.OrdinalIgnoreCase))
                {
                    sourcePrefix = new Regex(
                        @"^\s*" + Regex.Escape(baseSource) + @"(?:\s*\([^)]*\))?\s*:\s*(.*)",
                        RegexOptions.IgnoreCase);
                }
            }

            for (int i = 0; i < matches.Count; i++)
            {
                // Extract the block between this segment header and the next
                int blockStart = matches[i].Index + matches[i].Length;
                int blockEnd = (i + 1 < matches.Count)
                    ? matches[i + 1].Index
                    : response.Length;

                var block = response.Substring(blockStart, blockEnd - blockStart);
                var lines = block.Split(new[] { '\n' }, StringSplitOptions.None);

                // Find the target language line and collect continuation lines
                var targetText = new StringBuilder();
                bool foundTarget = false;
                string echoed = null;

                foreach (var line in lines)
                {
                    if (!foundTarget)
                    {
                        var targetMatch = targetPrefix.Match(line);
                        if (targetMatch.Success)
                        {
                            foundTarget = true;
                            targetText.Append(targetMatch.Groups[1].Value.Trim());
                            continue;
                        }
                        if (echoed == null && sourcePrefix != null)
                        {
                            var sourceMatch = sourcePrefix.Match(line);
                            if (sourceMatch.Success) echoed = sourceMatch.Groups[1].Value.Trim();
                        }
                        continue;
                    }

                    // Everything from here to the end of the block is part of the
                    // translation. The block is already bounded by the next
                    // "Segment N" header, so no other terminator is needed — and
                    // the two that used to be here both destroyed valid output:
                    //
                    //   * breaking on the first blank line truncated any segment
                    //     whose translation has more than one paragraph, keeping
                    //     only the first (reported by a user, 2026-07-29);
                    //   * breaking on /^\s*\w[\w\s]*:\s/ as a "language label"
                    //     matched any paragraph opening with a word and a colon.
                    //     \w matches Unicode letters in .NET, so a Chinese target
                    //     beginning "注意：" or an English one beginning "Note: "
                    //     was silently cut off at that point.
                    if (sourcePrefix != null && sourcePrefix.IsMatch(line))
                        break;

                    targetText.Append('\n').Append(line.TrimEnd('\r'));
                }

                if (foundTarget)
                {
                    var translation = targetText.ToString().Trim();
                    if (!string.IsNullOrEmpty(translation))
                    {
                        results.Add(new ReplyBlock
                        {
                            Label = matches[i].Groups[1].Value.Trim(),
                            Translation = translation,
                            EchoedSource = echoed
                        });
                    }
                }
            }

            return results;
        }

        // "Segment 175 [new]:", "Segment 331 a:", "Segment 12, file 2 [fuzzy, 80%]:".
        // A TM match header ("Segment 2 – 100% match") has no colon after the
        // number, so it is never taken for a block, even if a model echoes it.
        private static readonly Regex BlockHeader = new Regex(
            @"^Segment\s+(\d+(?:\s?[a-z](?![a-z]))?(?:\s*,\s*file\s+\d+)?)\s*(?:\[[^\]\r\n]*\])?\s*:",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        // ─── Translate: match a reply to the copied segments ────────

        /// <summary>A translation to write, and the segment it is for.</summary>
        public sealed class PasteItem
        {
            /// <summary>Index into the copied segments.</summary>
            public int SegmentIndex { get; set; }
            public string Translation { get; set; }
            /// <summary>The label as the reply wrote it.</summary>
            public string ReplyLabel { get; set; }
            /// <summary>True when the block repeated a source line, and it agreed.</summary>
            public bool SourceChecked { get; set; }
        }

        /// <summary>What Paste from Clipboard will write, and what it will not.</summary>
        public sealed class PastePlan
        {
            public List<PasteItem> Items { get; } = new List<PasteItem>();
            /// <summary>One line per block left out, for the log.</summary>
            public List<string> Problems { get; } = new List<string>();
            /// <summary>Set when nothing at all is written; says why.</summary>
            public string Refusal { get; set; }
        }

        /// <summary>
        /// Matches a reply to the segments it was copied with. A block is written
        /// only to the segment its label names, and only when the source line it
        /// repeats (if any) is that segment's. A block whose label names no copied
        /// segment, a second block for one segment, and a block whose source line
        /// is another segment's are left out and named in
        /// <see cref="PastePlan.Problems"/>. When half the blocks or more are left
        /// out, the reply was numbered some other way (renumbered by the model, or
        /// counted 1, 2, 3): nothing is written at all (<see cref="PastePlan.Refusal"/>),
        /// because the blocks that happen to fit cannot be trusted either.
        /// A reply with no "Segment" headers - a bare numbered list - can only be
        /// read where the labels are 1, 2, 3 anyway.
        /// </summary>
        public static PastePlan PlanTranslationPaste(
            string reply, IList<BatchSegment> segments, ClipboardLabels labels,
            string targetLang, string sourceLang,
            Supervertaler.Core.StructureContextMode structureContext = Supervertaler.Core.StructureContextMode.Off)
        {
            var plan = new PastePlan();
            if (segments == null || segments.Count == 0 || labels == null || labels.Labels.Count != segments.Count)
            {
                plan.Refusal = "The copied segments are not known any more. Copy to Clipboard again.";
                return plan;
            }

            var blocks = ParseBlocks(reply, targetLang, sourceLang);
            if (blocks.Count == 0)
            {
                var list = string.IsNullOrWhiteSpace(reply)
                    ? new List<ParsedTranslation>()
                    : TranslationPrompt.ParseBatchResponse(reply, segments.Count);
                if (list.Count == 0)
                {
                    plan.Refusal = "Could not parse any translations from the clipboard. "
                        + "Make sure the LLM response uses the numbered segment format.";
                    return plan;
                }
                if (!labels.LabelsArePositions)
                {
                    plan.Refusal = "The reply has lost its \"Segment\" headers, so its numbers cannot be matched "
                        + "to the segments safely. Nothing was written. Ask the AI to give the reply again "
                        + "in the format it was given, with every \"Segment\" header.";
                    return plan;
                }
                var taken = new HashSet<int>();
                foreach (var pt in list)
                {
                    int idx = pt.Number - 1;
                    if (idx < 0 || idx >= segments.Count)
                        plan.Problems.Add($"Number {pt.Number} in the AI's reply is not one of the copied segments – not imported.");
                    else if (!taken.Add(idx))
                        plan.Problems.Add($"Number {pt.Number} is in the AI's reply twice – only the first was imported.");
                    else
                        plan.Items.Add(new PasteItem { SegmentIndex = idx, Translation = pt.Translation, ReplyLabel = pt.Number.ToString() });
                }
                return plan;
            }

            var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < labels.Labels.Count; i++) byKey[Key(labels.Labels[i])] = i;

            var used = new HashSet<int>();
            int bad = 0;
            foreach (var b in blocks)
            {
                int idx;
                if (!byKey.TryGetValue(Key(b.Label), out idx))
                {
                    bad++;
                    plan.Problems.Add($"\"Segment {b.Label}\" in the AI's reply is not one of the copied segments"
                        + (labels.Merged && b.Label.IndexOf("file", StringComparison.OrdinalIgnoreCase) < 0
                            ? " (in this document a segment is named with its file, e.g. \"Segment 12, file 2\")" : "")
                        + " – not imported.");
                    continue;
                }
                var seg = segments[idx];
                if (b.EchoedSource != null && !SourceAgrees(b.EchoedSource, SourceAsCopied(seg, structureContext)))
                {
                    bad++;
                    plan.Problems.Add($"{seg.Label(capital: true)} not imported: the source text the AI's reply gives "
                        + $"under \"Segment {b.Label}\" is not this segment's.");
                    continue;
                }
                if (!used.Add(idx))
                {
                    bad++;
                    plan.Problems.Add($"\"Segment {b.Label}\" is in the AI's reply twice – only the first was imported.");
                    continue;
                }
                plan.Items.Add(new PasteItem
                {
                    SegmentIndex = idx, Translation = b.Translation, ReplyLabel = b.Label,
                    SourceChecked = b.EchoedSource != null
                });
            }

            // A block with no source line is matched by its number alone. Once any
            // block has failed, that is no longer enough: a reply renumbered 1, 2, 3
            // without its source lines fails only for the numbers below the first
            // copied one, and every number above would land on the wrong segment.
            if (bad > 0)
            {
                var unverified = plan.Items.Where(it => !it.SourceChecked).ToList();
                if (unverified.Count > 0)
                {
                    bad += unverified.Count;
                    plan.Items.RemoveAll(it => !it.SourceChecked);
                    plan.Problems.Add($"{unverified.Count} segment{(unverified.Count != 1 ? "s" : "")} in the AI's reply "
                        + "had no source line to check against, and other segments did not match – not imported.");
                }
            }

            if (bad > 0 && bad * 2 >= blocks.Count)
            {
                plan.Refusal = $"{bad} of the {blocks.Count} segments in the AI's reply do not match the copied segments "
                    + "by number and source text, so the reply was probably numbered another way. Nothing was written. "
                    + "Ask the AI to keep every \"Segment\" header exactly as it was given"
                    + (plan.Problems.Count > 0 ? ". First problem: " + plan.Problems[0] : ".");
                plan.Items.Clear();
            }
            return plan;
        }

        /// <summary>
        /// True when the source line a reply repeated is the segment's source. Only
        /// letters and digits count, case aside, so spacing, quotes, a non-breaking
        /// space or a closing "…" do not matter. A shortened source line (its start)
        /// agrees; so does one that differs only after its first 24 letters and
        /// digits, as when the model corrected a typo it was asked not to touch. An
        /// empty one says nothing and agrees.
        /// </summary>
        internal static bool SourceAgrees(string echoed, string source)
        {
            var e = LettersAndDigits(echoed);
            var s = LettersAndDigits(source);
            if (e.Length == 0 || e == s) return true;
            if (s.Length == 0) return false;
            if (s.StartsWith(e, StringComparison.Ordinal) && e.Length >= Math.Min(s.Length, 12)) return true;
            int common = 0, max = Math.Min(e.Length, s.Length);
            while (common < max && e[common] == s[common]) common++;
            return common >= 24;
        }

        private static string LettersAndDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        // ─── Helpers ──────────────────────────────────────────────────

        /// <summary>
        /// Determines the status annotation for a segment (new, fuzzy, draft, translated).
        /// </summary>
        private static string GetSegmentStatus(BatchSegment seg)
        {
            if (string.IsNullOrWhiteSpace(seg.ExistingTarget))
                return "new";

            var pair = seg.SegmentPairRef as ISegmentPair;
            if (pair == null)
                return "draft";

            try
            {
                var origin = pair.Properties?.TranslationOrigin;
                if (origin == null)
                    return "draft";

                var originType = origin.OriginType ?? "";
                var matchPct = origin.MatchPercent;

                // TM fuzzy or auto-propagated
                if (originType.Equals("tm", StringComparison.OrdinalIgnoreCase)
                    || originType.Equals("auto-propagated", StringComparison.OrdinalIgnoreCase))
                {
                    if (matchPct >= 100)
                        return "translated, 100%";
                    return "fuzzy, " + matchPct + "%";
                }

                // Machine translation
                if (originType.Equals("mt", StringComparison.OrdinalIgnoreCase)
                    || originType.Equals("nmt", StringComparison.OrdinalIgnoreCase)
                    || originType.Equals("adaptive-mt", StringComparison.OrdinalIgnoreCase))
                    return "machine translated";

                // Interactive (human-edited)
                if (originType.Equals("interactive", StringComparison.OrdinalIgnoreCase))
                    return "translated";

                return "draft";
            }
            catch
            {
                return "draft";
            }
        }
    }
}
