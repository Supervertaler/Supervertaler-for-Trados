# Terms across a standalone tag (a tab, a line-break placeholder) in Studio.
#
# TermLens read a segment with GetPlainText, which keeps only text: a placeholder
# tag between two words vanished and glued them ("steering<x/>arrangement" read
# "steeringarrangement"), so the term was never shown. check_terminology stripped
# every tag placeholder the same way. Both now use SegmentTagHandler.TermText /
# TermTextFromSerialized: a standalone tag is a space, the text inside a tag pair
# is kept as it reads, and text deleted by tracked changes is left out.
#
# Real segments from Studio's own factory; nothing on disk is read or written.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\term_tag_gap_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's Studio19 Debug build)
# 32-bit builds (Studio 2024) need C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Debug', 'Studio19\Release') } else { @('Studio18\Debug', 'Studio18\Release') }
    foreach ($c in $want) {
        $p = Join-Path $root "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$studio = if ($Dll -match '\\Studio19\\') { 'C:\Program Files\Trados\Trados Studio\Studio19' }
          else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }
Write-Host "Plugin: $Dll"

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection;
public static class TagGapResolver {
    static readonly HashSet<string> Tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public static void Register(string[] dirs) {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e) {
            var n = new AssemblyName(e.Name).Name;
            lock (Tried) { if (!Tried.Add(n)) return null; }
            foreach (var d in dirs) { var c = Path.Combine(d, n + ".dll"); if (File.Exists(c)) { try { return Assembly.LoadFrom(c); } catch { return null; } } }
            return null;
        };
    }
}
'@
[TagGapResolver]::Register(@((Split-Path $Dll), $studio))
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$null = [Reflection.Assembly]::LoadFrom($Dll)

$src = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Supervertaler.Trados.Core;
using Supervertaler.Core.Models;

public static class TagGapTest
{
    static int Pass, Fail;
    static void Check(bool ok, string what, string got = null)
    {
        if (ok) Pass++; else Fail++;
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what + (ok || got == null ? "" : "   got: " + got));
    }

    static IDocumentItemFactory F;
    static IPropertiesFactory PF;
    static IText T(string s) { return F.CreateText(PF.CreateTextProperties(s)); }
    static ITagPair G(string id, params IAbstractMarkupData[] kids)
    {
        var st = PF.CreateStartTagProperties("<g id=\"" + id + "\">");
        st.TagId = new TagId(id);
        var tp = F.CreateTagPair(st, PF.CreateEndTagProperties("</g>"));
        foreach (var k in kids) tp.Add(k);
        return tp;
    }
    static IPlaceholderTag X(string id)
    {
        var p = PF.CreatePlaceholderTagProperties("<x id=\"" + id + "\"/>");
        p.TagId = new TagId(id);
        return F.CreatePlaceholderTag(p);
    }
    static IRevisionMarker Deleted(params IAbstractMarkupData[] kids)
    {
        var r = F.CreateRevision(PF.CreateRevisionProperties(RevisionType.Delete));
        foreach (var k in kids) r.Add(k);
        return r;
    }
    static ISegment Seg(params IAbstractMarkupData[] parts)
    {
        var s = F.CreateSegment(F.CreateSegmentPairProperties());
        foreach (var p in parts) s.Add(p);
        return s;
    }

    static TermMatcher Matcher;
    static int NextId = 1;
    static void AddTerm(string src, string tgt)
    {
        var e = new TermEntry { Id = NextId++, SourceTerm = src, TargetTerm = tgt, TermbaseId = 1 };
        Matcher.AddEntry(e);
    }
    static List<string> Hits(string text)
    {
        return Matcher.Tokenize(text).Where(t => t.HasMatch).Select(t => t.Text).ToList();
    }
    static bool Has(List<string> hits, string want)
    {
        return hits.Any(h => string.Join(" ", h.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                              .Equals(want, StringComparison.OrdinalIgnoreCase));
    }

    static MethodInfo GetPlainText;

    public static int Run()
    {
        F = (IDocumentItemFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        PF = (IPropertiesFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Native.PropertiesFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        F.PropertiesFactory = PF;
        GetPlainText = typeof(SegmentTagHandler).Assembly.GetType("Supervertaler.Trados.TermLensEditorViewPart", true)
            .GetMethod("GetPlainText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        Matcher = new TermMatcher();
        Matcher.LoadIndex(new Dictionary<string, List<TermEntry>>());
        AddTerm("steering arrangement", "stuurinrichting");
        AddTerm("hydrogenated vegetable oil", "gehydrogeneerde plantaardige olie");
        AddTerm("steering", "besturing");

        Console.WriteLine("--- TermLens: a standalone tag between two words");
        var s1 = Seg(T("The steering"), X("1"), T("arrangement turns the front wheels."));
        var old1 = (string)GetPlainText.Invoke(null, new object[] { s1 });
        Check(old1.Contains("steeringarrangement"), "the old text glued the words (this is the bug)", old1);
        var t1 = SegmentTagHandler.TermText(s1);
        Check(t1 == "The steering arrangement turns the front wheels.", "TermText puts a space where the tag is", t1);
        Check(Has(Hits(t1), "steering arrangement"), "TermLens shows steering arrangement", string.Join(" | ", Hits(t1)));

        var s2 = Seg(T("Hydrogenated"), X("2"), T("vegetable oil is used."));
        Check(Has(Hits(SegmentTagHandler.TermText(s2)), "hydrogenated vegetable oil"), "a tab tag between two words: the term matches");

        var s3 = Seg(T("The steering "), X("3"), T(" arrangement."));
        Check(Has(Hits(SegmentTagHandler.TermText(s3)), "steering arrangement"), "a tag with spaces round it is one gap");

        Console.WriteLine("--- TermLens: formatting and tracked changes");
        var s4 = Seg(T("The "), G("4", T("steering")), T(" arrangement."));
        Check(Has(Hits(SegmentTagHandler.TermText(s4)), "steering arrangement"), "bold on one word of the term: it matches");
        var s5 = Seg(T("The steer"), G("5", T("ing")), T(" arrangement."));
        var t5 = SegmentTagHandler.TermText(s5);
        Check(t5 == "The steering arrangement." && Has(Hits(t5), "steering arrangement"), "bold inside a word does not split it", t5);
        var s6 = Seg(T("The steering "), Deleted(T("old ")), T("arrangement."));
        var t6 = SegmentTagHandler.TermText(s6);
        Check(t6 == "The steering arrangement." && Has(Hits(t6), "steering arrangement"), "text deleted by tracked changes is left out", t6);

        Console.WriteLine("--- TermLens: what must not match");
        Check(!Has(Hits(SegmentTagHandler.TermText(Seg(T("The arrangement"), X("7"), T("steering.")))), "steering arrangement"), "words in another order across a tag do not match");
        Check(!Has(Hits(SegmentTagHandler.TermText(Seg(T("The steering"), X("8"), T("arrangements.")))), "steering arrangement"), "a longer word after the tag does not match");
        var neg = Hits(SegmentTagHandler.TermText(Seg(T("Oversteering"), X("9"), T("arrangement."))));
        Check(!Has(neg, "steering arrangement") && !Has(neg, "steering"), "a tag does not make part of a word match", string.Join(" | ", neg));
        Check(SegmentTagHandler.TermText(Seg(T("No tags here."))) == "No tags here.", "a segment without tags reads as before");

        Console.WriteLine("--- check_terminology: the serialised form");
        var ser1 = SegmentTagHandler.Serialize(s1).SerializedText;
        Check(SegmentTagHandler.StripTagPlaceholders(ser1).Contains("steeringarrangement"), "the old stripped form glued the words (this is the bug)", ser1);
        Check(SegmentTagHandler.TermTextFromSerialized(ser1) == "The steering arrangement turns the front wheels.", "TermTextFromSerialized: a standalone tag is a space", SegmentTagHandler.TermTextFromSerialized(ser1));
        var ser4 = SegmentTagHandler.Serialize(s4).SerializedText;
        Check(SegmentTagHandler.TermTextFromSerialized(ser4) == "The steering arrangement.", "TermTextFromSerialized: a tag pair keeps its text", SegmentTagHandler.TermTextFromSerialized(ser4));
        var ser5 = SegmentTagHandler.Serialize(s5).SerializedText;
        Check(SegmentTagHandler.TermTextFromSerialized(ser5) == "The steering arrangement.", "TermTextFromSerialized: a tag pair inside a word does not split it", SegmentTagHandler.TermTextFromSerialized(ser5));
        Check(SegmentTagHandler.TermTextFromSerialized(SegmentTagHandler.Serialize(s3).SerializedText) == "The steering arrangement.", "TermTextFromSerialized: a tag with spaces round it is one space");

        Console.WriteLine("--- scale");
        var rnd = new Random(7);
        var syll = new[] { "ka", "lo", "mi", "ner", "sto", "vu", "tra", "pel", "dor", "fi" };
        Func<string> word = () => string.Concat(Enumerable.Range(0, 2 + rnd.Next(3)).Select(_ => syll[rnd.Next(syll.Length)]));
        var vocab = Enumerable.Range(0, 4000).Select(_ => word()).Distinct().ToList();
        Matcher = new TermMatcher();
        Matcher.LoadIndex(new Dictionary<string, List<TermEntry>>());
        for (int i = 0; i < 20000; i++)
        {
            int n = 1 + rnd.Next(3);
            AddTerm(string.Join(" ", Enumerable.Range(0, n).Select(_ => vocab[rnd.Next(vocab.Count)])), "t" + i);
        }
        AddTerm("steering arrangement", "stuurinrichting");
        var parts = new List<IAbstractMarkupData>();
        for (int i = 0; i < 1200; i++)
        {
            parts.Add(T(vocab[rnd.Next(vocab.Count)]));
            if (i % 10 == 9) parts.Add(X("p" + i)); else parts.Add(T(" "));
        }
        parts.Add(T(" the steering")); parts.Add(X("last")); parts.Add(T("arrangement."));
        var big = Seg(parts.ToArray());
        var text = SegmentTagHandler.TermText(big);
        Console.WriteLine("      segment: " + parts.Count + " items, " + text.Length + " characters");
        Matcher.Tokenize(text);   // warm-up
        const int runs = 20;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < runs; i++) text = SegmentTagHandler.TermText(big);
        var msText = sw.Elapsed.TotalMilliseconds / runs;
        sw.Restart();
        for (int i = 0; i < runs; i++) GetPlainText.Invoke(null, new object[] { big });
        var msOld = sw.Elapsed.TotalMilliseconds / runs;
        sw.Restart();
        List<SegmentToken> toks = null;
        for (int i = 0; i < runs; i++) toks = Matcher.Tokenize(text);
        var msTok = sw.Elapsed.TotalMilliseconds / runs;
        Console.WriteLine("      SCALE: TermText " + msText.ToString("0.00") + " ms (GetPlainText " + msOld.ToString("0.00") + " ms); Tokenize against 20,000 terms " + msTok.ToString("0.0") + " ms");
        Check(msText + msTok < 250, "scale: reading and matching a long tagged segment takes under 250 ms", (msText + msTok).ToString("0.0"));
        Check(Has(toks.Where(t => t.HasMatch).Select(t => t.Text).ToList(), "steering arrangement"), "scale: the term across the last tag is found");

        Console.WriteLine(Pass + " passed, " + Fail + " failed");
        return Fail == 0 ? 0 : 1;
    }
}
'@

$refs = @($Dll, (Join-Path $studio 'Sdl.FileTypeSupport.Framework.Core.dll'), (Join-Path $studio 'Sdl.Core.Globalization.dll'),
          'System.dll', 'System.Core.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll')
Add-Type -TypeDefinition $src -ReferencedAssemblies $refs
try { $code = [TagGapTest]::Run() }
catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; Write-Host $e.ToString(); exit 2 }
exit $code
