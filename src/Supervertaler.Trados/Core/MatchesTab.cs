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
    /// Supervertaler Assistant pane; 217; on for a new install). Michael, 18 Dec 2026: TermLens stacked above EverTM Matches split the right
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

        // ─── The one-time offer to existing users (Michael, 21 and 23 Dec 2026) ──────

        /// <summary>What the offer proposes: whichever of the two Assistant tabs the user does not have yet.</summary>
        [Flags]
        internal enum Offer { None = 0, MatchesTab = 1, SuperSearchTab = 2 }

        /// <summary>
        /// Its id in <see cref="AnnouncementState"/> (announcements.json in the settings folder). It was
        /// "matches-tab-offer-217" while the notice offered only the Matches tab; only test builds ever showed that
        /// one, so it is not read: whoever saw it is offered once more what they still do not have.
        /// </summary>
        internal const string OfferId = "assistant-tabs-offer-217";

        internal const string OfferIntroBoth = "New in the Supervertaler Assistant pane";
        internal const string OfferIntroMatches = "New: the Matches tab";
        internal const string OfferIntroSuperSearch = "New: SuperSearch as a tab";

        internal static readonly string OfferMessageBoth =
            "TermLens, EverTM Matches and SuperSearch can now be tabs of the Supervertaler Assistant pane instead of " +
            "panes of their own. That takes less room on a small screen and keeps everything together on a large one.\n\n" +
            "Tick what you would like to try and click Turn on, then close and reopen Trados Studio: the tabs appear " +
            "after the restart. Going back is just as easy: untick \u201C" + SettingLabel + "\u201D or \u201C" +
            SuperSearchSettingLabel + "\u201D under " + SettingPlace + " and restart.";

        internal static readonly string OfferMessageMatches =
            "TermLens, EverTM Matches and the segment\u2019s comments can now share one tab in the Supervertaler " +
            "Assistant pane. It takes less room on a small screen and keeps everything together on a large one, " +
            "and the boxes on it can be resized and reordered.\n\n" +
            "To try it, click Turn it on, then close and reopen Trados Studio: the tab appears after the restart. " +
            "Going back is just as easy: untick \u201C" + SettingLabel +
            "\u201D under " + SettingPlace + " and restart.";

        internal static readonly string OfferMessageSuperSearch =
            "SuperSearch can now be a tab of the Supervertaler Assistant pane instead of a pane of its own, so it " +
            "takes no extra room beside the editor.\n\n" +
            "To try it, click Turn it on, then close and reopen Trados Studio: the tab appears after the restart. " +
            "Going back is just as easy: untick \u201C" + SuperSearchSettingLabel +
            "\u201D under " + SettingPlace + " and restart.";

        internal const string ChoiceMatchesTitle = "The Matches tab";
        internal const string ChoiceMatchesText =
            "TermLens, EverTM Matches and the segment\u2019s comments on one tab, in boxes you can resize and reorder.";
        internal const string ChoiceSuperSearchTitle = "SuperSearch, as a tab";
        internal const string ChoiceSuperSearchText = "SuperSearch on a tab of the same pane.";

        internal const string OfferAccept = "Turn it on";
        internal const string OfferAcceptBoth = "Turn on";
        internal const string OfferDecline = "Not now";
        internal const string OfferLinkLabel = "See what it looks like \u2192";

        /// <summary>Shown after Turn it on: Studio is not restarted for the user (unsaved work), so say what is next
        /// (Michael, 21 Dec 2026: "Trados was not restarted. Do I need to restart it myself?").</summary>
        internal static string OfferDone(Offer accepted)
        {
            string what = accepted == (Offer.MatchesTab | Offer.SuperSearchTab)
                ? "The Matches tab and SuperSearch as a tab are switched on."
                : accepted == Offer.SuperSearchTab ? "SuperSearch as a tab is switched on." : "The Matches tab is switched on.";
            string them = accepted == (Offer.MatchesTab | Offer.SuperSearchTab) ? "them" : "it";
            return what + "\n\nClose and reopen Trados Studio to see " + them + ". Until then, everything stays where it is.";
        }

        /// <summary>Shown instead of <see cref="OfferDone"/> when the choice could not be saved: after a restart
        /// nothing would have changed, so the user must not be told to restart for it.</summary>
        internal static readonly string OfferNotSaved =
            "Supervertaler could not save this choice, so nothing changes after a restart.\n\n" +
            "You can switch it on later under " + SettingPlace + ".";

        internal static string OfferUrl(Offer items) => "https://docs.supervertaler.com/" +
            (items == Offer.SuperSearchTab ? HelpSystem.Topics.SuperSearch : HelpSystem.Topics.MatchesTab);

        /// <summary>
        /// At start-up, once ever: offers the Matches tab and SuperSearch as a tab, whichever of the two the user
        /// does not have. Both are on by default only for a new install (<see cref="TermLensSettings.MatchesInAssistantTab"/>,
        /// <see cref="TermLensSettings.SuperSearchInAssistantTab"/>), so this is how everyone who had the plugin
        /// before 217 hears of them. Never throws, never holds up the start.
        /// </summary>
        public static void OfferOnce(Control anchor)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var items = TakeOffer();
                    if (items == Offer.None) return;
                    StartupNotices.Enqueue(anchor, "assistant-tabs-offer", owner =>
                    {
                        using (var dlg = CreateOfferDialog(items))
                        {
                            if (StartupNotices.ShowOwned(dlg, owner) != DialogResult.Yes) return;
                            var accepted = Chosen(dlg, items);
                            if (accepted == Offer.None) return;
                            bool saved = AcceptOffer(accepted);
                            MessageBox.Show(owner, saved ? OfferDone(accepted) : OfferNotSaved, "Supervertaler for Trados",
                                MessageBoxButtons.OK, saved ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                        }
                    });
                }
                catch { /* an offer must never disrupt start-up */ }
            });
        }

        /// <summary>The notice for <paramref name="items"/>: with both, a tick box for each (both ticked), so either
        /// can be had without the other; with one, just Turn it on and Not now.</summary>
        internal static AnnouncementDialog CreateOfferDialog(Offer items)
        {
            if (items == (Offer.MatchesTab | Offer.SuperSearchTab))
                return new AnnouncementDialog(OfferIntroBoth, OfferMessageBoth, OfferUrl(items), OfferLinkLabel,
                    OfferDecline, OfferAcceptBoth, new[]
                    {
                        new AnnouncementDialog.Choice(ChoiceMatchesTitle, ChoiceMatchesText),
                        new AnnouncementDialog.Choice(ChoiceSuperSearchTitle, ChoiceSuperSearchText),
                    });
            bool matches = items == Offer.MatchesTab;
            return new AnnouncementDialog(matches ? OfferIntroMatches : OfferIntroSuperSearch,
                matches ? OfferMessageMatches : OfferMessageSuperSearch, OfferUrl(items), OfferLinkLabel,
                OfferDecline, OfferAccept);
        }

        /// <summary>What the user accepted in a notice closed with Turn on: the ticked ones, or the one offered.</summary>
        internal static Offer Chosen(AnnouncementDialog dlg, Offer items)
        {
            if (items != (Offer.MatchesTab | Offer.SuperSearchTab)) return items;
            var ticked = dlg.Ticked;
            return (ticked[0] ? Offer.MatchesTab : Offer.None) | (ticked[1] ? Offer.SuperSearchTab : Offer.None);
        }

        /// <summary>
        /// What to offer now; if anything, the offer is recorded as shown first, so closing it by any means, or
        /// Studio closing while it is up, means it is not shown again. Someone who has both tabs on is recorded as
        /// having seen it without being shown anything: a new install, or a user who tried them, is never asked
        /// later on after turning one off. Without Assistant access nothing is shown or recorded: neither tab would
        /// appear for them (the Assistant is behind its licence overlay), and they are asked once they have access.
        /// </summary>
        internal static Offer TakeOffer()
        {
            bool matches, superSearch, access;
            try
            {
                var s = SettingsService.Current;
                matches = s.MatchesInAssistantTab;
                superSearch = s.SuperSearchInAssistantTab;
                access = LicenseManager.Instance.HasAssistantAccess;
            }
            catch { return Offer.None; }

            var items = (matches ? Offer.None : Offer.MatchesTab) | (superSearch ? Offer.None : Offer.SuperSearchTab);
            if (items == Offer.None) { AnnouncementState.MarkShown(OfferId); return Offer.None; }
            if (!access) return Offer.None;
            if (AnnouncementState.HasBeenShown(OfferId)) return Offer.None;
            AnnouncementState.MarkShown(OfferId);
            return items;
        }

        /// <summary>Turn on: the same as ticking the settings; the tabs appear at the next start. False when the
        /// settings could not be saved (they are then on only until Studio closes, so nothing would change).</summary>
        internal static bool AcceptOffer(Offer accepted)
        {
            bool saved = SettingsService.TryUpdate(s =>
            {
                if ((accepted & Offer.MatchesTab) != 0) s.MatchesInAssistantTab = true;
                if ((accepted & Offer.SuperSearchTab) != 0) s.SuperSearchInAssistantTab = true;
            });
            try { DiagnosticLog.WriteAlways("Matches", "Turned on from the start-up offer (" + accepted + ")" + (saved ? "; it appears at the next start." : ", but the settings could not be saved.")); } catch { }
            return saved;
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
