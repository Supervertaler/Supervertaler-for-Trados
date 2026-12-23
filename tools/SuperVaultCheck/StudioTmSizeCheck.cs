using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Sdl.Core.Globalization;
using Sdl.LanguagePlatform.Core;
using Sdl.LanguagePlatform.Core.Tokenization;
using Sdl.LanguagePlatform.TranslationMemory;
using Sdl.LanguagePlatform.TranslationMemoryApi;
using Supervertaler.Trados.SuperVault;

/// <summary>
/// What "Also show matches from the project's Studio TMs" costs at size (asked on 23 Dec 2026, when it was to be on by
/// default): <c>studio-tm-size [units per TM] [TMs]</c> fills that many scratch file TMs with generated sentences, then
/// searches 25 segments the way EverTM Matches does (StudioTmMatches.Search, one session, all TMs at once) and prints
/// the first search (which opens the TMs), the others, what was left out, and the memory used. Exit code 1 when a
/// search after the first was left out or took longer than the pane waits.
/// </summary>
static class StudioTmSizeCheck
{
    static readonly CultureCode NlBe = new CultureCode("nl-BE"), EnGb = new CultureCode("en-GB");

    public static int Run(string scratch, int unitsPerTm, int tmCount)
    {
        var rnd = new Random(217);
        // A vocabulary of made-up words, so that the fuzzy index sees a realistic spread of distinct words.
        string Syl() => "bdfgklmnprstvwz"[rnd.Next(15)].ToString() + "aeiou"[rnd.Next(5)] + "ndrlstkmn"[rnd.Next(9)];
        var words = Enumerable.Range(0, 6000).Select(_ => Syl() + Syl() + (rnd.Next(3) == 0 ? Syl() : "")).Distinct().ToArray();
        string Sentence(Random r)
        {
            int n = 8 + r.Next(18);
            var sb = new StringBuilder();
            for (int i = 0; i < n; i++) { if (i > 0) sb.Append(' '); sb.Append(words[r.Next(words.Length)]); }
            sb[0] = char.ToUpperInvariant(sb[0]);
            return sb.Append('.').ToString();
        }

        var tms = new List<StudioTmMatches.Tm>();
        var samples = new List<string>();
        var build = Stopwatch.StartNew();
        for (int t = 1; t <= tmCount; t++)
        {
            var path = Path.Combine(scratch, "Size_TM_" + t + ".sdltm");
            var file = new FileBasedTranslationMemory(path, "Size_TM_" + t, NlBe, EnGb,
                FuzzyIndexes.SourceWordBased | FuzzyIndexes.SourceCharacterBased,
                BuiltinRecognizers.RecognizeAll, TokenizerFlags.DefaultFlags, WordCountFlags.DefaultFlags);
            file.Save();
            var r = new Random(1000 + t);
            for (int done = 0; done < unitsPerTm; done += 2000)
            {
                int n = Math.Min(2000, unitsPerTm - done);
                var batch = new TranslationUnit[n];
                for (int i = 0; i < n; i++)
                {
                    var src = Sentence(r);
                    if (samples.Count < 2000 && r.Next(50) == 0) samples.Add(src);
                    var s = new Segment(NlBe); s.Add(src);
                    var g = new Segment(EnGb); g.Add("EN " + src);
                    batch[i] = new TranslationUnit(s, g);
                }
                file.LanguageDirection.AddTranslationUnitsMasked(batch, new ImportSettings(), batch.Select(_ => true).ToArray());
            }
            file = null;
            tms.Add(new StudioTmMatches.Tm { Entry = path, Name = "Size_TM_" + t, Penalty = 0 });
            Console.WriteLine($"TM {t}: {unitsPerTm:N0} units, {new FileInfo(path).Length / 1048576.0:F0} MB, built at {build.Elapsed.TotalSeconds:F0} s");
        }
        GC.Collect();
        long before = Process.GetCurrentProcess().PrivateMemorySize64;

        // 25 segments: an exact sentence, a sentence with one word changed (a fuzzy match), and new text, in turn.
        var factory = new Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory();
        factory.PropertiesFactory = new Sdl.FileTypeSupport.Framework.Native.PropertiesFactory();
        var q = new Random(5);
        var session = new StudioTmMatches.Session();
        var times = new List<long>();
        int leftOutAfterFirst = 0, hits = 0;
        for (int i = 0; i < 25; i++)
        {
            string text = samples[q.Next(samples.Count)];
            if (i % 3 == 1) { var w = text.TrimEnd('.').Split(' '); w[q.Next(w.Length)] = words[q.Next(words.Length)]; text = string.Join(" ", w) + "."; }
            if (i % 3 == 2) text = Sentence(q);
            var seg = factory.CreateSegment(factory.CreateSegmentPairProperties());
            seg.Add(factory.CreateText(factory.PropertiesFactory.CreateTextProperties(text)));
            var editor = EverTmEditorSegment.From(seg, NlBe);
            var answer = StudioTmMatches.Search(session, new StudioTmMatches.Request
            {
                Key = "size.sdlxliff|1/" + i, DocumentFile = Path.Combine(scratch, "size.sdlxliff"), Segment = editor.Segment, Document = editor.Pieces,
                SourceLang = "nl", TargetLang = "en", SourceCulture = "nl-BE", TargetCulture = "en-GB", MinScore = 70, MaxMatches = 10, Tms = tms,
            });
            times.Add(answer.Milliseconds);
            hits += answer.Hits.Count;
            if (i > 0 && answer.LeftOut.Count > 0) leftOutAfterFirst++;
            if (answer.LeftOut.Count > 0) Console.WriteLine($"  segment {i + 1}: left out {string.Join(", ", answer.LeftOut)}");
        }
        long after = Process.GetCurrentProcess().PrivateMemorySize64;
        var rest = times.Skip(1).OrderBy(x => x).ToList();
        Console.WriteLine($"{tmCount} TMs x {unitsPerTm:N0} units: first search (opens the TMs) {times[0]} ms; the other 24: median {rest[rest.Count / 2]} ms, slowest {rest.Last()} ms; {hits} matches in all");
        Console.WriteLine($"memory: {(after - before) / 1048576.0:F0} MB more with the TMs open ({session.OpenCount} open)");
        bool ok = leftOutAfterFirst == 0 && rest.Last() < StudioTmMatches.TimeoutMs;
        Console.WriteLine(ok ? "PASS no search after the first was left out or ran out of time" : $"FAIL {leftOutAfterFirst} searches left out, slowest {rest.Last()} ms");
        return ok ? 0 : 1;
    }
}
