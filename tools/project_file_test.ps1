# SuperMemory project files and approved banks (212).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\project_file_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\project_file_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# A bank whose brief.md says "approved: true" holds only client-approved rules,
# so Supervertaler writes nothing into its own files. Quick Add and Add segments
# then write to the project's own file in it, projects\<project>.md, which goes
# with that project's jobs only. Asked for by an agency with revisers. Core's
# tests (core\tests\ProjectFileTests.cs) cover reading, the prompt, the budget
# and BankFileStore; this pins the plugin's part:
#
#   A  Quick Add's window: an approved bank sends the row to the project file
#      (ProjectFile), says so on its destination line, and refuses a background
#      note or a missing project; an ordinary bank and _shared are unchanged.
#   B  Add segments' window: an approved bank's target is the project file, its
#      destination line says so; with no project open it is a problem, not a
#      write into brief.md; an ordinary bank still targets brief.md.
#   C  The other writers (chat answer, harvest, figures.md) are refused on an
#      approved bank, with the reason, and allowed on any other.
#   D  The cached SuperMemory block notices a change to the project file (a
#      Quick Add during a job), and tells two projects apart.
#   E  Add segments' figures count the project file among the bank's own files.
#   F  A bank selection that could not reach a model is not kept for the
#      document, says why first in the log; a timeout and "no model" are kept.
#
# Each Studio build runs in its own process, in a temp data folder set
# in-process; the parent checks the real banks are untouched afterwards.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-project-file-test"),
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$Root = [IO.Path]::GetFullPath($Root)
if ($Root -like '*SynologyDrive*' -or $Root -like 'D:\Supervertaler*' -or $Root.Length -lt 10) { throw "Refusing to use $Root as the test root." }

function PowerShellFor([string]$dll) {
    if ($dll -like '*Studio19*') { Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
    else { Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
}

if (-not $Child) {
    $dlls = @()
    if ($Dll) { $dlls = @([IO.Path]::GetFullPath($Dll)) }
    else {
        foreach ($v in @('Studio17', 'Studio18', 'Studio19')) {
            $d = Join-Path $repo "src\Supervertaler.Trados\bin\$v\Release\Supervertaler.Trados.dll"
            if (Test-Path -LiteralPath $d) { $dlls += $d }
        }
    }
    if ($dlls.Count -eq 0) { throw "No plugin build found; build first." }

    # The translator's banks, on either laptop: they must not change.
    $realBanks = @('C:\Users\mbeijer\SynologyDrive\Supervertaler\memory-banks', 'D:\SynologyDrive\Supervertaler\memory-banks', 'D:\Supervertaler\memory-banks')
    function Snapshot {
        $out = @()
        foreach ($b in $realBanks) {
            if (Test-Path -LiteralPath $b) {
                $out += @(Get-ChildItem -LiteralPath $b -Recurse -Force -ErrorAction SilentlyContinue |
                    ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" })
            }
        }
        return $out
    }
    $before = @(Snapshot)

    $total = 0; $failed = 0; $bad = $false
    foreach ($d in $dlls) {
        $sub = Join-Path $Root ([IO.Path]::GetFileName((Split-Path -Parent (Split-Path -Parent $d))))
        Write-Host "=== $d"
        $out = & (PowerShellFor $d) -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $d -Root $sub 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL the run for $d gave no result (killed? see Protection history)"; $bad = $true; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }

    $after = @(Snapshot)
    $same = (Compare-Object $before $after) -eq $null
    $total++; if (-not $same) { $failed++ }
    Write-Host "$(if ($same) {'PASS'} else {'FAIL'}) the real memory banks are untouched"
    Write-Host ""
    Write-Host "$total checks over $($dlls.Count) build(s), $failed failed"
    if ($failed -gt 0 -or $bad) { exit 1 }
    exit 0
}

# ════════════════════════════════════════════════════════════════════════
# Child: one build.
# ════════════════════════════════════════════════════════════════════════
$studioDirs = @()
foreach ($pf in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
    foreach ($v in @('Studio17', 'Studio18', 'Studio19')) {
        $d = Join-Path $pf "Trados\Trados Studio\$v"
        if (Test-Path $d) { $studioDirs += $d }
    }
}
$own = ([IO.Path]::GetFileName((Split-Path -Parent (Split-Path -Parent $Dll))))
$studioDirs = @($studioDirs | Where-Object { $_ -like "*\$own" }) + @($studioDirs | Where-Object { $_ -notlike "*\$own" })
$pluginDir = Split-Path -Parent $Dll
$script:probed = @{}
[AppDomain]::CurrentDomain.add_AssemblyResolve([System.ResolveEventHandler] {
    param($s, $e)
    $name = ($e.Name -split ',')[0]
    if ($script:probed.ContainsKey($name)) { return $null }
    $script:probed[$name] = $true
    foreach ($dir in @($pluginDir) + $studioDirs) {
        $c = Join-Path $dir "$name.dll"
        if (Test-Path $c) { try { return [Reflection.Assembly]::LoadFrom($c) } catch { return $null } }
    }
    return $null
})
Add-Type -AssemblyName System.Windows.Forms

$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$Any = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T($name) { return $plugin.GetType($name, $true) }

$paths   = T 'Supervertaler.Core.SupervertalerPaths'
$svcT    = T 'Supervertaler.Trados.Settings.SettingsService'
$tlsT    = T 'Supervertaler.Trados.Settings.TermLensSettings'
$aiT     = T 'Supervertaler.Trados.Settings.AiSettings'
$viewT   = T 'Supervertaler.Trados.AiAssistantViewPart'
$quickT  = T 'Supervertaler.Trados.Controls.SuperMemoryQuickAddDialog'
$segDlgT = T 'Supervertaler.Trados.Controls.SuperMemoryAddSegmentsDialog'
$segT    = T 'Supervertaler.Trados.Core.ReferenceSegment'
$refT    = T 'Supervertaler.Trados.Core.ReferenceTranslations'
$ctxT    = T 'Supervertaler.Trados.Core.TranslationBankContext'

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Root | Out-Null

$Project = 'PROJ-001 Acme'
$ProjectFile = "projects/$Project.md"
$nl = "`r`n"

$script:n = 0
function Fresh {
    $script:n++
    $data = Join-Path $Root ("d" + $script:n)
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    $paths.GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    $paths.GetField('_contentRoot', $Any).SetValue($null, [string]$data)
    $banks = $paths.GetProperty('MemoryBanksDir', $Any).GetValue($null)
    if ($banks -ne (Join-Path $data 'memory-banks')) { throw "Not pointed at the temp folder: $banks" }
    New-Item -ItemType Directory -Force -Path (Join-Path $banks '_shared') | Out-Null
    return $banks
}
function MakeBank($banks, $name, [switch]$Approved) {
    $dir = Join-Path $banks $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $front = if ($Approved) { "---${nl}approved: true${nl}---${nl}" } else { "" }
    [IO.File]::WriteAllText((Join-Path $dir 'brief.md'), "$front# $name${nl}${nl}Formal register.${nl}")
    [IO.File]::WriteAllText((Join-Path $dir 'terminology.md'), "| Source | Target | Scope | Note |$nl|---|---|---|---|$nl| hellingmeter | inclinometer | client | |$nl")
    return $dir
}
function UseSetting($active) {
    $s = [Activator]::CreateInstance($tlsT)
    $ai = [Activator]::CreateInstance($aiT)
    $ai.ActiveMemoryBankName = $active
    $tlsT.GetProperty('AiSettings').SetValue($s, $ai)
    $svcT.GetField('_current', $Any).SetValue($null, $s)
}

try {
    # ---- A. Quick Add's window ------------------------------------------------
    $banks = Fresh
    MakeBank $banks 'acme' -Approved | Out-Null
    MakeBank $banks 'beta' | Out-Null
    UseSetting 'acme'
    $qctor = @($quickT.GetConstructors($Any) | Where-Object { $_.GetParameters().Count -eq 8 })[0]
    $refusal = $quickT.GetMethod('ApprovedRefusal', $Any)
    $chkRaw = $quickT.GetField('_chkRawNote', $Any)
    $cmb = $quickT.GetField('_cmbBank', $Any)
    $lblF = $quickT.GetField('_lblDestination', $Any)

    $d = $qctor.Invoke([object[]]@('hellingmeter', 'tilt gauge', $null, 'English', 'Dutch', 'acme', $null, $Project))
    Check ($d.SelectedBankIsApproved) 'A an approved bank is seen as approved'
    Check ($d.ProjectFile -eq $ProjectFile) "A its row goes to the project file: $($d.ProjectFile)"
    Check ($lblF.GetValue($d).Text -like "*$ProjectFile*acme*this project only*") "A and the destination line says so: $($lblF.GetValue($d).Text)"
    Check ($null -eq $refusal.Invoke($d, @())) 'A nothing stops the row'
    $chkRaw.GetValue($d).Checked = $true
    $why = $refusal.Invoke($d, @())
    Check ($why -like '*approved*background*') "A a background note into an approved bank is refused: $why"
    Check ($lblF.GetValue($d).Text -like '*approved*does not write*') "A and the line says it: $($lblF.GetValue($d).Text)"
    $chkRaw.GetValue($d).Checked = $false

    # Another bank chosen in the same window: the old behaviour.
    $combo = $cmb.GetValue($d)
    $combo.SelectedIndex = @(0..($combo.Items.Count - 1) | Where-Object { "$($combo.Items[$_])" -eq 'beta' })[0]
    Check (-not $d.SelectedBankIsApproved -and $null -eq $d.ProjectFile) 'A an ordinary bank: terminology.md, as before'
    Check ($lblF.GetValue($d).Text -like '*terminology.md*beta*') "A and its line: $($lblF.GetValue($d).Text)"
    $combo.SelectedIndex = $combo.Items.Count - 1
    Check (-not $d.SelectedBankIsApproved -and $null -eq $d.ProjectFile) '_shared is never approved, never has a project file'
    $d.Dispose()

    $d = $qctor.Invoke([object[]]@('hellingmeter', 'tilt gauge', $null, 'English', 'Dutch', 'acme', $null, $null))
    Check ($null -eq $d.ProjectFile) 'A no project open: no project file'
    $why = $refusal.Invoke($d, @())
    Check ($why -like '*approved*no Trados project*') "A and the row is refused, saying why: $why"
    $d.Dispose()

    # ---- B. Add segments' window -----------------------------------------------
    $listT = [Collections.Generic.List``1].MakeGenericType($segT)
    $segs = [Activator]::CreateInstance($listT)
    foreach ($i in 1..3) {
        $s = [Activator]::CreateInstance($segT)
        $segT.GetField('Number').SetValue($s, "$i")
        $segT.GetField('Value').SetValue($s, $i)
        $segT.GetField('Confirmed').SetValue($s, $true)
        $lazyT = [Lazy``1].MakeGenericType([string])
        $src = "Bron $i"; $tgt = "Target $i"
        $segT.GetField('Source').SetValue($s, [Activator]::CreateInstance($lazyT, @([Func[string]] { $src }.GetNewClosure())))
        $segT.GetField('Target').SetValue($s, [Activator]::CreateInstance($lazyT, @([Func[string]] { $tgt }.GetNewClosure())))
        $segs.Add($s)
    }
    $sctor = @($segDlgT.GetConstructors($Any) | Where-Object { $_.GetParameters().Count -eq 10 })[0]
    $sLbl = $segDlgT.GetField('_lblDestination', $Any)
    $sProblem = $segDlgT.GetField('_bankProblem', $Any)
    $sBank = $segDlgT.GetField('_cmbBank', $Any)

    $d = $sctor.Invoke([object[]]@($segs, $null, $null, 1, $null, 3, 'Dutch', 'English', 'acme', $Project))
    Check ($d.IntoProjectFile -and $d.TargetFile -eq $ProjectFile) "B an approved bank: the segments go to the project file: $($d.TargetFile)"
    Check ($sLbl.GetValue($d).Text -like "*$ProjectFile*acme*this project only*") "B and the destination line says so: $($sLbl.GetValue($d).Text)"
    Check ($null -eq $sProblem.GetValue($d)) 'B nothing stops it'
    $combo = $sBank.GetValue($d)
    $combo.SelectedIndex = @(0..($combo.Items.Count - 1) | Where-Object { "$($combo.Items[$_])" -eq 'beta' })[0]
    Check (-not $d.IntoProjectFile -and $d.TargetFile -eq 'brief.md') 'B an ordinary bank: brief.md, as before'
    $d.Dispose()

    $d = $sctor.Invoke([object[]]@($segs, $null, $null, 1, $null, 3, 'Dutch', 'English', 'acme', $null))
    Check (-not $d.IntoProjectFile -and "$($sProblem.GetValue($d))" -like '*approved*no Trados project*') "B no project open: a problem, not a write into brief.md: $($sProblem.GetValue($d))"
    $d.Dispose()

    # ---- C. The other writers ----------------------------------------------------
    $guard = $viewT.GetMethod('ApprovedBankRefusal', $Any)
    $msg = $guard.Invoke($null, @('acme', 'figures.md'))
    Check ($msg -like 'figures.md was not saved*approved*') "C an approved bank refuses figures.md, harvests and chat answers: $msg"
    Check ($null -eq $guard.Invoke($null, @('beta', 'figures.md'))) 'C an ordinary bank does not'
    Check ($null -eq $guard.Invoke($null, @('_shared', 'figures.md'))) 'C nor _shared (refused elsewhere where it must be)'
    Check ($null -eq $guard.Invoke($null, @('nosuchbank', 'figures.md'))) 'C nor a bank that is not there (the writers say so themselves)'

    # ---- D. The cached block sees the project file ----------------------------------
    $fp = $ctxT.GetMethod('BankFingerprint', $Any)
    $acme = [string](Join-Path $banks 'acme')
    $f0 = $fp.Invoke($null, @($acme, $Project))
    Check ($f0 -eq $fp.Invoke($null, @($acme, $Project))) 'D the same files, the same fingerprint'
    Check ($f0 -ne $fp.Invoke($null, @($acme, 'PROJ-002'))) 'D another project, another fingerprint'
    New-Item -ItemType Directory -Force -Path (Join-Path $acme 'projects') | Out-Null
    [IO.File]::WriteAllText((Join-Path $acme "projects\$Project.md"), "# Project: $Project${nl}${nl}| Source | Target | Scope | Note |$nl|---|---|---|---|$nl| a | b | project | |$nl")
    $f1 = $fp.Invoke($null, @($acme, $Project))
    Check ($f1 -ne $f0) 'D a project file written during a job changes it, so the next request reads it'
    Check ($fp.Invoke($null, @($acme, 'PROJ-002')) -eq $fp.Invoke($null, @($acme, 'PROJ-002'))) 'D and another project is unaffected by it'

    # ---- E. Add segments' figures -------------------------------------------------
    $measure = @($refT.GetMethods($Any) | Where-Object { $_.Name -eq 'Measure' -and $_.GetParameters().Count -eq 4 })[0]
    $without = $refT.GetMethod('Measure', $Any, $null, [type[]]@([string], [string]), $null).Invoke($null, @($acme, $null))
    $with = $measure.Invoke($null, @($acme, $null, $Project, $true))
    Check ($with.Own -gt $without.Own) "E the project file counts among the bank's own files: $($without.Own) -> $($with.Own)"
    Check ($with.Brief -gt 0 -and $with.Brief -lt $with.Own) "E and is the part the section replaces: $($with.Brief) of $($with.Own)"

    # ---- F. A bank selection that could not ask a model -------------------------
    # A bank over 8,000 tokens is narrowed per document by asking the model which
    # parts it needs. With the server down (Ollama off, 2026-12-09) the whole bank
    # went in AND that result was kept for the document until a bank file changed.
    $banks = Fresh
    MakeBank $banks 'acme' | Out-Null
    $rule = ('Lorem ipsum dolor sit amet, consectetur adipiscing elit. ' * 60)
    $style = "# Style${nl}${nl}" + ((1..12 | ForEach-Object { "## $_. Rule $_${nl}${nl}$rule${nl}${nl}" }) -join '')
    [IO.File]::WriteAllText((Join-Path $banks '_shared\style.md'), $style)
    $llmT = T 'Supervertaler.Core.LlmClient'
    $forDoc = $ctxT.GetMethod('ForDocument', $Any)
    $ai = [Activator]::CreateInstance($aiT)
    $ai.IncludeSuperMemoryContext = $true
    # Delegates of the plugin's own Func<LlmClient> type, made from script blocks.
    $mkRefused = { param() [Activator]::CreateInstance($llmT, @('custom_openai', 'test-model', 'x', 'http://127.0.0.1:9', 1024, 0)) }
    $funcT = [Func``1].MakeGenericType($llmT)
    $refusedFn = $mkRefused -as $funcT
    $t1 = $forDoc.Invoke($null, [object[]]@($ai, 'acme', $Project, 'Dutch', 'English', 'doc-F', 'F.docx',
        [Func[string]] { 'Het toestel moet door een elektricien worden geinstalleerd.' }, $refusedFn))
    $null = $t1.Wait(60000)
    $r1 = $t1.Result
    Check ($r1 -ne $null -and $r1.Block -ne $null) 'F the bank is still sent when the model cannot be asked'
    Check ("$($r1.SelectionProblem)" -like '*could not be asked*all of them are sent, within a budget of*asked again next time*') "F and the result says why: $($r1.SelectionProblem)"
    Check ("$($r1.Log[0])" -like 'SuperMemory: The AI could not be asked*') "F first in the Batch log: $($r1.Log[0])"
    Check ("$($r1.SelectionProblem)" -notlike '*An error occurred while sending the request*') 'F with the underlying reason, not the bare HTTP wrapper'
    $t2 = $forDoc.Invoke($null, [object[]]@($ai, 'acme', $Project, 'Dutch', 'English', 'doc-F', 'F.docx',
        [Func[string]] { 'Het toestel moet door een elektricien worden geinstalleerd.' }, $refusedFn))
    Check (-not [object]::ReferenceEquals($t1, $t2)) 'F it is not kept: the next preview or run asks again'
    $null = $t2.Wait(60000)

    # No model to ask at all (none set up): kept as before, and not reported as a failure.
    $t3 = $forDoc.Invoke($null, [object[]]@($ai, 'acme', $Project, 'Dutch', 'English', 'doc-G', 'G.docx',
        [Func[string]] { 'Iets anders.' }, $null))
    $null = $t3.Wait(60000)
    $t4 = $forDoc.Invoke($null, [object[]]@($ai, 'acme', $Project, 'Dutch', 'English', 'doc-G', 'G.docx',
        [Func[string]] { 'Iets anders.' }, $null))
    Check ([object]::ReferenceEquals($t3, $t4) -and $null -eq $t3.Result.SelectionProblem) 'F with no model to ask, the result is kept, with no problem reported'

    # A timeout is kept: asking again would cost the same wait on every request.
    $resT = $ctxT.GetNestedType('Result', $Any)
    $note = $ctxT.GetMethod('NoteSelectionProblem', $Any)
    $r = [Activator]::CreateInstance($resT)
    $note.Invoke($null, @($r, [TimeoutException]::new('no answer within 90 seconds'))) | Out-Null
    Check (-not $resT.GetField('AskAgain', $Any).GetValue($r) -and "$($r.SelectionProblem)" -like '*took too long*until a bank file changes*') "F a timeout is kept, and says so: $($r.SelectionProblem)"
    $forget = $ctxT.GetMethod('ForgetIfAskAgain', $Any)
    $lastF = $ctxT.GetField('_last', $Any)
    $kept = $lastF.GetValue($null)
    $r = [Activator]::CreateInstance($resT); $resT.GetField('AskAgain', $Any).SetValue($r, $true)
    $fromResult = [Threading.Tasks.Task].GetMethod('FromResult').MakeGenericMethod($resT)
    $stale = $fromResult.Invoke($null, @($r))
    $forget.Invoke($null, @($stale)) | Out-Null
    Check ([object]::ReferenceEquals($lastF.GetValue($null), $kept)) 'F a failed result never drops a newer one it is not'
}
catch {
    Check $false ("the run threw: " + $_.Exception.ToString())
}
finally {
    $svcT.GetField('_current', $Any).SetValue($null, $null)
    try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host "RESULT $($script:checks) $($script:fails)"
