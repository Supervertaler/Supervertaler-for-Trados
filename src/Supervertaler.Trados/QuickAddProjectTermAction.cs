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
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Keyboard-only action: "Quick-add Term to Project Termbase".
    /// Responds to Ctrl+Shift+Up. Extracts selected source/target text and inserts
    /// the term directly into the project termbase, bypassing the Term Entry Editor.
    /// </summary>
    [Action("TermLens_QuickAddProjectTerm", typeof(EditorController),
        Name = "Quick add term to project termbase",
        Description = "Quickly add the selected source/target text to the project termbase (no dialog)")]
    // Right-click menu group 8, "Terms": see docs/design/context-menu-order.md
    [ActionLayout(
        typeof(TranslationStudioDefaultContextMenus.EditorDocumentContextMenuLocation), 8,
        DisplayType.Default, "", false)]
    [Shortcut(Keys.Control | Keys.Shift | Keys.Up)]   // was Alt+Up until 217; see Core/QuickAddKeys.cs
    public class QuickAddProjectTermAction : AbstractAction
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

                // Validate project termbase is configured
                if (settings.ProjectTermbaseId < 0)
                {
                    MessageBox.Show(
                        "No project termbase is configured.\n\n" +
                        "Open TermLens settings (gear icon) and check the \u201cProject\u201d column " +
                        "for the termbase that should receive project-specific terms.",
                        "TermLens \u2013 Quick-Add to Project",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Validate termbase path
                if (string.IsNullOrEmpty(settings.TermbasePath) || !File.Exists(settings.TermbasePath))
                {
                    MessageBox.Show(
                        "Database file not found. Please check the TermLens settings.",
                        "TermLens \u2013 Quick-Add to Project",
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
                        // Korean/Japanese: keep the exact selection rather than
                        // expanding to the whitespace token (which would capture
                        // an attached particle). F2 still expands explicitly.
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

                sourceText = sourceText.Trim();
                targetText = targetText.Trim();

                // Trimming is for edges; a dropped letter, digit or symbol is asked about.
                sourceText = TermSaveGuard.Confirm(srcSelRaw, sourceText, doc.ActiveSegmentPair?.Source, fullSource, "TermLens \u2013 Quick-Add to Project");
                if (sourceText == null) return;
                targetText = TermSaveGuard.Confirm(tgtSelRaw, targetText, doc.ActiveSegmentPair?.Target, fullTarget, "TermLens \u2013 Quick-Add to Project");
                if (targetText == null) return;

                // A selection across a soft return carries the line break; stored
                // as it was, the term never matched its own segment and a second
                // add said it was already there. Cleaned here, before the merge
                // check and the index entry are built from it, the same way the
                // database write cleans it.
                sourceText = TermbaseReader.SanitizeTermWhitespace(sourceText) ?? "";
                targetText = TermbaseReader.SanitizeTermWhitespace(targetText) ?? "";

                // Validate we have text to work with
                if (string.IsNullOrWhiteSpace(sourceText) || string.IsNullOrWhiteSpace(targetText))
                {
                    MessageBox.Show(
                        "Both source and target text are required.\n\n" +
                        "Make sure you have an active segment with text in both " +
                        "the source and target columns.",
                        "TermLens \u2013 Quick-Add to Project",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Get project termbase metadata
                TermbaseInfo projectTermbase = null;
                using (var reader = new TermbaseReader(settings.TermbasePath))
                {
                    if (reader.Open())
                        projectTermbase = reader.GetTermbaseById(settings.ProjectTermbaseId);
                }

                if (projectTermbase == null)
                {
                    MessageBox.Show(
                        "The configured project termbase was not found in the database.\n" +
                        "Please check the TermLens settings.",
                        "TermLens \u2013 Quick-Add to Project",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // sourceText / targetText stay in project direction throughout.
                // FindMergeMatches and InsertTerm each do their own per-termbase
                // direction handling – for InsertTerm we compute the swap once
                // just before the call.
                var indexSourceText = sourceText;
                var indexTargetText = targetText;

                string projSrcLang = "";
                try { projSrcLang = doc.ActiveFile?.SourceFile?.Language?.DisplayName ?? ""; }
                catch { /* leave empty if unavailable */ }

                // Only invert when the project source matches the termbase's
                // *target* language. Pre-v4.19.56 any "not exactly aligned"
                // case was treated as inverted, so a project termbase whose
                // language pair didn't actually match would still get its
                // source/target swapped on add.
                bool isInverted = false;
                try
                {
                    var direction = LanguageUtils.CompareTermbaseDirection(
                        projSrcLang, projectTermbase.SourceLang, projectTermbase.TargetLang);
                    isInverted = direction == LanguageUtils.TermbaseDirection.Inverted;
                }
                catch { /* leave isInverted=false if language info unavailable */ }

                // Check for existing entries with matching source or target.
                // projSrcLang lets FindMergeMatches swap search columns to match
                // a reverse-direction termbase's storage layout – without it,
                // matches in such termbases are silently missed.
                try
                {
                    var mergeMatches = TermMergeChecker.FindMergeMatches(
                        settings.TermbasePath, sourceText, targetText,
                        new List<TermbaseInfo> { projectTermbase },
                        projectSourceLang: projSrcLang);

                    if (mergeMatches.Count > 0)
                    {
                        using (var mergeDlg = new MergePromptDialog(
                            mergeMatches, sourceText, targetText))
                        {
                            var mergeResult = mergeDlg.ShowDialog();

                            if (mergeResult == DialogResult.Cancel)
                                return;

                            if (mergeResult == DialogResult.Yes || mergeResult == DialogResult.Retry)
                            {
                                // Add as synonym to the matched entry. The "source"/
                                // "target" tag on AddSynonym refers to the termbase's
                                // storage direction – when the termbase is inverted
                                // relative to the project, project source goes in the
                                // target column and vice versa.
                                foreach (var match in mergeMatches)
                                {
                                    var termSourceCol = match.TermbaseInverted ? targetText : sourceText;
                                    var termTargetCol = match.TermbaseInverted ? sourceText : targetText;

                                    if (match.MatchType == "source")
                                        TermbaseReader.AddSynonym(
                                            settings.TermbasePath, match.TermId,
                                            termTargetCol, "target");
                                    else
                                        TermbaseReader.AddSynonym(
                                            settings.TermbasePath, match.TermId,
                                            termSourceCol, "source");

                                    // Incremental index update – no full DB reload.
                                    // In project direction: a stored "target"-column
                                    // synonym on an inverted termbase is a project-
                                    // SOURCE synonym, and vice versa.
                                    bool isProjectSourceSyn =
                                        (match.MatchType == "target") != match.TermbaseInverted;
                                    TermLensEditorViewPart.NotifyTermSynonymAdded(
                                        match.TermId,
                                        isProjectSourceSyn ? sourceText : targetText,
                                        isProjectSourceSyn);
                                }

                                // "Add & Edit" – open the term entry editor
                                if (mergeResult == DialogResult.Retry)
                                {
                                    var firstMatch = mergeMatches[0];
                                    var entry = TermbaseReader.GetTermById(
                                        settings.TermbasePath, firstMatch.TermId);
                                    if (entry != null)
                                    {
                                        using (var editor = new TermEntryEditorDialog(
                                            entry, settings.TermbasePath, projectTermbase))
                                        {
                                            // Only what the editor wrote, not a full reload:
                                            // the synonym merge above is already indexed.
                                            TermLensEditorViewPart.ApplyEditorOutcome(editor, editor.ShowDialog());
                                        }
                                    }
                                }
                                return;
                            }
                            // DialogResult.No = "Keep Both" – fall through to normal insert
                        }
                    }

                    // Normal insert into project termbase. Swap into termbase
                    // storage direction at the point of insertion – we keep the
                    // project-direction text upstream so the merge flow and the
                    // index-update notification both see what the translator typed.
                    var insertSourceText = isInverted ? targetText : sourceText;
                    var insertTargetText = isInverted ? sourceText : targetText;
                    var newId = TermbaseReader.InsertTerm(
                        settings.TermbasePath,
                        settings.ProjectTermbaseId,
                        insertSourceText,
                        insertTargetText,
                        projectTermbase.SourceLang,
                        projectTermbase.TargetLang,
                        ""); // No definition for quick-add

                    if (newId > 0)
                    {
                        // Incremental index update – no full DB reload
                        var entry = new TermEntry
                        {
                            Id = newId,
                            SourceTerm = indexSourceText,
                            TargetTerm = indexTargetText,
                            SourceLang = projectTermbase.SourceLang,
                            TargetLang = projectTermbase.TargetLang,
                            TermbaseId = projectTermbase.Id,
                            TermbaseName = projectTermbase.Name,
                            IsProjectTermbase = projectTermbase.IsProjectTermbase,
                            Ranking = projectTermbase.Ranking,
                            Definition = "",
                            Domain = "",
                            Notes = "",
                            Forbidden = false,
                            CaseSensitive = false,
                            TargetSynonyms = new List<string>()
                        };
                        TermLensEditorViewPart.NotifyTermInserted(
                            new List<TermEntry> { entry });
                    }
                    else
                    {
                        MessageBox.Show(
                            "This term already exists in the termbase.",
                            "TermLens \u2013 Quick-Add to Project",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"Failed to add term: {ex.Message}\n\n" +
                        "The database may be locked by another application.",
                        "TermLens \u2013 Quick-Add to Project",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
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
