# Clipboard Mode sends the memory bank (214).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\clipboard_bank_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\clipboard_bank_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# Pins TranslationBankContext.ForClipboard and the three Clipboard Mode formatters:
#
#   A  A small bank: the same block a run sends (ForDocument), the same section in
#      the system prompt a run builds for Translate, Proofread and Revise, with the
#      project instructions in their place; one log line naming the bank and size.
#   B  The setting off, or no bank at all: no bank block, as before (the project
#      instructions alone still go).
#   C  A large bank (over BankExtract.Threshold) with nothing remembered: no AI call
#      can be made (no client is taken; a run with the same bank does ask), the
#      terminology is narrowed to the document, every article kept, an extract file
#      of its own; the remembered block is left alone, so the next run still asks.
#   D  A large bank with a run's block remembered for this document: that block is
#      reused as it is. One still being made is not waited for.
#   E  Scale: a 2 MB bank and a 5,000-segment document, time taken.
#
# Each Studio build runs in its own process, in a temp data folder set in-process;
# the parent checks the real banks are untouched afterwards. No window is shown.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-clipboard-bank-test"),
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

$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$Any = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T($name) { return $plugin.GetType($name, $true) }

$paths   = T 'Supervertaler.Core.SupervertalerPaths'
$aiT     = T 'Supervertaler.Trados.Settings.AiSettings'
$ctxT    = T 'Supervertaler.Trados.Core.TranslationBankContext'
$resT    = $ctxT.GetNestedType('Result', $Any)
$llmT    = T 'Supervertaler.Core.LlmClient'
$relay   = T 'Supervertaler.Trados.Core.ClipboardRelay'
$segT    = T 'Supervertaler.Trados.Core.BatchSegment'
$proofT  = T 'Supervertaler.Trados.Core.ProofreadingPrompt'
$reviseT = T 'Supervertaler.Trados.Core.RevisePrompt'
$udpT    = T 'Supervertaler.Trados.Settings.UserDataPath'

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
$SRC = 'Dutch (Belgium)'; $TGT = 'English'

$data = Join-Path $Root 'data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$paths.GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
$paths.GetField('_contentRoot', $Any).SetValue($null, [string]$data)
$banks = $paths.GetProperty('MemoryBanksDir', $Any).GetValue($null)
if ($banks -ne (Join-Path $data 'memory-banks')) { throw "Not pointed at the temp folder: $banks" }

# A small bank.
$acme = Join-Path $banks 'acme'
New-Item -ItemType Directory -Force -Path $acme | Out-Null
[IO.File]::WriteAllText((Join-Path $acme 'brief.md'), "# acme${nl}${nl}Formal register.${nl}")
[IO.File]::WriteAllText((Join-Path $acme 'terminology.md'), "# Terms${nl}${nl}| Dutch | English |${nl}|---|---|${nl}| hellingmeter | tilt gauge |${nl}")

# A large one: 2,000 terminology rows (~16,000 tokens), of which the document uses
# one, and an article of its own.
$big = Join-Path $banks 'big'
New-Item -ItemType Directory -Force -Path $big | Out-Null
[IO.File]::WriteAllText((Join-Path $big 'brief.md'), "# big${nl}${nl}Formal register.${nl}")
$sb = New-Object System.Text.StringBuilder
[void]$sb.Append("# Terms${nl}${nl}| Dutch | English |${nl}|---|---|${nl}| hellingmeter | tilt gauge |${nl}")
for ($i = 0; $i -lt 2000; $i++) { [void]$sb.Append("| onbekendwoord$i | unknownword$i rendered in full |$nl") }
[IO.File]::WriteAllText((Join-Path $big 'terminology.md'), $sb.ToString())
[IO.File]::WriteAllText((Join-Path $big 'figures.md'), "# Figures${nl}${nl}Write 'Fig.' before figure numbers.${nl}")

$projectDir = Join-Path $Root 'Studio Projects\PROJ-001'
New-Item -ItemType Directory -Force -Path $projectDir | Out-Null
[IO.File]::WriteAllText((Join-Path $projectDir 'supervertaler-instructions.md'), "# Instructions${nl}${nl}Audience: hospital pharmacists.${nl}")

$forDoc  = $ctxT.GetMethod('ForDocument', $Any)
$forClip = $ctxT.GetMethod('ForClipboard', $Any)
$with    = $ctxT.GetMethod('WithInstructions', $Any)
$lastF   = $ctxT.GetField('_last', $Any)
$lastKeyF = $ctxT.GetField('_lastKey', $Any)
$keyM    = $ctxT.GetMethod('CacheKey', $Any)
$ai = [Activator]::CreateInstance($aiT)
$ai.IncludeSuperMemoryContext = $true
$docText = 'De hellingmeter is gekalibreerd.'

function Clip($bank, $doc, [string]$file = 'A.docx') {
    $forClip.Invoke($null, [object[]]@($ai, $bank, $Project, $SRC, $TGT, $doc, $file, [Func[string]] { $docText }))
}
function Run($bank, $doc) {
    # A run's block, with no model to ask.
    $t = $forDoc.Invoke($null, [object[]]@($ai, $bank, $Project, $SRC, $TGT, $doc, 'A.docx',
        [Func[string]] { $docText }, $null))
    $null = $t.Wait(30000)
    return $t
}

$segs = [Activator]::CreateInstance(([System.Collections.Generic.List`1]).MakeGenericType($segT))
$s = [Activator]::CreateInstance($segT); $s.Index = 0; $s.Number = '1'; $s.SourceText = $docText; $s.ExistingTarget = 'The tilt gauge is calibrated.'
$segs.Add($s)
$modeOff = [Enum]::Parse((T 'Supervertaler.Core.StructureContextMode'), 'Off')
$fT = $relay.GetMethod('FormatForTranslation', $Any)
$fP = $relay.GetMethod('FormatForProofreading', $Any)
$fR = $relay.GetMethod('FormatForRevise', $Any)
function Formats($block) {
    @{
        T = $fT.Invoke($null, [object[]]@($segs, $SRC, $TGT, $null, $null, $null, $null, [int]500, $true, $modeOff, $null, $block))
        P = $fP.Invoke($null, [object[]]@($segs, $SRC, $TGT, $null, $null, $null, $null, $true, $false, $block))
        R = $fR.Invoke($null, [object[]]@($segs, $SRC, $TGT, 'Write tilt meter.', $null, $null, $true, $false, $block))
    }
}

try {
    # ---- A. A small bank ----------------------------------------------------------
    $c = Clip 'acme' 'doc-A'
    $run = (Run 'acme' 'doc-A2').Result
    Check ($c -ne $null -and $c.Block -like '*# SUPERMEMORY*' -and $c.Block -like '*# Client: acme*' -and $c.Block -like '*tilt gauge*') 'A small bank: the block has the SuperMemory section, the client and its terms'
    Check ($c.Block -eq $run.Block) 'A the same block a run sends for the same bank'
    $lines = @($c.Log)
    Check ($lines.Count -eq 1 -and $lines[0] -like "SuperMemory (bank 'acme'): *tokens in the request, the whole bank.") "A one log line naming the bank and its size: $($lines[0])"

    $withI = $with.Invoke($null, @($c, [string]$projectDir, $TGT))
    $block = $withI.Block
    $iClient = $block.IndexOf('# Client: acme'); $iInstr = $block.IndexOf('hospital pharmacists')
    Check ($iClient -ge 0 -and $iInstr -gt $iClient) 'A with the project instructions in their place, after the client section'
    Check (@($withI.Log).Count -eq 2 -and "$(@($withI.Log)[1])" -like 'Project instructions: *') "A and the instructions' own log line after the bank's"

    $f = Formats $block
    Check ($f.T -like '*# SUPERMEMORY*' -and $f.T.IndexOf('# SUPERMEMORY') -lt $f.T.IndexOf('**SEGMENTS') -or ($f.T -like '*# SUPERMEMORY*' -and $f.T.IndexOf('# SUPERMEMORY') -lt $f.T.LastIndexOf($docText))) 'A Translate: the bank ahead of the segments'
    $apiP = $proofT.GetMethod('BuildSystemPrompt', $Any).Invoke($null, [object[]]@($SRC, $TGT, $null, $null, $null, $true, $block, $false))
    $apiR = $reviseT.GetMethod('BuildSystemPrompt', $Any).Invoke($null, [object[]]@($SRC, $TGT, $null, 'Write tilt meter.', $null, $true, $block, $false))
    Check ($f.P.StartsWith($apiP) -and $apiP -like '*# SUPERMEMORY*') 'A Proofread: the system prompt a run builds with this block, word for word (same section, same ranking rules)'
    Check ($f.R.StartsWith($apiR) -and $apiR -like '*# SUPERMEMORY*') 'A Revise: the system prompt a run builds with this block, word for word'

    # ---- B. Setting off, no bank ----------------------------------------------------
    $ai.IncludeSuperMemoryContext = $false
    $off = Clip 'acme' 'doc-B'
    Check ($off -eq $null) 'B setting off: no bank block'
    $offI = $with.Invoke($null, @($off, [string]$projectDir, $TGT))
    $f = Formats $offI.Block
    Check (($f.T + $f.P + $f.R) -notlike '*# SUPERMEMORY*' -and $f.P -like '*# PROJECT INSTRUCTIONS*') 'B setting off: no SuperMemory section anywhere, the project instructions alone, as before'
    $f0 = Formats $null
    Check (($f0.T + $f0.P + $f0.R) -notlike '*SUPERMEMORY*' -and ($f0.T + $f0.P + $f0.R) -notlike '*PROJECT INSTRUCTIONS*') 'B nothing at all: no section and no rule about one'
    $ai.IncludeSuperMemoryContext = $true
    # A bank that does not exist and no _shared: no block, and (from 215) the log says
    # the chosen bank was not found, instead of leaving it out without a word.
    $gone = Clip 'nosuchbank' 'doc-B2'
    Check ($null -ne $gone -and $null -eq $gone.Block -and @($gone.Log)[0] -like "SuperMemory: the memory bank 'nosuchbank' was not found*") 'B a chosen bank with no folder: no block, and a log line saying it was not found'

    # ---- C. A large bank, nothing remembered -----------------------------------------
    $lastBefore = $lastF.GetValue($null); $keyBefore = $lastKeyF.GetValue($null)
    $sig = @($forClip.GetParameters() | ForEach-Object { $_.ParameterType.FullName })
    Check (-not ($sig | Where-Object { $_ -like '*LlmClient*' })) 'C ForClipboard takes no AI client at all, so it cannot make a call'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $c = Clip 'big' 'doc-C' 'Big file.docx'
    $watch.Stop()
    $line = "$(@($c.Log)[0])"
    Check ($c.Block -like '*hellingmeter*tilt gauge*' -and $c.Block -notlike '*onbekendwoord17 *') 'C terminology narrowed to the document: its row kept, the others gone'
    Check ($c.Block -like "*Write 'Fig.' before figure numbers.*") 'C every article kept (no choice is made)'
    Check (@($c.Log).Count -eq 1 -and $line -like "SuperMemory (bank 'big'): * of the bank's * in the request. Clipboard Mode makes no AI call*terminology is narrowed*") "C one log line: $line"
    $extract = Join-Path $data 'trados\bank-extracts'
    $files = @(Get-ChildItem -LiteralPath $extract -Filter '*(Clipboard Mode).md' -ErrorAction SilentlyContinue)
    Check ($files.Count -eq 1 -and $line -like "*$($files[0].FullName)*") "C an extract file of its own, named in the line: $($files | ForEach-Object Name)"
    Check ([object]::ReferenceEquals($lastF.GetValue($null), $lastBefore) -and $lastKeyF.GetValue($null) -eq $keyBefore) 'C the remembered block is left alone, so the next run still asks the model'
    Check ($watch.ElapsedMilliseconds -lt 10000) "C at once, no wait for a model ($($watch.ElapsedMilliseconds) ms)"

    # A run with the same large bank does want a client (the same bank is large
    # enough to be asked about), which is what Clipboard Mode never takes.
    $script:asked = 0
    $t = $forDoc.Invoke($null, [object[]]@($ai, 'big', $Project, $SRC, $TGT, 'doc-C-run', 'Big file.docx',
        [Func[string]] { $script:asked++; $docText }, $null))
    $null = $t.Wait(30000)
    Check ($script:asked -eq 1) 'C (a run with the same bank reads the document to choose from it; Clipboard Mode just did the same without a model)'

    $f = Formats ($with.Invoke($null, @($c, [string]$projectDir, $TGT))).Block
    Check ($f.T -like '*hellingmeter*' -and $f.P -like '*# SUPERMEMORY*' -and $f.R -like '*# SUPERMEMORY*' -and $f.R -like '*hospital pharmacists*') 'C all three modes carry the narrowed bank and the instructions'

    # ---- D. A large bank with a run's block remembered ---------------------------------
    $bigDir = $udpT.GetMethod('GetMemoryBankDir', $Any).Invoke($null, @('big'))
    $key = $keyM.Invoke($null, @([string]$bigDir, $Project, $SRC, $TGT, 'doc-D'))
    $ctxKb = $c.Context
    $remembered = [Activator]::CreateInstance($resT)
    $remembered.Block = '# SUPERMEMORY' + $nl + 'CHOSEN BY AN EARLIER RUN'
    $remembered.Context = $ctxKb
    $fromResult = [Threading.Tasks.Task].GetMethod('FromResult').MakeGenericMethod($resT)
    $lastF.SetValue($null, $fromResult.Invoke($null, @($remembered)))
    $lastKeyF.SetValue($null, $key)
    $d = Clip 'big' 'doc-D'
    Check ($d.Block -eq $remembered.Block) 'D a run''s block for this document is reused as it is'
    Check ("$(@($d.Log)[0])" -like "SuperMemory (bank 'big'): * in the request, as the last run sent it for this document.") "D and the line says so: $(@($d.Log)[0])"
    Check (-not [object]::ReferenceEquals($d, $remembered) -and @($remembered.Log).Count -eq 0) 'D the remembered result itself is not changed'
    $other = Clip 'big' 'doc-D-other'
    Check ($other.Block -ne $remembered.Block -and $other.Block -like '*hellingmeter*') 'D another document does not get it'

    # One still being made (a run asking the model right now): not waited for.
    $tcsT = ([Threading.Tasks.TaskCompletionSource`1]).MakeGenericType($resT)
    $tcs = [Activator]::CreateInstance($tcsT)
    $lastF.SetValue($null, $tcs.Task)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $p = Clip 'big' 'doc-D'
    $watch.Stop()
    Check ($p.Block -like '*hellingmeter*' -and "$(@($p.Log)[0])" -like '*makes no AI call*' -and $watch.ElapsedMilliseconds -lt 10000) "D a block still being made is not waited for: the no-AI path ($($watch.ElapsedMilliseconds) ms)"
    Check ([object]::ReferenceEquals($lastF.GetValue($null), $tcs.Task)) 'D and the run''s pending block stays remembered'
    $lastF.SetValue($null, $null); $lastKeyF.SetValue($null, $null)

    # ---- E. Scale ----------------------------------------------------------------------
    # 60,000 terminology rows (~2.4 MB, ~600,000 tokens) and a 5,000-segment document.
    $huge = Join-Path $banks 'huge'
    New-Item -ItemType Directory -Force -Path $huge | Out-Null
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append("# Terms${nl}${nl}| Dutch | English |${nl}|---|---|${nl}| hellingmeter | tilt gauge |${nl}")
    for ($i = 0; $i -lt 60000; $i++) { [void]$sb.Append("| onbekendwoord$i | unknownword$i rendered in full |$nl") }
    [IO.File]::WriteAllText((Join-Path $huge 'terminology.md'), $sb.ToString())
    $docSb = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt 5000; $i++) { [void]$docSb.Append("Zin ${i}: de hellingmeter meet de helling van het toestel nauwkeurig.`n") }
    $bigDoc = $docSb.ToString()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $h = $forClip.Invoke($null, [object[]]@($ai, 'huge', $Project, $SRC, $TGT, 'doc-E', 'Huge.docx', [Func[string]] { $bigDoc }))
    $watch.Stop()
    Check ($h.Block -like '*tilt gauge*' -and $h.Block -notlike '*onbekendwoord59999 *') "E a 2.4 MB bank against a 5,000-segment document: narrowed in $($watch.ElapsedMilliseconds) ms"
    Check ($watch.ElapsedMilliseconds -lt 20000) 'E within 20 seconds'
}
catch {
    Check $false ("the run threw: " + $_.Exception.ToString())
}
finally {
    try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host "RESULT $($script:checks) $($script:fails)"
