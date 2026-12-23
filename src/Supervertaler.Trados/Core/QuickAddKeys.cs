using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Supervertaler.Trados.Controls;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// The quick-add shortcuts moved from Alt+Down / Alt+Up to Ctrl+Shift+Down / Ctrl+Shift+Up in 217 (Michael,
    /// 21 Dec 2026): someone selecting terms with Ctrl and the arrow keys is already on Ctrl, and Alt is hard to find
    /// without looking on some keyboards.
    ///
    /// <para><b>Studio holds both new keys by default</b>, in Studio 2022, 2024 and 2026: Select Next Row Content
    /// (Ctrl+Shift+Down) and Select Previous Row Content (Ctrl+Shift+Up), which extend a text selection into the next
    /// or previous row. Studio's own action wins a shared key (its ActionService puts plugin actions last), and the
    /// Options page does not mark the clash in red, because the two sit in different categories. So until those two
    /// are cleared, quick-add on the new keys does nothing at all.</para>
    ///
    /// <para><b>Who is affected.</b> Studio stores only the shortcuts a user has changed and takes the rest from the
    /// plugins' manifests at every start, so the new defaults reach everyone who never changed the quick-add keys,
    /// existing users included, not just new installs. Someone who did change them keeps their own keys.</para>
    ///
    /// <para><b>What this does</b> (<see cref="OfferOnce"/>): once, at start-up, reads the four bindings and, if
    /// quick-add is blocked, offers to clear Studio's two; if the user is still on Alt+Down / Alt+Up, suggests the new
    /// keys and offers to switch. It changes nothing unless the user clicks the button, and only those four bindings.
    /// It does exactly what Options › Keyboard Shortcuts › OK does: <c>IActionService.UpdateShortcuts</c> in Studio
    /// 2024 and 2026, <c>IActionInfo.Shortcuts</c> in Studio 2022. The change takes effect at once and Studio saves it
    /// with its other settings when it closes.</para>
    ///
    /// <para><b>Reflection, failing quietly.</b> <c>Sdl.Desktop.Platform</c> must not be referenced at compile time
    /// (Studio refuses the plugin, see CLAUDE.md), and these are Studio's internal action ids. Anything missing,
    /// renamed or throwing gives <see cref="Situation.Unknown"/>: nothing is shown, nothing recorded, one log
    /// line.</para>
    /// </summary>
    internal static class QuickAddKeys
    {
        internal const Keys NewWriteKeys = Keys.Control | Keys.Shift | Keys.Down;      // 196648
        internal const Keys NewProjectKeys = Keys.Control | Keys.Shift | Keys.Up;      // 196646
        internal const Keys OldWriteKeys = Keys.Alt | Keys.Down;                       // 262184
        internal const Keys OldProjectKeys = Keys.Alt | Keys.Up;                       // 262182

        internal const string WriteActionId = "TermLens_QuickAddTerm";
        internal const string ProjectActionId = "TermLens_QuickAddProjectTerm";
        internal const string StudioNextRowContentId = "SelectNextRowContentAction";
        internal const string StudioPreviousRowContentId = "SelectPreviousRowContentAction";

        /// <summary>Id in <see cref="AnnouncementState"/> (announcements.json in the settings folder).</summary>
        internal const string OfferId = "quick-add-keys-217";

        internal enum Situation
        {
            /// <summary>The bindings could not be read: show nothing, record nothing.</summary>
            Unknown,
            /// <summary>Quick-add works on keys of the user's own choosing, or the new keys are already free.</summary>
            Nothing,
            /// <summary>Quick-add is on a new key that a Studio action still holds, so it does nothing.</summary>
            Blocked,
            /// <summary>Quick-add is still on Alt+Down or Alt+Up (the user set them, or kept them from before 217).</summary>
            OldKeys,
        }

        /// <summary>The four bindings as Studio has them now. Null where one could not be read.</summary>
        internal sealed class Bindings
        {
            public Keys[] Write, Project, StudioNext, StudioPrevious;
        }

        /// <summary>
        /// Which notice, if any, <paramref name="b"/> calls for. Pure, for the tests. Blocked wins over OldKeys: someone
        /// with one action on Alt and the other on a blocked new key most needs to hear that one does nothing.
        /// </summary>
        internal static Situation Classify(Bindings b)
        {
            if (b == null || b.Write == null || b.Project == null || b.StudioNext == null || b.StudioPrevious == null)
                return Situation.Unknown;

            bool blocked = (Has(b.Write, NewWriteKeys) && Has(b.StudioNext, NewWriteKeys))
                        || (Has(b.Project, NewProjectKeys) && Has(b.StudioPrevious, NewProjectKeys));
            if (blocked) return Situation.Blocked;

            if (Has(b.Write, OldWriteKeys) || Has(b.Project, OldProjectKeys)) return Situation.OldKeys;
            return Situation.Nothing;
        }

        private static bool Has(Keys[] keys, Keys k) => keys != null && Array.IndexOf(keys, k) >= 0;

        // ─── The notice ───────────────────────────────────────────────

        internal const string BlockedIntro = "Quick-add shortcuts: one step left";
        internal const string BlockedMessage =
            "Ctrl+Shift+Down adds the terms you have selected in the source and target to your write termbases, and " +
            "Ctrl+Shift+Up adds them to the project termbase. (Until version 217 these were Alt+Down and Alt+Up.)\n\n" +
            "Trados Studio uses the same two keys for Select Next Row Content and Select Previous Row Content, and " +
            "Trados wins, so for now they do nothing for Supervertaler. Click Free the keys and Supervertaler removes " +
            "those two Trados shortcuts. They only extend a text selection into the next or previous row; " +
            "Alt+Shift+Down and Alt+Shift+Up still select whole rows.\n\n" +
            "To do it yourself, or to undo it later: " + OptionsPlace + ".";
        internal const string BlockedAccept = "Free the keys";

        internal const string OldKeysIntro = "New shortcuts for quick-add";
        internal const string OldKeysMessage =
            "Quick-add has new default shortcuts: Ctrl+Shift+Down adds the selected terms to your write termbases, " +
            "and Ctrl+Shift+Up adds them to the project termbase. When you select terms with Ctrl and the arrow keys, " +
            "your fingers are already in place, and there is no Alt key to find.\n\n" +
            "You are still on Alt+Down and Alt+Up, and you are welcome to stay there. To try the new keys, click " +
            "Switch to the new keys: Supervertaler moves both shortcuts and removes the two Trados shortcuts on the same keys " +
            "(Select Next Row Content and Select Previous Row Content).\n\n" +
            "You can change any of them back under " + OptionsPlace + ".";
        internal const string OldKeysAccept = "Switch to the new keys";
        internal const string OldKeysDecline = "Keep my keys";

        internal const string Decline = "Not now";
        internal const string LinkLabel = "Supervertaler\u2019s keyboard shortcuts \u2192";
        internal const string OptionsPlace = "File \u2192 Options \u2192 Keyboard Shortcuts";

        /// <summary>After a change that took: the keys quick-add now has, as Studio reports them.</summary>
        internal static string Done(Bindings after) =>
            "Done. Quick-add to your write termbases: " + Describe(after?.Write) +
            ". Quick-add to the project termbase: " + Describe(after?.Project) + ".";

        /// <summary>"Ctrl+Shift+Down", "Alt+Up or Ctrl+Shift+Up", "no shortcut".</summary>
        internal static string Describe(Keys[] keys)
        {
            if (keys == null || keys.Length == 0) return "no shortcut";
            return string.Join(" or ", keys.Select(k =>
                ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "") +
                ((k & Keys.Alt) != 0 ? "Alt+" : "") + (k & Keys.KeyCode)));
        }

        internal static readonly string NotDone =
            "Supervertaler could not change the Trados shortcuts, so nothing has changed.\n\n" +
            "To do it yourself: open " + OptionsPlace + ", search for Select Next Row Content and Select Previous " +
            "Row Content, and delete their shortcuts.";

        internal static string HelpUrl => "https://docs.supervertaler.com/" + HelpSystem.Topics.KeyboardShortcuts;

        internal static AnnouncementDialog CreateDialog(Situation s) =>
            s == Situation.OldKeys
                ? new AnnouncementDialog(OldKeysIntro, OldKeysMessage, HelpUrl, LinkLabel, OldKeysDecline, OldKeysAccept)
                : new AnnouncementDialog(BlockedIntro, BlockedMessage, HelpUrl, LinkLabel, Decline, BlockedAccept);

        /// <summary>
        /// At start-up, once ever, after the other notices: tells a user whose quick-add is blocked or still on the old
        /// keys, and offers to fix it with one click. Never throws, never holds up the start.
        /// </summary>
        public static void OfferOnce(Control anchor)
        {
            try
            {
                if (AnnouncementState.HasBeenShown(OfferId)) return;
                StartupNotices.Enqueue(anchor, "quick-add-keys", owner =>
                {
                    // On the UI thread, with Studio up: where Studio's action service is meant to be used.
                    var studio = StudioActions.Find(out var why);
                    var situation = studio == null ? Situation.Unknown : Classify(studio.Read());
                    if (situation == Situation.Unknown)
                    {
                        Log("not checked: " + (studio == null ? why : "a binding could not be read") + ". Nothing shown.");
                        return;
                    }
                    // Recorded before it is shown, so closing it by any means, or Studio closing meanwhile, ends it.
                    AnnouncementState.MarkShown(OfferId);
                    if (situation == Situation.Nothing) return;

                    using (var dlg = CreateDialog(situation))
                    {
                        if (StartupNotices.ShowOwned(dlg, owner) != DialogResult.Yes)
                        {
                            Log("offered (" + situation + "), declined.");
                            return;
                        }
                    }
                    bool ok = Apply(studio, situation);
                    Log("offered (" + situation + "), accepted: " + (ok ? "done." : "the change did not take."));
                    MessageBox.Show(owner, ok ? Done(studio.Read()) : NotDone, "Supervertaler for Trados", MessageBoxButtons.OK,
                        ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                });
            }
            catch { /* a notice must never disrupt start-up */ }
        }

        /// <summary>
        /// Frees the new keys (Studio's two actions lose them; their other keys, if any, stay) and, for
        /// <see cref="Situation.OldKeys"/>, moves the quick-add actions onto them. Then reads everything back: true only
        /// if quick-add now works on both new keys.
        /// </summary>
        internal static bool Apply(StudioActions studio, Situation situation)
        {
            try
            {
                var b = studio.Read();
                if (situation == Situation.OldKeys)
                {
                    studio.Set(WriteActionId, new[] { NewWriteKeys });
                    studio.Set(ProjectActionId, new[] { NewProjectKeys });
                }
                if (Has(b.StudioNext, NewWriteKeys))
                    studio.Set(StudioNextRowContentId, b.StudioNext.Where(k => k != NewWriteKeys).ToArray());
                if (Has(b.StudioPrevious, NewProjectKeys))
                    studio.Set(StudioPreviousRowContentId, b.StudioPrevious.Where(k => k != NewProjectKeys).ToArray());

                var after = studio.Read();
                var now = Classify(after);
                if (situation == Situation.OldKeys)
                    return now == Situation.Nothing && Has(after.Write, NewWriteKeys) && Has(after.Project, NewProjectKeys);
                return now != Situation.Blocked && now != Situation.Unknown;
            }
            catch (Exception ex)
            {
                Log("change failed: " + Inner(ex).Message);
                return false;
            }
        }

        private static void Log(string what)
        {
            try { DiagnosticLog.WriteAlways("QuickAddKeys", what); } catch { }
        }

        private static Exception Inner(Exception ex) => (ex as TargetInvocationException)?.InnerException ?? ex;

        // ─── Studio's action service, by reflection ───────────────────

        /// <summary>
        /// Studio's keyboard bindings: <c>StudioPlatform.Studio.ActiveWindow.ActionService</c>, public in Studio 2022,
        /// 2024 and 2026. Reading and writing a binding takes the 2024/2026 methods where they exist and the 2022
        /// property otherwise. UI thread only.
        /// </summary>
        internal sealed class StudioActions
        {
            private readonly object _service;
            private readonly PropertyInfo _actions;
            private readonly MethodInfo _getShortcuts, _updateShortcuts;   // 2024, 2026
            private PropertyInfo _infoId, _infoShortcuts;                   // _infoShortcuts: 2022

            private StudioActions(object service, PropertyInfo actions, MethodInfo get, MethodInfo update)
            {
                _service = service; _actions = actions; _getShortcuts = get; _updateShortcuts = update;
            }

            /// <summary>Null, with the reason in <paramref name="why"/>, when anything along the way is missing.</summary>
            public static StudioActions Find(out string why)
            {
                why = null;
                try
                {
                    var platform = AppDomain.CurrentDomain.GetAssemblies()
                        .FirstOrDefault(a => a.GetName().Name == "Sdl.Desktop.Platform");
                    var studioType = platform?.GetType("Sdl.Desktop.Platform.StudioPlatform", false);
                    var serviceType = platform?.GetType("Sdl.Desktop.Platform.CommandBars.IActionService", false);
                    var infoType = platform?.GetType("Sdl.Desktop.Platform.CommandBars.IActionInfo", false);
                    if (studioType == null || serviceType == null || infoType == null)
                    { why = "Sdl.Desktop.Platform types not found"; return null; }

                    var studio = studioType.GetProperty("Studio", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                    var window = studio?.GetType().GetProperty("ActiveWindow")?.GetValue(studio)
                                 ?? FindInterfaceProperty(studio, "ActiveWindow");
                    var service = window == null ? null
                        : (window.GetType().GetProperty("ActionService")?.GetValue(window) ?? FindInterfaceProperty(window, "ActionService"));
                    if (service == null) { why = "Studio's action service not available"; return null; }

                    return From(service, serviceType, infoType, out why);
                }
                catch (Exception ex)
                {
                    why = "lookup failed: " + Inner(ex).Message;
                    return null;
                }
            }

            /// <summary>
            /// The service as Studio's own <paramref name="serviceType"/> and <paramref name="infoType"/> describe it:
            /// split from <see cref="Find"/> so the tests can run it on the real Studio types and on stand-ins with the
            /// 2022 and the 2024/2026 shape. Null, with the reason, when a member is missing. <paramref name="service"/>
            /// may be null to check the members only.
            /// </summary>
            internal static StudioActions From(object service, Type serviceType, Type infoType, out string why)
            {
                why = null;
                var actionsProp = serviceType.GetProperty("Actions") ?? FindOnBases(serviceType, "Actions");
                if (actionsProp == null) { why = "IActionService.Actions not found"; return null; }
                var get = serviceType.GetMethod("GetShortcuts", new[] { typeof(string) });
                var update = serviceType.GetMethod("UpdateShortcuts", new[] { infoType, typeof(Keys[]) });
                var id = infoType.GetProperty("Id") ?? FindOnBases(infoType, "Id");
                var shortcuts = infoType.GetProperty("Shortcuts") ?? FindOnBases(infoType, "Shortcuts");
                if (id == null) { why = "IActionInfo.Id not found"; return null; }
                // Read and write the same way: both through the service (2024, 2026) or both through the info (2022).
                bool viaService = get != null && update != null;
                bool viaInfo = shortcuts != null && shortcuts.CanRead && shortcuts.CanWrite;
                if (!viaService && !viaInfo) { why = "no way to read and change a shortcut"; return null; }
                return new StudioActions(service, actionsProp, viaService ? get : null, viaService ? update : null)
                {
                    _infoId = id,
                    _infoShortcuts = viaService ? null : shortcuts,
                };
            }

            /// <summary>Tests: which API this uses, "service" (2024, 2026) or "info" (2022).</summary>
            internal string Api => _getShortcuts != null ? "service" : "info";

            /// <summary>The four bindings; one that cannot be read (an action Studio does not have) is null.</summary>
            public Bindings Read() => new Bindings
            {
                Write = Get(WriteActionId),
                Project = Get(ProjectActionId),
                StudioNext = Get(StudioNextRowContentId),
                StudioPrevious = Get(StudioPreviousRowContentId),
            };

            private Keys[] Get(string id)
            {
                try
                {
                    var info = Info(id);
                    if (info == null) return null;   // also what tells us Studio renamed or dropped an action
                    if (_getShortcuts != null) return _getShortcuts.Invoke(_service, new object[] { id }) as Keys[] ?? new Keys[0];
                    return _infoShortcuts.GetValue(info) as Keys[] ?? new Keys[0];
                }
                catch { return null; }
            }

            /// <summary>Gives action <paramref name="id"/> exactly <paramref name="keys"/> (none: cleared). Throws on failure.</summary>
            public void Set(string id, Keys[] keys)
            {
                var info = Info(id) ?? throw new InvalidOperationException("Studio has no action " + id);
                if (_updateShortcuts != null) _updateShortcuts.Invoke(_service, new[] { info, keys });
                else _infoShortcuts.SetValue(info, keys);
            }

            private object Info(string id)
            {
                // Read each time: Studio adds actions to the collection as plug-ins register them.
                foreach (var info in (_actions.GetValue(_service) as IEnumerable) ?? new object[0])
                    if (info != null && string.Equals(_infoId.GetValue(info) as string, id, StringComparison.Ordinal))
                        return info;
                return null;
            }

            private static PropertyInfo FindOnBases(Type iface, string name) =>
                iface.GetInterfaces().Select(i => i.GetProperty(name)).FirstOrDefault(p => p != null);

            private static object FindInterfaceProperty(object target, string name)
            {
                if (target == null) return null;
                foreach (var i in target.GetType().GetInterfaces())
                {
                    var p = i.GetProperty(name);
                    if (p != null) return p.GetValue(target);
                }
                return null;
            }
        }
    }
}
