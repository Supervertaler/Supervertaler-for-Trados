using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Sdl.FileTypeSupport.Framework.BilingualApi;

namespace Supervertaler.Trados.Core
{
    // ─── Data Types ──────────────────────────────────────────

    public enum TagType
    {
        Paired,
        Standalone
    }

    /// <summary>
    /// Stores information about a single tag encountered during serialization.
    /// Used to map numbered placeholders back to original Trados markup.
    /// </summary>
    public class TagInfo
    {
        public TagType TagType { get; set; }

        /// <summary>
        /// Reference to the original IAbstractMarkupData (ITagPair or IPlaceholderTag).
        /// Used for cloning when reconstructing the target segment.
        /// </summary>
        public IAbstractMarkupData OriginalMarkup { get; set; }

        /// <summary>
        /// True when this standalone tag represents a line break (soft return).
        /// Used to recover from LLMs that emit a literal '\n' instead of the &lt;tN/&gt; placeholder.
        /// </summary>
        public bool IsLineBreak { get; set; }
    }

    /// <summary>
    /// Result of serializing a Trados segment into text with tag placeholders.
    /// </summary>
    public class SegmentSerializationResult
    {
        public string SerializedText { get; set; }
        public bool HasTags { get; set; }
        public Dictionary<int, TagInfo> TagMap { get; set; } = new Dictionary<int, TagInfo>();
    }

    // ─── Parsed elements (intermediate representation) ───────

    internal abstract class ParsedElement { }

    internal class ParsedText : ParsedElement
    {
        public string Text { get; set; }
    }

    internal class ParsedOpenTag : ParsedElement
    {
        public int TagNumber { get; set; }
        public List<ParsedElement> Children { get; set; } = new List<ParsedElement>();
    }

    internal class ParsedStandaloneTag : ParsedElement
    {
        public int TagNumber { get; set; }
    }

    // ─── Main Handler ────────────────────────────────────────

    /// <summary>
    /// Handles serialization of Trados ISegment content into LLM-friendly text
    /// with numbered tag placeholders, and reconstruction of target segments
    /// from LLM responses back into proper Trados markup.
    ///
    /// Tag placeholder format:
    ///   Paired tags:     &lt;t1&gt;content&lt;/t1&gt;
    ///   Standalone tags: &lt;t2/&gt;
    ///
    /// This allows LLMs to reposition tags naturally in the target language
    /// while preserving the exact Trados tag objects (formatting, field codes, etc.).
    /// </summary>
    public static class SegmentTagHandler
    {
        /// <summary>
        /// Optional diagnostic callback. When set, fires a string message when
        /// line-break detection fails so the batch translate log can show it.
        /// </summary>
        public static Action<string> DiagnosticMessage { get; set; }

        // Regex for parsing tag placeholders in LLM output.
        // Canonical forms: <t1>, </t1>, <t2/>. The pattern is deliberately
        // whitespace- and case-tolerant (< t1 >, </ t1 >, <T1/>, <t1 />) so that
        // a model which drifts slightly from the canonical form (observed with
        // Mistral Large) is still recognised and reconstructed — instead of the
        // literal placeholder text leaking into the target because neither the
        // tokenizer nor StripTagPlaceholders matched it.
        private static readonly Regex TagPlaceholderPattern =
            new Regex(@"<\s*t\s*(\d+)\s*/\s*>|<\s*/\s*t\s*(\d+)\s*>|<\s*t\s*(\d+)\s*>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// A segment's text as the model should read it: numbered placeholders for
        /// inline tags - the same notation Batch Translate sends the segments in -
        /// never Studio's native markup. <c>ISegment.ToString()</c> renders that
        /// markup (<c>&lt;cf bold=True&gt;</c> and friends), and every rendering of
        /// document CONTEXT used it, so one request carried the document in two
        /// notations at once and AutoPrompt described tags the batch never sends
        /// (#97). Every prompt-bound rendering goes through here now.
        ///
        /// Not the bridge's semantic naming (<c>&lt;b&gt;</c>, <c>&lt;i&gt;</c>): that
        /// is a third notation, for MCP clients. Context and segments in one request
        /// must read the same, and the segments use plain placeholders.
        ///
        /// Line and paragraph separators (U+2028/9) become spaces, as the chat path
        /// already did for its own reasons. Never throws: a serialisation quirk
        /// falls back to the plain text, and the plain text falls back to empty -
        /// but never to ToString(), which is the thing being kept out.
        /// </summary>
        public static string ToModelText(ISegment segment)
        {
            if (segment == null) return "";
            string text;
            try { text = Serialize(segment).SerializedText ?? ""; }
            catch
            {
                try { text = GetFinalText(segment) ?? ""; }
                catch { return ""; }
            }
            return text.Replace("\u2028", " ").Replace("\u2029", " ");
        }

        // ─── Serialization ───────────────────────────────────

        /// <summary>
        /// Serializes a Trados ISegment into plain text with numbered tag placeholders.
        /// Walks the segment tree depth-first, replacing ITagPair and IPlaceholderTag
        /// with &lt;tN&gt;...&lt;/tN&gt; and &lt;tN/&gt; respectively.
        /// </summary>
        public static SegmentSerializationResult Serialize(ISegment segment)
        {
            var result = new SegmentSerializationResult();
            if (segment == null)
            {
                result.SerializedText = "";
                return result;
            }

            var sb = new StringBuilder();
            int tagCounter = 0;

            SerializeContainer(segment, sb, result.TagMap, ref tagCounter);

            result.SerializedText = sb.ToString();
            result.HasTags = tagCounter > 0;
            return result;
        }

        private static void SerializeContainer(
            IAbstractMarkupDataContainer container,
            StringBuilder sb,
            Dictionary<int, TagInfo> tagMap,
            ref int tagCounter)
        {
            foreach (var item in container)
            {
                if (item is IText textItem)
                {
                    sb.Append(textItem.Properties.Text);
                }
                else if (item is ITagPair tagPair)
                {
                    tagCounter++;
                    int tagNum = tagCounter;
                    tagMap[tagNum] = new TagInfo
                    {
                        TagType = TagType.Paired,
                        OriginalMarkup = tagPair
                    };

                    sb.Append("<t").Append(tagNum).Append('>');
                    SerializeContainer(tagPair, sb, tagMap, ref tagCounter);
                    sb.Append("</t").Append(tagNum).Append('>');
                }
                else if (item is IPlaceholderTag placeholder)
                {
                    tagCounter++;
                    int tagNum = tagCounter;
                    tagMap[tagNum] = new TagInfo
                    {
                        TagType = TagType.Standalone,
                        OriginalMarkup = placeholder,
                        IsLineBreak = IsLineBreakTag(placeholder)
                    };

                    sb.Append("<t").Append(tagNum).Append("/>");
                }
                else if (item is IRevisionMarker revision)
                {
                    // Tracked changes: skip deleted text, include inserted/unchanged
                    if (revision.Properties.RevisionType != RevisionType.Delete)
                    {
                        SerializeContainer(revision, sb, tagMap, ref tagCounter);
                    }
                }
                else if (item is ICommentMarker comment)
                {
                    // A comment is NOT an inline tag. It wraps target text as
                    // markup, but Studio renders it as a coloured highlight and
                    // shows no tag in the editor - so emitting <tN> here invented
                    // a tag the translator cannot see and did not put there.
                    //
                    // What that cost before this branch existed: every commented
                    // segment failed check_tags as "source has 0 inline tag(s),
                    // target has 1" (field report: a 213-segment patent with 15
                    // comments produced exactly 15 phantom findings, and the
                    // count-vs-comment correlation was the only way to spot it).
                    // It also handed the AI a <tN> to faithfully reproduce in its
                    // translation, in text the user sees as unmarked.
                    //
                    // Skipping it here loses nothing: comments live only in the
                    // target and are already carried across a write out-of-band
                    // by CaptureCommentMarkers/OpenCommentMarkers, and
                    // CollectTagIds likewise walks through them without
                    // collecting an id.
                    SerializeContainer(comment, sb, tagMap, ref tagCounter);
                }
                else if (item is IAbstractMarkupDataContainer nestedContainer)
                {
                    // ILockedContent, etc. – treat as paired tag
                    tagCounter++;
                    int tagNum = tagCounter;
                    tagMap[tagNum] = new TagInfo
                    {
                        TagType = TagType.Paired,
                        OriginalMarkup = item
                    };

                    sb.Append("<t").Append(tagNum).Append('>');
                    SerializeContainer(nestedContainer, sb, tagMap, ref tagCounter);
                    sb.Append("</t").Append(tagNum).Append('>');
                }
                else
                {
                    // Unknown markup data – emit as standalone placeholder
                    tagCounter++;
                    int tagNum = tagCounter;
                    tagMap[tagNum] = new TagInfo
                    {
                        TagType = TagType.Standalone,
                        OriginalMarkup = item
                    };

                    sb.Append("<t").Append(tagNum).Append("/>");
                }
            }
        }

        // ─── A pair as the proofreader reads it ──────────────

        /// <summary>
        /// A segment pair as the proofreader is shown it, and as Apply on the
        /// Reports tab checks it has not changed since: both sides in numbered
        /// placeholders, and the target's tags numbered as the SOURCE tags they
        /// stand for (see <see cref="SerializeAlignedTo"/>), so that a corrected
        /// target that keeps them rebuilds with the source's own tags.
        ///
        /// <para>Line and paragraph separators (U+2028/9) in the source become
        /// spaces, as every prompt sends a source. The target keeps them: its
        /// text is what a correction is written back over, and a separator
        /// turned into a space here would come back as a space.</para>
        ///
        /// Throws when a side cannot be read; the caller decides what that means.
        /// </summary>
        public static void ToProofreadText(ISegment source, ISegment target,
            out string sourceText, out string targetText)
        {
            var sourceSer = Serialize(source);
            sourceText = (sourceSer.SerializedText ?? "").Replace("\u2028", " ").Replace("\u2029", " ");
            targetText = target != null ? SerializeAlignedTo(target, sourceSer.TagMap) : "";
        }

        /// <summary>
        /// Serializes <paramref name="segment"/> (a target) in the placeholders
        /// <see cref="Serialize"/> writes, but numbering each tag as the source tag
        /// with the same Trados tag id - the id Studio's Tag Verifier pairs them
        /// by. Serialising a target on its own numbers its tags in its own order,
        /// so a target that moves a tag ahead of another reads &lt;t1&gt; for what
        /// the source calls &lt;t2&gt;, and a correction that keeps the target's
        /// numbers would rebuild with the wrong source tag.
        ///
        /// <para>A tag the source has twice is taken in order. A tag the source
        /// does not have gets a number above all of the source's, so it can never
        /// pass for one of them. Tags whose id is blank (locked content and the
        /// like) are matched by kind, in order.</para>
        /// </summary>
        /// <param name="ownTags">When given, receives each tag the source does not
        /// have, under the number it is shown as - so that a write which keeps
        /// such a tag can clone it from the target (#141).</param>
        public static string SerializeAlignedTo(ISegment segment, Dictionary<int, TagInfo> sourceTagMap,
            Dictionary<int, TagInfo> ownTags = null)
        {
            if (segment == null) return "";

            var numbers = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            int highest = 0;
            if (sourceTagMap != null)
            {
                foreach (var kv in sourceTagMap.OrderBy(k => k.Key))
                {
                    var key = AlignKey(kv.Value?.OriginalMarkup);
                    if (!numbers.TryGetValue(key, out var queue))
                        numbers[key] = queue = new Queue<int>();
                    queue.Enqueue(kv.Key);
                    if (kv.Key > highest) highest = kv.Key;
                }
            }

            var sb = new StringBuilder();
            SerializeAlignedContainer(segment, sb, numbers, ref highest, ownTags);
            return sb.ToString();
        }

        private static void SerializeAlignedContainer(IAbstractMarkupDataContainer container,
            StringBuilder sb, Dictionary<string, Queue<int>> numbers, ref int highest,
            Dictionary<int, TagInfo> ownTags)
        {
            // The same walk as SerializeContainer, branch for branch: what counts
            // as a tag, and what is skipped, must not differ between the two sides.
            foreach (var item in container)
            {
                if (item is IText textItem)
                {
                    sb.Append(textItem.Properties.Text);
                }
                else if (item is ITagPair tagPair)
                {
                    int n = SourceNumberFor(tagPair, numbers, ref highest, ownTags, TagType.Paired);
                    sb.Append("<t").Append(n).Append('>');
                    SerializeAlignedContainer(tagPair, sb, numbers, ref highest, ownTags);
                    sb.Append("</t").Append(n).Append('>');
                }
                else if (item is IPlaceholderTag placeholder)
                {
                    sb.Append("<t").Append(SourceNumberFor(placeholder, numbers, ref highest, ownTags, TagType.Standalone)).Append("/>");
                }
                else if (item is IRevisionMarker revision)
                {
                    if (revision.Properties.RevisionType != RevisionType.Delete)
                        SerializeAlignedContainer(revision, sb, numbers, ref highest, ownTags);
                }
                else if (item is ICommentMarker comment)
                {
                    SerializeAlignedContainer(comment, sb, numbers, ref highest, ownTags);
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    int n = SourceNumberFor(item, numbers, ref highest, ownTags, TagType.Paired);
                    sb.Append("<t").Append(n).Append('>');
                    SerializeAlignedContainer(nested, sb, numbers, ref highest, ownTags);
                    sb.Append("</t").Append(n).Append('>');
                }
                else
                {
                    sb.Append("<t").Append(SourceNumberFor(item, numbers, ref highest, ownTags, TagType.Standalone)).Append("/>");
                }
            }
        }

        private static int SourceNumberFor(IAbstractMarkupData item,
            Dictionary<string, Queue<int>> numbers, ref int highest,
            Dictionary<int, TagInfo> ownTags, TagType kind)
        {
            if (numbers.TryGetValue(AlignKey(item), out var queue) && queue.Count > 0)
                return queue.Dequeue();
            int own = ++highest;
            if (ownTags != null) ownTags[own] = new TagInfo { TagType = kind, OriginalMarkup = item };
            return own;
        }

        /// <summary>What a source tag and its target counterpart have in common:
        /// kind and Trados tag id, or kind alone when the id is blank.</summary>
        private static string AlignKey(IAbstractMarkupData item)
        {
            string id = null;
            try
            {
                if (item is ITagPair tp) id = tp.StartTagProperties?.TagId.Id;
                else if (item is IPlaceholderTag ph) id = ph.Properties?.TagId.Id;
            }
            catch { id = null; }

            string kind = item is ITagPair ? "pair"
                : item is IPlaceholderTag ? "ph"
                : item?.GetType().Name ?? "?";
            return kind + ":" + (id ?? "");
        }

        // ─── Line-break Detection ────────────────────────────

        /// <summary>
        /// Returns true when a placeholder tag represents a soft return (line break),
        /// as opposed to a formatting tag, field code, etc.
        /// Checks TextEquivalent for newline characters and TagContent for br markup.
        /// </summary>
        private static bool IsLineBreakTag(IPlaceholderTag placeholder)
        {
            try
            {
                var props = placeholder.Properties;
                if (props == null) return false;

                // TextEquivalent: soft returns typically have "\n" or "\r\n"
                var te = props.TextEquivalent;
                if (!string.IsNullOrEmpty(te) && (te.Contains("\n") || te.Contains("\r")))
                    return true;

                // DisplayText: Trados displays soft returns as "↵" (U+21B5, downwards arrow with corner leftwards).
                // This is the most reliable indicator in practice for SDLXLIFF/DOCX sources.
                var dt = props.DisplayText;
                if (!string.IsNullOrEmpty(dt) && dt.Contains("\u21b5"))
                    return true;

                // TagContent: raw markup from the source format.
                // DOCX soft return: contains "w:br"
                // HTML line break: contains "<br"
                // SDLXLIFF ph inner content: may contain "↵" (U+21B5) or "ctype=\"lb\""
                var tc = props.TagContent;
                if (!string.IsNullOrEmpty(tc) &&
                    (tc.IndexOf("w:br", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tc.IndexOf("<br", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tc.Contains("\u21b5") ||
                     tc.IndexOf("ctype=\"lb\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tc.IndexOf("ctype='lb'", StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns a debug string describing a placeholder tag's key properties.
        /// Used to diagnose IsLineBreakTag failures via the batch translate log.
        /// </summary>
        internal static string DescribePlaceholderTag(IPlaceholderTag placeholder)
        {
            try
            {
                var p = placeholder.Properties;
                if (p == null) return "(null props)";
                return $"TextEquivalent={Repr(p.TextEquivalent)} DisplayText={Repr(p.DisplayText)} TagContent={Repr(p.TagContent)}";
            }
            catch (Exception ex) { return $"(error: {ex.Message})"; }
        }

        private static string Repr(string s)
        {
            if (s == null) return "null";
            if (s.Length == 0) return "\"\"";
            // Show control chars and keep it short
            var sb = new StringBuilder("\"");
            foreach (var c in s.Length > 40 ? s.Substring(0, 40) + "…" : s)
            {
                if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            sb.Append('"');
            return sb.ToString();
        }

        // ─── Comment preservation across a target rewrite ────

        /// <summary>
        /// The comment markers currently on a target, outermost first.
        ///
        /// Comments live ONLY in the target's markup (a Studio comment is not
        /// part of the source), so any rebuild that clears the target and
        /// replays the SOURCE's tags drops them. That made the ordinary
        /// delivery workflow — read the comments, fix the segments they refer
        /// to — delete its own comments one segment at a time, silently, with
        /// the write still reporting success. Field report: job PROJ-008-BE,
        /// segment 50, verified gone from the saved SDLXLIFF.
        ///
        /// <para>Two kinds of marker are left out, because carrying them across
        /// made comments multiply (example project, 18 Oct 2026: one comment
        /// shown three times after two tracked writes). A comment inside text
        /// deleted with Track Changes stays with that deletion, which Studio
        /// keeps until someone accepts or rejects it; Studio's own whole-segment
        /// tracked change puts the comment in both the deleted and the inserted
        /// copy, so capturing the deleted one gave the new text a second marker.
        /// And a marker carrying exactly the comments of one already captured is
        /// that comment again: dropping it also heals a segment that already
        /// shows a duplicate, at its next write.</para>
        /// </summary>
        public static List<ICommentMarker> CaptureCommentMarkers(IAbstractMarkupDataContainer container)
        {
            var list = new List<ICommentMarker>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            CollectCommentMarkers(container, list, seen);
            return list;
        }

        private static void CollectCommentMarkers(
            IAbstractMarkupDataContainer container, List<ICommentMarker> list, HashSet<string> seen)
        {
            if (container == null) return;
            foreach (var item in container)
            {
                if (item is IRevisionMarker revision
                    && revision.Properties?.RevisionType == RevisionType.Delete)
                    continue;

                if (item is ICommentMarker marker)
                {
                    if (seen.Add(CommentsKey(marker)))
                        list.Add(marker);
                    CollectCommentMarkers(marker, list, seen);
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    CollectCommentMarkers(nested, list, seen);
                }
            }
        }

        /// <summary>What a comment marker says, for telling a repeat from a
        /// different comment: every comment's text, author, date and
        /// severity.</summary>
        private static string CommentsKey(ICommentMarker marker)
        {
            var sb = new StringBuilder();
            var comments = marker?.Comments;
            if (comments == null) return "";
            for (int i = 0; i < comments.Count; i++)
            {
                var c = comments.GetItem(i);
                if (c == null) continue;
                sb.Append(c.Text).Append('\u0001').Append(c.Author).Append('\u0001')
                  .Append(c.DateSpecified ? c.Date.ToString("o") : "").Append('\u0001')
                  .Append(c.Severity).Append('\u0002');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Rebuilds the captured comment markers into a freshly cleared target
        /// and returns the container the new content must be written into (the
        /// innermost marker), so the content ends up wrapped by them.
        ///
        /// Re-anchoring is deliberately coarse: whatever span a marker covered
        /// before, it now covers the whole new target. The old span cannot
        /// survive a rewrite that replaces the text it pointed into, and a
        /// comment attached to slightly too much text is vastly better than a
        /// comment silently deleted. Returns <paramref name="target"/> itself
        /// when there is nothing to restore or restoration fails, so a write
        /// never fails on account of a comment.
        /// </summary>
        public static IAbstractMarkupDataContainer OpenCommentMarkers(
            IAbstractMarkupDataContainer target, List<ICommentMarker> markers)
        {
            if (target == null || markers == null || markers.Count == 0) return target;
            try
            {
                ICommentMarker outermost = null, innermost = null;
                foreach (var original in markers)
                {
                    var clone = original?.Clone() as ICommentMarker;
                    if (clone == null) continue;
                    clone.Clear(); // keep the Comments, drop the stale content
                    if (outermost == null) { outermost = clone; innermost = clone; }
                    else { innermost.Add(clone); innermost = clone; }
                }
                if (outermost == null) return target;
                target.Add(outermost);
                return innermost;
            }
            catch
            {
                return target;
            }
        }

        /// <summary>True when every captured comment survived into the target –
        /// the post-write check behind update_segments' comment warning.</summary>
        public static bool CommentsPreserved(IAbstractMarkupDataContainer target, int expected)
        {
            if (expected <= 0) return true;
            try { return CaptureCommentMarkers(target).Count >= expected; }
            catch { return false; }
        }

        // ─── Reconstruction ──────────────────────────────────

        /// <summary>
        /// Reconstructs a target ISegment from the LLM's translated text.
        /// Parses tag placeholders, clones the corresponding source tags,
        /// and builds the target segment tree.
        ///
        /// Returns true if reconstruction succeeded (tags were found and placed).
        /// Returns false if parsing failed – caller should fall back to plain-text insertion.
        /// </summary>
        public static bool ReconstructTarget(
            ISegment targetSegment,
            ISegment sourceSegment,
            string translatedText,
            Dictionary<int, TagInfo> tagMap)
        {
            if (targetSegment == null || string.IsNullOrEmpty(translatedText) || tagMap == null)
                return false;

            try
            {
                // Parse the translated text into a tree of elements
                var elements = ParseTranslation(translatedText, tagMap);
                if (elements == null)
                    return false;

                // Find an IText node to use as a clone template
                IText textTemplate = FindFirstText(sourceSegment);
                if (textTemplate == null && NeedsText(elements))
                {
                    // No text node in source – cannot create text in target via
                    // cloning. A translation of tags alone needs none: a source
                    // of tags only (email links, a field) used to fail here even
                    // when its markers were sent exactly, and the write built
                    // nothing (4 Nov 2026).
                    return false;
                }

                // The line breaks the source keeps as characters in its text (Word,
                // Excel, Visio), handed to the target's in order - see SourceBreaks.
                var sourceBreaks = new SourceBreaks(sourceSegment);

                // Comments live only on the target, and Clear() below would take
                // them with it – see CaptureCommentMarkers. Capture, then rebuild
                // the marker chain and write the new content INSIDE it.
                var commentMarkers = CaptureCommentMarkers(targetSegment);

                // Clear the target segment
                targetSegment.Clear();

                var destination = OpenCommentMarkers(targetSegment, commentMarkers);

                // Each tag number may be materialised at most once. Cloning the
                // same TagInfo twice produces two Trados tags carrying the SAME
                // underlying tag id, which Studio's Tag Verifier reports as
                // "Duplicated tag with id 'N'" — and which no tag *count* check
                // will ever catch, because the count is right. A second <tN> is
                // an authoring error (LLM repeated a marker); degrade by dropping
                // the wrapper and keeping its content inline, which is what the
                // unknown-tag-number branch already does.
                var usedTagNumbers = new HashSet<int>();

                // Add parsed elements to the target (inside the comment markers
                // when the segment carried any).
                AddElementsToContainer(destination, elements, tagMap, textTemplate,
                    sourceBreaks, usedTagNumbers);

                return true;
            }
            catch
            {
                // Any reconstruction failure → caller falls back to plain text
                return false;
            }
        }

        /// <summary>True when any element, at any depth, is text that would be
        /// written (an empty text element writes nothing).</summary>
        private static bool NeedsText(List<ParsedElement> elements)
        {
            foreach (var e in elements)
            {
                if (e is ParsedText pt && !string.IsNullOrEmpty(pt.Text)) return true;
                if (e is ParsedOpenTag ot && NeedsText(ot.Children)) return true;
            }
            return false;
        }

        /// <summary>
        /// Parses LLM translation output containing tag placeholders into a tree
        /// of ParsedElement objects. Handles nesting (paired tags containing text
        /// and other tags).
        /// </summary>
        internal static List<ParsedElement> ParseTranslation(
            string text, Dictionary<int, TagInfo> tagMap)
        {
            var tokens = Tokenize(text);
            if (tokens == null) return null;

            // Build tree using a stack for nesting
            var rootChildren = new List<ParsedElement>();
            var stack = new Stack<ParsedOpenTag>();

            List<ParsedElement> CurrentList() =>
                stack.Count > 0 ? stack.Peek().Children : rootChildren;

            foreach (var token in tokens)
            {
                if (token is TokenText tt)
                {
                    if (!string.IsNullOrEmpty(tt.Text))
                        CurrentList().Add(new ParsedText { Text = tt.Text });
                }
                else if (token is TokenStandaloneTag st)
                {
                    CurrentList().Add(new ParsedStandaloneTag { TagNumber = st.TagNumber });
                }
                else if (token is TokenOpenTag ot)
                {
                    var node = new ParsedOpenTag { TagNumber = ot.TagNumber };
                    CurrentList().Add(node);
                    stack.Push(node);
                }
                else if (token is TokenCloseTag ct)
                {
                    if (stack.Count > 0 && stack.Peek().TagNumber == ct.TagNumber)
                    {
                        stack.Pop();
                    }
                    else
                    {
                        // Mismatched close tag – LLM error; treat remainder as plain text
                        // Pop until we find the matching open tag, or give up
                        bool found = false;
                        var tempStack = new Stack<ParsedOpenTag>();
                        while (stack.Count > 0)
                        {
                            var top = stack.Pop();
                            if (top.TagNumber == ct.TagNumber)
                            {
                                found = true;
                                break;
                            }
                            tempStack.Push(top);
                        }

                        if (!found)
                        {
                            // Restore stack and ignore the close tag
                            while (tempStack.Count > 0)
                                stack.Push(tempStack.Pop());
                        }
                        // If found, the mismatched inner tags are left as children
                    }
                }
            }

            // Any unclosed tags remain in the tree as-is (best effort)
            return rootChildren;
        }

        // ─── Tokenizer ──────────────────────────────────────

        internal abstract class Token { }
        internal class TokenText : Token { public string Text; }
        internal class TokenOpenTag : Token { public int TagNumber; }
        internal class TokenCloseTag : Token { public int TagNumber; }
        internal class TokenStandaloneTag : Token { public int TagNumber; }

        /// <summary>
        /// Tokenizes a translated string into a flat list of text and tag tokens.
        /// </summary>
        internal static List<Token> Tokenize(string text)
        {
            var tokens = new List<Token>();
            int lastEnd = 0;

            foreach (Match m in TagPlaceholderPattern.Matches(text))
            {
                // Text before this match
                if (m.Index > lastEnd)
                {
                    tokens.Add(new TokenText
                    {
                        Text = text.Substring(lastEnd, m.Index - lastEnd)
                    });
                }

                if (m.Groups[1].Success)
                {
                    // Standalone: <tN/>
                    tokens.Add(new TokenStandaloneTag
                    {
                        TagNumber = int.Parse(m.Groups[1].Value)
                    });
                }
                else if (m.Groups[2].Success)
                {
                    // Close: </tN>
                    tokens.Add(new TokenCloseTag
                    {
                        TagNumber = int.Parse(m.Groups[2].Value)
                    });
                }
                else if (m.Groups[3].Success)
                {
                    // Open: <tN>
                    tokens.Add(new TokenOpenTag
                    {
                        TagNumber = int.Parse(m.Groups[3].Value)
                    });
                }

                lastEnd = m.Index + m.Length;
            }

            // Trailing text
            if (lastEnd < text.Length)
            {
                tokens.Add(new TokenText
                {
                    Text = text.Substring(lastEnd)
                });
            }

            return tokens;
        }

        // ─── Segment Building ────────────────────────────────

        /// <summary>
        /// Adds a list of parsed elements to a Trados markup data container (ISegment or ITagPair).
        /// Creates IText by cloning the template, and clones source tags from the tag map.
        /// </summary>
        /// <param name="usedTagNumbers">Tag numbers already materialised in this
        /// reconstruction. Null disables the guard (kept for callers that have not
        /// been updated); ReconstructTarget always supplies one.</param>
        private static void AddElementsToContainer(
            IAbstractMarkupDataContainer container,
            List<ParsedElement> elements,
            Dictionary<int, TagInfo> tagMap,
            IText textTemplate,
            SourceBreaks sourceBreaks = null,
            HashSet<int> usedTagNumbers = null)
        {
            foreach (var element in elements)
            {
                if (element is ParsedText pt)
                {
                    if (!string.IsNullOrEmpty(pt.Text))
                    {
                        // If the LLM emitted a literal newline instead of a <tN/> placeholder,
                        // split it and re-insert the appropriate line-break tag from the source.
                        if (pt.Text.IndexOf('\n') >= 0 || pt.Text.IndexOf('\r') >= 0)
                            InsertTextWithLineBreaks(container, pt.Text, tagMap, textTemplate,
                                sourceBreaks, usedTagNumbers);
                        else
                        {
                            var textClone = (IText)textTemplate.Clone();
                            textClone.Properties.Text = pt.Text;
                            container.Add(textClone);
                        }
                    }
                }
                else if (element is ParsedStandaloneTag st)
                {
                    TagInfo tagInfo;
                    // <tN/> where the source's tN is a tag PAIR: write nothing for
                    // it. Cloning the pair clones its content too - the SOURCE's
                    // text inside it - and the tags then match, so no check sees
                    // that untranslated source text has landed in the target
                    // (6 Nov 2026; there since August). Left out, the pair is
                    // missing from the target, which every write path already
                    // treats as a tag mismatch: update_segments refuses it without
                    // an fp, Batch Translate logs it. Not marked used, so a proper
                    // <tN>…</tN> later in the same reply still gets the tag.
                    // Locked content (also serialised as a pair) is not an
                    // ITagPair and is still cloned whole: its text is meant to
                    // stay as it is.
                    if (tagMap.TryGetValue(st.TagNumber, out tagInfo) &&
                        tagInfo.OriginalMarkup is ITagPair)
                        continue;
                    // usedTagNumbers.Add returns false when this number was already
                    // materialised – see the note in ReconstructTarget.
                    if (tagMap.TryGetValue(st.TagNumber, out tagInfo) &&
                        tagInfo.OriginalMarkup != null &&
                        (usedTagNumbers == null || usedTagNumbers.Add(st.TagNumber)))
                    {
                        var clone = (IAbstractMarkupData)tagInfo.OriginalMarkup.Clone();
                        container.Add(clone);
                    }
                    // If tag not found in map (LLM invented a tag), or already used,
                    // skip silently – a standalone tag has no content to preserve.
                }
                else if (element is ParsedOpenTag ot)
                {
                    TagInfo tagInfo;
                    // <tN>text</tN> where the source's tN is a stand-alone tag (a
                    // placeholder: a field, an image, a line break). A placeholder
                    // holds nothing, so cloning it and adding the text inside
                    // dropped the translated text - silently, as the tag ids then
                    // matched (found 6 Nov 2026). Treat it like the reverse case
                    // above: the tag is left out, the text is kept as plain target
                    // text. The placeholder then misses from the target, which
                    // every write path already reports as a tag mismatch. Not put
                    // back at a guessed position: a target whose tags match the
                    // source passes every check, so a wrong guess would be silent
                    // again. An empty <tN></tN> loses nothing and still writes the
                    // placeholder, as before.
                    if (ot.Children.Count > 0 &&
                        tagMap.TryGetValue(ot.TagNumber, out tagInfo) &&
                        tagInfo.OriginalMarkup != null &&
                        !(tagInfo.OriginalMarkup is IAbstractMarkupDataContainer))
                    {
                        AddElementsToContainer(container, ot.Children, tagMap, textTemplate,
                            sourceBreaks, usedTagNumbers);
                        continue;
                    }
                    if (tagMap.TryGetValue(ot.TagNumber, out tagInfo) &&
                        tagInfo.OriginalMarkup != null &&
                        (usedTagNumbers == null || usedTagNumbers.Add(ot.TagNumber)))
                    {
                        // Clone the tag pair and clear its content – we'll rebuild inside
                        var clone = (IAbstractMarkupData)tagInfo.OriginalMarkup.Clone();

                        if (clone is IAbstractMarkupDataContainer tagContainer)
                        {
                            tagContainer.Clear();
                            // Add child elements inside the cloned tag pair
                            AddElementsToContainer(tagContainer, ot.Children, tagMap, textTemplate,
                                sourceBreaks, usedTagNumbers);
                        }

                        container.Add(clone);
                    }
                    else
                    {
                        // Unknown or already-used tag number – add children as plain
                        // content (skip the tag wrapper). Losing one bold run beats
                        // writing a duplicate tag id, which fails verification.
                        AddElementsToContainer(container, ot.Children, tagMap, textTemplate,
                            sourceBreaks, usedTagNumbers);
                    }
                }
            }
        }

        /// <summary>
        /// Writes translated text that carries no tag markers into
        /// <paramref name="container"/> - the plain-text fallback of every write
        /// path, and the untagged segments - applying the same line-break rule as
        /// <see cref="ReconstructTarget"/>. Never write translated text into a
        /// segment by setting an IText's text directly: see
        /// <see cref="InsertTextWithLineBreaks"/> for what a bare line break does.
        /// </summary>
        /// <param name="tagMap">The source's tags, or null for an untagged segment.</param>
        public static void AppendText(
            IAbstractMarkupDataContainer container,
            string text,
            ISegment sourceSegment,
            Dictionary<int, TagInfo> tagMap,
            IText textTemplate)
        {
            if (container == null || textTemplate == null || string.IsNullOrEmpty(text)) return;
            if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
            {
                var textClone = (IText)textTemplate.Clone();
                textClone.Properties.Text = text;
                container.Add(textClone);
                return;
            }
            InsertTextWithLineBreaks(container, text, tagMap, textTemplate,
                new SourceBreaks(sourceSegment), null);
        }

        /// <summary>
        /// Writes text containing line breaks. A line break becomes, in this order:
        /// <list type="number">
        /// <item>when the source keeps its line breaks as characters in the text
        /// (Word, Excel, Visio), the source's own line break, in order: a soft
        /// return (LF) stays soft, a hard return inside a segment (CR) stays hard,
        /// and a break beyond the source's last is a soft return;</item>
        /// <item>the source's next unused line-break tag (a Word soft return, ↵),
        /// each used once, so no tag id is ever duplicated;</item>
        /// <item>otherwise a space, or nothing where the break sits next to a tag or
        /// whitespace.</item>
        /// </list>
        /// Above all, no carriage return reaches a target unless the source has one
        /// in the same place. Measured in Studio 2026
        /// on a Word file (2026-10-05): a target written with a Windows line break
        /// (CR LF) shows as a pilcrow, a HARD return, in the editor and is saved as
        /// w:cr + w:br, where the source's soft return was a plain LF (shown as an
        /// arrow, saved as w:br). A paying user's client reported exactly that: soft
        /// returns in the source, hard returns in the delivered file. CR LF is what the
        /// Windows clipboard and WinForms text boxes produce. A plain LF where the
        /// source has no line break at all is saved as an extra soft return, so it
        /// becomes a space; in a file type that keeps soft returns as tags, it would not
        /// be the tag either.
        /// </summary>
        private static void InsertTextWithLineBreaks(
            IAbstractMarkupDataContainer container,
            string text,
            Dictionary<int, TagInfo> tagMap,
            IText textTemplate,
            SourceBreaks sourceBreaks,
            HashSet<int> usedTagNumbers)
        {
            var normalised = NormaliseLineBreaks(text);

            if (sourceBreaks != null && sourceBreaks.Any)
            {
                var pieces = normalised.Split('\n');
                var joined = new StringBuilder(pieces[0]);
                for (int i = 1; i < pieces.Length; i++)
                    joined.Append(sourceBreaks.Next()).Append(pieces[i]);
                AddTextPiece(container, textTemplate, joined.ToString());
                return;
            }

            var used = usedTagNumbers ?? new HashSet<int>();
            var lineBreakTags = new List<KeyValuePair<int, TagInfo>>();
            if (tagMap != null)
                foreach (var kv in tagMap.OrderBy(kv => kv.Key))
                    if (kv.Value.IsLineBreak && kv.Value.OriginalMarkup != null)
                        lineBreakTags.Add(kv);

            var parts = normalised.Split('\n');
            var pending = new StringBuilder(parts[0]);
            int notWritten = 0;
            for (int i = 1; i < parts.Length; i++)
            {
                int tagNumber = -1;
                foreach (var kv in lineBreakTags)
                    if (!used.Contains(kv.Key)) { tagNumber = kv.Key; break; }

                if (tagNumber >= 0)
                {
                    used.Add(tagNumber);
                    AddTextPiece(container, textTemplate, pending.ToString());
                    container.Add((IAbstractMarkupData)tagMap[tagNumber].OriginalMarkup.Clone());
                    pending.Clear().Append(parts[i]);
                    continue;
                }

                notWritten++;
                bool joinWithSpace = pending.Length > 0 && !char.IsWhiteSpace(pending[pending.Length - 1])
                                     && parts[i].Length > 0 && !char.IsWhiteSpace(parts[i][0]);
                if (joinWithSpace) pending.Append(' ');
                pending.Append(parts[i]);
            }
            AddTextPiece(container, textTemplate, pending.ToString());

            if (notWritten > 0)
            {
                var sb = new StringBuilder("[LineBreak] ").Append(notWritten)
                    .Append(" line break(s) in the translation had no line-break tag left in the source, ")
                    .Append("and the file keeps none as text; written as a space so Trados does not save a new paragraph.");
                if (lineBreakTags.Count == 0 && tagMap != null)
                {
                    // Standalone tags but none recognised as a line break: list them,
                    // so a soft return the detection misses can be added to it.
                    bool any = false;
                    foreach (var kv in tagMap)
                    {
                        if (kv.Value.TagType != TagType.Standalone) continue;
                        if (!any) { sb.Append(" Standalone tags in the source: "); any = true; }
                        var markup = kv.Value.OriginalMarkup;
                        if (markup is IPlaceholderTag ph)
                            sb.Append($"t{kv.Key}=IPlaceholderTag({DescribePlaceholderTag(ph)}) ");
                        else if (markup != null)
                            sb.Append($"t{kv.Key}={markup.GetType().Name}(no props) ");
                        else
                            sb.Append($"t{kv.Key}=null ");
                    }
                }
                DiagnosticMessage?.Invoke(sb.ToString());
            }
        }

        /// <summary>
        /// Every line break as a plain LF: CR LF, a CR doubled in front of an LF
        /// (a CRLF reply joined with CR LF), and a lone CR each become one LF.
        /// </summary>
        public static string NormaliseLineBreaks(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\r') < 0) return text;
            return Regex.Replace(text, "\r*\n", "\n").Replace('\r', '\n');
        }

        private static void AddTextPiece(IAbstractMarkupDataContainer container, IText textTemplate, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var textClone = (IText)textTemplate.Clone();
            textClone.Properties.Text = text;
            container.Add(textClone);
        }

        // ─── Tracked Changes ────────────────────────────────

        /// <summary>
        /// Returns the final (accepted) plain text of a segment, stripping deleted
        /// tracked changes and keeping only inserted/current text.
        /// Use this instead of segment.ToString() when tracked changes may be present.
        /// </summary>
        public static string GetFinalText(ISegment segment)
        {
            if (segment == null) return "";
            var sb = new StringBuilder();
            foreach (var t in AcceptedTexts(segment)) sb.Append(t.Properties?.Text);
            return sb.ToString();
        }

        /// <summary>
        /// The text nodes of a segment as it reads with its tracked changes
        /// accepted, in document order: text inside a deletion is left out,
        /// inserted and unchanged text kept, and so is text inside tags and
        /// comments. Their texts joined are <see cref="GetFinalText"/>. These are
        /// the segment's own nodes, so a find and replace can edit them in place
        /// (<see cref="TargetTextReplace"/>) and never touch deleted text.
        /// </summary>
        public static List<IText> AcceptedTexts(IAbstractMarkupDataContainer container)
        {
            var sink = new List<IText>();
            CollectAcceptedTexts(container, sink);
            return sink;
        }

        private static void CollectAcceptedTexts(IAbstractMarkupDataContainer container, List<IText> sink)
        {
            if (container == null) return;
            foreach (var item in container)
            {
                if (item is IRevisionMarker revision)
                {
                    // Skip deleted text entirely; include inserted/unchanged text
                    if (revision.Properties?.RevisionType != RevisionType.Delete)
                        CollectAcceptedTexts(revision, sink);
                }
                else if (item is IText textItem)
                {
                    sink.Add(textItem);
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    CollectAcceptedTexts(nested, sink);
                }
                // Standalone tags, placeholders, etc. – skip (plain text only)
            }
        }

        /// <summary>
        /// Returns the original (pre-edit) plain text of a segment as it stood
        /// before its tracked changes were made: deleted text is kept, inserted
        /// text is dropped. The counterpart of <see cref="GetFinalText"/> –
        /// together they turn a segment with revisions into a (before, after)
        /// pair.
        /// </summary>
        public static string GetOriginalText(ISegment segment)
        {
            if (segment == null) return "";
            var sb = new StringBuilder();
            AppendOriginalText(segment, sb);
            return sb.ToString();
        }

        private static void AppendOriginalText(IAbstractMarkupDataContainer container, StringBuilder sb)
        {
            foreach (var item in container)
            {
                if (item is IRevisionMarker revision)
                {
                    // Skip inserted text entirely; include deleted/unchanged text
                    if (revision.Properties.RevisionType != RevisionType.Insert)
                    {
                        AppendOriginalText(revision, sb);
                    }
                }
                else if (item is IText textItem)
                {
                    sb.Append(textItem.Properties.Text);
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    AppendOriginalText(nested, sb);
                }
                // Standalone tags, placeholders, etc. – skip (plain text only)
            }
        }

        // ─── Editor text (SuperVoice) ───────────────────────

        /// <summary>What kind of tag a <see cref="TagMark"/> stands for.</summary>
        public enum TagMarkKind { Open, Close, Standalone }

        /// <summary>Where one tag sits in <see cref="GetEditorText"/>'s string.</summary>
        public struct TagMark
        {
            public int At;
            public TagMarkKind Kind;
        }

        /// <summary>
        /// A segment's text as Studio's editor counts it: every text node in
        /// order, tags taking no characters. The offsets in Studio's selection
        /// (<c>CursorPosition</c>) index this string, and SuperVoice relies on that:
        /// it finds a word here, then checks that Studio's search landed on the
        /// same offset.
        ///
        /// <para>Not <c>segment.ToString()</c>, which writes each tag as markup -
        /// "&lt;cf bold=True&gt;Figure 5&lt;/cf&gt; shows" - so in a tagged segment
        /// every offset after a tag was out by the tag's length. Every voice
        /// selection there was refused as "inside another word", and the number
        /// popup numbered "cf", "bold" and "True" as words (2026-10-16).
        /// <see cref="StripTagPlaceholders"/> does not help: it removes our own
        /// &lt;t1&gt; placeholders, not Studio's markup.</para>
        ///
        /// <para>Tracked deletions are kept, as ToString kept them, because they
        /// are on screen. Whether Studio's cursor counts them has not been
        /// measured. Locked content contributes no text and is reported as a
        /// standalone tag.</para>
        ///
        /// <para><paramref name="tags"/>, when given, receives where each tag sits,
        /// in order, so the number popup can show the tags without numbering
        /// them.</para>
        /// </summary>
        public static string GetEditorText(ISegment segment, List<TagMark> tags = null)
        {
            if (segment == null) return "";
            var sb = new StringBuilder();
            AppendEditorText(segment, sb, tags);
            return sb.ToString();
        }

        private static void AppendEditorText(IAbstractMarkupDataContainer container, StringBuilder sb, List<TagMark> tags)
        {
            foreach (var item in container)
            {
                if (item is IText textItem)
                {
                    sb.Append(textItem.Properties?.Text);
                }
                else if (item is ITagPair pair)
                {
                    tags?.Add(new TagMark { At = sb.Length, Kind = TagMarkKind.Open });
                    AppendEditorText(pair, sb, tags);
                    tags?.Add(new TagMark { At = sb.Length, Kind = TagMarkKind.Close });
                }
                else if (item is IAbstractMarkupDataContainer nested)
                {
                    // Tracked changes and commented spans: their text is the segment's.
                    AppendEditorText(nested, sb, tags);
                }
                else if (item is IAbstractTag || item is ILockedContent)
                {
                    tags?.Add(new TagMark { At = sb.Length, Kind = TagMarkKind.Standalone });
                }
            }
        }

        /// <summary>
        /// Collects revision metadata (distinct authors, latest revision date)
        /// from a segment's tracked changes. Returns false when the segment
        /// carries no revision markers at all.
        /// </summary>
        public static bool TryCollectRevisionInfo(ISegment segment, out List<string> authors, out DateTime? lastDate)
        {
            authors = null;
            lastDate = null;
            if (segment == null) return false;

            bool found = false;
            foreach (var item in segment.AllSubItems)
            {
                var revision = item as IRevisionMarker;
                if (revision == null) continue;
                found = true;

                var props = revision.Properties;
                var author = props?.Author;
                if (!string.IsNullOrWhiteSpace(author))
                {
                    if (authors == null) authors = new List<string>();
                    if (!authors.Contains(author)) authors.Add(author);
                }
                var date = props?.Date;
                if (date != null && (lastDate == null || date > lastDate))
                    lastDate = date;
            }
            return found;
        }

        // ─── Helpers ─────────────────────────────────────────

        /// <summary>
        /// The line breaks a source segment keeps as characters in its text, in
        /// order - LF (a soft return), CR LF or CR (a hard return inside the
        /// segment) - handed out one by one to the line breaks of the target, so
        /// each keeps the kind it had in the source. Present in Word (Studio 2026's
        /// file type keeps a soft return as an LF), Excel and Visio; absent where a
        /// file type keeps soft returns as tags. One instance per target written:
        /// the order runs across the tags between the breaks.
        /// </summary>
        private sealed class SourceBreaks
        {
            private readonly List<string> _breaks = new List<string>();
            private int _next;

            public SourceBreaks(ISegment source)
            {
                if (source == null) return;
                foreach (var item in source.AllSubItems)
                {
                    var t = (item as IText)?.Properties?.Text;
                    if (string.IsNullOrEmpty(t)) continue;
                    for (int i = 0; i < t.Length; i++)
                    {
                        if (t[i] == '\n') _breaks.Add("\n");
                        else if (t[i] == '\r')
                        {
                            bool crlf = i + 1 < t.Length && t[i + 1] == '\n';
                            _breaks.Add(crlf ? "\r\n" : "\r");
                            if (crlf) i++;
                        }
                    }
                }
            }

            public bool Any => _breaks.Count > 0;

            /// <summary>The source's next line break; past its last, a soft return.</summary>
            public string Next() => _next < _breaks.Count ? _breaks[_next++] : "\n";
        }

        /// <summary>
        /// Finds the first IText node in a segment (depth-first).
        /// Used as a clone template for creating new text nodes in the target.
        /// </summary>
        public static IText FindFirstText(ISegment segment)
        {
            if (segment == null) return null;

            foreach (var item in segment.AllSubItems)
            {
                if (item is IText text)
                    return text;
            }

            return null;
        }

        /// <summary>
        /// Studio's factory for new markup - revision markers, comment markers,
        /// translation origins. The concrete factory lives in
        /// Sdl.FileTypeSupport.Framework.Implementation, which Studio does NOT allow
        /// a third-party plugin to reference: a compile-time reference made the
        /// whole plugin fail validation on load ("Assembly reference is not
        /// public", 2026-09-13). The assembly is loaded in Studio's process
        /// regardless, and the validator checks the manifest's references, not what
        /// runs - so it is reached by name at runtime. Null when a future Studio
        /// moves or renames it, in which case range comments and word-level tracked
        /// writes refuse cleanly rather than the plugin failing to load.
        /// </summary>
        internal static IDocumentItemFactory CreateDocumentItemFactory()
        {
            try
            {
                const string asmName = "Sdl.FileTypeSupport.Framework.Implementation";
                Type type = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!asm.GetName().Name.Equals(asmName, StringComparison.OrdinalIgnoreCase)) continue;
                    type = asm.GetType("Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory", false);
                    if (type != null) break;
                }
                if (type == null)
                    type = Type.GetType("Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory, " + asmName, false);
                if (type == null) return null;

                var factory = Activator.CreateInstance(type) as IDocumentItemFactory;
                if (factory != null && factory.PropertiesFactory == null)
                {
                    var pfType = type.Assembly.GetType("Sdl.FileTypeSupport.Framework.Native.PropertiesFactory", false);
                    if (pfType != null)
                        factory.PropertiesFactory = Activator.CreateInstance(pfType)
                            as Sdl.FileTypeSupport.Framework.NativeApi.IPropertiesFactory;
                }
                return factory;
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.WriteAlways("Write", "document item factory: " + ex.Message); } catch { }
                return null;
            }
        }

        /// <summary>
        /// Strips all tag placeholders from text, returning only the human-readable content.
        /// Useful for fallback scenarios.
        /// </summary>
        public static string StripTagPlaceholders(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return TagPlaceholderPattern.Replace(text, "");
        }

        private static readonly Regex StandalonePlaceholderPattern =
            new Regex(@"<\s*t\s*\d+\s*/\s*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Serialised text as terms are matched in it: a standalone tag
        /// (<c>&lt;tN/&gt;</c>: a tab, a line-break placeholder, a field) stands
        /// between two words and becomes a space; a paired tag is formatting and
        /// goes, its text kept. <see cref="StripTagPlaceholders"/> removes both, so
        /// "steering&lt;t1/&gt;arrangement" read "steeringarrangement" and the term
        /// was never found.
        /// </summary>
        public static string TermTextFromSerialized(string serialized)
        {
            if (string.IsNullOrEmpty(serialized)) return serialized ?? "";
            var text = StripTagPlaceholders(StandalonePlaceholderPattern.Replace(serialized, " "));
            // Collapsed as Source and Target are, so a tag beside a space is one gap.
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        /// <summary>
        /// A segment's text as TermLens matches terms in it. Text inside paired
        /// tags is kept as it reads ("&lt;b&gt;steer&lt;/b&gt;ing" is "steering"), a
        /// standalone tag or locked content with no text is one space, so the
        /// words either side of a tab or line-break tag stay two words, and text
        /// deleted by tracked changes is left out.
        /// </summary>
        public static string TermText(ISegment segment)
        {
            if (segment == null) return "";
            var sb = new StringBuilder();
            AppendTermText(segment, sb);
            return sb.ToString();
        }

        private static void AppendTermText(IAbstractMarkupDataContainer container, StringBuilder sb)
        {
            foreach (var item in container)
            {
                if (item is IText textItem)
                    sb.Append(textItem.Properties?.Text);
                else if (item is IRevisionMarker revision)
                {
                    if (revision.Properties?.RevisionType != RevisionType.Delete)
                        AppendTermText(revision, sb);
                }
                else if (item is ILockedContent locked)
                {
                    // Locked text reads as text; locked content with none is a gap.
                    var before = sb.Length;
                    if (locked.Content != null) AppendTermText(locked.Content, sb);
                    if (sb.Length == before) sb.Append(' ');
                }
                else if (item is IAbstractMarkupDataContainer nested)
                    AppendTermText(nested, sb);   // tag pairs, comments: their text is the segment's
                else if (item is IAbstractTag)
                    sb.Append(' ');
            }
        }

        /// <summary>
        /// True when a serialised segment holds inline tags and no text but
        /// whitespace - email links, a field, an image: a segment Studio shows and
        /// counts, which a translator fills with Copy Source to Target. The
        /// bridge used to leave these out of get_segments as if they were empty
        /// (4 Nov 2026: 48 segments in the project, 46 listed).
        /// </summary>
        public static bool IsTagOnly(SegmentSerializationResult serialized)
        {
            return (serialized?.TagMap?.Count ?? 0) > 0
                   && string.IsNullOrWhiteSpace(StripTagPlaceholders(serialized.SerializedText ?? ""));
        }

        /// <summary>
        /// True when a serialised segment holds neither tags nor text but
        /// whitespace - typically what is left of a paragraph after segments were
        /// merged across it. Nothing to translate.
        /// </summary>
        public static bool IsEmptySource(SegmentSerializationResult serialized)
        {
            return (serialized?.TagMap?.Count ?? 0) == 0
                   && string.IsNullOrWhiteSpace(StripTagPlaceholders(serialized?.SerializedText ?? ""));
        }

        /// <summary>
        /// Checks whether a translated string still contains all expected tag placeholders.
        /// Returns true if all tags from the map are present in the translation.
        /// </summary>
        public static bool ValidateTagsPresent(string translation, Dictionary<int, TagInfo> tagMap)
        {
            if (tagMap == null || tagMap.Count == 0) return true;
            if (string.IsNullOrEmpty(translation)) return false;

            foreach (var kvp in tagMap)
            {
                int n = kvp.Key;
                var info = kvp.Value;

                if (info.TagType == TagType.Paired)
                {
                    if (!translation.Contains("<t" + n + ">") ||
                        !translation.Contains("</t" + n + ">"))
                        return false;
                }
                else
                {
                    if (!translation.Contains("<t" + n + "/>"))
                        return false;
                }
            }

            return true;
        }
    }
}
