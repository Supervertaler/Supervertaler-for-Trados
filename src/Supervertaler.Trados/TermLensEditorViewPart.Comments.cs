using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados
{
    /// <summary>
    /// 211: the active segment's Studio comments at the bottom of TermLens - shown
    /// in the pane and the popup, edited from the pane. Reading is in
    /// Core/SegmentComments, the cards in Controls/CommentStrip.
    /// </summary>
    public partial class TermLensEditorViewPart
    {
        // Re-reads the active segment's comments once a second while the pane is
        // visible, so a comment added, edited or deleted in Studio's own Comments
        // pane, by an MCP tool or by the AI shows up without moving. One segment's
        // markup per tick; the strip redraws only when what it shows changed.
        private Timer _commentRefreshTimer;

        private void WireComments()
        {
            var c = _control.Value;
            c.CommentEditRequested -= OnCommentEditRequested;
            c.CommentEditRequested += OnCommentEditRequested;
            c.CommentDeleteRequested -= OnCommentDeleteRequested;
            c.CommentDeleteRequested += OnCommentDeleteRequested;
            c.CommentAddRequested -= OnCommentAddRequested;
            c.CommentAddRequested += OnCommentAddRequested;

            if (_commentRefreshTimer == null)
            {
                _commentRefreshTimer = new Timer { Interval = 1000 };
                _commentRefreshTimer.Tick += (s, e) => RefreshCommentsIfVisible();
                _commentRefreshTimer.Start();
            }
        }

        private void UnwireComments()
        {
            if (_commentRefreshTimer != null)
            {
                _commentRefreshTimer.Stop();
                _commentRefreshTimer.Dispose();
                _commentRefreshTimer = null;
            }
            if (_control.IsValueCreated)
            {
                _control.Value.CommentEditRequested -= OnCommentEditRequested;
                _control.Value.CommentDeleteRequested -= OnCommentDeleteRequested;
                _control.Value.CommentAddRequested -= OnCommentAddRequested;
            }
        }

        /// <summary>
        /// The comments on the active segment, timed. A read over 5 ms is written to
        /// the diagnostic log, so a slow file shows up there rather than as a
        /// sluggish editor nobody can explain.
        /// </summary>
        internal List<SegmentComment> ReadActiveComments()
        {
            var pair = _activeDocument?.ActiveSegmentPair;
            if (pair == null) return new List<SegmentComment>();
            var sw = Stopwatch.StartNew();
            var list = SegmentComments.Read(pair);
            sw.Stop();
            if (sw.Elapsed.TotalMilliseconds > 5)
                DiagnosticLog.Log("Comments", $"reading {list.Count} comment(s) took {sw.Elapsed.TotalMilliseconds:0.0} ms");
            return list;
        }

        /// <summary>Called by RenderActiveSegment on every segment move (UI thread).</summary>
        private void RenderActiveComments()
        {
            try
            {
                _control.Value.UpdateComments(ReadActiveComments(), _activeDocument != null);
            }
            catch (Exception ex)
            {
                // Never let comments break the terms: no strip for this segment.
                try { _control.Value.UpdateComments(null, _activeDocument != null); } catch { }
                DiagnosticLog.Log("Comments", "render failed: " + ex.Message);
            }
        }

        private void RefreshCommentsIfVisible()
        {
            try
            {
                if (!_control.IsValueCreated) return;
                var c = _control.Value;
                if (c.IsDisposed || !c.IsHandleCreated || !c.Visible || c.FindForm() == null) return;
                if (_activeDocument == null)
                {
                    if (c.CommentCount > 0) c.UpdateComments(null, false);
                    return;
                }
                RenderActiveComments();
            }
            catch { }
        }

        private Form OwnerForm()
        {
            try { return _control.Value.FindForm(); } catch { return null; }
        }

        private void OnCommentEditRequested(object sender, SegmentComment comment)
        {
            if (comment == null) return;
            var what = Describe(comment);
            using (var dlg = new CommentEditDialog("Edit comment", what, comment.Text, comment.Severity, _control.Value.Font))
            {
                while (dlg.ShowDialog(OwnerForm()) == DialogResult.OK)
                {
                    var why = SegmentComments.Update(_activeDocument, comment, dlg.CommentText, dlg.CommentSeverity);
                    if (why == null) break;
                    if (IsStale(why)) { MessageBox.Show(OwnerForm(), why, "Edit comment", MessageBoxButtons.OK, MessageBoxIcon.Information); break; }
                    dlg.ShowError(why);
                }
            }
            RenderActiveComments();
        }

        private void OnCommentDeleteRequested(object sender, SegmentComment comment)
        {
            if (comment == null) return;
            var preview = comment.Text.Length > 200 ? comment.Text.Substring(0, 199) + "…" : comment.Text;
            if (MessageBox.Show(OwnerForm(), "Delete this comment?\n\n" + preview, "Delete comment",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            var why = SegmentComments.Delete(_activeDocument, comment);
            if (why != null)
                MessageBox.Show(OwnerForm(), why, "Delete comment", MessageBoxButtons.OK,
                    IsStale(why) ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RenderActiveComments();
        }

        private void OnCommentAddRequested(object sender, EventArgs e)
        {
            var doc = _activeDocument;
            if (doc?.ActiveSegmentPair == null)
            {
                MessageBox.Show(OwnerForm(), "Open a document and click in a segment first.", "Add comment",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Decided before the window opens: typing in it does not change the
            // editor's selection, and the user sees which it will be.
            bool onSelection = SegmentComments.HasTargetSelection(doc);
            string what;
            if (onSelection)
            {
                string words = "";
                try { words = doc.Selection.Target.ToString(); } catch { }
                what = "On the selected target words: “" + (words.Length > 80 ? words.Substring(0, 79) + "…" : words) + "”";
            }
            else what = "On the whole segment (select target words first to comment on them only).";

            using (var dlg = new CommentEditDialog("Add comment", what, "", Severity.Low, _control.Value.Font))
            {
                while (dlg.ShowDialog(OwnerForm()) == DialogResult.OK)
                {
                    var why = SegmentComments.Add(doc, dlg.CommentText, dlg.CommentSeverity, onSelection);
                    if (why == null) break;
                    dlg.ShowError(why);
                }
            }
            RenderActiveComments();
        }

        private static bool IsStale(string why) =>
            why != null && (why.Contains("in the meantime") || why.Contains("another segment"));

        private static string Describe(SegmentComment c)
        {
            var side = c.OnSource ? "source" : "target";
            return c.IsRange
                ? "On the " + side + " words “" + (c.On.Length > 80 ? c.On.Substring(0, 79) + "…" : c.On) + "”"
                : "On the whole " + side + " segment.";
        }
    }
}
