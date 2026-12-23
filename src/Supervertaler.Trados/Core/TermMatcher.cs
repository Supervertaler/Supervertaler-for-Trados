using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Supervertaler.Trados.Models;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Tokenizes source segment text and matches terms against a termbase index.
    /// Port of Supervertaler's tokenize_with_multiword_terms() and term matching logic.
    /// </summary>
    public class TermMatcher
    {
        // Trimmed from both ends of a token before it is looked up in the index.
        //
        // '*' and '_' are here for markdown emphasis written INSIDE a segment, which
        // happens when a client authors in Markdown and the text reaches Studio as
        // literal characters rather than as tags. WordPattern deliberately admits '*'
        // into a token, so "**doelstelling**" tokenises whole; with no '*' here it
        // could never be stripped back to "doelstelling" and a perfectly good term
        // silently failed to highlight. Multi-word terms were unaffected and so hid
        // the problem: they are found by substring search (FindMultiWordMatches), which
        // does not care what surrounds them \u2014 so "**duidelijk en concreet**" matched
        // while "**doelstelling**" did not, in the same document.
        //
        // Only the ends are trimmed, so a term with an interior underscore or asterisk
        // is untouched. AI prompts were never affected: PromptGenerator matches on \b
        // word boundaries, and '*' is a non-word character.
        private static readonly char[] PunctChars = ".!?,;:\"'\u201C\u201D\u201E\u00AB\u00BB\u2018\u2019\u201A\u2039\u203A()[]*_".ToCharArray();

        /// <summary>
        /// What a formula may trail that a stored term need not repeat: a charge
        /// and a radical dot, in their NORMALISED forms (NormalizeScriptChars has
        /// already folded \u207A \u208A to +, \u207B \u208B to -, and \u2219 \u22C5 \u2022 to \u00B7). Trimmed only from
        /// the end of a token, and only after an exact lookup has failed.
        /// </summary>
        private static readonly char[] FormulaSuffixChars = { '+', '-', '\u00B7' };

        // Pattern for splitting words: captures words, decimals, percentages, units.
        // Includes subscript digits (₀-₉, U+2080-U+2089) and superscript digits
        // (⁰¹²³⁴⁵⁶⁷⁸⁹) so that chemical/scientific tokens like H₂O or CO₂ are
        // captured as a single word rather than split at the subscript character.
        //
        // The punctuation is listed one character at a time ON PURPOSE. This
        // used to read "%-/", which looks like three literals but is a RANGE
        // (U+0025 to U+002F) and so also matched ( ) * + & - which meant
        // "verkoper(s)" tokenised as ONE word and could never match the term
        // "verkoper" in the termbase. The "(s)" plural convention is everywhere
        // in Dutch and English legal text, so every such term silently lost its
        // highlight. Keep '-' escaped and last so it cannot start a range again.
        private static readonly Regex WordPattern = new Regex(
            @"(?<!\w)[\w.,%&'*+/\u2080-\u2089\u2070\u00B9\u00B2\u00B3\u2074-\u2079\u207A\u207B\u208A\u208B\u00B7\u2219\u22C5\u2022\-]+(?!\w)",
            RegexOptions.Compiled);

        // The complement of WordPattern's character class (plus whitespace).
        // Characters outside the class \u2013 brackets, quotes, semicolons \u2013 never
        // appear in a rendered token, so an editor selection containing one
        // could never be found in the panel's text. Selection tracking filters
        // the selection through this before matching; keep it in sync with
        // WordPattern above.
        private static readonly Regex NonRenderableChars = new Regex(
            @"[^\w.,%&'*+/\u2080-\u2089\u2070\u00B9\u00B2\u00B3\u2074-\u2079\u207A\u207B\u208A\u208B\u00B7\u2219\u22C5\u2022\-]+",
            RegexOptions.Compiled);

        /// <summary>Reduces text to the characters that can appear in a
        /// rendered panel token \u2013 drops whitespace, brackets, quotes and any
        /// other punctuation the tokenizer never emits. The result is directly
        /// comparable against a concatenation of rendered token texts.</summary>
        public static string SquashToRenderable(string text)
            => string.IsNullOrEmpty(text) ? "" : NonRenderableChars.Replace(text, "");

        // Tags from various CAT tools to strip before display
        private static readonly Regex TagPattern = new Regex(
            @"</?(?:b|i|u|bi|sub|sup|li-[ob]|\d+)/?>|[\[{]\d+[}\]]|\{\d{5}\}|\[[^\[\]]*\}|\{[^\{\}]*\]",
            RegexOptions.Compiled);

        private Dictionary<string, List<TermEntry>> _termIndex;

        // Counts changes to the Supervertaler entries (not MultiTerm ones), so a
        // reload read in the background can tell whether an add or edit landed
        // while it was reading - see ReplaceSupervertalerEntries.
        private int _version;

        /// <summary>
        /// Goes up whenever a Supervertaler entry is loaded, added, edited or
        /// removed. MultiTerm merges leave it alone.
        /// </summary>
        public int Version => System.Threading.Volatile.Read(ref _version);

        private void Changed()
        {
            System.Threading.Interlocked.Increment(ref _version);
            _multiWordTermsCache = null;
        }

        // Cached multi-word term list (keys containing spaces, sorted longest first).
        // Invalidated when the index changes to avoid rebuilding on every segment.
        private List<string> _multiWordTermsCache;

        /// <summary>
        /// Suffix-tolerant matching for languages where grammatical particles
        /// attach directly to a noun with no intervening space (Korean,
        /// Japanese). When true, a single CJK token matches the longest term
        /// that is a PREFIX of it (값 ↦ 값으로), and a multi-word term matches
        /// when its final CJK token is a prefix of the segment token
        /// (제2 전압 값 ↦ 제2 전압 값으로). Off by default; set per source
        /// language / user setting. Only CJK-script tokens are prefix-matched,
        /// so Latin words in the same document are never affected.
        /// </summary>
        public bool SuffixTolerant { get; set; } = false;

        private static bool IsCjkChar(char ch)
        {
            return (ch >= '가' && ch <= '힣')   // Hangul syllables
                || (ch >= '぀' && ch <= 'ヿ')   // Hiragana + Katakana
                || (ch >= '㐀' && ch <= '䶿')   // CJK Unified Ideographs Ext A
                || (ch >= '一' && ch <= '鿿');  // CJK Unified Ideographs
        }

        private static bool ContainsCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var ch in s)
                if (IsCjkChar(ch)) return true;
            return false;
        }

        /// <summary>
        /// Suffix-tolerant single-token lookup: returns the longest term that is
        /// a PREFIX of <paramref name="token"/> (the remainder being an attached
        /// particle, e.g. 값 inside 값으로). Longest prefix wins so the most
        /// specific term is chosen. Cheap — at most token-length index probes.
        /// </summary>
        private (List<TermEntry> entries, HashSet<long> abbrMatchIds) LookupTermPrefix(string token)
        {
            var empty = (new List<TermEntry>(), new HashSet<long>());
            if (_termIndex == null || string.IsNullOrWhiteSpace(token))
                return empty;
            var normalised = NormalizeScriptChars(token.Trim());
            for (int len = normalised.Length - 1; len >= 1; len--)
            {
                if (_termIndex.ContainsKey(normalised.Substring(0, len)))
                    return LookupTerm(normalised.Substring(0, len));
            }
            return empty;
        }

        /// <summary>
        /// Loads the term index for fast in-memory matching.
        /// Call this once when a termbase is loaded or changed.
        /// </summary>
        public void LoadIndex(Dictionary<string, List<TermEntry>> termIndex)
        {
            _termIndex = termIndex ?? new Dictionary<string, List<TermEntry>>(StringComparer.OrdinalIgnoreCase);
            AddBracketAliases(_termIndex);
            Changed();
        }

        // A bracket group attached to a word: the "(s)" of "verkoper(s)", the
        // "(re)" of "(re)certification".
        private static readonly Regex AttachedBracketGroup = new Regex(
            @"(?<=\w)\([^()]*\)|\([^()]*\)(?=\w)", RegexOptions.Compiled);

        /// <summary>
        /// Indexes a bracket-stripped alias for every term carrying an attached
        /// bracket group, so "kandidaat-koper(s)" is also findable as
        /// "kandidaat-koper". The original key stays, so both spellings resolve.
        ///
        /// The tokenizer splits a segment's "kandidaat-koper(s)" into
        /// "kandidaat-koper" + "s", because brackets are not word characters.
        /// Without an alias a term stored WITH its brackets could never match
        /// the very text it was created from - and translators do store them
        /// that way, because "(s)" is how an optional plural is written. The
        /// entry should record what the user chose; making the lookup cope is
        /// better than quietly rewriting their term to suit the tokenizer.
        /// </summary>
        private static void AddBracketAliases(Dictionary<string, List<TermEntry>> index)
        {
            if (index == null || index.Count == 0) return;

            // Collected first, applied after the loop - the alias may need to
            // MERGE into a key that already exists. Skipping existing keys was
            // a bug: with "prospective buyer" and "prospective buyer(s)" both
            // in the termbase, the bracketed entry silently lost its alias and
            // never surfaced, so the panel showed only the base-form entry.
            var extra = new List<KeyValuePair<string, List<TermEntry>>>();
            foreach (var kv in index)
            {
                if (kv.Key.IndexOf('(') < 0) continue;
                var alias = AttachedBracketGroup.Replace(kv.Key, "").Trim();
                if (alias.Length == 0 || string.Equals(alias, kv.Key, StringComparison.Ordinal)) continue;
                extra.Add(new KeyValuePair<string, List<TermEntry>>(alias, kv.Value));
            }

            foreach (var kv in extra)
            {
                List<TermEntry> existing;
                if (!index.TryGetValue(kv.Key, out existing))
                {
                    index[kv.Key] = new List<TermEntry>(kv.Value);
                    continue;
                }
                foreach (var e in kv.Value)
                    if (!existing.Contains(e)) existing.Add(e);
            }
        }

        /// <summary>
        /// Merges additional term entries into the existing index.
        /// Used to add MultiTerm terms alongside Supervertaler terms.
        /// Entries are appended to existing key lists (not replaced).
        /// </summary>
        public void MergeIndex(Dictionary<string, List<TermEntry>> additionalIndex)
        {
            if (additionalIndex == null || additionalIndex.Count == 0) return;

            if (_termIndex == null)
                _termIndex = new Dictionary<string, List<TermEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in additionalIndex)
            {
                if (_termIndex.TryGetValue(kvp.Key, out var existing))
                    existing.AddRange(kvp.Value);
                else
                    _termIndex[kvp.Key] = new List<TermEntry>(kvp.Value);
            }
            AddBracketAliases(_termIndex);
            _multiWordTermsCache = null;
        }

        /// <summary>
        /// Removes all entries from the index that have the IsMultiTerm flag set.
        /// Used to clear MultiTerm entries before reloading (e.g. project switch).
        /// </summary>
        public void RemoveMultiTermEntries()
        {
            if (_termIndex == null) return;

            var keysToClean = new List<string>();
            foreach (var kvp in _termIndex)
            {
                kvp.Value.RemoveAll(e => e.IsMultiTerm);
                if (kvp.Value.Count == 0)
                    keysToClean.Add(kvp.Key);
            }
            foreach (var key in keysToClean)
                _termIndex.Remove(key);
            _multiWordTermsCache = null;
        }

        /// <summary>
        /// Adds a single entry to the in-memory index without rebuilding.
        /// Mirrors the indexing logic from TermbaseReader.LoadAllTerms():
        /// indexes by lowercase source term and by stripped-punctuation variant.
        /// </summary>
        public void AddEntry(TermEntry entry)
        {
            if (_termIndex == null || entry == null || string.IsNullOrWhiteSpace(entry.SourceTerm))
                return;

            var key = IndexKey(entry.SourceTerm);
            var stripped = key.TrimEnd('.', '!', '?', ',', ';', ':');

            if (!_termIndex.TryGetValue(key, out var list))
            {
                list = new List<TermEntry>();
                _termIndex[key] = list;
            }
            list.Add(entry);

            if (stripped != key && stripped.Length > 0)
            {
                if (!_termIndex.TryGetValue(stripped, out var strippedList))
                {
                    strippedList = new List<TermEntry>();
                    _termIndex[stripped] = strippedList;
                }
                strippedList.Add(entry);
            }

            // Index source abbreviation variant(s) as additional lookup keys
            foreach (var abbrVariant in entry.GetSourceAbbreviationVariants())
            {
                var abbrKey = IndexKey(abbrVariant);
                if (string.IsNullOrEmpty(abbrKey) || abbrKey == key) continue;

                if (!_termIndex.TryGetValue(abbrKey, out var abbrList))
                {
                    abbrList = new List<TermEntry>();
                    _termIndex[abbrKey] = abbrList;
                }
                abbrList.Add(entry);

                var abbrStripped = abbrKey.TrimEnd('.', '!', '?', ',', ';', ':');
                if (abbrStripped != abbrKey && abbrStripped.Length > 0)
                {
                    if (!_termIndex.TryGetValue(abbrStripped, out var abbrStrippedList))
                    {
                        abbrStrippedList = new List<TermEntry>();
                        _termIndex[abbrStripped] = abbrStrippedList;
                    }
                    abbrStrippedList.Add(entry);
                }
            }

            // Index source synonyms as additional lookup keys, mirroring
            // TermbaseReader.LoadAllTerms(). Without this, a term added
            // incrementally (quick-add / add dialog) with source synonyms
            // wouldn't match those synonyms until the next full reload.
            if (entry.SourceSynonyms != null)
            {
                foreach (var syn in entry.SourceSynonyms)
                {
                    if (syn == null || string.IsNullOrWhiteSpace(syn.Text)) continue;

                    var synKey = IndexKey(syn.Text);
                    if (string.IsNullOrEmpty(synKey) || synKey == key) continue;

                    if (!_termIndex.TryGetValue(synKey, out var synList))
                    {
                        synList = new List<TermEntry>();
                        _termIndex[synKey] = synList;
                    }
                    synList.Add(entry);

                    var synStripped = synKey.TrimEnd('.', '!', '?', ',', ';', ':');
                    if (synStripped != synKey && synStripped.Length > 0)
                    {
                        if (!_termIndex.TryGetValue(synStripped, out var synStrippedList))
                        {
                            synStrippedList = new List<TermEntry>();
                            _termIndex[synStripped] = synStrippedList;
                        }
                        synStrippedList.Add(entry);
                    }
                }
            }
            Changed();
        }

        /// <summary>
        /// Incrementally records a synonym added to an existing indexed entry
        /// (the merge-as-synonym flow), avoiding a full database reload. The
        /// index shares one TermEntry object across all its keys, so mutating
        /// the found entry updates every list it appears in. A project-source
        /// synonym additionally becomes a new lookup key for the entry,
        /// mirroring the source-synonym indexing in TermbaseReader.LoadAllTerms.
        /// Returns false when the term is not in the index – the caller should
        /// fall back to a full reload.
        /// </summary>
        public bool AddSynonymToEntry(long termId, string text, bool isSourceSynonym)
        {
            if (_termIndex == null || string.IsNullOrWhiteSpace(text))
                return false;

            TermEntry entry = null;
            foreach (var list in _termIndex.Values)
            {
                foreach (var e in list)
                {
                    if (e.Id == termId && !e.IsMultiTerm) { entry = e; break; }
                }
                if (entry != null) break;
            }
            if (entry == null) return false;

            text = text.Trim();
            // Counted before the duplicate checks below: harmless if nothing
            // changes, and no path out of this method is missed.
            Changed();

            if (isSourceSynonym)
            {
                if (entry.SourceSynonyms == null)
                    entry.SourceSynonyms = new List<SynonymEntry>();
                foreach (var s in entry.SourceSynonyms)
                    if (string.Equals(s.Text?.Trim(), text, StringComparison.OrdinalIgnoreCase))
                        return true; // already present
                entry.SourceSynonyms.Add(new SynonymEntry { Text = text, Language = "source" });

                // New lookup key(s) for the synonym, pointing at the same entry
                var key = IndexKey(entry.SourceTerm);
                var synKey = IndexKey(text);
                if (!string.IsNullOrEmpty(synKey) && synKey != key)
                {
                    if (!_termIndex.TryGetValue(synKey, out var synList))
                    {
                        synList = new List<TermEntry>();
                        _termIndex[synKey] = synList;
                    }
                    if (!synList.Contains(entry)) synList.Add(entry);

                    var synStripped = synKey.TrimEnd('.', '!', '?', ',', ';', ':');
                    if (synStripped != synKey && synStripped.Length > 0)
                    {
                        if (!_termIndex.TryGetValue(synStripped, out var strippedList))
                        {
                            strippedList = new List<TermEntry>();
                            _termIndex[synStripped] = strippedList;
                        }
                        if (!strippedList.Contains(entry)) strippedList.Add(entry);
                    }
                    _multiWordTermsCache = null;
                }
            }
            else
            {
                if (entry.TargetSynonyms == null)
                    entry.TargetSynonyms = new List<string>();
                foreach (var s in entry.TargetSynonyms)
                    if (string.Equals(s?.Trim(), text, StringComparison.OrdinalIgnoreCase))
                        return true; // already present
                entry.TargetSynonyms.Add(text);
            }

            return true;
        }

        /// <summary>
        /// Removes all entries with the given term ID from the in-memory index.
        /// Used after deleting a term to avoid a full reload.
        /// </summary>
        public void RemoveEntry(long termId)
        {
            if (_termIndex == null) return;

            var keysToClean = new List<string>();
            foreach (var kvp in _termIndex)
            {
                kvp.Value.RemoveAll(e => e.Id == termId);
                if (kvp.Value.Count == 0)
                    keysToClean.Add(kvp.Key);
            }
            foreach (var key in keysToClean)
                _termIndex.Remove(key);
            Changed();
        }

        /// <summary>
        /// Swaps edited entries for fresh copies without rebuilding the index:
        /// every entry whose id is in <paramref name="termIds"/> is dropped from
        /// every key it sat under, and <paramref name="freshFragment"/> is merged
        /// in. The fragment comes from TermbaseReader.LoadAllTerms filtered to
        /// those ids, so it is keyed exactly as a full load would key it
        /// (synonyms, abbreviations, stripped punctuation); the bracket aliases
        /// are added here, as <see cref="LoadIndex"/> adds them for a full load.
        ///
        /// An id with no fresh entry (the term was deleted, or its termbase is
        /// switched off) simply disappears, as it would after a full reload.
        /// MultiTerm entries are never touched: their ids are negative and are
        /// not Supervertaler rows.
        ///
        /// One pass over the keys, whatever the number of ids: 11 ms including
        /// the database read on a 38,764-term termbase, where the full reload
        /// took 2 s warm outside Studio and far longer inside it.
        /// </summary>
        public void ReplaceEntries(ICollection<long> termIds, Dictionary<string, List<TermEntry>> freshFragment)
        {
            if (_termIndex == null || termIds == null || termIds.Count == 0) return;

            var ids = new HashSet<long>(termIds);
            var emptied = new List<string>();
            foreach (var kvp in _termIndex)
            {
                kvp.Value.RemoveAll(e => !e.IsMultiTerm && ids.Contains(e.Id));
                if (kvp.Value.Count == 0) emptied.Add(kvp.Key);
            }
            foreach (var key in emptied)
                _termIndex.Remove(key);

            if (freshFragment != null && freshFragment.Count > 0)
            {
                AddBracketAliases(freshFragment);
                foreach (var kvp in freshFragment)
                {
                    if (!_termIndex.TryGetValue(kvp.Key, out var list))
                    {
                        list = new List<TermEntry>();
                        _termIndex[kvp.Key] = list;
                    }
                    foreach (var e in kvp.Value)
                        if (!list.Contains(e)) list.Add(e);
                }
            }
            Changed();
        }

        /// <summary>
        /// Swaps in a complete, freshly read set of Supervertaler entries - a
        /// full reload whose database read ran off the UI thread - and keeps the
        /// MultiTerm entries already in the index, so the project's own
        /// termbases need not be read again. Call on the UI thread.
        ///
        /// Refuses, and returns false, when <see cref="Version"/> has moved
        /// since <paramref name="versionWhenReadStarted"/>: an add or edit
        /// made while the read was running may be missing from it, and
        /// swapping it in would quietly undo that. The caller reads again.
        /// </summary>
        public bool ReplaceSupervertalerEntries(Dictionary<string, List<TermEntry>> fresh, int versionWhenReadStarted)
        {
            if (fresh == null || Version != versionWhenReadStarted) return false;

            // The fresh read is ours alone, so it becomes the new index; the
            // MultiTerm entries are copied in under every key they sat under
            // (aliases included), so nothing about them changes.
            AddBracketAliases(fresh);
            if (_termIndex != null)
            {
                foreach (var kvp in _termIndex)
                {
                    foreach (var e in kvp.Value)
                    {
                        if (!e.IsMultiTerm) continue;
                        if (!fresh.TryGetValue(kvp.Key, out var list))
                        {
                            list = new List<TermEntry>();
                            fresh[kvp.Key] = list;
                        }
                        if (!list.Contains(e)) list.Add(e);
                    }
                }
            }
            _termIndex = fresh;
            Changed();
            return true;
        }

        /// <summary>
        /// Returns all unique term entries from the in-memory index.
        /// Used for termbase injection into AI translation prompts.
        /// </summary>
        public List<TermEntry> GetAllEntries()
        {
            if (_termIndex == null)
                return new List<TermEntry>();

            var seen = new HashSet<long>();
            var result = new List<TermEntry>();
            foreach (var list in _termIndex.Values)
            {
                foreach (var entry in list)
                {
                    if (seen.Add(entry.Id))
                        result.Add(entry);
                }
            }
            return result;
        }

        /// <summary>
        /// True for Unicode space characters that render like a plain space but are
        /// distinct code points: no-break space (U+00A0), Ogham space mark (U+1680),
        /// en/em/thin/hair spaces (U+2000–U+200A), narrow no-break space (U+202F),
        /// medium mathematical space (U+205F) and ideographic space (U+3000).
        /// </summary>
        internal static bool IsSpaceVariant(char c)
        {
            return c == '\u00A0' || c == '\u1680'
                || (c >= '\u2000' && c <= '\u200A')
                || c == '\u202F' || c == '\u205F' || c == '\u3000';
        }

        /// <summary>
        /// Whitespace for matching and storing terms: anything .NET calls
        /// whitespace (space, tab, CR, LF, the line and paragraph separators)
        /// plus the Unicode space variants. A soft return inside a segment is
        /// one of these, so it separates words exactly as a space does.
        /// </summary>
        internal static bool IsTermWhitespace(char c)
            => char.IsWhiteSpace(c) || IsSpaceVariant(c);

        /// <summary>
        /// Every run of <see cref="IsTermWhitespace"/> characters becomes one
        /// ordinary space, and the ends are trimmed. "A\r\nB", "A\tB" and
        /// "A  B" all become "A B". Returns the input itself when there is
        /// nothing to change, so the common case allocates nothing.
        /// </summary>
        internal static string CollapseWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";

            bool clean = !IsTermWhitespace(text[0]) && !IsTermWhitespace(text[text.Length - 1]);
            for (int i = 0; clean && i < text.Length; i++)
            {
                var c = text[i];
                if (c == ' ') { if (text[i + 1] == ' ') clean = false; }   // ends are not spaces, so i+1 exists
                else if (IsTermWhitespace(c)) clean = false;
            }
            if (clean) return text;

            var sb = new StringBuilder(text.Length);
            bool pending = false;
            foreach (var c in text)
            {
                if (IsTermWhitespace(c)) { pending = sb.Length > 0; continue; }
                if (pending) { sb.Append(' '); pending = false; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// The key a term is indexed and looked up under: whitespace collapsed
        /// (<see cref="CollapseWhitespace"/>), lower case, script characters
        /// folded (<see cref="NormalizeScriptChars"/>). Every place that builds
        /// or probes the term index uses this, so a term stored with a line
        /// break in it - which older builds did - still matches, and a stored
        /// term and the segment text are always compared the same way.
        /// </summary>
        internal static string IndexKey(string term)
            => NormalizeScriptChars(CollapseWhitespace(term ?? "").ToLowerInvariant());

        /// <summary>
        /// Normalises characters that have visually-equivalent Unicode variants so terms
        /// like H₂O or mm² and multi-word phrases can be matched regardless of which
        /// variant the stored term or the segment text uses.
        /// Subscript digits  ₀-₉  (U+2080–U+2089) → 0-9
        /// Superscript digits ⁰¹²³⁴⁵⁶⁷⁸⁹ (U+2070, U+00B9, U+00B2, U+00B3, U+2074–U+2079) → 0-9
        /// Unicode space variants (see <see cref="IsSpaceVariant"/>) → ASCII space.
        /// The space folding matters for multi-word terms: IDML-derived segments can
        /// carry a no-break space inside a phrase ("display panel"), which would
        /// otherwise silently defeat the substring search in FindMultiWordMatches.
        /// All other characters are left unchanged.  The method is length-preserving
        /// (each variant maps to exactly one ASCII char), so character positions remain valid.
        /// </summary>
        internal static string NormalizeScriptChars(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            // Fast path: skip allocation if no script chars or space variants are present
            bool hasScript = false;
            foreach (char c in text)
            {
                if ((c >= '\u2080' && c <= '\u2089') || c == '\u2070' ||
                    c == '\u00B9' || c == '\u00B2' || c == '\u00B3' ||
                    (c >= '\u2074' && c <= '\u2079') || IsScriptSign(c) || IsRadicalDot(c) || IsSpaceVariant(c) || IsApostropheVariant(c))
                {
                    hasScript = true;
                    break;
                }
            }
            if (!hasScript) return text;

            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if      (c >= '\u2080' && c <= '\u2089') sb.Append((char)('0' + (c - '\u2080'))); // ₀-₉
                else if (c == '\u2070')                  sb.Append('0');  // ⁰
                else if (c == '\u00B9')                  sb.Append('1');  // ¹
                else if (c == '\u00B2')                  sb.Append('2');  // ²
                else if (c == '\u00B3')                  sb.Append('3');  // ³
                else if (c >= '\u2074' && c <= '\u2079') sb.Append((char)('0' + (c - '\u2070'))); // ⁴-⁹
                else if (c == '\u207A' || c == '\u208A') sb.Append('+');  // ⁺ ₊ - a formula's charge
                else if (c == '\u207B' || c == '\u208B') sb.Append('-');  // ⁻ ₋
                else if (IsRadicalDot(c))                 sb.Append('\u00B7'); // OH∙ / OH· / OH⋅ - one dot for matching
                else if (IsSpaceVariant(c))              sb.Append(' ');
                else if (IsApostropheVariant(c))         sb.Append('\'');  // curly / modifier apostrophes -> '
                else                                     sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Apostrophe / single-quote code points that fold to a plain ASCII
        /// apostrophe (U+0027) for matching. Word, InDesign and most DTP tools
        /// auto-convert a typed apostrophe to the curly U+2019, so a termbase
        /// entry stored with one apostrophe form still matches a segment that
        /// carries the other (SDG + curly-apostrophe-s vs SDG + straight-quote-s).
        /// </summary>
        /// <summary>
        /// True when the character at <paramref name="i"/> joins the text to its
        /// left into one word - a hyphen, slash or apostrophe with a letter or
        /// digit on its far side, as in "niet-actieve", "and/or", "don't".
        ///
        /// <para>Only the joiners are treated this way, never trailing
        /// punctuation: a term followed by a comma or full stop must still
        /// match, which is why this is not simply the tokenizer's whole
        /// character class.</para>
        /// </summary>
        private static bool JoinsLeft(string s, int i)
        {
            if (i < 1 || !IsJoiner(s[i])) return false;
            return char.IsLetterOrDigit(s[i - 1]);
        }

        /// <summary>The mirror of <see cref="JoinsLeft"/>, looking right.</summary>
        private static bool JoinsRight(string s, int i)
        {
            if (i < 0 || i + 1 >= s.Length || !IsJoiner(s[i])) return false;
            return char.IsLetterOrDigit(s[i + 1]);
        }

        private static bool IsJoiner(char c)
        {
            return c == '-' || c == '/' || c == '\'' || c == '’';
        }

        /// <summary>
        /// The unpaired-electron dot of a radical (OH∙, SO₄∙⁻), in the code points
        /// documents use for it: middle dot, bullet operator, dot operator, bullet.
        /// Part of the formula, so part of the word; folded to the middle dot for
        /// matching so a term saved from one document matches the next.
        /// </summary>
        internal static bool IsRadicalDot(char c)
        {
            return c == '\u00B7' || c == '\u2219' || c == '\u22C5' || c == '\u2022';
        }

        /// <summary>Sub- and superscript plus and minus, folded to + and - for matching.</summary>
        private static bool IsScriptSign(char c)
        {
            return c == '\u207A' || c == '\u207B' || c == '\u208A' || c == '\u208B';
        }

        private static bool IsApostropheVariant(char c)
        {
            return c == '\u2018'   // left single quotation mark
                || c == '\u2019'   // right single quotation mark (the usual smart apostrophe)
                || c == '\u02BC'   // modifier letter apostrophe
                || c == '\uFF07';  // fullwidth apostrophe
        }

        /// <summary>
        /// Tokenizes source text into a list of SegmentTokens with term matches populated.
        /// This is the main entry point – equivalent to Supervertaler's update_with_matches().
        ///
        /// <para>A line break in the segment (a soft return: LF, CR LF or a lone CR)
        /// is whitespace to the matcher, exactly like a space, so a multi-word term
        /// matches across it. Matching used to run line by line, and a term saved
        /// from a two-line segment - a patent title, typically - could then never be
        /// found in the very segment it came from. A break that no match spans is
        /// still reported as a <see cref="SegmentToken.IsLineBreak"/> token.</para>
        /// </summary>
        public List<SegmentToken> Tokenize(string sourceText)
        {
            var tokens = new List<SegmentToken>();
            if (string.IsNullOrEmpty(sourceText))
                return tokens;

            // Strip CAT tool tags for clean display
            var text = TagPattern.Replace(sourceText, "").Trim();
            if (text.Length == 0)
                return tokens;

            int pos = 0;
            foreach (var span in FindSpans(text))
            {
                AddLineBreaks(text, pos, span.Start, tokens);
                var token = new SegmentToken { Text = span.Text };
                if (span.Entries != null)
                    token.Matches = span.Entries;
                if (span.AbbrIds != null && span.AbbrIds.Count > 0)
                    token.AbbreviationMatchIds = span.AbbrIds;
                tokens.Add(token);
                pos = span.Start + span.Length;
            }
            AddLineBreaks(text, pos, text.Length, tokens);

            return tokens;
        }

        /// <summary>One word or matched term of a segment, at its own characters.</summary>
        internal sealed class TermSpan
        {
            /// <summary>Where the span starts in the text given to <see cref="FindSpans"/>.</summary>
            public int Start { get; set; }
            /// <summary>Its length there, line breaks inside a multi-word match included.</summary>
            public int Length { get; set; }
            /// <summary>What the panel shows: the segment's own characters, any
            /// whitespace inside a multi-word match written as one space.</summary>
            public string Text { get; set; }
            public List<TermEntry> Entries { get; set; }
            public HashSet<long> AbbrIds { get; set; }
        }

        /// <summary>
        /// The words and matched terms of <paramref name="text"/> (tags already
        /// stripped), in order. Start and Length always refer to
        /// <paramref name="text"/> itself, even where the matching ran on a
        /// whitespace-collapsed copy of it, so a match across a soft return still
        /// lands on the right characters.
        /// </summary>
        internal List<TermSpan> FindSpans(string text)
        {
            var spans = new List<TermSpan>();
            if (string.IsNullOrEmpty(text))
                return spans;

            // Pass 1: multi-word term matches (longest first). Marks what they cover.
            var used = new bool[text.Length];
            if (_termIndex != null)
                FindMultiWordMatches(text, used, spans);

            // Pass 2: single words not covered by a multi-word match. Whitespace is
            // outside WordPattern's class, so a word never runs across a line break.
            foreach (Match m in WordPattern.Matches(text))
            {
                bool covered = false;
                for (int p = m.Index; p < m.Index + m.Length; p++)
                {
                    if (used[p]) { covered = true; break; }
                }
                if (covered) continue;

                var (entries, abbrIds) = LookupTerm(m.Value);
                // Suffix-tolerant fallback: a CJK token with no exact match
                // (값으로) matches the longest term that is a prefix of it (값).
                if ((entries == null || entries.Count == 0)
                    && SuffixTolerant && ContainsCjk(m.Value))
                {
                    var pfx = LookupTermPrefix(m.Value);
                    entries = pfx.entries;
                    abbrIds = pfx.abbrMatchIds;
                }
                spans.Add(new TermSpan
                {
                    Start = m.Index, Length = m.Length, Text = m.Value,
                    Entries = entries, AbbrIds = abbrIds
                });
            }

            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            return spans;
        }

        /// <summary>One line-break token per break between <paramref name="from"/>
        /// and <paramref name="to"/>: LF, CR LF (one break) or a lone CR.</summary>
        private static void AddLineBreaks(string text, int from, int to, List<SegmentToken> tokens)
        {
            for (int i = from; i < to; i++)
            {
                var c = text[i];
                if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
                    tokens.Add(new SegmentToken { IsLineBreak = true });
            }
        }

        /// <summary>
        /// <paramref name="text"/> written the way index keys are
        /// (<see cref="IndexKey"/>): lower case, script characters folded, and
        /// every run of whitespace - line breaks included - one space.
        /// <paramref name="map"/>[i] is the index in <paramref name="text"/> of
        /// character i of the result, so a match found in the result can be
        /// reported at its own characters in the segment. Lower-casing and the
        /// script fold are one character for one character; only the whitespace
        /// collapse changes lengths, and the map absorbs that.
        /// </summary>
        internal static string BuildMatchText(string text, out int[] map)
        {
            var folded = NormalizeScriptChars((text ?? "").ToLowerInvariant());
            var sb = new StringBuilder(folded.Length);
            map = new int[folded.Length];
            int n = 0;
            bool prevSpace = false;
            for (int i = 0; i < folded.Length; i++)
            {
                var c = folded[i];
                if (IsTermWhitespace(c))
                {
                    if (prevSpace) continue;
                    c = ' ';
                    prevSpace = true;
                }
                else
                {
                    prevSpace = false;
                }
                sb.Append(c);
                map[n++] = i;
            }
            if (n < map.Length) Array.Resize(ref map, n);
            return sb.ToString();
        }

        private void FindMultiWordMatches(string text, bool[] used, List<TermSpan> spans)
        {
            if (_termIndex == null) return;

            // Cached list of terms matched by substring search rather than by the
            // word tokenizer (rebuilt only when the index changes). Two groups need
            // this because the tokenizer can't reconstruct them token-by-token:
            //   • multi-word terms (contain a space), and
            //   • single-word terms containing an apostrophe (e.g. "SDG's") — the
            //     WordPattern splits on the apostrophe, so "SDG's" tokenizes to
            //     "SDG" + "s" and the whole term is never looked up. Keys are
            //     already apostrophe-normalised (NormalizeScriptChars folds curly
            //     forms to a straight '), so testing for the ASCII apostrophe is
            //     enough. (See issue #19.)
            if (_multiWordTermsCache == null)
            {
                _multiWordTermsCache = _termIndex.Keys
                    .Where(k => k.Contains(" ") || k.Contains('\''))
                    .OrderByDescending(k => k.Length)
                    .ToList();
            }
            var multiWordTerms = _multiWordTermsCache;
            if (multiWordTerms.Count == 0) return;

            // Keys are written by IndexKey, so the segment is searched in the same
            // form: "H₂O solution" finds "h2o solution", and a soft return or a
            // double space between two words finds the single space in the key.
            int[] map;
            var norm = BuildMatchText(text, out map);

            foreach (var term in multiWordTerms)
            {
                var termLower = term.ToLowerInvariant();
                int searchStart = 0;

                while (searchStart < norm.Length)
                {
                    int idx = norm.IndexOf(termLower, searchStart, StringComparison.Ordinal);
                    if (idx < 0) break;

                    int endIdx = idx + termLower.Length;

                    // Check word boundaries.
                    //
                    // A hyphen INSIDE a compound is not a boundary. The tokenizer
                    // treats '-' as word-internal, so "niet-actieve" is one word;
                    // a letter-or-digit test alone disagrees with it and let the
                    // term "actieve anodes" match inside "niet-actieve anodes".
                    // The panel then rendered the segment without the negation -
                    // "Deze actieve anodes ..." for a source reading "Deze
                    // niet-actieve anodes ..." - which is worse than a missed
                    // highlight: it showed the translator the opposite of what
                    // the document said. Reported 2026-09-19.
                    bool startBoundary = idx == 0
                        || !(char.IsLetterOrDigit(norm[idx - 1]) || JoinsLeft(norm, idx - 1));
                    bool endBoundary = endIdx >= norm.Length
                        || !(char.IsLetterOrDigit(norm[endIdx]) || JoinsRight(norm, endIdx));

                    // Suffix-tolerant: allow the term's final CJK token to be a
                    // prefix of a longer segment token (제2 전압 값 ↦ 제2 전압 값으로).
                    // Extend the highlighted span across the attached particle to
                    // the next whitespace so the displayed token stays intact.
                    int spanEnd = endIdx;
                    if (!endBoundary && SuffixTolerant
                        && IsCjkChar(norm[endIdx])
                        && endIdx > 0 && IsCjkChar(norm[endIdx - 1]))
                    {
                        while (spanEnd < norm.Length && norm[spanEnd] != ' ')
                            spanEnd++;
                        endBoundary = true;
                    }

                    if (startBoundary && endBoundary)
                    {
                        // Back to the segment's own characters.
                        int start = map[idx];
                        int termEnd = map[endIdx - 1] + 1;
                        int end = map[spanEnd - 1] + 1;

                        bool overlaps = false;
                        for (int p = start; p < end; p++)
                        {
                            if (used[p]) { overlaps = true; break; }
                        }

                        if (!overlaps)
                        {
                            var rawEntries = _termIndex[term];
                            // Term portion only — used for the case-sensitive /
                            // abbreviation comparison below (not the displayed span).
                            var matchedText = CollapseWhitespace(text.Substring(start, termEnd - start));

                            var filteredEntries = new List<TermEntry>(rawEntries.Count);
                            var abbrIds = new HashSet<long>();
                            foreach (var entry in rawEntries)
                            {
                                if (entry.CaseSensitive)
                                {
                                    // Both sides normalised, so a space variant or a
                                    // line break in either the stored term or the
                                    // segment doesn't fail the ordinal comparison.
                                    bool caseMatch = string.Equals(
                                        NormalizeScriptChars(CollapseWhitespace(entry.SourceTerm)),
                                        NormalizeScriptChars(matchedText),
                                        StringComparison.Ordinal);
                                    if (!caseMatch)
                                    {
                                        foreach (var variant in entry.GetSourceAbbreviationVariants())
                                        {
                                            if (string.Equals(CollapseWhitespace(variant), matchedText,
                                                StringComparison.Ordinal))
                                            {
                                                caseMatch = true;
                                                break;
                                            }
                                        }
                                    }
                                    if (!caseMatch) continue;
                                }
                                filteredEntries.Add(entry);

                                // Matched via an abbreviation rather than the term itself?
                                if (string.Equals(CollapseWhitespace(entry.SourceTerm), matchedText,
                                        StringComparison.OrdinalIgnoreCase))
                                    continue;
                                foreach (var variant in entry.GetSourceAbbreviationVariants())
                                {
                                    if (string.Equals(CollapseWhitespace(variant), matchedText,
                                            StringComparison.OrdinalIgnoreCase))
                                    {
                                        abbrIds.Add(entry.Id);
                                        break;
                                    }
                                }
                            }

                            if (filteredEntries.Count > 0)
                            {
                                // Display span covers any attached particle so no
                                // text is dropped from the rendered segment.
                                spans.Add(new TermSpan
                                {
                                    Start = start,
                                    Length = end - start,
                                    Text = CollapseWhitespace(text.Substring(start, end - start)),
                                    Entries = filteredEntries,
                                    AbbrIds = abbrIds
                                });

                                for (int p = start; p < end; p++)
                                    used[p] = true;
                            }
                        }
                    }

                    searchStart = idx + 1;
                }
            }
        }

        /// <summary>
        /// Looks up a word in the term index and returns matching entries plus a set
        /// of entry IDs that matched via their SourceAbbreviation (not SourceTerm).
        /// Entries marked as case-sensitive are filtered out if the case doesn't match.
        /// </summary>
        private (List<TermEntry> entries, HashSet<long> abbrMatchIds) LookupTerm(string word)
        {
            var emptyResult = (new List<TermEntry>(), new HashSet<long>());
            if (_termIndex == null || string.IsNullOrWhiteSpace(word))
                return emptyResult;

            // Normalise subscript/superscript digits so "H₂O" → "H2O" before index lookup
            var normalised = NormalizeScriptChars(word.Trim());
            var stripped = normalised.TrimEnd(PunctChars).TrimStart(PunctChars);

            List<TermEntry> entries = null;
            var matchedText = stripped.Length > 0 ? stripped : normalised;

            // Try exact match first, then stripped
            if (_termIndex.TryGetValue(normalised, out var exact))
                entries = exact;
            else if (stripped.Length > 0 && stripped != normalised && _termIndex.TryGetValue(stripped, out var strippedMatch))
                entries = strippedMatch;
            else
            {
                // Last resort: a trailing charge or radical dot, with the term
                // stored without it. Since 18.20.192 those characters are part of
                // the token, so "MnO₄⁻" in a segment no longer found a termbase
                // entry reading "MnO₄" - which is how every such term saved before
                // that release is spelled, and how memoQ's shortcut still saves
                // them. Charge signs and radical dots normalise to + - · here and
                // never occur word-internally, so trimming them off the END of a
                // token is unambiguous. Exact and stripped are tried first, so a
                // term that does carry its charge still wins.
                var bare = stripped.TrimEnd(FormulaSuffixChars);
                if (bare.Length > 0 && bare != stripped && _termIndex.TryGetValue(bare, out var bareMatch))
                {
                    entries = bareMatch;
                    matchedText = bare;
                }
            }

            if (entries == null || entries.Count == 0)
                return emptyResult;

            // Post-filter: for case-sensitive entries, verify that the original text matches
            var originalText = matchedText;
            var filtered = new List<TermEntry>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.CaseSensitive)
                {
                    // Check if any indexed key matches the original case
                    bool caseMatch = string.Equals(entry.SourceTerm.Trim(), originalText, StringComparison.Ordinal);
                    if (!caseMatch)
                    {
                        // Also check abbreviation variants
                        foreach (var variant in entry.GetSourceAbbreviationVariants())
                        {
                            if (string.Equals(variant.Trim(), originalText, StringComparison.Ordinal))
                            {
                                caseMatch = true;
                                break;
                            }
                        }
                    }
                    if (!caseMatch) continue; // skip this entry – case doesn't match
                }
                filtered.Add(entry);
            }

            if (filtered.Count == 0)
                return emptyResult;

            // Determine which entries matched via abbreviation (any pipe-separated variant)
            var abbrIds = new HashSet<long>();
            var matchKey = originalText.ToLowerInvariant();
            foreach (var entry in filtered)
            {
                if (string.Equals(entry.SourceTerm.Trim(), matchKey, StringComparison.OrdinalIgnoreCase))
                    continue; // matched via full term, not abbreviation

                foreach (var variant in entry.GetSourceAbbreviationVariants())
                {
                    if (string.Equals(variant.Trim(), matchKey, StringComparison.OrdinalIgnoreCase))
                    {
                        abbrIds.Add(entry.Id);
                        break;
                    }
                }
            }

            return (filtered, abbrIds);
        }

    }
}
