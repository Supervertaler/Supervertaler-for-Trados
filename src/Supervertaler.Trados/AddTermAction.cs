using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi;
using Sdl.Desktop.IntegrationApi.Extensions;
using Sdl.TranslationStudioAutomation.IntegrationApi;
using Sdl.TranslationStudioAutomation.IntegrationApi.Presentation.DefaultLocations;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Models;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Editor context menu action: "Add Term to TermLens".
    /// Appears in the right-click context menu and responds to Ctrl+Alt+T.
    /// Extracts selected source/target text, opens the Term Entry Editor, and inserts the term.
    /// </summary>
    [Action("TermLens_AddTerm", typeof(EditorController),
        Name = "Add term to TermLens (dialog)",
        Description = "Add the selected source/target text as a new term via dialog")]
    // Right-click menu group 8, "Terms": see docs/design/context-menu-order.md
    [ActionLayout(
        typeof(TranslationStudioDefaultContextMenus.EditorDocumentContextMenuLocation), 8,
        DisplayType.Default, "", true)]
    [Shortcut(Keys.Control | Keys.Alt | Keys.T)]
    public class AddTermAction : AbstractAction
    {
        protected override void Execute()
        {
            if (!LicenseManager.Instance.HasTier1Access)
            {
                LicenseManager.ShowLicenseRequiredMessage();
                return;
            }

            try
            {
                var editorController = Core.StudioEditor.Controller;
                var doc = editorController?.ActiveDocument;
                if (doc == null)
                {
                    MessageBox.Show("No document is open.",
                        "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var settings = SettingsService.Current;

                // Validate at least one write termbase is configured
                if (settings.WriteTermbaseIds == null || settings.WriteTermbaseIds.Count == 0)
                {
                    MessageBox.Show(
                        "No write termbase is configured.\n\n" +
                        "Open TermLens settings (gear icon) and check the \u201cWrite\u201d column " +
                        "for the termbases where new terms should be added.",
                        "TermLens \u2013 Add Term",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Validate termbase path
                if (string.IsNullOrEmpty(settings.TermbasePath) || !File.Exists(settings.TermbasePath))
                {
                    MessageBox.Show(
                        "Database file not found. Please check the TermLens settings.",
                        "TermLens \u2013 Add Term",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Get text from source and target segments (use GetFinalText to strip tracked changes)
                string fullSource = doc.ActiveSegmentPair?.Source != null
                    ? SegmentTagHandler.GetFinalText(doc.ActiveSegmentPair.Source) : "";
                string fullTarget = doc.ActiveSegmentPair?.Target != null
                    ? SegmentTagHandler.GetFinalText(doc.ActiveSegmentPair.Target) : "";
                string sourceText = fullSource;
                string targetText = fullTarget;
                string srcSelRaw = null, tgtSelRaw = null;

                try
                {
                    // If there is an active selection, expand it to full word boundaries
                    var selection = doc.Selection;
                    if (selection != null)
                    {
                        // Korean/Japanese: don't auto-expand to the whitespace
                        // token, which would swallow an attached particle and save
                        // 장치의 instead of the bare noun 장치 (the user can still
                        // expand explicitly with F2).
                        bool srcAutoExpand = !settings.ResolveSuffixTolerant(
                            TermLensEditorViewPart.GetCurrentProjectSourceLanguage());
                        try
                        {
                            var srcSel = selection.Source?.ToString(); srcSelRaw = srcSel;
                            if (!string.IsNullOrWhiteSpace(srcSel))
                                sourceText = ScriptFormatting.Apply(doc.ActiveSegmentPair?.Source, fullSource, SelectionExpander.ExpandToWordBoundaries(fullSource, srcSel, srcAutoExpand));
                        }
                        catch { /* Selection may not be available */ }

                        // The target side must honour the TARGET language: for a
                        // no-space script (Chinese, Korean, Japanese) auto-expanding
                        // to the whitespace token swallows the whole segment — the
                        // user selects 挂车控制模块 but 挂车控制模块的更换 is saved.
                        bool tgtAutoExpand = !settings.ResolveSuffixTolerant(
                            TermLensEditorViewPart.GetCurrentProjectTargetLanguage());
                        try
                        {
                            var tgtSel = selection.Target?.ToString(); tgtSelRaw = tgtSel;
                            if (!string.IsNullOrWhiteSpace(tgtSel))
                                targetText = ScriptFormatting.Apply(doc.ActiveSegmentPair?.Target, fullTarget, SelectionExpander.ExpandToWordBoundaries(fullTarget, tgtSel, tgtAutoExpand));
                        }
                        catch { /* Selection may not be available */ }
                    }
                }
                catch
                {
                    // Fall back to full segment text
                    sourceText = fullSource;
                    targetText = fullTarget;
                }

                // Get write termbase metadata for all configured write targets
                var writeTermbases = new List<TermbaseInfo>();
                using (var reader = new TermbaseReader(settings.TermbasePath))
                {
                    if (reader.Open())
                    {
                        foreach (var id in settings.WriteTermbaseIds)
                        {
                            var tb = reader.GetTermbaseById(id);
                            if (tb != null) writeTermbases.Add(tb);
                        }
                    }
                }

                if (writeTermbases.Count == 0)
                {
                    MessageBox.Show(
                        "The configured write termbases were not found in the database.\n" +
                        "Please check the TermLens settings.",
                        "TermLens \u2013 Add Term",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Pick target termbase – prefer project termbase, fall back to first write termbase
                var primaryTb = settings.ProjectTermbaseId > 0
                    ? writeTermbases.Find(t => t.Id == settings.ProjectTermbaseId) ?? writeTermbases[0]
                    : writeTermbases[0];

                // Pass the project source language so the dialog can show labels in project
                // order and swap source/target internally when saving to the termbase.
                string projectSourceLang = null;
                try { projectSourceLang = doc.ActiveFile?.SourceFile?.Language?.DisplayName; } catch { }

                // Open the full term entry editor in add mode
                using (var dlg = new TermEntryEditorDialog(
                    // The editor shows the text, so no question: the exact selection when trimming dropped content.
                    TermSaveGuard.Prefer(srcSelRaw, sourceText.Trim(), doc.ActiveSegmentPair?.Source, fullSource),
                    TermSaveGuard.Prefer(tgtSelRaw, targetText.Trim(), doc.ActiveSegmentPair?.Target, fullTarget),
                    settings.TermbasePath, primaryTb, projectSourceLang))
                {
                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        // Incremental index update when the dialog hands back the
                        // saved entry – avoids the multi-second full reload
                        // (settings + entire DB + MultiTerm re-read) that made
                        // Ctrl+Alt+T feel much slower than the Ctrl+Shift+Up quick-add.
                        if (dlg.SavedEntry != null)
                            TermLensEditorViewPart.NotifyTermInserted(
                                new List<TermEntry> { dlg.SavedEntry });
                        else
                            TermLensEditorViewPart.NotifyTermAdded();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Unexpected error: {ex.Message}",
                    "TermLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
