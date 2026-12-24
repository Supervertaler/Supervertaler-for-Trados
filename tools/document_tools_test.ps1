# MCP document tools (issue #140) - against the BUILT plugin DLL, without Studio.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\document_tools_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's Studio19 Debug build)
#
#   M  which open document a request means (Core/EditorDocuments.Match): by id,
#      by file name with/without .sdlxliff and folder, a name in two documents
#      refused with the ids, unknown names, no partial names, nothing open;
#      ids do not depend on file order; 200 documents x 200 files.
#   R  never lose unsaved work: close_document and close_project refuse an
#      unsaved document without save: true, and also with save: false (Studio
#      cannot discard without asking); a clean document closes whatever save says.
#   W  dialogue detection (Core/StudioDialogs) with REAL windows in this process,
#      kept off the screen and never activated: a modal-style window (owner
#      disabled) is found with its title, label and button texts; owner enabled,
#      no title bar, or a progress bar = not a dialogue; the description's
#      wording, access keys and length cap.
#   U  Studio calls with a watchdog (Core/StudioUiCall) on a stand-in UI thread:
#      a call that finishes, one that throws (error unwrapped), one that hangs
#      (TimedOut, finishes later), one that puts up a window (Dialog within ~2 s,
#      with its text; keep-waiting mode reports it and its going).
#   G  one document operation at a time (DocumentGate): refused while held,
#      released when Studio's call returns - also when that is after the tool
#      answered, and when the call failed.
#   T  the tools without Studio: every failure path answers ok:false with a
#      sentence and leaves the gate free; refused while a batch task / open_project
#      runs, while another document operation holds the gate, and while Studio
#      shows a window (open_project too); the request/response JSON; the gate on
#      the new endpoints; the tool registry (mcp-tools.json); open_project's notes.
#
# Writes only to a data folder of its own under %TEMP%, deleted at the end. Windows it creates are at (-5000,-5000), never
# activated, and closed before it ends.
param(
    [string]$Dll = (Join-Path (Split-Path -Parent $PSScriptRoot) "src\Supervertaler.Trados\bin\Studio19\Debug\Supervertaler.Trados.dll")
)
$ErrorActionPreference = 'Stop'
$Dll = [IO.Path]::GetFullPath($Dll)
if (-not (Test-Path -LiteralPath $Dll)) { throw "Build the plugin first: $Dll not found" }
$studio = if ($Dll -like '*Studio19*') { 'C:\Program Files\Trados\Trados Studio\Studio19' }
          elseif ($Dll -like '*Studio17*') { 'C:\Program Files (x86)\Trados\Trados Studio\Studio17' }
          else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }

Add-Type -AssemblyName System.Windows.Forms
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
public static class DttResolver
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

/// A window that never takes the focus, off every screen.
public class QuietForm : Form
{
    public QuietForm(string title, bool caption)
    {
        Text = title;
        StartPosition = FormStartPosition.Manual;
        Location = new System.Drawing.Point(-5000, -5000);
        Size = new System.Drawing.Size(320, 160);
        ShowInTaskbar = false;
        FormBorderStyle = caption ? FormBorderStyle.FixedDialog : FormBorderStyle.None;
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000; /* WS_EX_NOACTIVATE */ return cp; }
    }
}

/// A stand-in for Studio's UI thread: an STA thread with a message loop,
/// on which UiThread.Install is called, plus an off-screen owner window.
public static class FakeUi
{
    static Form _owner;
    static Form _dialog;
    public static volatile bool Release;
    static Thread _thread;

    public static void Start(MethodInfo install)
    {
        var ready = new ManualResetEvent(false);
        _thread = new Thread(() =>
        {
            install.Invoke(null, null);
            _owner = new QuietForm("Fake Studio", true);
            _owner.Shown += (s, e) => ready.Set();
            Application.Run(_owner);
        });
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.IsBackground = true;
        _thread.Start();
        if (!ready.WaitOne(10000)) throw new Exception("fake UI thread did not start");
    }

    static void OnUi(Action a) { _owner.Invoke(a); }

    /// Shows a window owned by the fake Studio; disableOwner makes it modal-like.
    public static void Show(string title, string text, bool caption, bool progress, bool disableOwner)
    {
        OnUi(() =>
        {
            _dialog = new QuietForm(title, caption);
            var label = new Label { Text = text, AutoSize = true, Location = new System.Drawing.Point(10, 10) };
            _dialog.Controls.Add(label);
            _dialog.Controls.Add(new Button { Text = "&Yes", Location = new System.Drawing.Point(10, 60) });
            _dialog.Controls.Add(new Button { Text = "&No", Location = new System.Drawing.Point(100, 60) });
            if (progress) _dialog.Controls.Add(new ProgressBar { Location = new System.Drawing.Point(10, 100), Width = 200 });
            _dialog.Show(_owner);
            if (disableOwner) _owner.Enabled = false;
        });
    }

    public static void Hide()
    {
        OnUi(() =>
        {
            _owner.Enabled = true;
            if (_dialog != null) { _dialog.Close(); _dialog.Dispose(); _dialog = null; }
        });
    }

    /// For StudioUiCall: shows the window like a Studio message box would,
    /// pumps messages until Release, then closes it.
    public static bool ModalBody()
    {
        Show("Save changes", "Do you want to save the changes to spec.docx?", true, false, true);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!Release && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(20); }
        Hide();
        return true;
    }

    // Calls for StudioUiCall, as C# delegates: a PowerShell script block has no
    // runspace on the UI thread or the thread pool.
    public static readonly Func<bool> Quick = () => { Thread.Sleep(10); return true; };
    public static readonly Func<bool> Hang3s = () => { Thread.Sleep(3000); return true; };
    public static readonly Func<bool> Throws = () => { throw new InvalidOperationException("Studio said no"); };
    public static readonly Func<bool> Modal = ModalBody;
    public static void ReleaseAfter(int ms) { System.Threading.Tasks.Task.Run(() => { Thread.Sleep(ms); Release = true; }); }
    public static System.Threading.Tasks.Task Failing() { return System.Threading.Tasks.Task.Run(() => { Thread.Sleep(100); throw new InvalidOperationException("boom"); }); }

    public static void Stop() { try { OnUi(() => _owner.Close()); } catch { } }
}
'@
[DttResolver]::Register(@((Split-Path $Dll), $studio))
$plugin = [Reflection.Assembly]::LoadFrom($Dll)
# Its own data folder: without Studio the plugin notes in its diagnostic log that
# the editor cannot be reached, and that line went into the real log.
$dataRoot = Join-Path $env:TEMP ("sv-document-tools-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $dataRoot | Out-Null
$plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set').Invoke($null, @([string]$dataRoot)) | Out-Null
$Static = [Reflection.BindingFlags]'Public,NonPublic,Static'
$Inst = [Reflection.BindingFlags]'Public,NonPublic,Instance'
function T([string]$n) { $plugin.GetType($n, $true) }
$EdDocs = T 'Supervertaler.Trados.Core.EditorDocuments'
$DocT = $EdDocs.GetNestedType('Doc', [Reflection.BindingFlags]'NonPublic')
$Dlg = T 'Supervertaler.Trados.Core.StudioDialogs'
$Call = T 'Supervertaler.Trados.Core.StudioUiCall'
$Gate = T 'Supervertaler.Trados.Core.DocumentGate'
$Part = T 'Supervertaler.Trados.AiAssistantViewPart'
$Bridge = T 'Supervertaler.Trados.Core.SupervertalerBridge'

$fails = 0; $checks = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

function NewDoc([string]$id, [string[]]$files, [bool]$unsaved = $false, [string]$proj = 'PROJ-001', [string]$projFile = 'C:\Work\PROJ-001\PROJ-001.sdlproj') {
    $d = [Activator]::CreateInstance($DocT, $true)
    $d.Id = $id; $d.Unsaved = $unsaved; $d.ProjectName = $proj; $d.ProjectFile = $projFile; $d.Language = 'en-GB'
    $list = New-Object 'System.Collections.Generic.List[string]'
    foreach ($f in $files) { $list.Add($f) }
    $d.Files = $list
    return $d
}
function DocList($items) {
    $l = [Activator]::CreateInstance([System.Collections.Generic.List``1].MakeGenericType($DocT))
    foreach ($i in $items) { $l.Add($i) }
    return ,$l
}
$mMatch = $EdDocs.GetMethod('Match', $Static)
function Match($q, $list) { $mMatch.Invoke($null, @([string]$q, $list)) }

# ---- M: which document -------------------------------------------------------------
$a = NewDoc 'aaaa1111' @('spec.docx.sdlxliff')
$b = NewDoc 'bbbb2222' @('claims.docx.sdlxliff', 'manuals\intro.txt.sdlxliff', 'abstract.docx.sdlxliff')
$c = NewDoc 'cccc3333' @('other\claims.docx.sdlxliff') $false 'Acme' 'C:\Work\Acme\Acme.sdlproj'
$docs = DocList @($a, $b, $c)

$r = Match 'aaaa1111' $docs; Check ($r.Doc.Id -eq 'aaaa1111') 'M1 by id'
$r = Match 'BBBB2222' $docs; Check ($r.Doc.Id -eq 'bbbb2222') 'M2 by id, any case'
$r = Match 'spec.docx' $docs; Check ($r.Doc.Id -eq 'aaaa1111') 'M3 by file name without .sdlxliff'
$r = Match 'spec.docx.sdlxliff' $docs; Check ($r.Doc.Id -eq 'aaaa1111') 'M4 by file name with .sdlxliff'
$r = Match 'manuals/intro.txt' $docs; Check ($r.Doc.Id -eq 'bbbb2222') 'M5 by folder/name (forward slash)'
$r = Match 'intro.txt' $docs; Check ($r.Doc.Id -eq 'bbbb2222') 'M6 by name alone when it is in a subfolder'
$r = Match 'claims.docx' $docs
Check ($null -eq $r.Doc -and $r.Error -like '*2 open documents*bbbb2222*cccc3333*') "M7 a name in two documents is refused with both ids: $($r.Error)"
$r = Match 'other\claims.docx' $docs; Check ($r.Doc.Id -eq 'cccc3333') 'M8 the folder settles it'
$r = Match 'spec' $docs
Check ($null -eq $r.Doc -and $r.Error -like '*No open document*"spec"*Open documents:*aaaa1111*') "M9 no partial names; the reply lists what is open: $($r.Error)"
$r = Match '' $docs; Check ($null -eq $r.Doc -and $r.Error -like 'Say which document*Open documents*') 'M10 empty request asks which, with the list'
$r = Match 'spec.docx' (DocList @()); Check ($null -eq $r.Doc -and $r.Error -eq "No document is open in Studio's Editor.") 'M11 nothing open'
$r = Match 'spec.docx' $null; Check ($null -eq $r.Doc -and $r.Error -like 'No document*') 'M12 null list: no exception'

$mId = $EdDocs.GetMethod('IdFor', $Static)
$g1 = [Guid]'00000000-0000-0000-0000-0000000000b2'; $g2 = [Guid]'00000000-0000-0000-0000-0000000000a1'
$ids1 = [Guid[]]@($g1, $g2); $ids2 = [Guid[]]@($g2, $g1)
$i1 = $mId.Invoke($null, @(,[Collections.Generic.IEnumerable[Guid]]$ids1)); $i2 = $mId.Invoke($null, @(,[Collections.Generic.IEnumerable[Guid]]$ids2))
Check ($i1 -eq $i2 -and $i1 -eq '000000000000000000000000000000a1') "M13 the id does not depend on file order ($i1)"
Check ($null -eq $mId.Invoke($null, @(,[Collections.Generic.IEnumerable[Guid]]([Guid[]]@())))) 'M14 no files: no id'

# Scale: 200 open documents of 200 files each (40,000 names).
$many = DocList @()
for ($i = 0; $i -lt 200; $i++) {
    $fs = New-Object 'System.Collections.Generic.List[string]'
    for ($j = 0; $j -lt 200; $j++) { $fs.Add("batch$i\file$j.docx.sdlxliff") }
    $d = NewDoc ('{0:x32}' -f $i) @(); $d.Files = $fs; $many.Add($d)
}
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Match 'batch199\file199.docx' $many
$r2 = Match 'nothing-like-this' $many
$sw.Stop()
Check ($r.Doc.Id -eq ('{0:x32}' -f 199) -and $r2.Error.Length -lt 2000 -and $sw.ElapsedMilliseconds -lt 2000) "M15 200 documents x 200 files: found the last file and refused a miss in $($sw.ElapsedMilliseconds) ms; the refusal stays short ($($r2.Error.Length) chars)"

# ---- R: never lose unsaved work ---------------------------------------------------------
$mRef = $EdDocs.GetMethod('CloseRefusal', $Static)
function Refuse($doc, $save) { $mRef.Invoke($null, @($doc, $save)) }
$clean = NewDoc 'c1' @('spec.docx.sdlxliff') $false
$dirty = NewDoc 'd1' @('spec.docx.sdlxliff') $true
Check ($null -eq (Refuse $clean $null) -and $null -eq (Refuse $clean $false) -and $null -eq (Refuse $clean $true)) 'R1 a clean document closes whatever save says'
$x = Refuse $dirty $null
Check ($x -like '*unsaved changes. Nothing was closed. Pass save: true*') "R2 unsaved, no save: refused - $x"
$x = Refuse $dirty $false
Check ($x -like '*unsaved changes*cannot close a document without asking*Nothing was closed*') "R3 unsaved, save: false: refused, says why - $x"
Check ($null -eq (Refuse $dirty $true)) 'R4 unsaved, save: true: go ahead (saved first)'

$mPRef = $EdDocs.GetMethod('ProjectCloseRefusal', $Static)
$pd = DocList @($clean, $dirty, (NewDoc 'd2' @('claims.docx.sdlxliff') $true))
$x = $mPRef.Invoke($null, @('PROJ-001', $pd, $null))
Check ($x -like '2 open document(s) of project "PROJ-001" have unsaved changes ("spec.docx.sdlxliff"; "claims.docx.sdlxliff")*Pass save: true*') "R5 close_project names the unsaved documents - $x"
$x = $mPRef.Invoke($null, @('PROJ-001', $pd, $false))
Check ($x -like '*cannot close a document without asking*') 'R6 close_project, save: false, unsaved: refused'
Check ($null -eq $mPRef.Invoke($null, @('PROJ-001', $pd, $true)) -and $null -eq $mPRef.Invoke($null, @('PROJ-001', (DocList @($clean)), $null))) 'R7 close_project: save: true, or nothing unsaved: go ahead'
$big = DocList @(); for ($i = 0; $i -lt 30; $i++) { $big.Add((NewDoc "x$i" @("f$i.sdlxliff") $true)) }
$x = $mPRef.Invoke($null, @('PROJ-001', $big, $null))
Check ($x -like '30 open document(s)*and 20 more*' -and $x.Length -lt 800) "R8 30 unsaved documents: 10 named, the rest counted ($($x.Length) chars)"

$mOf = $EdDocs.GetMethod('OfProject', $Static)
$of = $mOf.Invoke($null, @($docs, 'c:/work/proj-001/PROJ-001.SDLPROJ'))
Check ($of.Count -eq 2) 'R9 documents of a project: compared by full path, any case or slash'
$mSP = $EdDocs.GetMethod('SavePatience', $Static)
Check ($mSP.Invoke($null, @([int]1)).TotalSeconds -eq 31 -and $mSP.Invoke($null, @([int]200)).TotalSeconds -eq 120) 'R10 save patience: 30 s + 1 s per file, at most 120 s'

# ---- W: dialogue detection ----------------------------------------------------------
$mCand = $Dlg.GetMethod('IsDialogCandidate', $Static)
Check ($mCand.Invoke($null, @($true, $false, $false)) -and -not $mCand.Invoke($null, @($true, $true, $false)) -and
       -not $mCand.Invoke($null, @($false, $false, $false)) -and -not $mCand.Invoke($null, @($true, $false, $true))) 'W1 rule: title bar + disabled owner + no progress bar'
$mDesc = $Dlg.GetMethod('Describe', $Static)
function Desc($t, [string[]]$x) { $l = New-Object 'System.Collections.Generic.List[string]'; foreach ($s in $x) { $l.Add($s) }; $mDesc.Invoke($null, [object[]]@([string]$t, $l.psobject.BaseObject)) }
$x = Desc 'Trados Studio' @("Do you want to`r`n  save?", '&Yes', '&No', 'Fish && chips', '', '&Yes')
Check ($x -eq '"Trados Studio": Do you want to save? | Yes | No | Fish & chips') "W2 description: whitespace, access keys, && kept, empties and repeats dropped - $x"
Check ((Desc '' @()) -eq '"(untitled window)"') 'W3 no title, no text'
$x = Desc 'T' @(('a' * 1000)); Check ($x.Length -eq 400 -and $x.EndsWith('...')) 'W4 at most 400 characters'

[FakeUi]::Start($plugin.GetType('Supervertaler.Trados.Core.UiThread', $true).GetMethod('Install', $Static))
$mFind = $Dlg.GetMethod('Find', $Static)
try {
    Check ($null -eq $mFind.Invoke($null, $null)) 'W5 nothing shown: no dialogue'
    [FakeUi]::Show('Project upgrade', 'This project was created in an older version.', $true, $false, $true)
    $d = $mFind.Invoke($null, $null)
    Check ($null -ne $d -and $d.Describe() -eq '"Project upgrade": This project was created in an older version. | Yes | No') "W6 a modal-style window is found with its texts - $(if ($d) { $d.Describe() })"
    [FakeUi]::Hide()
    Check ($null -eq $mFind.Invoke($null, $null)) 'W7 answered: gone'
    [FakeUi]::Show('Find', 'a floating pane', $true, $false, $false)
    Check ($null -eq $mFind.Invoke($null, $null)) 'W8 owner still enabled (a floating pane): not a dialogue'
    [FakeUi]::Hide()
    [FakeUi]::Show('Saving', 'Saving files...', $true, $true, $true)
    Check ($null -eq $mFind.Invoke($null, $null)) 'W9 a window with a progress bar: Studio working, not asking'
    [FakeUi]::Hide()
    [FakeUi]::Show('', 'tip', $false, $false, $true)
    Check ($null -eq $mFind.Invoke($null, $null)) 'W10 no title bar: not a dialogue'
    [FakeUi]::Hide()

    # ---- U: the watchdog ----------------------------------------------------------------
    $mRun = $Call.GetMethod('Run', $Static).MakeGenericMethod([bool])
    $max = [TimeSpan]::FromSeconds(10)
    function RunCall($f, [TimeSpan]$timeout, [bool]$stop = $true, $onDialog = $null) {
        $mRun.Invoke($null, @($f, $timeout, $stop, $onDialog, $null))
    }
    $r = RunCall ([FakeUi]::Quick) $max
    Check ($r.Outcome.ToString() -eq 'Done' -and $r.Value -eq $true) 'U1 a call that finishes: Done'
    $r = RunCall ([FakeUi]::Throws) $max
    Check ($r.Outcome.ToString() -eq 'Failed' -and $r.Error.Message -eq 'Studio said no') "U2 a call that throws: Failed, error unwrapped ($($r.Error.GetType().Name))"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = RunCall ([FakeUi]::Hang3s) ([TimeSpan]::FromSeconds(1))
    $t = $sw.ElapsedMilliseconds
    Check ($r.Outcome.ToString() -eq 'TimedOut' -and $t -lt 2000 -and -not $r.Pending.IsCompleted) "U3 a call that hangs: TimedOut after $t ms, still running in 'Studio'"
    Check ($r.Pending.Wait(5000)) 'U4 ... and it finishes later'

    [FakeUi]::Release = $false
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = RunCall ([FakeUi]::Modal) ([TimeSpan]::FromSeconds(20))
    $t = $sw.ElapsedMilliseconds
    Check ($r.Outcome.ToString() -eq 'Dialog' -and $t -ge 1900 -and $t -lt 5000 -and $r.Dialog.Describe() -like '"Save changes": Do you want to save the changes to spec.docx? | Yes | No') "U5 a call that puts up a window: Dialog after $t ms - $(if ($r.Dialog) { $r.Dialog.Describe() })"
    $err = $Call.GetMethod('DialogError', $Static, $null, @([string], [string]), $null).Invoke($null, @('closing "spec.docx"', $r.Dialog.Describe()))
    Check ($err -like 'Studio is showing a window that waits for an answer: "Save changes"*does not answer*closing "spec.docx" is waiting on it*' -and $err -notmatch [char]0x2014) "U6 the error says what Studio shows and what is waiting (no em dash)"

    # G: the gate is held by such a call until Studio returns, not until the tool answers.
    $mTry = $Gate.GetMethod('TryEnter', $Static); $mExit = $Gate.GetMethod('Exit', $Static); $mWhen = $Gate.GetMethod('ExitWhen', $Static)
    $pHeld = $Gate.GetProperty('IsHeld', $Static)
    Check ($mTry.Invoke($null, @('close_document'))) 'G1 free gate: entered'
    Check (-not $mTry.Invoke($null, @('activate_document')) -and $Gate.GetProperty('Holder', $Static).GetValue($null) -eq 'close_document') 'G2 held: a second operation is refused, holder named'
    $mWhen.Invoke($null, @($r.Pending))
    Start-Sleep -Milliseconds 300
    Check ($pHeld.GetValue($null)) 'G3 handed to a call stuck behind a window: still held after the tool answered'
    [FakeUi]::Release = $true
    Check ($r.Pending.Wait(5000)) 'U7 the window answered: the call finishes'
    Start-Sleep -Milliseconds 200
    Check (-not $pHeld.GetValue($null)) 'G4 ... and the gate is free'
    $null = $mTry.Invoke($null, @('x'))
    $failed = [FakeUi]::Failing()
    $mWhen.Invoke($null, @([System.Threading.Tasks.Task]$failed))
    try { $failed.Wait(3000) | Out-Null } catch { }
    Start-Sleep -Milliseconds 200
    Check (-not $pHeld.GetValue($null)) 'G5 released when the call failed too'
    $null = $mTry.Invoke($null, @('x')); $mWhen.Invoke($null, @([System.Threading.Tasks.Task]::CompletedTask))
    Check (-not $pHeld.GetValue($null)) 'G6 released at once when the call had already returned'

    # Keep-waiting mode (open_project's job): reported once, then reported gone.
    [FakeUi]::Release = $false
    $seen = New-Object System.Collections.ArrayList
    # Action<object> serves as Action<Dialog> (contravariance); it runs on this thread.
    $cb = [Action[object]]{ param($dd) [void]$seen.Add($(if ($dd) { $dd.Describe() } else { '<gone>' })) }
    [FakeUi]::ReleaseAfter(3500)
    $r = $mRun.Invoke($null, @([FakeUi]::Modal, [TimeSpan]::FromSeconds(20), $false, $cb, $null))
    Check ($r.Outcome.ToString() -eq 'Done' -and $seen.Count -ge 1 -and $seen[0] -like '"Save changes"*') "U8 keep-waiting mode: the window is reported ($($seen -join ' / ')), the call then finishes"
} catch {
    Write-Host "W/U/G section stopped: $($_.Exception.ToString())"
    $script:fails++
} finally {
    [FakeUi]::Release = $true
    try { [FakeUi]::Hide() } catch { }
}

# ---- T: the tools without Studio -------------------------------------------------------
function Inv($name, $arg) {
    $m = $Part.GetMethod($name, $Static)
    if ($m.GetParameters().Count -eq 0) { return $m.Invoke($null, $null) }
    return $m.Invoke($null, @($arg))
}
$ReqT = T 'Supervertaler.Trados.Core.BridgeDocumentRequest'
function Req($doc, $save, $proj) { $q = [Activator]::CreateInstance($ReqT); $q.Document = $doc; $q.Project = $proj; if ($null -ne $save) { $q.Save = [bool]$save }; $q }
$pHeld = $Gate.GetProperty('IsHeld', $Static)

$x = Inv 'BridgeListDocuments' $null
Check (-not $x.Ok -and $x.Error -like 'Could not read Studio*Editor*') "T1 list_open_documents without Studio: ok false, a sentence - $($x.Error)"
foreach ($tool in 'BridgeActivateDocument', 'BridgeCloseDocument') {
    $x = Inv $tool (Req 'spec.docx' $true $null)
    Check (-not $x.Ok -and $x.Error -like 'Could not read Studio*' -and -not $pHeld.GetValue($null)) "T2 $tool without Studio: ok false, gate left free"
}
$x = Inv 'BridgeCloseProject' (Req $null $null '')
Check (-not $x.Ok -and $x.Error -like 'Say which project*') 'T3 close_project with no project: asks which'
$x = Inv 'BridgeCloseProject' (Req $null $null 'C:\nowhere\PROJ-001.sdlproj')
Check (-not $x.Ok -and -not $pHeld.GetValue($null)) "T4 close_project of a missing project: refused, gate free - $($x.Error)"
$x = Inv 'BridgeActivateDocument' $null
Check (-not $x.Ok -and -not $pHeld.GetValue($null)) 'T5 no request body: no exception'

# Studio busy: a batch task, then open_project, as running jobs.
$JobT = $Part.GetNestedType('RunTaskJob', [Reflection.BindingFlags]'NonPublic')
$mReg = $Part.GetMethod('RegisterJob', $Static)
function FakeJob($task, $friendly) { $j = [Activator]::CreateInstance($JobT, $true); $j.Id = "job$task"; $j.Task = $task; $j.Friendly = $friendly; $j.Status = 'running'; $j.StartedUtc = [DateTime]::UtcNow; [void]$mReg.Invoke($null, @($j)); return $j }
$job = FakeJob 'pretranslate' 'Pre-translate'
$x = Inv 'BridgeCloseDocument' (Req 'spec.docx' $true $null)
Check (-not $x.Ok -and $x.Error -like 'Pre-translate (jobId "jobpretranslate") is still running*before close_document*Nothing was done*') "T6 close_document during a batch task: refused - $($x.Error)"
$x = Inv 'BridgeCloseProject' (Req $null $true 'PROJ-001')
Check (-not $x.Ok -and $x.Error -like '*still running*before close_project*') 'T7 close_project during a batch task: refused'
$x = Inv 'BridgeActivateDocument' (Req 'spec.docx' $null $null)
Check ($x.Error -notlike '*still running*') 'T8 activate_document during a batch task: allowed (it changes no files)'
$job.Status = 'done'; $job.FinishedUtc = [DateTime]::UtcNow
$job = FakeJob 'open-project' 'Open project'
$x = Inv 'BridgeActivateDocument' (Req 'spec.docx' $null $null)
Check (-not $x.Ok -and $x.Error -like 'Open project*still running*before activate_document*') 'T9 activate_document while open_project runs: refused'
$job.Status = 'done'; $job.FinishedUtc = [DateTime]::UtcNow

# Another document operation holds the gate.
$null = $Gate.GetMethod('TryEnter', $Static).Invoke($null, @('close_project'))
$x = Inv 'BridgeCloseDocument' (Req 'spec.docx' $true $null)
Check (-not $x.Ok -and $x.Error -like 'Another document operation (close_project) has not finished*Nothing was done*') "T10 gate held: refused, naming the operation"
$OpenReqT = T 'Supervertaler.Trados.Core.BridgeOpenProjectRequest'
$oq = [Activator]::CreateInstance($OpenReqT); $oq.Project = 'C:\nowhere\PROJ-001.sdlproj'
$x = Inv 'BridgeOpenProject' $oq
Check (-not $x.Ok -and $x.Error -like 'Another document operation (close_project)*') 'T11 open_project refused while a document operation is unfinished'
$Gate.GetMethod('Exit', $Static).Invoke($null, $null)

# Studio shows a window: every changing tool refuses before doing anything, open_project too.
try {
    [FakeUi]::Show('Trados Studio', 'The project is in use by another user.', $true, $false, $true)
    foreach ($tool in 'BridgeActivateDocument', 'BridgeCloseDocument') {
        $x = Inv $tool (Req 'spec.docx' $true $null)
        Check (-not $x.Ok -and $x.Error -like 'Nothing was done. Studio is showing a window*"Trados Studio": The project is in use by another user.*' -and $x.Dialog -like '"Trados Studio"*' -and -not $pHeld.GetValue($null)) "T12 $tool while Studio shows a window: refused with its text"
    }
    $x = Inv 'BridgeOpenProject' $oq
    Check (-not $x.Ok -and $x.Error -like 'Nothing was opened. Studio is showing a window*in use by another user*' -and $x.Dialog) 'T13 open_project while Studio shows a window: refused, nothing started'
} finally { [FakeUi]::Hide() }

# JSON both ways, as the bridge reads and writes it.
$ser = { param($type, $obj) $s = New-Object System.Runtime.Serialization.Json.DataContractJsonSerializer($type); $ms = New-Object IO.MemoryStream; $s.WriteObject($ms, $obj); [Text.Encoding]::UTF8.GetString($ms.ToArray()) }
$des = { param($type, $json) $s = New-Object System.Runtime.Serialization.Json.DataContractJsonSerializer($type); $s.ReadObject((New-Object IO.MemoryStream (,[Text.Encoding]::UTF8.GetBytes($json)))) }
$q = & $des $ReqT '{"document":"spec.docx"}'; Check ($null -eq $q.Save) 'T14 save omitted = null (refuse if unsaved)'
$q = & $des $ReqT '{"document":"spec.docx","save":false}'; Check ($q.Save -eq $false) 'T15 save: false is false, not omitted'
$q = & $des $ReqT '{"document":"spec.docx","save":true}'; Check ($q.Save -eq $true) 'T16 save: true'
$o = & $des $OpenReqT '{"project":"PROJ-001"}'; Check ($null -eq $o.Merged -and -not $o.Register) 'T17 open_project: merged omitted = merged (as before), register off'
$o = & $des $OpenReqT '{"project":"PROJ-001","merged":false,"register":true}'; Check ($o.Merged -eq $false -and $o.Register) 'T18 open_project: merged false, register true'
$RespT = T 'Supervertaler.Trados.Core.BridgeDocumentsResponse'
$resp = [Activator]::CreateInstance($RespT); $resp.Ok = $true
$resp.OpenDocuments = $Part.GetMethod('ToBridge', $Static).Invoke($null, [object[]]@(,$many.psobject.BaseObject))
$json = & $ser $RespT $resp
$bd = $resp.OpenDocuments
Check ($bd.Count -eq 200 -and $bd[0].FileCount -eq 200 -and $bd[0].Files.Count -eq 20 -and $json.Length -lt 1500000) "T19 200 documents x 200 files: 20 names each, counts kept; reply $([int]($json.Length/1024)) KB"

$mNeeds = $Bridge.GetMethod('NeedsNoEditor', $Static)
Check ((@('/v1/documents', '/v1/activate-document', '/v1/close-document', '/v1/close-project') | Where-Object { -not $mNeeds.Invoke($null, @([string]$_)) }).Count -eq 0) 'T20 the document endpoints work before the AI Assistant pane exists'

# The tool registry the MCP server serves.
$reg = Get-Content -Raw -Encoding UTF8 (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Supervertaler.Trados\Resources\mcp-tools.json') | ConvertFrom-Json
$byName = @{}; foreach ($t in $reg.tools) { $byName[$t.name] = $t }
$want = @{ list_open_documents = @('read', 'GET', '/v1/documents', ''); activate_document = @('write', 'POST', '/v1/activate-document', 'document');
           close_document = @('write', 'POST', '/v1/close-document', 'document'); close_project = @('write', 'POST', '/v1/close-project', 'project') }
$bad = @(); foreach ($k in $want.Keys) { $t = $byName[$k]; $w = $want[$k]
    if (-not $t -or $t.access -ne $w[0] -or $t.method -ne $w[1] -or $t.path -ne $w[2] -or (($t.inputSchema.required -join ',') -ne $w[3])) { $bad += $k } }
Check ($bad.Count -eq 0 -and $reg.tools.Count -eq ($byName.Keys.Count)) "T21 registry: the four tools, access, method, path, required ($($bad -join ', '))"
$op = $byName['open_project'].inputSchema.properties
Check ($op.merged.type -eq 'boolean' -and $op.register.type -eq 'boolean') 'T22 open_project has merged and register'
$emDash = [string][char]0x2014
Check ((@($reg.tools | Where-Object { $_.name -in @('open_project', 'list_open_documents', 'activate_document', 'close_document', 'close_project') -and $_.description.Contains($emDash) })).Count -eq 0) 'T23 no em dash in the new descriptions'

$mNote = $Part.GetMethod('OpenProjectDoneNote', $Static)
$none = New-Object 'System.Collections.Generic.List[string]'
$n = $mNote.Invoke($null, @('PROJ-001', $true, 3, 'en-GB', $true, $none.psobject.BaseObject))
Check ($n -like 'Project "PROJ-001" is open in Studio (it was added to Studio''s Projects list), with 3 en-GB files open in the Editor, each in its own tab*activate_document*') "T24 done note, separate tabs, registered - $n"
$n = $mNote.Invoke($null, @('PROJ-001', $false, 3, 'en-GB', $false, $none.psobject.BaseObject))
Check ($n -like '*3 en-GB files open in the Editor as one document.*') 'T25 done note, merged'
$nl = New-Object 'System.Collections.Generic.List[string]'; $nl.Add('claims.docx.sdlxliff')
$n = $mNote.Invoke($null, @('PROJ-001', $false, 1, 'en-GB', $false, $nl.psobject.BaseObject))
Check ($n -like '*its en-GB file open in the Editor*had not shown 1 of them*claims.docx.sdlxliff*list_open_documents*') 'T26 done note names files Studio had not shown yet'

# close_project closes the project's documents and nothing else (Michael, 12 Dec 2026):
# Studio's ProjectsController.Close also calls IProject.Archive, which marks the project
# archived and drops it from the Projects list. No method in the plugin may call either,
# except the example project's "Start afresh" (ExampleProjectStudio), which removes its
# own example project from the list on purpose. Read from the IL (call/callvirt tokens),
# so it holds without a running Studio.
function CallsIn($m) {
    $out = @()
    try { $body = $m.GetMethodBody() } catch { return $out }
    if (-not $body) { return $out }
    $il = $body.GetILAsByteArray()
    $tArgs = if ($m.DeclaringType.IsGenericType) { $m.DeclaringType.GetGenericArguments() } else { $null }
    $mArgs = if ($m.IsGenericMethod) { $m.GetGenericArguments() } else { $null }
    for ($i = 0; $i -le $il.Length - 5; $i++) {
        if ($il[$i] -ne 0x28 -and $il[$i] -ne 0x6F) { continue }
        $tok = [BitConverter]::ToInt32($il, $i + 1)
        if (($tok -band 0xFF000000) -notin 0x06000000, 0x0A000000, 0x2B000000) { continue }
        try { $r = $m.Module.ResolveMethod($tok, $tArgs, $mArgs); $out += "$($r.DeclaringType.FullName)::$($r.Name)" } catch { }
    }
    return $out
}
$allTypes = try { $plugin.GetTypes() } catch [Reflection.ReflectionTypeLoadException] { $_.Exception.Types | Where-Object { $_ } }
$every = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance,DeclaredOnly'
$archiving = @(); $closesEditorDocs = $false
foreach ($t in $allTypes) {
    if ($t.FullName -like 'Supervertaler.Trados.Core.ExampleProjectStudio*') { continue }
    foreach ($m in @($t.GetMethods($every)) + @($t.GetConstructors($every))) {
        foreach ($c in CallsIn $m) {
            if ($c -like '*.ProjectsController::Close' -or $c -like '*::Archive' -and $c -like 'Sdl.*') { $archiving += "$($t.Name).$($m.Name) -> $c" }
            if ($t.FullName -like 'Supervertaler.Trados.Core.EditorDocumentsStudio*' -and $c -like '*.EditorController::Close') { $closesEditorDocs = $true }
        }
    }
}
Check ($closesEditorDocs) 'T27 the IL scan works: EditorDocumentsStudio closes documents with EditorController.Close'
Check ($archiving.Count -eq 0) "T28 close_project leaves the project's status and Projects-list entry alone: nothing calls ProjectsController.Close or IProject.Archive $($archiving -join '; ')"
$cp = $byName['close_project'].description
Check ($cp -like '*NOT archived*' -and $cp -like '*status unchanged*' -and $cp -notlike '*removes the project*') 'T29 close_project description: documents only, project unchanged'

# ---- S: save_document never waits on a Save As window (12 Dec 2026) ----------------------
# Studio's Generate Target Translations (export_target) makes the generated native file the
# newest version of each target file; an open document then has no SDLXLIFF to save to and
# Studio answers Save with a modal Save As. Writes a few files to a temp folder it deletes.
$DS = T 'Supervertaler.Trados.Core.DocumentSave'
$TgtT = $DS.GetNestedType('Target', [Reflection.BindingFlags]'NonPublic')
function Tgt($display, $path) { $t = [Activator]::CreateInstance($TgtT, $true); $t.Display = $display; $t.Path = $path; $t }
function TgtList($items) { $l = [Activator]::CreateInstance([System.Collections.Generic.List``1].MakeGenericType($TgtT)); foreach ($i in $items) { $l.Add($i) }; return ,$l }
$mPath = $DS.GetMethod('PathRefusal', $Static)
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("sv-save-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force (Join-Path $tmp 'en-GB') | Out-Null
try {
    $sdl = Join-Path $tmp 'en-GB\page.html.sdlxliff'; Set-Content -LiteralPath $sdl 'x'
    $native = Join-Path $tmp 'en-GB\page.html'; Set-Content -LiteralPath $native 'x'
    $ok = TgtList @((Tgt 'page.html.sdlxliff' $sdl), (Tgt 'b.docx.sdlxliff' 'C:\Work\PROJ-001\en-GB\b.docx.SDLXLIFF'))
    Check ($null -eq $mPath.Invoke($null, @('"page.html.sdlxliff"', $ok))) 'S1 every file an SDLXLIFF (any case): Studio can save without asking'
    $x = $mPath.Invoke($null, @('"page.html.sdlxliff"', (TgtList @((Tgt 'page.html.sdlxliff' $native)))))
    Check ($x -like 'Nothing was saved. Studio has no SDLXLIFF file to save "page.html.sdlxliff" to*"page.html" as the current version*export_target*Save As*choosing*page.html.sdlxliff.') "S2 native current version: refused, names the cause and the SDLXLIFF to choose - $x"
    $x = $mPath.Invoke($null, @('the document', (TgtList @((Tgt 'a' 'C:\nowhere\a.html'), (Tgt 'b' $null), (Tgt 'c' $sdl)))))
    Check ($x -like '*(and 1 more of its files)*' -and $x -notlike '*choosing*') 'S3 several bad files counted; no SDLXLIFF beside: no path suggested'
    Check ($null -ne $mPath.Invoke($null, @('d', (TgtList @((Tgt 'x' ''))))) -and $null -eq $mPath.Invoke($null, @('d', (TgtList @())))) 'S4 an empty path is refused; a document with no files is not'

    $mWT = $DS.GetMethod('WriteTimes', $Static); $mUn = $DS.GetMethod('Unconfirmed', $Static)
    $files = TgtList @((Tgt 'page' $sdl), (Tgt 'gone' (Join-Path $tmp 'missing.sdlxliff')))
    $before = $mWT.Invoke($null, [object[]](,$files))
    Check ($null -ne $mUn.Invoke($null, @('"page"', $before, $mWT.Invoke($null, [object[]](,$files))))) 'S5 nothing written: the save is not confirmed'
    [IO.File]::SetLastWriteTimeUtc($sdl, [DateTime]::UtcNow.AddSeconds(5))
    Check ($null -eq $mUn.Invoke($null, @('"page"', $before, $mWT.Invoke($null, [object[]](,$files))))) 'S6 one file written: confirmed (an untouched file of a merged document is fine)'
    $x = $mUn.Invoke($null, @('"page"', $mWT.Invoke($null, [object[]](,(TgtList @()))), $null))
    Check ($x -like '*none of its files could be checked*') 'S7 nothing to check: not confirmed'
} finally { Remove-Item -Recurse -Force -LiteralPath $tmp -ErrorAction SilentlyContinue }

$mExp = $DS.GetMethod('ExportRefusal', $Static)
Check ($null -eq $mExp.Invoke($null, [object[]]@('PROJ-001', (DocList @())))) 'S8 export_target with no document of the project open: allowed'
$x = $mExp.Invoke($null, [object[]]@('PROJ-001', (DocList @((NewDoc 'e1' @('a.html.sdlxliff') $true), (NewDoc 'e2' @('b.html.sdlxliff'))))))
Check ($x -like 'export_target was not started: 2 document(s) of project "PROJ-001"*"a.html.sdlxliff"*1 with unsaved changes*close_project with save: true*with project*') "S9 export_target with documents open: refused, names the project, says how to proceed - $x"

$mAF = $DS.GetMethod('ActiveFileName', $Static)
function Names([string[]]$n) { $l = New-Object 'System.Collections.Generic.List[string]'; foreach ($s in $n) { $l.Add($s) }; return ,$l.psobject.BaseObject }
Check ($mAF.Invoke($null, @('seg.docx', (Names @('a', 'b')))) -eq 'seg.docx' -and
       $mAF.Invoke($null, @($null, (Names @('page.html.sdlxliff')))) -eq 'page.html.sdlxliff' -and
       $mAF.Invoke($null, @($null, (Names @('a', '', 'b', 'c')))) -eq 'a (+2 more)' -and
       $null -eq $mAF.Invoke($null, @($null, $null))) 'S10 activeFile: the active segment''s file, else the document''s files (an API-opened document has no active segment)'

$x = Inv 'BridgeSaveActiveDocument' $null
Check (-not $x.Ok -and $x.Error -like 'Could not read Studio*' -and -not $pHeld.GetValue($null)) "S11 save_document without Studio: ok false, gate free - $($x.Error)"
$job = FakeJob 'export-target' 'Generate target translations'
$x = Inv 'BridgeSaveActiveDocument' $null
Check (-not $x.Ok -and $x.Error -like '*still running*before save_document*') 'S12 save_document while a batch task runs: refused'
$job.Status = 'done'; $job.FinishedUtc = [DateTime]::UtcNow
$null = $Gate.GetMethod('TryEnter', $Static).Invoke($null, @('close_document'))
$x = Inv 'BridgeSaveActiveDocument' $null
Check (-not $x.Ok -and $x.Error -like 'Another document operation (close_document)*') 'S13 save_document while another document operation is unfinished: refused'
$Gate.GetMethod('Exit', $Static).Invoke($null, $null)
$sw = [Diagnostics.Stopwatch]::StartNew()
try {
    [FakeUi]::Show('Save As', 'File name:', $true, $false, $true)
    $x = Inv 'BridgeSaveActiveDocument' $null
    Check (-not $x.Ok -and $x.Error -like 'Nothing was done. Studio is showing a window*"Save As"*' -and $sw.ElapsedMilliseconds -lt 3000 -and -not $pHeld.GetValue($null)) "S14 save_document while Studio shows a window: refused at once with its title ($($sw.ElapsedMilliseconds) ms)"
} finally { [FakeUi]::Hide() }
$sd = $byName['save_document'].description; $ex = $byName['export_target'].description
Check ($sd -like '*Save As*' -and $sd -notlike '*right before a batch task / export*') 'S15 save_document description: no "save, then export with the document open" advice; explains the refusal'
Check ($ex -like '*open in the Editor*close_project*') 'S16 export_target description: close the documents first'

# ---- B: batch tasks on a named project (214) ------------------------------------------
# export_target, analyze_files, pretranslate and update_tm take an optional project, so they
# can reach a project whose documents are closed while another project's document is open.
foreach ($n in 'export_target', 'analyze_files', 'pretranslate', 'update_tm') {
    $pp = $byName[$n].inputSchema.properties.project
    Check ($null -ne $pp -and $pp.type -eq 'string' -and $pp.description -like '*Projects list*' -and @($byName[$n].inputSchema.required) -notcontains 'project') "B1 $n has an optional project (name or .sdlproj)"
}
Check ($byName['export_target'].description -like '*pass project*another project*' -and $byName['analyze_files'].description -like '*named in project*') 'B2 export_target / analyze_files descriptions say when to pass project'
$RtReqT = T 'Supervertaler.Trados.Core.BridgeRunTaskRequest'
Check ($null -ne $RtReqT.GetProperty('Project')) 'B3 the bridge request carries project'
$pane = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($Part)
$mRun = $Part.GetMethod('BridgeRunTask', $Inst)
function RunTask($task, $proj) { $q = [Activator]::CreateInstance($RtReqT); $q.Task = $task; $q.Project = $proj; $mRun.Invoke($pane, @($q)) }
$x = RunTask 'export-target' 'PROJ-001'
Check (-not $x.Ok -and $x.Error -like 'Generate target translations was not started: No project*"PROJ-001"*' -and -not $x.Started) "B4 a project that cannot be found: refused, nothing started - $($x.Error)"
$x = RunTask 'pretranslate' $null
Check (-not $x.Ok -and $x.Error -like 'Pre-translate was not started*' -and $x.Error -notlike '*"?"*' -and $x.Error -notlike '*target of an invocation*' -and -not $x.Started) "B5 no project and none open: refused, says to pass project - $($x.Error)"
$x = RunTask 'analyze' '   '
Check (-not $x.Ok -and $x.Error -like 'Analyse Files was not started*' -and $x.Error -notlike '*Nothing was started. *Projects list*') "B6 a blank project counts as omitted - $($x.Error)"

# ---- N: "not a bilingual file" points to Revert to SDLXLIFF (214) -------------------------
# After Generate Target Translations Studio will not open the file again; open_project's
# error adds where Studio's own way back is.
$PO = T 'Supervertaler.Trados.Core.ProjectOpener'
$mNB = $PO.GetMethod('NotBilingualHint', $Static)
$h = $mNB.Invoke($null, @('The translatable file pagina.html is not a bilingual file.'))
Check ($h -like ' To open it again*Files view*Revert to SDLXLIFF (Home > File Actions)*does not do this for you.') "N1 Studio's 'not a bilingual file': the hint names Revert to SDLXLIFF - $h"
Check ($mNB.Invoke($null, @('THE TRANSLATABLE FILE X IS NOT A BILINGUAL FILE')) -ne '') 'N2 matched in any case'
Check ($mNB.Invoke($null, @('The project is in use by another user.')) -eq '' -and $mNB.Invoke($null, @('')) -eq '' -and $mNB.Invoke($null, @([string]$null)) -eq '') 'N3 any other message, or none: no hint'

[FakeUi]::Stop()
Check (Test-Path -LiteralPath (Join-Path $dataRoot 'trados\logs\diagnostic.log')) "Z the plugin's log lines went to the test's own data folder"
try { Remove-Item -LiteralPath $dataRoot -Recurse -Force -ErrorAction Stop } catch { Write-Host "note: could not delete $dataRoot" }
Write-Host ""
Write-Host "$($checks - $fails)/$checks passed"
if ($fails -gt 0) { exit 1 }
