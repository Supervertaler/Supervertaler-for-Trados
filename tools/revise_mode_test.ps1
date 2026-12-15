# Batch Operations, Revise mode (213) - checked against the built plugin DLL,
# outside Studio, with the real BatchProofreader run loop. The AI is replaced by
# the run's test hook (ProofreadAsync's `send`), so no request leaves the machine.
#
#   A  the reply parser: plain, bold, verdict on the next line, synonyms, CR LF,
#      a multi-line Revised text, prose around the answers
#   B  one reply read onto its segments: unchanged, revised, identical text,
#      REVISED with no text, a repeated number, a number not in the request
#   C  failure: a reply missing segments -> those are "not answered", never unchanged
#   D  failure: a malformed reply (prose, no [SEGMENT] lines) -> all not answered
#   E  failure: damaged tags -> the proposal is shown, but Apply's check refuses it
#   F  failure: an API error in one request -> that request's segments not answered,
#      the others still revised; the run goes on
#   G  failure: cancel half way -> stops, no events for segments never sent
#   H  scale: 1,000 segments through the run (50 requests), every one answered once;
#      10,000 segments through the parser
#   I  the prompt: the custom prompt is the task, the Revise contract is last,
#      translation-only sends no source and no termbase; a prompt still holding the
#      Default Revise Prompt's example text is refused
#   J  the saved report keeps Revise and the not-answered list; the comment label
#      is "AI revision", apart from the proofreader's
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\revise_mode_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\revise_mode_test.ps1
#
# Everything is written under a data folder in %TEMP% (SupervertalerPaths.Set),
# deleted afterwards. Every segment text is invented.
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

$temp = Join-Path $env:TEMP ("sv-revise-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null

Add-Type -AssemblyName System.Windows.Forms
[void][Reflection.Assembly]::LoadFrom($Dll)
Add-Type -ReferencedAssemblies @('System.Windows.Forms', 'System.Drawing', 'System.Runtime.Serialization', $Dll) -TypeDefinition @"
using System; using System.IO; using System.Linq; using System.Reflection; using System.Collections.Generic;
using System.Threading; using System.Threading.Tasks; using System.Text; using System.Diagnostics;
using Supervertaler.Core; using Supervertaler.Core.Models;
using Supervertaler.Trados.Core; using Supervertaler.Trados.Models; using Supervertaler.Trados.Settings;

public static class ReviseModeTest {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }

    public static int Pass, Fail;
    static void Check(bool ok, string what) {
        if (ok) { Pass++; Console.WriteLine("  ok   " + what); } else { Fail++; Console.WriteLine("  FAIL " + what); }
    }

    static Assembly Plugin { get { return typeof(BatchProofreader).Assembly; } }
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static List<BatchSegment> Segs(int n) {
        var list = new List<BatchSegment>();
        for (int i = 0; i < n; i++)
            list.Add(new BatchSegment { Index = i, Number = (i + 1).ToString(),
                SourceText = "Source " + (i + 1) + ".", ExistingTarget = "Vous avez le segment " + (i + 1) + ".",
                SegmentPairRef = new[] { "pu" + i, "s" + i } });
        return list;
    }
    static string N(int n) { return n.ToString("D4"); }

    // What the run reports, collected from its events.
    class Run {
        public List<ProofreadingIssue> Revised = new List<ProofreadingIssue>();
        public List<ProofreadingIssue> Unchanged = new List<ProofreadingIssue>();
        public List<ProofreadingIssue> NotAnswered = new List<ProofreadingIssue>();
        public Dictionary<int, int> EventsPerSegment = new Dictionary<int, int>();
        public ProofreadCompletedEventArgs Done;
        public void Attach(BatchProofreader bp) {
            bp.SegmentProofread += (s, e) => {
                int c; EventsPerSegment.TryGetValue(e.Issue.SegmentIndex, out c); EventsPerSegment[e.Issue.SegmentIndex] = c + 1;
                if (e.NoVerdict) NotAnswered.Add(e.Issue);
                else if (e.Issue.IsOk) Unchanged.Add(e.Issue);
                else Revised.Add(e.Issue);
            };
            bp.Completed += (s, e) => { Done = e; };
        }
    }

    static Run Apply(string reply, List<BatchSegment> segs, int start, int end) {
        var bp = new BatchProofreader();
        var run = new Run(); run.Attach(bp);
        Plugin.GetType("Supervertaler.Trados.Core.BatchProofreader").GetMethod("ApplyReviseReply", Any)
            .Invoke(bp, new object[] { reply, segs, start, end });
        return run;
    }

    static Run RunAsync(List<BatchSegment> segs, int batchSize, Func<string, string, CancellationToken, Task<string>> send,
                        CancellationTokenSource cts, bool targetOnly) {
        var bp = new BatchProofreader();
        var run = new Run(); run.Attach(bp);
        bp.ProofreadAsync(segs, "French", "French", new AiSettings(), null, batchSize, cts.Token,
            "Change vous to tu.", null, null, targetOnly, null, true, send).Wait();
        return run;
    }

    // A reply that answers every segment of the request it is given: the even
    // numbers revised, the odd ones unchanged.
    static string Answer(string user) {
        var sb = new StringBuilder();
        foreach (var line in user.Split('\n')) {
            var t = line.Trim();
            if (!t.StartsWith("[SEGMENT ")) continue;
            int n = int.Parse(t.Substring(9, 4));
            if (n % 2 == 0)
                sb.Append("[SEGMENT ").Append(N(n)).Append("] REVISED\nChange: vous to tu\nRevised: Tu as le segment ").Append(n).Append(".\n\n");
            else
                sb.Append("[SEGMENT ").Append(N(n)).Append("] UNCHANGED\n\n");
        }
        return sb.ToString();
    }

    public static void Run_(string temp) {
        SupervertalerPaths.Set(temp);
        Check(string.Equals(SupervertalerPaths.Root, temp, StringComparison.OrdinalIgnoreCase), "data folder is the temp folder");

        // ── A  the parser
        Console.WriteLine("A  the reply parser");
        var a = RevisePrompt.ParseBatchResponse(
            "Here are my answers.\r\n\r\n" +
            "[SEGMENT 0001] UNCHANGED\r\n" +
            "**[SEGMENT 0002]** REVISED\r\nChange: vous to tu\r\nRevised: Tu as le segment 2.\r\n\r\n" +
            "[SEGMENT 0003]\r\nREVISED\r\nChange: two lines\r\nRevised: Ligne un\r\nligne deux\r\n" +
            "[SEGMENT 0004] NO CHANGE\r\n" +
            "[SEGMENT 0005] CHANGED\r\nRevised: Tu as cinq.\r\n" +
            "That is all.");
        Check(a.Count == 5, "five answers read (" + a.Count + ")");
        Func<int, RevisePrompt.Answer> A = n => a.FirstOrDefault(x => x.Number == n);
        Check(A(1) != null && !A(1).Revised, "plain UNCHANGED");
        Check(A(2) != null && A(2).Revised && A(2).Text == "Tu as le segment 2." && A(2).Change == "vous to tu", "bold header, CR LF, Change and Revised read");
        Check(A(3) != null && A(3).Revised && A(3).Text == "Ligne un\nligne deux", "verdict on the next line; a Revised text over two lines keeps its line break");
        Check(A(4) != null && !A(4).Revised, "NO CHANGE reads as unchanged");
        Check(A(5) != null && A(5).Revised && A(5).Text.StartsWith("Tu as cinq.") && A(5).Change == null, "CHANGED reads as revised; no Change line is null");
        // Prose straight after the last Revised line cannot be told from a
        // translation's second line, so the reader does not guess: it keeps it,
        // and Apply refuses the result because it adds a line break the target
        // does not have. A proposal that cannot be applied, never a silent cut.
        var prob = Plugin.GetType("Supervertaler.Trados.Core.ProofreadCorrection").GetMethod("Problem", Any);
        Check(A(5).Text == "Tu as cinq.\nThat is all." &&
              prob.Invoke(null, new object[] { "Five.", "Vous avez cinq.", A(5).Text }) != null,
              "closing prose glued to the last Revised text: kept, and Apply refuses it");

        // ── B  one reply onto its segments
        Console.WriteLine("B  a reply read onto its segments");
        var segs = Segs(6);
        var r = Apply(
            "[SEGMENT 0001] UNCHANGED\n" +
            "[SEGMENT 0002] REVISED\nChange: vous to tu\nRevised: Tu as le segment 2.\n" +
            "[SEGMENT 0003] REVISED\nChange: nothing really\nRevised: Vous avez le segment 3.\n" +
            "[SEGMENT 0004] REVISED\nChange: forgot the text\n" +
            "[SEGMENT 0005] REVISED\nRevised: first try\n[SEGMENT 0005] REVISED\nChange: second\nRevised: Tu as le segment 5.\n" +
            "[SEGMENT 0006] UNCHANGED\n" +
            "[SEGMENT 0099] REVISED\nRevised: not in the request\n", segs, 0, 6);
        Check(r.Revised.Count == 2 && r.Revised.Any(i => i.SegmentNumber == 2) && r.Revised.Any(i => i.SegmentNumber == 5), "segments 2 and 5 revised");
        Check(r.Revised.First(i => i.SegmentNumber == 2).CorrectedTarget == "Tu as le segment 2." &&
              r.Revised.First(i => i.SegmentNumber == 2).IssueDescription == "vous to tu", "the proposal carries the revised text and the reason");
        Check(r.Revised.First(i => i.SegmentNumber == 5).CorrectedTarget == "Tu as le segment 5.", "a repeated number: the last answer stands");
        Check(r.Unchanged.Any(i => i.SegmentNumber == 3), "REVISED with the target's own text counts as unchanged");
        Check(r.NotAnswered.Count == 1 && r.NotAnswered[0].SegmentNumber == 4, "REVISED with no text is not answered");
        Check(r.EventsPerSegment.Count == 6 && r.EventsPerSegment.Values.All(c => c == 1), "one event per segment; segment 99 is ignored");
        Check(r.Revised.All(i => i.ParagraphUnitId != null && i.SegmentId != null), "each proposal names its segment for Apply");

        // ── C  missing segments
        Console.WriteLine("C  a reply missing segments");
        r = Apply("[SEGMENT 0001] UNCHANGED\n[SEGMENT 0003] UNCHANGED\n", Segs(4), 0, 4);
        Check(r.Unchanged.Count == 2 && r.NotAnswered.Count == 2, "2 unchanged, 2 not answered (" + r.Unchanged.Count + "/" + r.NotAnswered.Count + ")");
        Check(r.NotAnswered.All(i => i.CorrectedTarget == null), "nothing to apply for a segment not answered");

        // ── D  malformed reply
        Console.WriteLine("D  a malformed reply");
        r = Apply("Sure! I changed vous to tu everywhere: Tu as le segment 1. Tu as le segment 2.", Segs(3), 0, 3);
        Check(r.NotAnswered.Count == 3 && r.Revised.Count == 0 && r.Unchanged.Count == 0, "every segment not answered, none called unchanged");
        r = Apply("", Segs(3), 0, 3);
        Check(r.NotAnswered.Count == 3, "an empty reply: every segment not answered");
        r = Apply("[SEGMENT 00x1] REVISED\nRevised: ?\n[SEGMENT 0002] UNCHANGED", Segs(3), 0, 3);
        Check(r.Unchanged.Count == 1 && r.NotAnswered.Count == 2, "an unreadable header is skipped, the rest still read");

        // ── E  damaged tags
        Console.WriteLine("E  damaged tags");
        var tagged = new List<BatchSegment> { new BatchSegment { Index = 0, SourceText = "Press <t1>Start</t1>.",
            ExistingTarget = "Appuyez sur <t1>Start</t1>.", SegmentPairRef = new[] { "pu", "s" } } };
        var problem = Plugin.GetType("Supervertaler.Trados.Core.ProofreadCorrection").GetMethod("Problem", Any);
        r = Apply("[SEGMENT 0001] REVISED\nChange: imperative\nRevised: Appuie sur Start.", tagged, 0, 1);
        Check(r.Revised.Count == 1, "a revision that lost its tags is still shown as a proposal");
        var why = (string)problem.Invoke(null, new object[] { tagged[0].SourceText, tagged[0].ExistingTarget, r.Revised[0].CorrectedTarget });
        Check(why != null && why.IndexOf("t1", StringComparison.Ordinal) >= 0, "Apply's check refuses it, naming the tag (" + why + ")");
        r = Apply("[SEGMENT 0001] REVISED\nChange: imperative\nRevised: Appuie sur <t1>Start</t1>.", tagged, 0, 1);
        why = (string)problem.Invoke(null, new object[] { tagged[0].SourceText, tagged[0].ExistingTarget, r.Revised[0].CorrectedTarget });
        Check(why == null, "with its tags kept it can be applied");

        // ── F  API error in one request
        Console.WriteLine("F  an API error in one request");
        int calls = 0;
        var cts = new CancellationTokenSource();
        var run = RunAsync(Segs(60), 20, (sys, user, ct) => {
            calls++;
            if (calls == 2) throw new InvalidOperationException("HTTP 500 from the provider");
            return Task.FromResult(Answer(user));
        }, cts, false);
        Check(calls == 3, "the run goes on after the failed request (" + calls + " requests)");
        Check(run.NotAnswered.Count == 20 && run.NotAnswered.All(i => i.SegmentNumber > 20 && i.SegmentNumber <= 40), "the failed request's 20 segments are not answered");
        Check(run.Revised.Count == 20 && run.Unchanged.Count == 20, "the other 40: 20 revised, 20 unchanged");
        Check(run.Done != null && run.Done.NotAnsweredCount == 20 && run.Done.IssueCount == 20 && run.Done.OkCount == 20 && run.Done.TotalChecked == 60, "the totals say so");
        Check(!run.Done.Cancelled, "not reported as cancelled");

        // ── G  cancel half way
        Console.WriteLine("G  cancel half way");
        calls = 0;
        cts = new CancellationTokenSource();
        var cts2 = cts;
        run = RunAsync(Segs(100), 20, (sys, user, ct) => {
            calls++;
            if (calls == 3) { cts2.Cancel(); ct.ThrowIfCancellationRequested(); }
            return Task.FromResult(Answer(user));
        }, cts, false);
        Check(calls == 3, "no request after the cancel (" + calls + ")");
        Check(run.Done != null && run.Done.Cancelled, "reported as cancelled");
        Check(run.EventsPerSegment.Count == 40 && run.Revised.Count + run.Unchanged.Count == 40, "the two finished requests' 40 segments are reported, nothing else");
        Check(run.NotAnswered.Count == 0, "the request cut off by the cancel is not listed as not answered");

        // ── H  scale
        Console.WriteLine("H  scale");
        var big = Segs(1000);
        calls = 0;
        var sw = Stopwatch.StartNew();
        run = RunAsync(big, 20, (sys, user, ct) => { calls++; return Task.FromResult(Answer(user)); }, new CancellationTokenSource(), false);
        sw.Stop();
        Check(calls == 50, "1,000 segments in 50 requests of 20 (" + calls + ")");
        Check(run.EventsPerSegment.Count == 1000 && run.EventsPerSegment.Values.All(c => c == 1), "every segment answered exactly once");
        Check(run.Revised.Count == 500 && run.Unchanged.Count == 500 && run.NotAnswered.Count == 0, "500 revised, 500 unchanged");
        Check(sw.ElapsedMilliseconds < 5000, "the run's own work takes " + sw.ElapsedMilliseconds + " ms (under 5 s)");
        var huge = new StringBuilder();
        for (int i = 1; i <= 10000; i++) huge.Append("[SEGMENT ").Append(i.ToString("D5")).Append("] REVISED\nChange: x\nRevised: Tu as ").Append(i).Append(".\n");
        sw = Stopwatch.StartNew();
        var parsed = RevisePrompt.ParseBatchResponse(huge.ToString());
        sw.Stop();
        Check(parsed.Count == 10000, "10,000 answers parsed (" + parsed.Count + ")");
        Check(sw.ElapsedMilliseconds < 2000, "in " + sw.ElapsedMilliseconds + " ms (under 2 s)");

        // ── I  the prompt
        Console.WriteLine("I  the prompt");
        string seenSys = null, seenUser = null;
        RunAsync(Segs(2), 20, (sys, user, ct) => { seenSys = sys; seenUser = user; return Task.FromResult(Answer(user)); }, new CancellationTokenSource(), false);
        Check(seenSys != null && seenSys.IndexOf("Change vous to tu.", StringComparison.Ordinal) >= 0, "the custom prompt is sent");
        Check(seenSys.TrimEnd().EndsWith(OutputContract.ReviseText.TrimEnd(), StringComparison.Ordinal), "the Revise contract closes the system prompt");
        Check(seenSys.IndexOf("proofread", StringComparison.OrdinalIgnoreCase) < 0 || seenSys.IndexOf("not a proofread", StringComparison.OrdinalIgnoreCase) >= 0
              || seenSys.IndexOf("proofreader", StringComparison.OrdinalIgnoreCase) < 0, "no proofreader persona");
        Check(seenUser.IndexOf("Source: Source 1.", StringComparison.Ordinal) >= 0 && seenUser.IndexOf("Target: Vous avez le segment 1.", StringComparison.Ordinal) >= 0, "source and target sent");
        var terms = new List<TermEntry> { new TermEntry { SourceTerm = "widget", TargetTerm = "module" } };
        var sysTO = RevisePrompt.BuildSystemPrompt("English", "French", terms, "Change vous to tu.", null, true, null, true);
        var sysFull = RevisePrompt.BuildSystemPrompt("English", "French", terms, "Change vous to tu.", null, true, null, false);
        Check(sysFull.IndexOf("widget", StringComparison.Ordinal) >= 0 && sysTO.IndexOf("widget", StringComparison.Ordinal) < 0, "the termbase is sent, except translation-only");
        Check(sysTO.TrimEnd().EndsWith(OutputContract.ReviseTargetOnlyText.TrimEnd(), StringComparison.Ordinal), "translation-only ends with its own contract");
        RunAsync(Segs(2), 20, (sys, user, ct) => { seenUser = user; return Task.FromResult(Answer(user)); }, new CancellationTokenSource(), true);
        Check(seenUser.IndexOf("Source:", StringComparison.Ordinal) < 0, "translation-only sends no source");
        var vp = Plugin.GetType("Supervertaler.Trados.AiAssistantViewPart");
        var refuse = vp.GetMethod("RevisePromptProblem", Any);
        var defs = (List<PromptTemplate>)typeof(PromptLibrary).GetMethod("GetDefaultPromptDefinitions", Any).Invoke(new PromptLibrary(), null);
        var defaultRevise = defs.First(d => d.Name == PromptLibrary.DefaultRevisePromptName);
        Check(refuse.Invoke(null, new object[] { defaultRevise.Content }) != null, "the Default Revise Prompt as shipped is refused (example text still in it)");
        Check(refuse.Invoke(null, new object[] { "" }) != null, "no prompt is refused");
        Check(refuse.Invoke(null, new object[] { "Use tu instead of vous." }) == null, "a prompt that describes a change is accepted");

        // ── J  saved report and comment label
        Console.WriteLine("J  saved report, comment label");
        var report = new ProofreadingReport { Revise = true, TotalSegmentsChecked = 3 };
        report.NotAnswered.Add("4"); report.NotAnswered.Add("9");
        report.Issues.Add(new ProofreadingIssue { SegmentIndex = 1, SegmentNumber = 2, IsOk = false, IssueDescription = "vous to tu",
            TargetText = "Vous avez.", CorrectedTarget = "Tu as.", ParagraphUnitId = "pu", SegmentId = "s" });
        Check(ProofreadingReportWriter.TrySaveState(report), "report state saved");
        var back = ProofreadingReportWriter.TryLoadState();
        Check(back != null && back.Revise && back.NotAnswered.Count == 2 && back.NotAnswered[1] == "9", "read back: Revise, and the not-answered list");
        var md = ProofreadingReportWriter.ToMarkdown(report, "Acme.docx", "en", "fr");
        Check(md.StartsWith("# Revision report") && md.Contains("**Revised:** Tu as.") && md.Contains("Not answered (not revised): 4, 9"), "the saved Markdown reads as a revision");
        Check(ProofreadingReportWriter.DefaultFileName(report, "Acme.docx").EndsWith(" revision.md"), "file name ends in 'revision.md'");
        var comment = Plugin.GetType("Supervertaler.Trados.Core.ProofreadFindingComment");
        var text = (string)comment.GetMethod("Text", Any).Invoke(null, new object[] { report.Issues[0], "Model X", true, true });
        Check(text == "AI revision (Model X): vous to tu", "comment: " + text);
        var already = comment.GetMethod("AlreadyOn", Any);
        Check(!(bool)already.Invoke(null, new object[] { new[] { "AI proofreader (Model X): spelling" }, text, true }), "a proofreader's comment does not stop a revision's");
        Check((bool)already.Invoke(null, new object[] { new[] { "AI revision: something else" }, text, true }), "a revision comment already there does");

        // ── K  the mode switch, in a window placed off-screen
        Console.WriteLine("K  the mode switch");
        var ctlT = Plugin.GetType("Supervertaler.Trados.Controls.BatchTranslateControl");
        var ctl = (System.Windows.Forms.Control)Activator.CreateInstance(ctlT);
        var form = new System.Windows.Forms.Form { StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-9000, -9000), ShowInTaskbar = false, ClientSize = new System.Drawing.Size(460, 640) };
        ctl.Dock = System.Windows.Forms.DockStyle.Fill; form.Controls.Add(ctl); form.Show(); System.Windows.Forms.Application.DoEvents();
        Func<string, object> F = name => ctlT.GetField(name, Any).GetValue(ctl);
        Func<object> Mode = () => ctlT.GetProperty("CurrentMode").GetValue(ctl, null);
        Func<string> Button = () => ((System.Windows.Forms.Control)F("_btnTranslate")).Text;
        ((System.Windows.Forms.RadioButton)F("_rbRevise")).Checked = true; System.Windows.Forms.Application.DoEvents();
        Check(Mode().ToString() == "Revise" && Button().EndsWith("Revise"), "Revise ticked: mode Revise, button 'Revise'");
        Check(ctlT.GetMethod("GetSelectedProofreadScope").Invoke(ctl, null).ToString() == "TranslatedAndConfirmed", "Revise starts on Translated + approved/signed-off");
        Check(((System.Windows.Forms.Control)F("_chkTargetOnly")).Visible && ((System.Windows.Forms.Control)F("_chkAddComments")).Visible
              && ((System.Windows.Forms.Control)F("_chkSendTmMatches")).Visible
              && ((System.Windows.Forms.Control)F("_chkSendTmMatches")).Enabled, "translation-only, comments and TM matches shown (TM from 214)");
        ((System.Windows.Forms.CheckBox)F("_chkTargetOnly")).Checked = true;
        Check((bool)ctlT.GetProperty("TargetOnly").GetValue(ctl, null), "translation-only applies in Revise");
        Check(!((System.Windows.Forms.Control)F("_chkSendTmMatches")).Enabled, "translation-only greys out TM matches");
        ((System.Windows.Forms.RadioButton)F("_rbProofread")).Checked = true; System.Windows.Forms.Application.DoEvents();
        Check(Mode().ToString() == "Proofread" && Button().EndsWith("Proofread"), "Revise -> Proofread: mode and button follow");
        Check(((System.Windows.Forms.CheckBox)F("_chkAddComments")).Text == "Also add issues as Trados comments", "the comments box reads as Proofread's again");
        ((System.Windows.Forms.RadioButton)F("_rbRevise")).Checked = true; System.Windows.Forms.Application.DoEvents();
        ((System.Windows.Forms.RadioButton)F("_rbTranslate")).Checked = true; System.Windows.Forms.Application.DoEvents();
        Check(Mode().ToString() == "Translate" && Button().EndsWith("Translate") && !(bool)ctlT.GetProperty("TargetOnly").GetValue(ctl, null),
              "Revise -> Translate: mode, button, and translation-only off");
        form.Dispose();
    }
}
"@

[ReviseModeTest]::Install([string[]]@((Split-Path $Dll), $studio))
try {
    [ReviseModeTest]::Run_($temp)
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host ""
Write-Host ("{0} passed, {1} failed" -f [ReviseModeTest]::Pass, [ReviseModeTest]::Fail)
if ([ReviseModeTest]::Fail -gt 0) { exit 1 }
