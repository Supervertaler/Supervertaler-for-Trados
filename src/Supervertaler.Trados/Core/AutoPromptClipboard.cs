using System;
using Supervertaler.Core;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// AutoPrompt in Clipboard Mode: the request goes to the clipboard instead of
    /// the API, the translator pastes it into a chat window, copies the reply and
    /// clicks Paste from Clipboard. This class decides what a pasted reply is
    /// worth - the same checks Save as Prompt runs on an API reply - and words
    /// the messages. No state and no UI: the handler shows what it returns.
    ///
    /// A reply that fails any check is refused whole. Nothing is saved, and the
    /// request stays waiting so a corrected paste can follow.
    /// </summary>
    public static class AutoPromptClipboard
    {
        public enum Verdict
        {
            /// <summary>The clipboard holds no text.</summary>
            Empty,
            /// <summary>No ===PROMPT_START===: translations, chat commentary, the request itself.</summary>
            NotAPrompt,
            /// <summary>A start delimiter and no end: the reply was cut off, or only part of it was copied.</summary>
            Truncated,
            /// <summary>Complete delimiters, but the prompt failed PromptValidator (missing sections and so on).</summary>
            FailedChecks,
            /// <summary>Safe to save.</summary>
            Ok
        }

        public sealed class Result
        {
            public Verdict Verdict;
            /// <summary>The prompt body between the delimiters, when Verdict is Ok.</summary>
            public string Prompt;
            /// <summary>One line for the Batch Operations log. Null when Ok.</summary>
            public string LogLine;
            /// <summary>The dialog's headline and detail. Null for Empty and Ok.</summary>
            public string Headline;
            public string Detail;
        }

        public const string StartDelimiter = "===PROMPT_START===";

        /// <summary>
        /// Checks a pasted chat reply. <paramref name="domain"/> is the domain the
        /// copied request asked for, so the section check knows which sections to
        /// expect (it is what catches a reply cut inside its last section).
        /// </summary>
        public static Result Check(string clipboardText, string domain)
        {
            if (string.IsNullOrWhiteSpace(clipboardText))
                return new Result
                {
                    Verdict = Verdict.Empty,
                    LogLine = "Clipboard is empty – copy the chat’s reply first, then click “Paste prompt from Clipboard” again."
                };

            var hasStart = clipboardText.IndexOf(StartDelimiter, StringComparison.Ordinal) >= 0;
            var prompt = PromptGenerator.ParseGeneratedPrompt(clipboardText);

            if (!hasStart)
                return new Result
                {
                    Verdict = Verdict.NotAPrompt,
                    LogLine = "The clipboard does not hold an AutoPrompt reply – nothing has been saved.",
                    Headline = "The clipboard does not hold an AutoPrompt reply.",
                    Detail = "A reply to the AutoPrompt request starts with " + StartDelimiter +
                             ", and this text does not. It may be something else you copied, " +
                             "or the chat answered in its own words instead of writing the prompt.\r\n\r\n" +
                             "Nothing has been saved. Copy the chat’s whole reply and click " +
                             "“Paste prompt from Clipboard” again. If the chat did not write a prompt, " +
                             "paste the request into a new chat."
                };

            if (prompt == null)
                return new Result
                {
                    Verdict = Verdict.Truncated,
                    LogLine = "The pasted prompt is incomplete – nothing has been saved.",
                    Headline = "The pasted prompt is incomplete.",
                    Detail = "The reply begins a prompt but never finishes it – there is no closing " +
                             "delimiter. Either the chat stopped part-way, or only part of the reply " +
                             "was copied.\r\n\r\n" +
                             "Nothing has been saved. Copy the reply with the chat’s own Copy button " +
                             "rather than by selecting it, and paste again. If the reply itself stops " +
                             "part-way, run AutoPrompt again in a new chat; do not ask the chat to " +
                             "continue, because the two halves do not join up reliably."
                };

            var check = PromptValidator.Validate(prompt, PromptGenerator.SectionsFor(domain));
            if (!check.Ok)
                return new Result
                {
                    Verdict = Verdict.FailedChecks,
                    LogLine = "The pasted prompt did not pass its checks – nothing has been saved.",
                    Headline = "The pasted prompt did not pass its checks.",
                    Detail = check.Describe() + "\r\n\r\n" +
                             "Nothing has been saved. If you selected the reply by hand, copy it with " +
                             "the chat’s own Copy button instead, which keeps the headings. " +
                             "Otherwise run AutoPrompt again."
                };

            return new Result { Verdict = Verdict.Ok, Prompt = prompt };
        }

        /// <summary>The log line after the request has been copied.</summary>
        public static string CopiedLine(string metaPrompt)
        {
            var chars = metaPrompt?.Length ?? 0;
            var tokens = TokenEstimator.EstimateTokens(metaPrompt ?? "");
            long shownTokens = ((long)tokens + 500) / 1000 * 1000;
            return $"AutoPrompt request copied ({chars:N0} characters, about {shownTokens:N0} tokens). " +
                   "Paste it into your chat, copy the whole reply with the chat’s Copy button, " +
                   "then click “Paste prompt from Clipboard”.";
        }
    }
}
