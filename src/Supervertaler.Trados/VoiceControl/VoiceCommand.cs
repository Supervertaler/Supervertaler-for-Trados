using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.VoiceControl
{
    /// <summary>
    /// A single voice command: a spoken phrase (plus aliases) mapped to an
    /// action. Mirrors the Workbench VoiceCommand dataclass and its JSON
    /// shape (phrase / aliases / action_type / action / description /
    /// category / enabled) so command files can be exchanged between the
    /// two products. Workbench's AHK tiers ("ahk_script"/"ahk_inline") are
    /// not supported here – we run inside Studio, so "internal" +
    /// "keystroke" cover everything; AHK commands import as disabled.
    /// </summary>
    [DataContract]
    public class VoiceCommand
    {
        [DataMember(Name = "phrase")] public string Phrase { get; set; } = "";
        [DataMember(Name = "aliases")] public List<string> Aliases { get; set; } = new List<string>();
        /// <summary>"internal" or "keystroke" (AHK types load but stay disabled).</summary>
        [DataMember(Name = "action_type")] public string ActionType { get; set; } = "internal";
        /// <summary>Internal action id, or a keystroke chord like "ctrl+enter".</summary>
        [DataMember(Name = "action")] public string Action { get; set; } = "";
        [DataMember(Name = "description")] public string Description { get; set; } = "";
        [DataMember(Name = "category")] public string Category { get; set; } = "general";
        [DataMember(Name = "enabled")] public bool Enabled { get; set; } = true;

        /// <summary>
        /// The defaults generation a built-in command first shipped in
        /// (<see cref="VoiceCommandSet.CurrentDefaultsVersion"/>). Not saved: it only
        /// decides which defaults a file from an older generation has never been
        /// offered. 0 for the commands already in the set when saved files began
        /// recording a generation (3).
        /// </summary>
        internal int AddedIn { get; set; }

        /// <summary>
        /// The placeholder that marks an open slot in a spoken form: "select {phrase}".
        /// Everything before it is what the recogniser must hear; everything after it
        /// in the utterance is the argument handed to the action.
        ///
        /// <para>Until #125 every command was an exact phrase, which is why
        /// "select &lt;whatever the translator said&gt;" could not be expressed at all.
        /// A slot is deliberately only allowed at the END of a phrase: the words that
        /// fill it come from the document and can be anything, so a literal tail after
        /// them could not be told apart from the argument itself.</para>
        /// </summary>
        public const string Slot = "{phrase}";

        /// <summary>Whether any spoken form of this command ends in an open slot.</summary>
        public bool HasSlot()
        {
            return AllForms().Any(p => p.EndsWith(Slot, StringComparison.Ordinal));
        }

        /// <summary>
        /// The literal words in front of the slot, for every spoken form that has one -
        /// "select" for "select {phrase}". These are what go into the recogniser's
        /// grammar; the words that can fill the slot are added separately, per segment.
        /// </summary>
        public IEnumerable<string> SlotPrefixes()
        {
            foreach (var form in AllForms())
            {
                if (!form.EndsWith(Slot, StringComparison.Ordinal)) continue;
                var prefix = form.Substring(0, form.Length - Slot.Length).Trim();
                if (prefix.Length > 0) yield return prefix;
            }
        }

        /// <summary>Spoken forms with the slot placeholder still in them.</summary>
        internal IEnumerable<string> AllForms()
        {
            if (!string.IsNullOrWhiteSpace(Phrase))
                yield return Phrase.Trim().ToLowerInvariant();
            if (Aliases == null) yield break;
            foreach (var a in Aliases)
                if (!string.IsNullOrWhiteSpace(a))
                    yield return a.Trim().ToLowerInvariant();
        }

        /// <summary>
        /// All spoken forms (phrase + aliases), lower-cased and trimmed. Forms with an
        /// open slot are excluded - they never match literally, and putting
        /// "select {phrase}" in the exact-match table would mean the recogniser had to
        /// hear those braces.
        /// </summary>
        public IEnumerable<string> AllPhrases()
        {
            foreach (var form in AllForms())
                if (!form.EndsWith(Slot, StringComparison.Ordinal))
                    yield return form;
        }
    }

    [DataContract]
    internal class VoiceCommandFile
    {
        [DataMember(Name = "commands")] public List<VoiceCommand> Commands { get; set; }

        /// <summary>
        /// The defaults generation the file was last synced with. When the
        /// built-in default set grows, files saved under an older generation
        /// get the NEW defaults merged in on load – without touching the
        /// user's customisations. Absent in old files → 0 → merge runs.
        /// </summary>
        [DataMember(Name = "defaults_version")] public int DefaultsVersion { get; set; }
    }

    /// <summary>
    /// The user's command set: built-in defaults merged with (or replaced by)
    /// trados/settings/voice_commands.json. The Vosk recogniser runs in
    /// grammar mode, so this list IS the recognition vocabulary – the engine
    /// can only ever hear these phrases (plus [unk] for everything else).
    /// </summary>
    public static class VoiceCommandSet
    {
        /// <summary>
        /// Bump whenever commands are ADDED to Defaults(), and give each new
        /// command AddedIn = the new number - without it, existing users never
        /// get the command. Saved files from an older generation get the new
        /// commands merged in on load (NewDefaultsFor), so users with customised
        /// command sets still receive new defaults.
        /// History: 1 = initial set (20.126), 2 = match 1–9 / escape /
        /// top+bottom / add-term split (20.127), 3 = zoom in/out (20.128),
        /// 4 = undo (20.191), 5 = select / delete that / dictate (20.191),
        /// 6 = select source (20.191), 7 = dictate split into start/stop (20.191),
        /// 8 = select all (20.192), 9 = numbers / source numbers (#128),
        /// 10 = press enter, 11 = super search / web search (20.198),
        /// 12 = split segment / merge segments (20.204),
        /// 13 = repair match (FuzzyFixer, 20.208), 14 = assistant (20.218).
        /// </summary>
        internal const int CurrentDefaultsVersion = 14;

        public static string CommandsFilePath =>
            Path.Combine(UserDataPath.TradosSettingsDir, "voice_commands.json");

        /// <summary>
        /// Default commands – ready to roll with zero configuration.
        /// Keystrokes use Trados Studio's stock shortcuts (or this plugin's
        /// own registered shortcuts, which Studio dispatches the same way);
        /// internal actions call plugin code directly.
        /// </summary>
        public static List<VoiceCommand> Defaults()
        {
            return new List<VoiceCommand>
            {
                // Segment flow
                // "scratch that" is Dragon's, and decades of dictation users' fingers
                // and mouths are trained on it. "undo that" for everyone else.
                // #125. "select" carries an open slot: the words after it are matched
                // against the segment's own target text, which is also what the
                // recogniser's grammar is built from while that segment is open.
                new VoiceCommand { Phrase = "select {phrase}", Aliases = new List<string> { "choose {phrase}" }, ActionType = "internal", Action = "select_phrase", Description = "BETA. Select words in the target by saying them. Works for everyday words; the voice model does not know most technical terms, and says so.", Category = "editing", Enabled = false, AddedIn = 5 },
                new VoiceCommand { Phrase = "delete that", Aliases = new List<string> { "delete this", "remove that" }, ActionType = "internal", Action = "delete_selection", Description = "Delete whatever is selected in the target", Category = "editing", AddedIn = 5 },

                // #127. The words after "select source" are in the SOURCE language,
                // which the command model cannot pronounce - they are re-heard against
                // a model for that language, downloaded on first use. Off by default
                // for the same reason "dictate" is: it costs a 40 MB download, and an
                // installation whose source language has no model would only find out
                // by trying.
                new VoiceCommand { Phrase = "select source {phrase}", Aliases = new List<string> { "source select {phrase}" }, ActionType = "internal", Action = "select_source_phrase", Description = "BETA. Select words in the SOURCE segment by saying them. Needs a voice model for the source language, fetched the first time it is used. Read-only: \"delete that\" refuses a source selection.", Category = "editing", Enabled = false, AddedIn = 6 },

                // Off by default: it drives an EXTERNAL dictation tool, which most
                // installations will not have. Enabled on a machine without one, it
                // would send a chord nobody is listening for and then gate every
                // other command until it was said again - a trap for anyone who
                // tried it out of curiosity. Shipped visible and off, so it can be
                // found and read before it is switched on.
                // Two commands, not one toggle with a "stop" alias. The toggle was a
                // trap: "stop now" toggled, so saying it when dictation was already
                // off STARTED it, and every command after that was silently
                // suppressed by the dictation gate. Saying either of these twice is
                // now harmless.
                new VoiceCommand { Phrase = "dictate", Aliases = new List<string> { "start dictating" }, ActionType = "internal", Action = "dictate_on:ctrl+win+space:ZZEND", Description = "Hand over to an external dictation tool. Needs that tool set to start/stop on Ctrl+Win+Space.", Category = "editing", Enabled = false, AddedIn = 5 },
                new VoiceCommand { Phrase = "stop now", Aliases = new List<string> { "stop dictating" }, ActionType = "internal", Action = "dictate_off:ctrl+win+space:ZZEND", Description = "Take dictation back from the external tool. Map this spoken phrase to ZZEND in that tool's dictionary and the marker is removed automatically.", Category = "editing", Enabled = false, AddedIn = 7 },
                new VoiceCommand { Phrase = "undo that", Aliases = new List<string> { "scratch that", "undo" }, ActionType = "keystroke", Action = "ctrl+z", Description = "Undo the last change (Ctrl+Z)", Category = "editing", AddedIn = 4 },
                new VoiceCommand { Phrase = "confirm", Aliases = new List<string> { "confirm segment" }, ActionType = "keystroke", Action = "ctrl+enter", Description = "Confirm segment and move to next unconfirmed", Category = "editing" },
                new VoiceCommand { Phrase = "next segment", Aliases = new List<string> { "go down" }, ActionType = "internal", Action = "navigate_next", Description = "Move to the next segment (without confirming)", Category = "navigation" },
                new VoiceCommand { Phrase = "previous segment", Aliases = new List<string> { "go up" }, ActionType = "internal", Action = "navigate_previous", Description = "Move to the previous segment", Category = "navigation" },
                new VoiceCommand { Phrase = "go to the top", Aliases = new List<string> { "go to top" }, ActionType = "keystroke", Action = "ctrl+home", Description = "Jump to the first segment (Ctrl+Home)", Category = "navigation" },
                new VoiceCommand { Phrase = "go to the bottom", Aliases = new List<string> { "go to bottom" }, ActionType = "keystroke", Action = "ctrl+end", Description = "Jump to the last segment (Ctrl+End)", Category = "navigation" },
                new VoiceCommand { Phrase = "copy source", Aliases = new List<string> { "copy from source" }, ActionType = "keystroke", Action = "ctrl+insert", Description = "Copy source to target", Category = "editing" },
                new VoiceCommand { Phrase = "select all", Aliases = new List<string> { "select everything" }, ActionType = "keystroke", Action = "ctrl+a", Description = "Select all the text in the active segment (Ctrl+A)", Category = "editing", AddedIn = 8 },
                new VoiceCommand { Phrase = "clear target", Aliases = new List<string>(), ActionType = "keystroke", Action = "alt+delete", Description = "Clear the target segment", Category = "editing" },
                // Studio's own Split Segment (Alt+Shift+T) and Merge Segments
                // (Ctrl+Alt+S). Two words, like "press enter": a bare "split" or
                // "merge" is one short word competing with every segment's text.
                // Studio names one singular and the other plural, and people say
                // either, so both forms are accepted.
                new VoiceCommand { Phrase = "split segment", Aliases = new List<string> { "split segments" }, ActionType = "keystroke", Action = "alt+shift+t", Description = "Split the segment at the cursor (Studio's Split Segment, Alt+Shift+T)", Category = "editing", AddedIn = 12 },
                new VoiceCommand { Phrase = "merge segments", Aliases = new List<string> { "merge segment" }, ActionType = "keystroke", Action = "ctrl+alt+s", Description = "Merge the selected segments (Studio's Merge Segments, Ctrl+Alt+S)", Category = "editing", AddedIn = 12 },
                // Enter, for a dialog's default button. Two-word phrases on purpose:
                // a bare "enter" or "okay" is ordinary speech and would fire mid-sentence.
                new VoiceCommand { Phrase = "press enter", Aliases = new List<string> { "hit enter" }, ActionType = "keystroke", Action = "enter", Description = "Press Enter - the default button of an open dialog, or a new line in the editor", Category = "navigation", AddedIn = 10 },
                // #128: selecting by number - the route to words the voice model cannot hear.
                new VoiceCommand { Phrase = "numbers", Aliases = new List<string> { "show numbers", "number words" }, ActionType = "internal", Action = "number_words", Description = "Number the words of the target, then say \"select 12\" or \"select 12 to 14\". Opens by itself when a word cannot be heard.", Category = "editing", AddedIn = 9 },
                new VoiceCommand { Phrase = "source numbers", Aliases = new List<string> { "number source words" }, ActionType = "internal", Action = "number_source_words", Description = "Number the words of the SOURCE segment, then say the number to select.", Category = "editing", AddedIn = 9 },

                // TermLens – direct plugin calls (case-adapted insertion)
                new VoiceCommand { Phrase = "term one",   ActionType = "internal", Action = "insert_term_1", Description = "Insert TermLens match 1", Category = "termlens" },
                new VoiceCommand { Phrase = "term two",   ActionType = "internal", Action = "insert_term_2", Description = "Insert TermLens match 2", Category = "termlens" },
                new VoiceCommand { Phrase = "term three", ActionType = "internal", Action = "insert_term_3", Description = "Insert TermLens match 3", Category = "termlens" },
                new VoiceCommand { Phrase = "term four",  ActionType = "internal", Action = "insert_term_4", Description = "Insert TermLens match 4", Category = "termlens" },
                new VoiceCommand { Phrase = "term five",  ActionType = "internal", Action = "insert_term_5", Description = "Insert TermLens match 5", Category = "termlens" },
                new VoiceCommand { Phrase = "term six",   ActionType = "internal", Action = "insert_term_6", Description = "Insert TermLens match 6", Category = "termlens" },
                new VoiceCommand { Phrase = "term seven", ActionType = "internal", Action = "insert_term_7", Description = "Insert TermLens match 7", Category = "termlens" },
                new VoiceCommand { Phrase = "term eight", ActionType = "internal", Action = "insert_term_8", Description = "Insert TermLens match 8", Category = "termlens" },
                new VoiceCommand { Phrase = "term nine",  ActionType = "internal", Action = "insert_term_9", Description = "Insert TermLens match 9", Category = "termlens" },
                // Translation Results – Studio applies match N with Ctrl+N
                new VoiceCommand { Phrase = "match one",   ActionType = "keystroke", Action = "ctrl+1", Description = "Apply translation result 1", Category = "matches" },
                new VoiceCommand { Phrase = "match two",   ActionType = "keystroke", Action = "ctrl+2", Description = "Apply translation result 2", Category = "matches" },
                new VoiceCommand { Phrase = "match three", ActionType = "keystroke", Action = "ctrl+3", Description = "Apply translation result 3", Category = "matches" },
                new VoiceCommand { Phrase = "match four",  ActionType = "keystroke", Action = "ctrl+4", Description = "Apply translation result 4", Category = "matches" },
                new VoiceCommand { Phrase = "match five",  ActionType = "keystroke", Action = "ctrl+5", Description = "Apply translation result 5", Category = "matches" },
                new VoiceCommand { Phrase = "match six",   ActionType = "keystroke", Action = "ctrl+6", Description = "Apply translation result 6", Category = "matches" },
                new VoiceCommand { Phrase = "match seven", ActionType = "keystroke", Action = "ctrl+7", Description = "Apply translation result 7", Category = "matches" },
                new VoiceCommand { Phrase = "match eight", ActionType = "keystroke", Action = "ctrl+8", Description = "Apply translation result 8", Category = "matches" },
                new VoiceCommand { Phrase = "match nine",  ActionType = "keystroke", Action = "ctrl+9", Description = "Apply translation result 9", Category = "matches" },

                new VoiceCommand { Phrase = "term picker", Aliases = new List<string> { "pick term" }, ActionType = "internal", Action = "term_picker", Description = "Open the TermPicker dialog", Category = "termlens" },
                new VoiceCommand { Phrase = "term popup", Aliases = new List<string> { "show terms" }, ActionType = "internal", Action = "termlens_popup", Description = "Open the floating TermLens popup", Category = "termlens" },
                new VoiceCommand { Phrase = "add term", Aliases = new List<string> { "new term" }, ActionType = "internal", Action = "quick_add_term", Description = "Quick-add selection to the write termbases (Ctrl+Shift+Down)", Category = "termlens" },
                new VoiceCommand { Phrase = "add project term", Aliases = new List<string> { "project term" }, ActionType = "internal", Action = "quick_add_project_term", Description = "Quick-add selection to the project termbase (Ctrl+Shift+Up)", Category = "termlens" },

                // AI / search
                new VoiceCommand { Phrase = "translate", Aliases = new List<string> { "translate segment" }, ActionType = "keystroke", Action = "alt+t", Description = "AI-translate the active segment", Category = "translation" },
                new VoiceCommand { Phrase = "repair match", Aliases = new List<string> { "fix match" }, ActionType = "keystroke", Action = "ctrl+alt+f", Description = "FuzzyFixer: repair the best fuzzy TM match for the active segment with AI (Ctrl+Alt+F)", Category = "translation", AddedIn = 13 },
                new VoiceCommand { Phrase = "concordance", Aliases = new List<string> { "search memory" }, ActionType = "keystroke", Action = "f3", Description = "Concordance search on the selection", Category = "lookup" },
                // Two words, not "supersearch": the model's lexicon has no such word,
                // and a grammar word it lacks is dropped in silence (VoiceVocabulary).
                // Said naturally, "SuperSearch" is heard as these two.
                new VoiceCommand { Phrase = "super search", ActionType = "keystroke", Action = "alt+s", Description = "SuperSearch the selection across the project's files (Alt+S)", Category = "lookup", AddedIn = 11 },
                new VoiceCommand { Phrase = "web search", Aliases = new List<string> { "search the web" }, ActionType = "keystroke", Action = "alt+w", Description = "Open the selection in the enabled SuperSearch web resources (Alt+W)", Category = "lookup", AddedIn = 11 },

                // Internal, not a keystroke: a keystroke is refused while the cursor is in one of
                // our panes, and saying it again there is how you go back to the segment.
                new VoiceCommand { Phrase = "assistant", Aliases = new List<string> { "show assistant" }, ActionType = "internal", Action = "show_assistant", Description = "Bring the Supervertaler Assistant to the front; say it again to go back to the segment (Alt+A)", Category = "view", AddedIn = 14 },

                // Editor font size. Studio's font-adaptation actions ship with NO
                // default shortcut. One-time setup: File > Options > Keyboard
                // Shortcuts > Editor, scroll to the actions named simply
                // "Increase" / "Decrease" (there is no search box on that
                // page) and bind Ctrl+Alt+PgUp / Ctrl+Alt+PgDn.
                new VoiceCommand { Phrase = "zoom in", Aliases = new List<string> { "bigger font" }, ActionType = "keystroke", Action = "ctrl+alt+pgup", Description = "Increase editor font size (bind Ctrl+Alt+PgUp to Keyboard Shortcuts > Editor > ‘Increase’ once)", Category = "view" },
                new VoiceCommand { Phrase = "zoom out", Aliases = new List<string> { "smaller font" }, ActionType = "keystroke", Action = "ctrl+alt+pgdn", Description = "Decrease editor font size (bind Ctrl+Alt+PgDn to Keyboard Shortcuts > Editor > ‘Decrease’ once)", Category = "view" },

                // Control
                new VoiceCommand { Phrase = "escape", Aliases = new List<string> { "close window" }, ActionType = "keystroke", Action = "escape", Description = "Close the focused popup/dialog (term popup, TermPicker…)", Category = "control" },
                new VoiceCommand { Phrase = "stop listening", Aliases = new List<string> { "voice off" }, ActionType = "internal", Action = "stop_listening", Description = "Turn voice commands off", Category = "control" },
            };
        }

        /// <summary>Loads the user's commands, falling back to the defaults.</summary>
        public static List<VoiceCommand> Load()
        {
            try
            {
                if (File.Exists(CommandsFilePath))
                {
                    VoiceCommandFile data;
                    using (var fs = File.OpenRead(CommandsFilePath))
                    {
                        var ser = new DataContractJsonSerializer(typeof(VoiceCommandFile));
                        data = (VoiceCommandFile)ser.ReadObject(fs);
                    }
                    if (data?.Commands != null && data.Commands.Count > 0)
                    {
                        // AHK-tier commands from a Workbench export can't run here
                        foreach (var c in data.Commands)
                        {
                            if (c.ActionType != null && c.ActionType.StartsWith("ahk", StringComparison.OrdinalIgnoreCase))
                                c.Enabled = false;
                            if (c.Aliases == null) c.Aliases = new List<string>();
                        }

                        // 217: the quick-add keys moved, so a saved "add term" that still presses
                        // Alt+Down would now press Studio's Focus Next Row instead.
                        if (MigrateQuickAddKeystrokes(data.Commands) && data.DefaultsVersion >= CurrentDefaultsVersion)
                            Save(data.Commands);

                        // File saved under an older defaults generation: add the
                        // defaults shipped since. Persist so the merge runs once
                        // per generation.
                        if (data.DefaultsVersion < CurrentDefaultsVersion)
                        {
                            data.Commands.AddRange(NewDefaultsFor(data.Commands, data.DefaultsVersion));
                            Save(data.Commands);
                        }
                        return data.Commands;
                    }
                }
            }
            catch { /* fall through to defaults */ }
            return Defaults();
        }

        /// <summary>
        /// The built-in defaults a command file saved under generation
        /// <paramref name="savedVersion"/> has never been offered.
        ///
        /// <para>Only defaults that shipped AFTER that generation. Until 20.204 every
        /// default missing from the file was added, so a command the translator had
        /// deleted - or renamed - came back with each new generation, and the Help
        /// had to say "untick it rather than delete it". A file with no generation
        /// (0) predates the mechanism, or is a Workbench export: everything it lacks
        /// is new to it.</para>
        ///
        /// <para>And never one that shares a spoken form with a command the file
        /// already has, aliases included. The first command to claim a phrase owns
        /// it (VoiceCommandExecutor.LoadCommands), so a default added beside the
        /// translator's own "merge segments" would be dead in part and live through
        /// its other forms - a second command for words they had already given a
        /// meaning.</para>
        /// </summary>
        internal static List<VoiceCommand> NewDefaultsFor(List<VoiceCommand> saved, int savedVersion)
        {
            var taken = new HashSet<string>(saved.SelectMany(c => c.AllForms()), StringComparer.OrdinalIgnoreCase);
            return Defaults()
                .Where(d => savedVersion == 0 || d.AddedIn > savedVersion)
                .Where(d => !d.AllForms().Any(taken.Contains))
                .ToList();
        }

        /// <summary>
        /// 217: turns the built-in "add term" / "add project term" commands, as saved before 217
        /// (a keystroke pressing Alt+Down / Alt+Up, the quick-add keys until then), into the
        /// internal action that runs quick-add directly, whatever keys it is on. Pressing the old
        /// keys would now reach Studio's Focus Next/Previous Row. True if anything changed.
        ///
        /// <para>Only those two: a command is taken for the built-in one by its phrase or by the
        /// built-in description, and the key must be the one that command pressed. A command the
        /// translator made to press Alt+Down (Studio's own Focus Next Row) is left alone, at
        /// this load and every later one; a migrated command no longer matches, so this changes
        /// a file once.</para>
        /// </summary>
        internal static bool MigrateQuickAddKeystrokes(List<VoiceCommand> commands)
        {
            bool changed = false;
            foreach (var c in commands ?? new List<VoiceCommand>())
            {
                if (c == null || !string.Equals(c.ActionType, "keystroke", StringComparison.OrdinalIgnoreCase)) continue;
                var key = (c.Action ?? "").Replace(" ", "").ToLowerInvariant();
                var phrase = (c.Phrase ?? "").Trim();
                string to = null;
                if (key == "alt+down" && (phrase.Equals("add term", StringComparison.OrdinalIgnoreCase) ||
                                          c.Description == OldWriteDescription))
                    to = "quick_add_term";
                else if (key == "alt+up" && (phrase.Equals("add project term", StringComparison.OrdinalIgnoreCase) ||
                                             c.Description == OldProjectDescription))
                    to = "quick_add_project_term";
                if (to == null) continue;
                c.ActionType = "internal";
                c.Action = to;
                if (c.Description == OldWriteDescription) c.Description = "Quick-add selection to the write termbases (Ctrl+Shift+Down)";
                else if (c.Description == OldProjectDescription) c.Description = "Quick-add selection to the project termbase (Ctrl+Shift+Up)";
                changed = true;
            }
            return changed;
        }

        // The built-in descriptions before 217.
        private const string OldWriteDescription = "Quick-add selection to the write termbases (Alt+Down)";
        private const string OldProjectDescription = "Quick-add selection to the project termbase (Alt+Up)";

        public static void Save(List<VoiceCommand> commands)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CommandsFilePath));
                using (var ms = new MemoryStream())
                {
                    var ser = new DataContractJsonSerializer(typeof(VoiceCommandFile));
                    ser.WriteObject(ms, new VoiceCommandFile
                    {
                        Commands = commands,
                        DefaultsVersion = CurrentDefaultsVersion
                    });
                    File.WriteAllBytes(CommandsFilePath, ms.ToArray());
                }
            }
            catch { /* non-fatal – commands just aren't persisted */ }
        }

        /// <summary>
        /// Grammar phrases for the Vosk recogniser: every enabled spoken form,
        /// deduplicated. "[unk]" is appended by the engine.
        /// </summary>
        public static List<string> GrammarPhrases(List<VoiceCommand> commands)
        {
            // #125: a slot command contributes its PREFIX ("select"), not its
            // spoken form - the words that fill the slot come from the open
            // segment and are added by the caller, because they change as the
            // translator moves through the document.
            return commands.Where(c => c.Enabled)
                           .SelectMany(c => c.AllPhrases().Concat(c.SlotPrefixes()))
                           .Distinct()
                           .ToList();
        }
    }
}
