using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi.Interfaces;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Main TermLens panel control. Renders the source segment as a flowing
    /// word-by-word display with terminology translations underneath matched terms.
    /// Port of Supervertaler's TermLensWidget.
    /// </summary>
    public class TermLensControl : UserControl, IUIControl
    {
        private FlowLayoutPanel _flowPanel;   // replaced by RebuildFlowPanel (#95)
        private readonly Label _statusLabel;
        private readonly Panel _headerPanel;
        private readonly Label _headerLabel;
        private Button _btnRefresh; // v4.19.113 – ↻ in header, fires RefreshRequested
        private Button _btnVoice;   // 🎤 in header – integrated voice-command indicator/toggle
        private Button _btnAddComment; // 💬 in header (211) – add a Studio comment
        private CommentStrip _commentStrip; // 211 – the active segment's comments
        private static long _lastAddClick;
        private int _commentStripLaidOutWidth;
        private System.Windows.Forms.Timer _voiceFlashTimer;
        private string _statusBeforeVoiceFlash;

        private TermMatcher _matcher;
        private TermbaseReader _reader;
        private string _currentDbPath;
        private long _projectTermbaseId = -1;
        private string _multiTermStatusSuffix = "";

        /// <summary>
        /// Number of matched terms in the current segment display.
        /// Used by the Alt+digit state machine to decide between immediate and chord modes.
        /// </summary>
        public int MatchCount { get; private set; }

        /// <summary>
        /// Fired when the user clicks a translation to insert it into the target segment.
        /// </summary>
        public event EventHandler<TermInsertEventArgs> TermInsertRequested;

        /// <summary>
        /// Fired when the user right-clicks a term and selects "Edit Term...".
        /// </summary>
        public event EventHandler<TermEditEventArgs> TermEditRequested;

        /// <summary>
        /// Fired when the user right-clicks a term and selects "Delete Term".
        /// </summary>
        public event EventHandler<TermEditEventArgs> TermDeleteRequested;

        /// <summary>
        /// Fired when the user right-clicks a term and toggles non-translatable status.
        /// </summary>
        public event EventHandler<TermEditEventArgs> TermNonTranslatableToggled;

        /// <summary>
        /// Fired when the user changes font size via the A+/A- buttons.
        /// The ViewPart should persist the new size and refresh the segment display.
        /// </summary>
        public event EventHandler FontSizeChanged;

        /// <summary>
        /// v4.19.113: fired when the user clicks the ↻ refresh button in the
        /// header. The view part is expected to call
        /// <see cref="TermLensEditorViewPart.NotifyTermAdded"/> (or equivalent
        /// full-reload) to rebuild the in-memory term index from disk.
        /// Mirrors the Workbench v1.10.68 refresh button so users get the
        /// same affordance on both products when the shared SQLite database
        /// has been modified by the other side.
        /// </summary>
        public event EventHandler RefreshRequested;

        /// <summary>211: the user asked to edit, delete or add a Studio comment.</summary>
        public event EventHandler<SegmentComment> CommentEditRequested;
        public event EventHandler<SegmentComment> CommentDeleteRequested;
        public event EventHandler CommentAddRequested;

        /// <summary>211: how many comments the strip shows for the active segment.</summary>
        public int CommentCount => _commentStrip?.CommentCount ?? 0;

        /// <summary>
        /// 211: shows the active segment's comments at the bottom of the pane, or
        /// hides the strip when there are none. <paramref name="documentOpen"/>
        /// decides whether the header's add button shows. Returns true when the
        /// display changed (an unchanged refresh costs no redraw).
        /// </summary>
        public bool UpdateComments(List<SegmentComment> comments, bool documentOpen)
        {
            if (_btnAddComment != null && _btnAddComment.Visible != documentOpen)
                _btnAddComment.Visible = documentOpen;
            if (!_commentStripElsewhere)
                _commentStrip.MaxStripHeight = Math.Max(UiScale.Pixels(60), ClientSize.Height / 2);
            return _commentStrip.SetComments(comments);
        }

        // 217: the strip sits in the Matches tab's comments box instead of at the bottom of this control.
        private bool _commentStripElsewhere;

        /// <summary>
        /// 217, the Matches tab: hands the comment strip over, to be shown in a box of its own. Everything else
        /// stays as it is: this control still fills it (<see cref="UpdateComments"/>) and raises its events.
        /// </summary>
        /// <summary>The header bar: "TermLens", the font buttons, the status text and the buttons.</summary>
        internal Control Header => _headerPanel;

        /// <summary>The bold "TermLens" in the header.</summary>
        internal Label HeaderTitle => _headerLabel;

        /// <summary>
        /// 217, the Matches tab: the header doubles as the title bar of TermLens's box there, and hands a
        /// right-click on its empty parts to <paramref name="rightClick"/> (the box's menu). Null undoes it.
        /// The box's menu arrow, which <see cref="MainPanelControl"/> floats beside the gear and help buttons,
        /// fits in the room the header already keeps free at its right end (84 px for 26 + 26 + 22), so the
        /// header's own layout does not change and the bold "TermLens" loses no width to the arrow.
        /// </summary>
        internal void UseHeaderAsBoxTitle(Action<Control, Point> rightClick) => _headerRightClick = rightClick;

        private Action<Control, Point> _headerRightClick;   // null outside the Matches tab

        private void OnHeaderMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) _headerRightClick?.Invoke((Control)sender, e.Location);
        }

        public CommentStrip TakeCommentStrip()
        {
            if (!_commentStripElsewhere)
            {
                _commentStripElsewhere = true;
                Controls.Remove(_commentStrip);
                _commentStrip.MaxStripHeight = 0;
                _commentStrip.Dock = DockStyle.Fill;
                _commentStrip.HostSized = true;
            }
            return _commentStrip;
        }

        /// <summary>Undoes <see cref="TakeCommentStrip"/>: the strip is back at the bottom of this control.</summary>
        public void ReturnCommentStrip()
        {
            if (!_commentStripElsewhere) return;
            _commentStripElsewhere = false;
            _commentStrip.Parent?.Controls.Remove(_commentStrip);
            _commentStrip.HostSized = false;
            _commentStrip.Dock = DockStyle.Bottom;
            // Between the Fill panel and the header, as the constructor adds it.
            Controls.Add(_commentStrip);
            Controls.SetChildIndex(_commentStrip, Controls.IndexOf(_flowPanel) + 1);
            _commentStrip.MaxStripHeight = Math.Max(UiScale.Pixels(60), ClientSize.Height / 2);
            _commentStrip.Relayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_commentStrip != null && !_commentStripElsewhere && _commentStrip.CommentCount > 0)
            {
                // Cards are as wide as fits and as tall as half the pane allows,
                // so a width or height change lays them out again (a few cards:
                // cheap even while the pane is being dragged).
                int max = Math.Max(UiScale.Pixels(60), ClientSize.Height / 2);
                if (max != _commentStrip.MaxStripHeight || ClientSize.Width != _commentStripLaidOutWidth)
                {
                    _commentStrip.MaxStripHeight = max;
                    _commentStripLaidOutWidth = ClientSize.Width;
                    _commentStrip.Relayout();
                }
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_commentStrip != null) _commentStrip.Font = Font;   // relays itself out
        }

        /// <summary>
        /// v4.19.113: path of the SQLite termbase file currently loaded.
        /// Exposed so the ViewPart's file watcher knows what to watch.
        /// Empty string before <see cref="LoadTermbase"/> succeeds.
        /// </summary>
        public string CurrentDbPath
        {
            get { return _currentDbPath ?? string.Empty; }
        }

        public TermLensControl()
        {
            SuspendLayout();

            BackColor = Color.White;

            // Header bar – 32 px tall instead of 28 so the big bold "A" font-
            // size button has comfortable vertical clearance at high DPI. At
            // 28 px the bottom of the bold A was clipping when the plugin
            // was hosted by Trados at 150% Windows display scaling.
            //
            // Right padding accounts for the gear + help icons that the
            // outer MainPanelControl floats absolutely on top of this header
            // at coords (Width-54) and (Width-28) respectively. Without
            // enough right padding, any Dock=Right control inside _headerPanel
            // gets pushed under that overlay and appears clipped.
            //
            // v4.19.114: bumped from 56 → 84 px to make room for the v4.19.113
            // ↻ refresh button (24 px wide) immediately to the LEFT of the
            // gear icon. Was: 56 ≈ 26(help) + 26(gear) + 4(slack). Now:
            // 84 ≈ 26 + 26 + 24(refresh) + 8(slack), so the refresh button
            // gets a clear position before the floating gear icon starts.
            _headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = UiScale.Pixels(32),
                BackColor = Color.FromArgb(245, 245, 245),
                Padding = new Padding(UiScale.Pixels(6), UiScale.Pixels(2), UiScale.Pixels(84), UiScale.Pixels(2))
            };
            _headerPanel.MouseUp += OnHeaderMouseUp;

            _headerLabel = new Label
            {
                Text = "TermLens",
                Dock = DockStyle.Left,
                AutoSize = true,
                Font = new Font("Segoe UI", UiScale.FontSize(9f), FontStyle.Bold),
                ForeColor = Color.FromArgb(80, 80, 80),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _headerLabel.MouseUp += OnHeaderMouseUp;
            _headerPanel.Controls.Add(_headerLabel);

            // Font size buttons: small "A" on the left to decrease, big bold
            // "A" on the right to increase – matches the universal "− on the
            // left, + on the right" zoom convention (browsers, macOS Books,
            // Kindle, iOS accessibility, the Workbench TermLens panel).
            // We drop the +/- glyphs (which collapsed to thin strokes at low
            // DPI) and rely on the size difference itself as the visual cue;
            // tooltips spell out which is which on hover.
            var fontButtonTip = new ToolTip { AutoPopDelay = 6000, InitialDelay = 400 };

            var btnFontUp = new Button
            {
                Text = "A",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(10f), FontStyle.Bold),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            btnFontUp.FlatAppearance.BorderSize = 0;
            btnFontUp.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            btnFontUp.Click += OnFontIncrease;
            Core.ClickThrough.Attach(btnFontUp, OnFontIncrease);
            fontButtonTip.SetToolTip(btnFontUp, "Increase TermLens font size");

            var btnFontDown = new Button
            {
                Text = "A",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", UiScale.FontSize(7f), FontStyle.Regular),
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            btnFontDown.FlatAppearance.BorderSize = 0;
            btnFontDown.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            btnFontDown.Click += OnFontDecrease;
            Core.ClickThrough.Attach(btnFontDown, OnFontDecrease);
            fontButtonTip.SetToolTip(btnFontDown, "Decrease TermLens font size");

            // TableLayoutPanel: deterministic [col 0][col 1] ordering AND
            // Dock=Fill cells so each button stretches to the full panel
            // height (centred on its baseline) – fixes bold-A clipping and
            // the visual offset we got with FlowLayoutPanel.
            var fontButtonHost = new TableLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = Color.Transparent
            };
            fontButtonHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Pixels(28)));
            fontButtonHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Pixels(28)));
            fontButtonHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            fontButtonHost.Controls.Add(btnFontDown, 0, 0);  // small a → left column
            fontButtonHost.Controls.Add(btnFontUp,   1, 0);  // big A   → right column
            _headerPanel.Controls.Add(fontButtonHost);

            // Status label (right of header, left of font buttons)
            _statusLabel = new Label
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                Font = new Font("Segoe UI", UiScale.FontSize(8f)),
                ForeColor = Color.FromArgb(120, 120, 120),
                TextAlign = ContentAlignment.MiddleRight,
                Padding = new Padding(0, 0, UiScale.Pixels(4), 0)
            };
            _statusLabel.MouseUp += OnHeaderMouseUp;
            _headerPanel.Controls.Add(_statusLabel);

            // ─── Refresh button (v4.19.113) ──────────────────────────
            // Drops the in-memory term index and reloads from disk.
            // Useful after editing terms in the Workbench (or any other
            // process) while the same SQLite DB is open here. It is the
            // only manual refresh: an F5 action existed in code but was
            // never in the manifest, so Studio never registered it, and it
            // was removed in 20.210. The button matches the affordance
            // Workbench v1.10.68 added.
            // Auto-refresh via FileSystemWatcher (TermLensEditorViewPart
            // v4.19.113) covers the unattended case; this button is the
            // explicit fallback / "yes, do it now" trigger. Matches the
            // SuperMemoryToolbar refresh button style (↻ glyph, gray,
            // 24×24, hover effect) so the visual language is consistent
            // across the plugin's panels.
            _btnRefresh = new Button
            {
                Text = "↻", // ↻ clockwise arrow
                Font = new Font("Segoe UI", UiScale.FontSize(9.5f)),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(100, 100, 100),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Dock = DockStyle.Right,
                Size = new Size(UiScale.Pixels(24), UiScale.Pixels(24)),
                TabStop = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                UseCompatibleTextRendering = true
            };
            _btnRefresh.FlatAppearance.BorderSize = 0;
            _btnRefresh.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnRefresh.Click += OnRefreshClicked;
            Core.ClickThrough.Attach(_btnRefresh, OnRefreshClicked);
            fontButtonTip.SetToolTip(_btnRefresh,
                "Refresh termbases from disk\n" +
                "\n" +
                "Reloads the in-memory term index from the database.\n" +
                "Use this after editing terms in another tool (e.g.\n" +
                "Supervertaler for memoQ sharing the same database)\n" +
                "– without it, TermLens may keep showing\n" +
                "deleted entries or miss newly-added ones until the\n" +
                "active document changes.");
            _headerPanel.Controls.Add(_btnRefresh);

            // ─── Voice commands button ───────────────────────────────
            // Always-visible mic in the header – the integrated home of the
            // voice-command state (the floating strip is only a fallback for
            // users without the TermLens panel open). Grey = off (click to
            // start), orange = starting/downloading, green = listening
            // (click to stop). Right-click opens the Advanced dialog.
            // Heard commands flash briefly in _statusLabel.
            _btnVoice = new Button
            {
                Text = "🎤", // 🎤
                Font = new Font("Segoe UI Emoji", UiScale.FontSize(9f)),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(160, 160, 160),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Dock = DockStyle.Right,
                Size = new Size(UiScale.Pixels(24), UiScale.Pixels(24)),
                TabStop = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                UseCompatibleTextRendering = true
            };
            _btnVoice.FlatAppearance.BorderSize = 0;
            _btnVoice.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            _btnVoice.Click += (s, e) => VoiceControl.VoiceControlManager.Instance.Toggle();
            // Studio 2026 eats the first click on inactive dock panes – same
            // fix as the other header buttons (see Core/ClickThrough).
            Core.ClickThrough.Attach(_btnVoice, () => VoiceControl.VoiceControlManager.Instance.Toggle());
            var voiceMenu = new ContextMenuStrip();
            var advancedItem = new ToolStripMenuItem("SuperVoice settings…");
            advancedItem.Click += (s, e) => VoiceControl.VoiceControlManager.Instance.ShowAdvancedDialog();
            voiceMenu.Items.Add(advancedItem);
            _btnVoice.ContextMenuStrip = voiceMenu;
            fontButtonTip.SetToolTip(_btnVoice,
                "Voice commands (Ctrl+Alt+D)\n" +
                "\n" +
                "Click to start/stop hands-free voice commands:\n" +
                "“confirm”, “next segment”, “term one”…“term nine”,\n" +
                "“add term”, “translate” and more.\n" +
                "Right-click for voice command settings.");
            _headerPanel.Controls.Add(_btnVoice);

            // ─── Add comment button (211) ────────────────────────────
            // The comment strip at the bottom has its own "+ Add comment",
            // but the strip is hidden when a segment has no comments, so the
            // header carries the way in for the first one.
            _btnAddComment = new Button
            {
                Text = "💬", // 💬
                Font = new Font("Segoe UI Emoji", UiScale.FontSize(8.5f)),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(120, 120, 120),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Dock = DockStyle.Right,
                Size = new Size(UiScale.Pixels(24), UiScale.Pixels(24)),
                TabStop = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                UseCompatibleTextRendering = true,
                Visible = false
            };
            _btnAddComment.FlatAppearance.BorderSize = 0;
            _btnAddComment.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 220, 220);
            Action addComment = () => { if (CommentCard.Debounce(ref _lastAddClick)) CommentAddRequested?.Invoke(this, EventArgs.Empty); };
            _btnAddComment.Click += (s, e) => addComment();
            Core.ClickThrough.Attach(_btnAddComment, addComment);
            fontButtonTip.SetToolTip(_btnAddComment,
                "Add a comment to this segment\n" +
                "\n" +
                "On the selected target words, or on the whole segment\n" +
                "when nothing is selected.");
            _headerPanel.Controls.Add(_btnAddComment);

            // Main flow panel for term blocks (same factory RebuildFlowPanel uses, #95)
            _flowPanel = CreateFlowPanel();

            // The active segment's Studio comments (211). Docked Bottom, added
            // between the Fill panel and the header so it docks above nothing
            // but the pane's bottom edge; hidden (0 px) with no comments.
            _commentStrip = new CommentStrip(editable: true) { Font = Font };
            _commentStrip.EditRequested += c => CommentEditRequested?.Invoke(this, c);
            _commentStrip.DeleteRequested += c => CommentDeleteRequested?.Invoke(this, c);
            _commentStrip.AddRequested += () => CommentAddRequested?.Invoke(this, EventArgs.Empty);

            Controls.Add(_flowPanel);
            Controls.Add(_commentStrip);
            Controls.Add(_headerPanel);

            _matcher = new TermMatcher();

            ResumeLayout(false);
        }

        /// <summary>
        /// Sets the project termbase ID (shown in pink).
        /// Call this whenever settings change. Pass -1 for no project termbase.
        /// </summary>
        public void SetProjectTermbaseId(long id)
        {
            _projectTermbaseId = id;
        }

        /// <summary>
        /// A full read of a Supervertaler database, made by <see cref="ReadTermbase"/>
        /// and put in place by <see cref="SwapInTermbase"/>. Holds the open reader
        /// until the swap takes it over; disposing it closes the reader if the
        /// swap never happened, so a refused or failed swap leaks no connection.
        /// </summary>
        public sealed class TermbaseRead : IDisposable
        {
            public string DbPath { get; internal set; }
            public Dictionary<string, List<TermEntry>> Index { get; internal set; }
            public string StatusText { get; internal set; }
            internal TermbaseReader Reader;
            public void Dispose() { Reader?.Dispose(); Reader = null; }
        }

        /// <summary>
        /// Reads every Supervertaler term on a connection of its own, so it is
        /// safe on a background thread: it touches nothing the panel is using.
        /// Null when the database cannot be opened (<paramref name="error"/> says
        /// why). A read that fails part-way throws, with the connection closed.
        ///
        /// This replaced LoadTermbase, which read straight into the live index -
        /// on the UI thread from ↻, F5 and a document opening in another
        /// project, where the read took ~53 s on a real project until 18.20.205.
        /// </summary>
        public static TermbaseRead ReadTermbase(string dbPath, HashSet<long> disabledTermbaseIds,
            bool globalCaseSensitive, string projectSourceLang, out string error)
        {
            error = null;
            var reader = new TermbaseReader(dbPath);
            try
            {
                if (!reader.Open())
                {
                    error = reader.LastError ?? "the database could not be opened";
                    return null;
                }

                var index = reader.LoadAllTerms(disabledTermbaseIds, globalCaseSensitive, projectSourceLang);
                var termbases = reader.GetTermbases();
                int enabledCount = 0;
                int totalTerms = 0;
                foreach (var tb in termbases)
                {
                    if (disabledTermbaseIds == null || !disabledTermbaseIds.Contains(tb.Id))
                    {
                        enabledCount++;
                        totalTerms += tb.TermCount;
                    }
                }

                var read = new TermbaseRead
                {
                    DbPath = dbPath,
                    Index = index,
                    StatusText = enabledCount == termbases.Count
                        ? $"{termbases.Count} termbases, {totalTerms} terms"
                        : $"{enabledCount}/{termbases.Count} termbases, {totalTerms} terms",
                    Reader = reader
                };
                reader = null; // the read owns it now
                return read;
            }
            finally
            {
                reader?.Dispose();
            }
        }

        /// <summary>
        /// Puts a <see cref="ReadTermbase"/> result in place: its terms replace
        /// the Supervertaler entries (MultiTerm entries kept), its reader becomes
        /// the one edits are re-read through, and the status line follows. UI
        /// thread only. Returns false, changing nothing, when the index changed
        /// after <paramref name="versionWhenReadStarted"/> - an add or edit landed
        /// during the read and may be missing from it; read again.
        /// </summary>
        public bool SwapInTermbase(TermbaseRead read, int versionWhenReadStarted)
        {
            if (read == null || !_matcher.ReplaceSupervertalerEntries(read.Index, versionWhenReadStarted))
                return false;

            var old = _reader;
            _reader = read.Reader;
            read.Reader = null;
            _currentDbPath = read.DbPath;
            try { old?.Dispose(); } catch { /* closing a connection must not undo the swap */ }
            SetStatusLabel(read.StatusText);
            return true;
        }

        /// <summary>Shows why the termbase could not be loaded. Any thread.</summary>
        public void ShowTermbaseProblem(string text) => SetStatusLabel(text);

        // Thread-safe status-label setter. Termbase loads read on a background
        // thread (so editor activation isn't blocked by 2 min of cold-SQLite
        // reads on x64 Studio 2026) and may report a problem from there.
        // Touching _statusLabel.Text from a worker thread would throw on debug
        // builds and is undefined behaviour on release; marshal via Invoke.
        private void SetStatusLabel(string text)
        {
            if (_statusLabel == null) return;
            if (_statusLabel.InvokeRequired)
            {
                try { _statusLabel.BeginInvoke(new Action<string>(SetStatusLabel), text); } catch { }
            }
            else
            {
                _statusLabel.Text = text;
            }
        }

        // ─── Voice indicator (header 🎤) ─────────────────────────────

        /// <summary>
        /// Voice states pushed by VoiceControlManager. Thread-safe.
        /// 0 = off (grey), 1 = starting/downloading (orange), 2 = listening (green).
        /// </summary>
        public void SetVoiceState(int state, string tooltipStatus = null)
        {
            if (_btnVoice == null) return;
            if (_btnVoice.InvokeRequired)
            {
                try { _btnVoice.BeginInvoke(new Action<int, string>(SetVoiceState), state, tooltipStatus); } catch { }
                return;
            }
            switch (state)
            {
                case 2: _btnVoice.ForeColor = Color.FromArgb(60, 160, 80); break;   // listening
                case 1: _btnVoice.ForeColor = Color.FromArgb(220, 150, 40); break;  // starting
                default: _btnVoice.ForeColor = Color.FromArgb(160, 160, 160); break; // off
            }
            // Show download/model progress while starting; otherwise leave the
            // match-count status alone.
            if (state == 1 && !string.IsNullOrEmpty(tooltipStatus))
                SetStatusLabel(tooltipStatus);
        }

        /// <summary>
        /// Flashes a heard voice command in the status label for two seconds,
        /// then restores whatever the label showed before. Thread-safe.
        /// </summary>
        /// <param name="milliseconds">
        /// How long it stays up. Two seconds is right for echoing a command that just
        /// ran - the effect is visible in the document anyway. It is not enough for a
        /// message that is the ONLY thing that happened, such as a selection being
        /// refused: that has to survive the moment the translator looks up.
        /// </param>
        public void FlashVoiceCommand(string phrase, int milliseconds = 2000)
        {
            if (_statusLabel == null) return;
            if (_statusLabel.InvokeRequired)
            {
                try { _statusLabel.BeginInvoke(new Action<string, int>(FlashVoiceCommand), phrase, milliseconds); } catch { }
                return;
            }

            if (_voiceFlashTimer == null)
            {
                _voiceFlashTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                _voiceFlashTimer.Tick += (s, e) =>
                {
                    _voiceFlashTimer.Stop();
                    _statusLabel.Text = _statusBeforeVoiceFlash ?? "";
                    _statusBeforeVoiceFlash = null;
                };
            }
            if (!_voiceFlashTimer.Enabled)
                _statusBeforeVoiceFlash = _statusLabel.Text; // don't capture a previous flash
            _statusLabel.Text = "🎤 “" + phrase + "”";
            _voiceFlashTimer.Stop();
            _voiceFlashTimer.Interval = Math.Max(500, milliseconds);
            _voiceFlashTimer.Start();
        }

        /// <summary>
        /// Adds a single term entry to the in-memory index without reloading the database.
        /// Call this after InsertTerm() for an incremental update.
        /// </summary>
        public void AddTermToIndex(TermEntry entry)
        {
            _matcher.AddEntry(entry);
        }

        /// <summary>
        /// Incrementally records a synonym added to an existing indexed entry.
        /// Returns false when the entry is not in the index (caller should
        /// fall back to a full reload).
        /// </summary>
        public bool AddSynonymToIndex(long termId, string text, bool isSourceSynonym)
        {
            return _matcher.AddSynonymToEntry(termId, text, isSourceSynonym);
        }

        /// <summary>
        /// Removes a term from the in-memory index by its ID.
        /// Call this after DeleteTerm() for an incremental update.
        /// </summary>
        public void RemoveTermFromIndex(long termId)
        {
            _matcher.RemoveEntry(termId);
        }

        /// <summary>
        /// Re-reads just these terms from the loaded database and swaps them into
        /// the index - what an edit needs, instead of a full reload. The rows go
        /// through the same LoadAllTerms code as a full load, with the same
        /// switched-off termbases, case setting and project direction, so each
        /// comes back exactly as a reload would have produced it.
        ///
        /// Returns false when there is no loaded database to read from; the
        /// caller then falls back to a full reload.
        /// </summary>
        public bool RefreshTermsInIndex(ICollection<long> termIds, HashSet<long> disabledTermbaseIds,
            bool globalCaseSensitive, string projectSourceLang)
        {
            if (_reader == null || termIds == null) return false;
            var fragment = _reader.LoadAllTerms(disabledTermbaseIds, globalCaseSensitive, projectSourceLang,
                onlyTermIds: new List<long>(termIds));
            _matcher.ReplaceEntries(termIds, fragment);
            return true;
        }

        /// <summary>See <see cref="TermMatcher.Version"/>. Read it before a background read.</summary>
        public int IndexVersion => _matcher.Version;

        /// <summary>
        /// Returns all loaded termbase term entries from the in-memory index.
        /// Used for termbase injection into AI translation prompts.
        /// </summary>
        public List<TermEntry> GetAllLoadedTerms()
        {
            return _matcher.GetAllEntries();
        }

        /// <summary>
        /// Enables/disables suffix-tolerant matching (Korean/Japanese particle
        /// attachment) on the underlying matcher. Set from the editor view part
        /// based on the project source language and the user's setting.
        /// </summary>
        public void SetSuffixTolerant(bool enabled)
        {
            if (_matcher != null)
                _matcher.SuffixTolerant = enabled;
        }

        /// <summary>
        /// Merges MultiTerm terms into the existing TermMatcher index.
        /// Call after LoadTermbase() to add MultiTerm entries alongside Supervertaler terms.
        /// </summary>
        public void MergeMultiTermEntries(Dictionary<string, List<TermEntry>> multiTermIndex,
            List<MultiTermTermbaseInfo> infos)
        {
            _matcher.MergeIndex(multiTermIndex);

            // Build and store MultiTerm status suffix so it persists across UpdateSegment() calls
            if (infos != null && infos.Count > 0)
            {
                int mtCount = 0;
                int mtTerms = 0;
                foreach (var info in infos)
                {
                    if (info.LoadMode != MultiTermLoadMode.Failed)
                    {
                        mtCount++;
                        mtTerms += info.TermCount;
                    }
                }
                if (mtCount > 0)
                {
                    _multiTermStatusSuffix = $" + {mtCount} MultiTerm, {mtTerms:N0} terms";
                }
            }
        }

        /// <summary>
        /// Removes all MultiTerm entries from the TermMatcher index.
        /// Called before reloading MultiTerm termbases (e.g. on project switch).
        /// </summary>
        public void ClearMultiTermEntries()
        {
            _matcher.RemoveMultiTermEntries();
            _multiTermStatusSuffix = "";
        }

        /// <summary>
        /// Updates the display with a new source segment.
        /// Call this when the active segment changes in Trados Studio.
        /// </summary>
        public void UpdateSegment(string sourceText)
        {
            // #95: layout is resumed in a finally. It used to be resumed only on the
            // normal path, so one exception mid-render left the panel suspended for
            // good - WinForms counts suspensions, and every later render added one
            // and removed one, never reaching zero. The header kept reporting
            // matches while the panel drew two words, and nothing short of a Studio
            // restart cleared it.
            _flowPanel.SuspendLayout();
            try
            {
                _flowPanel.Controls.Clear();

                if (string.IsNullOrWhiteSpace(sourceText))
                {
                    _statusLabel.Text = "";
                    MatchCount = 0;
                    return;
                }

                int maxBlockWidth = _flowPanel.ClientSize.Width
                    - _flowPanel.Padding.Horizontal
                    - UiScale.Pixels(4); // margin allowance
                if (maxBlockWidth < 60) maxBlockWidth = 60;

                var built = BuildSegmentBlocks(sourceText, maxBlockWidth);
                int matchCount = 0;
                int wordCount = 0;
                foreach (var ctrl in built)
                {
                    _flowPanel.Controls.Add(ctrl);
                    if (ctrl is TermBlock) matchCount++;
                    wordCount++;
                }

                MatchCount = matchCount;

                _statusLabel.Text = (matchCount > 0
                    ? $"\u2713 Found {matchCount} terms in {wordCount} words"
                    : $"{wordCount} words, no matches") + _multiTermStatusSuffix;
            }
            finally
            {
                _flowPanel.ResumeLayout(true);
            }
        }

        /// <summary>
        /// Replaces the flow panel with a fresh one (#95): the one guaranteed way
        /// out of any display state, whatever caused it - a leaked layout
        /// suspension, a control left half-added. The new panel takes the old one's
        /// place in the z-order, which matters because Dock.Fill is resolved against
        /// the header's Dock.Top by that order. The caller re-renders afterwards.
        /// </summary>
        public void RebuildFlowPanel()
        {
            var old = _flowPanel;
            var fresh = CreateFlowPanel();
            SuspendLayout();
            try
            {
                int index = old != null ? Controls.IndexOf(old) : -1;
                if (old != null)
                {
                    try { old.Paint -= FlowPanelPaintSelectionBand; } catch { }
                    Controls.Remove(old);
                }
                Controls.Add(fresh);
                if (index >= 0) Controls.SetChildIndex(fresh, index);
                _flowPanel = fresh;
                _statusLabel.Text = "";
                MatchCount = 0;
            }
            finally
            {
                ResumeLayout(true);
            }
            try { old?.Dispose(); } catch { }
        }

        private FlowLayoutPanel CreateFlowPanel()
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                WrapContents = true,
                Padding = new Padding(UiScale.Pixels(4)),
                BackColor = Color.White,
                FlowDirection = FlowDirection.LeftToRight
            };
            // Joins adjacent highlighted words into one band; the gaps between
            // controls are the panel's to paint, not any word's.
            panel.Paint += FlowPanelPaintSelectionBand;
            return panel;
        }

        /// <summary>
        /// Builds TermBlock / WordLabel widgets for a source segment using the
        /// already-loaded matcher and project-termbase context. Matched-source
        /// tokens become TermBlocks (in match order, ShortcutIndex 0..N-1);
        /// unmatched tokens become WordLabels.
        ///
        /// Edit / Delete / NonTranslatable events always bubble up to this
        /// control's events so the existing right-click menu wiring works
        /// regardless of where the block is hosted. The TermInsertRequested
        /// bubble is opt-in via <paramref name="wireInsertBubble"/>: the docked
        /// panel passes true so chip clicks reach the existing
        /// OnTermInsertRequested handler; the floating popup passes false and
        /// wires its own handler so mouse clicks and Enter share a single
        /// well-defined insertion path (otherwise the bubble fires alongside
        /// the popup's own close-and-insert flow and the term gets inserted
        /// twice).
        /// </summary>
        public List<Control> BuildSegmentBlocks(string sourceText, int maxBlockWidth,
            bool wireInsertBubble = true)
        {
            var result = new List<Control>();
            if (string.IsNullOrWhiteSpace(sourceText) || _matcher == null)
                return result;

            var tokens = _matcher.Tokenize(sourceText);
            int shortcutIndex = 0;

            foreach (var token in tokens)
            {
                if (token.IsLineBreak)
                    continue;

                if (token.HasMatch)
                {
                    bool isProject = false;
                    if (_projectTermbaseId >= 0)
                    {
                        foreach (var m in token.Matches)
                            if (m.TermbaseId == _projectTermbaseId) { isProject = true; break; }
                    }

                    bool isNonTranslatable = false;
                    foreach (var m in token.Matches)
                        if (m.IsNonTranslatable) { isNonTranslatable = true; break; }

                    bool isMultiTerm = true;
                    foreach (var m in token.Matches)
                        if (!m.IsMultiTerm) { isMultiTerm = false; break; }

                    // Sort entries: non-MultiTerm first (Supervertaler takes priority),
                    // then project termbase entries, then by ranking ASC
                    var sortedEntries = token.Matches;
                    if (sortedEntries.Count > 1)
                    {
                        sortedEntries = new List<TermEntry>(sortedEntries);
                        sortedEntries.Sort((a, b) =>
                        {
                            if (a.IsMultiTerm != b.IsMultiTerm) return a.IsMultiTerm ? 1 : -1;
                            if (_projectTermbaseId >= 0)
                            {
                                bool aProj = a.TermbaseId == _projectTermbaseId;
                                bool bProj = b.TermbaseId == _projectTermbaseId;
                                if (aProj != bProj) return aProj ? -1 : 1;
                            }
                            return a.Ranking.CompareTo(b.Ranking);
                        });
                    }

                    bool isForbidden = sortedEntries.Count > 0 && sortedEntries[0].Forbidden;

                    var block = new TermBlock(token.Text, sortedEntries, shortcutIndex, isProject, isNonTranslatable, isMultiTerm, token.AbbreviationMatchIds, isForbidden)
                    {
                        Font = Font,
                        MaxWidth = maxBlockWidth,
                        Margin = new Padding(UiScale.Pixels(2), UiScale.Pixels(1), UiScale.Pixels(2), UiScale.Pixels(1))
                    };

                    if (wireInsertBubble)
                        block.TermInsertRequested += (s, args) => TermInsertRequested?.Invoke(s, args);
                    block.TermEditRequested += (s, args) => TermEditRequested?.Invoke(s, args);
                    block.TermDeleteRequested += (s, args) => TermDeleteRequested?.Invoke(s, args);
                    block.TermNonTranslatableToggled += (s, args) => TermNonTranslatableToggled?.Invoke(s, args);

                    result.Add(block);
                    shortcutIndex++;
                }
                else
                {
                    result.Add(new WordLabel(token.Text) { Font = Font });
                }
            }

            return result;
        }

        /// <summary>
        /// Returns the TermEntry and abbreviation-match flag for the given 1-based shortcut index.
        /// When matchedViaAbbreviation is true, the caller should insert TargetAbbreviation
        /// instead of TargetTerm. matchedSourceText is the occurrence exactly as it
        /// appears in the segment, for TermCaseAdapter.
        /// </summary>
        public (TermEntry entry, bool matchedViaAbbreviation, string matchedSourceText) GetTermByIndex(int oneBasedIndex)
        {
            foreach (Control ctrl in _flowPanel.Controls)
            {
                var block = ctrl as TermBlock;
                if (block != null && (block.ShortcutIndex + 1) == oneBasedIndex)
                    return (block.PrimaryEntry, block.IsAbbreviationMatch, block.SourceText);
            }
            return (null, false, null);
        }

        /// <summary>
        /// Returns all current matched term blocks for TermPicker.
        /// Each item contains: 1-based index, source text, all entries (with synonyms).
        /// Duplicate source terms (same term matched at multiple positions) are merged
        /// into a single entry so each term appears only once in the picker.
        /// </summary>
        public List<TermPickerMatch> GetCurrentMatches()
        {
            var results = new List<TermPickerMatch>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (Control ctrl in _flowPanel.Controls)
            {
                var block = ctrl as TermBlock;
                if (block != null && block.PrimaryEntry != null)
                {
                    var key = block.PrimaryEntry.SourceTerm ?? "";

                    if (seen.TryGetValue(key, out int existingIdx))
                    {
                        // Merge entries into the existing match (skip duplicate)
                        var existing = results[existingIdx];
                        foreach (var entry in block.Entries)
                        {
                            if (!existing.AllEntries.Contains(entry))
                                existing.AllEntries.Add(entry);
                        }
                        // Promote to project termbase if either occurrence is
                        if (block.IsProjectTermbase)
                            existing.IsProjectTermbase = true;
                    }
                    else
                    {
                        seen[key] = results.Count;
                        results.Add(new TermPickerMatch
                        {
                            Index = results.Count + 1, // renumber sequentially
                            SourceText = block.PrimaryEntry.SourceTerm,
                            MatchedSourceText = block.SourceText,
                            PrimaryEntry = block.PrimaryEntry,
                            AllEntries = new List<TermEntry>(block.Entries),
                            IsProjectTermbase = block.IsProjectTermbase
                        });
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Clears the display.
        /// </summary>
        public void Clear()
        {
            _flowPanel.Controls.Clear();
            _statusLabel.Text = "";
            MatchCount = 0;
            UpdateComments(null, documentOpen: false);
        }

        /// <summary>
        /// Highlights the run of displayed words covered by the editor's
        /// current source selection, so the eye lands on the right part of a
        /// long segment. Pass null/empty to clear.
        ///
        /// The editor selects over the raw segment text while this panel shows
        /// a tokenised rendering (tags stripped, whitespace normalised), so
        /// the two sides are matched on a whitespace-free "squashed" form of
        /// the text — immune to tokenisation spacing differences. The selection
        /// is additionally reduced to the tokenizer's renderable character set
        /// (TermMatcher.SquashToRenderable): the editor text keeps brackets and
        /// other punctuation the tokenizer drops — "(101, 201)" renders as
        /// "101, 201" — and one such character would otherwise kill the whole
        /// match. Partial-word selections highlight the whole covered token,
        /// which is the right visual grain for an eye anchor.
        /// </summary>
        /// <param name="selectedText">The selection as reported by
        /// DocumentSelection.Source.ToString().</param>
        /// <param name="approxOffset">The selection start's cursor position from
        /// ContentSelectionInfo, in editor text coordinates. Used only to pick
        /// the right occurrence when the selected phrase appears more than once
        /// in the segment, so approximate is fine.</param>
        public void HighlightEditorSelection(string selectedText, int approxOffset)
        {
            var controls = new List<Control>();
            foreach (Control c in _flowPanel.Controls)
                if (c is TermBlock || c is WordLabel) controls.Add(c);
            if (controls.Count == 0) return;

            var squashedSel = Core.TermMatcher.SquashToRenderable(selectedText);
            if (squashedSel.Length == 0)
            {
                ApplySelectionHighlight(controls, -1, -1);
                return;
            }

            // Squashed display text + per-character owner-control index.
            var sb = new System.Text.StringBuilder();
            var owner = new List<int>();
            int displayLenWithSpaces = 0;
            for (int i = 0; i < controls.Count; i++)
            {
                var tb = controls[i] as TermBlock;
                string t = tb != null ? tb.SourceText : controls[i].Text;
                if (string.IsNullOrEmpty(t)) continue;
                displayLenWithSpaces += t.Length + 1; // + the joining space
                foreach (var ch in t)
                {
                    if (char.IsWhiteSpace(ch)) continue;
                    sb.Append(ch);
                    owner.Add(i);
                }
            }
            var squashedDoc = sb.ToString();
            if (squashedDoc.Length == 0)
            {
                ApplySelectionHighlight(controls, -1, -1);
                return;
            }

            var starts = new List<int>();
            int searchFrom = 0;
            while (searchFrom <= squashedDoc.Length - squashedSel.Length)
            {
                int k = squashedDoc.IndexOf(squashedSel, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (k < 0) break;
                starts.Add(k);
                searchFrom = k + 1;
            }
            if (starts.Count == 0)
            {
                // Selection spans something the panel doesn't render the same
                // way (an inline tag, usually). No anchor is better than a
                // wrong one.
                ApplySelectionHighlight(controls, -1, -1);
                return;
            }

            // Repeated phrase: pick the occurrence nearest the editor cursor.
            // The cursor position counts spaces, the squashed text doesn't, so
            // scale it into squashed coordinates before comparing.
            int best = starts[0];
            if (starts.Count > 1)
            {
                long scaled = (long)approxOffset * squashedDoc.Length
                    / Math.Max(1, displayLenWithSpaces);
                int target = (int)Math.Max(0, Math.Min(scaled, squashedDoc.Length));
                foreach (var s in starts)
                    if (Math.Abs(s - target) < Math.Abs(best - target)) best = s;
            }

            ApplySelectionHighlight(controls, owner[best], owner[best + squashedSel.Length - 1]);
        }

        /// <summary>
        /// Highlights the term chips whose translation the editor's TARGET
        /// selection covers – the reverse lookup of
        /// <see cref="HighlightEditorSelection"/>. There is no word alignment
        /// between source and target, so plain (unmatched) words are never
        /// highlighted from a target selection; only chips whose known target
        /// renderings (translation, abbreviation, synonyms) appear in the
        /// selected text light up. Pass null/empty to clear.
        /// </summary>
        public void HighlightTargetSelection(string selectedText)
        {
            var selNorm = NormaliseForTargetMatch(selectedText);

            foreach (Control c in _flowPanel.Controls)
            {
                var wl = c as WordLabel;
                if (wl != null) { wl.SelectionHighlighted = false; continue; }
                var tb = c as TermBlock;
                if (tb == null) continue;
                tb.SelectionHighlighted = selNorm.Length > 0
                    && TargetSelectionCoversChip(selNorm, tb.GetTargetMatchCandidates());
            }

            _flowPanel.Invalidate();
        }

        private static bool TargetSelectionCoversChip(string selNorm, List<string> candidates)
        {
            foreach (var candidate in candidates)
            {
                var candNorm = NormaliseForTargetMatch(candidate);
                if (candNorm.Length == 0) continue;

                // Selection spans the whole translation (possibly along with
                // other text). Whole-word occurrence only – with "as" for a
                // candidate, a bare Contains would light up on "phase".
                if (ContainsWholeWords(selNorm, candNorm))
                    return true;

                // Selection is a piece of the translation ("radiating elem").
                // Minimum length keeps two-letter selections from lighting up
                // half the panel.
                if (selNorm.Length >= 3
                    && candNorm.IndexOf(selNorm, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>Collapses all whitespace runs (including NBSP) to single
        /// spaces and trims, so editor text and termbase text compare on
        /// wording rather than spacing.</summary>
        private static string NormaliseForTargetMatch(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch)) { pendingSpace = sb.Length > 0; continue; }
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>True when <paramref name="needle"/> occurs in
        /// <paramref name="haystack"/> with non-alphanumeric characters (or the
        /// string edge) on both sides.</summary>
        private static bool ContainsWholeWords(string haystack, string needle)
        {
            int from = 0;
            while (from <= haystack.Length - needle.Length)
            {
                int k = haystack.IndexOf(needle, from, StringComparison.OrdinalIgnoreCase);
                if (k < 0) return false;
                bool leftOk = k == 0 || !char.IsLetterOrDigit(haystack[k - 1]);
                int end = k + needle.Length;
                bool rightOk = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
                if (leftOk && rightOk) return true;
                from = k + 1;
            }
            return false;
        }

        /// <summary>
        /// Gives a second rendering of the panel's segment – the TermLens
        /// popup's – the same editor-selection highlight this panel shows
        /// (212; the popup used to show none). Copied word by word rather
        /// than worked out again, so the two can never disagree and nothing
        /// new is remembered. Applied only when both show the same words in
        /// the same order; otherwise nothing is highlighted (no anchor is
        /// better than a wrong one). Returns whether it was applied.
        /// </summary>
        internal bool CopySelectionHighlightTo(IList<Control> rendering)
        {
            if (rendering == null) return false;
            var mine = new List<Control>();
            foreach (Control c in _flowPanel.Controls)
                if (c is TermBlock || c is WordLabel) mine.Add(c);
            var theirs = new List<Control>();
            foreach (var c in rendering)
                if (c is TermBlock || c is WordLabel) theirs.Add(c);
            if (mine.Count == 0 || mine.Count != theirs.Count) return false;

            for (int i = 0; i < mine.Count; i++)
                if (!string.Equals(WordOf(mine[i]), WordOf(theirs[i]), StringComparison.Ordinal)
                    || mine[i].GetType() != theirs[i].GetType())
                    return false;

            for (int i = 0; i < mine.Count; i++)
            {
                bool on = SelectionOn(mine[i]);
                if (theirs[i] is TermBlock tb) tb.SelectionHighlighted = on;
                else if (theirs[i] is WordLabel wl) wl.SelectionHighlighted = on;
            }
            return true;
        }

        private static string WordOf(Control c) => c is TermBlock tb ? tb.SourceText : c.Text;

        private static bool SelectionOn(Control c) =>
            c is TermBlock tb ? tb.SelectionHighlighted : c is WordLabel wl && wl.SelectionHighlighted;

        /// <summary>Clears any editor-selection highlight without touching the
        /// rest of the display.</summary>
        public void ClearEditorSelectionHighlight()
        {
            var controls = new List<Control>();
            foreach (Control c in _flowPanel.Controls)
                if (c is TermBlock || c is WordLabel) controls.Add(c);
            ApplySelectionHighlight(controls, -1, -1);
        }

        private static string SquashWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (var ch in text)
                if (!char.IsWhiteSpace(ch)) sb.Append(ch);
            return sb.ToString();
        }

        private void ApplySelectionHighlight(List<Control> controls, int first, int last)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                bool on = first >= 0 && i >= first && i <= last;
                var tb = controls[i] as TermBlock;
                if (tb != null) { tb.SelectionHighlighted = on; continue; }
                var wl = controls[i] as WordLabel;
                if (wl != null) wl.SelectionHighlighted = on;
            }

            // The band BETWEEN words lives on the panel, not on any control.
            _flowPanel.Invalidate();
        }

        /// <summary>
        /// Fills the gaps between adjacent highlighted words so a selection
        /// reads as one continuous band instead of a row of separate blocks.
        ///
        /// Each word is its own control in a FlowLayoutPanel, and a control can
        /// only paint inside its own bounds - the space between them belongs to
        /// the panel. The panel paints before its children, so filling the gaps
        /// here sits behind the words and joins them up.
        ///
        /// Only gaps between CONSECUTIVE highlighted controls on the same row
        /// are filled. Painting from the first highlighted control to the last
        /// would bridge over any unhighlighted word in between, putting yellow
        /// around a word that is not selected.
        /// </summary>
        /// <para>Static and driven by the sender, so the TermLens popup's own
        /// panel paints the same band (212).</para>
        internal static void FlowPanelPaintSelectionBand(object sender, PaintEventArgs e)
        {
            var panel = sender as Control;
            if (panel == null) return;
            Rectangle previous = Rectangle.Empty;
            bool havePrevious = false;

            using (var brush = new SolidBrush(TermBlock.SelectionHighlightFill))
            {
                foreach (Control c in panel.Controls)
                {
                    Rectangle band;
                    if (!TryGetSelectionBand(c, e.Graphics, out band))
                    {
                        havePrevious = false;   // run broken by an unselected word
                        continue;
                    }

                    // Vertical overlap rather than equal Top: a TermBlock and a
                    // bare word are different heights and sit at different
                    // offsets, so identical Tops cannot be assumed.
                    bool sameRow = havePrevious
                        && band.Top < previous.Bottom
                        && band.Bottom > previous.Top
                        && band.Left >= previous.Right;

                    if (sameRow && band.Left > previous.Right)
                    {
                        int top    = Math.Min(previous.Top, band.Top);
                        int bottom = Math.Max(previous.Bottom, band.Bottom);
                        e.Graphics.FillRectangle(
                            brush,
                            previous.Right, top,
                            band.Left - previous.Right, bottom - top);
                    }

                    previous = band;
                    havePrevious = true;
                }
            }
        }

        private static bool TryGetSelectionBand(Control c, Graphics g, out Rectangle band)
        {
            band = Rectangle.Empty;

            var wl = c as WordLabel;
            if (wl != null)
            {
                if (!wl.SelectionHighlighted) return false;
                band = wl.Bounds;           // the label fills its whole bounds
                return true;
            }

            var tb = c as TermBlock;
            if (tb != null)
            {
                if (!tb.SelectionHighlighted) return false;
                band = tb.GetSelectionBandBounds(g);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Sets the panel font size (in points). Call this on startup with the
        /// persisted value, or when the user changes it via Settings.
        /// </summary>
        public void SetFontSize(float sizeInPoints)
        {
            sizeInPoints = Math.Max(7f, Math.Min(16f, sizeInPoints));
            Font = new Font("Segoe UI", sizeInPoints, FontStyle.Regular);
        }

        private void OnFontIncrease(object sender, EventArgs e)
        {
            var newSize = Math.Min(Font.Size + 0.5f, 16f);
            Font = new Font(Font.FontFamily, newSize, Font.Style);
            FontSizeChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnFontDecrease(object sender, EventArgs e)
        {
            var newSize = Math.Max(Font.Size - 0.5f, 7f);
            Font = new Font(Font.FontFamily, newSize, Font.Style);
            FontSizeChanged?.Invoke(this, EventArgs.Empty);
        }

        // v4.19.113 – ↻ refresh button click handler.
        // Brief visual cue (button flips to ✓ + disables for 500 ms) so
        // the user sees the click registered even when the reload is
        // sub-second. Mirrors the Workbench v1.10.68 UX.
        private void OnRefreshClicked(object sender, EventArgs e)
        {
            try
            {
                _btnRefresh.Enabled = false;
                _btnRefresh.Text = "✓";
                RefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                var restoreTimer = new System.Windows.Forms.Timer { Interval = 500 };
                restoreTimer.Tick += (s, _) =>
                {
                    restoreTimer.Stop();
                    restoreTimer.Dispose();
                    try
                    {
                        if (_btnRefresh != null && !_btnRefresh.IsDisposed)
                        {
                            _btnRefresh.Enabled = true;
                            _btnRefresh.Text = "↻";
                        }
                    }
                    catch { /* widget gone */ }
                };
                restoreTimer.Start();
            }
        }

        // ─── License gating ────────────────────────────────────────

        private Panel _licenseOverlay;

        /// <summary>
        /// Shows a license-required overlay that covers the TermLens panel.
        /// </summary>
        public void ShowLicenseRequired()
        {
            if (_licenseOverlay != null) return;

            _licenseOverlay = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White
            };

            var lbl = new Label
            {
                Text = "Your trial has expired.\nClick the \u2699 button above to open Settings \u2192 Licence\nand enter a licence key.",
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.FromArgb(100, 100, 100)
            };

            _licenseOverlay.Controls.Add(lbl);
            Controls.Add(_licenseOverlay);
            _licenseOverlay.BringToFront();
        }

        /// <summary>
        /// Hides the license-required overlay after activation.
        /// </summary>
        public void HideLicenseRequired()
        {
            if (_licenseOverlay == null) return;
            Controls.Remove(_licenseOverlay);
            _licenseOverlay.Dispose();
            _licenseOverlay = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _reader?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
