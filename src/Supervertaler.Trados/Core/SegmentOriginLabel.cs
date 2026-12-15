using System;
using System.Text.RegularExpressions;
using Sdl.Core.Globalization;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.FileTypeSupport.Framework.NativeApi;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Where a segment's current translation came from, as Trados Studio records
    /// it in the segment's translation origin, in a few words for the AI:
    /// "85% fuzzy match", "100% context match (CM)", "machine translation",
    /// "edited in Trados (was: 92% fuzzy match)". Revise and Proofread send it
    /// on an "Origin:" line under each segment's header.
    ///
    /// <para>Why (Dec 2026, from 214): a paying agency user wrote Revise prompts
    /// for fuzzy-match adaptation and for a review of the 100% and context
    /// matches, and the AI could not tell those segments from the rest. Studio
    /// keeps the answer per segment; nothing sent it.</para>
    ///
    /// <para>On its own line, never in the [SEGMENT NNNN] header: Revise's
    /// output contract asks for each header exactly as it was given, and a
    /// header the model copied with a label in it would not be read back. The
    /// words never start a line the reply parsers read (a verdict, Change:,
    /// Revised:, Issue:, Corrected:).</para>
    /// </summary>
    internal static class SegmentOriginLabel
    {
        /// <summary>What one translation origin says, read off Studio's
        /// <see cref="ITranslationOrigin"/> (or set by a test).</summary>
        internal sealed class Facts
        {
            public string Type;
            public int Percent;
            /// <summary>A context match: TextContextMatchLevel SourceAndTarget,
            /// a structure context match or a segment-ID context match.</summary>
            public bool ContextMatch;
            /// <summary>The origin before the translator's edit
            /// (sdl:prev-origin), or null.</summary>
            public Facts Before;
        }

        /// <summary>The label for <paramref name="pair"/>, or null when Studio
        /// records no origin (a segment never translated, a file type that keeps
        /// none) or it cannot be read. Never throws. UI thread.</summary>
        internal static string Of(ISegmentPair pair)
        {
            try { return Describe(Read(pair?.Properties?.TranslationOrigin, 0)); }
            catch { return null; }
        }

        private static Facts Read(ITranslationOrigin origin, int depth)
        {
            if (origin == null) return null;
            return new Facts
            {
                Type = origin.OriginType,
                Percent = origin.MatchPercent,
                ContextMatch = origin.TextContextMatchLevel == TextContextMatchLevel.SourceAndTarget
                    || origin.IsStructureContextMatch || origin.IsSIDContextMatch,
                // Studio never nests a prev-origin in a prev-origin; one level is read.
                Before = depth == 0 ? Read(origin.OriginBeforeAdaptation, 1) : null
            };
        }

        /// <summary>The label for <paramref name="f"/>, or null when it says
        /// nothing worth sending.</summary>
        internal static string Describe(Facts f)
        {
            if (f == null) return null;
            var type = (f.Type ?? "").Trim().ToLowerInvariant();
            switch (type)
            {
                case "":
                case "not-translated":
                    return null;
                case "interactive":
                    var before = Describe(f.Before);
                    // Supervertaler's own writes are labelled interactive too
                    // (SegmentOrigin.MarkEdited), so "by the translator" would
                    // not always be true.
                    return before == null || before.StartsWith("edited", StringComparison.Ordinal)
                        ? "translated or edited in Trados"
                        : "edited in Trados (was: " + before + ")";
                case "tm":
                    return Match(f, "");
                case "auto-propagated":
                    return Match(f, "auto-propagated ");
                case "document-match":
                    return "perfect match (PM)";
                case "mt":
                case "nmt":
                case "adaptive-mt":
                    return "machine translation";
                case "source":
                    return "copied from the source";
                default:
                    // "auto-aligned", "unknown", a provider's own: said as Studio has it.
                    return "recorded as \"" + Clean(f.Type) + "\"";
            }
        }

        private static string Match(Facts f, string prefix)
        {
            if (f.ContextMatch) return prefix + "100% context match (CM)";
            if (f.Percent >= 100) return prefix + "100% match";
            if (f.Percent > 0) return prefix + f.Percent + "% fuzzy match";
            return prefix + "translation memory match";
        }

        /// <summary>
        /// True when <paramref name="line"/> is an Origin line as a request
        /// carries it - "Origin: " and one of the labels <see cref="Describe"/>
        /// writes, in a model's bold or not. The reply parsers skip such a line
        /// when a model copies it into its answer, so it can never become a line
        /// of a Revised or Corrected translation. Matched on the labels
        /// themselves, not on "Origin:" alone: a translation's own line may
        /// start with that word.
        /// </summary>
        internal static bool IsLabelLine(string line) =>
            !string.IsNullOrEmpty(line) && LabelLine.IsMatch(line);

        private static readonly Regex LabelLine = new Regex(
            @"^\s*\**\s*Origin\s*\**\s*:\s*\**\s*(?:"
            + @"(?:auto-propagated\s+)?(?:100% context match \(CM\)|100% match|\d{1,2}% fuzzy match|translation memory match)"
            + @"|perfect match \(PM\)|machine translation|copied from the source|translated or edited in Trados"
            + @"|edited in Trados \(was: [^\r\n]{1,60}\)|recorded as ""[^""\r\n]{0,40}"""
            + @")\s*\**\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // An origin type is Studio's or a provider's identifier; keep it to one short line.
        private static string Clean(string s)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'').Trim();
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }
    }
}
