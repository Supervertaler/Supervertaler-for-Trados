using System.Collections.Generic;
using System.Windows.Forms;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Settings
{
    /// <summary>One section of the Settings dialogue and the Help heading its "? Help" link opens.</summary>
    public sealed class SettingsHelpSection
    {
        /// <summary>The tab's caption in the Settings dialogue.</summary>
        public string Tab { get; }
        /// <summary>The section's bold heading on that tab.</summary>
        public string Heading { get; }
        /// <summary>Page and anchor on the Help site, as <see cref="HelpSystem.OpenHelp"/> takes them.</summary>
        public string Topic { get; }

        internal SettingsHelpSection(string tab, string heading, string topic)
        {
            Tab = tab; Heading = heading; Topic = topic;
        }
    }

    /// <summary>
    /// The "? Help" link at the right-hand end of each section heading in the
    /// Settings dialogue (216). Every target is in the one table below, so a
    /// Help heading that is renamed breaks one line here and nothing else:
    /// <c>tools\settings_help_links_test.ps1</c> reads <see cref="All"/> from
    /// the built DLL and checks each page and anchor against the Help repo's
    /// files, and checks that the dialogue shows exactly these links.
    /// A fixed handful of links per tab; nothing here grows with the user's data.
    /// </summary>
    public static class SettingsHelpLinks
    {
        // Declared before the sections: static fields initialise in this order.
        private static readonly List<SettingsHelpSection> _all = new List<SettingsHelpSection>();

        private static SettingsHelpSection Add(string tab, string heading, string topic)
        {
            var s = new SettingsHelpSection(tab, heading, topic);
            _all.Add(s);
            return s;
        }

        // ── General ──
        public static readonly SettingsHelpSection Appearance = Add("General", "Appearance", HelpSystem.Topics.SettingsGeneral + "#appearance");
        public static readonly SettingsHelpSection Privacy = Add("General", "Privacy", HelpSystem.Topics.SettingsGeneral + "#privacy");
        public static readonly SettingsHelpSection AssistantPane = Add("General", "Supervertaler Assistant pane", HelpSystem.Topics.SettingsGeneral + "#supervertaler-assistant-pane");
        public static readonly SettingsHelpSection StudioTms = Add("General", "Studio translation memories", HelpSystem.Topics.SettingsGeneral + "#studio-translation-memories");
        public static readonly SettingsHelpSection ProjectTemplates = Add("General", "Project templates", HelpSystem.Topics.ProjectTemplates + "#what-a-template-holds");
        public static readonly SettingsHelpSection DataFolder = Add("General", "Data folder", "trados/data-folder/#where-your-data-folder-is");
        public static readonly SettingsHelpSection TeamFolder = Add("General", "Team folder", "trados/data-folder/#sharing-memory-banks-and-prompts-with-a-team-folder");
        public static readonly SettingsHelpSection Diagnostics = Add("General", "Diagnostics", HelpSystem.Topics.SettingsGeneral + "#diagnostics");

        // ── Termbases ──
        public static readonly SettingsHelpSection TermbaseDatabase = Add("Termbases", "Database", HelpSystem.Topics.SettingsTermLens + "#database-path");

        // ── AI Settings ──
        public static readonly SettingsHelpSection AiProvider = Add("AI Settings", "AI Provider", HelpSystem.Topics.SettingsAi + "#provider-selection");
        public static readonly SettingsHelpSection AiCustomEndpoint = Add("AI Settings", "Custom OpenAI-Compatible Endpoint", HelpSystem.Topics.SettingsAi + "#custom-openai-compatible-provider");
        public static readonly SettingsHelpSection AiMachineTranslation = Add("AI Settings", "Machine translation (SuperBench)", HelpSystem.Topics.SettingsAi + "#machine-translation-superbench-from-v181920204");
        public static readonly SettingsHelpSection AiContextBatch = Add("AI Settings", "Context layers (Batch operations, Chat and QuickLauncher)", HelpSystem.Topics.SettingsAi + "#context-layers-batch-operations-chat-and-quicklauncher");
        public static readonly SettingsHelpSection AiContextChat = Add("AI Settings", "Context layers (Chat and QuickLauncher)", HelpSystem.Topics.SettingsAi + "#context-layers-mostly-chat-and-quicklauncher");
        public static readonly SettingsHelpSection AiMcp = Add("AI Settings", "External AI assistants (MCP)", "trados/mcp-server/#setting-it-up");

        // ── GroupShare ──
        public static readonly SettingsHelpSection GroupShareServer = Add("GroupShare", "GroupShare server", "trados/supersearch/#searching-groupshare-translation-memories");

        // ── Backup ──
        public static readonly SettingsHelpSection BackupExportImport = Add("Backup", "Back up and restore your Supervertaler settings", HelpSystem.Topics.SettingsBackup + "#export");
        public static readonly SettingsHelpSection BackupFileLocation = Add("Backup", "Settings file location:", HelpSystem.Topics.SettingsBackup + "#settings-file-location");

        /// <summary>Every section that has a link, in the order the dialogue shows them.</summary>
        public static IReadOnlyList<SettingsHelpSection> All => _all;

        /// <summary>
        /// A section heading with its "? Help" link at the right-hand end of the
        /// same line. Takes over the heading's margin, so it sits where the
        /// heading alone would. The link looks like the "? Help" in the Project
        /// templates and Studio customers windows; Tab reaches it, and Enter or
        /// Space opens the page. A browser that will not start is ignored
        /// (<see cref="HelpSystem.OpenHelp"/>).
        /// </summary>
        public static Control HeadingRow(Label heading, SettingsHelpSection section)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = heading.Margin
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            heading.Margin = Padding.Empty;
            heading.Anchor = AnchorStyles.Left;
            row.Controls.Add(heading, 0, 0);

            var link = new LinkLabel
            {
                Text = "? Help",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(UiScale.Pixels(8), 0, 0, 0),
                LinkBehavior = LinkBehavior.HoverUnderline,
                AccessibleName = "Help: " + section.Heading,
                Tag = section
            };
            link.LinkClicked += (s, e) => HelpSystem.OpenHelp(section.Topic);
            // Enter is the link's own key; Space is not, and a button takes both.
            link.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Space || e.Modifiers != Keys.None) return;
                e.Handled = true;
                e.SuppressKeyPress = true;
                HelpSystem.OpenHelp(section.Topic);
            };
            var tip = new ToolTip();
            tip.SetToolTip(link, "Open \"" + section.Heading.TrimEnd(':') + "\" in the online documentation");
            row.Disposed += (s, e) => tip.Dispose();
            row.Controls.Add(link, 1, 0);
            return row;
        }
    }
}
