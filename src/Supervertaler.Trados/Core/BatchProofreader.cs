using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    // ─── Event Args ──────────────────────────────────────────

    public class ProofreadSegmentEventArgs : EventArgs
    {
        public int SegmentIndex { get; set; }
        public ProofreadingIssue Issue { get; set; }

        /// <summary>The AI's reply held no verdict for this segment, so
        /// <see cref="Issue"/> reads OK by default and not because the AI said
        /// so. A run over many segments counts it as OK and says how many there
        /// were; a check of one segment must not call that "no issues".</summary>
        public bool NoVerdict { get; set; }
    }

    public class ProofreadCompletedEventArgs : EventArgs
    {
        public int TotalChecked { get; set; }
        public int IssueCount { get; set; }
        public int OkCount { get; set; }
        /// <summary>Revise: segments sent but given no usable answer (left out
        /// of the reply, unreadable, or in a request that failed). Counted in
        /// neither <see cref="IssueCount"/> nor <see cref="OkCount"/>.</summary>
        public int NotAnsweredCount { get; set; }
        public TimeSpan Elapsed { get; set; }
        public bool Cancelled { get; set; }
    }

    // ─── Engine ──────────────────────────────────────────────

    /// <summary>
    /// Core batch proofreading engine. UI-agnostic – communicates via events.
    /// Parallel to BatchTranslator – uses the same event-driven pattern.
    /// </summary>
    public class BatchProofreader
    {
        public event EventHandler<BatchProgressEventArgs> Progress;
        public event EventHandler<ProofreadSegmentEventArgs> SegmentProofread;
        public event EventHandler<ProofreadCompletedEventArgs> Completed;

        /// <summary>
        /// Proofreads segments in batches using the configured LLM provider.
        /// This method is async and should be called on a background thread
        /// or via Task.Run.
        /// </summary>
        /// <param name="requestLead">Text that opens every request's user prompt
        /// (Proofread active segment: the terms and the segments around the one
        /// segment it checks), so that the system prompt stays the same bytes
        /// from one use to the next. Null for a run from the Batch tab, whose
        /// requests read as before.</param>
        public async Task ProofreadAsync(
            List<BatchSegment> segments,
            string sourceLang,
            string targetLang,
            AiSettings aiSettings,
            List<TermEntry> termbaseTerms,
            int batchSize,
            CancellationToken cancellationToken,
            string customPromptContent = null,
            IList<ReviewDocumentSegment> documentSegments = null,
            string kbContext = null,
            bool targetOnly = false,
            string requestLead = null,
            bool revise = false,
            Func<string, string, CancellationToken, Task<string>> send = null)
        {
            var sw = Stopwatch.StartNew();
            int totalChecked = 0;
            int issueCount = 0;
            int okCount = 0;
            int notAnswered = 0;
            var verb = revise ? "Revising" : "Proofreading";

            if (segments == null || segments.Count == 0)
            {
                Completed?.Invoke(this, new ProofreadCompletedEventArgs
                {
                    Elapsed = sw.Elapsed
                });
                return;
            }

            // Build system prompt with full bilingual document context (no truncation –
            // proofreading specifically benefits from cross-document consistency checks)
            // and the memory bank, which the translation is checked against.
            var includeDoc = aiSettings?.IncludeDocumentContext != false;
            var includeTermMeta = aiSettings?.IncludeTermMetadata != false;

            if (batchSize <= 0) batchSize = 20;

            // Split into batches: never two files, never one number twice.
            var batches = Batches(segments, batchSize);
            int totalBatches = batches.Count;

            // One request that holds the whole document needs no copy of it
            // (DocumentFor): it says so in one line instead.
            var document = DocumentFor(segments, includeDoc ? documentSegments : null, totalBatches, revise, targetOnly,
                out var wholeDocument);
            var systemPrompt = revise
                ? RevisePrompt.BuildSystemPrompt(sourceLang, targetLang, termbaseTerms, customPromptContent,
                    document, includeTermMeta, kbContext, targetOnly)
                : ProofreadingPrompt.BuildSystemPrompt(
                    sourceLang, targetLang, termbaseTerms, customPromptContent,
                    document, includeTermMeta, kbContext, targetOnly);

            // Resolve provider settings
            var provider = aiSettings.SelectedProvider ?? LlmModels.ProviderOpenAi;
            var model = aiSettings.GetSelectedModel();
            string apiKey = null, keyProblem = null, baseUrl = null;

            if (provider == LlmModels.ProviderOllama)
                baseUrl = aiSettings.OllamaEndpoint ?? "http://localhost:11434";
            else if (provider == LlmModels.ProviderCustomOpenAi)
            {
                var profile = aiSettings.GetActiveCustomProfile();
                if (profile != null)
                {
                    baseUrl = profile.Endpoint;
                    model = profile.Model;
                }
                apiKey = TradosApiKeys.For(profile, out keyProblem);
            }
            else
                apiKey = TradosApiKeys.For(provider, aiSettings, out keyProblem);

            // No key to use stops the run before any request, with the reason as its
            // one error - a provider is never sent a blank key. (A test's own
            // send function needs none.)
            if (send == null && apiKey == null && provider != LlmModels.ProviderOllama)
            {
                RaiseProgress(0, segments.Count, keyProblem, true, sw.Elapsed);
                Completed?.Invoke(this, new ProofreadCompletedEventArgs { Elapsed = sw.Elapsed });
                return;
            }

            // Determine max tokens based on model
            var modelInfo = LlmModels.FindModel(model);
            int maxTokens = modelInfo?.DefaultMaxTokens ?? 16384;

            RaiseProgress(0, segments.Count, revise ? "Starting Revise..." : "Starting proofreading...", false, TimeSpan.Zero);

            using (var client = send != null ? null : new LlmClient(provider, model, apiKey, baseUrl, maxTokens,
                ollamaTimeoutMinutes: aiSettings.OllamaTimeoutMinutes))
            {
                for (int batchNum = 0; batchNum < totalBatches; batchNum++)
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    int startIdx = batches[batchNum].start;
                    int endIdx = batches[batchNum].end;
                    int batchCount = endIdx - startIdx;

                    RaiseProgress(startIdx, segments.Count,
                        $"{verb} batch {batchNum + 1}/{totalBatches} " +
                        $"(segments {startIdx + 1}\u2013{endIdx})...",
                        false, sw.Elapsed);

                    try
                    {
                        var batchSw = Stopwatch.StartNew();

                        var userPrompt = BatchTranslator.WithLead(requestLead,
                            UserPromptFor(segments, startIdx, endIdx, targetOnly, revise, wholeDocument));

                        // Call LLM. enablePromptCaching: the system prompt (instructions + termbase +
                        // memory bank + bilingual document context) is byte-stable across all batches
                        // in this proofread run. Anthropic and OpenRouter→Anthropic add explicit cache_control markers;
                        // OpenAI/DeepSeek/Gemini 2.5+ benefit from implicit automatic caching.
                        var response = send != null
                            ? await send(systemPrompt, userPrompt, cancellationToken)
                            : await client.SendPromptAsync(
                                userPrompt, systemPrompt, maxTokens, cancellationToken,
                                feature: revise ? PromptLogFeature.Revise : PromptLogFeature.Proofread,
                                enablePromptCaching: true);

                        if (revise)
                        {
                            var (ok, revised, unread) = ApplyReviseReply(response, segments, startIdx, endIdx);
                            okCount += ok; issueCount += revised; notAnswered += unread;
                            totalChecked += batchCount;
                            batchSw.Stop();
                            RaiseProgress(endIdx, segments.Count,
                                $"\u2713 Batch {batchNum + 1} complete: {revised} revised, {ok} unchanged" +
                                (unread > 0 ? $", {unread} not answered" : "") +
                                $" ({batchSw.Elapsed.TotalSeconds:F1}s)", false, sw.Elapsed);
                            if (unread > 0)
                                RaiseProgress(endIdx, segments.Count,
                                    $"Batch {batchNum + 1}: the AI's reply gave no usable answer for {unread} of {batchCount} segments. " +
                                    "They are not revised and are listed on the Reports tab. Run Revise on them again, or try another model.",
                                    true, sw.Elapsed);
                            continue;
                        }

                        // Parse response
                        var parsed = ProofreadingPrompt.ParseBatchResponse(
                            response, startIdx + 1, batchCount);

                        // Map parsed results back to segments by Studio's number (ReviewNumber)
                        var resultMap = new Dictionary<string, (bool isOk, string issue, string suggestion, string evidence, string corrected)>(StringComparer.Ordinal);
                        foreach (var p in parsed)
                            resultMap[p.segmentNumber] = (p.isOk, p.issueDescription, p.suggestion, p.evidence, p.corrected);

                        // Apply results
                        int batchIssues = 0;
                        int batchOk = 0;
                        int batchUnread = 0;

                        for (int i = startIdx; i < endIdx; i++)
                        {
                            // The number the request's header gave it: Studio's (ReviewNumber).
                            var number = ReviewNumber.Key(ReviewNumber.Of(segments[i]));
                            var proofResult = IssueFor(segments[i]);

                            bool noVerdict = false;
                            if (resultMap.TryGetValue(number, out var result))
                            {
                                proofResult.IsOk = result.isOk;
                                proofResult.IssueDescription = result.issue;
                                proofResult.Suggestion = result.suggestion;
                                proofResult.Evidence = result.evidence;
                                // What Apply on the Reports tab would write; null when
                                // the reply gave none or it changes nothing.
                                if (!result.isOk)
                                    proofResult.CorrectedTarget = ProofreadCorrection.Normalise(
                                        segments[i].ExistingTarget, result.corrected);
                            }
                            else
                            {
                                // No result from AI – mark as OK by default
                                proofResult.IsOk = true;
                                noVerdict = true;
                                batchUnread++;
                            }

                            SegmentProofread?.Invoke(this, new ProofreadSegmentEventArgs
                            {
                                SegmentIndex = segments[i].Index,
                                Issue = proofResult,
                                NoVerdict = noVerdict
                            });

                            if (proofResult.IsOk)
                            {
                                batchOk++;
                                okCount++;
                            }
                            else
                            {
                                batchIssues++;
                                issueCount++;
                            }

                            totalChecked++;
                            RaiseProgress(i + 1, segments.Count, null, false, sw.Elapsed);
                        }

                        batchSw.Stop();
                        RaiseProgress(endIdx, segments.Count,
                            $"\u2713 Batch {batchNum + 1} complete: " +
                            $"{batchOk} OK, {batchIssues} issues" +
                            $" ({batchSw.Elapsed.TotalSeconds:F1}s)",
                            false, sw.Elapsed);

                        // A segment the reply gave no verdict for that could be read
                        // is counted as OK above, so a reply in a shape the parser
                        // does not know looked exactly like a clean run (18 Oct 2026:
                        // 21 of 21, three real issues among them). Say so.
                        if (batchUnread > 0)
                            RaiseProgress(endIdx, segments.Count,
                                $"Batch {batchNum + 1}: no verdict could be read for {batchUnread} of {batchCount} " +
                                "segments in the AI's reply, so they are shown as OK. Run them again, or try another model.",
                                true, sw.Elapsed);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (PromptTooLargeException ex)
                    {
                        // Every batch carries the same instructions: see BatchTranslator.
                        RaiseProgress(endIdx, segments.Count,
                            $"✗ Stopped at batch {batchNum + 1}: {ex.Message}",
                            true, sw.Elapsed);
                        break;
                    }
                    catch (Exception ex)
                    {
                        // Log the batch error and continue to next batch. In
                        // Revise every segment of it is "not answered", so the
                        // report lists them rather than count them unchanged.
                        if (revise)
                        {
                            for (int i = startIdx; i < endIdx; i++)
                                RaiseNotAnswered(segments[i]);
                            notAnswered += batchCount;
                        }
                        totalChecked += batchCount;
                        RaiseProgress(endIdx, segments.Count,
                            $"\u2717 Batch {batchNum + 1} failed: {ex.Message}",
                            true, sw.Elapsed);
                    }
                }
            }

            sw.Stop();

            Completed?.Invoke(this, new ProofreadCompletedEventArgs
            {
                TotalChecked = totalChecked,
                IssueCount = issueCount,
                OkCount = okCount,
                NotAnsweredCount = notAnswered,
                Elapsed = sw.Elapsed,
                Cancelled = cancellationToken.IsCancellationRequested
            });
        }

        /// <summary>
        /// The user prompt for the batch of <paramref name="segments"/> from
        /// <paramref name="startIdx"/> up to <paramref name="endIdx"/>. Internal so
        /// Preview prompt builds it through the same function the run does.
        /// Segments carry the numbers Studio shows (<see cref="ReviewNumber"/>), so the
        /// model can cite them against the same numbers in # DOCUMENT CONTENT, and their
        /// tags as placeholders, the target's numbered as the source's
        /// (<see cref="SegmentTagHandler.ToProofreadText"/>), so a Corrected line
        /// comes back with them. <paramref name="targetOnly"/> leaves the
        /// source out (<see cref="ProofreadingPrompt.BuildTargetOnlySystemPrompt"/>).
        /// </summary>
        internal static string UserPromptFor(IList<BatchSegment> segments, int startIdx, int endIdx,
            bool targetOnly = false, bool revise = false, bool wholeDocument = false)
        {
            // wholeDocument: the request holds the whole document and the system
            // prompt has no # DOCUMENT CONTENT (DocumentFor); it says so, once.
            // Clipboard Mode's one request can span the files of a merged
            // document: then every header names its file (RequestFiles).
            var files = RequestFiles(segments, startIdx, endIdx);
            bool multi = revise && files.Count > 1;

            // 214: each segment's origin as Studio records it, and the memory's
            // matches for the segments that have one.
            var origins = new List<string>(endIdx - startIdx);
            for (int i = startIdx; i < endIdx; i++) origins.Add(segments[i].Origin);
            var memoryBlock = MemoryBlockFor(segments, startIdx, endIdx, targetOnly, revise, multi ? files : null);

            if (multi)
            {
                var multiSegs = new List<(string number, int file, string source, string target)>(endIdx - startIdx);
                for (int i = startIdx; i < endIdx; i++)
                    multiSegs.Add((ReviewNumber.Of(segments[i]), FileNumber(files, segments[i].File),
                        segments[i].SourceText, segments[i].ExistingTarget));
                return RevisePrompt.BuildMultiFileUserPrompt(multiSegs, targetOnly, files, origins, memoryBlock, wholeDocument);
            }

            var promptSegments = new List<(string number, string source, string target)>(endIdx - startIdx);
            for (int i = startIdx; i < endIdx; i++)
            {
                promptSegments.Add((
                    number: ReviewNumber.Of(segments[i]), // the number Studio shows; per file in a merged document
                    source: segments[i].SourceText,
                    target: segments[i].ExistingTarget
                ));
            }
            // A batch holds one file (Batches), so it can say which.
            var file = endIdx > startIdx ? segments[startIdx].File : null;
            return revise
                ? RevisePrompt.BuildBatchUserPrompt(promptSegments, targetOnly, file, origins, memoryBlock, wholeDocument)
                : ProofreadingPrompt.BuildBatchUserPrompt(promptSegments, targetOnly, file, origins, memoryBlock, wholeDocument);
        }

        /// <summary>
        /// The translation memory block for the segments from
        /// <paramref name="startIdx"/> up to <paramref name="endIdx"/>
        /// (<see cref="RevisePrompt.BuildMemoryBlock"/>), from the matches the
        /// run's search left on them (TmSourceText / TmTargetText); "" when none
        /// has one. None without the source: a match is there to be compared
        /// with it. <paramref name="files"/> is the request's file list when its
        /// headers name their file, null otherwise.
        /// </summary>
        internal static string MemoryBlockFor(IList<BatchSegment> segments, int startIdx, int endIdx,
            bool targetOnly, bool revise, List<string> files)
        {
            if (targetOnly) return "";
            var memory = new List<RevisePrompt.MemoryEntry>();
            for (int i = startIdx; i < endIdx; i++)
            {
                var seg = segments[i];
                if (string.IsNullOrWhiteSpace(seg.TmSourceText) || string.IsNullOrWhiteSpace(seg.TmTargetText))
                    continue;
                memory.Add(new RevisePrompt.MemoryEntry
                {
                    Label = "Segment " + ReviewNumber.Header(ReviewNumber.Of(seg))
                        + (files != null ? ", file " + FileNumber(files, seg.File) : ""),
                    Source = seg.SourceText,
                    Target = seg.ExistingTarget,
                    TmSource = seg.TmSourceText,
                    TmTarget = seg.TmTargetText,
                    Percent = seg.TmMatchPercent,
                    Numbers = seg.TmNumbers
                });
            }
            return RevisePrompt.BuildMemoryBlock(memory, revise);
        }

        /// <summary>
        /// Revise: reads one request's reply and raises one SegmentProofread per
        /// segment of it. Returns how many were unchanged, revised, and not
        /// answered. A REVISED answer becomes a proposal (an issue whose
        /// CorrectedTarget Apply writes) only when its text differs from the
        /// target; one with no text, or no answer at all, is not answered. A
        /// number the request did not hold is ignored. Shared by the API run
        /// and Paste from Clipboard, so both read a reply the same way.
        /// </summary>
        internal (int ok, int revised, int notAnswered) ApplyReviseReply(
            string response, IList<BatchSegment> segments, int startIdx, int endIdx)
        {
            // Matched by number, and in a request that spans several files
            // (Clipboard Mode on a merged document) by file and number: each file
            // is numbered from 1. There an answer that names no file, or a file
            // the request did not have, matches nothing - it is never guessed.
            // In a one-file request a file, if named, must be file 1.
            var files = RequestFiles(segments, startIdx, endIdx);
            bool multi = files.Count > 1;
            var answers = new Dictionary<string, RevisePrompt.Answer>(StringComparer.Ordinal);
            foreach (var a in RevisePrompt.ParseBatchResponse(response))
            {
                if (multi ? (a.File < 1 || a.File > files.Count) : a.File > 1) continue;
                answers[AnswerKey(multi ? a.File : 0, a.Number)] = a;   // a repeated number: the last answer stands
            }

            int ok = 0, revised = 0, unread = 0;
            for (int i = startIdx; i < endIdx; i++)
            {
                var seg = segments[i];
                var key = AnswerKey(multi ? FileNumber(files, seg.File) : 0, ReviewNumber.Key(ReviewNumber.Of(seg)));
                if (!answers.TryGetValue(key, out var answer)
                    || (answer.Revised && string.IsNullOrWhiteSpace(answer.Text)))
                {
                    RaiseNotAnswered(seg);
                    unread++;
                    continue;
                }

                var issue = IssueFor(seg);
                var corrected = answer.Revised ? ProofreadCorrection.Normalise(seg.ExistingTarget, answer.Text) : null;
                if (corrected == null)
                {
                    issue.IsOk = true;
                    ok++;
                }
                else
                {
                    issue.IsOk = false;
                    issue.IssueDescription = string.IsNullOrWhiteSpace(answer.Change) ? "Revised." : answer.Change;
                    issue.CorrectedTarget = corrected;
                    revised++;
                }
                SegmentProofread?.Invoke(this, new ProofreadSegmentEventArgs { SegmentIndex = seg.Index, Issue = issue });
            }
            return (ok, revised, unread);
        }

        private static string AnswerKey(int file, string number) => file + "|" + number;

        /// <summary>The files the segments from <paramref name="startIdx"/> up to
        /// <paramref name="endIdx"/> belong to, in order of first appearance -
        /// file k of a multi-file request is element k - 1. Empty for a document
        /// of one file (File is null there); one entry for a request within one
        /// file of a merged document, which is every API request (Batches).</summary>
        internal static List<string> RequestFiles(IList<BatchSegment> segments, int startIdx, int endIdx)
        {
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = startIdx; i < endIdx; i++)
            {
                var f = segments[i].File;
                if (f != null && seen.Add(f)) files.Add(f);
            }
            return files;
        }

        /// <summary>1-based number of <paramref name="file"/> in
        /// <see cref="RequestFiles"/>'s list, 0 when it is not there.</summary>
        internal static int FileNumber(List<string> files, string file) =>
            file == null ? 0 : files.FindIndex(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase)) + 1;

        private void RaiseNotAnswered(BatchSegment seg)
        {
            var issue = IssueFor(seg);
            issue.IsOk = true;   // nothing to apply; the report lists it apart
            SegmentProofread?.Invoke(this, new ProofreadSegmentEventArgs
            {
                SegmentIndex = seg.Index, Issue = issue, NoVerdict = true
            });
        }

        private static ProofreadingIssue IssueFor(BatchSegment seg)
        {
            string puId = null, segId = null;
            if (seg.SegmentPairRef is string[] refArr && refArr.Length >= 2)
            {
                puId = refArr[0];
                segId = refArr[1];
            }
            var number = ReviewNumber.Of(seg);
            return new ProofreadingIssue
            {
                SegmentIndex = seg.Index,
                SegmentNumber = ReviewNumber.Numeric(number),
                Number = number,   // as Studio shows it: "331 a" for a split segment
                FileName = seg.File,
                SourceText = seg.SourceText,
                TargetText = seg.ExistingTarget,
                SegmentPairRef = seg.SegmentPairRef,
                ParagraphUnitId = puId,
                SegmentId = segId
            };
        }

        /// <summary>
        /// The requests a run is split into, as [start, end) ranges of
        /// <paramref name="segments"/>: at most <paramref name="batchSize"/>
        /// segments each, and a new one wherever the file changes or a number
        /// would repeat. The reply's verdicts are matched back by number, and
        /// Studio numbers every file of a merged document from 1, so a request
        /// holding segment 3 of two files gave both of them one verdict - a
        /// finding, a comment and an Apply on a segment it was not about (found
        /// live 24 Oct 2026). One file, one number: the match cannot be wrong.
        /// Internal so Preview prompt shows the first request the run sends.
        /// </summary>
        internal static List<(int start, int end)> Batches(IList<BatchSegment> segments, int batchSize)
        {
            var batches = new List<(int start, int end)>();
            if (segments == null || segments.Count == 0) return batches;
            if (batchSize <= 0) batchSize = 20;

            int start = 0;
            var numbers = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < segments.Count; i++)
            {
                var number = ReviewNumber.Key(ReviewNumber.Of(segments[i]));
                if (i > start && (i - start >= batchSize
                        || !string.Equals(segments[i].File, segments[start].File, StringComparison.OrdinalIgnoreCase)
                        || numbers.Contains(number)))
                {
                    batches.Add((start, i));
                    start = i;
                    numbers.Clear();
                }
                numbers.Add(number);
            }
            batches.Add((start, segments.Count));
            return batches;
        }

        /// <summary>
        /// The document a run's system prompt carries: <paramref name="document"/>,
        /// or null when the run is one request (<paramref name="requests"/>) that
        /// holds every segment the block would list - Clipboard Mode, or a short
        /// document through the API - since it would only repeat the request.
        /// <paramref name="wholeDocument"/> then says so, for the request's one
        /// line (<see cref="ReviewDocument.WholeDocumentLine"/>). A run of
        /// several requests keeps the block: each request holds a part.
        /// Internal so Preview prompt and Clipboard Mode decide it the same way.
        /// </summary>
        internal static IList<ReviewDocumentSegment> DocumentFor(IList<BatchSegment> segments,
            IList<ReviewDocumentSegment> document, int requests, bool revise, bool targetOnly, out bool wholeDocument)
        {
            // Revise and the translation-only check list translated segments only.
            wholeDocument = requests == 1
                && ReviewDocument.RequestHoldsWholeDocument(segments, document, translatedOnly: revise || targetOnly);
            return wholeDocument ? null : document;
        }

        private void RaiseProgress(int current, int total, string message,
            bool isError, TimeSpan elapsed)
        {
            Progress?.Invoke(this, new BatchProgressEventArgs
            {
                Current = current,
                Total = total,
                Message = message,
                IsError = isError,
                Elapsed = elapsed
            });
        }
    }
}
