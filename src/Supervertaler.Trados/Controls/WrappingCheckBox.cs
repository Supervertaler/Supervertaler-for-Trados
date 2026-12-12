using System;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// A check box whose text wraps onto more lines when its layout row is
    /// narrower than the text (#142). A plain AutoSize CheckBox always asks for
    /// one line, so in a narrow pane its text was cut off at the edge. Put it in
    /// a TableLayoutPanel cell anchored Left and Right: the table then offers it
    /// the cell's width and it answers with the height the wrapped text needs.
    /// </summary>
    internal class WrappingCheckBox : CheckBox
    {
        // One-line measurements must not have WordBreak: with no width given it
        // breaks at every space and the "one line" comes back as a column of words.
        private const TextFormatFlags OneLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        private const TextFormatFlags Wrapped = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
        private static readonly Size Unbounded = new Size(int.MaxValue, int.MaxValue);

        public override Size GetPreferredSize(Size proposedSize)
        {
            var oneLine = base.GetPreferredSize(Size.Empty);
            int maxWidth = proposedSize.Width;
            if (maxWidth <= 1 || maxWidth >= oneLine.Width || string.IsNullOrEmpty(Text))
                return oneLine;

            // What the box needs besides its text: the tick glyph, gaps, padding.
            var textSize = TextRenderer.MeasureText(Text, Font, Unbounded, OneLine);
            int chrome = Math.Max(0, oneLine.Width - textSize.Width);

            // Never narrower than the longest word: a layout may probe with a
            // tiny width, and breaking inside words would ask for a huge height.
            int longestWord = 1;
            foreach (var word in Text.Split(' '))
                longestWord = Math.Max(longestWord, TextRenderer.MeasureText(word, Font, Unbounded, OneLine).Width);
            int textWidth = Math.Max(longestWord, maxWidth - chrome);

            var wrapped = TextRenderer.MeasureText(Text, Font, new Size(textWidth, int.MaxValue), Wrapped);
            int extraLines = Math.Max(0, wrapped.Height - textSize.Height);
            return new Size(Math.Min(oneLine.Width, textWidth + chrome), oneLine.Height + extraLines);
        }
    }
}
