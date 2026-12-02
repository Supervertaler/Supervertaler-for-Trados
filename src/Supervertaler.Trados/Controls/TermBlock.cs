using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Displays a single source word/phrase with its translation(s) underneath.
    /// Port of Supervertaler's TermBlock widget.
    ///
    /// Layout:
    ///   ┌──────────────────────┐
    ///   │  source_text         │
    ///   │  target_translation  │
    ///   │  [+N] shortcut badge │
    ///   └──────────────────────┘
    /// </summary>
    public class TermBlock : Control
    {
        // Colors matching Supervertaler's scheme
        private static readonly Color ProjectBg = ColorTranslator.FromHtml("#FFE5F0");
        private static readonly Color ProjectHover = ColorTranslator.FromHtml("#FFD0E8");
        private static readonly Color RegularBg = ColorTranslator.FromHtml("#D6EBFF");
        private static readonly Color RegularHover = ColorTranslator.FromHtml("#BBDEFB");
        private static readonly Color NonTranslatableBg = ColorTranslator.FromHtml("#FFF3D0");
        private static readonly Color NonTranslatableHover = ColorTranslator.FromHtml("#FFE8A0");
        private static readonly Color MultiTermBg = ColorTranslator.FromHtml("#D4EDDA");
        private static readonly Color MultiTermHover = ColorTranslator.FromHtml("#B8D9C0");
        private static readonly Color AbbreviationBg = ColorTranslator.FromHtml("#E8DAFF");
        private static readonly Color AbbreviationHover = ColorTranslator.FromHtml("#D8C8FF");
        private static readonly Color SeparatorColor = Color.FromArgb(180, 180, 180);
        private static readonly Color ForbiddenBg = ColorTranslator.FromHtml("#E53935");
        private static readonly Color ForbiddenHover = ColorTranslator.FromHtml("#C62828");

        private bool _isHovered;
        private bool _isCurrent;
        private readonly List<TermEntry> _entries;
        private readonly string _sourceText;
        private readonly int _shortcutIndex; // -1 = no shortcut
        private readonly bool _isProjectTermbase;
        private readonly bool _isNonTranslatable;
        private readonly bool _isMultiTerm;
        private readonly bool _isForbidden;
        private readonly HashSet<long> _abbreviationMatchIds;

        public event EventHandler<TermInsertEventArgs> TermInsertRequested;
        public event EventHandler<TermEditEventArgs> TermEditRequested;
        public event EventHandler<TermEditEventArgs> TermDeleteRequested;
        public event EventHandler<TermEditEventArgs> TermNonTranslatableToggled;

        /// <summary>
        /// Maximum width in pixels. When set, the block clamps to this width
        /// and long source/target text is truncated with an ellipsis.
        /// 0 = no limit (default).
        /// </summary>
        private int _maxWidth;
        public int MaxWidth
        {
            get => _maxWidth;
            set
            {
                if (_maxWidth == value) return;
                _maxWidth = value;
                CalculateSize();
                Invalidate();
            }
        }

        public TermBlock(string sourceText, List<TermEntry> entries, int shortcutIndex = -1,
            bool isProjectTermbase = false, bool isNonTranslatable = false, bool isMultiTerm = false,
            HashSet<long> abbreviationMatchIds = null, bool isForbidden = false)
        {
            _sourceText = sourceText;
            _entries = entries ?? new List<TermEntry>();
            _shortcutIndex = shortcutIndex;
            _isProjectTermbase = isProjectTermbase;
            _isNonTranslatable = isNonTranslatable;
            _isMultiTerm = isMultiTerm;
            _isForbidden = isForbidden;
            _abbreviationMatchIds = abbreviationMatchIds ?? new HashSet<long>();

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            Cursor = Cursors.Hand;
            CalculateSize();

            // Right-click context menu for edit/delete/non-translatable
            // (not shown for read-only MultiTerm entries)
            if (!isMultiTerm)
            {
                var contextMenu = new ContextMenuStrip();

                var editItem = new ToolStripMenuItem("Edit Term\u2026");
                editItem.Click += (s, ev) =>
                {
                    if (PrimaryEntry != null)
                        TermEditRequested?.Invoke(this, new TermEditEventArgs
                        {
                            Entry = PrimaryEntry,
                            AllEntries = _entries.AsReadOnly()
                        });
                };
                contextMenu.Items.Add(editItem);

                var toggleNtItem = new ToolStripMenuItem(
                    _isNonTranslatable ? "Mark as Translatable" : "Mark as Non-Translatable");
                toggleNtItem.Click += (s, ev) =>
                {
                    if (PrimaryEntry != null)
                        TermNonTranslatableToggled?.Invoke(this, new TermEditEventArgs { Entry = PrimaryEntry });
                };
                contextMenu.Items.Add(toggleNtItem);

                var deleteItem = new ToolStripMenuItem("Delete Term");
                deleteItem.Click += (s, ev) =>
                {
                    if (PrimaryEntry != null)
                        TermDeleteRequested?.Invoke(this, new TermEditEventArgs { Entry = PrimaryEntry });
                };
                contextMenu.Items.Add(deleteItem);

                ContextMenuStrip = contextMenu;
            }
        }

        /// <summary>
        /// True when the primary entry's termbase is marked as a project termbase by the user.
        /// Controls background color: pink for project termbases, blue for others.
        /// </summary>
        public bool IsProjectTermbase => _isProjectTermbase;
        public bool IsNonTranslatable => _isNonTranslatable;
        public bool IsMultiTerm => _isMultiTerm;
        public bool IsForbidden => _isForbidden;
        public TermEntry PrimaryEntry => _entries.Count > 0 ? _entries[0] : null;
        public IReadOnlyList<TermEntry> Entries => _entries;
        public int ShortcutIndex => _shortcutIndex;

        /// <summary>
        /// The matched source text exactly as it appears in the segment
        /// (e.g. "more preferably" when the termbase stores "More preferably").
        /// Used by TermCaseAdapter so display and insertion follow the
        /// segment's casing rather than the stored casing.
        /// </summary>
        public string SourceText => _sourceText;

        /// <summary>
        /// True if the primary entry was matched via its SourceAbbreviation.
        /// When true, the chip shows TargetAbbreviation and Alt+digit inserts
        /// TargetAbbreviation instead of TargetTerm.
        /// </summary>
        public bool IsAbbreviationMatch =>
            PrimaryEntry != null && _abbreviationMatchIds.Contains(PrimaryEntry.Id);

        /// <summary>
        /// True when this block is the keyboard-focused match in the TermLens
        /// popup. Drawn with a coloured ring around the source word so the
        /// user can see which match Enter will insert. The docked panel never
        /// sets this – only the popup uses it.
        /// </summary>
        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent == value) return;
                _isCurrent = value;
                Invalidate();
            }
        }

        /// <summary>
        /// Soft yellow fill behind the source word when the corresponding text
        /// is selected in the Studio editor. Shared with WordLabel so a
        /// selection reads as one continuous band across matched and
        /// unmatched words alike.
        /// </summary>
        internal static readonly Color SelectionHighlightFill = Color.FromArgb(255, 249, 176);

        private bool _selectionHighlighted;

        /// <summary>
        /// True while the editor's source selection covers this block's word.
        /// Drawn as a plain fill behind the source text; the popup-only
        /// IsCurrent ring takes precedence when both are set.
        /// </summary>
        public bool SelectionHighlighted
        {
            get => _selectionHighlighted;
            set
            {
                if (_selectionHighlighted == value) return;
                _selectionHighlighted = value;
                Invalidate();
            }
        }

        /// <summary>
        /// The selection band's rectangle in the PARENT's coordinates, so the
        /// panel can fill the margins between adjacent highlighted controls and
        /// make the run continuous. Must stay in step with the fill drawn in
        /// <see cref="OnPaint"/>.
        /// </summary>
        internal Rectangle GetSelectionBandBounds(Graphics g)
        {
            int h = (int)Math.Ceiling(g.MeasureString(_sourceText, SourceFont).Height) + 2;
            return new Rectangle(Left, Top + 2, Width, h);
        }

        /// <summary>
        /// Number of extra translations to show in the +N badge.
        /// Includes: other entries - 1, plus the abbreviation pair if it exists
        /// and isn't already the primary display.
        /// </summary>
        private int ExtraCount
        {
            get
            {
                int count = _entries.Count - 1;
                // If the primary entry has an abbreviation pair that isn't the
                // primary display, count it as an extra
                if (PrimaryEntry != null &&
                    !string.IsNullOrEmpty(PrimaryEntry.PrimarySourceAbbreviation) &&
                    !string.IsNullOrEmpty(PrimaryEntry.PrimaryTargetAbbreviation))
                {
                    // If matched via abbreviation, the "extra" is the full term pair
                    // If matched via full term, the "extra" is the abbreviation pair
                    count++;
                }
                return count;
            }
        }

        /// <summary>
        /// The target text to display: TargetAbbreviation when matched via
        /// abbreviation, TargetTerm otherwise.
        /// </summary>
        private string DisplayTargetText
        {
            get
            {
                if (PrimaryEntry == null) return "";
                if (IsAbbreviationMatch && !string.IsNullOrEmpty(PrimaryEntry.PrimaryTargetAbbreviation))
                    return PrimaryEntry.PrimaryTargetAbbreviation;
                return TermCaseAdapter.Adapt(_sourceText, PrimaryEntry.SourceTerm,
                    PrimaryEntry.TargetTerm ?? "");
            }
        }

        /// <summary>
        /// Every target-side rendering this chip could represent: the displayed
        /// (case-adapted) translation, each entry's stored target term and
        /// abbreviation, and all target synonyms. Used by the target-selection
        /// highlight to answer "does the editor's target selection cover this
        /// chip's translation?" – matching is textual, so a rendering the
        /// termbase doesn't know can't match, by design.
        /// </summary>
        internal List<string> GetTargetMatchCandidates()
        {
            var list = new List<string>();
            var shown = DisplayTargetText;
            if (!string.IsNullOrWhiteSpace(shown)) list.Add(shown);
            foreach (var entry in _entries)
            {
                if (entry == null) continue;
                if (!string.IsNullOrWhiteSpace(entry.TargetTerm)) list.Add(entry.TargetTerm);
                var abbr = entry.PrimaryTargetAbbreviation;
                if (!string.IsNullOrWhiteSpace(abbr)) list.Add(abbr);
                if (entry.TargetSynonyms != null)
                    foreach (var syn in entry.TargetSynonyms)
                        if (!string.IsNullOrWhiteSpace(syn)) list.Add(syn);
            }
            return list;
        }

        private static int BadgeHeight => UiScale.Pixels(16);

        /// <summary>
        /// Maximum number of repeated-digit tiers (1 through MaxTiers repeats).
        /// 5 tiers = 45 shortcuts: 1-9, 11-99, 111-999, 1111-9999, 11111-99999.
        /// </summary>
        internal const int MaxTiers = 5;

        /// <summary>
        /// Set to true to use repeated-digit badges (11, 222, etc.),
        /// false for sequential badges (10, 11, 12, ...).
        /// Updated from TermLensEditorViewPart when settings change.
        /// </summary>
        internal static bool UseRepeatedDigitBadges { get; set; }

        /// <summary>
        /// Returns the badge text for the given 0-based shortcut index.
        /// In sequential mode: "1", "2", ... "45" (plain numbers).
        /// In repeated mode: "1"–"9", "11"–"99", "111"–"999", etc.
        /// Returns null if the index is beyond the shortcut range.
        /// </summary>
        internal static string GetBadgeText(int shortcutIndex)
        {
            if (shortcutIndex < 0) return null;

            if (UseRepeatedDigitBadges)
            {
                int tier = shortcutIndex / 9;  // 0-based tier
                if (tier >= MaxTiers) return null;
                int d = shortcutIndex % 9 + 1; // digit 1-9
                return new string((char)('0' + d), tier + 1);
            }
            else
            {
                // Sequential: just show the 1-based number
                return (shortcutIndex + 1).ToString();
            }
        }

        /// <summary>
        /// Calculates the badge width for the shortcut number.
        /// Single digits use a circle (diameter = BadgeHeight).
        /// Double/triple digits use a wider pill shape.
        /// </summary>
        private int GetBadgeWidth(Graphics g)
        {
            if (_shortcutIndex < 0) return 0;

            var badgeText = GetBadgeText(_shortcutIndex);
            if (badgeText == null) return 0;
            if (badgeText.Length <= 1)
                return BadgeHeight; // circle

            // Pill: text width + horizontal padding
            return (int)Math.Ceiling(g.MeasureString(badgeText, BadgeFont).Width) + 6;
        }

        private void CalculateSize()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                var sourceSize = g.MeasureString(_sourceText, SourceFont);
                var targetText = DisplayTargetText;
                var targetSize = g.MeasureString(targetText, TargetFont);

                int extraCount = ExtraCount;
                int extraWidth = 0;
                if (extraCount > 0)
                    extraWidth = (int)Math.Ceiling(g.MeasureString($"+{extraCount}", BadgeFont).Width) + 6;

                int badgeWidth = 0;
                if (_shortcutIndex >= 0)
                    badgeWidth = GetBadgeWidth(g) + 4;

                // The metadata dot / synonym icon are drawn at the top-right corner
                // of the target rectangle, centred on its right edge, so they extend
                // ~half their size plus a white border (≈6px) PAST targetRect.Right.
                // Reserve that overflow in the chip width so the corner indicators
                // aren't clipped on the right (which visually reads as the dot/icon
                // being "cut off" at the top-right). Only reserve it when an
                // indicator is actually present, to avoid widening every chip.
                bool hasCornerIndicator = _entries.Any(t =>
                    !string.IsNullOrEmpty(t.Definition) || !string.IsNullOrEmpty(t.Domain) ||
                    !string.IsNullOrEmpty(t.Notes) || !string.IsNullOrEmpty(t.Url) ||
                    (t.TargetSynonyms != null && t.TargetSynonyms.Count > 0) ||
                    (t.SourceSynonyms != null && t.SourceSynonyms.Count > 0));
                int indicatorReserve = hasCornerIndicator ? UiScale.Pixels(7) : 0;

                int targetRowWidth = (int)Math.Ceiling(targetSize.Width) + extraWidth + badgeWidth + 10 + indicatorReserve;
                int width = (int)Math.Ceiling(Math.Max(sourceSize.Width + 10, targetRowWidth));
                if (MaxWidth > 0 && width > MaxWidth)
                    width = MaxWidth;
                int height = (int)Math.Ceiling(sourceSize.Height + targetSize.Height) + 8;

                Size = new Size(width, Math.Max(height, 28));
            }
        }

        // Fonts derived from the control's own Font, cached.
        //
        // These were expression-bodied properties returning a fresh
        // `new Font(...)` on every read, and nothing ever disposed them. They
        // are read roughly eighteen times per OnPaint between them, there are
        // dozens of TermBlocks per segment, and TermLens repaints on every
        // editor selection change - a 120 ms debounce, so continuously while a
        // selection is being dragged. That leaks GDI handles fast enough to
        // matter over a working day, and handle exhaustion surfaces as
        // controls silently failing to paint, which points nowhere near here.
        //
        // Created lazily, thrown away in OnFontChanged (they are derived from
        // Font, so a font change makes them stale) and disposed with the
        // control.
        private Font _sourceFont;
        private Font _targetFont;
        private Font _badgeFont;

        private Font SourceFont =>
            _sourceFont ?? (_sourceFont = new Font(Font.FontFamily, Font.Size, FontStyle.Regular));

        private Font TargetFont =>
            _targetFont ?? (_targetFont = new Font(Font.FontFamily, Font.Size, FontStyle.Regular));

        // Math.Max guards the badge against a control font of 1pt or smaller,
        // where Size - 1 would be zero or negative and the Font constructor
        // throws. TermLensControl clamps to 7pt today, so this is belt and
        // braces rather than a live bug.
        private Font BadgeFont =>
            _badgeFont ?? (_badgeFont = new Font(
                Font.FontFamily, Math.Max(1f, Font.Size - 1), FontStyle.Bold));

        private void DisposeDerivedFonts()
        {
            if (_sourceFont != null) { _sourceFont.Dispose(); _sourceFont = null; }
            if (_targetFont != null) { _targetFont.Dispose(); _targetFont = null; }
            if (_badgeFont  != null) { _badgeFont.Dispose();  _badgeFont  = null; }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            DisposeDerivedFonts();   // stale: they are derived from Font
            CalculateSize();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeDerivedFonts();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Source text – plain, no background (ellipsis if clamped)
            float y = 3;
            var sourceHeight = g.MeasureString(_sourceText, SourceFont).Height;
            var sourceWidth = g.MeasureString(_sourceText, SourceFont).Width;

            // Editor-selection highlight: a plain fill spanning the FULL control
            // width, with square corners. Skipped when the popup's IsCurrent
            // ring is active so the two indicators never stack.
            //
            // Deliberately unlike the IsCurrent ring, which hugs the source
            // word. A selection covers a stretch of text and should read as one
            // unbroken band across it. Hugging the source word left white
            // inside every chip whose translation is wider than its source
            // ("omvattende" sitting under "comprising +1"), and rounded corners
            // would leave notches where the panel's gap-fill meets each chip.
            // TermLensControl paints the margins between controls to complete
            // the band - see FlowPanelPaintSelectionBand.
            //
            // 212: drawn under the IsCurrent ring too, now that the popup shows
            // the selection. Skipping it broke the band at the current chip; the
            // ring's dark amber stroke keeps the current match recognisable on it.
            if (_selectionHighlighted)
            {
                var hlRect = new Rectangle(
                    0, (int)(y - 1), Width, (int)Math.Ceiling(sourceHeight) + 2);
                using (var hlBrush = new SolidBrush(SelectionHighlightFill))
                {
                    g.FillRectangle(hlBrush, hlRect);
                }
            }

            // Current-match indicator (popup only): tight rounded rectangle around
            // the source word, drawn before the text so the text sits on top.
            if (_isCurrent)
            {
                float drawnSourceWidth = Math.Min(sourceWidth, Width - 8);
                var ringRect = new RectangleF(2, y - 1, drawnSourceWidth + 4, sourceHeight + 2);
                using (var ringBrush = new SolidBrush(Color.FromArgb(255, 240, 196))) // soft amber fill
                using (var ringPath = RoundedRect(Rectangle.Round(ringRect), 3))
                using (var ringPen = new Pen(Color.FromArgb(217, 119, 6), 1.5f)) // amber stroke
                {
                    g.FillPath(ringBrush, ringPath);
                    g.DrawPath(ringPen, ringPath);
                }
            }

            using (var brush = new SolidBrush(Color.FromArgb(40, 40, 40)))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                var sourceRect = new RectangleF(4, y, Width - 8, sourceHeight);
                g.DrawString(_sourceText, SourceFont, brush, sourceRect, sf);
            }
            y += sourceHeight;

            // Target row – highlighted background only around translation
            var targetText = DisplayTargetText;
            var targetSize = g.MeasureString(targetText, TargetFont);

            int extraCount = ExtraCount;
            float extraWidth = 0;
            if (extraCount > 0)
                extraWidth = g.MeasureString($"+{extraCount}", BadgeFont).Width + 4;

            float badgeWidth = _shortcutIndex >= 0 ? GetBadgeWidth(g) + 4 : 0;
            float targetRowWidth = targetSize.Width + extraWidth + badgeWidth + 4;

            Color bgColor;
            if (_isForbidden)
                bgColor = _isHovered ? ForbiddenHover : ForbiddenBg;
            else if (_isNonTranslatable)
                bgColor = _isHovered ? NonTranslatableHover : NonTranslatableBg;
            else if (IsAbbreviationMatch)
                bgColor = _isHovered ? AbbreviationHover : AbbreviationBg;
            else if (IsProjectTermbase)
                bgColor = _isHovered ? ProjectHover : ProjectBg;
            else if (_isMultiTerm)
                bgColor = _isHovered ? MultiTermHover : MultiTermBg;
            else
                bgColor = _isHovered ? RegularHover : RegularBg;

            var targetRect = new RectangleF(2, y, targetRowWidth, targetSize.Height + 2);
            using (var brush = new SolidBrush(bgColor))
            using (var path = RoundedRect(Rectangle.Round(targetRect), 3))
            {
                g.FillPath(brush, path);
            }

            // Target text (ellipsis if clamped) – white + strikethrough when forbidden
            float targetX = 4;
            float maxTargetTextWidth = Width - 8 - extraWidth - badgeWidth;
            var tgtFont = _isForbidden
                ? new Font(Font.FontFamily, Font.Size, FontStyle.Strikeout)
                : TargetFont;
            using (var brush = new SolidBrush(_isForbidden ? Color.White : Color.FromArgb(20, 20, 20)))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                float drawWidth = Math.Min(targetSize.Width, maxTargetTextWidth);
                var textRect = new RectangleF(targetX, y, drawWidth, targetSize.Height);
                g.DrawString(targetText, tgtFont, brush, textRect, sf);
                targetX += drawWidth;
            }
            if (_isForbidden) tgtFont.Dispose();

            // "+N" indicator for multiple translations
            if (extraCount > 0)
            {
                var extraText = $"+{extraCount}";
                using (var brush = new SolidBrush(Color.FromArgb(120, 120, 120)))
                {
                    g.DrawString(extraText, BadgeFont, brush, targetX, y);
                    targetX += g.MeasureString(extraText, BadgeFont).Width + 2;
                }
            }

            // Shortcut badge – filled circle/pill with number, after translation
            if (_shortcutIndex >= 0 && GetBadgeText(_shortcutIndex) != null)
            {
                var badgeText = GetBadgeText(_shortcutIndex);
                int badgeW = GetBadgeWidth(g);
                float badgeX = targetX + 2;
                float badgeY = y + (targetSize.Height - BadgeHeight) / 2 + 1;

                Color badgeColor;
                if (_isForbidden)
                    badgeColor = Color.FromArgb(180, 30, 30);
                else if (_isNonTranslatable)
                    badgeColor = Color.FromArgb(180, 150, 50);
                else if (IsAbbreviationMatch)
                    badgeColor = Color.FromArgb(130, 90, 200);
                else if (IsProjectTermbase)
                    badgeColor = Color.FromArgb(200, 100, 150);
                else if (_isMultiTerm)
                    badgeColor = Color.FromArgb(80, 150, 90);
                else
                    badgeColor = Color.FromArgb(90, 140, 210);

                using (var circleBrush = new SolidBrush(badgeColor))
                {
                    if (badgeText.Length > 1)
                    {
                        // Pill shape for double-digit numbers
                        using (var path = RoundedRect(
                            new Rectangle((int)badgeX, (int)badgeY, badgeW, BadgeHeight),
                            BadgeHeight / 2))
                        {
                            g.FillPath(circleBrush, path);
                        }
                    }
                    else
                    {
                        // Circle for single-digit numbers
                        g.FillEllipse(circleBrush, badgeX, badgeY, BadgeHeight, BadgeHeight);
                    }
                }

                // Badge number – always white
                using (var textBrush = new SolidBrush(Color.White))
                {
                    var textSize = g.MeasureString(badgeText, BadgeFont);
                    float tx = badgeX + (badgeW - textSize.Width) / 2 + 1;
                    float ty = badgeY + (BadgeHeight - textSize.Height) / 2 + 1;
                    g.DrawString(badgeText, BadgeFont, textBrush, tx, ty);
                }

            }

            // Corner indicators – drawn outside the badge block so they appear
            // regardless of whether a shortcut badge is visible.

            // Amber corner dot when entry has metadata (definition/domain/notes)
            bool hasMetadata = _entries.Any(t =>
                !string.IsNullOrEmpty(t.Definition) ||
                !string.IsNullOrEmpty(t.Domain) ||
                !string.IsNullOrEmpty(t.Notes) ||
                !string.IsNullOrEmpty(t.Url));
            if (hasMetadata)
            {
                int dotSize = UiScale.Pixels(8);
                float dotX = targetRect.Right - dotSize / 2f;
                float dotY = targetRect.Top - dotSize / 2f;
                using (var dotBrush = new SolidBrush(Color.FromArgb(245, 158, 11))) // amber #F59E0B
                {
                    g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
                }
                // White border so the dot pops against any chip color
                using (var borderPen = new Pen(Color.White, 1.5f))
                {
                    g.DrawEllipse(borderPen, dotX, dotY, dotSize, dotSize);
                }
            }

            // "≡" synonym indicator when any entry has synonyms (source or target)
            bool hasSynonyms = _entries.Any(t =>
                (t.TargetSynonyms != null && t.TargetSynonyms.Count > 0) ||
                (t.SourceSynonyms != null && t.SourceSynonyms.Count > 0));
            if (hasSynonyms)
            {
                int iconSize = UiScale.Pixels(10);
                // Position to the left of the metadata dot (if present), or at top-right
                float iconX = hasMetadata
                    ? targetRect.Right - iconSize / 2f - 11
                    : targetRect.Right - iconSize / 2f;
                float iconY = targetRect.Top - iconSize / 2f;

                // Draw a small filled circle background
                using (var bgBrush = new SolidBrush(Color.FromArgb(99, 102, 241))) // indigo #6366F1
                {
                    g.FillEllipse(bgBrush, iconX, iconY, iconSize, iconSize);
                }
                using (var borderPen = new Pen(Color.White, 1.5f))
                {
                    g.DrawEllipse(borderPen, iconX, iconY, iconSize, iconSize);
                }

                // Draw three horizontal lines (≡) inside the circle
                float cx = iconX + iconSize / 2f;
                float cy = iconY + iconSize / 2f;
                float lineHalf = 2.2f;
                using (var linePen = new Pen(Color.White, 1f))
                {
                    g.DrawLine(linePen, cx - lineHalf, cy - 2f, cx + lineHalf, cy - 2f);
                    g.DrawLine(linePen, cx - lineHalf, cy,      cx + lineHalf, cy);
                    g.DrawLine(linePen, cx - lineHalf, cy + 2f, cx + lineHalf, cy + 2f);
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _isHovered = true;
            Invalidate();

            // Show interactive popup with all translations and metadata
            if (_entries.Count > 0)
            {
                var lines = BuildMetadataLines();
                var popup = TermPopup.GetInstance();
                popup.ShowBelow(this, lines);
            }

            base.OnMouseEnter(e);
        }

        /// <summary>
        /// Builds the list of popup lines describing this block's term entries,
        /// including all metadata (definitions, domains, notes, URLs, synonyms).
        /// Used by both the hover-triggered TermPopup and by the keyboard
        /// 'I' shortcut in the TermLens popup form. Internal because
        /// PopupLine itself is internal (no need to expose it across
        /// assembly boundaries).
        /// </summary>
        internal List<PopupLine> BuildMetadataLines()
        {
            return BuildMetadataLines(_entries, _abbreviationMatchIds,
                _isForbidden, _isMultiTerm, _isNonTranslatable);
        }

        /// <summary>
        /// Same content, built from raw entries rather than from a chip – so the
        /// TermPicker surfaces (a ListView row has no chip control) show exactly
        /// the same metadata as a TermLens chip. One implementation, two callers.
        /// </summary>
        internal static List<PopupLine> BuildMetadataLines(
            IList<TermEntry> entries, HashSet<long> abbreviationMatchIds,
            bool isForbidden, bool isMultiTerm, bool isNonTranslatable)
        {
            var _entries = entries ?? new List<TermEntry>();
            var _abbreviationMatchIds = abbreviationMatchIds ?? new HashSet<long>();
            var _isForbidden = isForbidden;
            var _isMultiTerm = isMultiTerm;
            var _isNonTranslatable = isNonTranslatable;

            var lines = new List<PopupLine>();
            if (_isForbidden)
                lines.Add(new PopupLine("\ud83d\udeab Forbidden \u2013 do not use", PopupLineType.Tag));
            if (_isMultiTerm)
                lines.Add(new PopupLine("[MultiTerm \u2013 read-only]", PopupLineType.Tag));
            if (_isNonTranslatable)
                lines.Add(new PopupLine("[Non-translatable]", PopupLineType.Tag));
            bool isFirstEntry = true;
            foreach (var entry in _entries)
            {
                if (!isFirstEntry)
                    lines.Add(new PopupLine("", PopupLineType.Separator));
                isFirstEntry = false;

                bool isAbbrMatch = _abbreviationMatchIds.Contains(entry.Id);
                string heading;
                // Primary forms only: these fields may hold several pipe-separated
                // variants ("PCPs|PCP's"), and the raw string would put the pipe
                // on screen.
                if (isAbbrMatch && !string.IsNullOrEmpty(entry.PrimaryTargetAbbreviation))
                    heading = $"{entry.PrimarySourceAbbreviation} \u2192 {entry.PrimaryTargetAbbreviation}";
                else
                    heading = $"{entry.SourceTerm} \u2192 {entry.TargetTerm}";
                if (!string.IsNullOrEmpty(entry.TermbaseName))
                    heading += $" [{entry.TermbaseName}]";
                heading += $" (ID {entry.Id})";
                lines.Add(new PopupLine(heading, PopupLineType.Heading));

                // Show the complementary form (abbreviation or full term)
                if (!string.IsNullOrEmpty(entry.PrimarySourceAbbreviation) &&
                    !string.IsNullOrEmpty(entry.PrimaryTargetAbbreviation))
                {
                    if (isAbbrMatch)
                        lines.Add(new PopupLine($"  Full: {entry.SourceTerm} \u2192 {entry.TargetTerm}", PopupLineType.Synonym));
                    else
                        lines.Add(new PopupLine($"  Abbr: {entry.PrimarySourceAbbreviation} \u2192 {entry.PrimaryTargetAbbreviation}", PopupLineType.Synonym));
                }

                // Source synonyms (alternative source forms that match this entry)
                if (entry.SourceSynonyms != null && entry.SourceSynonyms.Count > 0)
                {
                    var srcSynTexts = string.Join(", ",
                        entry.SourceSynonyms
                            .Where(s => !string.IsNullOrEmpty(s.Text))
                            .Select(s => s.Text));
                    if (!string.IsNullOrEmpty(srcSynTexts))
                        lines.Add(new PopupLine($"  Also: {srcSynTexts}", PopupLineType.Synonym));
                }

                // Target synonyms (alternative translations)
                foreach (var syn in entry.TargetSynonyms)
                    lines.Add(new PopupLine($"  \u2022 {syn}", PopupLineType.Synonym));

                bool hasDefOrDomain = !string.IsNullOrEmpty(entry.Definition) || !string.IsNullOrEmpty(entry.Domain);
                if (hasDefOrDomain)
                    lines.Add(new PopupLine("", PopupLineType.Plain)); // space before def/domain
                if (!string.IsNullOrEmpty(entry.Definition))
                    lines.Add(new PopupLine("  Def:", entry.Definition, PopupLineType.MarkdownLabelled));
                if (!string.IsNullOrEmpty(entry.Domain))
                    lines.Add(new PopupLine("  Domain:", entry.Domain, PopupLineType.MetaLabelled));
                if (!string.IsNullOrEmpty(entry.Notes))
                {
                    lines.Add(new PopupLine("", PopupLineType.Plain)); // space before notes
                    lines.Add(new PopupLine("  Notes:", entry.Notes, PopupLineType.MarkdownLabelled));
                }
                if (!string.IsNullOrEmpty(entry.Url))
                    lines.Add(new PopupLine("  URL:", entry.Url, PopupLineType.MetaLabelled));
            }
            return lines;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _isHovered = false;
            Invalidate();

            // Schedule popup close (cancelled if mouse enters the popup)
            var popup = TermPopup.GetInstance();
            popup.ScheduleClose();

            base.OnMouseLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (PrimaryEntry != null)
            {
                var textToInsert = IsAbbreviationMatch && !string.IsNullOrEmpty(PrimaryEntry.PrimaryTargetAbbreviation)
                    ? PrimaryEntry.PrimaryTargetAbbreviation
                    : TermCaseAdapter.Adapt(_sourceText, PrimaryEntry.SourceTerm, PrimaryEntry.TargetTerm);
                TermInsertRequested?.Invoke(this, new TermInsertEventArgs
                {
                    TargetTerm = textToInsert,
                    Entry = PrimaryEntry
                });
            }
            base.OnClick(e);
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>
    /// Displays a plain (unmatched) word in the segment flow.
    /// </summary>
    public class WordLabel : Label
    {
        private bool _selectionHighlighted;

        public WordLabel(string text)
        {
            Text = text;
            AutoSize = true;
            ForeColor = Color.FromArgb(100, 100, 100);
            UseCompatibleTextRendering = true; // GDI+ rendering, same as TermBlock
            Padding = new Padding(UiScale.Pixels(2), UiScale.Pixels(3), UiScale.Pixels(2), 0);
            Margin = new Padding(UiScale.Pixels(2), UiScale.Pixels(1), UiScale.Pixels(2), UiScale.Pixels(1));
        }

        /// <summary>
        /// True while the editor's source selection covers this word. BackColor
        /// is ambient on Label, so unhighlighting restores the parent's colour
        /// explicitly rather than assuming white.
        /// </summary>
        public bool SelectionHighlighted
        {
            get => _selectionHighlighted;
            set
            {
                if (_selectionHighlighted == value) return;
                _selectionHighlighted = value;
                BackColor = value
                    ? TermBlock.SelectionHighlightFill
                    : (Parent?.BackColor ?? Color.White);
            }
        }
    }

    public class TermInsertEventArgs : EventArgs
    {
        public string TargetTerm { get; set; }
        public TermEntry Entry { get; set; }
    }

    public class TermEditEventArgs : EventArgs
    {
        public TermEntry Entry { get; set; }

        /// <summary>
        /// All entries from all termbases for this matched term.
        /// Used to enable multi-termbase editing in the editor dialog.
        /// </summary>
        public IReadOnlyList<TermEntry> AllEntries { get; set; }
    }
}
