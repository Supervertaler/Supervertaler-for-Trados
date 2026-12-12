using System;
using System.Drawing;
using System.Windows.Forms;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Scales a code-built dialog's layout to the screen's DPI, once, at the end
    /// of its constructor.
    ///
    /// <para><b>Why WinForms' own scaling is not used.</b> These dialogs set
    /// <c>AutoScaleMode.Dpi</c> in code, and it scaled nothing: the mode takes
    /// effect the moment it is set, while the form has no controls yet, and the
    /// controls added afterwards are never scaled. Studio is DPI-aware, so the
    /// fonts (in points) grew with Windows display scaling while every size and
    /// position (in pixels) stayed put - at 125% the first-run SetupDialog cut
    /// off its own text. Setting <c>AutoScaleDimensions</c> inside
    /// <c>SuspendLayout</c> does make WinForms scale, but then a Label that
    /// inherits the form's Font is scaled twice, and <c>AutoScaleMode.Font</c>
    /// scaled nothing at all (both checked 2026-09-29 on .NET 4.8 with
    /// .dev/autoscale-order.ps1). <c>Control.Scale</c> scales every control
    /// exactly once.</para>
    ///
    /// <para><b>The factor</b> is the screen DC's DPI, as <see cref="UiScale"/>
    /// reads it: the DPI this process draws its fonts at, so layout and text
    /// grow together. It is 96, and this does nothing, in a process that is not
    /// DPI-aware. <c>Control.DeviceDpi</c> is no use: .NET 4.8 reports 96 there
    /// unless the application opted into its high-DPI mode.</para>
    ///
    /// <para>A dialog that sets pixel positions later, in a Resize or Load
    /// handler, must scale those numbers itself - <see cref="Pixels"/>.</para>
    /// </summary>
    internal static class DialogScale
    {
        /// <summary>
        /// Set only by tools\dpi_sweep.ps1 (by reflection), to lay dialogs out
        /// at 150-250% on a screen that runs at 100% or 125%. Never set in Studio.
        /// </summary>
        internal static float SimulatedFactor;

        /// <summary>The screen DPI over 96: 1.25 at 125% Windows scaling.</summary>
        public static float Factor
        {
            get
            {
                if (SimulatedFactor > 0f) return SimulatedFactor;
                try
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    {
                        var k = g.DpiX / 96f;
                        return k > 0f && k <= 4f ? k : 1f;
                    }
                }
                catch { return 1f; }
            }
        }

        /// <summary>A pixel distance at 96 DPI, scaled to the screen.</summary>
        public static int Pixels(int at96) => (int)Math.Round(at96 * Factor);

        /// <summary>
        /// Switches WinForms' own scaling off and scales the form and every
        /// control in it by <see cref="Factor"/>. Call once, after all the
        /// controls are added.
        /// </summary>
        public static void Apply(Form form)
        {
            form.AutoScaleMode = AutoScaleMode.None;
            var k = Factor;
            if (Math.Abs(k - 1f) < 0.01f) return;

            // A button that sizes itself to its text (AutoSize, GrowOnly) is
            // already as big as its large-DPI text needs; Scale would multiply
            // that again, and at 250% "Close" came out 2.5 times too big and cut
            // off by its button row. Per side: where the text set the size it
            // stays; where the button's minimum (75 x 23 by default) set it, the
            // minimum is scaled.
            var grown = new System.Collections.Generic.List<(ButtonBase b, Size before, Size text)>();
            CollectAutoSizeButtons(form, grown);
            form.Scale(new SizeF(k, k));
            foreach (var (b, before, text) in grown)
            {
                int w = before.Width > text.Width ? Math.Max(text.Width, (int)Math.Round(before.Width * k)) : text.Width;
                int h = before.Height > text.Height ? Math.Max(text.Height, (int)Math.Round(before.Height * k)) : text.Height;
                b.Size = new Size(w, h);
            }
        }

        static void CollectAutoSizeButtons(Control parent, System.Collections.Generic.List<(ButtonBase, Size, Size)> into)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is ButtonBase b && b.AutoSize && b.GetAutoSizeModeOrGrowOnly() == AutoSizeMode.GrowOnly)
                    into.Add((b, b.Size, b.GetPreferredSize(Size.Empty)));
                CollectAutoSizeButtons(c, into);
            }
        }

        static AutoSizeMode GetAutoSizeModeOrGrowOnly(this ButtonBase b) =>
            b is Button button ? button.AutoSizeMode : AutoSizeMode.GrowAndShrink;

        /// <summary>
        /// Scales a list's column widths, which <see cref="Apply"/> leaves alone:
        /// .NET 4.8 scales a ListView's bounds but not its columns. Call once,
        /// after the columns are added. Columns sized to their content (-1, -2)
        /// are left as they are.
        /// </summary>
        public static void ScaleColumns(ListView list)
        {
            var k = Factor;
            if (list == null || Math.Abs(k - 1f) < 0.01f) return;
            foreach (ColumnHeader c in list.Columns)
                if (c.Width > 0) c.Width = (int)Math.Round(c.Width * k);
        }

        /// <summary>
        /// Keeps a tall scaled dialog on the screen: shrinks its size and minimum
        /// size to the working area of the screen the mouse is on (where Studio
        /// is, near enough, before the dialog has an owner). A dialog that
        /// calls this must let its content scroll, or the bottom rows are cut
        /// off instead of falling off the screen. At 150% on a 1080p laptop the
        /// Term Entry Editor is 1155 pixels tall; the screen has about 1040.
        /// </summary>
        public static void FitToScreen(Form form)
        {
            Rectangle area;
            try { area = Screen.FromPoint(Cursor.Position).WorkingArea; }
            catch { return; }
            if (area.Width <= 0 || area.Height <= 0) return;
            var min = form.MinimumSize;
            form.MinimumSize = new Size(Math.Min(min.Width, area.Width), Math.Min(min.Height, area.Height));
            form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
        }
    }
}
