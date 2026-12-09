# No 'default' memory bank by fallback (211).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\no_default_bank_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\no_default_bank_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# With no project bank chosen, the active-bank setting still resolves to the
# name "default" (blank falls back to it, and the settings loader writes it in).
# On 27 Nov 2026 FigureLens -> Describe images with AI wrote figures.md into a
# new memory-banks\default it created that way. The design has no such bank:
# only _shared plus an optional project bank (#135). This pins the fix:
#
#   A  UserDataPath.BankToWriteTo: blank / "default" / "Default" with no folder
#      is "nothing chosen" (null); a REAL folder called default is an ordinary
#      bank; asking never creates a folder.
#   B  ProjectBankChoice.Resolve, the question every UI writer asks (FigureLens
#      Describe and Write figures.md, Harvest, Save to memory bank): a chosen
#      bank is used without asking; cancel (or a closed dialog) writes nothing
#      and creates nothing; "create for this project" makes the bank named after
#      the project, or uses it when it exists; "existing" takes only a listed
#      bank; _shared is never offered; a project called _shared cannot reach it.
#   C  A bank creation that fails leaves no half-made folder (TryCreateMemoryBank),
#      and Resolve then writes nothing and names the failure.
#   D  The MCP harvest (get_tracked_changes save=true) with no bank chosen is
#      refused with the fix named, writing nothing; with a real 'default' bank it
#      writes there.
#   E  The MCP bank tools (write_supermemory_file / update_supermemory_section /
#      append_terminology_row, core BankFileStore) need a named, existing bank:
#      no bank -> error naming the fix; "default" with no folder -> refused, no
#      folder made; a real default bank -> written.
#   F  Quick Add / Add segments' bank list preselects nothing with no bank chosen
#      (it preselected a 'default' that the write then created), and the active
#      bank as before when one is.
#   G  The question dialog: Continue answers what was picked, Cancel or closing
#      answers Cancel, Continue is unavailable with nothing to pick.
#   H  Quick Add and Add segments ask the same question before their dialog
#      (AiAssistantViewPart.ResolveAndSwitchBank): cancel and a closed question
#      make nothing; creating or picking a bank returns it and makes it active;
#      a failed creation is an error and leaves no folder; a chosen bank or a
#      real default bank is used without asking.
#   I  Quick Add's "Also append to active translation prompt": unchecked every
#      time; with a shipped prompt (frontmatter default: true) chosen however,
#      greyed out with the reason, and the append itself refuses that file;
#      your own prompt is still appended when ticked.
#
# Each Studio build (2022 = Studio17 and 2024 = Studio18 in 32-bit PowerShell,
# 2026 = Studio19 in 64-bit) runs in its own process. Everything happens in a
# temp data folder set in-process (SupervertalerPaths.Set plus the content root,
# so a team folder in config.json is never used) and a settings instance set in
# memory, never saved. The parent checks D:\Supervertaler\memory-banks and the
# plugin's settings files are untouched afterwards.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-no-default-bank-test"),
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$Root = [IO.Path]::GetFullPath($Root)
if ($Root -like 'D:\Supervertaler*' -or $Root.Length -lt 10) { throw "Refusing to use $Root as the test root." }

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

    # What must not change: the translator's banks and the plugin's settings.
    $realBanks = 'D:\Supervertaler\memory-banks'
    function Snapshot {
        $out = @()
        if (Test-Path -LiteralPath $realBanks) {
            $out += @(Get-ChildItem -LiteralPath $realBanks -Recurse -Force -ErrorAction SilentlyContinue |
                ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" })
        }
        foreach ($dir in @((Join-Path $env:LOCALAPPDATA 'Supervertaler.Trados'), 'D:\Supervertaler\trados\settings')) {
            if (Test-Path -LiteralPath $dir) {
                $out += @(Get-ChildItem -LiteralPath $dir -File | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" })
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
    if (-not $same) { Compare-Object $before $after | ForEach-Object { Write-Host "  changed: $($_.SideIndicator) $($_.InputObject)" } }
    $total++; if (-not $same) { $failed++ }
    Write-Host "$(if ($same) {'PASS'} else {'FAIL'}) D:\Supervertaler\memory-banks and the plugin's settings files are untouched"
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
# The build's own Studio first: Studio17/18/19 match the folder the DLL was built in.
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

$udp     = T 'Supervertaler.Trados.Settings.UserDataPath'
$paths   = T 'Supervertaler.Core.SupervertalerPaths'
$choiceT = T 'Supervertaler.Trados.Settings.ProjectBankChoice'
$offerT  = T 'Supervertaler.Trados.Settings.NoBankOffer'
$replyT  = T 'Supervertaler.Trados.Settings.NoBankReply'
$answerT = T 'Supervertaler.Trados.Settings.NoBankAnswer'
$storeT  = T 'Supervertaler.Core.BankFileStore'
$svcT    = T 'Supervertaler.Trados.Settings.SettingsService'
$tlsT    = T 'Supervertaler.Trados.Settings.TermLensSettings'
$aiT     = T 'Supervertaler.Trados.Settings.AiSettings'
$viewT   = T 'Supervertaler.Trados.AiAssistantViewPart'
$recordT = T 'Supervertaler.Trados.Core.BridgeTrackedChangeRecord'
$quickT  = T 'Supervertaler.Trados.Controls.SuperMemoryQuickAddDialog'
$dlgT    = T 'Supervertaler.Trados.Controls.NoProjectBankDialog'

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Root | Out-Null

$script:n = 0
# A fresh data folder for each case, team folder included.
function Fresh {
    $script:n++
    $data = Join-Path $Root ("d" + $script:n)
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    $paths.GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    $paths.GetField('_contentRoot', $Any).SetValue($null, [string]$data)
    $banks = $paths.GetProperty('MemoryBanksDir', $Any).GetValue($null)
    if ($banks -ne (Join-Path $data 'memory-banks')) { throw "Not pointed at the temp folder: $banks" }
    New-Item -ItemType Directory -Force -Path $banks | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $banks '_shared') | Out-Null
    return $banks
}
function MakeBank($banks, $name) {
    New-Item -ItemType Directory -Force -Path (Join-Path $banks $name) | Out-Null
    [IO.File]::WriteAllText((Join-Path $banks "$name\brief.md"), "# $name`r`n")
}
function Folders($banks) { return @(Get-ChildItem -LiteralPath $banks -Directory -Force | ForEach-Object { $_.Name } | Sort-Object) }
function ToWrite($setting) { return $udp.GetMethod('BankToWriteTo', $Any).Invoke($null, @($setting)) }

# The settings instance, in memory only: never saved.
function UseSetting($active) {
    $s = [Activator]::CreateInstance($tlsT)
    $ai = [Activator]::CreateInstance($aiT)
    $ai.ActiveMemoryBankName = $active
    $tlsT.GetProperty('AiSettings').SetValue($s, $ai)
    $svcT.GetField('_current', $Any).SetValue($null, $s)
}

function Reply($answer, $bank) {
    $r = [Activator]::CreateInstance($replyT)
    $replyT.GetField('Answer').SetValue($r, [Enum]::Parse($answerT, $answer))
    $replyT.GetField('Bank').SetValue($r, $bank)
    return $r
}

# Resolve(setting, project, ask): ask records the offer and returns $script:answer.
$funcT = [Func``2].MakeGenericType($offerT, $replyT)
$script:asked = 0; $script:offer = $null; $script:answer = $null
$ask = [scriptblock] { param($o) $script:asked++; $script:offer = $o; return $script:answer } -as $funcT
function Resolve($setting, $project, $answer) {
    $script:asked = 0; $script:offer = $null; $script:answer = $answer
    $argv = New-Object object[] 4
    $argv[0] = $setting; $argv[1] = $project; $argv[2] = $ask; $argv[3] = $null
    $bank = $choiceT.GetMethod('Resolve', $Any).Invoke($null, $argv)
    return @{ Bank = $bank; Error = $argv[3] }
}

try {
    # ---- A. BankToWriteTo ------------------------------------------------
    $banks = Fresh
    Check ($null -eq (ToWrite '')) 'A blank setting with no default folder: no bank chosen'
    Check ($null -eq (ToWrite $null)) 'A no setting at all: no bank chosen'
    Check ($null -eq (ToWrite 'default')) 'A the literal "default" the settings loader writes in, with no folder: no bank chosen'
    Check ($null -eq (ToWrite ' Default ')) 'A "Default" in another case and with spaces: no bank chosen'
    Check ((ToWrite 'acme-legal') -eq 'acme-legal') 'A a chosen bank is itself'
    Check ((ToWrite '_shared') -eq '_shared') 'A _shared, if someone made it active, is itself (FigureLens refuses it separately)'
    Check (-not (Test-Path (Join-Path $banks 'default'))) 'A asking never creates a default folder'

    MakeBank $banks 'default'
    Check ((ToWrite 'default') -eq 'default') 'A a REAL bank called default is an ordinary bank'
    Check ((ToWrite '') -eq 'default') 'A and a blank setting then means it, as the toolbar shows it'

    # ---- B. ProjectBankChoice.Resolve --------------------------------------
    $banks = Fresh
    MakeBank $banks 'acme-legal'
    $r = Resolve 'acme-legal' 'PROJ-001' (Reply 'Cancel' $null)
    Check ($r.Bank -eq 'acme-legal' -and $script:asked -eq 0) 'B a chosen bank is used without asking'

    $before = Folders $banks
    $r = Resolve 'default' 'PROJ-001 Acme' (Reply 'Cancel' $null)
    Check ($script:asked -eq 1) 'B no bank chosen: it asks'
    Check ($null -eq $r.Bank -and $null -eq $r.Error) 'B cancel: no bank and no error (nothing to write, nothing failed)'
    Check ((Compare-Object $before (Folders $banks)) -eq $null) 'B cancel: no folder created'
    $o = $script:offer
    Check ($o.ProjectBank -eq 'proj-001-acme' -and -not $o.ProjectBankExists) "B the offer names the project's bank: $($o.ProjectBank)"
    Check (($o.Existing -contains 'acme-legal') -and -not ($o.Existing -contains '_shared')) 'B existing banks are offered, _shared never'

    $r = Resolve '' 'PROJ-001 Acme' $null
    Check ($null -eq $r.Bank -and $null -eq $r.Error -and (Compare-Object $before (Folders $banks)) -eq $null) 'B a dialog closed without an answer is a cancel'

    $r = Resolve '' 'PROJ-001 Acme' (Reply 'ProjectBank' 'proj-001-acme')
    $made = Join-Path $banks 'proj-001-acme'
    Check ($r.Bank -eq 'proj-001-acme' -and $null -eq $r.Error) 'B create for this project: returns the new bank'
    Check ((Test-Path "$made\brief.md") -and (Test-Path "$made\terminology.md") -and (Test-Path "$made\style.md")) 'B and it is a whole bank, skeleton files and all'
    Check (-not (Test-Path (Join-Path $banks 'default'))) 'B and no default folder'

    $r = Resolve '' 'PROJ-001 Acme' (Reply 'ProjectBank' 'proj-001-acme')
    Check ($r.Bank -eq 'proj-001-acme' -and $script:offer.ProjectBankExists) 'B the project bank existing already: offered as "use", and used'

    $r = Resolve '' 'PROJ-001 Acme' (Reply 'Existing' 'ACME-LEGAL')
    Check ($r.Bank -eq 'acme-legal') 'B pick existing: the listed bank, as it is named on disk'
    $before = Folders $banks
    $r = Resolve '' 'PROJ-001 Acme' (Reply 'Existing' 'nope')
    Check ($null -eq $r.Bank -and $r.Error -like '*no memory bank named*' -and (Compare-Object $before (Folders $banks)) -eq $null) "B pick a bank that is not listed: refused, nothing made ($($r.Error))"
    $r = Resolve '' 'PROJ-001 Acme' (Reply 'Existing' '_shared')
    Check ($null -eq $r.Bank) 'B _shared cannot be picked by this route'
    $r = Resolve '' 'PROJ-001 Acme' (Reply 'Existing' '')
    Check ($null -eq $r.Bank -and $r.Error -like '*No memory bank was chosen*') 'B "existing" with nothing picked: refused'

    $sharedBefore = @(Get-ChildItem -LiteralPath (Join-Path $banks '_shared') -Force).Count
    $r = Resolve '' '_shared' (Reply 'ProjectBank' $null)
    Check ($r.Bank -ne '_shared' -and @(Get-ChildItem -LiteralPath (Join-Path $banks '_shared') -Force).Count -eq $sharedBefore) "B a project called _shared does not reach the shared bank (got '$($r.Bank)')"

    $r = Resolve '' $null (Reply 'ProjectBank' $null)
    Check ($null -eq $script:offer.ProjectBank -and $null -eq $r.Bank -and $r.Error -like '*Choose an existing bank*') 'B no project name: only existing banks, and "create" is refused'

    # A user who really has a bank called default.
    $banks = Fresh
    MakeBank $banks 'default'
    $r = Resolve '' 'PROJ-001' (Reply 'Cancel' $null)
    Check ($r.Bank -eq 'default' -and $script:asked -eq 0) 'B a real default bank, active: written to without asking'
    $r = Resolve 'acme-gone' 'PROJ-001' (Reply 'Cancel' $null)
    Check ($r.Bank -eq 'acme-gone' -and $script:asked -eq 0) 'B any other chosen name is not second-guessed (its writer checks the folder)'
    $banks2 = Fresh
    MakeBank $banks2 'acme-legal'
    MakeBank $banks2 'default'
    $r = Resolve 'acme-legal' 'PROJ-001' (Reply 'Cancel' $null)
    Check ($r.Bank -eq 'acme-legal') 'B a real default bank beside the chosen one changes nothing'
    UseSetting ''   # for the toolbar's sake below nothing else reads it

    # ---- C. failed creation leaves nothing -----------------------------------
    $banks = Fresh
    # Deny creating files in any folder made under memory-banks (not in the root
    # itself): the bank folder is made, its first file fails.
    $acl = Get-Acl -LiteralPath $banks
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, 'CreateFiles', 'ContainerInherit', 'InheritOnly', 'Deny')
    $acl.AddAccessRule($rule)
    Set-Acl -LiteralPath $banks -AclObject $acl
    try {
        $argv = New-Object object[] 3
        $argv[0] = 'PROJ-002 Acme'; $argv[1] = $null; $argv[2] = $null
        $ok = $udp.GetMethod('TryCreateMemoryBank', $Any).Invoke($null, $argv)
        Check (-not $ok -and $argv[2] -like 'Could not create memory bank*') "C a creation that fails reports it: $(($argv[2] -split "`n")[0])"
        Check (-not (Test-Path (Join-Path $banks 'proj-002-acme'))) 'C and leaves no half-made bank folder'

        $r = Resolve '' 'PROJ-002 Acme' (Reply 'ProjectBank' 'proj-002-acme')
        Check ($null -eq $r.Bank -and $r.Error -like 'Could not create memory bank*') 'C Resolve: no bank, the failure named (so the caller sends and writes nothing)'
        Check (-not (Test-Path (Join-Path $banks 'proj-002-acme')) -and -not (Test-Path (Join-Path $banks 'default'))) 'C and no folder, neither the project''s nor default'
    }
    finally {
        $acl = Get-Acl -LiteralPath $banks
        $acl.RemoveAccessRule($rule) | Out-Null
        Set-Acl -LiteralPath $banks -AclObject $acl
    }

    # ---- D. the MCP harvest (SaveTrackedChangesHarvest) ----------------------
    $view = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($viewT)
    $save = $viewT.GetMethod('SaveTrackedChangesHarvest', $Any)
    $listT = [Collections.Generic.List``1].MakeGenericType($recordT)
    $changes = [Activator]::CreateInstance($listT)
    $rec = [Activator]::CreateInstance($recordT)
    $recordT.GetProperty('Id').SetValue($rec, '1')
    $recordT.GetProperty('Source').SetValue($rec, 'Acme source')
    $recordT.GetProperty('Before').SetValue($rec, 'draft')
    $recordT.GetProperty('After').SetValue($rec, 'final')
    $changes.Add($rec)

    $banks = Fresh
    UseSetting 'default'
    $before = Folders $banks
    $threw = $null
    try { $save.Invoke($view, [object[]]@(,$changes)) | Out-Null } catch { $threw = $_.Exception.InnerException }
    $noBank = $udp.GetField('NoBankChosenForWrite', $Any).GetValue($null)
    Check ($null -ne $threw -and $threw.Message -eq $noBank) 'D no bank chosen: the harvest is refused with the fix named'
    Check ($noBank -like '*Choose the project''s bank in the SuperMemory dropdown*') 'D and the message names the fix (choose a bank)'
    Check ((Compare-Object $before (Folders $banks)) -eq $null) 'D and nothing is written, no default folder'

    MakeBank $banks 'default'
    $written = $save.Invoke($view, [object[]]@(,$changes))
    Check ($written -like (Join-Path $banks 'default\reference\tracked-changes-*.md')) 'D a real default bank: the harvest goes there, like any bank'
    UseSetting 'acme-legal'
    MakeBank $banks 'acme-legal'
    $written = $save.Invoke($view, [object[]]@(,$changes))
    Check ($written -like (Join-Path $banks 'acme-legal\reference\tracked-changes-*.md')) 'D a chosen bank: written there'

    # ---- E. the MCP bank tools (core BankFileStore.ForAgent) -----------------
    $banks = Fresh
    $store = $storeT.GetMethod('ForAgent', $Any).Invoke($null, @())
    $write = $storeT.GetMethod('Write', $Any)
    $append = @($storeT.GetMethods($Any) | Where-Object { $_.Name -eq 'AppendTerminologyRow' -and $_.GetParameters().Count -eq 6 })[0]
    $section = $storeT.GetMethod('ReplaceSection', $Any)
    $r = $write.Invoke($store, @('', 'notes.md', 'x', $null, $false))
    Check (-not $r.Ok -and $r.Error -like "Name the bank in 'bank'*") "E write_supermemory_file with no bank: refused, naming the fix ($($r.Error))"
    $r = $section.Invoke($store, @($null, 'brief.md', 'Notes', 'x', $null, $false))
    Check (-not $r.Ok -and $r.Error -like "Name the bank in 'bank'*") 'E update_supermemory_section with no bank: the same'
    $r = $append.Invoke($store, @('', 'a', 'b', 'client', $null, $false))
    Check (-not $r.Ok -and $r.Error -like "Name the bank in 'bank'*") 'E append_terminology_row with no bank: the same'
    $r = $write.Invoke($store, @('default', 'notes.md', 'x', $null, $false))
    Check (-not $r.Ok -and $r.Error -like "No memory bank named 'default'*do not create banks*") 'E "default" with no folder: refused'
    $r = $append.Invoke($store, @('default', 'a', 'b', 'client', $null, $false))
    Check (-not $r.Ok -and -not (Test-Path (Join-Path $banks 'default'))) 'E and no default folder is made'
    MakeBank $banks 'default'
    $r = $write.Invoke($store, @('default', 'notes.md', "# Notes`r`n", 'new', $false))
    Check ($r.Ok -and (Test-Path (Join-Path $banks 'default\notes.md'))) "E a real default bank: written ($($r.Error))"
    $r = $append.Invoke($store, @('default', 'Acme term', 'Acme-term', 'client', $null, $false))
    Check ($r.Ok) "E and a terminology row added ($($r.Error))"

    # ---- F. Quick Add / Add segments bank list -------------------------------
    $banks = Fresh
    MakeBank $banks 'acme-legal'
    MakeBank $banks 'zeta'
    $fill = $quickT.GetMethod('FillBankList', $Any)
    $combo = New-Object System.Windows.Forms.ComboBox
    $combo.DropDownStyle = 'DropDownList'
    $fill.Invoke($null, [object[]]@($combo.psobject.BaseObject, $null)) | Out-Null
    Check ($combo.SelectedIndex -eq -1) 'F no bank chosen: nothing preselected'
    Check (-not (@($combo.Items) -match '^default')) 'F and no "default" entry offered'
    Check (@($combo.Items).Count -eq 3) "F the existing banks and _shared are there to pick: $(@($combo.Items) -join ' | ')"
    $combo2 = New-Object System.Windows.Forms.ComboBox
    $combo2.DropDownStyle = 'DropDownList'
    $fill.Invoke($null, [object[]]@($combo2.psobject.BaseObject, 'zeta')) | Out-Null
    Check ($combo2.SelectedIndex -eq 0 -and "$($combo2.SelectedItem)" -like 'zeta*(active)') 'F a chosen bank: preselected and marked active, as before'
    $bankOf = $quickT.GetMethod('BankOf', $Any)
    Check ($null -eq $bankOf.Invoke($null, @($combo.SelectedItem))) 'F with nothing picked the dialog has no bank to write to'

    # ---- H. Quick Add / Add segments ask first (ResolveAndSwitchBank) --------
    # The step both editor actions take before their dialog, with the question
    # answered here. No Assistant pane exists in this process, so the switch is
    # the settings write (into the temp data folder) - the path those actions
    # take when the pane was never opened.
    $choose = $viewT.GetMethod('ResolveAndSwitchBank', $Any)
    $reportT = [Action``2].MakeGenericType([string], [bool])
    $script:reported = $null
    $report = [scriptblock] { param($m, $e) $script:reported = @{ Message = $m; IsError = $e } } -as $reportT
    function Choose($project, $answer) {
        $script:asked = 0; $script:offer = $null; $script:answer = $answer; $script:reported = $null
        return $choose.Invoke($null, [object[]]@($project, $ask, $report))
    }
    function Active { return $svcT.GetProperty('Current', $Any).GetValue($null).AiSettings.ActiveMemoryBankName }

    $banks = Fresh
    UseSetting 'default'
    $before = Folders $banks
    $bank = Choose 'PROJ-001 Acme' ([Activator]::CreateInstance($replyT))
    Check ($null -eq $bank -and $script:asked -eq 1) 'H no bank chosen: asked before the dialog opens'
    Check ($script:reported -and -not $script:reported.IsError) 'H Cancel: told, not as an error (the action shows nothing)'
    Check (((Folders $banks) -join ',') -eq ($before -join ',') -and (Active) -eq 'default') 'H Cancel: no folder made, active bank unchanged'

    $bank = Choose 'PROJ-001 Acme' $null
    Check ($null -eq $bank -and -not $script:reported.IsError -and ((Folders $banks) -join ',') -eq ($before -join ',')) 'H question closed: same as Cancel'

    $bank = Choose 'PROJ-001 Acme' (Reply 'ProjectBank' 'proj-001-acme')
    Check ($bank -eq 'proj-001-acme' -and (Test-Path (Join-Path $banks 'proj-001-acme\brief.md'))) 'H create the project''s bank: made, with its files, and returned for the dialog to preselect'
    Check ((Active) -eq 'proj-001-acme') 'H and it is now the active bank'
    $settingsFile = $udp.GetProperty('SettingsFilePath', $Any).GetValue($null)
    Check ($settingsFile -like "$Root*" -and (Test-Path -LiteralPath $settingsFile)) 'H the switch was saved in the temp data folder, not the real one'
    Check (-not (Test-Path (Join-Path $banks 'default'))) 'H no default bank made'

    $bank = Choose 'PROJ-001 Acme' $null
    Check ($bank -eq 'proj-001-acme' -and $script:asked -eq 0) 'H next time: the chosen bank, not asked again'

    $banks = Fresh
    MakeBank $banks 'acme-legal'
    UseSetting ''
    $bank = Choose 'PROJ-001 Acme' (Reply 'Existing' 'acme-legal')
    Check ($bank -eq 'acme-legal' -and (Active) -eq 'acme-legal') 'H pick an existing bank: returned and made active'
    Check (-not (Test-Path (Join-Path $banks 'proj-001-acme')) -and -not (Test-Path (Join-Path $banks 'default'))) 'H and nothing created'

    $banks = Fresh
    MakeBank $banks 'default'
    UseSetting 'default'
    $bank = Choose 'PROJ-001 Acme' $null
    Check ($bank -eq 'default' -and $script:asked -eq 0) 'H a real bank named default: used, not asked'

    $banks = Fresh
    UseSetting ''
    $acl = Get-Acl -LiteralPath $banks
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, 'CreateFiles', 'ContainerInherit', 'InheritOnly', 'Deny')
    $acl.AddAccessRule($rule)
    Set-Acl -LiteralPath $banks -AclObject $acl
    try {
        $before = Folders $banks
        $bank = Choose 'PROJ-002 Acme' (Reply 'ProjectBank' 'proj-002-acme')
        Check ($null -eq $bank -and $script:reported.IsError -and $script:reported.Message -like 'Could not create memory bank*') 'H creation fails: no bank, the failure shown as an error'
        Check (((Folders $banks) -join ',') -eq ($before -join ',') -and [string]::IsNullOrEmpty((Active))) 'H and no half-made folder, active bank unchanged'
    }
    finally {
        $acl = Get-Acl -LiteralPath $banks
        $acl.RemoveAccessRule($rule) | Out-Null
        Set-Acl -LiteralPath $banks -AclObject $acl
    }

    # ---- I. Quick Add's "Also append to active translation prompt" ----------
    $actT = T 'Supervertaler.Trados.SuperMemoryQuickAddAction'
    $note = $actT.GetMethod('ShippedPromptNote', $Any)
    $append = $actT.GetMethod('AppendToPromptFile', $Any)
    $resolvePrompt = $actT.GetMethod('ResolveActivePromptPath', $Any)
    $qctor = @($quickT.GetConstructors($Any) | Where-Object { $_.GetParameters().Count -eq 8 })[0]
    $chkF = $quickT.GetField('_chkAppendToPrompt', $Any)

    $banks = Fresh
    MakeBank $banks 'acme-legal'
    UseSetting 'acme-legal'
    $lib = $paths.GetProperty('PromptLibraryDir', $Any).GetValue($null)
    if (-not $lib.StartsWith($Root)) { throw "Prompt library not in the temp folder: $lib" }
    $nl = "`r`n"
    $table = "## TERMINOLOGY$nl$nl| Source | Target | Notes |$nl|---|---|---|$nl| alpha | beta | |$nl$nl## Style$nl"
    $shippedDir = Join-Path $lib 'Translate\Default'
    New-Item -ItemType Directory -Force -Path $shippedDir | Out-Null
    $shipped = [string](Join-Path $shippedDir 'Default Translation Prompt.md')
    [IO.File]::WriteAllText($shipped, "---${nl}type: prompt${nl}name: `"Default Translation Prompt`"${nl}default: true${nl}read_only: true${nl}---${nl}${nl}$table")
    $ownDir = Join-Path $lib 'Translate\Acme'
    New-Item -ItemType Directory -Force -Path $ownDir | Out-Null
    $own = [string](Join-Path $ownDir 'Acme patents.md')
    [IO.File]::WriteAllText($own, "---${nl}type: prompt${nl}name: `"Acme patents`"${nl}default: false${nl}---${nl}${nl}$table")

    # Unchecked every time, for any prompt.
    $d = $qctor.Invoke([object[]]@('alpha', 'beta', 'Acme patents', 'English', 'Dutch', 'acme-legal', $null, $null))
    $chk = $chkF.GetValue($d)
    Check (-not $chk.Checked -and $chk.Enabled -and -not $d.AppendToPrompt) 'I your own prompt: the checkbox starts unchecked and can be ticked'
    $chk.Checked = $true
    Check ($d.AppendToPrompt) 'I ticked: appended'
    $d.Dispose()

    # The shipped prompt, chosen explicitly in the settings: greyed out, said why.
    $s = $svcT.GetProperty('Current', $Any).GetValue($null)
    $s.AiSettings.SelectedPromptPath = 'Translate\Default\Default Translation Prompt.md'
    $resolved = $resolvePrompt.Invoke($null, @())
    Check ($resolved -eq $shipped) 'I the Default Translation Prompt chosen explicitly resolves to the shipped file'
    $why = $note.Invoke($null, @($resolved))
    Check ($why -like 'The Default Translation Prompt ships with Supervertaler and is replaced on update*') "I and is recognised as shipped: $why"
    Check ($null -eq $note.Invoke($null, @($own))) 'I your own prompt is not'
    $d = $qctor.Invoke([object[]]@('alpha', 'beta', 'Default Translation Prompt', 'English', 'Dutch', 'acme-legal', $why, $null))
    $chk = $chkF.GetValue($d)
    $labels = @($d.Controls | Where-Object { $_ -is [System.Windows.Forms.Label] -and $_.Text -eq $why })
    Check (-not $chk.Checked -and -not $chk.Enabled -and $labels.Count -eq 1) 'I shipped prompt: checkbox unchecked, greyed out, the reason shown under it'
    $chk.Checked = $true
    Check (-not $d.AppendToPrompt) 'I and even checked by code it does not append'
    $d.Dispose()

    # The backstop: the append itself refuses the shipped file.
    $beforeBytes = [IO.File]::ReadAllBytes($shipped)
    $err = $append.Invoke($null, [object[]]@($shipped, 'gamma', 'delta', ''))
    Check ($err -eq $why -and [Linq.Enumerable]::SequenceEqual([byte[]]$beforeBytes, [byte[]][IO.File]::ReadAllBytes($shipped))) 'I appending to the shipped prompt is refused and the file is unchanged'
    $err = $append.Invoke($null, [object[]]@($own, 'gamma', 'delta', 'note'))
    $text = [IO.File]::ReadAllText($own)
    Check ($null -eq $err -and $text.Contains("| alpha | beta | |$nl| gamma | delta | note |")) 'I your own prompt: the row is appended under the table'
    $err = $append.Invoke($null, [object[]]@($null, 'gamma', 'delta', ''))
    Check ($err -like 'no prompt is selected*') 'I no prompt: refused with the reason'
    $s.AiSettings.SelectedPromptPath = ''

    # ---- G. the question dialog ----------------------------------------------
    function Offer($project, $projectBank, $exists, [string[]]$existing) {
        $o = [Activator]::CreateInstance($offerT)
        $offerT.GetField('ProjectName').SetValue($o, $project)
        $offerT.GetField('ProjectBank').SetValue($o, $projectBank)
        $offerT.GetField('ProjectBankExists').SetValue($o, [bool]$exists)
        $list = $offerT.GetField('Existing').GetValue($o)
        foreach ($e in $existing) { $list.Add($e) }
        return $o
    }
    function Field($o, $name) { return $dlgT.GetField($name, $Any).GetValue($o) }
    # What Continue answers (OnContinue stores it and closes; closing a form that
    # was never shown ends this PowerShell host, so the answer is read directly).
    function Picked($dlg) { return $dlgT.GetMethod('Picked', $Any).Invoke($dlg, @()) }
    $ctor = @($dlgT.GetConstructors($Any) | Where-Object { $_.GetParameters().Count -eq 2 })[0]

    $dlg = $ctor.Invoke(@((Offer 'PROJ-001 Acme' 'proj-001-acme' $false @('acme-legal')), 'The image descriptions (figures.md)'))
    Check ((Field $dlg '_rbProject').Checked -and (Field $dlg '_btnOk').Enabled) 'G the project bank is the suggested answer'
    Check ((Field $dlg '_rbProject').Text -like 'Create a bank for this project*') "G worded as creating it: $((Field $dlg '_rbProject').Text)"
    Check ("$($dlg.Reply.Answer)" -eq 'Cancel') 'G before Continue the answer is Cancel (closing the window cancels)'
    $p = Picked $dlg
    Check ("$($p.Answer)" -eq 'ProjectBank' -and $p.Bank -eq 'proj-001-acme') 'G Continue: the project bank'
    $dlg.Dispose()

    $dlg = $ctor.Invoke(@((Offer 'PROJ-001 Acme' 'proj-001-acme' $true @('acme-legal', 'proj-001-acme')), 'x'))
    Check ((Field $dlg '_rbProject').Text -like 'Use the bank named after this project*') 'G an existing project bank is worded as using it'
    (Field $dlg '_rbExisting').Checked = $true
    Check (-not (Field $dlg '_btnOk').Enabled) 'G "existing" with none picked: Continue unavailable'
    (Field $dlg '_cmbExisting').SelectedItem = 'acme-legal'
    Check ((Field $dlg '_btnOk').Enabled) 'G and available once one is picked'
    $p = Picked $dlg
    Check ("$($p.Answer)" -eq 'Existing' -and $p.Bank -eq 'acme-legal') 'G Continue: the picked bank'
    $dlg.Dispose()

    $dlg = $ctor.Invoke(@((Offer $null $null $false @()), 'x'))
    Check (-not (Field $dlg '_hasProjectBank') -and -not (Field $dlg '_btnOk').Enabled) 'G no project name and no banks: nothing to pick, only Cancel'
    Check ($null -eq (Picked $dlg) -and "$($dlg.Reply.Answer)" -eq 'Cancel') 'G and Continue has nothing to answer'
    $dlg.Dispose()

    # ---- J. the SuperMemory dropdown: "(no project bank)" (live test 1 Dec) ---
    $tbT = T 'Supervertaler.Trados.Controls.SuperMemoryToolbar'
    $none = $tbT.GetField('NoBankPlaceholder', $Any).GetValue($null)
    $tb = [Activator]::CreateInstance($tbT)
    $cmb = $tbT.GetField('_cmbMemoryBank', $Any).GetValue($tb)
    # The closed box shows the text left of its arrow button; both scale with
    # the display, so the comparison holds at every scaling.
    $room = $cmb.Width - [System.Windows.Forms.SystemInformation]::VerticalScrollBarWidth - 6
    $need = [System.Windows.Forms.TextRenderer]::MeasureText($none, $cmb.Font).Width
    Check ($need -le $room) "J '$none' fits the closed box ($need of $room px)"

    $script:noBankAsked = 0; $script:switchedTo = $null
    $tb.add_NoProjectBankRequested({ $script:noBankAsked++ })
    $tb.add_MemoryBankChanged({ param($s, $e) $script:switchedTo = $e.BankName })
    $list = New-Object 'System.Collections.Generic.List[string]'
    foreach ($b in @($none, 'acme-legal', '_shared')) { $list.Add($b) }

    $tb.SetMemoryBanks($list, 'acme-legal')
    Check ("$($cmb.SelectedItem)" -eq 'acme-legal' -and @($cmb.Items)[0] -eq $none) 'J a bank chosen: it is selected, and the way back is the first row'
    $cmb.SelectedItem = $none
    Check ($script:noBankAsked -eq 1 -and "$($cmb.SelectedItem)" -eq 'acme-legal' -and $null -eq $script:switchedTo) 'J picking it asks the pane once, shows the old bank until the pane repopulates, and switches to no bank by name'

    $tb.SetMemoryBanks($list, $none)
    Check ("$($cmb.SelectedItem)" -eq $none -and $null -eq $tb.SelectedMemoryBank) 'J no bank chosen: the row is selected and is not a bank'
    $cmb.SelectedIndex = 1; $cmb.SelectedItem = $none
    Check ($script:noBankAsked -eq 2 -and $script:switchedTo -eq 'acme-legal') 'J from there a bank can be picked, and the way back works again'
    $tb.SetMemoryBanks($list, $none)
    $script:noBankAsked = 0
    $cmb.SelectedItem = $none
    Check ($script:noBankAsked -eq 0) 'J picking it when it is already the state does nothing'
    $tb.Dispose()

    # ---- K. Quick Add with _shared chosen: said, listed once -----------------
    $banks = Fresh
    MakeBank $banks 'acme-legal'
    $combo3 = New-Object System.Windows.Forms.ComboBox
    $combo3.DropDownStyle = 'DropDownList'
    $fill.Invoke($null, [object[]]@($combo3.psobject.BaseObject, '_shared')) | Out-Null
    $sharedRows = @(@($combo3.Items) | Where-Object { "$_" -like '_shared*' })
    Check ($sharedRows.Count -eq 1 -and "$($combo3.SelectedItem)" -like '_shared*(applies to all banks)') "K _shared active: listed once, preselected, with what it means: $(@($combo3.Items) -join ' | ')"
    Check ($bankOf.Invoke($null, @($combo3.SelectedItem)) -eq '_shared') 'K and it still writes to _shared'

    UseSetting '_shared'
    $d = $qctor.Invoke([object[]]@('stekker', 'plug', 'Acme patents', 'Dutch', 'English', '_shared', $null, $null))
    $lbl = $quickT.GetField('_lblDestination', $Any).GetValue($d)
    Check ($lbl.Text -like '*_shared*every job*every client*') "K the destination line says it goes with every job: $($lbl.Text)"
    $w = [System.Windows.Forms.TextRenderer]::MeasureText($lbl.Text, $lbl.Font).Width
    Check ($w -le $lbl.Width) "K and fits its one line ($w of $($lbl.Width) px)"
    $d.Dispose()
    $d = $qctor.Invoke([object[]]@('stekker', 'plug', 'Acme patents', 'Dutch', 'English', 'acme-legal', $null, $null))
    $lbl = $quickT.GetField('_lblDestination', $Any).GetValue($d)
    Check ($lbl.Text -like '*in  acme-legal' -and $lbl.Text -notlike '*every job*') "K a client bank: the plain destination line: $($lbl.Text)"
    $d.Dispose()
}
catch {
    Check $false ("the run threw: " + $_.Exception.ToString())
}
finally {
    $svcT.GetField('_current', $Any).SetValue($null, $null)
    try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host "RESULT $($script:checks) $($script:fails)"
