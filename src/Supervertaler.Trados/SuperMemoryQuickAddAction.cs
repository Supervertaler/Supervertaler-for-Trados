using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi;
using Sdl.Desktop.IntegrationApi.Extensions;
using Sdl.TranslationStudioAutomation.IntegrationApi;
using Sdl.TranslationStudioAutomation.IntegrationApi.Presentation.DefaultLocations;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Editor context menu action: "Add to SuperMemory".
    /// Captures the selected text and a correction, writes a .md article to the
    /// SuperMemory vault, and optionally appends a row to the active translation
    /// prompt's terminology table so the next Ctrl+T picks it up immediately.
    /// </summary>
    [Action("Supervertaler_SuperMemoryQuickAdd", typeof(EditorController),
        Name = "Add to SuperMemory",
        Description = "Quick-add a term or correction pattern to your SuperMemory knowledge base")]
    // Right-click menu group 7, "SuperMemory": see docs/design/context-menu-order.md
    [ActionLayout(
        typeof(TranslationStudioDefaultContextMenus.EditorDocumentContextMenuLocation), 7,
        DisplayType.Default, "", true)]
    [Shortcut(Keys.Control | Keys.Alt | Keys.M)]
    public class SuperMemoryQuickAddAction : AbstractAction
    {
        protected override void Execute()
        {
            if (!LicenseManager.Instance.HasAssistantAccess)
            {
                LicenseManager.ShowUpgradeMessage();
                return;
            }

            // ── Gather context from editor ───────────────────────────
            var editorController = Core.StudioEditor.Controller;
            var doc = editorController?.ActiveDocument;

            var sourceTerm = "";
            var targetTerm = "";
            var targetLang = "";
            var sourceLang = "";

            if (doc != null)
            {
                // Try to get selection first; fall back to full segment text
                try
                {
                    var sel = doc.Selection;
                    if (sel != null)
                    {
                        var selSource = sel.Source?.ToString()?.Trim();
                        var selTarget = sel.Target?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(selSource))
                            sourceTerm = selSource;
                        if (!string.IsNullOrEmpty(selTarget))
                            targetTerm = selTarget;
                    }
                }
                catch { /* selection API can throw in some states */ }

                // If no selection, try word at cursor from source
                if (string.IsNullOrEmpty(sourceTerm))
                {
                    sourceTerm = doc.ActiveSegmentPair?.Source != null
                        ? SegmentTagHandler.GetFinalText(doc.ActiveSegmentPair.Source) : "";
                }

                // Get source and target language display names for dialog labels
                try
                {
                    var langPair = doc.ActiveFile?.Language;
                    if (langPair != null)
                        targetLang = LanguageUtils.ShortenLanguageName(langPair.DisplayName);
                }
                catch { }

                try
                {
                    var srcFile = doc.ActiveFile?.SourceFile;
                    if (srcFile?.Language != null)
                        sourceLang = LanguageUtils.ShortenLanguageName(srcFile.Language.DisplayName);
                }
                catch { }
            }

            // ── Resolve active prompt name for display ─────────────────
            string activePromptName = null;
            string promptNotWritable = null;
            try
            {
                var promptPath = ResolveActivePromptPath();
                if (!string.IsNullOrEmpty(promptPath))
                {
                    // Extract display name from filename (strip extension and path)
                    activePromptName = Path.GetFileNameWithoutExtension(promptPath);
                    promptNotWritable = ShippedPromptNote(promptPath);
                }
            }
            catch { }

            // ── Show dialog ──────────────────────────────────────────
            // Read the active bank from the shared settings instance rather
            // than a private Load(): the bank can be switched from the Assistant
            // toolbar, and this action must target whatever it says now.
            // With no project bank chosen, the question the other writers ask
            // comes first: make the project's bank, pick one, or cancel. Until
            // 211 the dialog opened with an empty bank box and no way to make
            // the project's bank. Its own guard (no OK without a bank) stays.
            var activeBank = AiAssistantViewPart.ChooseBankForWrite(Form.ActiveForm,
                "The term or note", ReportNoBank);
            if (activeBank == null) return;

            string projectName = null;
            try { projectName = TermLensEditorViewPart.GetCurrentProjectName(); } catch { }

            using (var dlg = new SuperMemoryQuickAddDialog(sourceTerm, targetTerm, activePromptName,
                targetLang, sourceLang, activeBank, promptNotWritable, projectName))
            {
                if (dlg.ShowDialog() != DialogResult.OK)
                    return;

                // In structured mode both fields are required; in raw-note
                // mode we're more lenient (at least one field + notes is OK).
                if (!dlg.SaveAsRawNote &&
                    (string.IsNullOrEmpty(dlg.Term) || string.IsNullOrEmpty(dlg.Correction)))
                {
                    MessageBox.Show(
                        "Fill in both the source term and the target term: a row in terminology.md needs both.\n\n" +
                        "To save a free-form note instead, tick \"Save as background reference instead\".",
                        "Supervertaler \u2013 SuperMemory",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (dlg.SaveAsRawNote &&
                    string.IsNullOrEmpty(dlg.Term) && string.IsNullOrEmpty(dlg.Correction) &&
                    string.IsNullOrEmpty(dlg.Notes))
                {
                    MessageBox.Show(
                        "Please enter at least something \u2013 a term, a translation, or a note.",
                        "Supervertaler \u2013 SuperMemory",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // ── 1. Write .md to the active memory bank ───────────
                // Was: resolved silently from the active bank and named only in
                // the confirmation, i.e. after the write. The dialog now shows and
                // chooses the destination, so this just honours it.
                // The dialog does not close with OK without a bank, so this is
                // a guard: never a fallback name.
                var bankName = dlg.SelectedBank;
                if (string.IsNullOrWhiteSpace(bankName))
                    return;
                var vaultPath = UserDataPath.GetMemoryBankDir(bankName);

                // An approved bank takes the row in this project's own file
                // (projects/<project>.md), never in its terminology.md. The dialog
                // does not close with OK on an approved bank it cannot write to,
                // and BankFileStore refuses such a write as well.
                var projectFile = dlg.ProjectFile;
                var file = projectFile ?? MemoryBankReader.TerminologyFile;

                bool mdWritten;
                BankFileResult row = null;
                if (dlg.SaveAsRawNote && dlg.SelectedBankIsApproved)
                {
                    mdWritten = false;   // a note never goes into an approved bank
                }
                else if (dlg.SaveAsRawNote)
                {
                    mdWritten = WriteRawNote(vaultPath, dlg.Term, dlg.Correction, dlg.Notes);
                }
                else
                {
                    // Through the same code as the MCP tool append_terminology_row,
                    // so a row added here and one added by an AI land in the same
                    // table, keep the file's line endings, and refuse a term that
                    // already has a row. _shared is allowed: the person picked it.
                    row = BankFileStore.ForUser().AppendTerminologyRow(
                        bankName, file, dlg.Term, dlg.Correction, projectFile != null ? "project" : "client",
                        dlg.Notes, allowShared: true);
                    mdWritten = row.Ok;
                }

                // ── 2. Append to active prompt (if requested) ────────
                string promptError = null;
                if (dlg.AppendToPrompt && !dlg.SaveAsRawNote)
                {
                    // Only append to the prompt for structured articles – raw
                    // notes need AI processing first, so appending unprocessed
                    // content to the prompt would be premature.
                    promptError = AppendToPromptFile(ResolveActivePromptPath(), dlg.Term, dlg.Correction, dlg.Notes);
                }

                // ── 3. Feedback ──────────────────────────────────────
                var msg = new StringBuilder();
                if (mdWritten)
                {
                    var isShared = string.Equals(bankName, MemoryBankReader.SharedBankName,
                        StringComparison.OrdinalIgnoreCase);
                    if (dlg.SaveAsRawNote)
                        msg.AppendLine($"\u2713  Saved note to reference/ in memory bank \"{bankName}\".");
                    else
                        msg.AppendLine($"\u2713  Added a row to {file} in memory bank \"{bankName}\""
                            + (string.IsNullOrEmpty(row?.Section) ? "." : $", under \"{row.Section}\"."));
                    if (projectFile != null)
                        msg.AppendLine("   The bank is approved, so the row went into this project's own file. "
                            + "It is sent with this project's jobs only, and wins over the bank.");
                    if (isShared)
                        msg.AppendLine("   This bank is loaded alongside every other one, so it applies to all your jobs.");
                }
                else if (row != null && row.Row != null)
                {
                    // A refusal by design, not a failure: the term already has a
                    // row. Show that row on its own and say where to change it.
                    msg.AppendLine($"\u26A0  Not added: \"{dlg.Term}\" already has a row in {file} "
                        + $"in memory bank \"{bankName}\""
                        + (string.IsNullOrEmpty(row.Section) ? ":" : $", under \"{row.Section}\":"));
                    msg.AppendLine();
                    msg.AppendLine("      " + row.Row);
                    msg.AppendLine();
                    msg.AppendLine("One row per decision. To change it, edit that row: Settings \u2192 Library \u2192 "
                        + $"SuperMemory \u2192 {bankName} \u2192 {file} \u2192 Edit.");
                }
                else
                {
                    msg.AppendLine($"\u26A0  Could not write to memory bank \"{bankName}\".");
                    if (!string.IsNullOrEmpty(row?.Error))
                    {
                        msg.AppendLine();
                        msg.AppendLine(row.Error);
                    }
                }

                if (dlg.AppendToPrompt && !dlg.SaveAsRawNote)
                {
                    if (promptError == null)
                        msg.AppendLine("\u2713  Appended to active translation prompt.");
                    else
                        msg.AppendLine("\u26A0  Not added to the active prompt: " + promptError);
                }

                if (dlg.SaveAsRawNote && mdWritten)
                {
                    msg.AppendLine();
                    msg.AppendLine("Saved as reference material. Nothing reads it automatically - fold anything worth keeping into brief.md, terminology.md or style.md yourself.");
                }

                msg.AppendLine();
                if (!string.IsNullOrEmpty(dlg.Term) && !string.IsNullOrEmpty(dlg.Correction))
                    msg.AppendLine($"\"{dlg.Term}\" \u2192 \"{dlg.Correction}\"");
                else if (!string.IsNullOrEmpty(dlg.Term))
                    msg.AppendLine($"Term: \"{dlg.Term}\"");
                else if (!string.IsNullOrEmpty(dlg.Correction))
                    msg.AppendLine($"Term: \"{dlg.Correction}\"");

                MessageBox.Show(
                    msg.ToString().TrimEnd(),
                    "Supervertaler \u2013 SuperMemory",
                    MessageBoxButtons.OK,
                    mdWritten ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  No bank: a failed bank creation is shown; a cancel is silent
        // ═══════════════════════════════════════════════════════════════

        internal static void ReportNoBank(string message, bool isError)
        {
            if (!isError) return;
            MessageBox.Show(message, "Supervertaler – SuperMemory",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ═══════════════════════════════════════════════════════════════
        //  Write a background note to the bank's reference/ folder
        // ══════════════════════════════════════════════════════════════

        /// <summary>
        /// Creates a plain Markdown note in the bank's reference/ folder.
        ///
        /// <para>The unstructured alternative to a terminology row
        /// (<see cref="BankFileStore.AppendTerminologyRow"/>).
        /// Nothing reads reference/ into a prompt - it is the audit trail, so a
        /// derived claim can be checked against what it came from. This doc used
        /// to say 00_INBOX and promise that Process Inbox would compile the note;
        /// the folder was renamed by the bank redesign and Process Inbox is not
        /// implemented in this plugin, so both halves were wrong.</para>
        /// </summary>
        private static bool WriteRawNote(string vaultPath, string term, string correction, string notes)
        {
            try
            {
                var inboxDir = Path.Combine(vaultPath, MemoryBankReader.ReferenceFolder);
                Directory.CreateDirectory(inboxDir);

                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var label = !string.IsNullOrEmpty(term) ? SanitiseFileName(term) : "quick-note";
                var fileName = $"quick-add-{label}-{stamp}.md";
                var filePath = Path.Combine(inboxDir, fileName);

                var sb = new StringBuilder();
                sb.AppendLine("# Quick Add note");
                sb.AppendLine();
                sb.AppendLine($"*Added via Quick Add on {DateTime.Now:yyyy-MM-dd HH:mm}*");
                sb.AppendLine();

                if (!string.IsNullOrEmpty(term))
                {
                    sb.AppendLine($"**Source term:** {term}");
                    sb.AppendLine();
                }
                if (!string.IsNullOrEmpty(correction))
                {
                    sb.AppendLine($"**Target term / translation:** {correction}");
                    sb.AppendLine();
                }
                if (!string.IsNullOrEmpty(notes))
                {
                    sb.AppendLine("**Notes:**");
                    sb.AppendLine(notes);
                    sb.AppendLine();
                }

                sb.AppendLine("---");
                sb.AppendLine("*Captured via Quick Add (Ctrl+Alt+M). Nothing reads this folder into a prompt -");
                sb.AppendLine("it is reference material. To make it count, fold it into brief.md, terminology.md");
                sb.AppendLine("or style.md in this bank.*");

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  Append a row to the active translation prompt
        // ══════════════════════════════════════════════════════════════

        /// <summary>
        /// Finds the "TERMINOLOGY" table in the active Batch Translate prompt
        /// and appends a new row. The prompt is a plain .md file that Trados
        /// reads fresh from disk on every Ctrl+T, so the change takes effect
        /// immediately.
        /// </summary>
        /// <returns>Null when the row was added, otherwise why not.</returns>
        internal static string AppendToPromptFile(string fullPath, string term, string correction, string notes)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                    return "no prompt is selected for this project.";

                // Refused here too, not only greyed out in the dialog: a prompt
                // that ships with Supervertaler is rewritten on update, which
                // would lose the row or be blocked by it.
                var shipped = ShippedPromptNote(fullPath);
                if (shipped != null)
                    return shipped;

                var content = File.ReadAllText(fullPath, Encoding.UTF8);

                // Find the terminology table – look for a line like
                //   "| Source term | Correct target | Notes |"
                // or the section header "TERMINOLOGY" followed by a table.
                // We'll insert after the last table row before the next blank line or section.

                // Strategy: find the TERMINOLOGY section, then find the last "|...|" row
                var termSectionIdx = content.IndexOf("TERMINOLOGY", StringComparison.OrdinalIgnoreCase);
                if (termSectionIdx < 0)
                    return "the prompt has no TERMINOLOGY section.";

                // Find lines from that section onward
                var afterSection = content.Substring(termSectionIdx);
                var lines = afterSection.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

                // Walk forward to find the table, then find the last row
                int lastTableRowOffset = -1;
                int lastTableRowLength = 0;
                bool inTable = false;
                int charOffset = termSectionIdx;

                foreach (var line in lines)
                {
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("|"))
                    {
                        inTable = true;
                        lastTableRowOffset = charOffset;
                        lastTableRowLength = line.Length;
                    }
                    else if (inTable && string.IsNullOrWhiteSpace(trimmed))
                    {
                        // End of table – stop here
                        break;
                    }
                    else if (inTable)
                    {
                        // Non-table, non-blank line after table – stop
                        break;
                    }

                    // Advance past this line + its line ending
                    charOffset += line.Length;
                    // Account for the line ending that was consumed by Split
                    var remaining = content.Substring(charOffset);
                    if (remaining.StartsWith("\r\n"))
                        charOffset += 2;
                    else if (remaining.StartsWith("\n"))
                        charOffset += 1;
                }

                if (lastTableRowOffset < 0)
                    return "the prompt's TERMINOLOGY section has no table.";

                // Build the new row
                var notesCell = string.IsNullOrEmpty(notes) ? "" : notes;
                var newRow = $"| {term} | {correction} | {notesCell} |";

                // Insert after the last table row
                var insertAt = lastTableRowOffset + lastTableRowLength;
                // Determine the line ending used
                var lineEnding = "\n";
                if (insertAt < content.Length && content.Substring(insertAt).StartsWith("\r\n"))
                    lineEnding = "\r\n";

                var updated = content.Substring(0, insertAt) + lineEnding + newRow + content.Substring(insertAt);
                File.WriteAllText(fullPath, updated, new UTF8Encoding(false));
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// Why a prompt may not be appended to, or null when it may: one that
        /// ships with Supervertaler (frontmatter <c>default: true</c>, or the
        /// older <c>built_in: true</c> - core's PromptLibrary test, read from the
        /// frontmatter only). Those are replaced on update. Checked on the file,
        /// so it holds however the prompt was chosen: none chosen, the global
        /// setting or a project naming it (211).
        /// </summary>
        internal static string ShippedPromptNote(string fullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;
                bool shipped = false;
                using (var reader = new StreamReader(fullPath, Encoding.UTF8))
                {
                    var first = reader.ReadLine();
                    if (first == null || first.Trim() != "---") return null;
                    // A frontmatter block is a few lines; stop well before a
                    // whole prompt is read if the closing marker is missing.
                    for (int i = 0; i < 200; i++)
                    {
                        var line = reader.ReadLine();
                        if (line == null || line.Trim() == "---") break;
                        var t = line.Trim();
                        if (t == "default: true" || t == "built_in: true") { shipped = true; break; }
                    }
                }
                if (!shipped) return null;
                var name = Path.GetFileNameWithoutExtension(fullPath);
                return "The " + name + " ships with Supervertaler and is replaced on update; "
                    + "choose your own prompt to add terms to it.";
            }
            catch { return null; }
        }

        // ══════════════════════════════════════════════════════════════
        //  Helpers
        // ══════════════════════════════════════════════════════════════

        /// <summary>Remove characters that are invalid in Windows file names.</summary>
        private static string SanitiseFileName(string input)
        {
            if (string.IsNullOrEmpty(input)) return "term";
            var invalid = new Regex("[" + Regex.Escape(new string(Path.GetInvalidFileNameChars())) + "]");
            var safe = invalid.Replace(input, "").Trim();
            // Limit length
            if (safe.Length > 60) safe = safe.Substring(0, 60).Trim();
            return string.IsNullOrEmpty(safe) ? "term" : safe;
        }

        /// <summary>
        /// Resolves the full path to the active translation prompt for the current project.
        /// Checks per-project settings first, then falls back to global SelectedPromptPath.
        /// Returns null if no prompt is configured.
        /// </summary>
        private static string ResolveActivePromptPath()
        {
            try
            {
                string relativePath = null;

                // 1. Check per-project override
                var projectPath = TermLensEditorViewPart.GetCurrentProjectPath();
                if (!string.IsNullOrEmpty(projectPath))
                {
                    var ps = ProjectSettings.Load(projectPath);
                    if (ps != null && !string.IsNullOrEmpty(ps.ActivePromptPath))
                        relativePath = ps.ActivePromptPath;
                }

                // 2. Fall back to global setting
                if (string.IsNullOrEmpty(relativePath))
                {
                    var settings = SettingsService.Current;
                    relativePath = settings?.AiSettings?.SelectedPromptPath;
                }

                // Only a prompt the translator CHOSE is written to. Not the shipped
                // Default Translation Prompt a run falls back to when none is chosen
                // (Core/BatchPromptChoice): the plugin refreshes that file on update,
                // and a term added there would be lost or would block the refresh.
                if (string.IsNullOrEmpty(relativePath) || relativePath == BatchPromptChoice.BuiltInOnly)
                    return null;

                var fullPath = Path.Combine(UserDataPath.PromptLibraryDir, relativePath);
                return File.Exists(fullPath) ? fullPath : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
