using System;
using System.Collections.Generic;
using System.IO;
using Supervertaler.Core;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Which files the chat takes, and how (27 Nov 2026). Text documents are read
    /// by core's <see cref="ChatDocumentText"/>, which the memoQ chat uses too; a
    /// PDF goes as the file itself or, if the translator chooses, as its text
    /// (<see cref="ChatPdfText"/>); pictures are this chat's own.
    /// </summary>
    public static class ChatAttachmentFiles
    {
        /// <summary>The picture types the chat attaches.</summary>
        public static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"
        };

        /// <summary>
        /// The PDFs in one message, together: 20 MB, the most Gemini takes inline
        /// in one request (Claude's request limit is 32 MB, base64 included).
        /// </summary>
        public const long MaxPdfBytes = 20L * 1024 * 1024;

        public static bool IsImageFile(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);
        }

        public static bool IsPdf(string filePath) =>
            string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase);

        /// <summary>A document the chat takes: a PDF, or one core reads as text.</summary>
        public static bool IsDocumentFile(string filePath) => IsPdf(filePath) || ChatDocumentText.IsDocumentFile(filePath);
    }
}
