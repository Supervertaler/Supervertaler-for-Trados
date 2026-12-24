# TermLens comments (211), offline. Runs the BUILT plugin's own code:
#
#   A  reading (Core/SegmentComments.Read) on REAL segments from Studio's own
#      factory: no comments, a whole-segment comment, a comment on some words, a
#      source comment, two comments on the same words, the same comment reached
#      twice (listed once), severity words, and the fingerprint the pane redraws on.
#   B  writing through a stand-in document (IStudioDocument generated from THIS
#      Studio's interface): edit, delete and add call Studio's own comment
#      commands with the right comment, and the failure paths change nothing -
#      a comment deleted meanwhile, another segment active, a document Studio
#      will not let us write (read-only), no document, no segment, empty text.
#   C  scale: 5,000 segments, 500 of them with comments (some long, some on a few
#      words, some on the source, one with 50 comments). Every segment is read as
#      a move to it would read it; the per-move time must stay far below 2 ms.
#   D  the cards: the strip takes no space with no comments, shows and clamps long
#      ones, the popup (comments and no term matches) opens and sizes itself.
#      PNGs of the pane strip and the popup are written to the test folder and
#      kept when -KeepImages is given, to look at.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\termlens_comments_test.ps1
#
# With -Dll runs that build only (and -StudioDir only that Studio). Without it, runs
# every build found under src\Supervertaler.Trados\bin\Studio1x (Debug, else Release) against
# its Studio. 32-bit builds run in the 32-bit PowerShell. No Studio is started;
# nothing outside a temp folder is written.
#
# What it cannot reach, and the live test covers: Studio's own comment commands
# actually running (whether they leave a tracked change, or demote the segment),
# Studio's Comments pane picking the change up, and the 1-second refresh in a
# running editor.
param(
    [string]$Dll,
    [string]$StudioDir,
    [string]$Root = (Join-Path $env:TEMP "sv-termlens-comments-test"),
    [switch]$Child,
    [switch]$KeepImages
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)
if ($Root -like 'D:\Supervertaler*' -or $Root.Length -lt 10) { throw "Refusing to use $Root as the test root." }

if (-not $Child) {
    # -Dll: that build only. Without it: every version's Debug build, or its Release build when there is no Debug one.
    $builds = @()
    if ($Dll) {
        if (-not (Test-Path -LiteralPath $Dll)) { throw "No plugin build at $Dll" }
        $Dll = (Resolve-Path -LiteralPath $Dll).Path
        if ($Dll -notmatch '\\Studio(17|18|19)\\') { throw "Cannot tell the Studio version from $Dll (expected ...\Studio19\...)" }
        $builds += ,@([int]$Matches[1], $Dll)
    } else {
        foreach ($v in 19, 18, 17) { foreach ($c in 'Debug', 'Release') {
            $d = Join-Path $repo "src\Supervertaler.Trados\bin\Studio$v\$c\Supervertaler.Trados.dll"
            if (Test-Path -LiteralPath $d) { $builds += ,@($v, $d); break }
        } }
    }
    $runs = @()
    foreach ($b in $builds) {
        $v = $b[0]
        $dirs = if ($StudioDir) { @($StudioDir) }
                elseif ($v -eq 19) { @('C:\Program Files\Trados\Trados Studio\Studio19') }
                else { @("C:\Program Files (x86)\Trados\Trados Studio\Studio$v") }
        foreach ($s in $dirs) { if (Test-Path -LiteralPath (Join-Path $s 'Sdl.TranslationStudioAutomation.IntegrationApi.dll')) { $runs += ,@($b[1], $s) } }
    }
    if ($runs.Count -eq 0) { Write-Host "RESULT: FAILED (no build with an installed Studio)"; exit 1 }

    $protected = @('D:\Supervertaler\settings\api-keys.json', (Join-Path $env:APPDATA 'Supervertaler\config.json'),
                   'D:\Supervertaler\resources\supervertaler.db')
    function Snapshot { $protected | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { $i = Get-Item -LiteralPath $_; "$($i.FullName)|$($i.Length)|$($i.LastWriteTimeUtc.Ticks)" } }
    $before = @(Snapshot)
    $failed = $false
    $n = 0
    foreach ($r in $runs) {
        $n++
        $ps = if ($r[1] -like '*(x86)*') { Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
              else { Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
        Write-Host ""
        Write-Host "== $($r[0])"
        Write-Host "   against $($r[1])"
        $psi = New-Object System.Diagnostics.ProcessStartInfo $ps
        $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Child -Dll `"$($r[0])`" -StudioDir `"$($r[1])`" -Root `"$Root\$n`""
        $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true
        $p = [Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
        $p.WaitForExit()
        foreach ($line in (($out.Result + $err.Result) -split "`r?`n")) { if ($line.Trim()) { Write-Host "  $line" } }
        if ($p.ExitCode -ne 0) { $failed = $true }
    }
    $after = @(Snapshot)
    if ((Compare-Object $before $after)) { Write-Host "FAIL  a real Supervertaler file changed during the test"; $failed = $true }
    else { Write-Host "PASS  real files unchanged ($($before.Count) checked)" }
    if ($KeepImages) { Write-Host "Images kept under $Root" }
    else { try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { } }
    if ($failed) { Write-Host "RESULT: FAILED"; exit 1 }
    Write-Host "RESULT: all passed"
    exit 0
}

# ── Child ────────────────────────────────────────────────────────────────
if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $Root 'data') | Out-Null
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
public static class CommentsResolver
{
    private static readonly HashSet<string> Tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public static void Register(string[] dirs)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
        {
            var n = new AssemblyName(e.Name).Name;
            lock (Tried) { if (!Tried.Add(n)) return null; }
            foreach (var d in dirs)
            {
                var c = Path.Combine(d, n + ".dll");
                if (File.Exists(c)) { try { return Assembly.LoadFrom(c); } catch { return null; } }
            }
            return null;
        };
    }
}
'@
[CommentsResolver]::Register(@((Split-Path $Dll), $StudioDir))
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$plugin.GetType("Supervertaler.Core.SupervertalerPaths").GetMethod("Set").Invoke($null, @([string](Join-Path $Root 'data')))

# The stand-in document: IStudioDocument from this Studio's own interface. Every
# member throws except the ones the comment code may use, which are recorded.
$api = [Reflection.Assembly]::LoadFrom((Join-Path $StudioDir 'Sdl.TranslationStudioAutomation.IntegrationApi.dll'))
$iface = $api.GetType('Sdl.TranslationStudioAutomation.IntegrationApi.IStudioDocument', $true)
$refs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
function CsType([Type]$t) {
    if ($t -eq [void]) { return 'void' }
    if ($t.IsByRef) { return (CsType $t.GetElementType()) }
    if ($t.IsArray) { return (CsType $t.GetElementType()) + '[' + (',' * ($t.GetArrayRank() - 1)) + ']' }
    [void]$refs.Add($t.Assembly.Location)
    if ($t.IsGenericType) {
        $def = $t.GetGenericTypeDefinition().FullName
        $name = $def.Substring(0, $def.IndexOf('`')).Replace('+', '.')
        $targs = @($t.GetGenericArguments() | ForEach-Object { CsType $_ })
        return 'global::' + $name + '<' + ($targs -join ', ') + '>'
    }
    return 'global::' + $t.FullName.Replace('+', '.')
}
$special = @('UpdateCommentOnSegment', 'DeleteCommentOnSegment', 'AddCommentOnSegment', 'AddCommentOnTargetSelection', 'UpdateSegmentPairProperties')
$specialProps = @('ActiveSegmentPair', 'PropertiesFactory')
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('public partial class FakeDocument : ' + (CsType $iface) + ' {')
foreach ($i in @($iface) + $iface.GetInterfaces()) {
    $in = CsType $i
    foreach ($p in $i.GetProperties()) {
        $ix = @($p.GetIndexParameters())
        $head = if ($ix.Count -gt 0) { $k = 0; $ps = @($ix | ForEach-Object { (CsType $_.ParameterType) + ' i' + ($k++) }); "$in.this[" + ($ps -join ', ') + "]" } else { "$in." + $p.Name }
        $body = ''
        if ($p.CanRead) { $body += if ($specialProps -contains $p.Name -and $ix.Count -eq 0) { ' get { return Fake' + $p.Name + '; }' } else { ' get { throw new global::System.NotImplementedException("' + $p.Name + '"); }' } }
        if ($p.CanWrite) { $body += ' set { throw new global::System.NotImplementedException(); }' }
        [void]$sb.AppendLine('  ' + (CsType $p.PropertyType) + ' ' + $head + ' {' + $body + ' }')
    }
    foreach ($e in $i.GetEvents()) { [void]$sb.AppendLine('  event ' + (CsType $e.EventHandlerType) + " $in." + $e.Name + ' { add { } remove { } }') }
    foreach ($m in $i.GetMethods()) {
        if ($m.IsSpecialName) { continue }
        if ($m.IsGenericMethodDefinition) { throw "Generic interface method $($m.Name): extend the generator." }
        $k = 0; $names = @(); $ps = @()
        foreach ($pa in $m.GetParameters()) {
            $mod = if ($pa.ParameterType.IsByRef) { if ($pa.IsOut) { 'out ' } else { 'ref ' } } else { '' }
            $nm = 'p' + ($k++); $names += ($mod + $nm); $ps += ($mod + (CsType $pa.ParameterType) + ' ' + $nm)
        }
        $ret = CsType $m.ReturnType
        $call = 'Fake' + $m.Name + '(' + ($names -join ', ') + ')'
        $body = if ($special -contains $m.Name) { if ($ret -eq 'void') { "$call;" } else { "return $call;" } }
                else { 'throw new global::System.NotImplementedException("' + $m.Name + '");' }
        [void]$sb.AppendLine('  ' + $ret + " $in." + $m.Name + '(' + ($ps -join ', ') + ') { ' + $body + ' }')
    }
}
[void]$sb.AppendLine('}')

$src = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Sdl.Core.Globalization;
using Sdl.FileTypeSupport.Framework.BilingualApi;
using Sdl.FileTypeSupport.Framework.NativeApi;
using Supervertaler.Trados.Core;

public partial class FakeDocument
{
    public ISegmentPair Active;
    public List<string> Calls = new List<string>();
    public string ThrowOnWrite;   // a document Studio will not let us change
    public static IPropertiesFactory PF;
    ISegmentPair FakeActiveSegmentPair { get { return Active; } }
    IPropertiesFactory FakePropertiesFactory { get { return PF; } }
    public void Write(string what) { if (ThrowOnWrite != null) throw new InvalidOperationException(ThrowOnWrite); Calls.Add(what); }

    // What Studio's Document holds (found by name, as the plugin looks for it):
    // the editor's internal document. Null = a Studio without it.
    public FakeInternal Internal;
    internal FakeInternal InternalDocument { get { return Internal; } }
}

// Studio's internal editor document (ITranslatableDocument), as much of it as the
// comment code reaches: its bilingual document's node trees and the three
// comment calls Studio's own Comments pane uses.
public class FakeInternal
{
    public FakeDocument Doc;
    public FakeInternal(FakeDocument d) { Doc = d; }
    public FakeBilingual NativeBilingualDocument { get { return new FakeBilingual(Doc); } }
    static string Texts(ICommentProperties p)
    {
        var parts = new List<string>();
        for (int i = 0; i < p.Count; i++) parts.Add(p.GetItem(i).Text);
        return string.Join("+", parts.ToArray());
    }
    // Each call records itself AND does to the segment's markup what Studio does
    // to the document, so the checks can read the segment afterwards: how many
    // comments, on which words, with which text.
    public void UpdateRangeComment(object node, ICommentProperties p) { Doc.Write("internal-range|" + Texts(p)); Replace(node, p); }
    public void UpdateSegmentComment(object node, ICommentProperties p) { Doc.Write("internal-segment|" + Texts(p)); Replace(node, p); }
    public void DeleteCommentNode(object node)
    {
        var marker = ((FakeCommentNode)node).CommentMarker;
        Doc.Write("internal-delete|" + marker.Comments.GetItem(0).Text);
        // The container goes, its words stay where they were.
        var parent = marker.Parent;
        int at = marker.IndexInParent;
        var kids = new List<IAbstractMarkupData>();
        foreach (var k in marker) kids.Add(k);
        marker.RemoveFromParent();
        foreach (var k in kids) { k.RemoveFromParent(); parent.Insert(at++, k); }
    }
    static void Replace(object node, ICommentProperties p)
    {
        var marker = ((FakeCommentNode)node).CommentMarker;
        var keep = new List<IComment>();
        for (int i = 0; i < p.Count; i++) keep.Add(p.GetItem(i));
        var old = new List<IComment>();
        for (int i = 0; i < marker.Comments.Count; i++) old.Add(marker.Comments.GetItem(i));
        foreach (var c in old) marker.Comments.Delete(c);
        foreach (var c in keep) marker.Comments.Add(c);
    }
}
public class FakeBilingual
{
    FakeDocument Doc;
    public FakeBilingual(FakeDocument d) { Doc = d; }
    public FakeSide Source { get { return new FakeSide(Doc, true); } }
    public FakeSide Target { get { return new FakeSide(Doc, false); } }
}
public class FakeSide
{
    FakeDocument Doc; bool IsSource;
    public FakeSide(FakeDocument d, bool src) { Doc = d; IsSource = src; }
    public object GetSegment(ParagraphUnitId pu, SegmentId seg)
    {
        var pair = Doc.Active;
        if (pair == null || pair.Properties.Id.Id != seg.Id) return null;
        return FakeNode.Build(IsSource ? (IAbstractMarkupDataContainer)pair.Source : pair.Target);
    }
}
// Studio's editor nodes mirror the markup: containers enumerate their children,
// a comment container has a CommentMarker.
public class FakeNode : IEnumerable
{
    public List<object> Children = new List<object>();
    public IEnumerator GetEnumerator() { return Children.GetEnumerator(); }
    public static FakeNode Build(IAbstractMarkupDataContainer c)
    {
        var marker = c as ICommentMarker;
        var node = marker != null ? new FakeCommentNode(marker) : new FakeNode();
        foreach (var item in c)
        {
            var inner = item as IAbstractMarkupDataContainer;
            node.Children.Add(inner != null ? (object)Build(inner) : new object());
        }
        return node;
    }
}
public class FakeCommentNode : FakeNode
{
    public FakeCommentNode(ICommentMarker m) { CommentMarker = m; }
    public ICommentMarker CommentMarker { get; private set; }
}

public partial class FakeDocument
{
    void FakeUpdateCommentOnSegment(ISegmentPair p, IComment c, string text, Severity s) { Write("update|" + c.Text + "|" + text + "|" + s); }
    void FakeDeleteCommentOnSegment(ISegmentPair p, IComment c) { Write("delete|" + c.Text); }
    void FakeAddCommentOnSegment(ISegmentPair p, string text, Severity s) { Write("add-segment|" + text + "|" + s); }
    void FakeAddCommentOnTargetSelection(string text, Severity s) { Write("add-selection|" + text + "|" + s); }
    void FakeUpdateSegmentPairProperties(ISegmentPair p, ISegmentPairProperties props) { Calls.Add("status|" + props.ConfirmationLevel); }
}

public static class CommentsTest
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    public static int Pass, Fail;
    static Assembly P;
    static IDocumentItemFactory F;
    static IPropertiesFactory PF;
    static string Root;

    static void Check(bool ok, string what)
    {
        if (ok) Pass++; else Fail++;
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
    }
    static bool Has(string s, string part) { return s != null && s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

    static IText T(string s) { return F.CreateText(PF.CreateTextProperties(s)); }
    static IComment C(string text, Severity sev, string author = "reviewer")
    {
        var c = PF.CreateComment(text, author, sev);
        c.Date = new DateTime(2026, 11, 27, 14, 5, 0);
        c.DateSpecified = true;
        return c;
    }
    static ICommentMarker M(IAbstractMarkupData[] content, params IComment[] comments)
    {
        var props = PF.CreateCommentProperties();
        foreach (var c in comments) props.Add(c);
        var m = F.CreateCommentMarker(props);
        foreach (var i in content) m.Add(i);
        return m;
    }
    static ISegmentPair Pair(string id, IAbstractMarkupData[] source, IAbstractMarkupData[] target,
        ConfirmationLevel level = ConfirmationLevel.Translated)
    {
        var props = F.CreateSegmentPairProperties();
        props.Id = new SegmentId(id);
        props.ConfirmationLevel = level;
        var s = F.CreateSegment(props); foreach (var i in source) s.Add(i);
        var t = F.CreateSegment(props); foreach (var i in target) t.Add(i);
        // In a paragraph, as in a real document: the comment code asks for the
        // segment's paragraph id to find it in Studio's editor.
        var pu = F.CreateParagraphUnit(LockTypeFlags.Unlocked);
        pu.Properties.ParagraphUnitId = new ParagraphUnitId("pu-" + id);
        pu.Source.Add(s); pu.Target.Add(t);
        return F.CreateSegmentPair(s, t);
    }
    static FakeDocument Doc(ISegmentPair active, bool withInternal = true)
    {
        var d = new FakeDocument(); d.Active = active;
        if (withInternal) d.Internal = new FakeInternal(d);
        return d;
    }
    // Comment containers in a segment's markup, empty ones included: what Studio
    // highlights. The live-test bug left an EMPTY whole-segment one behind.
    static int CommentMarkers(IAbstractMarkupDataContainer c)
    {
        int n = 0;
        foreach (var item in c)
        {
            if (item is ICommentMarker) n++;
            var inner = item as IAbstractMarkupDataContainer;
            if (inner != null) n += CommentMarkers(inner);
        }
        return n;
    }
    static string TargetCommentText(ISegmentPair p)
    {
        var r = SegmentComments.Read(p);
        foreach (var c in r) if (!c.OnSource) return c.Text;
        return null;
    }
    static IAbstractMarkupData[] A(params IAbstractMarkupData[] x) { return x; }
    static IComment Raw(SegmentComment c) { return (IComment)typeof(SegmentComment).GetField("Comment", Any).GetValue(c); }

    // ── A: reading ──────────────────────────────────────────────────
    static void CaseRead()
    {
        Check(SegmentComments.Read(null).Count == 0, "A no segment: no comments, no exception");
        Check(SegmentComments.Read(Pair("1", A(T("Een.")), A(T("One.")))).Count == 0, "A a segment without comments: none");

        var whole = Pair("2", A(T("De bout.")), A(M(A(T("The bolt.")), C("Check the thread size.", Severity.High))));
        var r = SegmentComments.Read(whole);
        Check(r.Count == 1 && !r[0].OnSource && !r[0].IsRange && r[0].On == null, "A whole-target comment: target, whole segment, no words quoted");
        Check(r.Count == 1 && r[0].SeverityLabel == "Error" && r[0].Text == "Check the thread size." && r[0].Author == "reviewer"
              && r[0].Date == new DateTime(2026, 11, 27, 14, 5, 0), "A severity High shows as Error; text, author, date read");
        Check(SegmentComment.LabelFor(Severity.Medium) == "Warning" && SegmentComment.LabelFor(Severity.Low) == "Info",
              "A Medium shows as Warning, Low as Info");

        var range = Pair("3", A(T("Een M8 bout.")), A(T("An "), M(A(T("M8 x 20 mm")), C("No nbsp here.", Severity.Medium)), T(" bolt.")));
        r = SegmentComments.Read(range);
        Check(r.Count == 1 && r[0].IsRange && r[0].On == "M8 x 20 mm", "A comment on some target words: quotes those words");

        var src = Pair("4", A(M(A(T("Bron.")), C("Source is wrong.", Severity.Low))), A(T("Source.")));
        r = SegmentComments.Read(src);
        Check(r.Count == 1 && r[0].OnSource && !r[0].IsRange, "A comment on the source: says Source");

        var two = Pair("5", A(T("Twee.")), A(M(A(T("Two.")), C("First.", Severity.Low), C("Second.", Severity.High, "pm"))));
        r = SegmentComments.Read(two);
        Check(r.Count == 2 && r[0].PositionInGroup == 1 && r[1].PositionInGroup == 2 && r[0].GroupSize == 2,
              "A two comments on the same words: both, numbered version 1 of 2 and 2 of 2");

        var shared = C("Listed once.", Severity.Low);
        var nested = Pair("6", A(T("Genest.")), A(M(A(T("Ne"), M(A(T("sted.")), shared)), shared)));
        r = SegmentComments.Read(nested);
        Check(r.Count == 1, "A the same comment reached twice (nested markers): listed once (get_comments lists it twice)");

        var order = Pair("7", A(M(A(T("S.")), C("on source", Severity.Low))), A(M(A(T("T.")), C("on target", Severity.Low))));
        r = SegmentComments.Read(order);
        Check(r.Count == 2 && r[0].OnSource && !r[1].OnSource, "A order: source side first, then target");

        var f1 = SegmentComments.Fingerprint(SegmentComments.Read(range));
        Check(f1 == SegmentComments.Fingerprint(SegmentComments.Read(range)), "A fingerprint: same comments, same fingerprint (no redraw)");
        Raw(SegmentComments.Read(range)[0]).Text = "Changed in Studio's own pane.";
        Check(f1 != SegmentComments.Fingerprint(SegmentComments.Read(range)), "A fingerprint: text changed elsewhere, fingerprint changes (redraw)");
        Check(SegmentComments.Fingerprint(new List<SegmentComment>()) == "", "A fingerprint of no comments is empty");
    }

    // ── B: writing ──────────────────────────────────────────────────
    static void CaseWrite()
    {
        // A comment on SOME target words - the 211 live-test case.
        Func<ISegmentPair> range = () => Pair("10", A(T("Bron.")),
            A(T("Some "), M(A(T("words")), C("Old text.", Severity.Low)), T(" here.")));
        // A comment on the WHOLE target segment.
        Func<ISegmentPair> whole = () => Pair("12", A(T("Bron.")),
            A(M(A(T("All of the target.")), C("Old text.", Severity.Low))));
        // A comment on the whole source.
        Func<ISegmentPair> source = () => Pair("13", A(M(A(T("Bron.")), C("Old text.", Severity.Low))),
            A(T("Target.")));
        // Two versions of one comment on the same words.
        Func<ISegmentPair> versions = () => Pair("14", A(T("Bron.")),
            A(T("Some "), M(A(T("words")), C("First.", Severity.Low), C("Second.", Severity.Medium)), T(" here.")));

        // Edit a comment on some words: through its own range container, never
        // through UpdateCommentOnSegment (which added an empty whole-segment comment).
        var d = Doc(range());
        var shown = SegmentComments.Read(d.Active)[0];
        var why = SegmentComments.Update(d, shown, "New text.", Severity.High);
        Check(why == null && d.Calls.Contains("internal-range|New text."), "B edit a comment on some words: Studio's UpdateRangeComment on that comment's own container");
        Check(!d.Calls.Any(c => c.StartsWith("update|") || c.StartsWith("internal-segment|") || c.StartsWith("add")),
              "B edit a comment on some words: no whole-segment comment written or added (the live-test bug)");
        var after = SegmentComments.Read(d.Active);
        Check(after.Count == 1 && after[0].IsRange && after[0].On == "words" && after[0].Text == "New text." && after[0].Severity == Severity.High,
              "B edit a comment on some words: still on the same words, with the new text and severity");
        Check(CommentMarkers(d.Active.Target) == 1 && d.Active.Target.ToString() == "Some words here.",
              "B after the edit: exactly one comment container in the target (no whole-segment one added), text unchanged");
        Check(d.Calls.Contains("status|Translated"), "B edit: the segment's status is put back (Translated)");

        d = Doc(whole());
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Update(d, shown, "New text.", Severity.Medium);
        Check(why == null && d.Calls.Contains("internal-segment|New text.") && !d.Calls.Any(c => c.StartsWith("internal-range")),
              "B edit a whole-segment comment: Studio's UpdateSegmentComment");

        d = Doc(source());
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Update(d, shown, "New text.", Severity.Low);
        Check(why == null && shown.OnSource && d.Calls.Contains("internal-segment|New text."), "B edit a source comment: found on the source side and changed there");

        d = Doc(versions());
        shown = SegmentComments.Read(d.Active)[1];
        why = SegmentComments.Update(d, shown, "Second, edited.", Severity.Medium);
        Check(why == null && d.Calls.Contains("internal-range|First.+Second, edited."), "B edit one version: the other version is kept, in order");

        // Delete.
        d = Doc(range());
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Delete(d, shown);
        Check(why == null && d.Calls.Contains("internal-delete|Old text.") && !d.Calls.Any(c => c.StartsWith("delete|") || c.StartsWith("internal-segment")),
              "B delete the only comment on some words: its container goes (no empty highlight left)");
        Check(SegmentComments.Read(d.Active).Count == 0 && CommentMarkers(d.Active.Target) == 0
              && d.Active.Target.ToString() == "Some words here.",
              "B after deleting it: the segment has no comment and no comment container; its text is unchanged");
        d = Doc(versions());
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Delete(d, shown);
        Check(why == null && d.Calls.Contains("internal-range|Second."), "B delete one of two versions: the other stays on the same words");
        after = SegmentComments.Read(d.Active);
        Check(after.Count == 1 && after[0].IsRange && after[0].On == "words" && after[0].Text == "Second." && CommentMarkers(d.Active.Target) == 1,
              "B after deleting one version: one comment left, still on \"words\", one container");
        d = Doc(whole());
        shown = SegmentComments.Read(d.Active)[0];
        Check(SegmentComments.Delete(d, shown) == null && d.Calls.Contains("internal-delete|Old text."), "B delete a whole-segment comment: its container goes");
        Check(SegmentComments.Read(d.Active).Count == 0 && CommentMarkers(d.Active.Target) == 0 && d.Active.Target.ToString() == "All of the target.",
              "B after deleting the whole-segment comment: no comment, no container, text unchanged");

        // A Studio without the internal document: a whole-target comment falls back
        // to the public call (correct for that case); anything else is refused.
        d = Doc(whole(), withInternal: false);
        shown = SegmentComments.Read(d.Active)[0];
        Check(SegmentComments.Update(d, shown, "New text.", Severity.High) == null && d.Calls.Contains("update|Old text.|New text.|High"),
              "B no internal document, whole-target comment: Studio's public UpdateCommentOnSegment");
        d = Doc(range(), withInternal: false);
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Update(d, shown, "New text.", Severity.High);
        Check(Has(why, "Comments pane") && d.Calls.Count == 0 && TargetCommentText(d.Active) == "Old text.",
              "B no internal document, comment on some words: refused, nothing written (not the public call)");
        why = SegmentComments.Delete(d, shown);
        Check(Has(why, "Comments pane") && d.Calls.Count == 0, "B no internal document, delete on some words: refused, nothing written");
        d = Doc(source(), withInternal: false);
        shown = SegmentComments.Read(d.Active)[0];
        Check(Has(SegmentComments.Update(d, shown, "x", Severity.Low), "Comments pane") && d.Calls.Count == 0,
              "B no internal document, source comment: refused (the public call only knows the target)");

        // Deleted meanwhile: the card was read, then the comment went (Studio's pane, an MCP tool).
        d = Doc(range());
        shown = SegmentComments.Read(d.Active)[0];
        foreach (var item in d.Active.Target)
        {
            var m = item as ICommentMarker;   // Add-Type compiles C# 5: no pattern matching
            if (m != null) { var c = m.Comments.GetItem(0); m.Comments.Delete(c); }
        }
        why = SegmentComments.Update(d, shown, "New text.", Severity.High);
        Check(Has(why, "in the meantime") && d.Calls.Count == 0, "B edit of a comment deleted meanwhile: refused, nothing written or recreated");
        why = SegmentComments.Delete(d, shown);
        Check(Has(why, "in the meantime") && d.Calls.Count == 0, "B delete of a comment deleted meanwhile: refused, nothing written");

        // Studio handed out a new object for the same comment: still found by what it says.
        d = Doc(range());
        shown = SegmentComments.Read(range())[0];   // read from another copy of the same segment
        why = SegmentComments.Update(d, shown, "New text.", Severity.Low);
        Check(why == null && d.Calls.Contains("internal-range|New text."), "B edit when Studio rebuilt the comment object: found by author, date, text");

        // Moved to another segment between reading and writing.
        d = Doc(range());
        shown = SegmentComments.Read(d.Active)[0];
        d.Active = Pair("11", A(T("Ander.")), A(T("Other.")));
        why = SegmentComments.Update(d, shown, "x", Severity.Low);
        Check(Has(why, "another segment") && d.Calls.Count == 0, "B edit after moving to another segment: refused, nothing written");

        // A document Studio will not let us change (read-only file, protected segment).
        d = Doc(range()); d.ThrowOnWrite = "The document is read-only.";
        shown = SegmentComments.Read(d.Active)[0];
        why = SegmentComments.Update(d, shown, "x", Severity.High);
        Check(Has(why, "did not let") && Has(why, "read-only") && d.Calls.Count == 0, "B edit in a read-only document: Studio's reason shown, no status write");
        var kept = SegmentComments.Read(d.Active)[0];
        Check(kept.Text == "Old text." && kept.Severity == Severity.Low, "B edit refused: the comment keeps its old text and severity (not half-changed)");
        why = SegmentComments.Delete(d, shown);
        Check(Has(why, "read-only") && d.Calls.Count == 0, "B delete in a read-only document: refused with Studio's reason");
        why = SegmentComments.Add(d, "x", Severity.Low, false);
        Check(Has(why, "read-only") && d.Calls.Count == 0, "B add in a read-only document: refused with Studio's reason");
        Check(SegmentComments.Read(d.Active).Count == 1, "B the read-only refusals left the comment as it was");

        // No document, no segment, nothing typed.
        Check(Has(SegmentComments.Update(null, shown, "x", Severity.Low), "No document"), "B edit with no document open: refused");
        Check(Has(SegmentComments.Delete(null, shown), "No document"), "B delete with no document open: refused");
        Check(Has(SegmentComments.Add(null, "x", Severity.Low, false), "No document"), "B add with no document open: refused");
        d = Doc(null);
        Check(Has(SegmentComments.Add(d, "x", Severity.Low, false), "No segment") && d.Calls.Count == 0, "B add with no active segment: refused");
        Check(Has(SegmentComments.Update(d, shown, "x", Severity.Low), "No segment"), "B edit with no active segment: refused");
        d.Active = range();
        Check(Has(SegmentComments.Add(d, "   ", Severity.Low, false), "empty") && d.Calls.Count == 0, "B add with empty text: refused");
        Check(Has(SegmentComments.Update(d, SegmentComments.Read(d.Active)[0], "", Severity.Low), "empty") && d.Calls.Count == 0, "B edit to empty text: refused");

        // Adding: Studio's own public calls, which handle both cases correctly.
        d = Doc(range());
        Check(SegmentComments.Add(d, "Whole.", Severity.Medium, false) == null && d.Calls.Contains("add-segment|Whole.|Medium"),
              "B add with nothing selected: Studio's AddCommentOnSegment");
        d = Doc(range());
        Check(SegmentComments.Add(d, "Words.", Severity.High, true) == null && d.Calls.Contains("add-selection|Words.|High"),
              "B add with target words selected: Studio's AddCommentOnTargetSelection");
        Check(!SegmentComments.HasTargetSelection(d) && !SegmentComments.HasTargetSelection(null),
              "B selection check never throws (no editor selection here: whole segment)");
    }

    // ── C: scale ────────────────────────────────────────────────────
    static void CaseScale()
    {
        var rnd = new Random(211);
        var pairs = new List<ISegmentPair>();
        var longText = string.Join(" ", Enumerable.Repeat("The client asks for the claim wording to follow the earlier patent exactly.", 12));
        int commented = 0;
        for (int i = 0; i < 5000; i++)
        {
            var words = new List<IAbstractMarkupData>();
            for (int w = 0; w < 6; w++) words.Add(T("woord" + w + " lorem ipsum dolor sit amet "));
            IAbstractMarkupData[] target;
            if (i % 10 == 0)
            {
                commented++;
                var kind = (i / 10) % 4;
                if (kind == 0) target = A(M(A(T("Whole target " + i)), C("Short " + i, Severity.Low)));
                else if (kind == 1) target = A(T("Part "), M(A(T("of the words")), C(longText, Severity.Medium)), T(" " + i));
                else if (kind == 2) target = A(T("T " + i), M(A(T("x")), C("a", Severity.High), C("b", Severity.Low), C("c", Severity.Medium)));
                else target = A(T("Target " + i));
                if (kind == 3) words[0] = M(A(T("bron")), C("On the source " + i, Severity.Low));
            }
            else target = A(T("Target " + i + " lorem ipsum dolor sit amet consectetur"));
            pairs.Add(Pair((i + 1).ToString(), words.ToArray(), target));
        }
        var many = new List<IAbstractMarkupData>();
        var fifty = new List<IComment>();
        for (int k = 0; k < 50; k++) fifty.Add(C("Comment " + k + " " + longText.Substring(0, 120), (Severity)(k % 3 + 1)));
        pairs.Add(Pair("5001", A(T("Veel.")), A(M(A(T("Many comments.")), fifty.ToArray()))));

        SegmentComments.Read(pairs[0]); SegmentComments.Read(pairs[10]);   // JIT
        var times = new List<double>();
        int found = 0;
        var all = Stopwatch.StartNew();
        foreach (var p in pairs)
        {
            var sw = Stopwatch.StartNew();
            var r = SegmentComments.Read(p);
            SegmentComments.Fingerprint(r);
            sw.Stop();
            times.Add(sw.Elapsed.TotalMilliseconds);
            found += r.Count;
        }
        all.Stop();
        times.Sort();
        double avg = all.Elapsed.TotalMilliseconds / pairs.Count, p99 = times[(int)(times.Count * 0.99)], max = times[times.Count - 1];
        Console.WriteLine(string.Format("      5,001 segments ({0} with comments, {1} comments in all): {2:0.000} ms per move on average, 99% under {3:0.000} ms, slowest {4:0.000} ms",
            commented + 1, found, avg, p99, max));
        Check(found == 125 + 125 + 375 + 125 + 50, "C every comment in the 5,000-segment file found (800)");
        Check(avg < 0.2 && p99 < 1.0, "C reading a segment's comments costs well under the 2 ms budget per move");
        // The single slowest read above can be a garbage collection landing on it
        // (seen at 21-26 ms once in 5,000 on the 32-bit builds), so the heaviest
        // segment is timed on its own: best of five.
        double best = double.MaxValue;
        for (int k = 0; k < 5; k++)
        {
            var sw = Stopwatch.StartNew();
            SegmentComments.Fingerprint(SegmentComments.Read(pairs[pairs.Count - 1]));
            sw.Stop();
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine(string.Format("      the 50-comment segment: {0:0.000} ms", best));
        Check(best < 2, "C the heaviest segment (50 comments) reads within the 2 ms budget");
    }

    // ── D: the cards ────────────────────────────────────────────────
    static List<SegmentComment> Sample()
    {
        var p = Pair("20", A(M(A(T("De bron.")), C("The source says 'boutgat', probably a typo for 'boorgat'.", Severity.Low, "mbeijer"))),
            A(T("An "), M(A(T("M8 x 20 mm")), C("Client wants the thread size written without the non-breaking spaces here, see PROJ-001 style guide.", Severity.High, "Acme reviewer")),
              T(" bolt. "),
              M(A(T("whole")), C(string.Join(" ", Enumerable.Repeat("A long comment that keeps going to show how the card clamps its text after a few lines.", 6)), Severity.Medium, "pm"))));
        return SegmentComments.Read(p);
    }

    static void CaseCards()
    {
        var stripType = P.GetType("Supervertaler.Trados.Controls.CommentStrip", true);
        var cardType = P.GetType("Supervertaler.Trados.Controls.CommentCard", true);
        var font = new Font("Segoe UI", 9f);

        var strip = (Panel)Activator.CreateInstance(stripType, new object[] { true });
        strip.Font = font; strip.Width = 900;
        var set = stripType.GetMethod("SetComments");
        set.Invoke(strip, new object[] { new List<SegmentComment>(), false });
        Check(!strip.Visible && strip.Height == 0, "D no comments: the strip is hidden and takes no space");

        var sample = Sample();
        bool changed = (bool)set.Invoke(strip, new object[] { sample, false });
        Check(changed && strip.Visible && strip.Height > 0, "D three comments: the strip shows");
        Check(!(bool)set.Invoke(strip, new object[] { Sample(), false }), "D the same comments again: no redraw");
        int cards = 0, truncated = 0;
        foreach (Control c in strip.Controls[0].Controls)
            if (cardType.IsInstanceOfType(c)) { cards++; if ((bool)cardType.GetProperty("Truncated").GetValue(c)) truncated++; }
        Check(cards == 3, "D one card per comment");
        Check(truncated == 1, "D the long comment is clamped (and gets a tooltip), the short ones are not");
        stripType.GetProperty("MaxStripHeight").SetValue(strip, 70);
        stripType.GetMethod("Relayout").Invoke(strip, null);
        Check(strip.Height <= 70 + SystemInformation.HorizontalScrollBarHeight + 30, "D a short pane: cards drop to fewer lines rather than take the pane over");
        stripType.GetProperty("MaxStripHeight").SetValue(strip, 0);
        stripType.GetMethod("Relayout").Invoke(strip, null);

        Check(Has((string)cardType.GetMethod("BuildHeader").Invoke(null, new object[] { sample[1] }), "on “M8 x 20 mm”")
              && Has((string)cardType.GetMethod("BuildHeader").Invoke(null, new object[] { sample[1] }), "ERROR · Target"),
              "D card header: severity, side and the commented words");
        Check(Has((string)cardType.GetMethod("BuildHeader").Invoke(null, new object[] { sample[0] }), "INFO · Source"), "D source comment header says Source");
        Check(Has((string)cardType.GetMethod("BuildFooter").Invoke(null, new object[] { sample[1] }), "Acme reviewer · 27 Nov 2026 14:05"), "D card footer: author and date");

        var host = new Form { Width = 960, Height = 260, StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false };
        strip.Dock = DockStyle.Bottom;
        host.Controls.Add(strip);
        host.Show(); Application.DoEvents();
        set.Invoke(strip, new object[] { Sample(), true }); Application.DoEvents();
        using (var bmp = new Bitmap(strip.Width, strip.Height)) { strip.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(Root, "pane-strip.png")); }
        host.Close();

        // The edit window: opens, keeps what it was given, refuses an empty comment.
        var dlgType = P.GetType("Supervertaler.Trados.Controls.CommentEditDialog", true);
        var dlg = (Form)Activator.CreateInstance(dlgType, new object[] { "Edit comment", "On the target words “M8 x 20 mm”",
            sample[1].Text, Severity.High, font });
        dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(-3000, -3000);
        dlg.Show(); Application.DoEvents();
        Check((Severity)dlgType.GetProperty("CommentSeverity").GetValue(dlg) == Severity.High
              && (string)dlgType.GetProperty("CommentText").GetValue(dlg) == sample[1].Text, "D edit window: opens with the comment's text and severity");
        using (var bmp = new Bitmap(dlg.Width, dlg.Height)) { dlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(Root, "edit-window.png")); }
        dlg.Close();

        // The popup with comments and no term matches: opens, sizes itself, wraps.
        try
        {
            var tlc = (Control)Activator.CreateInstance(P.GetType("Supervertaler.Trados.Controls.TermLensControl", true));
            tlc.Font = font;
            var popupType = P.GetType("Supervertaler.Trados.Controls.TermLensPopupForm", true);
            var popup = (Form)Activator.CreateInstance(popupType, new object[] { tlc, "", (Action<int>)(i => { }), Sample() });
            popup.StartPosition = FormStartPosition.Manual; popup.Location = new Point(-3000, -3000);
            popup.Show(); Application.DoEvents();
            Check(popup.Height > 150 && popup.Width >= 300, "D popup with comments only: opens and sizes itself to the cards");
            using (var bmp = new Bitmap(popup.Width, popup.Height)) { popup.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(Root, "popup.png")); }
            popup.Close();
            var empty = (Form)Activator.CreateInstance(popupType, new object[] { tlc, "", (Action<int>)(i => { }), new List<SegmentComment>() });
            Check(empty.Height < 150, "D popup without comments: no comment space added");
            empty.Dispose();
        }
        catch (Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            Check(false, "D popup: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    public static int Run(string pluginPath, string root)
    {
        Root = root;
        P = Assembly.LoadFrom(pluginPath);
        F = (IDocumentItemFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Bilingual.DocumentItemFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        PF = (IPropertiesFactory)Activator.CreateInstance(Type.GetType(
            "Sdl.FileTypeSupport.Framework.Native.PropertiesFactory, Sdl.FileTypeSupport.Framework.Implementation", true));
        F.PropertiesFactory = PF;
        FakeDocument.PF = PF;

        CaseRead();
        CaseWrite();
        CaseScale();
        CaseCards();
        Console.WriteLine(Pass + " passed, " + Fail + " failed");
        return Fail == 0 ? 0 : 1;
    }
}
'@

foreach ($n in @('Sdl.FileTypeSupport.Framework.Core.dll', 'Sdl.Core.Globalization.dll')) { [void]$refs.Add((Join-Path $StudioDir $n)) }
[void]$refs.Add($iface.Assembly.Location)
[void]$refs.Add($Dll)
$all = @($refs) + @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll')
Add-Type -TypeDefinition ($src + "`n" + $sb.ToString()) -ReferencedAssemblies $all
try { $code = [CommentsTest]::Run($Dll, $Root) }
catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; Write-Host $e.ToString(); exit 2 }
exit $code
