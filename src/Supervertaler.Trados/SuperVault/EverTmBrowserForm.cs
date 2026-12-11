using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Core.SuperVault;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.SuperVault
{
    /// <summary>
    /// The EverTM browser: EverTM's translation units as a grid you can search, filter and sort, edit or delete a unit
    /// in, and export what it shows to TMX. Opened from the EverTM window ("Browse...") and from EverTM Matches >
    /// Options; one at a time, and Studio stays usable while it is open.
    ///
    /// Scale: the grid is virtual. A search or sort runs in SQLite on a background thread (<see cref="VaultBrowser"/>)
    /// and leaves only a list of unit ids; the grid reads the rows it draws, 200 at a time, and keeps at most a few
    /// thousand. Measured: about a second at 877,620 units, 2-12 s at 7 million. Typing again, or Stop, stops the run
    /// at once. Edit and Delete are the EverTM Matches pane's own (VaultLibrary.Edit / Remove): applied in the
    /// background, kept in step with the index, listed under Removed translations, undoable.
    /// </summary>
    internal sealed class EverTmBrowserForm : Form
    {
        /// <summary>Most rows Delete takes at once: each is its own removal, applied and indexed one by one.</summary>
        internal const int MaxDelete = 1000;
        const int PageSize = 200;
        const int CacheRows = 5000;

        static EverTmBrowserForm _open;

        /// <summary>Opens the browser, or brings the open one to the front.</summary>
        public static void ShowFor(VaultLibrary library, IWin32Window owner)
        {
            if (_open != null && !_open.IsDisposed)
            {
                if (_open.WindowState == FormWindowState.Minimized) _open.WindowState = FormWindowState.Normal;
                _open.Activate();
                return;
            }
            _open = new EverTmBrowserForm(library);
            _open.FormClosed += (s, e) => _open = null;
            _open.Show(owner);
        }

        readonly VaultLibrary _library;
        readonly string _store;
        // The UI thread's own message route, made here (on the UI thread) if the thread's current context is not a
        // WinForms one. Everything that comes back from another thread - a finished search, applied removals - comes
        // through it. Never through TaskScheduler.FromCurrentSynchronizationContext(): this window is modeless, so the
        // current context is whatever the host's thread has, and when that was the plain SynchronizationContext a
        // finished search ran on a pool thread, created a label's window there and broke closing the browser (seen in
        // the checks, 1 run in 10).
        readonly SynchronizationContext _ui;

        /// <summary>Runs <paramref name="then"/> on the UI thread once <paramref name="task"/> has finished, unless the window is gone by then.</summary>
        void WhenDone<T>(Task<T> task, Action<Task<T>> then) =>
            task.ContinueWith(t => _ui.Post(_ => { if (!IsDisposed && !Disposing) then(t); }, null),
                              CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        VaultBrowser _browser;

        readonly ComboBox _pair = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = false, Margin = new Padding(0, 3, 12, 3) };
        readonly TextBox _search = new TextBox { Width = 240, Margin = new Padding(0, 3, 6, 3) };
        readonly ComboBox _searchIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Margin = new Padding(0, 3, 12, 3) };
        readonly Button _clear = new Button { Text = "Clear filters", AutoSize = true };
        readonly EverTmFilterPanel _filters;
        readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true, AutoGenerateColumns = false, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            StandardTab = true,
        };
        readonly Label _status = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 0) };
        readonly Label _job = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 0), ForeColor = Color.FromArgb(90, 90, 90) };
        readonly Button _stop = new Button { Text = "Stop", AutoSize = true, Visible = false };
        readonly Button _edit = new Button { Text = "Edit...", AutoSize = true, Enabled = false };
        readonly Button _delete = new Button { Text = "Delete", AutoSize = true, Enabled = false };
        readonly Button _undo = new Button { Text = "Undo", AutoSize = true, Visible = false };
        readonly Button _export = new Button { Text = "Export these to TMX...", AutoSize = true, Enabled = false };
        // The way to the EverTM window (import, export, rebuild, stamping) and to what Delete removed (213).
        readonly Button _settings = new Button { Text = "EverTM Settings...", AutoSize = true };
        readonly Button _removed = new Button { Text = "Removed translations...", AutoSize = true };
        readonly System.Windows.Forms.Timer _debounce = new System.Windows.Forms.Timer { Interval = 400 };
        readonly System.Windows.Forms.Timer _poll = new System.Windows.Forms.Timer { Interval = 1000 };

        readonly Dictionary<long, VaultBrowseRow> _cache = new Dictionary<long, VaultBrowseRow>();
        readonly HashSet<long> _pending = new HashSet<long>();   // unit ids deleted or edited here, not yet applied
        CancellationTokenSource _run;
        int _generation;
        readonly ToolTip _tips = new ToolTip();
        // The search the list shows (not what is being typed), highlighted in the columns it was looked for in.
        string _highlight;
        VaultSearchIn _highlightIn;
        static readonly Color HighlightColour = Color.FromArgb(255, 226, 120);
        bool _rerunWhenApplied, _keepPosition, _jobWatched;
        long _pairUnits;
        VaultSort _sort = new VaultSort { By = VaultSortBy.Changed, Descending = true };
        List<VaultRemovalKey> _lastRemoved;
        VaultTranslationEdit _lastEdit;

        sealed class PairChoice
        {
            public string Pair, Source, Target;
            public long Units;
            // "all variants": EverTM lumps nl, nl-NL and nl-BE together; the export says how to write them.
            public override string ToString() => Source + " > " + Target + " (" + Units.ToString("N0", CultureInfo.CurrentCulture) + ", all variants)";
        }

        // The grid's columns, and what clicking each heading sorts by.
        static readonly (string Name, string Header, int Width, VaultSortBy Sort, string Field)[] Columns =
        {
            ("source", "Source", 300, VaultSortBy.Source, null),
            ("target", "Target", 300, VaultSortBy.Target, null),
            ("project", "Project", 110, VaultSortBy.Field, VaultFields.Project),
            ("client", "Client", 100, VaultSortBy.Field, VaultFields.Client),
            ("subject", "Subject", 90, VaultSortBy.Field, VaultFields.Subject),
            ("document", "Document", 130, VaultSortBy.Field, VaultFields.Document),
            ("origin", "Where from", 130, VaultSortBy.Origin, null),
            ("created", "Created", 110, VaultSortBy.Created, null),
            ("changed", "Changed", 110, VaultSortBy.Changed, null),
            ("changedby", "Changed by", 90, VaultSortBy.ChangedBy, null),
            ("added", "Added to EverTM", 110, VaultSortBy.Added, null),
        };

        public EverTmBrowserForm(VaultLibrary library)
        {
            _library = library;
            _store = library?.StorePath;
            _ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
            _filters = new EverTmFilterPanel(_store);
            Text = "EverTM browser";
            Icon = IconHelper.AppIcon;
            Font = new Font("Segoe UI", 9F);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;   // a window of its own, kept open beside Studio
            ClientSize = new Size(1100, 640);
            MinimumSize = new Size(900, 420);   // room for the bottom row's buttons side by side
            KeyPreview = true;

            _searchIn.Items.AddRange(new object[] { "source and target", "source", "target" });
            _searchIn.SelectedIndex = 0;

            var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
            top.Controls.Add(Caption("Language pair:"));
            top.Controls.Add(_pair);
            top.Controls.Add(Caption("Search:"));
            top.Controls.Add(_search);
            top.Controls.Add(Caption("in"));
            top.Controls.Add(_searchIn);
            top.Controls.Add(_clear);

            foreach (var c in Columns)
                _grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = c.Name, HeaderText = c.Header, Width = c.Width, SortMode = DataGridViewColumnSortMode.Programmatic,
                    DefaultCellStyle = { WrapMode = DataGridViewTriState.False },
                });

            var statusRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
            statusRow.Controls.Add(_status);
            statusRow.Controls.Add(_job);

            var left = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            left.Controls.AddRange(new Control[] { _edit, _delete, _undo });
            var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            var right = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0) };
            right.Controls.AddRange(new Control[] { close, _export, _removed, _settings, _stop });
            var buttons = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            buttons.Controls.Add(left, 0, 0);
            buttons.Controls.Add(right, 1, 0);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12, 10, 12, 10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(top, 0, 0);
            root.Controls.Add(_filters, 0, 1);
            root.Controls.Add(_grid, 0, 2);
            root.Controls.Add(statusRow, 0, 3);
            root.Controls.Add(buttons, 0, 4);
            Controls.Add(root);
            CancelButton = close;
            close.Click += (s, e) => Close();

            _pair.SelectedIndexChanged += (s, e) => { if (_pair.Enabled) StartRun(); };
            _search.TextChanged += (s, e) => Soon();
            _searchIn.SelectedIndexChanged += (s, e) => { if (!string.IsNullOrEmpty(_search.Text)) Soon(); };
            _filters.FilterChanged += (s, e) => Soon();
            _clear.Click += (s, e) => { _search.Text = ""; _filters.Clear(); };
            _debounce.Tick += (s, e) => { _debounce.Stop(); StartRun(); };
            _stop.Click += (s, e) => _run?.Cancel();
            _grid.CellValueNeeded += OnCellValueNeeded;
            _grid.CellFormatting += OnCellFormatting;
            _grid.CellPainting += OnCellPainting;
            _tips.SetToolTip(_export, "Saves every translation unit in the list to a TMX file: all rows, not only the selected ones." + Environment.NewLine +
                                      "The list's language pair, search and filters decide what goes in; its order does not.");
            _tips.SetToolTip(_settings, "Opens EverTM Settings: import TMX files, Studio TMs or Workbench, export to TMX, rebuild the index," + Environment.NewLine +
                                        "and choose what is stamped on segments you confirm.");
            _tips.SetToolTip(_removed, "Translations you deleted from EverTM, here or in EverTM Matches. Select one and click Restore" + Environment.NewLine +
                                       "to bring it back exactly as it was. Your Studio TMs are never affected.");
            _grid.ColumnHeaderMouseClick += (s, e) => SortBy(e.ColumnIndex);
            _grid.SelectionChanged += (s, e) => UpdateButtons();
            _grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) EditSelected(); };
            _grid.KeyDown += OnGridKeyDown;
            _edit.Click += (s, e) => EditSelected();
            _delete.Click += (s, e) => DeleteSelected();
            _undo.Click += (s, e) => Undo();
            _export.Click += (s, e) => ExportShown();
            _settings.Click += (s, e) => ShowEverTmWindow();
            _removed.Click += (s, e) => ShowRemoved();
            _poll.Tick += (s, e) => ShowJob();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.F1) { e.Handled = true; HelpSystem.OpenHelp(HelpSystem.Topics.SuperVault); } };
            Load += (s, e) => Start();
            FormClosing += (s, e) => { if (_library != null) _library.RemovalsApplied -= OnRemovalsApplied; };
            FormClosed += (s, e) => Stop();

            DialogScale.Apply(this);
            // Apply scales bounds, not a grid's columns or rows.
            foreach (var c in Columns) _grid.Columns[c.Name].Width = DialogScale.Pixels(c.Width);
            _grid.RowTemplate.Height = TextRenderer.MeasureText("Xg", Font).Height + DialogScale.Pixels(6);
            DialogScale.FitToScreen(this);
            ShowSortGlyph();
        }

        static Label Caption(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(0, 7, 6, 0) };

        // ---- opening and closing ----

        void Start()
        {
            if (_store == null || !File.Exists(_store)) { _status.Text = "EverTM is empty: there is nothing to browse."; return; }
            try { _browser = new VaultBrowser(_store); }
            catch (Exception ex) { _status.Text = "Could not open EverTM: " + ex.Message; return; }
            _library.RemovalsApplied += OnRemovalsApplied;
            _status.Text = "Reading what EverTM holds...";
            WhenDone(Task.Run(() => VaultExport.Holdings(_store, CancellationToken.None)), t =>
            {
                if (t.IsFaulted) { _status.Text = "Could not read EverTM: " + t.Exception?.GetBaseException().Message; return; }
                FillPairs(t.Result);
            });
            _poll.Start();
        }

        void FillPairs(List<VaultHolding> holdings)
        {
            _pair.Items.Clear();
            foreach (var g in holdings.GroupBy(h => h.Pair).OrderByDescending(g => g.Sum(h => h.Units)))
            {
                var h = g.First();
                long n = g.Sum(x => x.Units);
                _pair.Items.Add(new PairChoice { Pair = g.Key, Source = h.LangA, Target = h.LangB, Units = n });
                _pair.Items.Add(new PairChoice { Pair = g.Key, Source = h.LangB, Target = h.LangA, Units = n });
            }
            if (_pair.Items.Count == 0) { _status.Text = "EverTM is empty: there is nothing to browse."; return; }
            _pair.SelectedIndex = 0;
            _pair.Enabled = true;
            StartRun();
        }

        void Stop()
        {
            _debounce.Stop(); _poll.Stop();
            _debounce.Dispose(); _poll.Dispose();
            try { _run?.Cancel(); } catch { }
            if (_library != null) _library.RemovalsApplied -= OnRemovalsApplied;
            var b = _browser;
            _browser = null;
            if (b != null) Task.Run(() => b.Dispose());   // waits for a stopped run to let go; never on the UI thread
        }

        // ---- running a search ----

        void Soon() { _debounce.Stop(); _debounce.Start(); }

        PairChoice Pair => _pair.SelectedItem as PairChoice;

        /// <summary>The filter the window shows now.</summary>
        internal VaultFilter CurrentFilter()
        {
            var p = Pair;
            var f = new VaultFilter { Pair = p?.Pair, SourceLang = p?.Source, Search = string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text.Trim() };
            f.SearchIn = _searchIn.SelectedIndex == 1 ? VaultSearchIn.Source : _searchIn.SelectedIndex == 2 ? VaultSearchIn.Target : VaultSearchIn.Both;
            _filters.ApplyTo(f);
            return f;
        }

        /// <summary>Runs the filter and sort in the background; a newer run (or Stop) stops this one.</summary>
        void StartRun()
        {
            _debounce.Stop();
            var browser = _browser;
            if (browser == null || Pair == null) return;
            try { _run?.Cancel(); } catch { }
            var cts = new CancellationTokenSource();
            _run = cts;
            int gen = ++_generation;
            var filter = CurrentFilter();
            var sort = new VaultSort { By = _sort.By, Field = _sort.Field, Descending = _sort.Descending };
            int top = _keepPosition ? Math.Max(0, _grid.FirstDisplayedScrollingRowIndex) : 0;
            _keepPosition = false;
            _pairUnits = Pair.Units;
            // The grid keeps its rows while it searches (blank: the old result is gone): changing RowCount by millions
            // takes the UI thread 1.5 s at 7 million, so a new sort of the same rows should not pay it twice.
            _cache.Clear();
            _grid.Invalidate();
            _status.Text = "Searching...";
            _stop.Visible = true;
            UpdateButtons();
            var started = DateTime.UtcNow;
            WhenDone(Task.Run(() => browser.Run(filter, sort, cts.Token)), t =>
            {
                if (gen != _generation) return;   // a newer run took over
                _stop.Visible = false;
                if (t.IsCanceled || t.Exception?.GetBaseException() is OperationCanceledException) { _grid.RowCount = 0; _status.Text = "Stopped. Change the search or a filter to search again."; UpdateButtons(); return; }
                if (t.IsFaulted)
                {
                    DiagnosticLog.WriteAlways("EverTM", "Browser: search failed: " + t.Exception?.GetBaseException());
                    _status.Text = "Could not search EverTM: " + t.Exception?.GetBaseException().Message;
                    _grid.RowCount = 0;
                    UpdateButtons();
                    return;
                }
                long n = t.Result;
                _highlight = filter.Search;
                _highlightIn = filter.SearchIn;
                _pending.Clear();
                _cache.Clear();
                int count = (int)Math.Min(n, int.MaxValue);
                // Never shrink the grid in one step: WinForms then removes the rows one by one, and going from 7
                // million rows to 88 froze the window for minutes. Emptying it is one fast Clear; growing is linear.
                if (count < _grid.RowCount) _grid.RowCount = 0;
                if (_grid.RowCount != count) _grid.RowCount = count;
                _grid.ClearSelection();   // the rows are new: a selection would point at other units
                _grid.Invalidate();
                if (top > 0 && n > 0) try { _grid.FirstDisplayedScrollingRowIndex = (int)Math.Min(top, n - 1); } catch { }
                var f = CultureInfo.CurrentCulture;
                _status.Text = n == _pairUnits && filter.Search == null
                    ? VaultLibrary.Units(n, f)
                    : n.ToString("N0", f) + " of " + VaultLibrary.Units(_pairUnits, f);
                UpdateButtons();
            });
        }

        void SortBy(int column)
        {
            if (column < 0 || column >= Columns.Length) return;
            var c = Columns[column];
            bool same = _sort.By == c.Sort && _sort.Field == c.Field;
            // A first click on a date sorts newest first; on text, A to Z.
            bool dateLike = c.Sort == VaultSortBy.Created || c.Sort == VaultSortBy.Changed || c.Sort == VaultSortBy.Added;
            _sort = new VaultSort { By = c.Sort, Field = c.Field, Descending = same ? !_sort.Descending : dateLike };
            ShowSortGlyph();
            StartRun();
        }

        void ShowSortGlyph()
        {
            for (int i = 0; i < Columns.Length; i++)
                _grid.Columns[i].HeaderCell.SortGlyphDirection = Columns[i].Sort == _sort.By && Columns[i].Field == _sort.Field
                    ? (_sort.Descending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
        }

        // ---- the grid ----

        VaultBrowseRow RowAt(int index)
        {
            if (_cache.TryGetValue(index, out var row)) return row;
            var b = _browser;
            if (b == null) return null;
            if (_cache.Count > CacheRows) _cache.Clear();
            long first = index / PageSize * (long)PageSize;
            List<VaultBrowseRow> rows;
            try { rows = b.Rows(first, PageSize); }
            catch (Exception ex) { DiagnosticLog.WriteAlways("EverTM", "Browser: reading rows failed: " + ex.Message); return null; }
            foreach (var r in rows) _cache[r.Index] = r;
            return _cache.TryGetValue(index, out row) ? row : null;
        }

        void OnCellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            var row = RowAt(e.RowIndex);
            if (row == null) { e.Value = ""; return; }
            if (row.Missing) { e.Value = e.ColumnIndex == 0 ? "(no longer in EverTM)" : ""; return; }
            var f = CultureInfo.CurrentCulture;
            string When(DateTime? d) => d == null ? "" : d.Value.ToLocalTime().ToString("d", f);
            switch (Columns[e.ColumnIndex].Name)
            {
                case "source": e.Value = Display(row.SourceRaw, row.TargetRaw, source: true); break;
                case "target": e.Value = Display(row.SourceRaw, row.TargetRaw, source: false); break;
                case "project": e.Value = row.FieldText(VaultFields.Project); break;
                case "client": e.Value = row.FieldText(VaultFields.Client); break;
                case "subject": e.Value = row.FieldText(VaultFields.Subject); break;
                case "document": e.Value = row.FieldText(VaultFields.Document); break;
                case "origin": e.Value = row.Origin == null ? "" : VaultHolding.OriginText(row.Origin); break;
                case "created": e.Value = When(row.Created); break;
                case "changed": e.Value = When(row.Changed); break;
                case "changedby": e.Value = row.ChangedBy ?? ""; break;
                case "added": e.Value = When(row.Added); break;
                default: e.Value = ""; break;
            }
        }

        void OnCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || !_cache.TryGetValue(e.RowIndex, out var row)) return;
            if (row.Missing || _pending.Contains(row.UnitId)) e.CellStyle.ForeColor = Color.FromArgb(150, 150, 150);
        }

        /// <summary>
        /// Source and target cells with the search term on a yellow background, wherever it occurs. Draws the text once
        /// in the cell's own colour outside the matches and once in black inside them, from the same position, so the
        /// letters line up whatever the font does; only the match rectangles are measured.
        /// </summary>
        void OnCellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || string.IsNullOrEmpty(_highlight)) return;
            var name = Columns[e.ColumnIndex].Name;
            if (!(name == "source" && _highlightIn != VaultSearchIn.Target) && !(name == "target" && _highlightIn != VaultSearchIn.Source)) return;
            var text = e.FormattedValue as string;
            var hits = Matches(text, _highlight);
            if (hits.Count == 0) return;

            e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
            var g = e.Graphics;
            var font = e.CellStyle.Font ?? _grid.Font;
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
                                          TextFormatFlags.PreserveGraphicsClipping;   // without it the clip is ignored and the text drawn twice (bold)
            var box = new Rectangle(e.CellBounds.X + 3, e.CellBounds.Y + 1, e.CellBounds.Width - 6, e.CellBounds.Height - 3);
            int Width(string t) => TextRenderer.MeasureText(g, t, font, new Size(int.MaxValue, box.Height), flags & ~TextFormatFlags.EndEllipsis).Width;
            // Past this point the text may be cut off by "...": no highlight there.
            int visible = Width(text) <= box.Width ? box.Right : box.Right - Width("...");
            var marks = new List<Rectangle>();
            foreach (var (start, length) in hits)
            {
                int x = box.X + Width(text.Substring(0, start));
                int right = Math.Min(box.X + Width(text.Substring(0, start + length)), visible);
                if (right > x) marks.Add(new Rectangle(x, box.Y + 1, right - x, box.Height - 1));
            }
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            var colour = selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;   // grey for pending rows: OnCellFormatting
            var state = g.Save();
            try
            {
                using (var outside = new Region(e.CellBounds))
                {
                    foreach (var m in marks) { using (var b = new SolidBrush(HighlightColour)) g.FillRectangle(b, m); outside.Exclude(m); }
                    g.SetClip(outside, System.Drawing.Drawing2D.CombineMode.Replace);
                    TextRenderer.DrawText(g, text, font, box, colour, flags);
                }
                foreach (var m in marks)
                {
                    g.SetClip(m);
                    TextRenderer.DrawText(g, text, font, box, Color.Black, flags);
                }
            }
            finally { g.Restore(state); }
            e.Handled = true;
        }

        /// <summary>Where <paramref name="term"/> occurs in <paramref name="text"/>, ignoring case for A to Z only, as the search does (SQLite LIKE).</summary>
        internal static List<(int Start, int Length)> Matches(string text, string term)
        {
            var found = new List<(int, int)>();
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term)) return found;
            string Fold(string t) { var c = t.ToCharArray(); for (int i = 0; i < c.Length; i++) if (c[i] >= 'A' && c[i] <= 'Z') c[i] = (char)(c[i] + 32); return new string(c); }
            string hay = Fold(text), needle = Fold(term);
            for (int i = hay.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = hay.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
                found.Add((i, needle.Length));
            return found;
        }

        /// <summary>
        /// A stored text as the grid shows it: tags as the Edit window's markers, ‹1›...‹/1› around formatted text and
        /// ‹2/› for a standalone tag, numbered by first appearance in the source and then the target, so a pair carries the same
        /// number on both sides (as in the Edit window). Line breaks as ¶.
        /// </summary>
        internal static string Display(string sourceRaw, string targetRaw, bool source)
        {
            var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
            var s = Markers(sourceRaw, numbers);
            if (source) return s;
            return Markers(targetRaw, numbers);
        }

        static string Markers(string raw, Dictionary<string, int> numbers)
        {
            var sb = new StringBuilder();
            foreach (var p in VaultMarkup.Parse(raw ?? ""))
            {
                if (!p.IsTag) { sb.Append(p.Text.Replace("\r\n", "¶").Replace('\n', '¶').Replace('\r', '¶')); continue; }
                var key = (p.Key ?? p.Raw).Replace("/close", "");   // as the Edit window numbers them
                if (!numbers.TryGetValue(key, out var n)) numbers[key] = n = numbers.Count + 1;
                sb.Append(p.Kind == VaultTagKind.Close ? "‹/" + n + "›" : p.Kind == VaultTagKind.Standalone ? "‹" + n + "/›" : "‹" + n + "›");
            }
            return sb.ToString();
        }

        void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.A) { e.SuppressKeyPress = e.Handled = true; return; }   // millions of rows: no Select all
            if (e.KeyCode == Keys.Delete) { e.Handled = true; DeleteSelected(); }
            else if (e.KeyCode == Keys.F2 || (e.KeyCode == Keys.Enter && !e.Control)) { e.Handled = true; EditSelected(); }
        }

        int SelectedCount => _grid.RowCount == 0 ? 0 : _grid.Rows.GetRowCount(DataGridViewElementStates.Selected);

        /// <summary>The selected rows that are still in EverTM, in grid order. Null when more than <see cref="MaxDelete"/> are selected.</summary>
        List<VaultBrowseRow> SelectedRows()
        {
            if (SelectedCount > MaxDelete) return null;
            return _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).OrderBy(i => i)
                        .Select(RowAt).Where(r => r != null && !r.Missing && !_pending.Contains(r.UnitId)).ToList();
        }

        void UpdateButtons()
        {
            bool idle = !_stop.Visible && _browser != null;
            int n = idle ? SelectedCount : 0;
            _edit.Enabled = n == 1;
            _delete.Enabled = n >= 1;
            _export.Enabled = idle && _grid.RowCount > 0;
        }

        // ---- delete, edit, undo ----

        /// <summary>
        /// Deletes the selected rows' translations from EverTM: each as "Remove from EverTM" in the EverTM Matches pane
        /// (every stored copy with the same words; listed under Removed translations; a re-import never brings it back).
        /// Applied in the background; the list is searched again once it is.
        /// </summary>
        void DeleteSelected()
        {
            if (_library == null || _browser == null) return;
            var rows = SelectedRows();
            if (rows == null)
            {
                MessageBox.Show(this, "Select at most " + MaxDelete.ToString("N0", CultureInfo.CurrentCulture) + " rows to delete at once.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (rows.Count == 0) return;
            var keys = new List<VaultRemovalKey>();
            var seen = new HashSet<VaultRemovalKey>();
            foreach (var r in rows)
            {
                var key = VaultRemovalKey.For(r.SourceLang, r.SourceRaw, r.TargetLang, r.TargetRaw);
                if (!seen.Add(key)) continue;   // two rows of one translation: one removal
                var queued = _library.Remove(r.ToCandidate(), r.SourceLang, r.TargetLang, Environment.UserName);
                if (queued != null) { keys.Add(queued); _pending.Add(r.UnitId); }
            }
            _grid.Invalidate();
            if (keys.Count == 0) { _status.Text = "Nothing to delete."; return; }
            _lastRemoved = keys;
            _lastEdit = null;
            _undo.Visible = true;
            _rerunWhenApplied = true;
            _status.Text = (keys.Count == 1 ? "Deleted a translation" : "Deleted " + keys.Count.ToString("N0", CultureInfo.CurrentCulture) + " translations") +
                           " from EverTM only (your Studio TMs are unchanged). Restore it under Removed translations, or click Undo.";
            UpdateButtons();
        }

        /// <summary>The Edit window of EverTM Matches, for the selected row: texts with their tags, and the fields.</summary>
        void EditSelected()
        {
            if (_library == null || _browser == null || SelectedCount != 1) return;
            var row = SelectedRows()?.FirstOrDefault();
            if (row == null) return;
            var c = row.ToCandidate();
            VaultTranslationEdit edit;
            try
            {
                using (var dialog = new Supervertaler.Trados.Controls.EverTmEditDialog(c, row.SourceLang, row.TargetLang))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    edit = new VaultTranslationEdit
                    {
                        SourceLang = row.SourceLang, TargetLang = row.TargetLang,
                        ShownSource = c.SourceRaw, ShownTarget = c.TargetRaw,
                        NewSource = dialog.NewSource, NewTarget = dialog.NewTarget, Fields = dialog.NewFields,
                        OldFields = c.Fields?.ToList() ?? new List<(string, string)>(),
                        OldChanged = c.Changed, OldChangedBy = c.ChangedBy,
                    };
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteAlways("EverTM", "Browser: edit failed: " + ex);
                _status.Text = "Not edited: " + ex.Message;
                return;
            }
            var queued = _library.Edit(edit, Environment.UserName);
            if (queued == null) { _status.Text = "Nothing changed."; return; }
            _lastEdit = queued;
            _lastRemoved = null;
            _undo.Visible = true;
            _pending.Add(row.UnitId);
            _rerunWhenApplied = true;
            _grid.InvalidateRow((int)row.Index);
            _status.Text = queued.TextChanged ? "Edited in EverTM only (your Studio TMs are unchanged)." : "Fields edited in EverTM only.";
        }

        void Undo()
        {
            if (_library == null) return;
            _undo.Visible = false;
            if (_lastEdit != null) { _library.UndoEdit(_lastEdit, Environment.UserName); _status.Text = "Edit undone: the old translation comes back in a moment."; }
            else if (_lastRemoved != null)
            {
                foreach (var k in _lastRemoved) _library.Restore(k, Environment.UserName);
                _status.Text = "Deletion undone: " + (_lastRemoved.Count == 1 ? "it comes" : "they come") + " back in a moment.";
            }
            _lastEdit = null; _lastRemoved = null;
            _rerunWhenApplied = true;
        }

        /// <summary>On EverTM's learning thread: removals or edits are in the store and the index. Search again, where the list was.</summary>
        void OnRemovalsApplied()
        {
            _ui.Post(_ =>
            {
                if (IsDisposed || Disposing || !_rerunWhenApplied || _library.RemovalsWaiting() > 0) return;
                _rerunWhenApplied = false;
                _keepPosition = true;
                StartRun();
            }, null);
        }

        // ---- the other EverTM windows ----

        /// <summary>The EverTM window, on top of this one. Its Browse... button just closes it again.</summary>
        void ShowEverTmWindow()
        {
            if (_library == null) return;
            using (var dlg = new SuperVaultDialog(_library, adding: false))
            {
                BeforeDialogForTests?.Invoke(dlg);
                dlg.ShowDialog(this);
            }
        }

        /// <summary>Removed translations; what is restored there comes back into the list once EverTM has applied it.</summary>
        void ShowRemoved()
        {
            if (_library == null) return;
            // Set before it opens: a restore can be applied (and RemovalsApplied heard) while the dialog is still open.
            bool before = _rerunWhenApplied;
            _rerunWhenApplied = true;
            using (var dlg = new RemovedTranslationsDialog(_library))
            {
                BeforeDialogForTests?.Invoke(dlg);
                dlg.ShowDialog(this);
                if (dlg.RestoredCount == 0) _rerunWhenApplied = before;
            }
        }

        // ---- export ----

        /// <summary>Exports what the list shows (its filter and search, not its order) in the background, as the EverTM window's Export TMX... does.</summary>
        void ExportShown()
        {
            var b = _browser;
            var filter = b?.Filter;
            if (filter == null || b.Count == 0) return;
            var p = Pair;
            if (p == null) return;
            string path;
            VaultExportCodes codes;
            using (var dlg = new ExportCodesDialog(_store, filter, p.Source, p.Target, b.Count))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.FilePath == null) return;
                path = dlg.FilePath;
                codes = dlg.Codes;
            }
            if (!_library.StartExport(path, filter, null, codes))
            {
                MessageBox.Show(this, "EverTM is already busy importing, building or exporting. Wait for it to finish.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _jobWatched = true;
            ShowJob();
        }

        /// <summary>The export's progress, then its outcome, under the list.</summary>
        void ShowJob()
        {
            if (!_jobWatched || _library == null) return;
            var s = _library.Status;
            if (s.Building) _job.Text = s.BuildProgress ?? "Exporting...";
            else { _job.Text = "Export: " + _library.LastJobResult; _jobWatched = false; }
        }

        // ---- tests ----
        internal EverTmFilterPanel Filters => _filters;
        internal TextBox SearchBox => _search;
        internal ComboBox PairBox => _pair;
        internal DataGridView Grid => _grid;
        internal string Status => _status.Text;
        internal void RunNow() => StartRun();
        internal void SortForTests(int column) => SortBy(column);
        internal void DeleteForTests() => DeleteSelected();
        /// <summary>Tests: run on each dialog this window opens, just before it opens (to put it off screen: Windows pulls a dialog centred on an off-screen window back onto the screen).</summary>
        internal Action<Form> BeforeDialogForTests;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_library != null) _library.RemovalsApplied -= OnRemovalsApplied;   // also when disposed without closing
                try { _run?.Cancel(); _run?.Dispose(); } catch { }
                _debounce.Dispose(); _poll.Dispose(); _tips.Dispose();
                var b = _browser;
                _browser = null;
                if (b != null) Task.Run(() => b.Dispose());
            }
            base.Dispose(disposing);
        }
    }
}
