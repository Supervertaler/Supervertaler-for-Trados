using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// The Matches tab of the Supervertaler Assistant (217): TermLens, EverTM Matches and the active segment's
    /// comments in one pane, one above the other, so the right-hand side of Studio is not split between panes.
    ///
    /// <para><b>What it holds.</b> Not copies: the one TermLens panel, the one EverTM Matches control and
    /// TermLens's own comment strip are moved in here (<see cref="MatchesTab"/>). This control only gives each a
    /// box with a title bar and puts dividers between them. It knows nothing about terms, matches or comments.
    /// TermLens's box has no title bar of its own: TermLens's header, with its bold "TermLens", is the title
    /// bar, and the box's menu arrow sits at that header's right-hand end.</para>
    ///
    /// <para><b>Layout.</b> One TableLayoutPanel column of five rows: box, divider, box, divider, box. A box's row
    /// is a percentage (its share in <see cref="MatchesTabLayout"/>), so the boxes keep their proportions at any
    /// pane height and any display scaling. The comments box folds to its title bar while the segment has no
    /// comments, and comes back at the share it had. A divider is dragged with the mouse; a box moves up or down
    /// from the menu on its title bar (the ▾ button, or a right-click).</para>
    ///
    /// <para><b>State.</b> The layout (order and shares), which is also what is saved, and the drag in progress.
    /// Saved through <see cref="LayoutSaved"/> when a drag ends or a box is moved, never while dragging.</para>
    ///
    /// <para><b>Scale.</b> Three boxes, two dividers: nothing here grows with the document or the termbase.</para>
    /// </summary>
    public sealed class MatchesTabControl : UserControl
    {
        sealed class Box
        {
            public string Key;
            public string Name;
            public Panel Panel;            // the whole box: title bar above, content below
            public Control Bar;            // the title bar; for TermLens, TermLens's own header inside Content
            public Label Title;
            public Button Menu;
            public Control Content;
        }

        readonly TableLayoutPanel _table;
        readonly Dictionary<string, Box> _boxes = new Dictionary<string, Box>();
        readonly Panel[] _dividers = new Panel[2];
        readonly CommentStrip _comments;
        readonly ToolTip _tips = new ToolTip();
        MatchesTabLayout _layout;

        // The drag in progress: which divider, the two boxes it resizes and their heights when it began.
        int _dragging = -1;
        string _dragUpper, _dragLower;
        int _dragUpperHeight, _dragLowerHeight, _dragStartY;

        /// <summary>The layout changed for good (a drag ended, a box moved): the string to save.</summary>
        public event Action<string> LayoutSaved;

        /// <param name="savedLayout">The saved layout, or null. A damaged one gives the default layout.</param>
        public MatchesTabControl(MainPanelControl termLens, Control everTm, CommentStrip comments, string savedLayout)
        {
            if (termLens == null) throw new ArgumentNullException(nameof(termLens));
            if (everTm == null) throw new ArgumentNullException(nameof(everTm));
            if (comments == null) throw new ArgumentNullException(nameof(comments));

            _layout = MatchesTabLayout.Parse(savedLayout, out bool damaged);
            LayoutWasDamaged = damaged;
            _comments = comments;

            AutoScaleMode = AutoScaleMode.None;   // sized through UiScale, like the Assistant it sits in
            BackColor = Color.White;
            Font = new Font("Segoe UI", UiScale.FontSize(8f));

            _table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Color.White,
            };
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 5; i++) _table.RowStyles.Add(new RowStyle(SizeType.Absolute, 0f));

            AddTermLensBox(termLens);
            AddBox(MatchesTabLayout.EverTm, "EverTM Matches", everTm);
            AddBox(MatchesTabLayout.Comments, "Comments", comments);
            for (int i = 0; i < _dividers.Length; i++) _dividers[i] = AddDivider(i);

            Controls.Add(_table);
            _comments.CommentsChanged += OnCommentsChanged;
            Disposed += (s, e) =>
            {
                _comments.CommentsChanged -= OnCommentsChanged;
                // TermLens may live on in its own pane (the tab could not be set up): without the arrow, as there.
                try { if (!termLens.IsDisposed) termLens.HideBoxMenu(); } catch { }
                _tips.Dispose();
            };
            ApplyLayout();
        }

        /// <summary>The saved layout could not be read and the default was used instead.</summary>
        public bool LayoutWasDamaged { get; }

        /// <summary>The layout as it would be saved now.</summary>
        public string CurrentLayout => _layout.Serialize();

        /// <summary>The boxes' keys, top to bottom.</summary>
        public IReadOnlyList<string> BoxOrder => _layout.Order;

        /// <summary>Whether a box shows only its title bar (the comments box, while the segment has no comments).</summary>
        public bool IsFolded(string box) => box == MatchesTabLayout.Comments && _comments.CommentCount == 0;

        // ---- building ----

        /// <summary>TermLens's box: no title bar of its own, TermLens's header is the title bar.</summary>
        void AddTermLensBox(MainPanelControl termLens)
        {
            var box = new Box { Key = MatchesTabLayout.TermLens, Name = "TermLens", Content = termLens };
            box.Bar = termLens.HeaderBar;
            box.Title = termLens.HeaderTitle;
            box.Menu = termLens.ShowBoxMenu((at, where) => ShowMoveMenu(box, at, where), _tips);

            box.Panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
            termLens.Dock = DockStyle.Fill;
            box.Panel.Controls.Add(termLens);

            _boxes[box.Key] = box;
            _table.Controls.Add(box.Panel, 0, 0);
        }

        void AddBox(string key, string name, Control content)
        {
            var box = new Box { Key = key, Name = name, Content = content };

            box.Title = new Label
            {
                Text = name,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Color.FromArgb(70, 70, 70),
                Margin = new Padding(UiScale.Pixels(4), UiScale.Pixels(2), 0, UiScale.Pixels(2)),
            };
            box.Menu = new Button
            {
                Text = "\u25BE",   // ▾
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(90, 90, 90),
                BackColor = Color.Transparent,
                TabStop = false,
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Right,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            box.Menu.FlatAppearance.BorderSize = 0;
            box.Menu.FlatAppearance.MouseOverBackColor = Color.FromArgb(215, 215, 215);
            _tips.SetToolTip(box.Menu, "Move this box up or down");

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.FromArgb(238, 238, 238),
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bar.Controls.Add(box.Title, 0, 0);
            bar.Controls.Add(box.Menu, 1, 0);
            box.Bar = bar;

            Action menu = () => ShowMoveMenu(box, box.Menu, new Point(0, box.Menu.Height));
            box.Menu.Click += (s, e) => menu();
            ClickThrough.Attach(box.Menu, menu);   // Studio 2026 eats a pane's first click
            MouseEventHandler rightClick = (s, e) =>
            {
                if (e.Button == MouseButtons.Right) ShowMoveMenu(box, (Control)s, e.Location);
            };
            box.Bar.MouseUp += rightClick;
            box.Title.MouseUp += rightClick;

            box.Panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
            content.Dock = DockStyle.Fill;
            box.Panel.Controls.Add(content);
            box.Panel.Controls.Add(box.Bar);
            content.BringToFront();   // the Fill control must be frontmost to be docked last

            _boxes[key] = box;
            _table.Controls.Add(box.Panel, 0, 0);
        }

        Panel AddDivider(int index)
        {
            var d = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                BackColor = Color.FromArgb(205, 205, 205),
                Cursor = Cursors.HSplit,
            };
            _tips.SetToolTip(d, "Drag to resize");
            d.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) BeginDrag(index, Control.MousePosition.Y); };
            d.MouseMove += (s, e) => { if (_dragging == index) DragTo(Control.MousePosition.Y); };
            d.MouseUp += (s, e) => { if (_dragging == index) EndDrag(); };
            // The mouse was taken away mid-drag (Alt+Tab, a dialogue): the drag ends where it was, and is saved.
            d.MouseCaptureChanged += (s, e) => { if (_dragging == index && !d.Capture) EndDrag(); };
            _table.Controls.Add(d, 0, 2 * index + 1);
            return d;
        }

        // ---- layout ----

        /// <summary>
        /// Puts the boxes in their rows and gives each row its size: a percentage for an open box, its title bar's
        /// height for the folded comments box, a few pixels for a divider in use and nothing for one that is not.
        /// </summary>
        void ApplyLayout()
        {
            _table.SuspendLayout();
            try
            {
                var order = _layout.Order;
                for (int i = 0; i < order.Count; i++)
                {
                    var box = _boxes[order[i]];
                    bool folded = IsFolded(box.Key);
                    box.Content.Visible = !folded;
                    _table.SetRow(box.Panel, 2 * i);
                    _table.RowStyles[2 * i] = folded
                        ? new RowStyle(SizeType.Absolute, box.Bar.GetPreferredSize(Size.Empty).Height)
                        : new RowStyle(SizeType.Percent, (float)(_layout.Share(box.Key) * 100));
                    if (box.Key == MatchesTabLayout.Comments)
                        box.Title.Text = folded ? "Comments \u2013 none on this segment"
                            : "Comments (" + _comments.CommentCount + ")";
                }
                for (int i = 0; i < _dividers.Length; i++)
                {
                    bool used = DividerBoxes(i, out _, out _);
                    _dividers[i].Visible = used;
                    _table.RowStyles[2 * i + 1] = new RowStyle(SizeType.Absolute, used ? UiScale.Pixels(5) : 0);
                }
            }
            finally
            {
                _table.ResumeLayout(true);
            }
        }

        /// <summary>
        /// The two boxes divider <paramref name="index"/> resizes: the box right above it and the nearest open box
        /// below it. False when the box above is folded or no open box follows: that divider is not shown (with the
        /// comments box folded in the middle, the divider above it resizes the two boxes around it).
        /// </summary>
        bool DividerBoxes(int index, out string upper, out string lower)
        {
            upper = lower = null;
            var order = _layout.Order;
            if (index < 0 || index + 1 >= order.Count || IsFolded(order[index])) return false;
            for (int i = index + 1; i < order.Count; i++)
                if (!IsFolded(order[i])) { upper = order[index]; lower = order[i]; return true; }
            return false;
        }

        void OnCommentsChanged()
        {
            // The first comment opens the box, the last one gone folds it; in between only the count changes.
            if (_dragging >= 0) EndDrag();
            ApplyLayout();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_table != null) ApplyLayout();   // a folded box is as tall as its title bar
        }

        // ---- dragging a divider ----

        /// <summary>Starts dragging divider <paramref name="index"/> with the mouse at screen height <paramref name="y"/>.</summary>
        internal bool BeginDrag(int index, int y)
        {
            if (!DividerBoxes(index, out _dragUpper, out _dragLower)) return false;
            _dragging = index;
            _dragUpperHeight = _boxes[_dragUpper].Panel.Height;
            _dragLowerHeight = _boxes[_dragLower].Panel.Height;
            _dragStartY = y;
            return true;
        }

        /// <summary>The mouse is now at screen height <paramref name="y"/>: the two boxes share their height anew.</summary>
        internal void DragTo(int y)
        {
            if (_dragging < 0) return;
            int total = _dragUpperHeight + _dragLowerHeight;
            // Each box keeps its title bar and a little of its content in view.
            int least = Math.Max(_boxes[_dragUpper].Bar.Height, _boxes[_dragLower].Bar.Height) + UiScale.Pixels(20);
            if (total < 2 * least) return;   // the pane is too short to have anything to give
            int upper = Math.Max(least, Math.Min(total - least, _dragUpperHeight + (y - _dragStartY)));
            _layout.Resize(_dragUpper, _dragLower, upper / (double)total);
            _table.SuspendLayout();
            _table.RowStyles[2 * _layout.IndexOf(_dragUpper)] = new RowStyle(SizeType.Percent, (float)(_layout.Share(_dragUpper) * 100));
            _table.RowStyles[2 * _layout.IndexOf(_dragLower)] = new RowStyle(SizeType.Percent, (float)(_layout.Share(_dragLower) * 100));
            _table.ResumeLayout(true);
        }

        /// <summary>Ends the drag and saves the layout.</summary>
        internal void EndDrag()
        {
            if (_dragging < 0) return;
            _dragging = -1;
            Save();
        }

        // ---- moving a box ----

        void ShowMoveMenu(Box box, Control at, Point where)
        {
            var menu = new ContextMenuStrip();
            menu.Closed += (s, e) => BeginInvokeIfAlive(menu.Dispose);
            var up = menu.Items.Add("Move up", null, (s, e) => MoveBox(box.Key, -1));
            var down = menu.Items.Add("Move down", null, (s, e) => MoveBox(box.Key, +1));
            up.Enabled = _layout.CanMove(box.Key, -1);
            down.Enabled = _layout.CanMove(box.Key, +1);
            menu.Show(at, where);
        }

        void BeginInvokeIfAlive(Action action)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); else action(); } catch { }
        }

        /// <summary>Swaps a box with the one above (-1) or below (+1) it, and saves. False at the top or bottom.</summary>
        public bool MoveBox(string box, int delta)
        {
            if (_dragging >= 0) EndDrag();
            if (!_layout.Move(box, delta)) return false;
            ApplyLayout();
            Save();
            return true;
        }

        void Save()
        {
            try { LayoutSaved?.Invoke(_layout.Serialize()); }
            catch (Exception ex)
            {
                // A layout that cannot be saved is still the layout on screen; next session starts from the old one.
                try { DiagnosticLog.WriteAlways("Matches", "The Matches tab's layout could not be saved: " + ex.Message); } catch { }
            }
        }
    }
}
