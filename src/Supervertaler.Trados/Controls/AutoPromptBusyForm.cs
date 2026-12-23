using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// Tiny modal busy window that runs an async LLM call and closes itself when it
    /// completes. Written for the AutoPrompt context classification and reused by
    /// "Add term with abbreviation (AI)" - so the caller names the window and says
    /// what is being waited for; the defaults are AutoPrompt's. Because it is modal and
    /// awaits on the UI thread, the window stays responsive (the marquee animates)
    /// while the "Reading the document…" step runs, and the user cannot re-trigger
    /// AutoPrompt underneath it. Mirrors the Workbench background-worker + busy
    /// dialog around _classify_document_context.
    /// </summary>
    internal class AutoPromptBusyForm : Form
    {
        private readonly Func<Task<string>> _work;

        /// <summary>The classifier's raw reply, or null on error / no result.</summary>
        public string Result { get; private set; }

        /// <summary>The exception if the call failed, otherwise null.</summary>
        public Exception Error { get; private set; }

        public AutoPromptBusyForm(Func<Task<string>> work, string title = null, string message = null)
        {
            _work = work;
            Icon = Supervertaler.Trados.Core.IconHelper.AppIcon;

            Text = string.IsNullOrEmpty(title) ? "AutoPrompt" : title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;      // no X – closes itself when the call returns
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 9f);

            // The window sizes itself to its message, which wraps at the content
            // width: the callers' messages differ in length and the text grows
            // with Windows display scaling. (It was a fixed 360 x 92 pixels, so
            // at 250% most of the message was cut off.)
            AutoScaleMode = AutoScaleMode.None;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            int width = DialogScale.Pixels(380);

            var label = new Label
            {
                Text = string.IsNullOrEmpty(message) ? "Reading the document to detect its context…" : message,
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                Margin = new Padding(0, 0, 0, DialogScale.Pixels(10)),
            };
            var bar = new ProgressBar
            {
                Size = new Size(width, DialogScale.Pixels(18)),
                Margin = Padding.Empty,
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
            };

            var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Location = Point.Empty,
                Margin = Padding.Empty,
                Padding = new Padding(DialogScale.Pixels(16)),
            };
            layout.Controls.Add(label, 0, 0);
            layout.Controls.Add(bar, 0, 1);
            Controls.Add(layout);

            // Run the async call once the window is on screen; close on completion.
            Shown += async (s, e) =>
            {
                try { Result = await _work(); }
                catch (Exception ex) { Error = ex; }
                try { Close(); } catch { }
            };
        }
    }
}
