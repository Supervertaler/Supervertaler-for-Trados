using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Supervertaler.Trados.Models;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Renders a proofreading report as Markdown and writes it under
    /// <c>&lt;data&gt;\trados\reports</c> (#105). The report used to exist only in
    /// memory, in the Reports tab, and a long run's results could vanish with the
    /// panel's state. Every completed run is now written here automatically, and
    /// the tab's Save button writes the same rendering wherever the user chooses.
    /// Nothing here throws: a report that cannot be written is logged and skipped -
    /// the run itself has already succeeded.
    /// </summary>
    public static class ProofreadingReportWriter
    {
        public static string ReportsDir => Path.Combine(UserDataPath.TradosDir, "reports");

        /// <summary>The last report, as shown in the tab, for putting back after a
        /// restart (#105). One file: a new run replaces it, Clear deletes it.</summary>
        public static string StatePath => Path.Combine(ReportsDir, "last-report.json");

        /// <summary>Why the last save/load/state call failed, for diagnosis; null when it succeeded.</summary>
        public static string LastError { get; private set; }

        // ─── State: the report as the tab shows it ───────────────────────

        // A DTO rather than the model: ProofreadingIssue.SegmentPairRef holds a live
        // ISegmentPair, which must not be serialised and would not survive a restart
        // anyway. Navigation uses ParagraphUnitId + SegmentId, which are kept.
        [DataContract]
        private class IssueState
        {
            [DataMember] public int SegmentIndex;
            [DataMember] public int SegmentNumber;
            // The number as Studio shows it ("331 a"); absent before 214, when
            // the report reads SegmentNumber alone, as before.
            [DataMember] public string Number;
            // The file of a merged document; absent in reports saved before 201,
            // which then read as before (one number, no file).
            [DataMember] public string FileName;
            [DataMember] public string SourceText;
            [DataMember] public string TargetText;
            [DataMember] public bool IsOk;
            [DataMember] public string IssueDescription;
            [DataMember] public string Suggestion;
            [DataMember] public string Evidence;
            [DataMember] public string ParagraphUnitId;
            [DataMember] public string SegmentId;
            [DataMember] public bool Dismissed;
            // Apply on the Reports tab. Absent from a report saved before it, and
            // read back as null/false: such a report simply has nothing to apply.
            [DataMember] public string CorrectedTarget;
            [DataMember] public bool Applied;
        }

        [DataContract]
        private class ReportState
        {
            [DataMember] public int Version = 1;
            [DataMember] public string DocumentPath;
            [DataMember] public string DocumentName;
            [DataMember] public string SourceLang;
            [DataMember] public string TargetLang;
            [DataMember] public string Timestamp;      // round-trip ("o") format
            [DataMember] public double DurationSeconds;
            [DataMember] public int TotalSegmentsChecked;
            [DataMember] public IssueState[] Issues;
            [DataMember] public string Model;          // 18.20.201; absent in older files
            [DataMember] public bool TargetOnly;       // 18.20.201; absent (false) in older files
            [DataMember] public bool Revise;           // 213; absent (false) in older files
            [DataMember] public string[] NotAnswered;  // 213; Revise only
        }

        /// <summary>Writes the report's current state (dismissals included). Never throws.</summary>
        public static bool TrySaveState(ProofreadingReport report)
        {
            if (report == null) return false;
            try
            {
                var state = new ReportState
                {
                    DocumentPath = report.DocumentPath,
                    DocumentName = report.DocumentName,
                    SourceLang = report.SourceLang,
                    TargetLang = report.TargetLang,
                    Timestamp = report.Timestamp.ToString("o"),
                    DurationSeconds = report.Duration.TotalSeconds,
                    TotalSegmentsChecked = report.TotalSegmentsChecked,
                    Model = report.Model,
                    TargetOnly = report.TargetOnly,
                    Revise = report.Revise,
                    NotAnswered = report.NotAnswered?.ToArray(),
                    Issues = (report.Issues ?? new System.Collections.Generic.List<ProofreadingIssue>())
                        .Where(i => i != null)
                        .Select(i => new IssueState
                        {
                            SegmentIndex = i.SegmentIndex, SegmentNumber = i.SegmentNumber, Number = i.Number, FileName = i.FileName,
                            SourceText = i.SourceText, TargetText = i.TargetText, IsOk = i.IsOk,
                            IssueDescription = i.IssueDescription, Suggestion = i.Suggestion, Evidence = i.Evidence,
                            ParagraphUnitId = i.ParagraphUnitId, SegmentId = i.SegmentId, Dismissed = i.Dismissed,
                            CorrectedTarget = i.CorrectedTarget, Applied = i.Applied
                        }).ToArray()
                };
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(ReportState)).WriteObject(ms, state);
                    bytes = ms.ToArray();
                }

                // Swapped in by a rename that works while a scanner or a sync tool
                // is reading the file, and that a crash cannot leave half done.
                // File.Replace refused outright whenever the file was open anywhere
                // ("Unable to remove the file to be replaced", four times between 15
                // and 17 Oct 2026, twice during Apply), and every card applied or
                // ticked off since the last good save came back after a restart.
                Supervertaler.Core.AtomicFile.SweepAbandoned(StatePath, TimeSpan.FromMinutes(10));
                if (Supervertaler.Core.AtomicFile.Write(StatePath, bytes, replaceExisting: true,
                        m => DiagnosticLog.Log("Reports", "Report state: " + m))
                    != Supervertaler.Core.AtomicFile.Outcome.Written)
                {
                    LastError = "the report state could not be written; the previous one is unchanged";
                    return false;
                }

                // The fixed-name temporary file builds before 18.20.201 wrote, left
                // behind by every save File.Replace refused.
                try { File.Delete(StatePath + ".tmp"); } catch { }
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                try { DiagnosticLog.Log("Reports", "Could not save report state: " + ex.Message); } catch { }
                return false;
            }
        }

        /// <summary>The saved report, or null if there is none or it cannot be read.</summary>
        public static ProofreadingReport TryLoadState()
        {
            try
            {
                if (!File.Exists(StatePath)) return null;
                ReportState state;
                // With delete sharing, so this read never stands in the way of a save,
                // and waiting out a scanner that has the file for a moment.
                using (var ms = new MemoryStream(Supervertaler.Core.AtomicFile.ReadAllBytes(StatePath)))
                    state = (ReportState)new DataContractJsonSerializer(typeof(ReportState)).ReadObject(ms);
                if (state == null) return null;
                var report = new ProofreadingReport
                {
                    DocumentPath = state.DocumentPath,
                    DocumentName = state.DocumentName,
                    SourceLang = state.SourceLang,
                    TargetLang = state.TargetLang,
                    TotalSegmentsChecked = state.TotalSegmentsChecked,
                    Duration = TimeSpan.FromSeconds(state.DurationSeconds),
                    Model = state.Model,
                    TargetOnly = state.TargetOnly,
                    Revise = state.Revise,
                    NotAnswered = new System.Collections.Generic.List<string>(state.NotAnswered ?? new string[0])
                };
                DateTime ts;
                if (DateTime.TryParse(state.Timestamp, null, System.Globalization.DateTimeStyles.RoundtripKind, out ts))
                    report.Timestamp = ts;
                foreach (var s in state.Issues ?? new IssueState[0])
                {
                    if (s == null) continue;
                    report.Issues.Add(new ProofreadingIssue
                    {
                        SegmentIndex = s.SegmentIndex, SegmentNumber = s.SegmentNumber, Number = s.Number, FileName = s.FileName,
                        SourceText = s.SourceText, TargetText = s.TargetText, IsOk = s.IsOk,
                        IssueDescription = s.IssueDescription, Suggestion = s.Suggestion, Evidence = s.Evidence,
                        ParagraphUnitId = s.ParagraphUnitId, SegmentId = s.SegmentId, Dismissed = s.Dismissed,
                        CorrectedTarget = s.CorrectedTarget, Applied = s.Applied
                    });
                }
                return report;
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                try { DiagnosticLog.Log("Reports", "Could not load report state: " + ex.Message); } catch { }
                return null;
            }
        }

        /// <summary>Clear pressed: the user is finished with the report.</summary>
        public static void DeleteState()
        {
            try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { }
        }

        /// <summary>
        /// True when <paramref name="report"/> was made on the document at
        /// <paramref name="activePath"/> (or, lacking paths, of that name).
        /// </summary>
        public static bool BelongsTo(ProofreadingReport report, string activePath, string activeName)
        {
            if (report == null) return false;
            if (!string.IsNullOrEmpty(report.DocumentPath) && !string.IsNullOrEmpty(activePath))
                return string.Equals(report.DocumentPath, activePath, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(report.DocumentName) && !string.IsNullOrEmpty(activeName))
                return string.Equals(report.DocumentName, activeName, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        /// <summary>"2026-09-05 111732 Inline formatting test (en) proofreading.md".</summary>
        public static string DefaultFileName(ProofreadingReport report, string documentName)
        {
            var stamp = (report?.Timestamp ?? DateTime.Now).ToString("yyyy-MM-dd HHmmss");
            var doc = Path.GetFileNameWithoutExtension(documentName ?? "");
            if (doc.EndsWith(".sdlxliff", StringComparison.OrdinalIgnoreCase))
                doc = doc.Substring(0, doc.Length - ".sdlxliff".Length);
            foreach (var c in Path.GetInvalidFileNameChars()) doc = doc.Replace(c, '_');
            doc = doc.Trim();
            var kind = report?.Revise == true ? " revision.md" : " proofreading.md";
            return string.IsNullOrEmpty(doc)
                ? stamp + kind
                : stamp + " " + doc + kind;
        }

        public static string ToMarkdown(ProofreadingReport report, string documentName,
            string sourceLang, string targetLang)
        {
            var sb = new StringBuilder();
            var doc = string.IsNullOrWhiteSpace(documentName) ? "(document)" : documentName;
            var revise = report.Revise;
            sb.Append(revise ? "# Revision report \u2013 " : "# Proofreading report \u2013 ").AppendLine(doc);
            sb.AppendLine();
            sb.Append("- Document: ").AppendLine(doc);
            if (!string.IsNullOrEmpty(sourceLang) || !string.IsNullOrEmpty(targetLang))
                sb.Append("- Languages: ").Append(sourceLang ?? "?").Append(" \u2192 ").AppendLine(targetLang ?? "?");
            sb.Append("- Run: ").Append(report.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"))
              .Append(" (").Append(report.Duration.TotalSeconds.ToString("F1")).AppendLine(" s)");
            sb.Append(revise ? "- Segments sent: " : "- Segments checked: ").Append(report.TotalSegmentsChecked).AppendLine();
            if (report.TargetOnly)
                sb.AppendLine(revise
                    ? "- Sent: the translation only, without the source"
                    : "- Checked: the translation only, without the source (no accuracy or terminology check)");
            sb.Append(revise ? "- Changes proposed: " : "- Issues: ").Append(report.IssueCount).AppendLine();
            if (revise && report.NotAnswered != null && report.NotAnswered.Count > 0)
                sb.Append("- Not answered (not revised): ").AppendLine(string.Join(", ", report.NotAnswered));
            sb.AppendLine();

            var issues = report.InDocumentOrder((report.Issues ?? Enumerable.Empty<ProofreadingIssue>())
                .Where(i => i != null && !i.IsOk))
                .ToList();

            if (issues.Count == 0)
            {
                sb.AppendLine(revise ? "No changes proposed." : "No issues found.");
                return sb.ToString();
            }

            foreach (var i in issues)
            {
                sb.Append("## Segment ").Append(i.Label).AppendLine();
                sb.AppendLine();
                Field(sb, revise ? "Change" : "Issue", i.IssueDescription);
                Field(sb, "Suggestion", i.Suggestion);
                Field(sb, "Evidence", i.Evidence);
                // The texts are as the proofreader was shown them, tags as <tN>
                // placeholders. A Markdown viewer takes <t1> for an HTML tag and
                // hides it, so they are left out here, as they always were.
                Field(sb, "Source", SegmentTagHandler.StripTagPlaceholders(i.SourceText ?? ""));
                Field(sb, "Target", SegmentTagHandler.StripTagPlaceholders(i.TargetText ?? ""));
                Field(sb, revise ? "Revised" : "Correction", i.CorrectedTarget == null ? null
                    : SegmentTagHandler.StripTagPlaceholders(i.CorrectedTarget)
                      + (i.Applied ? " (applied)" : ""));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static void Field(StringBuilder sb, string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            // One field per paragraph; a multi-line value keeps its line breaks.
            sb.Append("**").Append(label).Append(":** ")
              .AppendLine(value.Trim().Replace("\r\n", "\n").Replace("\n", "  \n"));
            sb.AppendLine();
        }

        /// <summary>
        /// Writes the report to the reports folder. Returns the full path, or null
        /// if it could not be written (logged to the diagnostic log).
        /// </summary>
        public static string TrySave(ProofreadingReport report, string documentName,
            string sourceLang, string targetLang)
        {
            if (report == null) return null;
            try
            {
                Directory.CreateDirectory(ReportsDir);
                var path = Path.Combine(ReportsDir, DefaultFileName(report, documentName));
                File.WriteAllText(path, ToMarkdown(report, documentName, sourceLang, targetLang),
                    new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                try { DiagnosticLog.Log("Reports", "Could not save proofreading report: " + ex.Message); } catch { }
                return null;
            }
        }
    }
}
