using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Sdl.TranslationStudioAutomation.IntegrationApi;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Changes or removes ONE Studio comment the way Studio's own Comments pane
    /// does, whatever it is on: the whole segment or some words, source or target.
    ///
    /// <para><b>Why not IStudioDocument.UpdateCommentOnSegment.</b> That public call
    /// (and DeleteCommentOnSegment) only knows the target's WHOLE-SEGMENT comment
    /// container. Handed a comment on some words, it finds no such container and
    /// adds an EMPTY whole-segment comment instead, leaving the real one untouched -
    /// Studio then highlights the whole target. Seen in the 211 live test on
    /// 27 Nov 2026; read from Studio's Document class (Studio 2022, 2024 and 2026
    /// alike).</para>
    ///
    /// <para><b>What this does instead.</b> It finds the comment's own container
    /// node in Studio's editor document (walking down from that one segment's
    /// node, source or target) and calls Studio's internal
    /// ITranslatableDocument.UpdateRangeComment / UpdateSegmentComment /
    /// DeleteCommentNode on it, with Track Changes switched off around the call as
    /// Studio's own code does (<see cref="TrackingSuspension"/>). Those types are
    /// internal, so they are reached by name: Studio refuses to load a plugin that
    /// references a non-public assembly (#132).</para>
    ///
    /// <para><b>Failure means "not done", never "done differently".</b> If any part
    /// cannot be found (a Studio that renamed something), the caller is told so
    /// and nothing is written.</para>
    /// </summary>
    internal static class StudioCommentNodes
    {
        /// <summary>The comment's container node and the comments it holds now.</summary>
        internal sealed class Found
        {
            public object Node;
            public ICommentMarker Marker;
            public IComment Comment;
        }

        /// <summary>
        /// Finds the container node holding <paramref name="shown"/> in the given
        /// segment, or null with the reason. Matched by object, then Equals (what
        /// Studio itself uses), then by what it says.
        /// </summary>
        public static Found Find(IStudioDocument doc, ISegmentPair pair, SegmentComment shown, out string why)
        {
            why = null;
            try
            {
                var internalDoc = Prop(doc, "InternalDocument");
                var bilingual = Prop(internalDoc, "NativeBilingualDocument");
                var side = Prop(bilingual, shown.OnSource ? "Source" : "Target");
                if (side == null)
                {
                    why = "this Studio version does not let Supervertaler reach its comments";
                    return null;
                }
                // The segment's own paragraph (what Studio's GetParagraphUnitProperties
                // reads, minus the clone), falling back to Studio's call.
                var pu = pair.Target?.ParentParagraphUnit?.Properties ?? pair.GetParagraphUnitProperties();
                if (pu == null)
                {
                    why = "Studio did not say which paragraph the segment is in";
                    return null;
                }
                var puId = pu.ParagraphUnitId;
                var segNode = Call(side, "GetSegment", puId, pair.Properties.Id);
                if (segNode == null)
                {
                    why = "Studio could not find the segment in the open document";
                    return null;
                }

                Found byEquals = null, byContent = null;
                foreach (var node in CommentNodes(segNode, 0))
                {
                    var marker = Prop(node, "CommentMarker") as ICommentMarker;
                    var props = marker?.Comments;
                    for (int i = 0; i < (props?.Count ?? 0); i++)
                    {
                        var c = props.GetItem(i);
                        if (c == null) continue;
                        if (ReferenceEquals(c, shown.Comment))
                            return new Found { Node = node, Marker = marker, Comment = c };
                        if (byEquals == null && c.Equals(shown.Comment))
                            byEquals = new Found { Node = node, Marker = marker, Comment = c };
                        if (byContent == null && c.Severity == shown.Severity
                            && string.Equals(c.Author, shown.Author, StringComparison.Ordinal)
                            && string.Equals(c.Text ?? "", shown.Text ?? "", StringComparison.Ordinal))
                            byContent = new Found { Node = node, Marker = marker, Comment = c };
                    }
                }
                var found = byEquals ?? byContent;
                if (found == null) why = "the comment is no longer in this segment";
                return found;
            }
            catch (Exception ex)
            {
                why = "Studio's comments could not be read: " + Inner(ex).Message;
                return null;
            }
        }

        /// <summary>Every comment container node at or below <paramref name="node"/>, depth-first.</summary>
        private static IEnumerable<object> CommentNodes(object node, int depth)
        {
            if (node == null || depth > 64) yield break;
            if (HasProp(node, "CommentMarker")) yield return node;
            if (node is IEnumerable children && !(node is string))
                foreach (var child in children.Cast<object>().ToList())
                    foreach (var n in CommentNodes(child, depth + 1))
                        yield return n;
        }

        /// <summary>Changes the text and severity of the found comment.</summary>
        public static string Update(IStudioDocument doc, Found f, string text, Severity severity, bool isRange)
        {
            var oldText = f.Comment.Text;
            var oldSeverity = f.Comment.Severity;
            var why = Apply(doc, f, isRange ? "UpdateRangeComment" : "UpdateSegmentComment", () =>
            {
                var props = doc.PropertiesFactory.CreateCommentProperties();
                for (int i = 0; i < f.Marker.Comments.Count; i++)
                {
                    var c = f.Marker.Comments.GetItem(i);
                    if (ReferenceEquals(c, f.Comment))
                    {
                        // In place, then handed back in a fresh set - exactly what
                        // Studio's own UpdateCommentOnSegment does.
                        c.Text = text;
                        c.Severity = severity;
                    }
                    props.Add(c);
                }
                return props;
            });
            if (why != null)
            {
                // Studio refused after the comment object was changed: put it back,
                // so what the editor shows and what the file holds still agree.
                try { f.Comment.Text = oldText; f.Comment.Severity = oldSeverity; } catch { }
            }
            return why;
        }

        /// <summary>
        /// Removes the found comment. The last comment on a container takes the
        /// container with it (DeleteCommentNode), so no empty highlight is left.
        /// </summary>
        public static string Delete(IStudioDocument doc, Found f, bool isRange)
        {
            int others = 0;
            for (int i = 0; i < f.Marker.Comments.Count; i++)
                if (!ReferenceEquals(f.Marker.Comments.GetItem(i), f.Comment)) others++;
            if (others == 0) return Apply(doc, f, "DeleteCommentNode", null);
            return Apply(doc, f, isRange ? "UpdateRangeComment" : "UpdateSegmentComment", () =>
            {
                var props = doc.PropertiesFactory.CreateCommentProperties();
                for (int i = 0; i < f.Marker.Comments.Count; i++)
                {
                    var c = f.Marker.Comments.GetItem(i);
                    if (!ReferenceEquals(c, f.Comment)) props.Add(c);
                }
                return props;
            });
        }

        /// <summary>
        /// Whether Studio itself calls this container a whole-segment comment
        /// (its ICommentUtilityService), or null when that cannot be asked.
        /// </summary>
        public static bool? IsSegmentContainer(IStudioDocument doc, Found f)
        {
            try
            {
                var field = doc.GetType().GetField("_commentUtilityService", BindingFlags.Instance | BindingFlags.NonPublic);
                var service = field?.GetValue(doc);
                if (service == null) return null;
                return Call(service, "IsSegmentCommentContainer", f.Node) as bool?;
            }
            catch { return null; }
        }

        /// <param name="buildProps">Builds the new comment set, run only once
        /// every check has passed; null for DeleteCommentNode.</param>
        private static string Apply(IStudioDocument doc, Found f, string method, Func<ICommentProperties> buildProps)
        {
            var internalDoc = Prop(doc, "InternalDocument");
            if (internalDoc == null) return "this Studio version does not let Supervertaler change comments";

            // Studio switches Track Changes off around its own comment edits. If it
            // cannot be switched off here and is known to be ON, refuse: a false
            // tracked change is worse than an edit left to Studio's own pane.
            var suspension = TrackingSuspension.TurnOff(doc);
            if (suspension == null && TrackingSuspension.IsTracking(doc) == true)
                return "Track Changes could not be paused for the edit; use Studio's Comments pane for this one";
            try
            {
                if (buildProps == null) Call(internalDoc, method, f.Node);
                else Call(internalDoc, method, f.Node, buildProps());
                return null;
            }
            catch (Exception ex)
            {
                return Inner(ex).Message;
            }
            finally
            {
                suspension?.Dispose();
            }
        }

        // ── Reflection by name, on the object's class and its interfaces ──
        // Studio's classes are internal and may implement these interfaces
        // explicitly, so a lookup on the class alone can miss them.

        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static IEnumerable<Type> TypesOf(object o)
        {
            var t = o.GetType();
            for (var b = t; b != null; b = b.BaseType) yield return b;
            foreach (var i in t.GetInterfaces()) yield return i;
        }

        private static bool HasProp(object o, string name)
        {
            foreach (var t in TypesOf(o))
                if (t.GetProperty(name, Inst | BindingFlags.DeclaredOnly) != null) return true;
            return false;
        }

        internal static object Prop(object o, string name)
        {
            if (o == null) return null;
            foreach (var t in TypesOf(o))
            {
                var p = t.GetProperty(name, Inst | BindingFlags.DeclaredOnly);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
            }
            return null;
        }

        private static object Call(object o, string name, params object[] args)
        {
            foreach (var t in TypesOf(o))
                foreach (var m in t.GetMethods(Inst | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != name) continue;
                    var ps = m.GetParameters();
                    // Optional trailing parameters (ClearTargetSegment-style) are not used here.
                    if (ps.Length != args.Length) continue;
                    bool fits = true;
                    for (int i = 0; i < ps.Length && fits; i++)
                        fits = args[i] == null ? !ps[i].ParameterType.IsValueType : ps[i].ParameterType.IsInstanceOfType(args[i]);
                    if (fits) return m.Invoke(o, args);
                }
            throw new MissingMethodException(o.GetType().Name, name);
        }

        private static Exception Inner(Exception ex) =>
            ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
    }
}
