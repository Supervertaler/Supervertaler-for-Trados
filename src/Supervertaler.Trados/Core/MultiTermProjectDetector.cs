using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sdl.ProjectAutomation.Core;
using Sdl.ProjectAutomation.FileBased;
using Sdl.TranslationStudioAutomation.IntegrationApi;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Detects file-based termbases attached to the active Trados project
    /// and resolves language index mappings. Handles both legacy MultiTerm
    /// .sdltb files (Trados Studio 2024) and the new SQLite-based .ttb files
    /// (Trados Studio 2026). Downstream code dispatches on the file extension
    /// to choose between MultiTermReader (OleDb) and TtbReader (SQLite).
    /// </summary>
    public static class MultiTermProjectDetector
    {
        /// <summary>
        /// Termbase file extensions recognised by Trados Studio:
        ///   .sdltb — legacy MultiTerm format (JET 4.0 / ACE OleDb, Trados Studio 2024 and earlier)
        ///   .ttb   — new file-based termbase (SQLite 3 + FTS5, Trados Studio 2026)
        /// </summary>
        private static readonly string[] SupportedTermbaseExtensions = { ".sdltb", ".ttb" };

        /// <summary>
        /// Enumerates file-based termbases from the active project's termbase
        /// configuration and resolves source/target language index names.
        /// Returns empty list if no project is open or no termbases are configured.
        ///
        /// <para>Runs every 2 s from TermLens's config poll, so each call reports
        /// its outcome in exactly ONE <see cref="DiagnosticLog.LogIfChanged"/> line,
        /// written only when it differs from the last. Two lines per call would
        /// alternate in LogIfChanged's one-message-per-category memory and both be
        /// written every tick. #99 made the "no termbases" outcome edge-triggered;
        /// the "returning N termbase(s)" and "could not map" outcomes still wrote
        /// every tick, and were 38% of an 8 MB log (2026-10-16).</para>
        /// </summary>
        public static List<MultiTermTermbaseConfig> DetectTermbases(
            IStudioDocument activeDocument)
            => DetectTermbases(activeDocument, null);

        /// <summary>
        /// As <see cref="DetectTermbases(IStudioDocument)"/>, and also adds to
        /// <paramref name="notRead"/> (when given) every attached termbase that cannot be
        /// read for the open document, with <see cref="MultiTermTermbaseConfig.NotReadReason"/>
        /// saying why, so the settings grid and list_resources can show it instead of
        /// leaving it out.
        ///
        /// <para>Index names come from Studio's project-wide language mapping first. Where
        /// that maps no index to the document's source or target language, each termbase is
        /// asked for an index of its own in that language. Before this, one unmapped
        /// language dropped EVERY termbase: a project whose default termbase was EN-IT had
        /// Dutch unmapped, and its EN-NL termbase, which has Dutch, was never read either,
        /// with no row in the settings to say so (2026-12-09).</para>
        /// </summary>
        public static List<MultiTermTermbaseConfig> DetectTermbases(
            IStudioDocument activeDocument, List<MultiTermTermbaseConfig> notRead)
        {
            var result = new List<MultiTermTermbaseConfig>();
            var skipped = new List<MultiTermTermbaseConfig>();
            string configured = null;
            Exception threw = null;
            if (activeDocument == null)
            {
                DiagnosticLog.LogIfChanged("MultiTerm", "DetectTermbases: activeDocument is null → 0 termbases.");
                return result;
            }

            try
            {
                var project = activeDocument.Project as FileBasedProject;
                if (project == null)
                {
                    DiagnosticLog.LogIfChanged("MultiTerm", "DetectTermbases: active document's Project is not a FileBasedProject → 0 termbases.");
                    return result;
                }

                var tbConfig = project.GetTermbaseConfiguration();
                if (tbConfig?.Termbases == null || tbConfig.Termbases.Count == 0)
                {
                    // Edge-triggered (#99): this ran every 2 s from the config poll and
                    // was the same line each time for any project without MultiTerm.
                    DiagnosticLog.LogIfChanged("MultiTerm", "DetectTermbases: project termbase configuration has no termbases → 0 termbases.");
                    return result;
                }
                configured = $"{tbConfig.Termbases.Count} termbase(s) in the project configuration, {tbConfig.LanguageIndexes?.Count ?? 0} language index(es)";

                // Build language index mapping: project language code → termbase index name
                // e.g. "en-US" → "English", "nl-NL" → "Dutch"
                var langIndexMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (tbConfig.LanguageIndexes != null)
                {
                    foreach (var idx in tbConfig.LanguageIndexes)
                    {
                        var cultureName = idx.ProjectLanguage?.CultureInfo?.Name;
                        var tbIndex = idx.TermbaseIndex;
                        if (cultureName != null && !string.IsNullOrEmpty(tbIndex))
                            langIndexMap[cultureName] = tbIndex;
                    }
                }

                // Determine source and target language from the active document
                string sourceLocale = null;
                string targetLocale = null;

                try
                {
                    var activeFile = activeDocument.ActiveFile;
                    sourceLocale = activeFile?.SourceFile?.Language?.CultureInfo?.Name;
                    targetLocale = activeFile?.Language?.CultureInfo?.Name;
                }
                catch { }

                if (string.IsNullOrEmpty(sourceLocale) || string.IsNullOrEmpty(targetLocale))
                {
                    DiagnosticLog.LogIfChanged("MultiTerm", $"DetectTermbases: {configured}; could not read active-file locales (source='{sourceLocale}', target='{targetLocale}') → 0 termbases.");
                    return result;
                }

                // Resolve source and target index names from the mapping
                string sourceIndexName = null;
                string targetIndexName = null;

                langIndexMap.TryGetValue(sourceLocale, out sourceIndexName);
                langIndexMap.TryGetValue(targetLocale, out targetIndexName);

                // If exact match failed, try 2-letter language code prefix
                if (sourceIndexName == null)
                    sourceIndexName = FindIndexByPrefix(langIndexMap, sourceLocale);
                if (targetIndexName == null)
                    targetIndexName = FindIndexByPrefix(langIndexMap, targetLocale);

                // A language the project mapping leaves out is looked up in each
                // termbase itself, below. Recorded for the one log line.
                if (string.IsNullOrEmpty(sourceIndexName) || string.IsNullOrEmpty(targetIndexName))
                {
                    configured += $"; project mapping has no index for " +
                        (string.IsNullOrEmpty(sourceIndexName) ? $"source '{sourceLocale}'" : "") +
                        (string.IsNullOrEmpty(sourceIndexName) && string.IsNullOrEmpty(targetIndexName) ? " or " : "") +
                        (string.IsNullOrEmpty(targetIndexName) ? $"target '{targetLocale}'" : "") +
                        $" (mapped: [{string.Join(", ", langIndexMap.Keys)}] → [{string.Join(", ", langIndexMap.Values)}]), " +
                        "so each termbase's own indexes were asked";
                }

                // Enumerate each termbase in the project configuration
                foreach (var tb in tbConfig.Termbases)
                {
                    try
                    {
                        // Try to capture SettingsXml via reflection (property name varies)
                        string settingsXml = null;
                        try
                        {
                            var tbType = tb.GetType();
                            var flags = System.Reflection.BindingFlags.Instance |
                                        System.Reflection.BindingFlags.Public |
                                        System.Reflection.BindingFlags.NonPublic;

                            foreach (var prop in tbType.GetProperties(flags))
                            {
                                if ((prop.Name == "SettingsXml" || prop.Name == "SettingsXML") &&
                                    prop.PropertyType == typeof(string))
                                {
                                    settingsXml = prop.GetValue(tb) as string;
                                    break;
                                }
                            }
                        }
                        catch { }

                        // NB: we DO NOT skip termbases that the user has unchecked
                        // in Trados Project Settings → Termbases. Many users want to
                        // keep a termbase reference in the project but suppress
                        // Trados's own native term-recognition (the red overlines
                        // and Term Recognition pane), while still having the
                        // termbase contribute to TermLens chips and AI prompts.
                        // The plugin's own disable/enable lives in Supervertaler's
                        // Termbases settings (`DisabledMultiTermIds`).

                        var localTb = tb as LocalTermbase;
                        if (localTb == null) continue;

                        var filePath = localTb.FilePath;
                        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                            continue;

                        if (!SupportedTermbaseExtensions.Any(ext =>
                            filePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        var name = !string.IsNullOrEmpty(localTb.Name)
                            ? localTb.Name
                            : Path.GetFileNameWithoutExtension(filePath);

                        // Generate a stable negative synthetic ID from the file path.
                        // MUST be deterministic across processes: each MultiTerm
                        // termbase's "AI" and enabled/disabled state is persisted by
                        // SyntheticId, so an ID that changes between Trados restarts
                        // silently resets those ticks (issue #36). The old
                        // String.GetHashCode() is randomised per process on .NET Core,
                        // so it never persisted. Derive the ID purely from the path
                        // (not the enumeration order either, so reordering termbases
                        // in Trados doesn't lose the ticks).
                        long syntheticId = MakeStableSyntheticId(filePath);

                        // The project mapping wins; a language it leaves out comes
                        // from this termbase's own indexes.
                        string srcIndex = sourceIndexName;
                        string tgtIndex = targetIndexName;
                        if (string.IsNullOrEmpty(srcIndex) || string.IsNullOrEmpty(tgtIndex))
                        {
                            var own = GetOwnIndexes(filePath);
                            if (string.IsNullOrEmpty(srcIndex)) srcIndex = FindOwnIndex(own, sourceLocale);
                            if (string.IsNullOrEmpty(tgtIndex)) tgtIndex = FindOwnIndex(own, targetLocale);
                        }

                        var config = new MultiTermTermbaseConfig
                        {
                            FilePath = filePath,
                            TermbaseName = name,
                            SourceIndexName = srcIndex,
                            TargetIndexName = tgtIndex,
                            SyntheticId = syntheticId,
                            TradosEnabled = tb.Enabled,
                            SettingsXml = settingsXml
                        };

                        if (string.IsNullOrEmpty(srcIndex) || string.IsNullOrEmpty(tgtIndex))
                        {
                            config.NotReadReason = NotReadReasonFor(
                                string.IsNullOrEmpty(srcIndex) ? sourceLocale : null,
                                string.IsNullOrEmpty(tgtIndex) ? targetLocale : null);
                            skipped.Add(config);
                            continue;
                        }

                        result.Add(config);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                threw = ex;
            }

            DiagnosticLog.LogIfChanged("MultiTerm",
                "DetectTermbases: "
                + (threw != null ? "threw " + threw + "; " : "")
                + (configured != null ? configured + "; " : "")
                + $"returning {result.Count} usable .sdltb/.ttb termbase(s)"
                + (result.Count > 0 ? " — " + string.Join(", ", result.ConvertAll(c => c.TermbaseName)) : ".")
                + (skipped.Count > 0 ? $" Not read: {string.Join(", ", skipped.ConvertAll(c => c.TermbaseName + " (" + c.NotReadReason + ")"))}." : ""));
            notRead?.AddRange(skipped);
            return result;
        }

        /// <summary>What the user is told about a termbase with no index for a language
        /// of the open document. Null locale = that side was found.</summary>
        internal static string NotReadReasonFor(string missingSourceLocale, string missingTargetLocale)
        {
            var missing = new List<string>();
            if (!string.IsNullOrEmpty(missingSourceLocale)) missing.Add(LanguageDisplayName(missingSourceLocale));
            if (!string.IsNullOrEmpty(missingTargetLocale)) missing.Add(LanguageDisplayName(missingTargetLocale));
            return $"Not read for this document: it has no {string.Join(" or ", missing)} index";
        }

        /// <summary>"Dutch" for "nl-NL": a termbase index is per language, not per country.</summary>
        private static string LanguageDisplayName(string locale)
        {
            try { return new System.Globalization.CultureInfo(locale.Split('-')[0]).EnglishName; }
            catch { return locale; }
        }

        // ── Each termbase's own language indexes ────────────────────────────
        //
        // Read only when the project mapping leaves a language out, and cached by
        // file path + last write time: detection runs every 2 s from TermLens's
        // config poll, and opening an .sdltb through OleDb each time would be far
        // too slow. Bounded by the number of termbase files a user attaches. A file
        // that cannot be opened is cached as having no indexes until it changes.
        private static readonly object _ownIndexLock = new object();
        private static readonly Dictionary<string, (DateTime Stamp, List<(string Name, string Locale)> Indexes)> _ownIndexes =
            new Dictionary<string, (DateTime, List<(string, string)>)>(StringComparer.OrdinalIgnoreCase);

        private static List<(string Name, string Locale)> GetOwnIndexes(string filePath)
        {
            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(filePath); }
            catch { return new List<(string, string)>(); }

            lock (_ownIndexLock)
            {
                if (_ownIndexes.TryGetValue(filePath, out var cached) && cached.Stamp == stamp)
                    return cached.Indexes;
            }

            // Opened outside the lock: a slow OleDb open must not hold up another thread
            // asking about a different file. Two threads may both read the same file once;
            // the result is the same, so the later write is harmless.
            var indexes = new List<(string Name, string Locale)>();
            try
            {
                using (var reader = TermbaseReaderFactory.Create(filePath))
                {
                    if (reader.Open())
                    {
                        if (reader is MultiTermReader mt) indexes = mt.GetLanguageIndexes();
                        else if (reader is TtbReader ttb) indexes = ttb.GetLanguageIndexes();
                    }
                    else
                        DiagnosticLog.Log("MultiTerm", $"GetOwnIndexes: '{Path.GetFileName(filePath)}' could not be opened: {reader.LastError}");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log("MultiTerm", $"GetOwnIndexes: '{Path.GetFileName(filePath)}' threw: {ex.Message}");
            }

            lock (_ownIndexLock) _ownIndexes[filePath] = (stamp, indexes);
            return indexes;
        }

        /// <summary>
        /// The index in <paramref name="indexes"/> for <paramref name="locale"/> (a culture
        /// name such as "nl-NL"), or null. Tries, in order: the same locale ("NL-NL"); the
        /// bare language ("NL"); any index of that language ("NL-BE"); an index named after
        /// the language ("Dutch"). Termbase locales are stored in any case ("EN", "EN-GB").
        /// </summary>
        internal static string FindOwnIndex(IList<(string Name, string Locale)> indexes, string locale)
        {
            if (indexes == null || indexes.Count == 0 || string.IsNullOrEmpty(locale)) return null;
            string lang = locale.Split('-')[0];

            foreach (var ix in indexes)
                if (string.Equals(ix.Locale, locale, StringComparison.OrdinalIgnoreCase)) return ix.Name;
            foreach (var ix in indexes)
                if (string.Equals(ix.Locale, lang, StringComparison.OrdinalIgnoreCase)) return ix.Name;
            foreach (var ix in indexes)
                if ((ix.Locale ?? "").Split('-')[0].Equals(lang, StringComparison.OrdinalIgnoreCase)) return ix.Name;

            string languageName = null;
            try { languageName = new System.Globalization.CultureInfo(lang).EnglishName; } catch { }
            if (!string.IsNullOrEmpty(languageName))
                foreach (var ix in indexes)
                    if (string.Equals(ix.Name, languageName, StringComparison.OrdinalIgnoreCase)) return ix.Name;
            return null;
        }

        /// <summary>
        /// Derives a stable, process-independent negative synthetic ID from a
        /// termbase file path. Uses FNV-1a (64-bit) over the lower-cased path so
        /// the same .sdltb/.ttb always maps to the same ID across Trados restarts
        /// — unlike String.GetHashCode(), which is randomised per process on
        /// .NET Core/.NET 5+. Always negative so it never collides with the
        /// positive IDs of Supervertaler's own .db termbases (issue #36).
        /// </summary>
        public static long MakeStableSyntheticId(string filePath)
        {
            string key = (filePath ?? string.Empty).ToLowerInvariant();

            const ulong fnvOffset = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;
            ulong hash = fnvOffset;
            foreach (char c in key)
            {
                hash ^= c;
                hash *= fnvPrime;
            }

            // Clear the sign bit → a non-negative long, then negate. Guard the
            // (practically impossible) zero case so the ID is never 0.
            long magnitude = (long)(hash & 0x7FFFFFFFFFFFFFFFUL);
            if (magnitude == 0) magnitude = 1;
            return -magnitude;
        }

        /// <summary>
        /// Tries to find a matching index name by the 2-letter language code prefix.
        /// e.g. "nl-BE" matches the entry for "nl-NL" → "Dutch".
        /// </summary>
        private static string FindIndexByPrefix(Dictionary<string, string> map, string locale)
        {
            if (string.IsNullOrEmpty(locale) || locale.Length < 2) return null;
            var prefix = locale.Substring(0, 2).ToLowerInvariant();

            foreach (var kvp in map)
            {
                if (kvp.Key.Length >= 2 &&
                    kvp.Key.Substring(0, 2).Equals(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return kvp.Value;
                }
            }
            return null;
        }
    }
}
