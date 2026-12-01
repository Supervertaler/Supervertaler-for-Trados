using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Supervertaler.Core;
using Supervertaler.Core.Models;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Attached documents as the model reads them (27 Nov 2026).
    ///
    /// <para><b>Until 211</b> a document's text was written into the question
    /// itself when it was asked ("[Attached file: x]" and the text, then the
    /// question), and saved that way. So it went with every later turn while
    /// the question was in the window, and could not be taken out. Now the
    /// question keeps the translator's own text; the documents are put in front
    /// of it here, at send time. That lets a document leave the chat after its
    /// question and the next two (<see cref="ChatAttachmentCost"/>), and lets a
    /// PDF go as the file itself, which the providers read page by page.</para>
    ///
    /// <para>Questions saved before 211 still hold their documents' text in the
    /// question; they are recognised by that and sent as they always were.</para>
    /// </summary>
    public static class ChatAttachments
    {
        private const string Header = "[Attached file: ";

        /// <summary>A question saved before 211: its documents' text is already in it.</summary>
        public static bool HasTextInside(ChatMessage m) =>
            m != null && m.HasDocuments && (m.Content ?? "").StartsWith(Header, StringComparison.Ordinal);

        /// <summary>
        /// The window as it is sent: each question's documents in front of it
        /// (after its "[Asked while …]" line), a PDF as the file when the model
        /// reads PDFs, and a note where a document is no longer sent or cannot be.
        /// Copies; the history is not changed.
        /// </summary>
        public static List<ChatMessage> ForModel(List<ChatMessage> window, bool acceptsPdf)
        {
            if (window == null) return new List<ChatMessage>();
            var retired = ChatAttachmentCost.RetireOldDocuments(window);
            var result = new List<ChatMessage>(window.Count);
            for (var i = 0; i < window.Count; i++)
            {
                var original = window[i];
                // Before 211: the text is in the question, so it goes as it always went.
                if (HasTextInside(original)) { result.Add(original); continue; }
                var m = retired[i];
                if (m == null || m.Role != ChatRole.User || !m.HasDocuments) { result.Add(m); continue; }

                var text = new StringBuilder();
                var notes = new List<string>();
                var files = new List<DocumentAttachment>();
                foreach (var d in m.Documents)
                {
                    // A PDF sent as the file has a MIME type (and its bytes while it
                    // is in memory); everything else goes as its text.
                    if (d.MimeType == null)
                    {
                        text.Append(Header).Append(d.FileName).Append("]\n").Append(d.ExtractedText ?? "").Append("\n\n");
                        continue;
                    }
                    if (d.Data == null) { notes.Add(d.FileName + " is no longer available; ask the user to attach it again if you need it"); continue; }
                    if (!acceptsPdf) { notes.Add(d.FileName + " was left out: this model cannot read PDFs"); continue; }
                    files.Add(d);
                }
                if (notes.Count > 0) text.Insert(0, "[" + string.Join(". ", notes) + ".]\n");

                result.Add(new ChatMessage
                {
                    Role = m.Role,
                    Content = InsertAfterTag(m.Content ?? "", text.ToString()),
                    DisplayContent = m.DisplayContent,
                    AskedWhile = m.AskedWhile,
                    Images = m.Images,
                    Documents = files.Count > 0 ? files : null,
                    Timestamp = m.Timestamp,
                });
            }
            return result;
        }

        /// <summary>After a leading "[Asked while … was active]" line, or at the start.</summary>
        private static string InsertAfterTag(string content, string insert)
        {
            if (insert.Length == 0) return content;
            if (content.StartsWith("[Asked while ", StringComparison.Ordinal))
            {
                var nl = content.IndexOf('\n');
                if (nl >= 0) return content.Substring(0, nl + 1) + insert + content.Substring(nl + 1);
            }
            return insert + content;
        }

        /// <summary>
        /// Estimated tokens for the documents of one question as they will go: a
        /// PDF file by its pages, text by its length. For the cost warning.
        /// </summary>
        public static int EstimatedTokens(ChatMessage m, string provider, string model, bool acceptsPdf)
        {
            if (m == null || !m.HasDocuments || HasTextInside(m)) return 0;
            var tokens = 0;
            foreach (var d in m.Documents)
            {
                if (d.MimeType == null) tokens += ChatAttachmentCost.TextTokens(d.ExtractedText);
                else if (d.Data != null && acceptsPdf) tokens += ChatAttachmentCost.PdfTokens(provider, model, d.Pages, d.FileSize);
            }
            return tokens;
        }

        /// <summary>
        /// Lets go of the bytes of PDFs that are no longer sent (on questions older
        /// than the last <see cref="ChatAttachmentCost.QuestionsPerDocument"/>), so a
        /// long session does not keep every PDF it ever saw in memory.
        /// </summary>
        public static void ForgetRetiredPdfBytes(List<ChatMessage> history)
        {
            if (history == null) return;
            var questions = 0;
            for (var i = history.Count - 1; i >= 0; i--)
            {
                var m = history[i];
                if (m == null || m.Role != ChatRole.User) continue;
                questions++;
                if (questions <= ChatAttachmentCost.QuestionsPerDocument || !m.HasDocuments) continue;
                foreach (var d in m.Documents) d.Data = null;
            }
        }

        /// <summary>
        /// The history as it is saved: PDFs without their bytes (up to 20 MB each,
        /// and the file is rewritten after every message). A PDF from an earlier
        /// session is then "no longer available" and the model is told so.
        /// </summary>
        public static List<ChatMessage> ForSaving(List<ChatMessage> history)
        {
            if (history == null) return null;
            if (!history.Any(m => m != null && m.HasDocuments && m.Documents.Any(d => d.Data != null))) return history;
            return history.Select(m =>
            {
                if (m == null || !m.HasDocuments || !m.Documents.Any(d => d.Data != null)) return m;
                return new ChatMessage
                {
                    Role = m.Role,
                    Content = m.Content,
                    DisplayContent = m.DisplayContent,
                    AskedWhile = m.AskedWhile,
                    Images = m.Images,
                    Documents = m.Documents.Select(d => d.Data == null ? d : new DocumentAttachment
                    {
                        FileName = d.FileName, ExtractedText = d.ExtractedText, FileSize = d.FileSize,
                        MimeType = d.MimeType, Pages = d.Pages,
                    }).ToList(),
                    Timestamp = m.Timestamp,
                };
            }).ToList();
        }
    }
}
