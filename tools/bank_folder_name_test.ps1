# A memory bank is read under its folder's own name (215).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\bank_folder_name_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\bank_folder_name_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# The SuperMemory list shows bank folders as they are on disk, but every reader
# turned the chosen name into a path through SanitizeBankName, the rule for names
# typed into New memory bank. A folder made in File Explorer or Obsidian called
# "_draft_Test" became "draft_test", which does not exist: the bank shown as
# active sent nothing in Translate, Proofread, Revise, Clipboard Mode or the chat,
# and nothing said so. This pins:
#
#   1  Folders a user can make outside the plugin (leading or trailing
#      underscore, capitals, a space, a dot) are found and their files reach the
#      translation block.
#   2  The sanitised name is still the fallback, and nothing reaches outside the
#      banks folder (..\, a separator, a wildcard, .trash).
#   3  A chosen bank with no folder says so: in the run's log and the preview's
#      warning, with _shared still sent beside it; in the chat as a notice, once.
#      None for the default bank or with SuperMemory off.
#   4  Rename works for such a folder, and a case-only rename still works.
#   5  Scale: 1,000 banks, 10,000 lookups.
#
# Everything happens under a temp data folder, set in-process (team folder too),
# so the translator's own banks are never read or written; the parent checks them.
param([string]$Dll, [switch]$Child)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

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

    $total = 0; $failed = 0
    foreach ($d in $dlls) {
        Write-Host "=== $d"
        $out = & (PowerShellFor $d) -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $d 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL the run for $d gave no result (killed? see Protection history)"; $total++; $failed++; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }

    $after = @(Snapshot)
    $same = (Compare-Object $before $after) -eq $null
    $total++; if (-not $same) { $failed++ }
    Write-Host "$(if ($same) {'PASS'} else {'FAIL'}) the real memory banks are untouched"
    Write-Host ""
    Write-Host "$total checks over $($dlls.Count) build(s), $failed failed"
    if ($failed -gt 0) { exit 1 }
    exit 0
}

# ---------------------------------------------------------------- child ----

$studioDirs = @()
foreach ($pf in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
    foreach ($v in @('Studio17', 'Studio18', 'Studio19')) {
        $d = Join-Path $pf "Trados\Trados Studio\$v"
        if (Test-Path $d) { $studioDirs += $d }
    }
}
$script:probed = @{}
[AppDomain]::CurrentDomain.add_AssemblyResolve([System.ResolveEventHandler] {
    param($s, $e)
    $name = ($e.Name -split ',')[0]
    if ($script:probed.ContainsKey($name)) { return $null }
    $script:probed[$name] = $true
    $local = Join-Path (Split-Path -Parent $Dll) "$name.dll"
    if (Test-Path $local) { try { return [Reflection.Assembly]::LoadFrom($local) } catch { } }
    foreach ($dir in $studioDirs) {
        $c = Join-Path $dir "$name.dll"
        if (Test-Path $c) { try { return [Reflection.Assembly]::LoadFrom($c) } catch { return $null } }
    }
    return $null
})

$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$Static = [Reflection.BindingFlags]'Public,NonPublic,Static'

$udp     = $plugin.GetType('Supervertaler.Trados.Settings.UserDataPath')
$paths   = $plugin.GetType('Supervertaler.Core.SupervertalerPaths')
$aiT     = $plugin.GetType('Supervertaler.Trados.Settings.AiSettings')
$tbc     = $plugin.GetType('Supervertaler.Trados.Core.TranslationBankContext')

$fails = 0; $checks = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}
function Method($type, $name, $count) {
    $m = @($type.GetMethods($Static) | Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $count })
    if ($m.Count -ne 1) { throw "$($m.Count) methods named $name take $count arguments" }
    return $m[0]
}
function UseDataFolder($dataRoot) {
    $paths.GetMethod('Set', $Static).Invoke($null, @([string]$dataRoot)) | Out-Null
    $paths.GetField('_contentRoot', $Static).SetValue($null, [string]$dataRoot)
    $banks = $paths.GetProperty('MemoryBanksDir', $Static).GetValue($null)
    if ($banks -ne (Join-Path $dataRoot 'memory-banks')) { throw "Not pointed at the temp folder: $banks" }
    return $banks
}
function Utf8($path, $text) { [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($false))) }
function MakeBank($banks, $folder, $rule) {
    $dir = Join-Path $banks $folder
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Utf8 (Join-Path $dir 'brief.md') "# Brief`r`n`r`n$rule`r`n"
    return $dir
}
function BankDir($name) { return (Method $udp 'GetMemoryBankDir' 1).Invoke($null, @([string]$name)) }

$ai = [Activator]::CreateInstance($aiT)
$ai.IncludeSuperMemoryContext = $true
$aiOff = [Activator]::CreateInstance($aiT)
$aiOff.IncludeSuperMemoryContext = $false

# ForDocument for a small bank: ready at once, needs no document and no model.
$script:doc = 0
function ForDocument($settings, $bankName) {
    $script:doc++
    $argv = @($settings, [string]$bankName, 'PROJ-001', 'fr-FR', 'nl-BE', "doc$($script:doc)", 'file.sdlxliff', $null, $null)
    $task = (Method $tbc 'ForDocument' 9).Invoke($null, $argv)
    $task.Wait()
    return $task.Result
}
function ForClipboard($settings, $bankName) {
    $script:doc++
    $argv = @($settings, [string]$bankName, 'PROJ-001', 'fr-FR', 'nl-BE', "doc$($script:doc)", 'file.sdlxliff', $null)
    return (Method $tbc 'ForClipboard' 8).Invoke($null, $argv)
}

$base = Join-Path $env:TEMP ('sv-bank-folder-name-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $base | Out-Null

try {
    $banks = UseDataFolder (Join-Path $base 'data')

    # ---- 1. folders made outside the plugin are found ------------------------
    $names = @('_draft_Test', 'trailing_', 'Mixed Case', 'acme.v2', '-dash-', 'normal-bank')
    $i = 0
    foreach ($n in $names) {
        $i++
        $dir = MakeBank $banks $n "Rule number $i for $n."
        Check ((BankDir $n) -eq $dir) "'$n' resolves to its own folder"
        $r = ForDocument $ai $n
        Check ($null -ne $r -and $r.Block -match "Rule number $i for" -and $r.Block -match '# SUPERMEMORY') `
            "  and its brief reaches the translation block under # SUPERMEMORY"
        Check ($null -eq $r.SelectionProblem -and -not ($r.Log | Where-Object { $_ -match 'not found' })) `
            "  with no warning"
        $c = ForClipboard $ai $n
        Check ($null -ne $c -and $c.Block -match "Rule number $i for") "  and Clipboard Mode sends it too"
    }

    # Asked for in another case, it is the folder on disk, named as on disk: the
    # reader takes the bank's name from the folder.
    Check ((BankDir '_DRAFT_test') -eq (Join-Path $banks '_draft_Test')) 'a name in another case finds the folder, with the folder''s own spelling'

    # The listed name, exactly what the SuperMemory list offers, round-trips.
    $listed = (Method $udp 'ListMemoryBanks' 0).Invoke($null, @())
    $allFound = $true
    foreach ($n in $listed) { if ((BankDir $n) -ne (Join-Path $banks $n)) { $allFound = $false } }
    Check $allFound "every name the list shows ($($listed.Count)) resolves to that folder"

    # ---- 2. the sanitised name is the fallback; nothing leaves the folder ------
    Check ((BankDir 'Normal Bank') -eq (Join-Path $banks 'normal-bank')) 'a typed name with no folder of its own still finds its sanitised bank'
    Check ((BankDir 'nowhere') -eq (Join-Path $banks 'nowhere')) 'a bank with no folder resolves where it would be'
    Check ((BankDir '') -eq (Join-Path $banks 'default')) 'a blank name is the default bank'
    Check ((BankDir '_shared') -eq (Join-Path $banks '_shared')) '_shared is _shared'

    $outside = Join-Path $base 'outside'
    New-Item -ItemType Directory -Force -Path $outside | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $banks '.trash') | Out-Null
    $safe = $true
    foreach ($evil in @('..\outside', '../outside', '..', '.', '.trash', "$outside", 'normal-bank\..\..\outside', 'norm*', 'normal-ban?', ' normal-bank')) {
        $d = [IO.Path]::GetFullPath((BankDir $evil))
        $parent = [IO.Path]::GetFullPath((Split-Path -Parent $d))
        if ($parent -ne [IO.Path]::GetFullPath($banks) -or $d -eq [IO.Path]::GetFullPath($outside) -or (Split-Path -Leaf $d) -like '.*') {
            $safe = $false; Write-Host "     '$evil' -> $d"
        }
    }
    Check $safe 'separators, .., wildcards, a full path and .trash never reach outside the banks folder or a hidden one'
    Check ((BankDir 'norm*') -ne (Join-Path $banks 'normal-bank')) '  and a wildcard does not pick a bank'

    # ---- 3. a chosen bank with no folder says so -----------------------------
    $r = ForDocument $ai 'gone-bank'
    Check ($null -ne $r -and $null -eq $r.Block) 'a chosen bank with no folder sends nothing'
    $line = @($r.Log)[0]
    Check ($line -match "^SuperMemory: the memory bank 'gone-bank' was not found" -and $line -match [regex]::Escape((Join-Path $banks 'gone-bank'))) `
        "  and the run's log says so first, naming the folder: $line"
    Check ($r.SelectionProblem -eq $line) '  and so does the prompt preview''s warning'
    Check ($line -notmatch '—') '  without an em dash'
    $c = ForClipboard $ai 'gone-bank'
    Check ($null -ne $c -and @($c.Log)[0] -eq $line) '  and Clipboard Mode''s log line too'

    Check ($null -eq (ForDocument $aiOff 'gone-bank')) 'with SuperMemory off, nothing and no warning'
    Check ($null -eq (ForDocument $ai '')) 'no bank chosen (the default, which has no folder): nothing and no warning'
    Check ($null -eq (ForDocument $ai 'default')) '  nor when the default is named'

    # _shared still goes, and the line says that it alone does.
    $sh = MakeBank $banks '_shared' 'House rule: Belgian Dutch spelling.'
    $r = ForDocument $ai 'gone-bank'
    Check ($null -ne $r -and $r.Block -match 'Belgian Dutch spelling' -and @($r.Log)[0] -match 'only the _shared bank') `
        "with _shared beside it, _shared is still sent and the warning says so"
    $r = ForDocument $ai 'normal-bank'
    Check ($null -ne $r -and $r.Block -match 'Belgian Dutch spelling' -and $r.Block -match 'Rule number 6' -and $null -eq $r.SelectionProblem) `
        'a bank that is there goes with _shared, and no warning'

    # The remembered block is not changed by the warning: the next caller of the
    # same document gets one warning line, not two.
    $argv = @($ai, 'gone-bank', 'PROJ-001', 'fr-FR', 'nl-BE', 'same-doc', 'file.sdlxliff', $null, $null)
    $t1 = (Method $tbc 'ForDocument' 9).Invoke($null, $argv); $t1.Wait()
    $t2 = (Method $tbc 'ForDocument' 9).Invoke($null, $argv); $t2.Wait()
    $n2 = @($t2.Result.Log | Where-Object { $_ -match 'was not found' }).Count
    Check ($n2 -eq 1) "asked twice for one document, the warning is there once ($n2)"

    # The chat pane: the same line as a notice, once, not under every message.
    $chat = Method $tbc 'MissingBankChatNotice' 2
    $m1 = $chat.Invoke($null, @($ai, 'gone-bank'))
    $m2 = $chat.Invoke($null, @($ai, 'gone-bank'))
    Check ($m1 -match "^SuperMemory: the memory bank 'gone-bank' was not found" -and $null -eq $m2) `
        'the chat shows the warning on the first message, and not again on the next'
    Check ($null -eq $chat.Invoke($null, @($aiOff, 'gone-bank')) -and $null -eq $chat.Invoke($null, @($ai, 'normal-bank'))) `
        '  none with SuperMemory off or for a bank that is there'
    Check ($null -ne $chat.Invoke($null, @($ai, 'gone-bank'))) '  and after a bank that is there, a missing one is shown again'

    # Once the folder is back, the warning goes.
    MakeBank $banks 'gone-bank' 'Back again.' | Out-Null
    $t3 = (Method $tbc 'ForDocument' 9).Invoke($null, $argv); $t3.Wait()
    Check ($t3.Result.Block -match 'Back again' -and $null -eq $t3.Result.SelectionProblem) 'when the folder is made, the same document gets the bank and no warning'
    Check ($null -eq $chat.Invoke($null, @($ai, 'gone-bank'))) '  and the chat shows nothing for it'

    # ---- 4. rename -------------------------------------------------------------
    $rename = Method $udp 'TryRenameMemoryBank' 4
    $argv = New-Object object[] 4
    $argv[0] = '_draft_Test'; $argv[1] = 'draft test'; $argv[2] = $null; $argv[3] = $null
    $ok = $rename.Invoke($null, $argv)
    Check ($ok -and $argv[2] -eq 'draft-test' -and (Test-Path (Join-Path $banks 'draft-test\brief.md')) -and -not (Test-Path (Join-Path $banks '_draft_Test'))) `
        "the Library tab's Rename works on a folder made outside the plugin: $($argv[3])"

    MakeBank $banks 'Acme' 'Acme rule.' | Out-Null
    $argv = New-Object object[] 4
    $argv[0] = 'Acme'; $argv[1] = 'acme'; $argv[2] = $null; $argv[3] = $null
    $ok = $rename.Invoke($null, $argv)
    $leaf = (Get-Item -LiteralPath (Join-Path $banks 'acme')).Name
    Check ($ok -and $leaf -ceq 'acme') "a case-only rename still works: '$leaf' $($argv[3])"

    # Rename keeps an underscore the user typed (216), and never makes a second
    # shared bank.
    $argv = New-Object object[] 4
    $argv[0] = 'draft-test'; $argv[1] = '_Draft Test'; $argv[2] = $null; $argv[3] = $null
    $ok = $rename.Invoke($null, $argv)
    Check ($ok -and $argv[2] -eq '_draft-test' -and (Test-Path (Join-Path $banks '_draft-test\brief.md')) -and -not (Test-Path (Join-Path $banks 'draft-test'))) `
        "Rename to a name with a leading underscore keeps it: '$($argv[2])' $($argv[3])"

    $argv = New-Object object[] 4
    $argv[0] = '_draft-test'; $argv[1] = ' _Shared '; $argv[2] = $null; $argv[3] = $null
    $ok = $rename.Invoke($null, $argv)
    Check ((-not $ok) -and $argv[3] -match 'shared memory bank' -and (Test-Path (Join-Path $banks '_draft-test\brief.md'))) `
        "Rename to _shared is refused and the bank stays where it was: $($argv[3])"

    $argv = New-Object object[] 4
    $argv[0] = '_draft-test'; $argv[1] = '__'; $argv[2] = $null; $argv[3] = $null
    $ok = $rename.Invoke($null, $argv)
    Check ((-not $ok) -and $argv[3] -match 'letter or digit' -and (Test-Path (Join-Path $banks '_draft-test'))) `
        "Rename to underscores only is refused: $($argv[3])"

    # ---- 5. scale ----------------------------------------------------------------
    for ($k = 0; $k -lt 1000; $k++) { New-Item -ItemType Directory -Path (Join-Path $banks ("Bank_{0:D4}" -f $k)) | Out-Null }
    $m = Method $udp 'GetMemoryBankDir' 1
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($k = 0; $k -lt 10000; $k++) { $null = $m.Invoke($null, @([string]("Bank_{0:D4}" -f ($k % 1000)))) }
    $sw.Stop()
    $per = $sw.Elapsed.TotalMilliseconds / 10000
    Check ($per -lt 1.0) ("with 1,000 banks, a lookup takes {0:N3} ms (10,000 in {1:N0} ms)" -f $per, $sw.Elapsed.TotalMilliseconds)
}
finally {
    $paths.GetMethod('Reset', $Static).Invoke($null, @()) | Out-Null
    Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue
}

Write-Host "RESULT $checks $fails"
