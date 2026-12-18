using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// The active segment's Studio comments as a row of cards, at the bottom of the
    /// TermLens pane (editable: scrolls sideways, edit / delete / add) and of the
    /// TermLens popup (read-only: cards wrap, because the popup closes as soon as the
    /// mouse moves and so can never be scrolled).
    ///
    /// <para>With no comments the strip is hidden and takes no space at all.</para>
    /// </summary>
    public class CommentStrip : Panel
    {
        private readonly bool _editable;
        private readonly FlowLayoutPanel _flow;
        private readonly ToolTip _tip = new ToolTip { AutoPopDelay = 30000, InitialDelay = 400, ReshowDelay = 100 };
        private List<SegmentComment> _comments = new List<SegmentComment>();
        private string _fingerprint = "";
        private static long _lastAdd;

        // Popup: the width to lay the cards out at, given by the popup before its
        // own layout has run (until then a docked control's Width is not yet the
        // width it will have). 0: use Width, as the pane does.
        private int _layoutWidth;
        private int LayoutWidth => _layoutWidth > 0 ? _layoutWidth : Width;

        /// <summary>Pane only: the user asked to edit, delete or add.</summary>
        public event Action<SegmentComment> EditRequested;
        public event Action<SegmentComment> DeleteRequested;
        public event Action AddRequested;

        /// <summary>Most lines of comment text a card shows before "…".</summary>
        public int MaxLines { get; set; }

        /// <summary>Pane only: the strip never grows taller than this (0 = no limit).
        /// Cards drop to fewer lines, down to 2, to stay within it.</summary>
        public int MaxStripHeight { get; set; }

        public int CommentCount => _comments.Count;

        /// <summary>The comments shown changed (217: the Matches tab folds its comments box away with none).</summary>
        public event Action CommentsChanged;

        private bool _hostSized;

        /// <summary>
        /// 217, the Matches tab's comments box: the host decides the strip's size, not the strip. The cards wrap
        /// and scroll down instead of sideways, and with no comments the strip is merely empty (its box folds).
        /// </summary>
        public bool HostSized
        {
            get => _hostSized;
            set
            {
                if (_hostSized == value) return;
                _hostSized = value;
                _flow.WrapContents = value || !_editable;
                if (value) { Visible = true; }
                Rebuild();
            }
        }

        private int _hostSizedWidth;

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            // The cards are as wide as the box: lay them out again when its width changes (a few cards).
            if (_hostSized && _comments.Count > 0 && Width != _hostSizedWidth) Rebuild();
        }

        public CommentStrip(bool editable)
        {
            _editable = editable;
            MaxLines = editable ? 6 : 8;
            Dock = DockStyle.Bottom;
            BackColor = Color.White;
            Padding = new Padding(UiScale.Pixels(4), UiScale.Pixels(5), UiScale.Pixels(4), UiScale.Pixels(2));
            Visible = false;
            Height = 0;

            _flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = !editable,
                AutoScroll = editable,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.White,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            Controls.Add(_flow);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(225, 225, 225)))
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }

        /// <summary>
        /// Shows these comments. Returns true when anything visible changed; a
        /// refresh that finds the same comments costs no redraw.
        /// </summary>
        public bool SetComments(List<SegmentComment> comments, bool force = false)
        {
            comments = comments ?? new List<SegmentComment>();
            var fp = SegmentComments.Fingerprint(comments) + "#" + (comments.Count > 0 ? comments[0].SegmentKey : "");
            if (!force && fp == _fingerprint) return false;
            _fingerprint = fp;
            _comments = comments;
            Rebuild();
            CommentsChanged?.Invoke();
            return true;
        }

        /// <summary>Lays the cards out again, e.g. after a font or size change.</summary>
        public void Relayout() => Rebuild();

        private void Rebuild()
        {
            _flow.SuspendLayout();
            try
            {
                var old = new List<Control>();
                foreach (Control c in _flow.Controls) old.Add(c);
                _flow.Controls.Clear();
                foreach (var c in old) { _tip.SetToolTip(c, null); c.Dispose(); }

                _hostSizedWidth = Width;
                if (_comments.Count == 0)
                {
                    if (_hostSized) return;
                    Visible = false;
                    Height = 0;
                    return;
                }

                int cardWidth = CardWidth();
                int lines = MaxLines;
                List<CommentCard> cards;
                while (true)
                {
                    cards = new List<CommentCard>();
                    foreach (var c in _comments)
                        cards.Add(new CommentCard(c, Font, cardWidth, lines, _editable));
                    int tallest = 0;
                    foreach (var k in cards) tallest = Math.Max(tallest, k.Height);
                    if (!_editable || _hostSized || MaxStripHeight <= 0 || lines <= 2
                        || StripHeightFor(tallest, cards) <= MaxStripHeight) break;
                    foreach (var k in cards) k.Dispose();
                    lines--;
                }

                foreach (var card in cards)
                {
                    var captured = card;
                    if (_editable)
                    {
                        card.EditClicked += () => EditRequested?.Invoke(captured.Comment);
                        card.DeleteClicked += () => DeleteRequested?.Invoke(captured.Comment);
                    }
                    if (card.Truncated || card.HeaderTruncated) _tip.SetToolTip(card, card.FullDescription());
                    _flow.Controls.Add(card);
                }

                if (_editable)
                {
                    var add = new Label
                    {
                        Text = "+ Add comment",
                        AutoSize = true,
                        ForeColor = Color.FromArgb(70, 110, 170),
                        Font = new Font(Font.FontFamily, Math.Max(7f, Font.Size - 1f)),
                        Cursor = Cursors.Hand,
                        Margin = new Padding(UiScale.Pixels(6), UiScale.Pixels(8), UiScale.Pixels(6), 0)
                    };
                    Action fire = () => { if (CommentCard.Debounce(ref _lastAdd)) AddRequested?.Invoke(); };
                    add.Click += (s, e) => fire();
                    ClickThrough.Attach(add, fire);
                    _tip.SetToolTip(add, "Add a comment: on the selected target words, or on the whole segment");
                    _flow.Controls.Add(add);
                }

                int maxCard = 0;
                foreach (var k in cards) maxCard = Math.Max(maxCard, k.Height);
                if (!_hostSized)
                {
                    Height = _editable ? StripHeightFor(maxCard, cards) : WrappedHeight();
                    Visible = true;
                }
            }
            finally
            {
                _flow.ResumeLayout(true);
            }
        }

        private int CardWidth()
        {
            // Wide enough for about 40 characters at the pane's font, so three or
            // four fit side by side in a normal pane.
            float scale = Math.Max(0.8f, Font.Size / 9f);
            int w = (int)(UiScale.Pixels(280) * scale);
            int avail = LayoutWidth - Padding.Horizontal - UiScale.Pixels(12);
            if (avail > UiScale.Pixels(160)) w = Math.Min(w, avail);
            return Math.Max(UiScale.Pixels(160), w);
        }

        private int StripHeightFor(int tallestCard, List<CommentCard> cards)
        {
            int total = 0;
            foreach (var k in cards) total += k.Width + k.Margin.Horizontal;
            total += UiScale.Pixels(110); // the "+ Add comment" link
            bool scrolls = total > LayoutWidth - Padding.Horizontal;
            return tallestCard + UiScale.Pixels(6) + Padding.Vertical
                   + (scrolls ? SystemInformation.HorizontalScrollBarHeight : 0);
        }

        private int WrappedHeight()
        {
            var pref = _flow.GetPreferredSize(new Size(Math.Max(1, LayoutWidth - Padding.Horizontal), int.MaxValue));
            return pref.Height + Padding.Vertical;
        }

        /// <summary>Popup: the height the cards need at this width, wrapped.</summary>
        public int PreferredHeightAt(int width)
        {
            if (_comments.Count == 0) return 0;
            _layoutWidth = width;
            Rebuild();
            return Height;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_comments.Count > 0) Rebuild();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>One comment card: a coloured severity bar, a header line (severity,
    /// side, the commented words), the text (clamped), and author and date.</summary>
    internal sealed class CommentCard : Control
    {
        public readonly SegmentComment Comment;
        public event Action EditClicked;
        public event Action DeleteClicked;
        public bool Truncated { get; private set; }
        public bool HeaderTruncated { get; private set; }

        private readonly bool _editable;
        private readonly int _lines;
        private readonly Font _bodyFont, _smallFont, _headFont;
        private Rectangle _editRect, _deleteRect, _textRect;
        private int _hover; // 0 none, 1 edit, 2 delete
        private string _header, _footer;
        private int _pad, _bar;

        private const TextFormatFlags BodyFlags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
            | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        public static Color SeverityColor(Severity s)
        {
            switch (s)
            {
                case Severity.High: return Color.FromArgb(200, 50, 45);
                case Severity.Medium: return Color.FromArgb(215, 135, 20);
                default: return Color.FromArgb(95, 125, 160);
            }
        }

        public CommentCard(SegmentComment comment, Font baseFont, int width, int maxLines, bool editable)
        {
            Comment = comment;
            _editable = editable;
            _lines = Math.Max(2, maxLines);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Margin = new Padding(UiScale.Pixels(3), UiScale.Pixels(2), UiScale.Pixels(3), UiScale.Pixels(2));
            _bodyFont = new Font(baseFont.FontFamily, baseFont.Size, FontStyle.Regular);
            _smallFont = new Font(baseFont.FontFamily, Math.Max(7f, baseFont.Size - 1.5f), FontStyle.Regular);
            _headFont = new Font(baseFont.FontFamily, Math.Max(7f, baseFont.Size - 1f), FontStyle.Bold);
            _pad = UiScale.Pixels(7);
            _bar = UiScale.Pixels(4);
            Cursor = editable ? Cursors.Hand : Cursors.Default;

            _header = BuildHeader(comment);
            _footer = BuildFooter(comment);
            Width = width;
            Height = Measure(width);
        }

        public static string BuildHeader(SegmentComment c)
        {
            var s = c.SeverityLabel.ToUpperInvariant() + " · " + (c.OnSource ? "Source" : "Target");
            if (c.IsRange && !string.IsNullOrEmpty(c.On))
                s += " · on “" + Shorten(c.On, 60) + "”";
            return s;
        }

        public static string BuildFooter(SegmentComment c)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(c.Author)) parts.Add(c.Author);
            if (c.Date.HasValue) parts.Add(c.Date.Value.ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            if (c.Version != null && c.Version != "1.0") parts.Add("version " + c.Version);
            // Studio keeps a comment's versions together on the same words
            // (IDocumentComment.VersionCount); each version is a card.
            if (c.GroupSize > 1) parts.Add("version " + c.PositionInGroup + " of " + c.GroupSize);
            return string.Join(" · ", parts);
        }

        private static string Shorten(string s, int max)
        {
            s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ');
            return s.Length <= max ? s : s.Substring(0, max - 1).TrimEnd() + "…";
        }

        public string FullDescription()
        {
            var head = Comment.SeverityLabel + " · " + (Comment.OnSource ? "Source" : "Target");
            if (Comment.IsRange) head += " · on “" + Comment.On + "”";
            return head + "\n\n" + Comment.Text + (string.IsNullOrEmpty(_footer) ? "" : "\n\n" + _footer);
        }

        private int TextWidth(int width) => width - _bar - 2 * _pad;

        private int Measure(int width)
        {
            int tw = Math.Max(20, TextWidth(width));
            int lineH = _bodyFont.Height;
            var full = TextRenderer.MeasureText(Comment.Text.Length == 0 ? " " : Comment.Text, _bodyFont,
                new Size(tw, int.MaxValue), BodyFlags & ~TextFormatFlags.EndEllipsis);
            int lines = Math.Max(1, (full.Height + lineH - 1) / lineH);
            Truncated = lines > _lines;
            int textH = Math.Min(lines, _lines) * lineH;

            int headH = _headFont.Height;
            int footH = string.IsNullOrEmpty(_footer) ? 0 : _smallFont.Height + UiScale.Pixels(2);
            int buttons = _editable ? 2 * (_headFont.Height + UiScale.Pixels(4)) : 0;
            HeaderTruncated = TextRenderer.MeasureText(_header, _headFont).Width > tw - buttons;

            _textRect = new Rectangle(_bar + _pad, _pad + headH + UiScale.Pixels(3), tw, textH);
            return _pad + headH + UiScale.Pixels(3) + textH + UiScale.Pixels(3) + footH + _pad;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var color = SeverityColor(Comment.Severity);
            g.Clear(Color.White);
            using (var border = new Pen(Color.FromArgb(215, 215, 215)))
                g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(color))
                g.FillRectangle(b, 0, 0, _bar, Height);

            int x = _bar + _pad, tw = TextWidth(Width);
            int buttons = 0;
            if (_editable)
            {
                int bs = _headFont.Height + UiScale.Pixels(4);
                _deleteRect = new Rectangle(Width - _pad - bs + UiScale.Pixels(3), _pad - UiScale.Pixels(3), bs, bs);
                _editRect = new Rectangle(_deleteRect.Left - bs, _deleteRect.Top, bs, bs);
                buttons = 2 * bs;
                DrawButton(g, _editRect, "✎", _hover == 1);
                DrawButton(g, _deleteRect, "✕", _hover == 2);
            }
            TextRenderer.DrawText(g, _header, _headFont, new Rectangle(x, _pad, tw - buttons, _headFont.Height),
                color, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            if (Truncated && !_editable)
            {
                // Popup: the last line says where the rest is, since this popup can
                // be neither scrolled nor hovered.
                int lineH = _bodyFont.Height;
                var top = new Rectangle(_textRect.X, _textRect.Y, _textRect.Width, _textRect.Height - lineH);
                TextRenderer.DrawText(g, Comment.Text, _bodyFont, top, Color.FromArgb(30, 30, 30), BodyFlags);
                using (var italic = new Font(_smallFont, FontStyle.Italic))
                    TextRenderer.DrawText(g, "… full text in the TermLens pane", italic,
                        new Rectangle(_textRect.X, _textRect.Bottom - lineH, _textRect.Width, lineH),
                        Color.FromArgb(120, 120, 120), TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            else
            {
                TextRenderer.DrawText(g, Comment.Text, _bodyFont, _textRect, Color.FromArgb(30, 30, 30), BodyFlags);
            }

            if (!string.IsNullOrEmpty(_footer))
                TextRenderer.DrawText(g, _footer, _smallFont,
                    new Rectangle(x, _textRect.Bottom + UiScale.Pixels(3), tw, _smallFont.Height),
                    Color.FromArgb(120, 120, 120), TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        private void DrawButton(Graphics g, Rectangle r, string glyph, bool hot)
        {
            if (hot)
                using (var b = new SolidBrush(Color.FromArgb(228, 228, 228))) g.FillRectangle(b, r);
            TextRenderer.DrawText(g, glyph, _headFont, r, Color.FromArgb(90, 90, 90),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_editable) return;
            int h = _editRect.Contains(e.Location) ? 1 : _deleteRect.Contains(e.Location) ? 2 : 0;
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != 0) { _hover = 0; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left) Trigger(e.Location);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Studio 2026 eats the first click on an inactive pane (Core/ClickThrough).
            if (_editable) ClickThrough.Attach(this, () => Trigger(PointToClient(Cursor.Position)));
        }

        /// <summary>
        /// One click, one action. The ClickThrough rescue and the ordinary click
        /// can both arrive for the same press (focus taken on mouse-down, then the
        /// click); without this, Edit would open two windows, Delete ask twice.
        /// </summary>
        internal static bool Debounce(ref long lastTicks)
        {
            long now = Environment.TickCount;
            if (lastTicks != 0 && now - lastTicks < 600) return false;
            lastTicks = now;
            return true;
        }
        private static long _lastTrigger;

        private void Trigger(Point p)
        {
            if (!_editable || !Debounce(ref _lastTrigger)) return;
            if (_deleteRect.Contains(p)) DeleteClicked?.Invoke();
            else EditClicked?.Invoke();   // ✎ or anywhere else on the card
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bodyFont.Dispose();
                _smallFont.Dispose();
                _headFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
