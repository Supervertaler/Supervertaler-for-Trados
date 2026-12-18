using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi.Interfaces;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Licensing;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// "Show TermLens and EverTM Matches on a Matches tab in the Supervertaler Assistant" (Settings > General >
    /// Supervertaler Assistant pane; 217; off by default). Michael, 18 Dec 2026: TermLens stacked above EverTM Matches split the right
    /// side of Studio for good, so the Assistant and Studio's own panes there only ever had half the height.
    ///
    /// <para><b>Move, not copy.</b> There is one TermLens panel and one EverTM Matches control. With the setting on
    /// they sit in the Assistant's Matches tab (<see cref="MatchesTabControl"/>) and their own panes, which Studio
    /// always lists, show a note (<see cref="PaneContent"/>). Same pattern as SuperSearch in the Assistant.</para>
    ///
    /// <para><b>Decided once a session</b> (<see cref="Active"/>): the setting, and Assistant access, as they are
    /// when first asked. Three panes ask at different moments (Studio creates a pane's content when it sets up the
    /// Editor view; the Assistant builds its tabs when it initialises), and they must all get the same answer, or
    /// a control ends up in no pane at all. So a change to the setting or the licence applies after a restart.</para>
    ///
    /// <para><b>Licence.</b> Without Assistant access the whole Assistant is behind its licence overlay, so nothing
    /// moves in: TermLens and EverTM Matches stay in their own panes, as with the setting off.</para>
    ///
    /// <para><b>If the tab cannot be built</b> (<see cref="GiveBack"/>): the controls go back into their own panes,
    /// in place of the notes, for the rest of the session. A failure here must never cost the user TermLens.</para>
    ///
    /// <para><b>State.</b> The decision, and the notes handed to panes (two at most), kept so that
    /// <see cref="GiveBack"/> can replace them. UI thread only.</para>
    /// </summary>
    internal static class MatchesTab
    {
        static bool? _active;
        static readonly List<PaneNote> Notes = new List<PaneNote>();

        /// <summary>Whether TermLens and EverTM Matches live in the Assistant's Matches tab this session.</summary>
        public static bool Active
        {
            get
            {
                if (_active == null)
                {
                    bool on = false;
                    try { on = SettingsService.Current.MatchesInAssistantTab && LicenseManager.Instance.HasAssistantAccess; }
                    catch { }
                    _active = on;
                }
                return _active.Value;
            }
        }

        /// <summary>
        /// What a pane hands Studio as its content: the pane's own control, or with the Matches tab in use a note
        /// saying where it went. <paramref name="real"/> is only called when its control is needed.
        /// </summary>
        public static IUIControl PaneContent<T>(string paneName, Func<T> real) where T : Control, IUIControl
        {
            if (!Active) return real();
            var note = new PaneNote(paneName, () => real());
            Notes.Add(note);
            note.Disposed += (s, e) => Notes.Remove(note);
            return note;
        }

        /// <summary>
        /// Builds the Matches tab's contents from the three existing controls. The layout is read from the settings
        /// and saved back to them when a divider is dragged or a box is moved.
        /// </summary>
        public static MatchesTabControl Build(MainPanelControl termLensPanel, TermLensControl termLens, Control everTm)
        {
            var tab = new MatchesTabControl(termLensPanel, everTm, termLens.TakeCommentStrip(),
                SettingsService.Current.MatchesTabLayout);
            if (tab.LayoutWasDamaged)
                try { DiagnosticLog.WriteAlways("Matches", "The saved layout of the Matches tab could not be read; the default layout is used."); } catch { }
            tab.LayoutSaved += layout => SettingsService.Update(s => s.MatchesTabLayout = layout);
            return tab;
        }

        /// <summary>
        /// The tab could not be built: for the rest of the session TermLens and EverTM Matches are in their own
        /// panes again. A pane that already shows the note gets its control back in the note's place.
        /// </summary>
        public static void GiveBack(TermLensControl termLens, string why)
        {
            _active = false;
            try { DiagnosticLog.WriteAlways("Matches", "The Matches tab could not be set up, so TermLens and EverTM Matches stay in their own panes this session: " + why); } catch { }
            try { termLens?.ReturnCommentStrip(); } catch { }
            try { (termLens?.Parent as MainPanelControl)?.HideBoxMenu(); } catch { }
            foreach (var note in Notes.ToArray())
            {
                try { note.ShowRealControl(); }
                catch (Exception ex) { try { DiagnosticLog.WriteAlways("Matches", "A pane could not take its control back: " + ex.Message); } catch { } }
            }
        }

        /// <summary>Tests only: forget the session's decision, so the next <see cref="Active"/> decides again.</summary>
        internal static void ForgetDecision()
        {
            _active = null;
            Notes.Clear();
        }

        /// <summary>The content of the TermLens or EverTM Matches pane while its control is in the Matches tab.</summary>
        internal sealed class PaneNote : UserControl, IUIControl
        {
            readonly Func<Control> _real;
            readonly Label _label;

            public PaneNote(string paneName, Func<Control> real)
            {
                _real = real;
                BackColor = Color.White;
                _label = new Label
                {
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font("Segoe UI", UiScale.FontSize(9f)),
                    ForeColor = Color.FromArgb(110, 110, 110),
                    Padding = new Padding(UiScale.Pixels(8)),
                    Text = paneName + " is now on the Matches tab of the Supervertaler Assistant pane. " +
                           "To have it in this pane again, turn off \u201C" + SettingLabel + "\u201D " +
                           "under " + SettingPlace + " and restart Trados Studio.",
                };
                Controls.Add(_label);
            }

            /// <summary>Whether the pane's own control has been put back in the note's place.</summary>
            public bool ShowsRealControl { get; private set; }

            public void ShowRealControl()
            {
                if (ShowsRealControl || IsDisposed) return;
                var real = _real();
                if (real == null || real.IsDisposed) return;
                real.Parent?.Controls.Remove(real);
                real.Dock = DockStyle.Fill;
                Controls.Add(real);
                _label.Visible = false;
                ShowsRealControl = true;
            }
        }

        /// <summary>
        /// The setting's tick box under Settings > General > Supervertaler Assistant pane, below the lead line
        /// "Show in the Supervertaler Assistant pane (restart required):" (also quoted in the panes' note).
        /// </summary>
        public const string SettingLabel = "TermLens and EverTM Matches, on a Matches tab";

        /// <summary>The SuperSearch tick box in the same group (quoted in SuperSearch's old pane).</summary>
        public const string SuperSearchSettingLabel = "SuperSearch, as a tab";

        /// <summary>Where both tick boxes are, as a note tells the user.</summary>
        public const string SettingPlace = "Settings \u2192 General \u2192 Supervertaler Assistant pane";
    }
}
