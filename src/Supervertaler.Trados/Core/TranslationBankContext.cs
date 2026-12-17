using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Supervertaler.Core;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The memory-bank block a TRANSLATION sends - Batch Translate, Alt+T, the
    /// prompt preview and SuperBench - for one document.
    ///
    /// <para>It differs from the chat's block in two ways. Notes marked
    /// <c>audience: assistant</c> stay out: they are written for the AI Assistant
    /// and the MCP clients, and the chat and MCP still load them. And a bank over
    /// <see cref="BankExtract.Threshold"/> is narrowed to the part this document
    /// needs (see <see cref="BankExtract"/>): the terminology rows that occur in
    /// it, and the articles one small AI call picks from the start of the
    /// document.</para>
    ///
    /// <para>That call is made the first time a document is translated, never
    /// when it is opened, so no AI call is made and no document text leaves the
    /// machine unless the translator translates (decided 27 Sep 2026). The result
    /// is then reused for the document until the bank changes, so every request
    /// of a job carries the same bytes and reads the provider's prompt
    /// cache.</para>
    ///
    /// <para>Everything here may run off the UI thread. It reads no Trados object:
    /// the view part gathers the document and the bank on the UI thread and hands
    /// them in.</para>
    /// </summary>
    internal static class TranslationBankContext
    {
        /// <summary>The budget every translation prompt has carried the bank under.</summary>
        internal const int TokenBudget = 24000;

        /// <summary>How long the article choice may take before every article is kept.</summary>
        internal static readonly TimeSpan ChooserTimeout = TimeSpan.FromSeconds(90);

        /// <summary>
        /// The time the article choice gets: <see cref="ChooserTimeout"/> for a
        /// cloud model, the translator's local-server timeout for a model on their
        /// own machine. 90 seconds is never enough without a graphics card: the
        /// choice is a ~4,300-token prompt, and gemma4:26b-a4b reads ~16 tokens a
        /// second on Michael's PC, so it gave up every time and kept every
        /// article (2026-10-17) - including house rules written for other
        /// language directions and kinds of text. Michael chose to let it finish:
        /// it is asked once per document, and with a graphics card it takes
        /// seconds anyway.
        /// </summary>
        internal static TimeSpan ChooserTimeoutFor(string provider, int localTimeoutMinutes)
        {
            if (!IsLocalServer(provider)) return ChooserTimeout;
            return TimeSpan.FromMinutes(localTimeoutMinutes > 0
                ? localTimeoutMinutes
                : LlmClient.LocalServerDefaultTimeoutMinutes);
        }

        /// <summary>Ollama, or an OpenAI-compatible server such as LM Studio.</summary>
        internal static bool IsLocalServer(string provider) =>
            provider == LlmModels.ProviderOllama || provider == LlmModels.ProviderCustomOpenAi;

        /// <summary>How many extract files are kept - one per document ever translated would grow forever.</summary>
        internal const int KeepFiles = 200;

        /// <summary>An extract file not rewritten for this long belongs to a finished job.</summary>
        internal static readonly TimeSpan KeepFilesFor = TimeSpan.FromDays(90);

        /// <summary>
        /// Where each document's extract is written for the translator to read.
        /// Outside the bank folders, which may be synced or kept in git; memoQ
        /// keeps its own under memoq/.
        /// </summary>
        internal static string ExtractsDir => Path.Combine(UserDataPath.TradosDir, "bank-extracts");

        internal sealed class Result
        {
            /// <summary>What goes into the prompt; null when there is nothing to send.</summary>
            public string Block;

            /// <summary>
            /// What <see cref="Block"/> was formatted from: the bank as selected for
            /// the document, or null when nothing from it is sent. Kept so the project
            /// instructions can be put in their place without selecting again
            /// (<see cref="WithInstructions"/>). Never changed after it is made.
            /// </summary>
            public KbContext Context;

            /// <summary>The project instructions in <see cref="Block"/>, when it has any.</summary>
            public ProjectInstructions.Loaded Instructions;

            /// <summary>Lines for the Batch log, each complete in itself.</summary>
            public List<string> Log = new List<string>();

            /// <summary>
            /// Why the model could not be asked which parts of the bank the document
            /// needs, so that all of them went in, or that the bank chosen was not
            /// found (<see cref="MissingBankLine"/>); null when neither happened.
            /// For the prompt preview, which shows it in amber.
            /// </summary>
            public string SelectionProblem;

            /// <summary>
            /// The question did not reach a model (server down, refused, an error
            /// reply). Such a result is not kept for the document: the next caller
            /// asks again. A timeout is kept - asking again costs the same wait.
            /// </summary>
            internal bool AskAgain;
        }

        /// <summary>
        /// The files <see cref="MemoryBankReader.LoadContext"/> reads - the
        /// top-level <c>*.md</c> of the bank and of <c>_shared</c> - by name, size
        /// and time, so an edit, an addition, a removal or a rename all change it.
        /// <c>reference/</c> never reaches a prompt, so it is not looked at. A few
        /// files, cheap enough to take on every translation. With
        /// <paramref name="projectName"/>, the project's own file in the bank too
        /// (<c>projects/&lt;project&gt;.md</c>), so a Quick Add into it during a job
        /// reaches the next request.
        /// </summary>
        internal static string BankFingerprint(string bankDir, string projectName = null)
        {
            var sb = new StringBuilder();
            var projectFile = MemoryBanks.ProjectFilePath(projectName);
            if (projectFile != null && bankDir != null)
            {
                sb.Append('>').Append(projectFile);
                try
                {
                    var f = new FileInfo(Path.Combine(bankDir, projectFile.Replace('/', Path.DirectorySeparatorChar)));
                    if (f.Exists) sb.Append(':').Append(f.Length).Append(':').Append(f.LastWriteTimeUtc.Ticks);
                }
                catch { sb.Append(":unlisted:").Append(Guid.NewGuid().ToString("N")); }
            }
            foreach (var dir in new[] { bankDir, SharedDir(bankDir) })
            {
                sb.Append('>').Append(dir);
                if (dir == null || !Directory.Exists(dir)) continue;
                try
                {
                    var files = new DirectoryInfo(dir).GetFiles("*.md", SearchOption.TopDirectoryOnly);
                    Array.Sort(files, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                    foreach (var f in files)
                        sb.Append('|').Append(f.Name).Append(':').Append(f.Length)
                          .Append(':').Append(f.LastWriteTimeUtc.Ticks);
                }
                catch
                {
                    // Never matches a cached block: a bank that could not be listed
                    // is read again next time rather than remembered as it looked.
                    sb.Append("|unlisted:").Append(Guid.NewGuid().ToString("N"));
                }
            }
            return sb.ToString();
        }

        // The block made last, and what it was made from. One document at a time:
        // a translator works in one, and a second key would only keep a finished
        // job's selection alive.
        private static readonly object _lastLock = new object();
        private static string _lastKey;
        private static Task<Result> _last;

        /// <summary>
        /// The bank block a translation of one document sends, for every caller
        /// that translates: Batch Translate, Proofread, Preview prompt, SuperBench
        /// and Translate active segment (Alt+T) - with the Supervertaler Assistant
        /// pane or without it. There is no second way to get one, so two callers
        /// cannot send different banks for the same document and settings.
        ///
        /// <para>Null (as a completed task) when the setting is off or the bank
        /// has no files. Made once per bank, state of its files, language pair and
        /// document, and the same task is handed to every caller after that, so
        /// all the requests of a job carry the same bytes. A bank at or under
        /// <see cref="BankExtract.Threshold"/> is read here and is ready at once.
        /// A larger one is selected on a pool thread - it may ask the model which
        /// articles the document needs - and the caller waits where it can.</para>
        ///
        /// <para><paramref name="documentText"/> and <paramref name="createClient"/>
        /// are called here, on the caller's thread, and only for a bank over the
        /// threshold: reading the document is the host's business, and its
        /// thread's. The task returned never faults.</para>
        /// </summary>
        /// <param name="bankName">The project's bank; blank for the default one.</param>
        /// <param name="createClient">A client for the model the translation uses, or
        /// null when there is none: then every article is kept.</param>
        internal static Task<Result> ForDocument(
            AiSettings ai,
            string bankName,
            string projectName,
            string sourceLang,
            string targetLang,
            string documentKey,
            string fileName,
            Func<string> documentText,
            Func<LlmClient> createClient)
        {
            var task = ForDocumentCore(ai, bankName, projectName, sourceLang, targetLang,
                documentKey, fileName, documentText, createClient);
            var missing = MissingBankLine(ai, bankName);
            if (missing == null) return task;

            // A copy per caller: the remembered task is shared, and the line must
            // not end up in it twice, nor stay there once the folder is back.
            return task.ContinueWith(t => WithMissingBank(t.Status == TaskStatus.RanToCompletion ? t.Result : null, missing),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        // The folder last reported missing to the diagnostic log, so Alt+T on every
        // segment writes it once, not once a segment.
        private static readonly object _missingLock = new object();
        private static string _missingReported;

        /// <summary>
        /// The line a translation's log and its prompt preview get when the bank
        /// chosen for it has no folder, so nothing from it can be sent; null when
        /// the bank is there, when none was chosen (the default bank, which most
        /// data folders do not have) or when SuperMemory is switched off.
        ///
        /// <para>Until 215 this was silent: a bank the list showed as active sent
        /// nothing in any mode, and neither the run's log nor the preview said so.
        /// The <c>_shared</c> bank, when there is one, is still sent, and the line
        /// says that too.</para>
        /// </summary>
        internal static string MissingBankLine(AiSettings ai, string bankName)
        {
            try
            {
                if (ai?.IncludeSuperMemoryContext == false) return null;
                if (string.IsNullOrWhiteSpace(bankName)) return null;
                if (string.Equals(bankName.Trim(), UserDataPath.DefaultMemoryBankName, StringComparison.OrdinalIgnoreCase)) return null;
                if (UserDataPath.IsSharedBankName(bankName)) return null;

                var bankDir = UserDataPath.GetMemoryBankDir(bankName);
                if (Directory.Exists(bankDir)) return null;

                var sharedSent = UserDataPath.HasBankToRead(bankDir);
                var line = "SuperMemory: the memory bank '" + bankName + "' was not found (no folder "
                    + bankDir + "), so nothing from it is sent"
                    + (sharedSent ? ", only the " + MemoryBankReader.SharedBankName + " bank" : "")
                    + ". Choose a bank in the SuperMemory list, or check that its folder is still there.";

                bool report;
                lock (_missingLock)
                {
                    report = !string.Equals(_missingReported, bankDir, StringComparison.OrdinalIgnoreCase);
                    if (report) _missingReported = bankDir;
                }
                // Always written: a translation that goes out without the chosen bank
                // must leave a trace whatever the logging setting.
                if (report) DiagnosticLog.WriteAlways("SuperMemory", line);
                return line;
            }
            catch
            {
                return null;   // a check that cannot be made must not stop a translation
            }
        }

        // The missing-bank line the chat last showed; null once the bank is found.
        private static string _chatNoticeShown;

        /// <summary>
        /// The <see cref="MissingBankLine"/> for the chat pane, which shows it as
        /// a notice: returned the first time a message goes out without the chosen
        /// bank, then null until the bank changes or its folder comes back, so the
        /// chat says it once rather than under every message.
        /// </summary>
        internal static string MissingBankChatNotice(AiSettings ai, string bankName)
        {
            var line = MissingBankLine(ai, bankName);
            lock (_missingLock)
            {
                if (line == null) { _chatNoticeShown = null; return null; }
                if (string.Equals(_chatNoticeShown, line, StringComparison.Ordinal)) return null;
                _chatNoticeShown = line;
                return line;
            }
        }

        /// <summary>
        /// A copy of <paramref name="bank"/> (null: nothing from the bank) with
        /// <paramref name="line"/> first in its log and in
        /// <see cref="Result.SelectionProblem"/>, which the prompt preview shows.
        /// </summary>
        internal static Result WithMissingBank(Result bank, string line)
        {
            var result = new Result
            {
                Block = bank?.Block,
                Context = bank?.Context,
                Instructions = bank?.Instructions,
                AskAgain = bank?.AskAgain ?? false,
                SelectionProblem = string.IsNullOrEmpty(bank?.SelectionProblem)
                    ? line
                    : line + " " + bank.SelectionProblem,
            };
            result.Log.Add(line);
            if (bank != null) result.Log.AddRange(bank.Log);
            return result;
        }

        private static Task<Result> ForDocumentCore(
            AiSettings ai,
            string bankName,
            string projectName,
            string sourceLang,
            string targetLang,
            string documentKey,
            string fileName,
            Func<string> documentText,
            Func<LlmClient> createClient)
        {
            var none = Task.FromResult<Result>(null);
            try
            {
                if (ai?.IncludeSuperMemoryContext == false) return none;

                if (string.IsNullOrWhiteSpace(bankName)) bankName = UserDataPath.DefaultMemoryBankName;
                var bankDir = UserDataPath.GetMemoryBankDir(bankName);
                // The bank or _shared beside it: a project with no bank of its own
                // still sends the house defaults.
                if (!UserDataPath.HasBankToRead(bankDir)) return none;
                var reader = new MemoryBankReader(bankDir);

                var key = CacheKey(bankDir, projectName, sourceLang, targetLang, documentKey);
                lock (_lastLock)
                {
                    if (_last != null && string.Equals(key, _lastKey, StringComparison.Ordinal)) return _last;
                }

                // Untrimmed: the selection decides what goes before the budget does.
                // No domain: it only labels the result, and detecting it analyses the
                // whole document on every call.
                var full = reader.LoadContext(projectName, null, sourceLang, targetLang,
                    tokenBudget: 0, forTranslation: true);

                Task<Result> task;
                if (full == null)
                {
                    task = none;
                }
                else if (full.EstimatedTokens <= BankExtract.Threshold)
                {
                    // Sent whole, as before: needs neither the document nor a model.
                    task = Task.FromResult(Build(full, null, sourceLang, targetLang,
                        null, null, null, null, null));
                }
                else
                {
                    var text = documentText?.Invoke() ?? "";
                    var client = createClient?.Invoke();   // none: no way to choose, so every article is kept
                    var chooserName = ai == null ? null
                        : (ai.SelectedProvider == LlmModels.ProviderCustomOpenAi
                            ? ai.GetActiveCustomProfile()?.Model
                            : ai.GetModelFor(AiTask.Light));
                    var label = (projectName ?? "this project") + ", " + (fileName ?? "this document")
                        + (reader.VaultExists
                            ? ", bank '" + bankName + "'"
                            : ", no project bank (" + MemoryBankReader.SharedBankName + " only)");
                    var stem = FileStem(fileName, documentKey);
                    var chooserTimeout = ChooserTimeoutFor(ai?.SelectedProvider, ai?.OllamaTimeoutMinutes ?? 0);

                    task = Task.Run(() =>
                    {
                        Exception chooserError = null;
                        try
                        {
                            var result = Build(full, text, sourceLang, targetLang,
                                client == null
                                    ? null
                                    : (Func<ArticleSelectionRequest, IList<string>>)(request =>
                                    {
                                        try { return ChooseArticles(client, request, chooserTimeout); }
                                        catch (Exception ex) { chooserError = ex; throw; }
                                    }),
                                chooserName,
                                // A reader of its own: this runs on a pool thread.
                                () => new MemoryBankReader(bankDir).LoadContext(projectName, null, sourceLang, targetLang,
                                    tokenBudget: TokenBudget, forTranslation: true),
                                label, stem);
                            if (chooserError != null) NoteSelectionProblem(result, chooserError);
                            return result;
                        }
                        finally { client?.Dispose(); }
                    });
                }

                lock (_lastLock)
                {
                    _lastKey = key;
                    _last = task;
                }
                // Registered only now that _last holds the task: a refused connection
                // fails in milliseconds, possibly before the assignment above.
                task.ContinueWith(ForgetIfAskAgain, TaskContinuationOptions.ExecuteSynchronously);
                return task;
            }
            catch (Exception ex)
            {
                // Always written: with the bank switched on, a translation that goes
                // out without it must leave a trace whatever the logging setting.
                DiagnosticLog.WriteAlways("SuperMemory", "Could not prepare the bank for translation, so nothing from it is sent: " + ex.Message);
                return none;   // the bank is optional - never block translation
            }
        }

        /// <summary>What a document's remembered block is keyed on: bank, state of its files, language pair, document.</summary>
        private static string CacheKey(string bankDir, string projectName, string sourceLang, string targetLang, string documentKey)
            => string.Join("\n", bankDir, BankFingerprint(bankDir, projectName), sourceLang, targetLang, documentKey);

        /// <summary>
        /// The bank block for Clipboard Mode (Copy to Clipboard and its Preview
        /// prompt): the block <see cref="ForDocument"/> makes, made without ever
        /// asking a model. Clipboard Mode is for translators with no API key, so a
        /// bank over <see cref="BankExtract.Threshold"/> cannot have its articles
        /// chosen: when an earlier run already chose them for this document, bank
        /// state and language pair (the remembered block), that choice is reused;
        /// otherwise <see cref="BankExtract"/> runs with no chooser - terminology rows
        /// narrowed to the document, every article kept, the usual budget trimming,
        /// exactly as when the choice fails on a run.
        ///
        /// <para>Synchronous, and it never changes the remembered block: a block
        /// made here without a choice must not stand in for the choice the next run
        /// makes. Its <see cref="Result.Log"/> holds one line naming the bank and
        /// what of it goes. Null when the setting is off or there is no bank to
        /// read, as for a run. <paramref name="documentText"/> is called on the
        /// caller's thread, and only for a large bank with no remembered choice.
        /// Never throws.</para>
        /// </summary>
        internal static Result ForClipboard(
            AiSettings ai,
            string bankName,
            string projectName,
            string sourceLang,
            string targetLang,
            string documentKey,
            string fileName,
            Func<string> documentText)
        {
            var result = ForClipboardCore(ai, bankName, projectName, sourceLang, targetLang,
                documentKey, fileName, documentText);
            var missing = MissingBankLine(ai, bankName);
            return missing == null ? result : WithMissingBank(result, missing);
        }

        private static Result ForClipboardCore(
            AiSettings ai,
            string bankName,
            string projectName,
            string sourceLang,
            string targetLang,
            string documentKey,
            string fileName,
            Func<string> documentText)
        {
            try
            {
                if (ai?.IncludeSuperMemoryContext == false) return null;

                if (string.IsNullOrWhiteSpace(bankName)) bankName = UserDataPath.DefaultMemoryBankName;
                var bankDir = UserDataPath.GetMemoryBankDir(bankName);
                if (!UserDataPath.HasBankToRead(bankDir)) return null;
                var reader = new MemoryBankReader(bankDir);
                var which = reader.VaultExists
                    ? "bank '" + bankName + "'"
                    : "no project bank (" + MemoryBankReader.SharedBankName + " only)";

                // A run's block for this very document and bank state, already made.
                // One still being made is not waited for: that wait can be minutes.
                Task<Result> remembered = null;
                var key = CacheKey(bankDir, projectName, sourceLang, targetLang, documentKey);
                lock (_lastLock)
                {
                    if (_last != null && string.Equals(key, _lastKey, StringComparison.Ordinal)) remembered = _last;
                }
                if (remembered != null && remembered.Status == TaskStatus.RanToCompletion && remembered.Result != null)
                {
                    var earlier = remembered.Result;
                    return ClipboardCopy(earlier, earlier.Context == null
                        ? "SuperMemory (" + which + "): nothing from the bank is sent."
                        : "SuperMemory (" + which + "): " + Tokens(earlier.Context.EstimatedTokens)
                          + " in the request, as the last run sent it for this document.");
                }

                var full = reader.LoadContext(projectName, null, sourceLang, targetLang,
                    tokenBudget: 0, forTranslation: true);
                if (full == null) return null;
                var before = full.EstimatedTokens;

                Result result;
                string line;
                if (before <= BankExtract.Threshold)
                {
                    result = Build(full, null, sourceLang, targetLang, null, null, null, null, null);
                    line = result.Context == null
                        ? "SuperMemory (" + which + "): nothing from the bank is sent."
                        : "SuperMemory (" + which + "): " + Tokens(result.Context.EstimatedTokens) + " in the request, the whole bank.";
                }
                else
                {
                    var text = documentText?.Invoke() ?? "";
                    var label = (projectName ?? "this project") + ", " + (fileName ?? "this document")
                        + ", " + which + ", Clipboard Mode";
                    result = Build(full, text, sourceLang, targetLang,
                        null,   // no chooser: Clipboard Mode makes no AI call
                        null,
                        () => new MemoryBankReader(bankDir).LoadContext(projectName, null, sourceLang, targetLang,
                            tokenBudget: TokenBudget, forTranslation: true),
                        label,
                        // Its own file: the run's extract for this document stays as the run wrote it.
                        FileStem(fileName, documentKey) + " (Clipboard Mode)");
                    var path = result.Log.Select(l => l.Trim())
                        .FirstOrDefault(l => l.StartsWith("What was sent, and why: ", StringComparison.Ordinal));
                    line = result.Context == null
                        ? "SuperMemory (" + which + "): nothing from the bank is sent."
                        : "SuperMemory (" + which + "): " + Tokens(result.Context.EstimatedTokens) + " of the bank's "
                          + Tokens(before) + " in the request. Clipboard Mode makes no AI call, so the parts this "
                          + "document needs are not chosen: "
                          + (path != null ? "terminology is narrowed to the document and every article kept"
                                          : "every part kept")
                          + ", within a budget of " + Tokens(TokenBudget) + "."
                          + (path != null ? " " + path : "");
                }
                return ClipboardCopy(result, line);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteAlways("SuperMemory", "Could not prepare the bank for Clipboard Mode, so nothing from it is copied: " + ex.Message);
                return null;
            }
        }

        /// <summary>A new result with <paramref name="bank"/>'s block and context and one log line.</summary>
        private static Result ClipboardCopy(Result bank, string line)
        {
            var copy = new Result { Block = bank.Block, Context = bank.Context };
            copy.Log.Add(line);
            return copy;
        }

        /// <summary>
        /// <paramref name="bank"/> (null: no bank block) with the project instructions
        /// of <paramref name="projectFolder"/> read now and put in their place
        /// (<see cref="MemoryBankReader.FormatForPrompt(KbContext, ProjectInstructions.Loaded)"/>).
        /// A new result: the bank's is remembered for the document and shared by every
        /// caller, while the instructions are read again for each run, so an edit made
        /// outside while Studio is open reaches the next one.
        ///
        /// <para>Sent whether or not the memory bank is: the instructions belong to the
        /// project, not to the translator's bank. Never throws; reads a few small files,
        /// so call it off the UI thread where it can be.</para>
        /// </summary>
        internal static Result WithInstructions(Result bank, string projectFolder, string targetLang)
        {
            ProjectInstructions.Loaded loaded;
            try { loaded = ProjectInstructions.Load(projectFolder, targetLang); }
            catch (Exception ex)
            {
                DiagnosticLog.Log("SuperMemory", "Project instructions could not be read: " + ex.Message);
                return bank;
            }

            var line = ProjectInstructions.Describe(loaded);
            if (!loaded.HasContent && line == null) return bank;

            var result = new Result
            {
                Context = bank?.Context,
                Instructions = loaded.HasContent ? loaded : null,
                SelectionProblem = bank?.SelectionProblem,
                AskAgain = bank?.AskAgain ?? false,
            };
            if (bank != null) result.Log.AddRange(bank.Log);
            if (line != null) result.Log.Add(line);
            result.Block = loaded.HasContent
                ? MemoryBankReader.FormatForPrompt(result.Context, loaded)
                : bank?.Block;
            return result;
        }

        /// <summary>
        /// Drops <paramref name="t"/> as the remembered block when its question never
        /// reached a model, so the next caller - the preview, Alt+T, the next run -
        /// asks again rather than sending the whole bank until a bank file changes
        /// (it did, 2026-12-09: Ollama's server was down for one preview, and the
        /// document kept the whole bank). Callers already holding it keep it.
        /// </summary>
        internal static void ForgetIfAskAgain(Task<Result> t)
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result?.AskAgain != true) return;
            lock (_lastLock)
            {
                if (!ReferenceEquals(_last, t)) return;
                _last = null;
                _lastKey = null;
            }
        }

        /// <summary>
        /// Says, first in the log and in <see cref="Result.SelectionProblem"/>, that
        /// the model could not be asked and so every part of the bank goes in. The
        /// extract's own report says it too, but as one indented line among many,
        /// under a first line that reads as a successful selection.
        /// </summary>
        internal static void NoteSelectionProblem(Result result, Exception error)
        {
            if (result == null || error == null) return;
            var timedOut = error is TimeoutException;
            result.AskAgain = !timedOut;
            result.SelectionProblem = (timedOut
                    ? "The AI took too long to say which parts of the memory bank this document needs ("
                    : "The AI could not be asked which parts of the memory bank this document needs (")
                // The innermost message: "An error occurred while sending the request"
                // says nothing; the socket error under it says the server refused.
                + error.GetBaseException().Message.Trim().TrimEnd('.') + "), so all of them are sent, within a budget of " + Tokens(TokenBudget) + ". "
                + (timedOut
                    ? "This stays so for this document until a bank file changes."
                    : "It is asked again next time.");
            result.Log.Insert(0, "SuperMemory: " + result.SelectionProblem);
        }

        /// <summary>
        /// The bank a project's prompts read: the one recorded for it, else the
        /// one named after it (<see cref="UserDataPath.SanitizeBankName"/> of the
        /// project's name; exact match or nothing, and never <c>_shared</c>), else
        /// "" - none of its own, which every reader resolves to the default bank,
        /// with <c>_shared</c> on top. Never the bank of the project that was open
        /// before. The one rule, for the pane when the project changes and for
        /// Alt+T when there is no pane to have applied it.
        /// </summary>
        internal static string BankForProject(string recorded, string projectName, out bool matchedByName)
        {
            matchedByName = false;
            if (!string.IsNullOrEmpty(recorded)) return recorded;

            var slug = UserDataPath.SanitizeBankName(projectName);
            if (slug.Length > 0 && !UserDataPath.IsSharedBankName(slug)
                && UserDataPath.ListMemoryBanks().Any(b => string.Equals(b, slug, StringComparison.Ordinal)))
            {
                matchedByName = true;
                return slug;
            }
            return "";
        }

        /// <summary>
        /// Selects from <paramref name="full"/> for this document and formats the
        /// result. Never throws: the bank is optional, and a translation must not
        /// fail because of it.
        ///
        /// <para><paramref name="full"/> is loaded untrimmed (budget 0) and for
        /// translation, and is modified in place. <paramref name="reload"/> loads
        /// the bank again the old way - whole, within <see cref="TokenBudget"/> -
        /// for when selecting fails part-way and <paramref name="full"/> can no
        /// longer be trusted. <paramref name="documentText"/> may be null for a
        /// bank at or under the threshold, which is sent whole without it.</para>
        /// </summary>
        internal static Result Build(
            KbContext full,
            string documentText,
            string sourceLang,
            string targetLang,
            Func<ArticleSelectionRequest, IList<string>> chooseArticles,
            string chooserName,
            Func<KbContext> reload,
            string label,
            string fileStem)
        {
            var result = new Result();
            try
            {
                var extract = BankExtract.Build(full, documentText, sourceLang, targetLang, TokenBudget,
                    chooseArticles, earlierChoice: null, chooserName: chooserName);

                result.Context = extract.Context.HasContent ? extract.Context : null;
                result.Block = result.Context != null ? MemoryBankReader.FormatForPrompt(result.Context) : null;

                if (!extract.Selected)
                {
                    result.Log.Add(extract.Context.GetSummary() ?? ("SuperMemory: ~" + extract.Context.EstimatedTokens + " tokens"));
                    foreach (var line in extract.Report) result.Log.Add("  " + line);
                    return result;
                }

                var path = WriteFile(extract, label, fileStem, out var writeError);
                result.Log.Add("SuperMemory: sending " + Tokens(extract.TokensAfter) + " of the bank's "
                    + Tokens(extract.TokensBefore) + ", selected for this document.");
                foreach (var line in extract.Report) result.Log.Add("  " + line);
                result.Log.Add(path != null
                    ? "  What was sent, and why: " + path
                    : "  Could not write the extract file (" + writeError + ").");
                return result;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log("SuperMemory", "Selecting from the bank failed: " + ex);
                result.Log.Clear();
                try
                {
                    var whole = reload?.Invoke();
                    result.Context = whole != null && whole.HasContent ? whole : null;
                    result.Block = result.Context != null ? MemoryBankReader.FormatForPrompt(result.Context) : null;
                    result.Log.Add("SuperMemory: could not select from the bank (" + ex.Message + "); sending it "
                        + "as before, within the " + Tokens(TokenBudget) + " budget.");
                }
                catch (Exception ex2)
                {
                    DiagnosticLog.Log("SuperMemory", "Loading the bank whole failed too: " + ex2);
                    result.Block = null;
                    result.Context = null;
                    result.Log.Add("SuperMemory: could not read the bank (" + ex2.Message + "); nothing from it is sent.");
                }
                return result;
            }
        }

        /// <summary>
        /// The article choice: one request to the model the translation uses.
        /// A null answer or a throw makes <see cref="BankExtract.Build"/> keep every
        /// article and record why. It appears in Reports and the usage ledger under
        /// SuperMemory, like every other call that costs money.
        /// </summary>
        internal static IList<string> ChooseArticles(LlmClient client, ArticleSelectionRequest request, TimeSpan timeout)
        {
            using (var cancel = new CancellationTokenSource(timeout))
            {
                string reply;
                try
                {
                    reply = client.SendPromptAsync(
                            BankExtract.SelectionUserPrompt(request),
                            BankExtract.SelectionSystemPrompt,
                            cancellationToken: cancel.Token,
                            feature: PromptLogFeature.SuperMemory,
                            promptName: "Memory bank selection")
                        .ConfigureAwait(false).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("no answer within " + (int)timeout.TotalSeconds + " seconds");
                }
                return BankExtract.ParseSelection(reply, request.Candidates);
            }
        }

        /// <summary>
        /// A file name for one document's extract: its name, readable, and a short
        /// hash of its identity, so two documents called the same do not share one.
        /// </summary>
        internal static string FileStem(string documentName, string documentKey)
        {
            var name = documentName ?? "";
            if (name.EndsWith(".sdlxliff", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - ".sdlxliff".Length);
            var invalid = Path.GetInvalidFileNameChars();
            name = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (name.Length > 80) name = name.Substring(0, 80).TrimEnd(' ', '.');
            if (name.Length == 0) name = "document";

            string hash;
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(documentKey ?? ""));
                hash = string.Concat(bytes.Take(4).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
            return name + " - " + hash;
        }

        /// <summary>
        /// Writes the extract where the translator can read it. Returns the path,
        /// or null with <paramref name="error"/> set; never throws, since the file
        /// is for reading and the translation does not depend on it.
        /// </summary>
        internal static string WriteFile(BankExtractResult extract, string label, string fileStem, out string error)
        {
            error = null;
            try
            {
                var dir = ExtractsDir;
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, fileStem + ".md");
                File.WriteAllText(path, BankExtract.FormatFile(extract, label, DateTime.Now), new UTF8Encoding(false));

                var pruned = Prune(dir, KeepFiles, KeepFilesFor, path);
                if (pruned > 0) DiagnosticLog.Log("SuperMemory", "Removed " + pruned + " old bank extract file(s)");
                return path;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                DiagnosticLog.Log("SuperMemory", "Could not write the bank extract: " + ex);
                return null;
            }
        }

        /// <summary>
        /// Keeps the newest <paramref name="keep"/> extract files and removes any
        /// older than <paramref name="maxAge"/>, never <paramref name="justWritten"/>.
        /// Returns how many went. A file that cannot be removed is left for next
        /// time: this is housekeeping, and must never fail the write it follows.
        /// </summary>
        internal static int Prune(string folder, int keep, TimeSpan maxAge, string justWritten)
        {
            var removed = 0;
            try
            {
                var files = new DirectoryInfo(folder).GetFiles("*.md")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();
                var cutoff = DateTime.UtcNow - maxAge;

                for (var i = 0; i < files.Count; i++)
                {
                    var f = files[i];
                    if (string.Equals(f.FullName, justWritten, StringComparison.OrdinalIgnoreCase)) continue;
                    if (i < keep && f.LastWriteTimeUtc >= cutoff) continue;

                    try { f.Delete(); removed++; }
                    catch { /* locked or in use: next time */ }
                }
            }
            catch { /* a folder we cannot list is not worth failing over */ }
            return removed;
        }

        /// <summary>The <c>_shared</c> bank beside <paramref name="bankDir"/>, or null when the bank is <c>_shared</c> itself.</summary>
        private static string SharedDir(string bankDir)
        {
            try
            {
                var name = Path.GetFileName((bankDir ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(name, MemoryBankReader.SharedBankName, StringComparison.OrdinalIgnoreCase)) return null;
                var root = Path.GetDirectoryName(bankDir);
                return string.IsNullOrEmpty(root) ? null : Path.Combine(root, MemoryBankReader.SharedBankName);
            }
            catch { return null; }
        }

        private static string Tokens(int n) =>
            n.ToString("N0", CultureInfo.InvariantCulture) + " tokens";
    }
}
