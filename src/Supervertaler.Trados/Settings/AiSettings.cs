using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using Supervertaler.Trados.Models;
using System.Runtime.Serialization.Json;
using Supervertaler.Trados.Core;

namespace Supervertaler.Trados.Settings
{
    /// <summary>
    /// The kind of work a request is, which decides the model it goes to
    /// (docs/design/model-per-task.md). Every feature that calls the AI names one.
    /// </summary>
    public enum AiTask
    {
        /// <summary>Batch Translate, Translate active segment, Chat, QuickLauncher,
        /// AI Proofreader, FigureLens: the model chosen as "Translation".</summary>
        Translation,
        /// <summary>FuzzyFixer, choosing articles from a large memory bank,
        /// AutoPrompt's two helper requests, Add term with abbreviation, AutoTagger:
        /// a narrow instruction to follow exactly.</summary>
        Light,
        /// <summary>AutoPrompt's own request: reads the whole document once and
        /// writes the prompt every later segment is translated with.</summary>
        PromptWriting
    }

    /// <summary>The model a provider uses for one kind of task, when the user
    /// chose one other than the Translation model.</summary>
    [DataContract]
    public class TaskModelEntry
    {
        [DataMember(Name = "provider")] public string Provider { get; set; } = "";
        /// <summary>"light" or "autoprompt".</summary>
        [DataMember(Name = "task")] public string Task { get; set; } = "";
        [DataMember(Name = "model")] public string Model { get; set; } = "";
    }

    /// <summary>
    /// AI provider settings, stored as part of the plugin's settings.json.
    /// API key fallback chain: plugin-local → Supervertaler desktop app settings.
    /// </summary>
    [DataContract]
    public class AiSettings
    {
        [DataMember(Name = "selectedProvider")]
        public string SelectedProvider { get; set; } = "openai";

        [DataMember(Name = "openaiModel")]
        // Named, not taken by position: this was OpenAiModels[1], meant as GPT-5.4
        // Mini, and each addition to the top of the list silently moved it (to
        // GPT-5.6 Terra in 18.20.144). The OpenAI list is now ordered by price,
        // so its default is the middle entry, GPT-6.1 Sol (Michael, 2026-10-07).
        public string OpenAiModel { get; set; } = LlmModels.DefaultOpenAiModelId;

        [DataMember(Name = "claudeModel")]
        // Named, not ClaudeModels[0]: that list runs cheapest first since 20.209.
        public string ClaudeModel { get; set; } = LlmModels.DefaultClaudeModelId;

        [DataMember(Name = "geminiModel")]
        public string GeminiModel { get; set; } = LlmModels.GeminiModels[0].Id;

        [DataMember(Name = "grokModel")]
        public string GrokModel { get; set; } = LlmModels.GrokModels[0].Id;

        [DataMember(Name = "mistralModel")]
        public string MistralModel { get; set; } = LlmModels.MistralModels[0].Id;

        [DataMember(Name = "deepSeekModel")]
        public string DeepSeekModel { get; set; } = LlmModels.DeepSeekModels[0].Id;

        [DataMember(Name = "openRouterModel")]
        public string OpenRouterModel { get; set; } = LlmModels.OpenRouterModels[0].Id;

        [DataMember(Name = "ollamaModel")]
        public string OllamaModel { get; set; } = LlmModels.OllamaModels[0].Id;

        [DataMember(Name = "ollamaEndpoint")]
        public string OllamaEndpoint { get; set; } = "http://localhost:11434";

        /// <summary>
        /// User-configurable timeout for Ollama requests, in minutes.
        /// 0 means automatic (based on model size: 3–10 min).
        /// </summary>
        [DataMember(Name = "ollamaTimeoutMinutes")]
        public int OllamaTimeoutMinutes { get; set; }

        [DataMember(Name = "apiKeys")]
        public AiApiKeys ApiKeys { get; set; } = new AiApiKeys();

        [DataMember(Name = "customOpenAiProfiles")]
        public List<CustomOpenAiProfile> CustomOpenAiProfiles { get; set; }
            = new List<CustomOpenAiProfile>();

        /// <summary>
        /// Models fetched from the providers' own lists (#106), one entry per
        /// provider and id, so a model released after this plugin build can be
        /// picked without a plugin update. Shown after the curated list; replaced
        /// per provider on every fetch. Absent in older settings files.
        /// </summary>
        [DataMember(EmitDefaultValue = false)]
        public List<FetchedModelEntry> FetchedModels { get; set; } = new List<FetchedModelEntry>();

        /// <summary>
        /// Retired model ids whose move the user has still to be told about
        /// (<see cref="ModelMoveNotices"/>). Added by
        /// <see cref="MoveOffRetiredModels"/> in the same object as the moved
        /// model, so whichever component saves next writes both together and the
        /// notice cannot be lost by a save that happens before it is shown. The AI
        /// Assistant shows each one in the chat and then removes it
        /// (<see cref="MarkModelNoticesShown"/>). Null or absent: none.
        /// </summary>
        [DataMember(Name = "pendingModelNotices", EmitDefaultValue = false)]
        public List<string> PendingModelNotices { get; set; }

        /// <summary>
        /// The moves worth telling the user about, by the retired id: only where
        /// the move changes what they pay. Other moves (Gemini 4 Argon to Carbon,
        /// at the same price; ids the provider itself already routes) are silent.
        /// <para>The free Qwen entry is for 213 and 214 only, which moved it to
        /// the paid route: from 215 a saved free Qwen is left as it is and its
        /// requests fail saying why (core LlmModels.WithdrawnModels), so no new
        /// notice is recorded, but one still pending is shown. Its price depends
        /// on the provider OpenRouter routes to, so the text gives the range
        /// (openrouter.ai/api/v1/models/qwen/qwen3.8-27b/endpoints, 17 Dec 2026),
        /// not one provider's price as 213 did.</para>
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> ModelMoveNotices =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["qwen/qwen3.8-27b:free"] =
                    "OpenRouter has withdrawn the free Qwen 3.8 27B model, and an earlier version of Supervertaler " +
                    "moved you to the same model at its paid price. OpenRouter charges it at the rate of whichever " +
                    "provider serves the request: on 17 December 2026 from $0.04 to $0.99 per million input tokens " +
                    "and from $1.05 to $3.20 per million output tokens. To use a different model, choose one in " +
                    "Settings \u2192 AI Settings.",
            };

        /// <summary>
        /// Advanced mode (#106): the model dropdown and menus show everything the
        /// provider's list returned, not only the curated few. Off by default - a
        /// translator in a hurry wants the short list with the verdicts.
        /// </summary>
        [DataMember(EmitDefaultValue = false)]
        public bool ShowAllModels { get; set; }

        /// <summary>
        /// #109: send the document's list numbering (claim numbers, lettered steps,
        /// bullets) to the AI as structure context, as a "[#e)]" prefix on the source
        /// with a rule explaining it. On by default from 18.20.189: 18.20.188 shipped
        /// it opt-in, the real runs showed no sentinel reaching a target, and the
        /// strip makes the failure mode a log line. No checkbox - this is a hidden
        /// kill switch for support cases, edited in settings.json. The default is also set in the
        /// OnDeserializing hook, so a settings file written before the property
        /// existed comes out ON rather than at the bool default.
        /// </summary>
        [DataMember(Name = "structureContext")]
        public bool StructureContext { get; set; } = true;

        /// <summary>
        /// Where the AI's [[TC: ...]] comment on a segment goes when a translation is
        /// written: false (the default) keeps it at the end of the target, true takes
        /// it out and adds it to the segment as a Trados comment. Batch Translate,
        /// Translate active segment and Paste from Clipboard all honour it.
        ///
        /// <para>Inline by default because that is how a translator who reads every
        /// flag works: the marker is in front of them while they review, and they
        /// turn it into a comment by hand, anchored to the exact words it is about
        /// (ruled 2026-09-24, default confirmed 2026-09-28). A bool whose default is
        /// false needs no OnDeserializing seed.</para>
        /// </summary>
        [DataMember(Name = "tcMarkersAsComments")]
        public bool TcMarkersAsComments { get; set; }

        /// <summary>
        /// Whether a proofreading finding added as a Trados comment starts with
        /// "AI proofreader (model):", naming the model that made it. On by default
        /// (seeded in OnDeserializing), so the person who gets the file can tell an
        /// AI's comment from a colleague's; off leaves only the issue and the
        /// suggestion (Michael, 17 Oct 2026).
        /// </summary>
        [DataMember(Name = "proofreadCommentLabel")]
        public bool ProofreadCommentLabel { get; set; } = true;

        /// <summary>
        /// Batch Translate gives every later occurrence of a source segment the
        /// translation of its first, so one run never delivers two translations of
        /// the same sentence. Nothing sent to the AI changes. On by default (seeded
        /// in OnDeserializing; Michael, 22 Oct 2026; docs/design/consistent-repetitions.md).
        /// </summary>
        [DataMember(Name = "keepRepetitionsConsistent")]
        public bool KeepRepetitionsConsistent { get; set; } = true;

        /// <summary>
        /// The region of the user's Microsoft Translator resource ("westeurope"), or
        /// empty for a Global one, which needs none. Not a secret, so here and not
        /// in the key file; Sidekick keeps its own copy in its settings.ini
        /// (docs/design/mt-engines.md §8).
        /// </summary>
        [DataMember(Name = "microsoftTranslatorRegion")]
        public string MicrosoftTranslatorRegion { get; set; } = "";

        [DataMember(Name = "selectedCustomProfileName")]
        public string SelectedCustomProfileName { get; set; } = "";

        [DataMember(Name = "batchSize")]
        public int BatchSize { get; set; } = 20;

        /// <summary>
        /// Relative path of the selected custom prompt from the prompt library.
        /// Empty string means no custom prompt (use default system prompt only).
        /// </summary>
        [DataMember(Name = "selectedPromptPath")]
        public string SelectedPromptPath { get; set; } = "";

        /// <summary>
        /// The proofreading prompt, kept apart from the translation one. Until
        /// 18.20.192 both modes of the batch panel wrote the same field, so a
        /// proofread run replaced the recorded translation prompt.
        /// </summary>
        [DataMember(Name = "selectedProofreadPromptPath")]
        public string SelectedProofreadPromptPath { get; set; } = "";

        /// <summary>The Revise prompt, kept apart from the other two for the same
        /// reason: a Revise prompt describes one change, and must never become the
        /// translation or proofreading prompt by being chosen in another mode.</summary>
        [DataMember(Name = "selectedRevisePromptPath")]
        public string SelectedRevisePromptPath { get; set; } = "";

        public string GetBatchPrompt(BatchMode mode) =>
            (mode == BatchMode.Proofread ? SelectedProofreadPromptPath
                : mode == BatchMode.Revise ? SelectedRevisePromptPath
                : SelectedPromptPath) ?? "";

        public void SetBatchPrompt(BatchMode mode, string path)
        {
            if (mode == BatchMode.Proofread) SelectedProofreadPromptPath = path ?? "";
            else if (mode == BatchMode.Revise) SelectedRevisePromptPath = path ?? "";
            else SelectedPromptPath = path ?? "";
        }

        /// <summary>
        /// User's custom system prompt override. When non-null and non-empty,
        /// replaces the entire base system prompt (tag preservation, number formatting, etc.).
        /// Null means use the default base system prompt.
        /// </summary>
        [DataMember(Name = "customSystemPrompt")]
        public string CustomSystemPrompt { get; set; }

        /// <summary>
        /// Editable instruction used by AutoTagger (places the source segment's
        /// inline tags into an existing translation). Null/empty means use
        /// <see cref="DefaultAutoTaggerInstruction"/>. Supports the placeholders
        /// {{SOURCE_TEXT}} (source with &lt;tN&gt; markers), {{TARGET_TEXT}}
        /// (the tag-free target) and {{TAG_LIST}} (the ordered source tags).
        /// </summary>
        [DataMember(Name = "autoTaggerInstruction")]
        public string AutoTaggerInstruction { get; set; }

        /// <summary>Built-in default for <see cref="AutoTaggerInstruction"/>.</summary>
        public const string DefaultAutoTaggerInstruction =
            "The source segment below contains inline tags written as <t1>…</t1> " +
            "(paired) and <t2/> (standalone). Insert these exact tags into the " +
            "target translation at the positions that match the source meaning " +
            "(a paired tag must wrap the translated word(s) it wrapped in the source).\n\n" +
            "STRICT RULES:\n" +
            "- Use every tag exactly once; keep each tag's number identical to the source.\n" +
            "- Keep opening/closing tags correctly paired; never output an empty pair like <t1></t1>.\n" +
            "- DO NOT change, add, remove, translate, reorder, or re-spell any WORDS of the " +
            "target. Only insert tags between the existing words.\n" +
            "- Output ONLY the tagged target text, with no labels or commentary.\n\n" +
            "Tags to place: {{TAG_LIST}}\n\n" +
            "Source (with tags):\n{{SOURCE_TEXT}}\n\n" +
            "Target (no tags):\n{{TARGET_TEXT}}";

        /// <summary>The active AutoTagger instruction (user override or default).</summary>
        public string GetAutoTaggerInstruction() =>
            string.IsNullOrWhiteSpace(AutoTaggerInstruction)
                ? DefaultAutoTaggerInstruction
                : AutoTaggerInstruction;

        /// <summary>
        /// IDs of termbases disabled for AI context.
        /// Empty means all termbases contribute to AI prompts.
        /// Separate from TermLensSettings.DisabledTermbaseIds (which controls TermLens display).
        ///
        /// NB: The privacy-first default is opt-in (nothing included). That is achieved
        /// at first load via the AiTermbaseIdsInitialized flag below: when the flag is
        /// false and this list is empty, the editor migrates by populating this list
        /// with ALL currently-known termbase IDs (effectively disabling everything),
        /// then sets the flag. Existing users with explicit choices (any non-empty list)
        /// or who have already been migrated (flag=true) keep their state untouched.
        /// </summary>
        [DataMember(Name = "disabledAiTermbaseIds")]
        public List<long> DisabledAiTermbaseIds { get; set; } = new List<long>();

        /// <summary>
        /// One-shot migration marker for the opt-in AI termbase default.
        /// false (default for files that pre-date this field) = needs migration.
        /// true = either already migrated, or the user has explicitly chosen their
        /// preferences via the AI Settings dialog. Mirror of ProjectSettings'
        /// per-project flag of the same name, applied at the global level.
        /// </summary>
        [DataMember(Name = "aiTermbaseIdsInitialized")]
        public bool AiTermbaseIdsInitialized { get; set; }

        /// <summary>
        /// IDs of MultiTerm (.sdltb) termbases the user has EXPLICITLY enabled for AI.
        /// MultiTerm termbases are opt-in (default off): unlike Supervertaler .db termbases
        /// — which the one-shot migration adds to <see cref="DisabledAiTermbaseIds"/> so they
        /// start unticked — MultiTerm termbases are discovered per-project after that
        /// migration, so they can't rely on the disabled-list mechanism. They are therefore
        /// tracked here by their (negative) SyntheticId and are sent to the AI ONLY when
        /// present in this list (i.e. the user ticks the AI column for them).
        /// </summary>
        [DataMember(Name = "enabledAiMultiTermIds")]
        public List<long> EnabledAiMultiTermIds { get; set; } = new List<long>();

        /// <summary>
        /// Single source of truth for "may this termbase's terms be sent to the AI?".
        /// MultiTerm termbases (negative SyntheticId) are opt-in: included only when the
        /// user has explicitly enabled them. Supervertaler .db termbases (non-negative Id)
        /// are included unless the user has disabled them. Both default to NOT sending.
        /// </summary>
        public bool IsTermbaseAiEnabled(long termbaseId)
        {
            if (termbaseId < 0)
                return EnabledAiMultiTermIds != null && EnabledAiMultiTermIds.Contains(termbaseId);
            return DisabledAiTermbaseIds == null || !DisabledAiTermbaseIds.Contains(termbaseId);
        }

        /// <summary>
        /// Whether to include TM (Translation Memory) fuzzy matches in AI context.
        /// Default: true – TM matches provide useful reference for the AI.
        /// </summary>
        [DataMember(Name = "includeTmMatches")]
        public bool IncludeTmMatches { get; set; } = true;

        /// <summary>
        /// Send translation-memory matches to the AI during Batch Translate. On by
        /// default; the checkbox sits on the Batch Operations tab because whether a
        /// job's TM can be trusted is a per-job judgement.
        ///
        /// <para>#116 searches the project's memories, so a match arrives with the
        /// source it was made for and a fuzzy can be shown honestly. #110 is the
        /// fallback where no memory can be searched, and sends only 100% matches.
        /// See the note on BatchSegment.TmMatchPercent.</para>
        ///
        /// <para>This carried no [DataMember] until 18.20.190, so it did not
        /// persist: DataContractJsonSerializer writes only marked members, and the
        /// checkbox silently returned to on at every restart.</para>
        /// </summary>
        [DataMember(Name = "sendTmMatchesInBatch")]
        public bool SendTmMatchesInBatch { get; set; } = true;

        /// <summary>
        /// #116: the lowest match percentage worth sending. The settings spinner
        /// offers 50-100; a lower number in the file is honoured but clamped to 50
        /// the next time the panel is opened. 70 is where
        /// Studio's own fuzzy band starts; below it the "match" competes with the
        /// termbase and SuperMemory for the model's attention while agreeing with
        /// the segment mostly by accident. Set it to 100 to send exact matches only.
        ///
        /// <para>A fuzzy is only safe because its own source travels with it, so
        /// the model can see which words differ - which is why this can be lowered
        /// at all. Never send a target without that source.</para>
        /// </summary>
        [DataMember(Name = "tmFuzzyMinScore")]
        public int TmFuzzyMinScore { get; set; } = 70;

        /// <summary>
        /// Whether the full document content (all source segments, up to
        /// <see cref="DocumentContextMaxSegments"/>) goes to the AI as context, for
        /// the BATCH features: Batch Translate, Batch Proofread, Translate active
        /// segment (Alt+T), SuperBench and the Batch prompt previews. The tick box
        /// is on the Batch Operations tab.
        ///
        /// <para>Until 208 this one setting decided for Chat and QuickLauncher
        /// too. It keeps its name in the file, so a settings file from before
        /// needs no migration; Chat has <see cref="IncludeDocumentContextInChat"/>.</para>
        /// </summary>
        [DataMember(Name = "includeDocumentContext")]
        public bool IncludeDocumentContext { get; set; } = true;

        /// <summary>
        /// The same for Chat and QuickLauncher (the tick box on the Chat tab). Null
        /// = never set: Chat then follows <see cref="IncludeDocumentContext"/>, as
        /// it did while there was one setting. Not written to the file while null.
        /// Read it through <see cref="ChatIncludesDocumentContext"/>.
        /// </summary>
        [DataMember(Name = "includeDocumentContextInChat", EmitDefaultValue = false)]
        public bool? IncludeDocumentContextInChat { get; set; }

        /// <summary>Whether Chat and QuickLauncher send the document: Chat's own
        /// setting, or the batch one while Chat's has never been set. Not stored.</summary>
        public bool ChatIncludesDocumentContext => IncludeDocumentContextInChat ?? IncludeDocumentContext;

        /// <summary>The Chat tab's tick box was changed. The batch setting is not touched.</summary>
        public void SetChatDocumentContext(bool include)
        {
            IncludeDocumentContextInChat = include;
        }

        /// <summary>
        /// The Batch Operations tab's tick box was changed. Chat keeps what it
        /// had: while Chat's setting has never been set it follows this one, so it
        /// is first given the value it has been following.
        /// </summary>
        public void SetBatchDocumentContext(bool include)
        {
            if (IncludeDocumentContextInChat == null && include != IncludeDocumentContext)
                IncludeDocumentContextInChat = IncludeDocumentContext;
            IncludeDocumentContext = include;
        }

        /// <summary>
        /// Maximum number of source segments to include in the AI chat prompt.
        /// Documents larger than this are truncated (first 80% + last 20%).
        /// </summary>
        [DataMember(Name = "documentContextMaxSegments")]
        public int DocumentContextMaxSegments { get; set; } = 500;

        /// <summary>
        /// Maximum number of source segments included in the get_prompt_context MCP
        /// tool (the document context an external AI reads when acting as your prompt
        /// engineer). 0 = the whole document — sensible for large-context models like
        /// Claude, and preferred for high-value projects. A positive value caps it.
        /// </summary>
        [DataMember(Name = "promptContextMaxSegments")]
        public int PromptContextMaxSegments { get; set; } = 0;

        /// <summary>
        /// Number of segments before and after the active segment to include as context
        /// in QuickLauncher prompts ({{SURROUNDING_SEGMENTS}} variable) and in the
        /// AI Assistant chat system prompt.
        /// Default: 5 (five segments on each side).
        /// </summary>
        /// <remarks>
        /// Uses a backing field so that <see cref="OnDeserializing"/> can pre-seed the
        /// default before DataContractSerializer fills in the value. Without this,
        /// DataContractSerializer bypasses constructors and property initializers, leaving
        /// the field at 0 when the key is absent from an older settings.json.
        /// </remarks>
        private int _quickLauncherSurroundingSegments = 5;

        [DataMember(Name = "quickLauncherSurroundingSegments")]
        public int QuickLauncherSurroundingSegments
        {
            get => _quickLauncherSurroundingSegments;
            set => _quickLauncherSurroundingSegments = value;
        }

        /// <summary>
        /// Pre-seeds defaults for properties added after the first version of
        /// AiSettings. <c>DataContractJsonSerializer</c> skips constructors and
        /// property initialisers during deserialization, so properties not
        /// present in older settings.json files would otherwise come back with
        /// the bool/int/string TYPE default rather than the initialiser value.
        /// This callback runs BEFORE deserialization, so any value present in
        /// the JSON still overrides what we set here.
        ///
        /// IMPORTANT: a [DataContract] type may have only ONE [OnDeserializing]
        /// method. Adding a second one throws InvalidDataContractException at
        /// the first deserialize attempt, which TermLensSettings.Load() then
        /// silently catches – returning fresh defaults and wiping every saved
        /// setting from the user's perspective. All new defaults must be added
        /// to this single method, never to a second callback.
        /// </summary>
        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            StructureContext = true;   // #109: on unless the file says otherwise
            _quickLauncherSurroundingSegments = 5;
            ActiveMemoryBankName = UserDataPath.DefaultMemoryBankName;
            SendTmMatchesInBatch = true;
            TmFuzzyMinScore = 70;      // #116: a 0 here would search for anything at all
            ProofreadCommentLabel = true;
            KeepRepetitionsConsistent = true;
        }

        /// <summary>
        /// QuickLauncher shortcut slot assignments.
        /// Maps slot number (1–10) to prompt file path (relative to prompts folder).
        /// Null/empty means auto-assign by menu order (legacy behaviour).
        /// </summary>
        [DataMember(Name = "quickLauncherSlots")]
        public Dictionary<string, string> QuickLauncherSlots { get; set; }
            = new Dictionary<string, string>();

        /// <summary>
        /// Folder relative paths whose prompts should appear as a flat section
        /// (with a bold header and separators) instead of an expandable submenu
        /// in the QuickLauncher context menu.
        /// </summary>
        [DataMember(Name = "quickLauncherFlatFolders")]
        public List<string> QuickLauncherFlatFolders { get; set; }
            = new List<string>();

        /// <summary>
        /// Whether to include term definitions, domains, and notes alongside
        /// matched terminology in the AI chat prompt.
        /// </summary>
        [DataMember(Name = "includeTermMetadata")]
        public bool IncludeTermMetadata { get; set; } = true;

        /// <summary>
        /// When enabled, SuperMemory knowledge base articles (client profiles,
        /// domain knowledge, style guides, terminology reasoning) are automatically
        /// loaded and included in the AI context for translations, Proofread and
        /// chat. Proofread has no switch of its own: it follows this one.
        ///
        /// Defaults to <c>false</c>. SuperMemory is a power-user feature that
        /// most translators should opt into deliberately: the simpler workflow
        /// (TermLens glossaries + AI context awareness) covers the majority of
        /// needs. Users who want the full self-organising knowledge base can
        /// enable this toggle in AI Settings once they have a populated bank.
        /// </summary>
        [DataMember(Name = "includeSuperMemoryContext")]
        public bool IncludeSuperMemoryContext { get; set; } = false;

        /// <summary>
        /// When enabled, SuperMemory knowledge base articles are included in the
        /// AutoPrompt meta-prompt so that generated translation prompts reflect
        /// established client conventions, terminology reasoning, and style guides.
        /// Only effective when <see cref="IncludeSuperMemoryContext"/> is also true.
        ///
        /// Defaults to <c>false</c> (same reasoning as
        /// <see cref="IncludeSuperMemoryContext"/> – opt-in only).
        /// </summary>
        [DataMember(Name = "includeSuperMemoryInAutoPrompt")]
        public bool IncludeSuperMemoryInAutoPrompt { get; set; } = false;

        /// <summary>
        /// Name of the memory bank that is currently active for AI context, Quick
        /// Add and the bank report. Matches a subfolder name
        /// under <c>&lt;Root&gt;/memory-banks/</c>. When empty or when the named bank
        /// no longer exists, the plugin falls back to
        /// <see cref="UserDataPath.DefaultMemoryBankName"/>. Mirrors the Python
        /// Assistant's <c>last_active_bank</c> field but is kept independent so a
        /// translator can have different banks active in Trados and Workbench.
        /// </summary>
        [DataMember(Name = "activeMemoryBankName")]
        public string ActiveMemoryBankName { get; set; } = UserDataPath.DefaultMemoryBankName;

        /// <summary>
        /// Incognito mode: when enabled, the AI anonymises all personal and project
        /// data in its responses – project names, file paths, TM names, user names,
        /// etc. are replaced with plausible placeholders. Useful for screen sharing,
        /// recording demos, and posting screenshots without exposing client data.
        /// </summary>
        [DataMember(Name = "demoMode")]
        public bool DemoMode { get; set; }

        /// <summary>
        /// When enabled, every AI API call is logged to the Reports tab with
        /// the full prompt, response, estimated token counts, and cost.
        /// </summary>
        [DataMember(Name = "logPromptsToReports")]
        public bool LogPromptsToReports { get; set; }

        /// <summary>
        /// When enabled (the default), every AI call's token usage and cost is
        /// appended to a persistent JSONL ledger under {Trados}/usage/. This stores
        /// metadata only — model, tokens, cost, project/file — and NEVER the prompt
        /// or response text. Independent of <see cref="LogPromptsToReports"/>.
        /// Stored as nullable so an absent value in older settings files is treated
        /// as enabled (see <see cref="IsUsageLogEnabled"/>).
        /// </summary>
        [DataMember(Name = "persistUsageLog")]
        public bool? PersistUsageLog { get; set; }

        /// <summary>Resolves <see cref="PersistUsageLog"/> with on-by-default semantics.</summary>
        public bool IsUsageLogEnabled => PersistUsageLog ?? true;

        /// <summary>
        /// Off by default. When the person ticks it (Settings > General > Team
        /// folder), their usage lines are also written to the team folder's
        /// usage-logs folder, where colleagues can read them
        /// (<see cref="Core.TeamUsageLog"/>). Each person decides for themselves.
        /// </summary>
        [DataMember(Name = "teamUsageLog")]
        public bool TeamUsageLog { get; set; }

        /// <summary>
        /// From when lines are shared, UTC: the first day of the month in which
        /// the box was ticked. Nothing older is ever copied to the team folder.
        /// </summary>
        [DataMember(Name = "teamUsageLogSince", EmitDefaultValue = false)]
        public string TeamUsageLogSince { get; set; }

        /// <summary>
        /// Optional soft monthly spend budget in USD (0 = no budget). When set,
        /// starting a batch translation after this month's logged spend has reached
        /// the budget shows a warn-and-continue prompt. Advisory only — never blocks.
        /// </summary>
        [DataMember(Name = "monthlyBudgetUsd")]
        public double MonthlyBudgetUsd { get; set; }

        /// <summary>
        /// The models chosen for Light tasks and for AutoPrompt, per provider. A
        /// provider and task with no entry uses that provider's Translation model
        /// ("same as Translation"), which is how every settings file from before
        /// 20.209 reads: nobody's requests change model until they choose one.
        /// Null in a settings file written before the property existed.
        /// </summary>
        [DataMember(Name = "taskModels", EmitDefaultValue = false)]
        public List<TaskModelEntry> TaskModels { get; set; } = new List<TaskModelEntry>();

        private static string TaskKey(AiTask task) =>
            task == AiTask.Light ? "light" : task == AiTask.PromptWriting ? "autoprompt" : "";

        /// <summary>
        /// Whether a provider can have its own model per task. Not a local server
        /// or a custom profile: each is one endpoint the user set up with one
        /// model, and there is no list of others to offer.
        /// </summary>
        public static bool HasTaskModels(string providerKey) =>
            !string.IsNullOrEmpty(providerKey)
            && providerKey != LlmModels.ProviderOllama
            && providerKey != LlmModels.ProviderCustomOpenAi;

        /// <summary>The model id stored for a provider and task, or "" for "same
        /// as Translation". As stored: see <see cref="GetModelFor"/> for the model
        /// a request actually uses.</summary>
        public string GetTaskModelChoice(string providerKey, AiTask task)
        {
            var key = TaskKey(task);
            if (key.Length == 0 || TaskModels == null) return "";
            foreach (var e in TaskModels)
                if (e != null && e.Task == key && string.Equals(e.Provider, providerKey, StringComparison.OrdinalIgnoreCase))
                    return e.Model ?? "";
            return "";
        }

        /// <summary>Stores the model for a provider and task; null or "" puts it
        /// back on "same as Translation".</summary>
        public void SetTaskModel(string providerKey, AiTask task, string modelId)
        {
            var key = TaskKey(task);
            if (key.Length == 0 || string.IsNullOrEmpty(providerKey)) return;
            if (TaskModels == null) TaskModels = new List<TaskModelEntry>();
            TaskModels.RemoveAll(e => e == null
                || (e.Task == key && string.Equals(e.Provider, providerKey, StringComparison.OrdinalIgnoreCase)));
            if (!string.IsNullOrWhiteSpace(modelId))
                TaskModels.Add(new TaskModelEntry { Provider = providerKey, Task = key, Model = modelId.Trim() });
        }

        /// <summary>True when the provider's lists - the built-in one or the one
        /// last fetched from the provider - hold this model id.</summary>
        public bool IsListedModel(string providerKey, string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return false;
            foreach (var m in LlmModels.GetModelsForProvider(providerKey) ?? new LlmModelInfo[0])
                if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)) return true;
            if (FetchedModels != null)
                foreach (var f in FetchedModels)
                    if (f != null && string.Equals(f.Provider, providerKey, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(f.Id, modelId, StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }

        /// <summary>
        /// True when a model saved for a task can still be used: it is listed, or it
        /// was superseded and only left the short list. A superseded model stays in
        /// the price list because it still answers (see LlmModels); one the provider
        /// shut down is moved on by <see cref="MoveOffRetiredModels"/> instead. Asking
        /// the lists alone dropped a chosen Opus 5.5 the day 5.6 took its place.
        /// </summary>
        public bool IsUsableModel(string providerKey, string modelId) =>
            IsListedModel(providerKey, modelId)
            || (!string.IsNullOrEmpty(modelId) && PricingTable.TryGet(modelId, out _));

        /// <summary>
        /// The model a request of this kind goes to, for the active provider: the
        /// one chosen for the task, or the Translation model when none was chosen,
        /// when the provider has no models per task, or when the chosen one can no
        /// longer be used (<see cref="IsUsableModel"/>). A provider retires models; a stale id
        /// must never fail a request, nor quietly become some other cheap model.
        /// Stateless: reads the settings, changes nothing.
        /// </summary>
        public string GetModelFor(AiTask task)
        {
            var main = GetSelectedModel();
            if (task == AiTask.Translation) return main;
            var provider = SelectedProvider ?? LlmModels.ProviderOpenAi;
            if (!HasTaskModels(provider)) return main;
            var chosen = GetTaskModelChoice(provider, task);
            return chosen.Length > 0 && IsUsableModel(provider, chosen) ? chosen : main;
        }

        /// <summary>
        /// These settings as a request of this kind should see them: the same
        /// object when the task uses the Translation model, otherwise a copy whose
        /// model for the active provider is the task's. For code that takes the
        /// whole settings object and reads the model from it (BatchTranslator).
        /// The copy is never saved.
        /// </summary>
        public AiSettings ForTask(AiTask task)
        {
            var model = GetModelFor(task);
            if (string.Equals(model, GetSelectedModel(), StringComparison.Ordinal)) return this;
            var ser = new DataContractJsonSerializer(typeof(AiSettings));
            AiSettings copy;
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, this);
                ms.Position = 0;
                copy = (AiSettings)ser.ReadObject(ms);
            }
            copy.SetProviderAndModel(SelectedProvider ?? LlmModels.ProviderOpenAi, model);
            return copy;
        }

        /// <summary>
        /// Moves every saved model the provider has shut down (or is about to) to
        /// its replacement - the main model of each provider and every per-task
        /// choice - so the settings show, and requests send, a model that answers.
        /// LlmClient does the same for each request, so this is what the user
        /// sees rather than what keeps a request alive. Ollama and custom
        /// endpoints are left alone (see LlmModels.CurrentModelId). Returns
        /// whether anything changed.
        /// </summary>
        public bool MoveOffRetiredModels()
        {
            var changed = false;
            string Move(string provider, string id)
            {
                var current = LlmModels.CurrentModelId(provider, id);
                if (string.Equals(current, id, StringComparison.Ordinal)) return id;
                changed = true;
                var key = id.Trim();
                if (ModelMoveNotices.ContainsKey(key))
                {
                    if (PendingModelNotices == null) PendingModelNotices = new List<string>();
                    // One notice per retired id, however many places held it.
                    if (!PendingModelNotices.Exists(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase)))
                        PendingModelNotices.Add(key);
                }
                return current;
            }
            OpenAiModel = Move(LlmModels.ProviderOpenAi, OpenAiModel);
            ClaudeModel = Move(LlmModels.ProviderClaude, ClaudeModel);
            GeminiModel = Move(LlmModels.ProviderGemini, GeminiModel);
            GrokModel = Move(LlmModels.ProviderGrok, GrokModel);
            MistralModel = Move(LlmModels.ProviderMistral, MistralModel);
            DeepSeekModel = Move(LlmModels.ProviderDeepSeek, DeepSeekModel);
            OpenRouterModel = Move(LlmModels.ProviderOpenRouter, OpenRouterModel);
            if (TaskModels != null)
                foreach (var e in TaskModels)
                    if (e != null) e.Model = Move(e.Provider, e.Model);
            // A list fetched before the provider withdrew a model would offer it
            // again (SuperBench, Show all models); drop it, as the provider has -
            // a retired one and a withdrawn one alike.
            if (FetchedModels != null
                && FetchedModels.RemoveAll(f => f != null
                    && (!string.Equals(LlmModels.CurrentModelId(f.Provider, f.Id), f.Id, StringComparison.Ordinal)
                        || LlmModels.WithdrawnModelNotice(f.Provider, f.Id) != null)) > 0)
                changed = true;
            return changed;
        }

        /// <summary>
        /// The pending notices as (retired id, text), oldest first. An id with
        /// no text any more is skipped (and stays until marked). Stateless.
        /// </summary>
        public List<KeyValuePair<string, string>> PendingModelNoticeTexts()
        {
            var list = new List<KeyValuePair<string, string>>();
            if (PendingModelNotices == null) return list;
            foreach (var id in PendingModelNotices)
                if (id != null && ModelMoveNotices.TryGetValue(id, out var text))
                    list.Add(new KeyValuePair<string, string>(id, text));
            return list;
        }

        /// <summary>
        /// Removes notices that have been shown, so they never appear again.
        /// Only the ids given: one that could not be shown stays for next time.
        /// Returns whether anything was removed (for SettingsService.UpdateIf).
        /// </summary>
        public bool MarkModelNoticesShown(IEnumerable<string> shownIds)
        {
            if (PendingModelNotices == null || shownIds == null) return false;
            var removed = false;
            foreach (var id in shownIds)
                if (id != null && PendingModelNotices.RemoveAll(n => string.Equals(n, id, StringComparison.OrdinalIgnoreCase)) > 0)
                    removed = true;
            if (PendingModelNotices.Count == 0) PendingModelNotices = null;
            return removed;
        }

        /// <summary>
        /// Sets the model for the given provider and makes it the active provider.
        /// </summary>
        public void SetProviderAndModel(string providerKey, string modelId)
        {
            SelectedProvider = providerKey;
            switch (providerKey)
            {
                case "openai": OpenAiModel = modelId; break;
                case "claude": ClaudeModel = modelId; break;
                case "gemini": GeminiModel = modelId; break;
                case "grok": GrokModel = modelId; break;
                case "mistral": MistralModel = modelId; break;
                case "deepseek": DeepSeekModel = modelId; break;
                case "openrouter": OpenRouterModel = modelId; break;
                case "ollama": OllamaModel = modelId; break;
                case "custom_openai": SelectedCustomProfileName = modelId; break;
            }
        }

        /// <summary>
        /// Returns the selected model ID for the currently active provider.
        /// </summary>
        public string GetSelectedModel()
        {
            switch (SelectedProvider)
            {
                case "openai": return OpenAiModel;
                case "claude": return ClaudeModel;
                case "gemini": return GeminiModel;
                case "grok": return GrokModel;
                case "mistral": return MistralModel;
                case "deepseek": return DeepSeekModel;
                case "openrouter": return OpenRouterModel;
                case "ollama": return OllamaModel;
                case "custom_openai":
                    var profile = GetActiveCustomProfile();
                    return profile?.Model ?? "custom-model";
                default: return OpenAiModel;
            }
        }

        /// <summary>
        /// Returns the active custom OpenAI profile, or null if none selected.
        /// </summary>
        public CustomOpenAiProfile GetActiveCustomProfile()
        {
            if (CustomOpenAiProfiles == null || CustomOpenAiProfiles.Count == 0)
                return null;

            foreach (var p in CustomOpenAiProfiles)
            {
                if (p.Name == SelectedCustomProfileName)
                    return p;
            }

            return CustomOpenAiProfiles[0];
        }
    }

    // AiApiKeys moved to Supervertaler.Core (core/src/AiApiKeys.cs) — LlmClient
    // needs it and so does the memoQ plugin. Available here through the global
    // using in GlobalUsings.cs.

    [DataContract]
    public class FetchedModelEntry
    {
        [DataMember] public string Provider { get; set; } = "";
        [DataMember] public string Id { get; set; } = "";
        [DataMember(EmitDefaultValue = false)] public string DisplayName { get; set; }
        /// <summary>yyyy-MM-dd of the fetch.</summary>
        [DataMember(EmitDefaultValue = false)] public string FetchedAt { get; set; }
    }

    [DataContract]
    public class CustomOpenAiProfile
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = "";

        [DataMember(Name = "endpoint")]
        public string Endpoint { get; set; } = "";

        [DataMember(Name = "model")]
        public string Model { get; set; } = "";

        [DataMember(Name = "apiKey")]
        public string ApiKey { get; set; } = "";
    }
}
