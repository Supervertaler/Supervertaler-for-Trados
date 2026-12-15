# Project instructions (214): supervertaler-instructions.md in the Studio project folder.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\project_instructions_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\project_instructions_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# Core's tests (core\tests\ProjectInstructionsTests.cs) cover finding, reading,
# capping, the prompt section and BankFileStore.SaveFile. This pins the plugin's part:
#
#   A  TranslationBankContext.WithInstructions puts them into the bank block,
#      between the client section and the project notes, and says so in the log;
#      the cached bank result is never changed by it.
#   B  They are read again for every run: an edit made outside while the bank's
#      block is still cached reaches the next request.
#   C  With no bank (or the bank switched off) they still go, on their own.
#   D  No folder, an empty folder, a file that is not UTF-8: the bank block as
#      it was, and the problem in the log.
#   E  The editor dialogue (never shown): lists the files, creates the file,
#      saves an edit in the file's own line endings, refuses a moved folder.
#   F  get_supermemory_context with SuperMemory switched off still returns them;
#      get_prompt_context carries them; the bank Report says which file goes, or
#      why none does; Clipboard Mode puts them in all three modes.
#
# Each Studio build runs in its own process, in a temp data folder set in-process;
# the parent checks the real banks are untouched afterwards. No window is shown.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-project-instructions-test"),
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
$aiT     = T 'Supervertaler.Trados.Settings.AiSettings'
$ctxT    = T 'Supervertaler.Trados.Core.TranslationBankContext'
$resT    = $ctxT.GetNestedType('Result', $Any)
$dlgT    = T 'Supervertaler.Trados.Controls.ProjectInstructionsDialog'
$llmT    = T 'Supervertaler.Core.LlmClient'

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Root | Out-Null

$Project = 'PROJ-001 Acme'
$nl = "`r`n"
$File = 'supervertaler-instructions.md'

$data = Join-Path $Root 'data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$paths.GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
$paths.GetField('_contentRoot', $Any).SetValue($null, [string]$data)
$banks = $paths.GetProperty('MemoryBanksDir', $Any).GetValue($null)
if ($banks -ne (Join-Path $data 'memory-banks')) { throw "Not pointed at the temp folder: $banks" }
$acme = Join-Path $banks 'acme'
New-Item -ItemType Directory -Force -Path (Join-Path $acme 'projects') | Out-Null
[IO.File]::WriteAllText((Join-Path $acme 'brief.md'), "# acme${nl}${nl}Formal register.${nl}")
[IO.File]::WriteAllText((Join-Path $acme "projects\$Project.md"), "# Project: $Project${nl}${nl}## Notes${nl}${nl}The client now wants 'tilt gauge'.${nl}")

$projectDir = Join-Path $Root 'Studio Projects\PROJ-001'
New-Item -ItemType Directory -Force -Path $projectDir | Out-Null
$instr = Join-Path $projectDir $File

$forDoc = $ctxT.GetMethod('ForDocument', $Any)
$with = $ctxT.GetMethod('WithInstructions', $Any)
$ai = [Activator]::CreateInstance($aiT)
$ai.IncludeSuperMemoryContext = $true
$funcT = [Func``1].MakeGenericType($llmT)
$noModel = $null

function Bank($doc) {
    $t = $forDoc.Invoke($null, [object[]]@($ai, 'acme', $Project, 'English', 'Dutch (Belgium)', $doc, 'A.docx',
        [Func[string]] { 'De hellingmeter.' }, $noModel))
    $null = $t.Wait(30000)
    return $t
}

try {
    # ---- A. Into the bank block, in its place ---------------------------------------
    [IO.File]::WriteAllText($instr, "# Instructions${nl}${nl}Audience: hospital pharmacists.${nl}")
    $t = Bank 'doc-A'
    $bank = $t.Result
    $bankBlock = $bank.Block
    Check ($bankBlock -like '*# Client: acme*' -and $bankBlock -like "*# Project: $Project*") 'A the bank block has the client and the project notes'
    $r = $with.Invoke($null, @($bank, [string]$projectDir, 'Dutch (Belgium)'))
    $b = $r.Block
    $iClient = $b.IndexOf('# Client: acme'); $iInstr = $b.IndexOf('# Project instructions'); $iNotes = $b.IndexOf("# Project: $Project")
    Check ($iClient -ge 0 -and $iInstr -gt $iClient -and $iNotes -gt $iInstr) "A client, instructions, project notes, in that order ($iClient, $iInstr, $iNotes)"
    Check ($b -like '*hospital pharmacists*') 'A with their text'
    Check ($b -like '*2. The project instructions section*') 'A and in the precedence list, under the project notes'
    Check (@($r.Log | Where-Object { "$_" -like "Project instructions: $File*" }).Count -eq 1) "A the Batch log names the file: $(@($r.Log)[-1])"
    Check ($bank.Block -eq $bankBlock -and -not [object]::ReferenceEquals($r, $bank)) 'A the cached bank result is left as it was'
    Check ($r.Context -ne $null -and [object]::ReferenceEquals($r.Context, $bank.Context)) 'A the bank part is the same, not selected again'

    # ---- B. Read again for every run ------------------------------------------------
    [IO.File]::WriteAllText($instr, "Audience: patients.${nl}")
    $t2 = Bank 'doc-A'
    Check ([object]::ReferenceEquals($t, $t2)) 'B the bank block is still the cached one'
    $r2 = $with.Invoke($null, @($t2.Result, [string]$projectDir, 'Dutch (Belgium)'))
    Check ($r2.Block -like '*Audience: patients.*' -and $r2.Block -notlike '*pharmacists*') 'B but the instructions are the edited ones'

    # ---- C. With no bank --------------------------------------------------------------
    $alone = $with.Invoke($null, @($null, [string]$projectDir, 'Dutch (Belgium)'))
    Check ($alone -ne $null -and "$($alone.Block)".StartsWith('# PROJECT INSTRUCTIONS')) 'C with no bank they go on their own'
    Check ("$($alone.Block)" -notlike '*# SUPERMEMORY*') 'C not dressed up as a memory bank'
    $ai.IncludeSuperMemoryContext = $false
    $off = Bank 'doc-C'
    Check ($off.Result -eq $null) 'C the bank switched off gives no bank block'
    $offR = $with.Invoke($null, @($off.Result, [string]$projectDir, 'Dutch (Belgium)'))
    Check ("$($offR.Block)" -like '# PROJECT INSTRUCTIONS*') 'C and the instructions still go: they are the project''s, not the bank''s'
    $ai.IncludeSuperMemoryContext = $true

    # ---- D. Nothing, or nothing usable ------------------------------------------------
    Check ([object]::ReferenceEquals($with.Invoke($null, @($bank, $null, 'Dutch (Belgium)')), $bank)) 'D no project folder: the bank result itself'
    $empty = Join-Path $Root 'empty project'
    New-Item -ItemType Directory -Force -Path $empty | Out-Null
    Check ([object]::ReferenceEquals($with.Invoke($null, @($bank, [string]$empty, 'Dutch (Belgium)')), $bank)) 'D no file: the bank result itself'
    Check ([object]::ReferenceEquals($with.Invoke($null, @($bank, [string](Join-Path $Root 'moved away'), 'Dutch (Belgium)')), $bank)) 'D a folder that is gone: the bank result itself'
    [IO.File]::WriteAllBytes($instr, [byte[]]@(0x43, 0x61, 0x66, 0xE9, 0x0D, 0x0A))
    $ansi = $with.Invoke($null, @($bank, [string]$projectDir, 'Dutch (Belgium)'))
    Check ($ansi.Block -eq $bankBlock) 'D a file that is not UTF-8: the bank block as it was'
    Check (@($ansi.Log | Where-Object { "$_" -like '*not UTF-8*' }).Count -eq 1) "D and the log says why: $(@($ansi.Log)[-1])"
    Remove-Item -LiteralPath $instr -Force

    # ---- E. The editor dialogue, never shown --------------------------------------------
    $dlg = [Activator]::CreateInstance($dlgT, $Any, $null, [object[]]@([string]$projectDir, $Project, 'Dutch (Belgium)'), $null)
    $dlgT.GetMethod('FillFiles', $Any).Invoke($dlg, @()) | Out-Null
    $cmb = $dlgT.GetField('_cmbFile', $Any).GetValue($dlg)
    $labels = @($cmb.Items | ForEach-Object { "$_" })
    Check ($labels.Count -eq 2 -and $labels[0] -like "$File*general*not created yet" -and $labels[1] -like 'supervertaler-instructions.nl-BE.md*for nl-BE*not created yet') "E it offers the general file and the one for this job's language: $($labels -join ' / ')"
    $status = $dlgT.GetField('_lblStatus', $Any).GetValue($dlg)
    Check ($status.Text -like '*does not exist yet*Create*') "E a missing file says so: $($status.Text)"
    $dlgT.GetMethod('Create', $Any).Invoke($dlg, @()) | Out-Null
    Check ((Test-Path -LiteralPath $instr) -and ([IO.File]::ReadAllText($instr) -like "## Instructions for $Project*")) 'E Create makes the file with a heading'
    Check ($status.Text -like 'Nothing is sent yet*as Create made it*') "E and says nothing is sent until it is written in: $($status.Text)"
    Check ($with.Invoke($null, @($null, [string]$projectDir, 'Dutch (Belgium)')) -eq $null) 'E an untouched new file sends nothing'

    # A project manager's LF-only file, edited in the dialogue: still LF-only.
    [IO.File]::WriteAllBytes($instr, [Text.Encoding]::UTF8.GetBytes("Line one`nLine two`n"))
    $dlgT.GetMethod('ShowFile', $Any).Invoke($dlg, @([string]$instr)) | Out-Null
    $txt = $dlgT.GetField('_txt', $Any).GetValue($dlg)
    $txt.Text = "Line one`r`nLine 2`r`n"
    $dlgT.GetMethod('Save', $Any).Invoke($dlg, @()) | Out-Null
    Check ([IO.File]::ReadAllText($instr) -eq "Line one`nLine 2`n") 'E Save keeps the file''s own line endings'
    Check ($status.Text -like 'Saved.*') "E and says it saved: $($status.Text)"
    $baks = @(Get-ChildItem -LiteralPath (Join-Path $data 'backups\project-instructions') -Recurse -Filter '*.bak' -ErrorAction SilentlyContinue)
    Check ($baks.Count -eq 1) 'E the previous version is kept in the data folder''s backups, not in the project folder'
    Check (@(Get-ChildItem -LiteralPath $projectDir -Filter '*.bak').Count -eq 0) 'E nothing extra is left in the project folder'

    # Locked or not UTF-8: shown, never written.
    [IO.File]::WriteAllBytes($instr, [byte[]]@(0x43, 0xE9, 0x0A))
    $dlgT.GetMethod('ShowFile', $Any).Invoke($dlg, @([string]$instr)) | Out-Null
    Check ((-not $txt.Enabled) -and $status.Text -like '*not UTF-8*') "E a file that is not UTF-8 is not opened for editing: $($status.Text)"

    $moved = [Activator]::CreateInstance($dlgT, $Any, $null, [object[]]@([string](Join-Path $Root 'moved away'), $Project, 'Dutch (Belgium)'), $null)
    $dlgT.GetMethod('ShowFile', $Any).Invoke($moved, @([string](Join-Path $Root "moved away\$File"))) | Out-Null
    $mStatus = $dlgT.GetField('_lblStatus', $Any).GetValue($moved)
    $mCreate = $dlgT.GetField('_btnCreate', $Any).GetValue($moved)
    Check ((-not $mCreate.Enabled) -and $mStatus.Text -like '*is not there*') "E a project folder that moved: nothing can be created: $($mStatus.Text)"
    $moved.Dispose(); $dlg.Dispose()

    # ---- F. MCP with SuperMemory off, get_prompt_context, the Report, Clipboard Mode ----
    $piT = T 'Supervertaler.Core.ProjectInstructions'
    $vpT = T 'Supervertaler.Trados.AiAssistantViewPart'
    $loadPi = $piT.GetMethod('Load', $Any)
    function LoadPI($folder) { $loadPi.Invoke($null, [object[]]@([string]$folder, 'Dutch (Belgium)', [int]32000)) }
    [IO.File]::WriteAllText($instr, "# Instructions${nl}${nl}Audience: hospital pharmacists.${nl}")
    $loaded = LoadPI $projectDir

    # get_supermemory_context with SuperMemory switched off in AI Settings.
    $off = $vpT.GetMethod('SuperMemorySwitchedOffResponse', $Any)
    $r = $off.Invoke($null, [object[]]@($loaded))
    $block = $r.Context
    Check ($r.Available -and $block -like '*# PROJECT INSTRUCTIONS*hospital pharmacists*' -and $r.Sources.Count -eq 1 -and $r.Sources[0] -eq $instr) 'F get_supermemory_context, SuperMemory off: the instructions on their own, with their path'
    Check ($r.Note -like '*switched off*' -and $r.Note -like "*$File*") "F and the note says the bank is off and which file was read: $($r.Note)"
    $r = $off.Invoke($null, [object[]]@((LoadPI (Join-Path $Root 'nowhere'))))
    Check ((-not $r.Available) -and $null -eq $r.Context -and $r.Note -like '*switched off*') 'F SuperMemory off and no instructions: nothing, as before'
    $r = $off.Invoke($null, [object[]]@($null))
    Check ((-not $r.Available) -and $r.Note -like '*switched off*') 'F SuperMemory off and instructions that could not be read: nothing, nothing thrown'

    # get_prompt_context: the two new fields, and absent when empty.
    Add-Type -AssemblyName System.Runtime.Serialization
    $pcT = T 'Supervertaler.Trados.Core.BridgePromptContextResponse'
    function Json($o) {
        $ser = New-Object System.Runtime.Serialization.Json.DataContractJsonSerializer($pcT)
        $ms = New-Object IO.MemoryStream; $ser.WriteObject($ms, $o); [Text.Encoding]::UTF8.GetString($ms.ToArray())
    }
    $pc = [Activator]::CreateInstance($pcT); $pc.Ok = $true
    $j0 = Json $pc
    $pc.ProjectInstructions = $block
    $files = New-Object 'System.Collections.Generic.List[string]'; $files.Add($instr); $pc.ProjectInstructionsFiles = $files
    $j1 = Json $pc
    Check ($j0 -notlike '*projectInstructions*' -and $j1 -like '*"projectInstructions":"# PROJECT INSTRUCTIONS*' -and $j1 -like '*"projectInstructionsFiles":`[*') 'F get_prompt_context carries projectInstructions and their files, and leaves both out when there are none'
    $tools = [IO.File]::ReadAllText((Join-Path $repo 'src\Supervertaler.Trados\Resources\mcp-tools.json'))
    Check ($tools -like "*'projectInstructions' carries them*" -and $tools -like "*returned even when SuperMemory is switched off*") 'F the two MCP tool descriptions say so'

    # The bank Report's paragraph.
    $rep = $vpT.GetMethod('ProjectInstructionsReport', $Any)
    function Rep($open, $l) { $rep.Invoke($null, [object[]]@([bool]$open, $l)) }
    Check ($null -eq (Rep $false $loaded)) 'F Report: no document open, no paragraph'
    $t = Rep $true $loaded
    Check ($t -like "*$instr*goes with every AI task*rank above this bank*project file ranks above them*") "F Report names the file sent and where it ranks: $t"
    $t = Rep $true (LoadPI $null)
    Check ($t -like '*no project folder*') "F Report, no project folder: $t"
    $t = Rep $true (LoadPI (Join-Path $Root 'moved away'))
    Check ($t -like '*is not there*') "F Report, a project folder that moved: $t"
    [IO.File]::WriteAllText($instr, [string]$piT.GetMethod('Skeleton', $Any).Invoke($null, @($Project)))
    $t = Rep $true (LoadPI $projectDir)
    Check ($t -like '*still as Create made it*') "F Report, a file as Create made it: $t"
    Remove-Item -LiteralPath $instr
    $t = Rep $true (LoadPI $projectDir)
    Check ($t -like '*None for this project*Instructions*') "F Report, no file: $t"
    $fr = Join-Path $projectDir 'supervertaler-instructions.fr.md'
    [IO.File]::WriteAllText($fr, "# France${nl}${nl}Tutoiement.${nl}")
    [IO.File]::WriteAllBytes($instr, [byte[]]@(0x43, 0xE9, 0x0A))
    $t = Rep $true (LoadPI $projectDir)
    Check ($t -like '*None are sent.*supervertaler-instructions.fr.md*another target language*' -and $t -like '*not UTF-8*' -and $t -notlike '*Create made it*') "F Report, a file for another language and one that is not UTF-8: $t"
    Remove-Item -LiteralPath $fr
    $big = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt 1000; $i++) { [void]$big.Append("Line $i of a long brief, with enough words to fill it.$nl") }
    [IO.File]::WriteAllText($instr, $big.ToString())
    $t = Rep $true (LoadPI $projectDir)
    Check ($t -like '*Only the first 32,000 characters*') "F Report, a file over the limit: $t"

    # Clipboard Mode: all three modes carry them; without them, nothing changes.
    $relay = T 'Supervertaler.Trados.Core.ClipboardRelay'
    $segT = T 'Supervertaler.Trados.Core.BatchSegment'
    $modeOff = [Enum]::Parse((T 'Supervertaler.Core.StructureContextMode'), 'Off')
    $segs = [Activator]::CreateInstance(([System.Collections.Generic.List`1]).MakeGenericType($segT))
    $s = [Activator]::CreateInstance($segT); $s.Index = 0; $s.Number = '1'; $s.SourceText = 'De hellingmeter.'; $s.ExistingTarget = 'The tilt gauge.'
    $segs.Add($s)
    $fT = $relay.GetMethod('FormatForTranslation', $Any)
    $fP = $relay.GetMethod('FormatForProofreading', $Any)
    $fR = $relay.GetMethod('FormatForRevise', $Any)
    foreach ($b in @($block, $null)) {
        $tr = $fT.Invoke($null, [object[]]@($segs, 'Dutch (Belgium)', 'English', $null, $null, $null, $null, [int]500, $true, $modeOff, $null, $b))
        $pr = $fP.Invoke($null, [object[]]@($segs, 'Dutch (Belgium)', 'English', $null, $null, $null, $null, $true, $false, $b))
        $rv = $fR.Invoke($null, [object[]]@($segs, 'Dutch (Belgium)', 'English', 'Write tilt meter.', $null, $null, $true, $false, $b))
        if ($b) {
            Check ($tr -like '*# PROJECT INSTRUCTIONS*hospital pharmacists*' -and $tr.IndexOf('hospital pharmacists') -lt $tr.IndexOf('De hellingmeter.')) 'F Clipboard, translate: the instructions, ahead of the segments'
            Check ($pr -like '*- The # PROJECT INSTRUCTIONS section*' -and $pr -like '*hospital pharmacists*') 'F Clipboard, proofread: the instructions, and the rule names their heading'
            Check ($rv -like '*- The # PROJECT INSTRUCTIONS section*' -and $rv -like '*hospital pharmacists*') 'F Clipboard, Revise: the instructions, and the rule names their heading'
        } else {
            Check (($tr + $pr + $rv) -notlike '*PROJECT INSTRUCTIONS*' -and ($tr + $pr + $rv) -notlike '*SUPERMEMORY*') 'F Clipboard without instructions: no section and no rule about one, as before'
        }
    }
}
catch {
    Check $false ("the run threw: " + $_.Exception.ToString())
}
finally {
    try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host "RESULT $($script:checks) $($script:fails)"
