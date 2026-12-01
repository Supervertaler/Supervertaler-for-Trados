using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// PDFs in the chat (211). A PDF goes as the file itself by default, so the
    /// model sees its pages, layout, drawings and scans; a click on its chip
    /// offers "Send as text only" instead, which is cheaper. A model that cannot
    /// read PDFs (Grok, Mistral, DeepSeek, Ollama, a custom server) gets the text;
    /// a scanned PDF has none, and is then refused with the reason. The text is
    /// read by PdfPig when the PDF is attached, off the window's thread.
    /// </summary>
    public partial class AiAssistantControl
    {
        internal sealed class PdfChoice
        {
            /// <summary>The PDF's text, page by page; null when there is none or it could not be read.</summary>
            public string Text;
            public int Pages;
            /// <summary>What to tell the translator about the text (scanned pages, a password), or null.</summary>
            public string Remark;
            /// <summary>The translator chose "Send as text only".</summary>
            public bool AsText;
            public bool HasText => !string.IsNullOrEmpty(Text);
        }

        private readonly Dictionary<DocumentAttachment, PdfChoice> _pdfChoices = new Dictionary<DocumentAttachment, PdfChoice>();
        private readonly ToolTip _pdfTips = new ToolTip { AutoPopDelay = 20000 };

        /// <summary>PDFs being read; they count towards the five documents, and Send waits for them.</summary>
        private int _readingPdfs;

        private bool ModelReadsPdf => LlmClient.ProviderAcceptsPdf(_currentProvider);

        private bool SendsAsText(PdfChoice c) => c.HasText && (c.AsText || !ModelReadsPdf);

        private void AddPdfFromFile(string filePath)
        {
            if (_pendingDocuments.Count + _readingPdfs >= MaxDocuments) return;
            FileInfo fi;
            try { fi = new FileInfo(filePath); if (!fi.Exists) return; }
            catch (Exception) { return; }

            var waiting = _pendingDocuments.Where(d => d.Data != null).Sum(d => (long)d.Data.Length);
            if (fi.Length + waiting > ChatAttachmentFiles.MaxPdfBytes)
            {
                MessageBox.Show(FindForm(),
                    $"{fi.Name} was not attached: the PDFs in one message can be {ChatAttachmentFiles.MaxPdfBytes / (1024 * 1024)} MB together.",
                    "Attachment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _readingPdfs++;
            Task.Run(() => ReadPdf(filePath)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _readingPdfs--;
                        if (t.Status != TaskStatus.RanToCompletion || t.Result.Problem != null)
                        {
                            var why = t.Status == TaskStatus.RanToCompletion ? t.Result.Problem : t.Exception?.InnerException?.Message;
                            MessageBox.Show(FindForm(), $"Could not read file:\n{why}", "Attachment Error",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        _pdfChoices[t.Result.Document] = t.Result.Choice;
                        AddDocument(t.Result.Document);
                    }));
                }
                catch (InvalidOperationException) { /* the pane closed meanwhile */ }
            }, TaskScheduler.Default);
        }

        internal sealed class PdfRead
        {
            public DocumentAttachment Document;
            public PdfChoice Choice;
            public string Problem;
        }

        /// <summary>Off the window's thread: the bytes, and the text PdfPig finds.</summary>
        internal static PdfRead ReadPdf(string filePath)
        {
            try
            {
                var bytes = File.ReadAllBytes(filePath);
                if (!Supervertaler.Core.ChatDocumentText.LooksLikePdf(bytes))
                    return new PdfRead { Problem = Path.GetFileName(filePath) + " is not a PDF file." };
                var choice = ReadPdfText(bytes);
                var pages = choice.Pages > 0 ? choice.Pages : Supervertaler.Core.ChatDocumentText.CountPdfPages(bytes);
                return new PdfRead
                {
                    Document = new DocumentAttachment
                    {
                        FileName = Path.GetFileName(filePath), Data = bytes, MimeType = "application/pdf",
                        FileSize = bytes.Length, Pages = pages
                    },
                    Choice = choice
                };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new PdfRead { Problem = ex.Message };
            }
        }

        /// <summary>The text, or a PdfChoice without text when PdfPig is missing from the plugin folder.</summary>
        internal static PdfChoice ReadPdfText(byte[] bytes)
        {
            try { return ReadWithPdfPig(bytes); }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException || ex is BadImageFormatException)
            {
                return new PdfChoice { Remark = "The PDF text reader could not be loaded, so this PDF can only be sent as a PDF." };
            }
        }

        // Apart, so that a missing PdfPig fails here, where ReadPdfText catches it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static PdfChoice ReadWithPdfPig(byte[] bytes)
        {
            var r = Supervertaler.Core.ChatPdfText.Read(bytes);
            return new PdfChoice { Text = r.HasText ? r.Text : null, Pages = r.Pages, Remark = Supervertaler.Core.ChatPdfText.Remark(r) };
        }

        /// <summary>Why the waiting attachments cannot go to this model, or null.</summary>
        internal string UnsendablePdfProblem()
        {
            if (ModelReadsPdf) return null;
            foreach (var d in _pendingDocuments)
                if (_pdfChoices.TryGetValue(d, out var c) && !c.HasText)
                    return $"{d.FileName} cannot be sent: this model cannot read PDFs, and the PDF has no text to send instead " +
                           "(a scan, or protected). Choose Claude, OpenAI, Gemini or OpenRouter, or remove the PDF.";
            return null;
        }

        /// <summary>The waiting documents as they are sent: a PDF sent as text becomes its text.</summary>
        internal List<DocumentAttachment> PreparedDocuments()
        {
            var list = new List<DocumentAttachment>(_pendingDocuments.Count);
            foreach (var d in _pendingDocuments)
            {
                if (_pdfChoices.TryGetValue(d, out var c) && SendsAsText(c))
                    list.Add(new DocumentAttachment { FileName = d.FileName, ExtractedText = c.Text, FileSize = d.FileSize, Pages = d.Pages });
                else
                    list.Add(d);
            }
            return list;
        }

        /// <summary>What the chip says and offers: a badge, the tooltip with both costs, the menu on a click.</summary>
        private void DecoratePdfChip(Panel chip, Label icon, DocumentAttachment doc)
        {
            if (!_pdfChoices.ContainsKey(doc)) return;
            var badge = new Label
            {
                Name = "pdfBadge",
                AutoSize = false,
                // Inside the picture, scaled with it (ChipPicture), so nothing is cut off at 125% (211).
                Size = new Size(ChipPicture - 2, UiScale.Pixels(13)),
                Location = new Point(1, ChipPicture - UiScale.Pixels(13) - 1),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", UiScale.FontSize(6.5f), FontStyle.Bold),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
            };
            chip.Controls.Add(badge);
            badge.BringToFront();
            EventHandler open = (s, e) => ShowPdfMenu(doc, icon);
            icon.Click += open;
            badge.Click += open;
            UpdatePdfChip(chip, icon, badge, doc);
        }

        private void UpdatePdfChip(Panel chip, Label icon, Label badge, DocumentAttachment doc)
        {
            if (!_pdfChoices.TryGetValue(doc, out var c)) return;
            var cannot = !c.HasText && !ModelReadsPdf;
            // The ▾ says the badge opens a menu: in Studio 2022 nobody found it (211).
            badge.Text = cannot ? "CAN'T SEND" : SendsAsText(c) ? "TEXT ▾" : "PDF ▾";
            badge.BackColor = cannot ? Color.Firebrick : SendsAsText(c) ? Color.FromArgb(90, 120, 90) : Color.FromArgb(80, 120, 180);
            var tip = PdfTip(doc, c);
            _pdfTips.SetToolTip(icon, tip);
            _pdfTips.SetToolTip(badge, tip);
        }

        internal string PdfTip(DocumentAttachment d, PdfChoice c)
        {
            var lines = new List<string>
            {
                // First, so it is read: the choice was not found in Studio 2022 (211).
                "Click to choose: send as PDF or as text only.",
                d.FileName + " (" + (d.Pages > 0 ? d.Pages + (d.Pages == 1 ? " page, " : " pages, ") : "") +
                Supervertaler.Core.ChatDocumentText.FormatFileSize(d.FileSize) + ")",
                ModelReadsPdf
                    ? "As PDF: " + ChatAttachmentCost.Describe(_currentProvider, _currentModel, ChatAttachmentCost.PdfTokens(_currentProvider, _currentModel, d.Pages, d.FileSize))
                    : "As PDF: this model cannot read PDFs",
            };
            if (c.HasText) lines.Add("As text only: " + ChatAttachmentCost.Describe(_currentProvider, _currentModel, ChatAttachmentCost.TextTokens(c.Text)));
            if (c.Remark != null) lines.Add(c.Remark);
            return string.Join("\n", lines);
        }

        private void ShowPdfMenu(DocumentAttachment doc, Control anchor)
        {
            if (!_pdfChoices.TryGetValue(doc, out var c)) return;
            var menu = new ContextMenuStrip();
            var asPdf = new ToolStripMenuItem("Send as PDF  (pages, layout, drawings and scans)")
            {
                Checked = !SendsAsText(c),
                Enabled = ModelReadsPdf,
                ToolTipText = ModelReadsPdf ? null : "This model cannot read PDFs",
            };
            var asText = new ToolStripMenuItem("Send as text only  (cheaper; the text alone)")
            {
                Checked = SendsAsText(c),
                Enabled = c.HasText,
                ToolTipText = c.HasText ? null : c.Remark,
            };
            asPdf.Click += (s, e) => SetPdfMode(c, false);
            asText.Click += (s, e) => SetPdfMode(c, true);
            menu.Items.Add(asPdf);
            menu.Items.Add(asText);
            if (c.Remark != null) menu.Items.Add(new ToolStripMenuItem(c.Remark) { Enabled = false });
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        internal void SetPdfMode(PdfChoice c, bool asText)
        {
            c.AsText = asText;
            RefreshPdfChips();
        }

        /// <summary>After a change of model or choice: each PDF chip says how it will go now.</summary>
        internal void RefreshPdfChips()
        {
            if (_pdfChoices.Count == 0 || _attachmentStrip == null) return;
            foreach (Control chip in _attachmentStrip.Controls)
            {
                if (!(chip is Panel panel) || !(chip.Tag is DocumentAttachment doc) || !_pdfChoices.ContainsKey(doc)) continue;
                var badge = panel.Controls.OfType<Label>().FirstOrDefault(l => l.Name == "pdfBadge");
                var icon = panel.Controls.OfType<Label>().FirstOrDefault(l => l.Name != "pdfBadge");
                if (badge != null && icon != null) UpdatePdfChip(panel, icon, badge, doc);
            }
        }
    }
}
