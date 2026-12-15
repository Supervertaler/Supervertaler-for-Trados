# Revise and Proofread with each segment's origin and the translation memory's
# matches (214) - checked against the built plugin DLL, outside Studio. Real
# segment pairs and translation origins from Studio's own factory, and a real
# file-based translation memory made in a temp folder. The AI is replaced by
# the run's test hook (ProofreadAsync's `send`): no request leaves the machine.
#
#   A  origin labels, read off real Studio segments: no origin, not translated,
#      100%, fuzzy, context match (text, structure, segment ID), perfect match,
#      auto-propagated, machine translation, hand translation, edited (with and
#      without what it was before), copied from the source, an unknown type
#   B  the request: an Origin line under the header (never in it), the memory
#      block with "this segment" against "source in memory" below 100%, an exact
#      match that adds nothing left out, the same-translation note, evidence not
#      authority; translation-only sends no matches; Proofread the same; a merged
#      document's request names each match's file; Clipboard Mode and the system
#      prompts carry the same
#   C  the reply parsers are unaffected: a request read as a reply gives no
#      answer; a reply that copies the memory block and the Origin lines reads the
#      same as one that does not; a translation line that only starts with
#      "Origin:" is kept
#   D  the run: each request carries its own segments' matches and no other's,
#      the system prompt is the same in every request, every segment answered
#   E  the TM search (the code Batch Translate uses): finds the fuzzy match and
#      its source; a memory that is missing, corrupt or empty finds nothing and
#      throws nothing; Cancel stops it
#   F  scale: TM lookup time for 2,000 segments against a 2,000-unit memory;
#      10,000 segments through the request builder
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\revise_tm_matches_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\revise_tm_matches_test.ps1
#
# Everything is written under a data folder in %TEMP% (SupervertalerPaths.Set),
# deleted afterwards. Every segment text is invented. No window is shown.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Release', 'Studio19\Debug') } else { @('Studio18\Release', 'Studio18\Debug', 'Studio17\Release', 'Studio17\Debug') }
    foreach ($c in $want) {
        $p = Join-Path $root "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }
Write-Host "Plugin: $Dll ($([IntPtr]::Size * 8)-bit process)"

$temp = Join-Path $env:TEMP ("sv-revise-tm-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null

# Studio's assemblies resolve from its folder, before the test type is compiled.
Add-Type -TypeDefinition @'
using System; using System.IO; using System.Reflection;
public static class ReviseTmResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) { try { return Assembly.LoadFrom(p); } catch { return null; } } }
        return null;
    }
}
'@
[ReviseTmResolver]::Install([string[]]@((Split-Path $Dll), $studio))
[void][Reflection.Assembly]::LoadFrom($Dll)

$refs = @('System.Windows.Forms', 'System.Drawing', 'System.Runtime.Serialization', $Dll) + (@(
    'Sdl.Core.Globalization.dll', 'Sdl.Core.Globalization.Async.dll', 'Sdl.FileTypeSupport.Framework.Core.dll', 'Sdl.LanguagePlatform.Core.dll',
    'Sdl.LanguagePlatform.TranslationMemory.dll', 'Sdl.LanguagePlatform.TranslationMemoryApi.dll') | ForEach-Object { Join-Path $studio $_ })
$netstd = Join-Path $studio 'netstandard.dll'
if (Test-Path $netstd) { $refs += $netstd }

Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System; using System.IO; using System.Linq; using System.Reflection; using System.Collections.Generic;
using System.Threading; using System.Threading.Tasks; using System.Text; using System.Diagnostics; using System.Globalization;
using Sdl.Core.Globalization;
using Sdl.FileTypeSupport.Framework.BilingualApi; using Sdl.FileTypeSupport.Framework.NativeApi;
using Sdl.LanguagePlatform.Core; using Sdl.LanguagePlatform.Core.Tokenization; using Sdl.LanguagePlatform.TranslationMemory; using Sdl.LanguagePlatform.TranslationMemoryApi;
using Supervertaler.Core;
using Supervertaler.Trados.Core; using Supervertaler.Trados.Models; using Supervertaler.Trados.Settings;

public static class ReviseTmTest {
    public static int Pass, Fail;
    static void Check(bool ok, string what) {
        if (ok) { Pass++; Console.WriteLine("  ok   " + what); } else { Fail++; Console.WriteLine("  FAIL " + what); }
    }
    static void Say(string what) { Console.WriteLine("       " + what); }

    static Assembly Plugin { get { return typeof(BatchProofreader).Assembly; } }
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static Type T(string name) { return Plugin.GetType("Supervertaler.Trados." + name, true); }
    static object Call(Type t, string name, params object[] args) {
        var ms = t.GetMethods(Any).Where(m => m.Name == name && m.GetParameters().Length == args.Length).ToList();
        if (ms.Count != 1) throw new Exception(t.Name + "." + name + "/" + args.Length + ": " + ms.Count + " overloads");
        try { return ms[0].Invoke(null, args); } catch (TargetInvocationException e) { throw e.InnerException; }
    }

    // ── Studio's own factory, for real segment pairs and origins
    static IDocumentItemFactory F;
    static IPropertiesFactory PF;
    static void Factory() {
        F = (IDocumentItemFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        PF = (IPropertiesFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Native.PropertiesFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        F.PropertiesFactory = PF;
    }
    static ITranslationOrigin Origin(string type, int percent, Action<ITranslationOrigin> more = null) {
        var o = F.CreateTranslationOrigin();
        o.OriginType = type;
        o.MatchPercent = (byte)percent;
        if (more != null) more(o);
        return o;
    }
    static ISegmentPair Pair(ITranslationOrigin origin, bool locked = false) {
        var props = F.CreateSegmentPairProperties();
        props.Id = new SegmentId("1");
        props.ConfirmationLevel = ConfirmationLevel.Translated;
        props.IsLocked = locked;
        props.TranslationOrigin = origin;
        var source = F.CreateSegment(props); source.Add(F.CreateText(PF.CreateTextProperties("The pump is ready.")));
        var target = F.CreateSegment(props); target.Add(F.CreateText(PF.CreateTextProperties("De pomp is klaar.")));
        return F.CreateSegmentPair(source, target);
    }
    static string Label(ISegmentPair p) { return (string)Call(T("Core.SegmentOriginLabel"), "Of", p); }
    static bool IsLabelLine(string l) { return (bool)Call(T("Core.SegmentOriginLabel"), "IsLabelLine", l); }

    // ── Segments as CollectProofreadSegments makes them
    static string N(int n) { return n.ToString("D4"); }
    static BatchSegment Seg(int i, string file = null) {
        return new BatchSegment { Index = i, Number = (i + 1).ToString(), File = file,
            SourceText = "The <t1>valve</t1> " + (i + 1) + " opens slowly.", ExistingTarget = "Het <t1>ventiel</t1> " + (i + 1) + " gaat langzaam open.",
            SegmentPairRef = new[] { "pu" + i, "s" + i } };
    }
    static void Fuzzy(BatchSegment s, int percent, bool sameTarget = true) {
        s.TmSourceText = "The valve " + (s.Index + 1) + " opens.";
        s.TmTargetText = sameTarget ? "Het ventiel " + (s.Index + 1) + " gaat langzaam open." : "Het ventiel " + (s.Index + 1) + " opent.";
        s.TmMatchPercent = percent;
        s.Origin = percent + "% fuzzy match";
    }
    static void Exact(BatchSegment s, bool sameTarget) {
        s.TmSourceText = "The valve " + (s.Index + 1) + " opens slowly.";
        s.TmTargetText = sameTarget ? "Het ventiel " + (s.Index + 1) + " gaat langzaam open." : "Het ventiel " + (s.Index + 1) + " opent langzaam.";
        s.TmMatchPercent = 100;
        s.Origin = "100% match";
    }
    static string UserPrompt(IList<BatchSegment> segs, int start, int end, bool targetOnly, bool revise) {
        return (string)Call(typeof(BatchProofreader), "UserPromptFor", segs, start, end, targetOnly, revise, false);
    }

    class Run {
        public List<ProofreadingIssue> Revised = new List<ProofreadingIssue>();
        public List<ProofreadingIssue> Unchanged = new List<ProofreadingIssue>();
        public List<ProofreadingIssue> NotAnswered = new List<ProofreadingIssue>();
        public void Attach(BatchProofreader bp) {
            bp.SegmentProofread += (s, e) => {
                if (e.NoVerdict) NotAnswered.Add(e.Issue);
                else if (e.Issue.IsOk) Unchanged.Add(e.Issue);
                else Revised.Add(e.Issue);
            };
        }
    }
    static Run ApplyReply(string reply, List<BatchSegment> segs) {
        var bp = new BatchProofreader(); var run = new Run(); run.Attach(bp);
        typeof(BatchProofreader).GetMethod("ApplyReviseReply", Any).Invoke(bp, new object[] { reply, segs, 0, segs.Count });
        return run;
    }

    // ── The TM search, as Batch Translate runs it (AiAssistantViewPart.ApplyTmMatches)
    static readonly CultureInfo En = new CultureInfo("en-US"), Nl = new CultureInfo("nl-NL");
    static Segment S(CultureInfo c, string text) { var s = new Segment(c); s.Add(text); return s; }
    static string MakeTm(string path, IList<string[]> units) {
        var tm = new FileBasedTranslationMemory(path, "test", En, Nl,
            FuzzyIndexes.SourceWordBased | FuzzyIndexes.SourceCharacterBased, BuiltinRecognizers.RecognizeAll,
            TokenizerFlags.DefaultFlags, WordCountFlags.DefaultFlags);
        tm.Save();
        if (units.Count > 0) {
            var tus = units.Select(u => new TranslationUnit(S(En, u[0]), S(Nl, u[1]))).ToArray();
            tm.LanguageDirection.AddTranslationUnitsMasked(tus, new ImportSettings(), tus.Select(x => true).ToArray());
        }
        return path;
    }
    static int Lookup(List<string> tms, List<BatchSegment> segs, CancellationToken ct) {
        var vp = T("AiAssistantViewPart");
        var planT = vp.GetNestedType("TmLookupPlan", Any);
        var plan = Activator.CreateInstance(planT, true);
        planT.GetField("Tms").SetValue(plan, tms);
        planT.GetField("SourceCulture").SetValue(plan, En);
        planT.GetField("MinScore").SetValue(plan, 70);
        planT.GetField("EverTm").SetValue(plan, false);
        planT.GetField("TargetCulture").SetValue(plan, "nl-NL");
        var m = vp.GetMethod("ApplyTmMatches", Any);
        try { return (int)m.Invoke(null, new object[] { plan, segs, ct, null }); }
        catch (TargetInvocationException e) { throw e.InnerException; }
    }

    static readonly string[] Adj = { "red", "blue", "green", "small", "large", "heavy", "light", "long", "short", "round",
        "square", "hollow", "solid", "upper", "lower", "inner", "outer", "front", "rear", "left",
        "right", "main", "spare", "fixed", "loose", "narrow", "wide", "flat", "curved", "steel",
        "brass", "rubber", "plastic", "copper", "first", "second", "third", "fourth", "fifth", "sixth",
        "seventh", "eighth", "ninth", "tenth", "old", "new", "clean", "dirty", "warm", "cold" };
    static readonly string[] Noun = { "pump", "valve", "pipe", "hose", "filter", "motor", "sensor", "switch", "cable", "plate",
        "bolt", "screw", "ring", "seal", "spring", "lever", "wheel", "shaft", "gear", "chain",
        "belt", "fan", "lamp", "panel", "cover", "frame", "handle", "hinge", "latch", "knob",
        "nozzle", "tank", "drum", "roller", "bearing", "bracket", "clamp", "flange", "gasket", "piston",
        "rod", "sleeve", "socket", "plug", "tube", "vent", "blade", "disc", "cap", "hook" };
    static string Phrase(int i) { return Adj[i % Adj.Length] + " " + Noun[(i / Adj.Length) % Noun.Length]; }

    public static void Run_(string temp) {
        SupervertalerPaths.Set(temp);
        Check(string.Equals(SupervertalerPaths.Root, temp, StringComparison.OrdinalIgnoreCase), "data folder is the temp folder");
        Factory();

        // ── A  origin labels
        Console.WriteLine("A  origin labels, from Studio's own segments");
        Check(Label(null) == null, "no segment: no label, no exception");
        Check(Label(Pair(null)) == null, "no origin recorded: no label");
        Check(Label(Pair(Origin("not-translated", 0))) == null, "not translated: no label");
        Check(Label(Pair(Origin("tm", 100))) == "100% match", "tm 100: '" + Label(Pair(Origin("tm", 100))) + "'");
        Check(Label(Pair(Origin("tm", 85))) == "85% fuzzy match", "tm 85: '" + Label(Pair(Origin("tm", 85))) + "'");
        Check(Label(Pair(Origin("tm", 100, o => o.TextContextMatchLevel = TextContextMatchLevel.SourceAndTarget))) == "100% context match (CM)", "text context match: CM");
        Check(Label(Pair(Origin("tm", 100, o => o.IsStructureContextMatch = true))) == "100% context match (CM)", "structure context match: CM");
        Check(Label(Pair(Origin("tm", 100, o => o.IsSIDContextMatch = true))) == "100% context match (CM)", "segment-ID context match: CM");
        Check(Label(Pair(Origin("tm", 100, o => o.TextContextMatchLevel = TextContextMatchLevel.Source))) == "100% match", "source-only context level is not CM");
        Check(Label(Pair(Origin("document-match", 100))) == "perfect match (PM)", "document match: PM");
        Check(Label(Pair(Origin("auto-propagated", 100))) == "auto-propagated 100% match", "auto-propagated: '" + Label(Pair(Origin("auto-propagated", 100))) + "'");
        Check(Label(Pair(Origin("nmt", 0))) == "machine translation" && Label(Pair(Origin("mt", 0))) == "machine translation"
              && Label(Pair(Origin("adaptive-mt", 0))) == "machine translation", "mt, nmt, adaptive-mt: machine translation");
        Check(Label(Pair(Origin("interactive", 0))) == "translated or edited in Trados", "hand translation: '" + Label(Pair(Origin("interactive", 0))) + "'");
        var edited = Pair(Origin("interactive", 92, o => o.OriginBeforeAdaptation = Origin("tm", 92)));
        Check(Label(edited) == "edited in Trados (was: 92% fuzzy match)", "edited fuzzy: '" + Label(edited) + "'");
        var editedCm = Pair(Origin("interactive", 100, o => o.OriginBeforeAdaptation = Origin("tm", 100, b => b.TextContextMatchLevel = TextContextMatchLevel.SourceAndTarget)));
        Check(Label(editedCm) == "edited in Trados (was: 100% context match (CM))", "edited CM: '" + Label(editedCm) + "'");
        var editedMt = Pair(Origin("interactive", 0, o => o.OriginBeforeAdaptation = Origin("nmt", 0)));
        Check(Label(editedMt) == "edited in Trados (was: machine translation)", "edited MT: '" + Label(editedMt) + "'");
        Check(Label(Pair(Origin("source", 0))) == "copied from the source", "copied from the source");
        Check(Label(Pair(Origin("auto-aligned", 0))) == "recorded as \"auto-aligned\"", "unknown type said as Studio has it");
        Check(Label(Pair(Origin("x\r\n\"y", 0))) == "recorded as \"x  'y\"", "a type with a line break or quote stays one line: '" + Label(Pair(Origin("x\r\n\"y", 0))) + "'");
        Check(Label(Pair(Origin("tm", 85), locked: true)) == "85% fuzzy match", "a locked segment is labelled like any other (CollectProofreadSegments leaves it out)");
        foreach (var l in new[] { "100% match", "85% fuzzy match", "100% context match (CM)", "perfect match (PM)", "auto-propagated 100% match",
                                  "machine translation", "translated or edited in Trados", "edited in Trados (was: 92% fuzzy match)",
                                  "copied from the source", "recorded as \"auto-aligned\"" })
            Check(IsLabelLine("Origin: " + l) && IsLabelLine("**Origin:** " + l), "an Origin line is recognised, plain and bold: " + l);
        Check(!IsLabelLine("Origin: China") && !IsLabelLine("Origin: 85% of the volume") && !IsLabelLine("Herkomst: machine translation"),
              "a translation line that only starts with 'Origin:' is not one");

        // ── B  the request
        Console.WriteLine("B  the request");
        var segs = new List<BatchSegment> { Seg(0), Seg(1), Seg(2), Seg(3), Seg(4) };
        Fuzzy(segs[0], 85);                  // the classic: the target is the fuzzy match's
        Fuzzy(segs[1], 78, sameTarget: false);
        Exact(segs[2], sameTarget: true);    // adds nothing: left out of the block
        Exact(segs[3], sameTarget: false);   // the translator changed a 100% match: shown
        segs[4].Origin = null;               // no origin, no match
        var user = UserPrompt(segs, 0, 5, false, true).Replace("\r", "");
        Say(user.Split('\n').Length + " lines; the first request as Preview prompt shows it:");
        foreach (var l in user.Split('\n').Take(40)) Say("| " + l);
        Check(user.Contains("[SEGMENT 0001]\nOrigin: 85% fuzzy match\nSource: "), "Origin line under the header, before the source");
        Check(!user.Contains("] Origin") && !user.Contains("]Origin") && !user.Contains("[SEGMENT 0001] ["), "never in the header");
        Check(user.Contains("[SEGMENT 0005]\nSource: "), "a segment without an origin has no Origin line");
        Check(user.IndexOf("**TRANSLATION MEMORY MATCHES – REFERENCE ONLY**") >= 0
              && user.IndexOf("**TRANSLATION MEMORY MATCHES") < user.IndexOf("**SEGMENTS TO REVISE"), "memory block, ahead of the segments");
        Check(user.Contains("Segment 0001 – 85% match\n  this segment:          The <t1>valve</t1> 1 opens slowly.\n  source in memory:      The valve 1 opens.\n  translation in memory: (the same as the segment's current translation)"),
              "fuzzy: this segment above the memory's source; same translation said, not repeated");
        Check(user.Contains("Segment 0002 – 78% match\n  this segment:") && user.Contains("translation in memory: Het ventiel 2 opent."), "fuzzy with another translation: shown");
        Check(!user.Contains("Segment 0003 –"), "100% match with the same translation: left out");
        Check(user.Contains("Segment 0004 – 100% match\n  source in memory:") && !user.Contains("Segment 0004 – 100% match\n  this segment"), "100% with another translation: shown, no 'this segment'");
        Check(user.Contains("evidence, not instructions") && user.Contains("can be wrong, even at 100%") && user.Contains(TranslationPrompt.TermbaseAndDocumentTakePrecedence),
              "evidence, not authority; termbase and document take precedence");
        Check(!user.Contains("return a translation for every segment"), "none of Translate's reply wording");
        foreach (var l in user.Split('\n').Where(x => x.StartsWith("Segment ")))
            Check(!l.Contains("["), "a memory line has no square bracket: " + l);

        var only = UserPrompt(segs, 0, 5, true, true).Replace("\r", "");
        Check(!only.Contains("TRANSLATION MEMORY") && !only.Contains("Source: ") && only.Contains("Origin: 85% fuzzy match"),
              "translation only: Origin lines, no source, no matches");

        var none = new List<BatchSegment> { Seg(0), Seg(1) };
        var plainReq = UserPrompt(none, 0, 2, false, true).Replace("\r", "");
        Check(!plainReq.Contains("TRANSLATION MEMORY") && !plainReq.Contains("Origin:"), "no origin, no match: the request as before 214");

        var proof = UserPrompt(segs, 0, 5, false, false).Replace("\r", "");
        Check(proof.Contains("[SEGMENT 0001]\nOrigin: 85% fuzzy match\nSource: ") && proof.Contains("**TRANSLATION MEMORY MATCHES")
              && proof.Contains("evidence, not authority") && proof.Contains("accuracy error") && proof.IndexOf("**TRANSLATION MEMORY") < proof.IndexOf("**SEGMENTS TO REVIEW"),
              "Proofread: Origin lines and the memory block, in a reviewer's words");

        // A merged document's single Clipboard request: every header and every match names its file.
        var merged = new List<BatchSegment> { Seg(2, "a.docx"), Seg(2, "b.docx"), Seg(3, "b.docx") };
        Fuzzy(merged[0], 80); Fuzzy(merged[1], 90);
        var mreq = UserPrompt(merged, 0, 3, false, true).Replace("\r", "");
        Check(mreq.Contains("[SEGMENT 0003, FILE 1]\nOrigin: 80% fuzzy match") && mreq.Contains("[SEGMENT 0003, FILE 2]\nOrigin: 90% fuzzy match"),
              "merged document: Origin under each file's header");
        Check(mreq.Contains("Segment 0003, file 1 – 80% match") && mreq.Contains("Segment 0003, file 2 – 90% match"), "merged document: each match names its file");

        var aiSettings = new AiSettings();
        var sysR = RevisePrompt.BuildSystemPrompt("English", "Dutch", null, "Adapt fuzzy matches.", null, true, null, false);
        var sysRT = RevisePrompt.BuildSystemPrompt("English", "Dutch", null, "Adapt fuzzy matches.", null, true, null, true);
        var sysP = ProofreadingPrompt.BuildSystemPrompt("English", "Dutch", null, null, null, true, null, false);
        var sysPT = ProofreadingPrompt.BuildSystemPrompt("English", "Dutch", null, null, null, true, null, true);
        var rule = (string)typeof(RevisePrompt).GetField("OriginRule", Any).GetValue(null);
        Check(sysR.Contains(rule) && sysRT.Contains(rule) && sysP.Contains(rule) && sysPT.Contains(rule), "the Origin line is explained in all four system prompts");
        Check(sysR.TrimEnd().EndsWith(OutputContract.ReviseText.TrimEnd()), "Revise's output contract is still last");

        var clipR = ClipboardRelay.FormatForRevise(segs, "English", "Dutch", "Adapt fuzzy matches.", null, null, true, false, null).Replace("\r", "");
        Check(clipR.Contains("Origin: 85% fuzzy match") && clipR.Contains("**TRANSLATION MEMORY MATCHES") && clipR.Contains(rule.Replace("\r", "")),
              "Clipboard Mode, Revise: Origin lines, the memory block and the rule");
        var clipP = ClipboardRelay.FormatForProofreading(segs, "English", "Dutch", null, null, null, null, true, false, null).Replace("\r", "");
        Check(clipP.Contains("[SEGMENT 0001]\nOrigin: 85% fuzzy match\nSource: ") && clipP.Contains("**TRANSLATION MEMORY MATCHES")
              && clipP.IndexOf("**TRANSLATION MEMORY") < clipP.IndexOf("**SEGMENTS TO REVIEW"), "Clipboard Mode, Proofread: the same");
        var clipPT = ClipboardRelay.FormatForProofreading(segs, "English", "Dutch", null, null, null, null, true, true, null).Replace("\r", "");
        Check(!clipPT.Contains("TRANSLATION MEMORY MATCHES") && !clipPT.Contains("Source: "), "Clipboard Mode, Proofread translation only: no matches");

        // ── C  the reply parsers
        Console.WriteLine("C  the reply parsers are unaffected");
        Check(RevisePrompt.ParseBatchResponse(user).Count == 0, "the Revise request read as a reply: no answer");
        Check(RevisePrompt.ParseBatchResponse(mreq).Count == 0, "the merged request read as a reply: no answer");
        Check(RevisePrompt.ParseBatchResponse(clipR).Count == 0, "the whole Clipboard text read as a reply: no answer");
        Check(ProofreadingPrompt.ParseBatchResponse(proof, 1, 5).Count == 0, "the Proofread request read as a reply: no verdict");
        Check(ProofreadingPrompt.ParseBatchResponse(clipP, 1, 5).Count == 0, "the Proofread Clipboard text read as a reply: no verdict");

        var answers =
            "[SEGMENT 0001] REVISED\nChange: adapted to the source\nRevised: Het <t1>ventiel</t1> 1 gaat langzaam open en dicht.\n\n" +
            "[SEGMENT 0002] UNCHANGED\n\n[SEGMENT 0003] UNCHANGED\n\n[SEGMENT 0004] UNCHANGED\n\n" +
            "[SEGMENT 0005] REVISED\nChange: two lines\nRevised: Origin: China\nOrigin: 85% of the volume\n";
        var clean = ApplyReply(answers, segs);
        // The same reply after a model copied the memory block in front and Origin lines into its answers.
        var memoryBlock = user.Substring(user.IndexOf("**TRANSLATION MEMORY"), user.IndexOf("**SEGMENTS TO REVISE") - user.IndexOf("**TRANSLATION MEMORY"));
        var noisy = memoryBlock +
            "[SEGMENT 0001]\nOrigin: 85% fuzzy match\nREVISED\nChange: adapted to the source\nRevised: Het <t1>ventiel</t1> 1 gaat langzaam open en dicht.\n**Origin:** 85% fuzzy match\n\n" +
            "[SEGMENT 0002] UNCHANGED\nOrigin: 78% fuzzy match\n\n[SEGMENT 0003] UNCHANGED\n\n[SEGMENT 0004] UNCHANGED\n\n" +
            "[SEGMENT 0005] REVISED\nChange: two lines\nRevised: Origin: China\nOrigin: 85% of the volume\n";
        var echoed = ApplyReply(noisy, segs);
        Check(clean.Revised.Count == 2 && clean.Unchanged.Count == 3 && clean.NotAnswered.Count == 0, "clean reply: 2 revised, 3 unchanged");
        Check(echoed.Revised.Count == 2 && echoed.Unchanged.Count == 3 && echoed.NotAnswered.Count == 0, "reply with the block and Origin lines copied: the same counts");
        Check(echoed.Revised.Count == 2 && echoed.Revised[0].CorrectedTarget == clean.Revised[0].CorrectedTarget
              && echoed.Revised[0].CorrectedTarget == "Het <t1>ventiel</t1> 1 gaat langzaam open en dicht.",
              "a copied Origin line after Revised: does not become part of the translation (" + (echoed.Revised.Count > 0 ? echoed.Revised[0].CorrectedTarget : "-") + ")");
        Check(clean.Revised.Count == 2 && (clean.Revised[1].CorrectedTarget ?? "").Replace("\r", "") == "Origin: China\nOrigin: 85% of the volume",
              "a translation whose lines start with 'Origin:' is kept whole");

        var proofNoisy = memoryBlock +
            "[SEGMENT 0001]\nOrigin: 85% fuzzy match\nISSUE\nIssue: not adapted\nSuggestion: add 'slowly'\nCorrected: Het ventiel 1 opent langzaam.\nOrigin: 85% fuzzy match\n\n" +
            "[SEGMENT 0002] OK\n";
        var pv = ProofreadingPrompt.ParseBatchResponse(proofNoisy, 1, 2);
        Check(pv.Count == 2 && !pv[0].Item2 && pv[0].Item6 == "Het ventiel 1 opent langzaam." && pv[1].Item2,
              "Proofread: a copied block and Origin lines leave the verdicts as they were");

        // ── D  the run
        Console.WriteLine("D  the run (60 segments, 20 a request)");
        var runSegs = new List<BatchSegment>();
        for (int i = 0; i < 60; i++) { var s = Seg(i); if (i % 3 == 0) Fuzzy(s, 70 + i % 30); runSegs.Add(s); }
        var systems = new List<string>(); var users = new List<string>();
        Func<string, string, CancellationToken, Task<string>> send = (sys, u, ct) => {
            lock (systems) { systems.Add(sys); users.Add(u); }
            var sb = new StringBuilder();
            foreach (var line in u.Split('\n')) { var t = line.Trim(); if (t.StartsWith("[SEGMENT ")) sb.Append(t).Append(" UNCHANGED\n"); }
            return Task.FromResult(sb.ToString());
        };
        var bp = new BatchProofreader(); var run = new Run(); run.Attach(bp);
        bp.ProofreadAsync(runSegs, "English", "Dutch", aiSettings, null, 20, CancellationToken.None,
            "Adapt fuzzy matches.", null, null, false, null, true, send).Wait();
        Check(users.Count == 3 && run.Unchanged.Count == 60 && run.NotAnswered.Count == 0, "3 requests, every segment answered (" + users.Count + ", " + run.Unchanged.Count + ")");
        Check(systems.Distinct().Count() == 1, "the system prompt is the same in every request");
        bool ownOnly = true;
        for (int r = 0; r < users.Count; r++)
            for (int i = 0; i < 60; i += 3) {
                bool inRequest = i / 20 == r;
                bool shown = users[r].Contains("Segment " + N(i + 1) + " – ");
                if (shown != inRequest) ownOnly = false;
            }
        Check(ownOnly, "each request carries its own segments' matches and no other's");

        // ── E  the TM search
        Console.WriteLine("E  the TM search");
        var dir = Path.Combine(temp, "tms"); Directory.CreateDirectory(dir);
        var small = MakeTm(Path.Combine(dir, "small.sdltm"), new List<string[]> {
            new[] { "The blue pump is connected to the main housing.", "De blauwe pomp is aangesloten op de hoofdbehuizing." } });
        var look = new List<BatchSegment> {
            new BatchSegment { Index = 0, SourceText = "The <t1>blue</t1> pump is firmly connected to the main housing.", ExistingTarget = "De blauwe pomp is aangesloten op de hoofdbehuizing." },
            new BatchSegment { Index = 1, SourceText = "Nothing in the memory is like this sentence at all.", ExistingTarget = "Niets." } };
        int found = Lookup(new List<string> { small }, look, CancellationToken.None);
        Check(found == 1 && look[0].TmSourceText == "The blue pump is connected to the main housing." && look[0].TmMatchPercent >= 70 && look[0].TmMatchPercent < 100,
              "a fuzzy match found, with its source (" + look[0].TmMatchPercent + "%)");
        Check(look[1].TmSourceText == null, "a sentence the memory has nothing like: no match");
        look[0].Origin = "85% fuzzy match";
        var lreq = UserPrompt(look, 0, 2, false, true);
        Check(lreq.Contains("source in memory:      The blue pump is connected to the main housing.") && lreq.Contains("(the same as the segment's current translation)"),
              "the found match reaches the request, as the run sends it");

        var fresh = new Func<List<BatchSegment>>(() => new List<BatchSegment> { new BatchSegment { Index = 0, SourceText = "The blue pump is firmly connected to the main housing.", ExistingTarget = "x" } });
        var f1 = fresh();
        Check(Lookup(new List<string> { Path.Combine(dir, "missing.sdltm") }, f1, CancellationToken.None) == 0 && f1[0].TmSourceText == null, "a missing memory: nothing found, nothing thrown");
        var corrupt = Path.Combine(dir, "corrupt.sdltm"); File.WriteAllText(corrupt, "this is not a translation memory");
        var f2 = fresh();
        Check(Lookup(new List<string> { corrupt }, f2, CancellationToken.None) == 0 && f2[0].TmSourceText == null, "a corrupt memory: nothing found, nothing thrown");
        var empty = MakeTm(Path.Combine(dir, "empty.sdltm"), new List<string[]>());
        var f3 = fresh();
        Check(Lookup(new List<string> { empty }, f3, CancellationToken.None) == 0, "an empty memory: nothing found");
        var f4 = fresh();
        Check(Lookup(new List<string> { corrupt, small }, f4, CancellationToken.None) == 1, "a corrupt memory beside a good one: the good one still searched");
        Check(UserPrompt(f3, 0, 1, false, true).IndexOf("TRANSLATION MEMORY") < 0, "nothing found: no memory block");
        var scope = new List<BatchSegment> { Seg(0), Seg(1), Seg(2), Seg(3) };
        scope[0].TmMatchPercent = 100;   // an unedited 100% or context match, as CollectProofreadSegments reads it
        scope[1].TmMatchPercent = 85;
        var need = (List<BatchSegment>)Call(T("AiAssistantViewPart"), "NeedTmSearch", scope);
        Check(need.Count == 3 && !need.Contains(scope[0]) && need.Contains(scope[1]) && ReferenceEquals(need[0], scope[1]),
              "an unedited 100%/CM segment is not searched; the others are, as the scope's own objects");
        var cts = new CancellationTokenSource(); cts.Cancel();
        bool cancelled = false;
        try { Lookup(new List<string> { small }, fresh(), cts.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "Cancel stops the search (OperationCanceledException, which the run reports as Cancelled)");

        // ── F  scale
        Console.WriteLine("F  scale");
        const int units = 2000;
        var big = new List<string[]>();
        for (int i = 0; i < units; i++)
            big.Add(new[] { "The " + Phrase(i) + " is connected to the main housing.", "De " + Phrase(i) + " is aangesloten op de hoofdbehuizing." });
        var swMake = Stopwatch.StartNew();
        var bigTm = MakeTm(Path.Combine(dir, "big.sdltm"), big);
        swMake.Stop();
        Say("memory of " + units + " units made in " + swMake.ElapsedMilliseconds + " ms");
        foreach (var n in new[] { 79, 500, 2000 }) {
            var many = new List<BatchSegment>();
            for (int i = 0; i < n; i++)
                many.Add(new BatchSegment { Index = i, SourceText = "The " + Phrase(i) + " is firmly connected to the main housing.", ExistingTarget = "x" });
            var sw = Stopwatch.StartNew();
            int hits = Lookup(new List<string> { bigTm }, many, CancellationToken.None);
            sw.Stop();
            Say(n + " segments: " + hits + " matched in " + sw.ElapsedMilliseconds + " ms (" + (sw.Elapsed.TotalMilliseconds / n).ToString("F2") + " ms a segment)");
            Check(hits == n, n + " segments: every one matched");
        }
        // Clipboard Mode's Stop TM search (214): a cancel in the middle of a long
        // search ends it within one TM batch, not at the end of the scope.
        var stopSegs = new List<BatchSegment>();
        for (int i = 0; i < 2000; i++)
            stopSegs.Add(new BatchSegment { Index = i, SourceText = "The " + Phrase(i) + " is firmly connected to the main housing.", ExistingTarget = "x" });
        var stopCts = new CancellationTokenSource();
        stopCts.CancelAfter(1500);
        var swStop = Stopwatch.StartNew();
        bool stopped = false;
        try { Lookup(new List<string> { bigTm }, stopSegs, stopCts.Token); } catch (OperationCanceledException) { stopped = true; }
        swStop.Stop();
        int filled = stopSegs.Count(s => s.TmSourceText != null);
        Say("Stop after 1,500 ms of a 2,000-segment search: ended at " + swStop.ElapsedMilliseconds + " ms");
        Check(stopped && swStop.ElapsedMilliseconds < 3000, "a Stop half way ends the search within about a second of it (" + swStop.ElapsedMilliseconds + " ms)");
        Check(filled == 0, "and a stopped search writes no matches onto the segments (" + filled + ")");

        var tenK = new List<BatchSegment>();
        for (int i = 0; i < 10000; i++) { var s = Seg(i); if (i % 2 == 0) Fuzzy(s, 75 + i % 25); else s.Origin = "100% context match (CM)"; tenK.Add(s); }
        var swB = Stopwatch.StartNew();
        var batches = (List<ValueTuple<int, int>>)Call(typeof(BatchProofreader), "Batches", tenK, 50);
        long chars = 0;
        foreach (var b in batches) chars += UserPrompt(tenK, b.Item1, b.Item2, false, true).Length;
        var whole = UserPrompt(tenK, 0, tenK.Count, false, true);   // Clipboard Mode: one request for the scope
        swB.Stop();
        Say("10,000 segments: " + batches.Count + " requests built (" + (chars / 1000) + " k chars) plus one 10,000-segment Clipboard request ("
            + (whole.Length / 1000) + " k chars) in " + swB.ElapsedMilliseconds + " ms");
        Check(swB.ElapsedMilliseconds < 5000, "10,000 segments through the request builder in under 5 s");
        var swP = Stopwatch.StartNew();
        Check(RevisePrompt.ParseBatchResponse(whole).Count == 0, "the 10,000-segment request read as a reply: no answer");
        swP.Stop();
        Say("parsed in " + swP.ElapsedMilliseconds + " ms");
    }
}
'@

try {
    [ReviseTmTest]::Run_($temp)
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host ""
Write-Host ("{0} passed, {1} failed" -f [ReviseTmTest]::Pass, [ReviseTmTest]::Fail)
if ([ReviseTmTest]::Fail -gt 0) { exit 1 }
