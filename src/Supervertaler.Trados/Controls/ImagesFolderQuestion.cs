using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Controls
{
    /// <summary>The three answers FigureLens step 1 asks for about its folder.</summary>
    internal enum ImagesFolderAnswer { Use, ChooseAnother, Cancel }

    /// <summary>
    /// FigureLens step 1's two questions about the images folder, with the folder
    /// written out in full so nobody has to find it on a grey line:
    /// <list type="bullet">
    /// <item>no folder chosen yet: use "Images" next to the project, choose another, or cancel;</item>
    /// <item>the folder already holds other images: extract there anyway, choose another, or cancel.</item>
    /// </list>
    /// </summary>
    internal sealed class ImagesFolderQuestion : Form
    {
        private const int ContentWidth = 460;

        public ImagesFolderAnswer Answer { get; private set; } = ImagesFolderAnswer.Cancel;

        /// <summary>For tools/layout_probe: the longest realistic question. Never shown by the plugin.</summary>
        internal ImagesFolderQuestion() : this(OtherImagesText(
            @"D:\Google Drive\Jobs\Acme\0187\Acme PROJ-001 (application as filed)\Images folder with a long name", 214), "Extract there anyway", false) { }

        private ImagesFolderQuestion((string Heading, string Before, string Folder, string After) text, string useLabel, bool useIsDefault)
        {
            Icon = IconHelper.AppIcon;
            AutoScaleMode = AutoScaleMode.None;
            Text = "FigureLens";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            SuspendLayout();
            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 14, 16, 12),
                GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ContentWidth));
            root.Controls.Add(Wrapped(text.Heading, new Font("Segoe UI", 9f, FontStyle.Bold), new Padding(0, 0, 0, 6)));
            root.Controls.Add(Wrapped(text.Before, Font, new Padding(0, 0, 0, 4)));
            root.Controls.Add(Wrapped(text.Folder, new Font("Segoe UI", 9f, FontStyle.Bold), new Padding(12, 0, 0, 6)));
            root.Controls.Add(Wrapped(text.After, Font, new Padding(0, 0, 0, 12)));

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                WrapContents = false
            };
            var btnCancel = Btn("Cancel", ImagesFolderAnswer.Cancel);
            var btnOther = Btn("Choose another folder\u2026", ImagesFolderAnswer.ChooseAnother);
            var btnUse = Btn(useLabel, ImagesFolderAnswer.Use);
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(btnOther);
            buttons.Controls.Add(btnUse);
            root.Controls.Add(buttons);
            Controls.Add(root);

            CancelButton = btnCancel;
            // Mixing someone else's images in is the one answer that should take a
            // deliberate click; Enter does the safe thing.
            AcceptButton = useIsDefault ? btnUse : btnOther;
            ActiveControl = useIsDefault ? btnUse : btnOther;
            ResumeLayout(false);
            PerformLayout();
            DialogScale.Apply(this);
        }

        /// <summary>No folder chosen yet: offer <paramref name="folder"/>.</summary>
        internal static ImagesFolderAnswer AskDefault(IWin32Window owner, string folder, int images) =>
            Show(owner, DefaultText(folder, images), "Use this folder", true);

        /// <summary>The folder holds <paramref name="others"/> images this run would not write.</summary>
        internal static ImagesFolderAnswer AskOtherImages(IWin32Window owner, string folder, int others) =>
            Show(owner, OtherImagesText(folder, others), "Extract there anyway", false);

        internal static (string, string, string, string) DefaultText(string folder, int images) => (
            "Where should the images go?",
            "FigureLens will copy the " + Plural(images, "image") + " out of the project's documents into this folder, next to the project:",
            folder,
            (System.IO.Directory.Exists(folder) ? "" : "The folder will be made. ")
                + "It is remembered for this project; you can change it later in FigureLens.");

        internal static (string, string, string, string) OtherImagesText(string folder, int others) => (
            "This folder already holds other images",
            "The images folder for this project is:",
            folder,
            "It already holds " + Plural(others, "image file") + " that " + (others == 1 ? "is" : "are")
                + " not from this project's documents. If you extract there anyway, step 2 will describe "
                + (others == 1 ? "it" : "them") + " too, as if " + (others == 1 ? "it belonged" : "they belonged")
                + " to this project. Nothing has been copied yet.");

        private static ImagesFolderAnswer Show(IWin32Window owner, (string, string, string, string) text, string useLabel, bool useIsDefault)
        {
            using (var dlg = new ImagesFolderQuestion(text, useLabel, useIsDefault))
            {
                dlg.ShowDialog(owner);
                return dlg.Answer;
            }
        }

        private Button Btn(string text, ImagesFolderAnswer answer)
        {
            var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(6, 0, 0, 0) };
            b.Click += (s, e) => { Answer = answer; DialogResult = answer == ImagesFolderAnswer.Cancel ? DialogResult.Cancel : DialogResult.OK; };
            return b;
        }

        private static string Plural(int n, string word) => n + " " + word + (n == 1 ? "" : "s");

        private static Label Wrapped(string text, Font font, Padding margin) => new Label
        {
            Text = text,
            Font = font,
            AutoSize = true,
            MaximumSize = new Size(ContentWidth - margin.Left, 0),
            Margin = margin,
            UseMnemonic = false
        };
    }
}
