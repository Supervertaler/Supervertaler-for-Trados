using System;
using System.Collections.Generic;
using System.Text;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Sdl.TranslationStudioAutomation.IntegrationApi;

namespace Supervertaler.Trados.Core
{
    /// <summary>One Studio comment as TermLens shows it.</summary>
    public sealed class SegmentComment
    {
        /// <summary>Studio's own comment object; what update and delete hand back to Studio.</summary>
        internal IComment Comment;
        /// <summary>"puId:segId" of the segment the comment was read from.</summary>
        public string SegmentKey;
        public bool OnSource;
        /// <summary>True when the comment covers only some of the words on its side.</summary>
        public bool IsRange;
        /// <summary>The commented words, for a range comment; null otherwise.</summary>
        public string On;
        public string Text;
        public string Author;
        public DateTime? Date;
        public Severity Severity;
        /// <summary>Studio's version label ("1.0", "2.0"); null when absent.</summary>
        public string Version;
        /// <summary>1-based position among the comments on the same words, and how many there are.</summary>
        public int PositionInGroup = 1, GroupSize = 1;

        /// <summary>Studio's display word for the severity.</summary>
        public string SeverityLabel => LabelFor(Severity);

        public static string LabelFor(Severity s)
        {
            switch (s)
            {
                case Severity.High: return "Error";
                case Severity.Medium: return "Warning";
                default: return "Info";
            }
        }
    }

    /// <summary>
    /// Reads the comments on ONE segment for TermLens, and adds, changes and
    /// deletes them through Studio's own comment commands.
    ///
    /// <para><b>Cost.</b> Reading walks the markup of the one segment it is given -
    /// never the document - so it costs the same on a 50-segment file as on a
    /// 50,000-segment one. Measured by tools\termlens_comments_test.ps1.</para>
    ///
    /// <para><b>Why Studio's commands for writing.</b> The MCP comment tools edit the
    /// markup inside ProcessSegmentPair, and on 13 Nov 2026 that wrote false
    /// whole-segment tracked changes with Track Changes on. The pane uses
    /// IStudioDocument.AddCommentOnSegment / UpdateCommentOnSegment /
    /// DeleteCommentOnSegment - the calls behind Studio's own Comments pane - which
    /// exist in Studio 2022, 2024 and 2026.</para>
    ///
    /// <para><b>Stale cards.</b> Every write first re-reads the active segment and finds
    /// the shown comment in it again. If the segment has changed or the comment has
    /// gone, the write is refused with a reason; nothing is recreated.</para>
    /// </summary>
    public static class SegmentComments
    {
        public static string KeyOf(ISegmentPair pair)
        {
            try
            {
                var seg = pair?.Properties?.Id.Id;
                if (seg == null) return null;
                string pu = null;
                try { pu = pair.Source?.ParentParagraphUnit?.Properties?.ParagraphUnitId.Id; } catch { }
                return (pu ?? "") + ":" + seg;
            }
            catch { return null; }
        }

        /// <summary>
        /// The comments on a segment: source side first, then target, depth-first -
        /// the order get_comments uses. A comment object reached twice (a marker
        /// nested in another that lists it too) is listed once. Never throws: a
        /// segment Studio will not let us read has no comments as far as TermLens
        /// is concerned.
        /// </summary>
        public static List<SegmentComment> Read(ISegmentPair pair)
        {
            var list = new List<SegmentComment>();
            if (pair == null) return list;
            try
            {
                var key = KeyOf(pair);
                var seen = new HashSet<IComment>(ReferenceComparer.Instance);
                Collect(pair.Source, true, PlainText(pair.Source).Trim(), key, seen, list);
                Collect(pair.Target, false, PlainText(pair.Target).Trim(), key, seen, list);
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.Log("Comments", "read failed: " + ex.Message); } catch { }
                list.Clear();
            }
            return list;
        }

        private static void Collect(IAbstractMarkupDataContainer container, bool onSource, string wholeSide,
            string key, HashSet<IComment> seen, List<SegmentComment> list)
        {
            if (container == null) return;
            foreach (var item in container)
            {
                if (item is ICommentMarker marker)
                {
                    var group = new List<SegmentComment>();
                    try
                    {
                        var props = marker.Comments;
                        int n = props?.Count ?? 0;
                        if (n > 0)
                        {
                            var on = PlainText(marker).Trim();
                            bool isRange = on.Length > 0 && !string.Equals(on, wholeSide, StringComparison.Ordinal);
                            for (int i = 0; i < n; i++)
                            {
                                var c = props.GetItem(i);
                                if (c == null || !seen.Add(c)) continue;
                                string version = null;
                                try { version = c.Version; } catch { }
                                group.Add(new SegmentComment
                                {
                                    Comment = c,
                                    SegmentKey = key,
                                    OnSource = onSource,
                                    IsRange = isRange,
                                    On = isRange ? on : null,
                                    Text = c.Text ?? "",
                                    Author = c.Author,
                                    Date = c.DateSpecified || c.Date != DateTime.MinValue ? c.Date : (DateTime?)null,
                                    Severity = c.Severity,
                                    Version = string.IsNullOrWhiteSpace(version) ? null : version
                                });
                            }
                        }
                    }
                    catch { }
                    for (int i = 0; i < group.Count; i++)
                    {
                        group[i].PositionInGroup = i + 1;
                        group[i].GroupSize = group.Count;
                        list.Add(group[i]);
                    }
                    Collect(marker, onSource, wholeSide, key, seen, list);
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    Collect(nested, onSource, wholeSide, key, seen, list);
                }
            }
        }

        private static string PlainText(IAbstractMarkupDataContainer container)
        {
            var sb = new StringBuilder();
            AppendText(container, sb);
            return sb.ToString();
        }

        private static void AppendText(IAbstractMarkupDataContainer container, StringBuilder sb)
        {
            if (container == null) return;
            foreach (var item in container)
            {
                if (item is IText t) sb.Append(t.Properties?.Text);
                else if (item is IAbstractMarkupDataContainer nested) AppendText(nested, sb);
            }
        }

        /// <summary>
        /// A short string that changes whenever anything a card shows changes. The
        /// pane compares it to decide whether to redraw, so a refresh that finds
        /// nothing new costs no repaint.
        /// </summary>
        public static string Fingerprint(List<SegmentComment> comments)
        {
            if (comments == null || comments.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var c in comments)
            {
                sb.Append(c.OnSource ? 'S' : 'T').Append(c.IsRange ? 'r' : 's').Append((int)c.Severity)
                  .Append('|').Append(c.Date?.Ticks ?? 0).Append('|').Append(c.Author).Append('|')
                  .Append(c.Version).Append('|').Append(c.On).Append('|').Append(c.Text).Append('\u0001');
            }
            return sb.ToString();
        }

        // ── Writing ─────────────────────────────────────────────────────

        /// <summary>Changes a comment's text and severity. Returns null on success, or why not.</summary>
        public static string Update(IStudioDocument doc, SegmentComment shown, string text, Severity severity)
        {
            if (string.IsNullOrWhiteSpace(text)) return "The comment is empty.";
            string why;
            var pair = Resolve(doc, shown, out var current, out why);
            if (pair == null) return why;
            return Write(doc, pair, shown, current, "changed",
                (f, isRange) => StudioCommentNodes.Update(doc, f, text, severity, isRange),
                () => doc.UpdateCommentOnSegment(pair, current, text, severity));
        }

        /// <summary>Deletes one comment. Returns null on success, or why not.</summary>
        public static string Delete(IStudioDocument doc, SegmentComment shown)
        {
            string why;
            var pair = Resolve(doc, shown, out var current, out why);
            if (pair == null) return why;
            return Write(doc, pair, shown, current, "deleted",
                (f, isRange) => StudioCommentNodes.Delete(doc, f, isRange),
                () => doc.DeleteCommentOnSegment(pair, current));
        }

        /// <summary>
        /// Edits or deletes through the comment's own container node, the way
        /// Studio's Comments pane does (see <see cref="StudioCommentNodes"/>).
        ///
        /// <para>Studio's public UpdateCommentOnSegment / DeleteCommentOnSegment
        /// are used ONLY as a fallback, and only for a comment on the whole target
        /// segment, the one case they handle: given a comment on some words they
        /// add an empty whole-segment comment and leave the real one alone (211
        /// live test, 27 Nov 2026).</para>
        /// </summary>
        private static string Write(IStudioDocument doc, ISegmentPair pair, SegmentComment shown, IComment current,
            string verb, Func<StudioCommentNodes.Found, bool, string> viaNode, Action publicFallback)
        {
            string whyNot;
            var found = StudioCommentNodes.Find(doc, pair, shown, out whyNot);
            if (found != null)
            {
                bool isRange = !(StudioCommentNodes.IsSegmentContainer(doc, found) ?? !shown.IsRange);
                var levelBefore = SafeLevel(pair);
                var failure = viaNode(found, isRange);
                if (failure != null)
                {
                    try { DiagnosticLog.WriteAlways("Comments", "comment not " + verb + ": " + failure); } catch { }
                    return "Studio did not let the comment be " + verb + ": " + failure;
                }
                RestoreLevel(doc, pair, levelBefore);
                return null;
            }

            if (!shown.OnSource && !shown.IsRange && current != null)
                return Run(doc, pair, publicFallback, verb);

            try { DiagnosticLog.WriteAlways("Comments", "comment not " + verb + ": " + whyNot); } catch { }
            return "The comment could not be " + verb + " from TermLens (" + whyNot +
                   "). Use Studio's Comments pane for this one. Nothing was changed.";
        }

        /// <summary>
        /// Adds a comment to the active segment: on the selected target words when
        /// there is a target selection, otherwise on the whole segment. Returns
        /// null on success, or why not.
        /// </summary>
        public static string Add(IStudioDocument doc, string text, Severity severity, bool onSelection)
        {
            if (doc == null) return "No document is open.";
            if (string.IsNullOrWhiteSpace(text)) return "The comment is empty.";
            ISegmentPair pair;
            try { pair = doc.ActiveSegmentPair; } catch { pair = null; }
            if (pair == null) return "No segment is active.";
            return Run(doc, pair, () =>
            {
                if (onSelection) doc.AddCommentOnTargetSelection(text, severity);
                else doc.AddCommentOnSegment(pair, text, severity);
            }, "added");
        }

        /// <summary>True when words are selected in the active segment's target.</summary>
        public static bool HasTargetSelection(IStudioDocument doc)
        {
            try
            {
                var sel = doc?.Selection?.Target;
                return sel != null && !sel.IsEmpty && !string.IsNullOrEmpty(sel.ToString());
            }
            catch { return false; }
        }

        /// <summary>
        /// The active segment, if it is still the one the card was read from, and
        /// the same comment in it now. Matched by object first; failing that by
        /// what it says (author, date, text, side), because Studio may hand out new
        /// objects after an edit elsewhere in the segment.
        /// </summary>
        private static ISegmentPair Resolve(IStudioDocument doc, SegmentComment shown,
            out IComment current, out string why)
        {
            current = null;
            why = null;
            if (doc == null) { why = "No document is open."; return null; }
            if (shown == null) { why = "No comment was chosen."; return null; }
            ISegmentPair pair;
            try { pair = doc.ActiveSegmentPair; } catch { pair = null; }
            if (pair == null) { why = "No segment is active."; return null; }
            if (!string.Equals(KeyOf(pair), shown.SegmentKey, StringComparison.Ordinal))
            {
                why = "You have moved to another segment. Nothing was changed.";
                return null;
            }

            var now = Read(pair);
            foreach (var c in now)
                if (ReferenceEquals(c.Comment, shown.Comment)) { current = c.Comment; return pair; }
            foreach (var c in now)
                if (c.OnSource == shown.OnSource && c.Severity == shown.Severity
                    && string.Equals(c.Author, shown.Author, StringComparison.Ordinal)
                    && Nullable.Equals(c.Date, shown.Date)
                    && string.Equals(c.Text, shown.Text, StringComparison.Ordinal))
                { current = c.Comment; return pair; }

            why = "This comment was removed or changed in the meantime. Nothing was changed.";
            return null;
        }

        private static string Run(IStudioDocument doc, ISegmentPair pair, Action write, string verb)
        {
            var levelBefore = SafeLevel(pair);
            try
            {
                write();
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.WriteAlways("Comments", "comment not " + verb + ": " + ex.Message); } catch { }
                return "Studio did not let the comment be " + verb + ": " + ex.Message;
            }
            // A comment is not a translation edit: if Studio marks the segment as
            // edited (Translated -> Draft), its status must come back. Set
            // unconditionally, as the MCP comment tools do (AiAssistantViewPart.
            // RestoreConfirmationLevel): read back straight after the edit the
            // level has never changed yet - the editor applies Draft afterwards -
            // so a "only if it changed" check restored nothing (measured 13 Sep).
            RestoreLevel(doc, pair, levelBefore);
            return null;
        }

        private static Sdl.Core.Globalization.ConfirmationLevel? SafeLevel(ISegmentPair pair)
        {
            try { return pair?.Properties?.ConfirmationLevel; } catch { return null; }
        }

        private static void RestoreLevel(IStudioDocument doc, ISegmentPair pair,
            Sdl.Core.Globalization.ConfirmationLevel? before)
        {
            if (!before.HasValue) return;
            try
            {
                pair.Properties.ConfirmationLevel = before.Value;
                doc.UpdateSegmentPairProperties(pair, pair.Properties);
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.WriteAlways("Comments", "could not restore the segment status: " + ex.Message); } catch { }
            }
        }

        private sealed class ReferenceComparer : IEqualityComparer<IComment>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public bool Equals(IComment a, IComment b) => ReferenceEquals(a, b);
            public int GetHashCode(IComment c) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c);
        }
    }
}
