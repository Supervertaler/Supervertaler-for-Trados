# The usage log in the team folder (216).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\team_usage_log_test.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\team_usage_log_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# A person who ticks Settings > General > "Also write my AI usage and costs to
# the team folder" has their ledger lines (trados\usage\usage-YYYY-MM.jsonl)
# copied to <team folder>\usage-logs\usage_YYYY-MM_<user>_<computer>.csv. The
# ledger is the master and the team file catches up from it. This pins:
#
#   A  The file: name, header, byte-order mark, one line per request in ledger
#      order; never the error text or the project, file and client names; a
#      second copy with nothing new writes nothing.
#   B  New ledger lines are appended once.
#   C  Team folder missing: a problem is reported, the folder is NOT created,
#      and when it is there again every line arrives, once.
#   D  Team folder gone halfway through (renamed away), lines made meanwhile,
#      folder back: they arrive in order, none twice.
#   E  The file held open by another program (as Excel holds it): a problem,
#      nothing lost; released, the lines arrive, none twice.
#   F  A new session (nothing remembered) over an existing team file repeats
#      nothing.
#   G  Two Studio versions at once (two copiers, one ledger, one team file):
#      every line once, whichever copies first.
#   H  Months: each month its own file; nothing from before the person agreed,
#      neither an earlier month nor an earlier line; the month before is
#      caught up after the month changes.
#   I  CSV: a comma, a quote, a line break and a leading = in a name survive a
#      round trip through a CSV reader; the file name is a safe one.
#   J  A last line cut short (full disk): the next line starts on its own line.
#   K  A team file someone edited (its last line is not in the ledger): nothing
#      old is repeated, new lines are added.
#   L  A team file deleted during the session is written again in full.
#   M  A ledger synced between two computers: only this computer's lines are
#      copied; lines from before 216 (naming nobody) are.
#   N  A file with another version's header is left alone; a second file is used.
#   O  Size: appending to a 200,000-line team file takes no longer than to a
#      small one, and a 20,000-line month is caught up in seconds.
#   P  The running plugin: off by default (nothing written, no folder made);
#      switched on, a ledger line reaches the team folder; a team folder that
#      does not answer never holds up the ledger write; after a failure the
#      next try waits.
#   Q  The ledger itself: a request's line names the user, the computer and the
#      memory bank ("default" = none chosen = left out).
#
# Each Studio build (2022 = Studio17 and 2024 = Studio18 in 32-bit PowerShell,
# 2026 = Studio19 in 64-bit) runs in its own process. Everything happens in a
# temp data folder and a temp team folder set in-process, with a settings
# instance set in memory and never saved. No AI request is made and no window
# is shown. The parent checks that the real ledger and the real team folder
# are untouched afterwards.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-team-usage-log-test"),
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$Root = [IO.Path]::GetFullPath($Root)
$tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
if (-not $Root.StartsWith($tempRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing to use $Root as the test root: it is not under $tempRoot." }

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

    # What must not change: this computer's real ledger and real team folder,
    # wherever config.json says they are.
    $real = @()
    $config = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Supervertaler\config.json'
    $dataRoot = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Supervertaler'
    if (Test-Path -LiteralPath $config) {
        try {
            $cfg = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json
            if ($cfg.user_data_path) { $dataRoot = [string]$cfg.user_data_path }
            if ($cfg.team_folder) { $real += (Join-Path ([string]$cfg.team_folder) 'usage-logs') }
        } catch { }
    }
    $real += (Join-Path $dataRoot 'trados\usage')
    function Snapshot {
        $out = @()
        foreach ($dir in $real) {
            if (Test-Path -LiteralPath $dir) {
                $out += @(Get-ChildItem -LiteralPath $dir -File -Force -ErrorAction SilentlyContinue |
                    ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" })
            } else { $out += "$dir|absent" }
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
    Write-Host "$(if ($same) {'PASS'} else {'FAIL'}) the real usage ledger and the real team folder's usage-logs are untouched (a running Studio may add to the ledger)"
    Write-Host ""
    Write-Host "$total checks over $($dlls.Count) build(s), $failed failed"
    try { Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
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
$udp     = T 'Supervertaler.Trados.Settings.UserDataPath'
$svcT    = T 'Supervertaler.Trados.Settings.SettingsService'
$tlsT    = T 'Supervertaler.Trados.Settings.TermLensSettings'
$aiT     = T 'Supervertaler.Trados.Settings.AiSettings'
$mirrorT = T 'Supervertaler.Trados.Core.TeamUsageMirror'
$teamT   = T 'Supervertaler.Trados.Core.TeamUsageLog'
$storeT  = T 'Supervertaler.Trados.Core.UsageStore'
$recT    = T 'Supervertaler.Trados.Core.UsageRecord'
$loggerT = T 'Supervertaler.Trados.Core.UsageLogger'
$entryT  = T 'Supervertaler.Core.Models.PromptLogEntry'

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Root | Out-Null

# Isolate first: the data folder is a temp one from here on, with no team folder.
$data0 = Join-Path $Root 'data0'
New-Item -ItemType Directory -Force -Path $data0 | Out-Null
$paths.GetMethod('Set', $Any).Invoke($null, @([string]$data0)) | Out-Null
$paths.GetField('_contentRoot', $Any).SetValue($null, [string]$data0)
$paths.GetField('_teamFolder', $Any).SetValue($null, $null)

$utf8 = New-Object System.Text.UTF8Encoding($false)
$script:n = 0; $script:id = 0
$User = 'tester'; $Pc = 'PC-01'

# A fresh ledger folder and team folder for each case.
function Fresh {
    $script:n++
    $c = @{ Usage = (Join-Path $Root "c$($script:n)\data\trados\usage"); Team = (Join-Path $Root "c$($script:n)\team") }
    New-Item -ItemType Directory -Force -Path $c.Usage | Out-Null
    New-Item -ItemType Directory -Force -Path $c.Team | Out-Null
    return $c
}
function Mirror($c, $user = $User, $pc = $Pc) {
    return [Activator]::CreateInstance($mirrorT, @([string]$c.Usage, [string]$c.Team, [string]$user, [string]$pc))
}
function J($s) { return ($s -replace '\\', '\\' -replace '"', '\"' -replace "`r", '\r' -replace "`n", '\n') }
# One ledger line, as the plugin writes it, with the things the team must never see.
function Add($c, $month, $ts, $user = $User, $pc = $Pc, $bank = 'acme-bank', $model = 'model-x', $legacy = $false) {
    $script:id++
    $id = 'id{0:d6}' -f $script:id
    $who = if ($legacy) { '' } else { ',"user":"' + (J $user) + '","computer":"' + (J $pc) + '","memory_bank":"' + (J $bank) + '"' }
    $line = '{"id":"' + $id + '","ts":"' + $ts + '","product":"trados","app_version":"18.20.216.0","task":"Chat","provider":"Prov","model":"' + (J $model) +
        '","project":"SECRETPROJECT","project_key":"SECRETKEY","file":"SECRETFILE.docx","client":"SECRETCLIENT","src_lang":"nl-NL","tgt_lang":"en-GB",' +
        '"in_regular":100,"in_cache_read":20,"in_cache_write":5,"out":50,"source":"actual","cost_usd":0.0123,"cost_known":true,"duration_s":1.5,"ok":false,"error":"SECRETERROR text of the request"' + $who + '}'
    [IO.File]::AppendAllText((Join-Path $c.Usage "usage-$month.jsonl"), $line + "`n", $utf8)
    return $id
}
$Dec = [DateTime]::SpecifyKind([DateTime]'2026-12-17T10:00:00', 'Utc')
$Dec1 = [DateTime]::SpecifyKind([DateTime]'2026-12-01T00:00:00', 'Utc')
function Flush($m, $since = $Dec1, $now = $Dec) { return $m.Flush($since, $now) }
function TeamFile($c, $month = '2026-12', $user = $User, $pc = $Pc, $suffix = '') { return (Join-Path $c.Team "usage-logs\usage_${month}_${user}_${pc}${suffix}.csv") }
function Lines($path) { return @([IO.File]::ReadAllLines($path) | Where-Object { $_ -ne '' }) }
function Ids($path) { return @(Lines $path | Select-Object -Skip 1 | ForEach-Object { ($_ -split ',')[0] }) }
function SameList($a, $b) { return (@($a) -join '|') -eq (@($b) -join '|') }

# ── A ──
$c = Fresh; $m = Mirror $c
$a1 = Add $c '2026-12' '2026-12-02T09:00:00Z'; $a2 = Add $c '2026-12' '2026-12-02T09:05:00Z'; $a3 = Add $c '2026-12' '2026-12-03T10:00:00Z'
$r = Flush $m
$f = TeamFile $c
Check ($r.Problem -eq $null -and $r.Written -eq 3) "A three ledger lines are written (written=$($r.Written), problem=$($r.Problem))"
Check (Test-Path -LiteralPath $f) "A the file is usage-logs\usage_2026-12_tester_PC-01.csv"
$bytes = [IO.File]::ReadAllBytes($f)
Check ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) "A it starts with the byte-order mark Excel needs"
$ls = Lines $f
Check ($ls[0].TrimStart([char]0xFEFF) -eq 'id,timestamp_utc,user,computer,product,app_version,task,provider,model,memory_bank,input_tokens,input_cache_read,input_cache_write,output_tokens,chars,cost_usd,cost_known,source,duration_s,ok') "A the header is the agreed column list"
Check (SameList (Ids $f) @($a1, $a2, $a3)) "A one line per request, in ledger order"
Check ($ls[1] -eq "$a1,2026-12-02T09:00:00Z,tester,PC-01,trados,18.20.216.0,Chat,Prov,model-x,acme-bank,125,20,5,50,,0.0123,true,actual,1.5,false") "A a line holds who, when, mode, model, bank, tokens and cost: $($ls[1])"
$text = [IO.File]::ReadAllText($f)
Check ($text -notmatch 'SECRET') "A no error text and no project, file or client name in the team file"
$len = (Get-Item -LiteralPath $f).Length
$r = Flush $m
Check ($r.Written -eq 0 -and $r.Problem -eq $null -and (Get-Item -LiteralPath $f).Length -eq $len) "A a second copy with nothing new writes nothing"

# ── B ──
$b1 = Add $c '2026-12' '2026-12-04T10:00:00Z'; $b2 = Add $c '2026-12' '2026-12-04T10:01:00Z'
$r = Flush $m
Check ($r.Written -eq 2 -and (SameList (Ids $f) @($a1, $a2, $a3, $b1, $b2))) "B new ledger lines are appended once, in order"

# ── C ──
$c = Fresh; $m = Mirror $c
Remove-Item -LiteralPath $c.Team -Recurse -Force
$x1 = Add $c '2026-12' '2026-12-02T09:00:00Z'; $x2 = Add $c '2026-12' '2026-12-02T09:01:00Z'
$r = Flush $m
Check ($r.Problem -ne $null -and $r.Written -eq 0) "C team folder missing: a problem is reported ($($r.Problem))"
Check (-not (Test-Path -LiteralPath $c.Team)) "C the missing team folder is not created"
$r = Flush $m
Check ($r.Problem -ne $null -and -not (Test-Path -LiteralPath $c.Team)) "C still missing: still a problem, still nothing created"
New-Item -ItemType Directory -Force -Path $c.Team | Out-Null
$x3 = Add $c '2026-12' '2026-12-02T09:02:00Z'
$r = Flush $m
Check ($r.Problem -eq $null -and (SameList (Ids (TeamFile $c)) @($x1, $x2, $x3))) "C folder back: every line arrives, once, in order"

# ── D ──
$c = Fresh; $m = Mirror $c
$d1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$null = Flush $m
$away = $c.Team + '-away'
Rename-Item -LiteralPath $c.Team -NewName (Split-Path -Leaf $away)
$d2 = Add $c '2026-12' '2026-12-02T09:10:00Z'; $d3 = Add $c '2026-12' '2026-12-02T09:11:00Z'
$r1 = Flush $m; $r2 = Flush $m
Check ($r1.Problem -ne $null -and $r2.Problem -ne $null -and -not (Test-Path -LiteralPath $c.Team)) "D team folder gone halfway: a problem each time, nothing created"
Check ((Lines (Join-Path $c.Usage 'usage-2026-12.jsonl')).Count -eq 3) "D the ledger still has all three lines"
Rename-Item -LiteralPath $away -NewName (Split-Path -Leaf $c.Team)
$d4 = Add $c '2026-12' '2026-12-02T09:12:00Z'
$r = Flush $m
Check ($r.Problem -eq $null -and $r.Written -eq 3 -and (SameList (Ids (TeamFile $c)) @($d1, $d2, $d3, $d4))) "D folder back: the lines made meanwhile arrive in order, none twice"
$r = Flush $m
Check ($r.Written -eq 0 -and (Ids (TeamFile $c)).Count -eq 4) "D and nothing more on the next copy"

# ── E ──
$c = Fresh; $m = Mirror $c
$e1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$null = Flush $m
$f = TeamFile $c
$held = New-Object IO.FileStream($f, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
try {
    $e2 = Add $c '2026-12' '2026-12-02T09:20:00Z'; $e3 = Add $c '2026-12' '2026-12-02T09:21:00Z'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Flush $m
    $sw.Stop()
    Check ($r.Problem -ne $null -and $r.Written -eq 0) "E file held open by another program: a problem, nothing written ($($r.Problem))"
    Check ($sw.ElapsedMilliseconds -lt 2000) "E and it gives up at once ($($sw.ElapsedMilliseconds) ms)"
    $r = Flush $m
    Check ($r.Problem -ne $null) "E still held: still a problem"
} finally { $held.Dispose() }
$r = Flush $m
Check ($r.Problem -eq $null -and $r.Written -eq 2 -and (SameList (Ids $f) @($e1, $e2, $e3))) "E released: the waiting lines arrive in order, none twice"

# ── F ──
$m2 = Mirror $c
$r = Flush $m2
Check ($r.Written -eq 0 -and (Ids $f).Count -eq 3) "F a new session over an existing team file repeats nothing"
$f1 = Add $c '2026-12' '2026-12-02T09:30:00Z'
$r = Flush $m2
Check ($r.Written -eq 1 -and (SameList (Ids $f) @($e1, $e2, $e3, $f1))) "F and adds exactly the new line"

# ── G ──
$c = Fresh; $ma = Mirror $c; $mb = Mirror $c
$want = @()
for ($i = 0; $i -lt 12; $i++) {
    $want += (Add $c '2026-12' ('2026-12-05T10:{0:d2}:00Z' -f $i))
    switch ($i % 4) {
        0 { $null = Flush $ma; $null = Flush $mb }
        1 { $null = Flush $mb; $null = Flush $ma }
        2 { $null = Flush $mb }
        3 { $null = Flush $ma; $null = Flush $ma; $null = Flush $mb }
    }
}
$null = Flush $ma; $null = Flush $mb
Check (SameList (Ids (TeamFile $c)) $want) "G two Studio versions, one ledger, one team file: every line once, in order"
# One of them has the file open for writing while the other tries.
$f = TeamFile $c
$held = New-Object IO.FileStream($f, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
try { $want += (Add $c '2026-12' '2026-12-05T11:00:00Z'); $r = Flush $mb } finally { $held.Dispose() }
$ra = Flush $ma; $rb = Flush $mb
Check ($r.Problem -ne $null -and ($ra.Written + $rb.Written) -eq 1 -and (SameList (Ids $f) $want)) "G one writing while the other tries: the line is written once"

# ── H ──
$c = Fresh; $m = Mirror $c
$n1 = Add $c '2026-11' '2026-11-20T10:00:00Z'
$h0 = Add $c '2026-12' '2026-12-01T08:00:00Z'; $h1 = Add $c '2026-12' '2026-12-10T08:00:00Z'
$r = Flush $m
Check ((SameList (Ids (TeamFile $c)) @($h0, $h1)) -and -not (Test-Path -LiteralPath (TeamFile $c '2026-11'))) "H agreed on 1 December: December is copied, November is not, and no November file is made"
$c = Fresh; $m = Mirror $c
$h2 = Add $c '2026-12' '2026-12-05T08:00:00Z'; $h3 = Add $c '2026-12' '2026-12-12T08:00:00Z'
$since = [DateTime]::SpecifyKind([DateTime]'2026-12-10T00:00:00', 'Utc')
$r = Flush $m $since $Dec
Check (SameList (Ids (TeamFile $c)) @($h3)) "H a line from before the person agreed is never copied, also within the month"
$c = Fresh; $m = Mirror $c
$h4 = Add $c '2026-12' '2026-12-30T08:00:00Z'
$null = Flush $m
$h5 = Add $c '2026-12' '2026-12-31T23:59:00Z'
$h6 = Add $c '2027-01' '2027-01-01T00:01:00Z'
$Jan = [DateTime]::SpecifyKind([DateTime]'2027-01-01T00:02:00', 'Utc')
$r = Flush $m $Dec1 $Jan
Check ((SameList (Ids (TeamFile $c)) @($h4, $h5)) -and (SameList (Ids (TeamFile $c '2027-01')) @($h6))) "H month change: December's last line is caught up, January has its own file"
$Mar = [DateTime]::SpecifyKind([DateTime]'2027-03-05T00:00:00', 'Utc')
$r = Flush $m $Dec1 $Mar
Check ($r.Problem -eq $null -and $r.Written -eq 0 -and @(Get-ChildItem -LiteralPath (Join-Path $c.Team 'usage-logs') -File).Count -eq 2) "H two months on: nothing more is read or made (catch-up reaches one month back)"

# ── I ──
$c = Fresh
$oddUser = 'O"Brien, J'; $oddPc = 'PC 02'
$m = Mirror $c $oddUser $oddPc
$i1 = Add $c '2026-12' '2026-12-02T09:00:00Z' $oddUser $oddPc '=HYPERLINK("x"), bank' "model, `"large`"`r`nsecond line"
$i2 = Add $c '2026-12' '2026-12-02T09:01:00Z' $oddUser $oddPc 'plain' 'model-y'
$r = Flush $m
$f = @(Get-ChildItem -LiteralPath (Join-Path $c.Team 'usage-logs') -File)
Check ($f.Count -eq 1 -and $f[0].Name -eq 'usage_2026-12_O-Brien--J_PC-02.csv') "I the file name is a safe one: $($f[0].Name)"
$rows = @(Import-Csv -LiteralPath $f[0].FullName -Encoding UTF8)
Check ($rows.Count -eq 2 -and (Lines $f[0].FullName).Count -eq 3) "I two requests are two lines and two rows, line break in a name or not"
Check ($rows[0].user -eq $oddUser -and $rows[0].computer -eq $oddPc) "I a comma and a quote in the user name survive: $($rows[0].user)"
Check ($rows[0].model -eq 'model, "large"  second line') "I a comma, quotes and a line break in the model name: $($rows[0].model)"
Check ($rows[0].memory_bank -eq "'=HYPERLINK(`"x`"), bank") "I a name starting with = is not a formula: $($rows[0].memory_bank)"
Check ($rows[1].id -eq $i2 -and $rows[1].model -eq 'model-y' -and $rows[1].cost_usd -eq '0.0123' -and $rows[1].ok -eq 'false') "I the row after it is read correctly"
$i3 = Add $c '2026-12' '2026-12-02T09:02:00Z' $oddUser $oddPc 'plain' 'model-y'
$r = Flush (Mirror $c $oddUser $oddPc)
Check ($r.Written -eq 1 -and @(Import-Csv -LiteralPath $f[0].FullName -Encoding UTF8).Count -eq 3) "I a new session finds its place after such a line: one line added"

# ── J ──
$c = Fresh; $m = Mirror $c
$j1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$null = Flush $m
$f = TeamFile $c
[IO.File]::AppendAllText($f, 'id999999,2026-12-02T09:0', $utf8)      # cut short, no line break
$j2 = Add $c '2026-12' '2026-12-02T09:05:00Z'
$r = Flush (Mirror $c)
$ls = Lines $f
Check ($r.Problem -eq $null -and $ls.Count -eq 4 -and $ls[3].StartsWith("$j2,") -and $ls[2] -eq 'id999999,2026-12-02T09:0') "J after a line cut short, the next line starts on its own line"
$r = Flush (Mirror $c)
Check ($r.Written -eq 0 -and (Lines $f).Count -eq 4) "J and is not written again"

# ── K ──
$c = Fresh
$k1 = Add $c '2026-12' '2026-12-02T09:00:00Z'; $k2 = Add $c '2026-12' '2026-12-02T09:01:00Z'
$null = Flush (Mirror $c)
$f = TeamFile $c
$ls = Lines $f
[IO.File]::WriteAllLines($f, @($ls[0], 'someone-elses-id,2026-12-02T09:00:00Z,tester,PC-01,trados,,Chat,,,,1,0,0,1,,0,true,actual,1,true'), $utf8)
$m = Mirror $c
$r = Flush $m
Check ($r.Written -eq 0 -and (Lines $f).Count -eq 2) "K a team file someone edited: nothing old is repeated"
$k3 = Add $c '2026-12' '2026-12-02T09:02:00Z'
$r = Flush $m
Check ($r.Written -eq 1 -and (Lines $f)[2].StartsWith("$k3,")) "K and the next request is added"

# ── L ──
$c = Fresh; $m = Mirror $c
$l1 = Add $c '2026-12' '2026-12-02T09:00:00Z'; $l2 = Add $c '2026-12' '2026-12-02T09:01:00Z'
$null = Flush $m
Remove-Item -LiteralPath (TeamFile $c) -Force
$r = Flush $m
Check ($r.Written -eq 2 -and (SameList (Ids (TeamFile $c)) @($l1, $l2))) "L a team file deleted during the session is written again in full, once"

# ── M ──
$c = Fresh; $m = Mirror $c
$m0 = Add $c '2026-12' '2026-12-02T08:00:00Z' -legacy $true
$m1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$m2x = Add $c '2026-12' '2026-12-02T09:01:00Z' $User 'OTHER-PC'
$m3x = Add $c '2026-12' '2026-12-02T09:02:00Z' 'colleague' $Pc
$m4 = Add $c '2026-12' '2026-12-02T09:03:00Z' 'TESTER' 'pc-01'
$r = Flush $m
Check (SameList (Ids (TeamFile $c)) @($m0, $m1, $m4)) "M a ledger shared by two computers: only this user's lines from this computer (and those from before 216) are copied"
$rows = @(Import-Csv -LiteralPath (TeamFile $c) -Encoding UTF8)
Check ($rows[0].user -eq $User -and $rows[0].computer -eq $Pc -and $rows[0].memory_bank -eq '') "M a line from before 216 gets this user and computer, and no bank"
$other = Mirror $c $User 'OTHER-PC'
$r = Flush $other
Check ((SameList (Ids (TeamFile $c '2026-12' $User 'OTHER-PC')) @($m0, $m2x)) -and (Ids (TeamFile $c)).Count -eq 3) "M the other computer writes its own file and leaves this one alone"

# ── N ──
$c = Fresh; $m = Mirror $c
New-Item -ItemType Directory -Force -Path (Join-Path $c.Team 'usage-logs') | Out-Null
$old = "id,timestamp_utc,user`r`nold1,2026-12-01T00:00:00Z,tester`r`n"
[IO.File]::WriteAllText((TeamFile $c), $old, $utf8)
$n1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$r = Flush $m
Check ([IO.File]::ReadAllText((TeamFile $c)) -eq $old) "N a file with another version's header is left as it is"
Check ($r.Written -eq 1 -and (SameList (Ids (TeamFile $c -suffix '_2')) @($n1))) "N and a second file for the month is used"
$n2 = Add $c '2026-12' '2026-12-02T09:01:00Z'
$r = Flush (Mirror $c)
Check ($r.Written -eq 1 -and (SameList (Ids (TeamFile $c -suffix '_2')) @($n1, $n2))) "N also by the next session"

# ── O ──
$c = Fresh; $m = Mirror $c
$o1 = Add $c '2026-12' '2026-12-02T09:00:00Z'
$null = Flush $m
$f = TeamFile $c
$small = [Diagnostics.Stopwatch]::StartNew()
$o2 = Add $c '2026-12' '2026-12-02T09:01:00Z'; $null = Flush $m
$small.Stop()
# Grow the team file to 200,000 lines, ending on the ledger's last line.
$keep = Lines $f
$filler = New-Object System.Text.StringBuilder
for ($i = 0; $i -lt 2000; $i++) { [void]$filler.Append("fill$i,2026-12-02T09:00:30Z,tester,PC-01,trados,18.20.216.0,BatchTranslate,Provider,some-model-name-5-5,acme-bank,48210,41000,0,3120,,0.0412,true,actual,12.4,true`r`n") }
$block = $filler.ToString()
$w = New-Object IO.StreamWriter($f, $false, $utf8)
$w.Write($keep[0] + "`r`n" + $keep[1] + "`r`n")
for ($i = 0; $i -lt 100; $i++) { $w.Write($block) }
$w.Write($keep[2] + "`r`n")
$w.Dispose()
$bigLen = (Get-Item -LiteralPath $f).Length
$o3 = Add $c '2026-12' '2026-12-02T09:02:00Z'
$big = [Diagnostics.Stopwatch]::StartNew()
$r = Flush $m
$big.Stop()
Check ($r.Written -eq 1 -and (Get-Item -LiteralPath $f).Length -gt $bigLen) "O one line is appended to a 200,000-line team file ($([int]($bigLen / 1MB)) MB)"
Check ($big.ElapsedMilliseconds -lt 500) "O in $($big.ElapsedMilliseconds) ms (a small file: $($small.ElapsedMilliseconds) ms) - the file is not reread"
$o4 = Add $c '2026-12' '2026-12-02T09:03:00Z'
$fresh = [Diagnostics.Stopwatch]::StartNew()
$r = Flush (Mirror $c)
$fresh.Stop()
Check ($r.Written -eq 1 -and $fresh.ElapsedMilliseconds -lt 500) "O a new session finds its place in it in $($fresh.ElapsedMilliseconds) ms"
$tailText = [IO.File]::ReadAllText($f)
Check ($tailText.EndsWith("`r`n") -and ($tailText.Substring($tailText.Length - 400) -match [regex]::Escape($o4))) "O and the last line is the newest request"
# A 20,000-line month (five times a very heavy user's) caught up from nothing.
$c = Fresh; $m = Mirror $c
$ledger = Join-Path $c.Usage 'usage-2026-12.jsonl'
$sb = New-Object System.Text.StringBuilder
for ($i = 0; $i -lt 20000; $i++) {
    [void]$sb.Append('{"id":"bulk' + $i + '","ts":"2026-12-02T09:00:00Z","product":"trados","app_version":"18.20.216.0","task":"Translate","provider":"Prov","model":"model-x","project":"SECRETPROJECT","file":"SECRETFILE","client":"SECRETCLIENT","in_regular":100,"in_cache_read":0,"in_cache_write":0,"out":50,"source":"actual","cost_usd":0.01,"cost_known":true,"duration_s":1.5,"ok":true,"error":null,"user":"tester","computer":"PC-01","memory_bank":"acme-bank"}' + "`n")
}
[IO.File]::WriteAllText($ledger, $sb.ToString(), $utf8)
$all = [Diagnostics.Stopwatch]::StartNew()
$r = Flush $m
$all.Stop()
Check ($r.Written -eq 20000 -and $all.ElapsedMilliseconds -lt 20000) "O a 20,000-line month is caught up from nothing in $($all.ElapsedMilliseconds) ms"
$one = [Diagnostics.Stopwatch]::StartNew()
[IO.File]::AppendAllText($ledger, '{"id":"bulkLast","ts":"2026-12-02T09:00:01Z","product":"trados","task":"Translate","provider":"Prov","model":"model-x","in_regular":1,"out":1,"source":"actual","cost_usd":0.01,"cost_known":true,"duration_s":1,"ok":true,"user":"tester","computer":"PC-01"}' + "`n", $utf8)
$r = Flush $m
$one.Stop()
Check ($r.Written -eq 1 -and $one.ElapsedMilliseconds -lt 500) "O and the next line after that takes $($one.ElapsedMilliseconds) ms - the ledger is not reread either"

# ── P ── the running plugin ──
function UseSettings($on, $since) {
    $s = [Activator]::CreateInstance($tlsT)
    $ai = [Activator]::CreateInstance($aiT)
    $ai.TeamUsageLog = $on
    $ai.TeamUsageLogSince = $since
    $ai.ActiveMemoryBankName = 'acme-bank'
    $tlsT.GetProperty('AiSettings').SetValue($s, $ai)
    $svcT.GetField('_current', $Any).SetValue($null, $s)
    return $s
}
function UseFolders($c, $team) {
    $dataRoot = Split-Path -Parent (Split-Path -Parent $c.Usage)
    $paths.GetMethod('Set', $Any).Invoke($null, @([string]$dataRoot)) | Out-Null
    $paths.GetField('_contentRoot', $Any).SetValue($null, [string]$dataRoot)
    $paths.GetField('_teamFolder', $Any).SetValue($null, $team)
    $now = $udp.GetProperty('UsageDir', $Any).GetValue($null)
    if ($now -ne $c.Usage) { throw "Not pointed at the temp ledger: $now" }
}
function TeamState($name) { return $teamT.GetProperty($name, $Any).GetValue($null) }
function ResetTeam {
    foreach ($fld in @('_mirror', '_mirrorKey')) { $teamT.GetField($fld, $Any).SetValue($null, $null) }
    $teamT.GetField('_notBeforeUtc', $Any).SetValue($null, [DateTime]::MinValue)
    foreach ($p in @('LastOkUtc', 'Problem', 'ProblemSinceUtc')) { $teamT.GetProperty($p, $Any).SetValue($null, $null) }
}
function WaitIdle($ms = 8000) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $ms) {
        if (-not $teamT.GetField('_running', $Any).GetValue($null)) { return $true }
        Start-Sleep -Milliseconds 20
    }
    return $false
}
function NewRecord($id) {
    $rec = [Activator]::CreateInstance($recT)
    $rec.Id = $id; $rec.Ts = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'); $rec.Product = 'trados'; $rec.Task = 'Chat'
    $rec.Provider = 'Prov'; $rec.Model = 'model-x'; $rec.Project = 'SECRETPROJECT'; $rec.Client = 'SECRETCLIENT'; $rec.Error = 'SECRETERROR'
    $rec.User = [Environment]::UserName; $rec.Computer = [Environment]::MachineName; $rec.MemoryBank = 'acme-bank'
    return $rec
}
function AppendToLedger($id) { $storeT.GetMethod('Append', $Any).Invoke($null, @((NewRecord $id))) }
function LiveTeamFiles($c) {
    $dir = Join-Path $c.Team 'usage-logs'
    if (-not (Test-Path -LiteralPath $dir)) { return @() }
    return @(Get-ChildItem -LiteralPath $dir -File)
}
$monthStart = $teamT.GetMethod('StartOfThisMonth', $Any).Invoke($null, @())
Check ($monthStart -match '^\d{4}-\d{2}-01T00:00:00Z$') "P ticking the box shares from the first day of this month ($monthStart)"

$c = Fresh; ResetTeam; UseFolders $c $c.Team; $null = UseSettings $false $null
AppendToLedger 'p-off-1'
$null = WaitIdle
Check ((Lines (Join-Path $c.Usage ("usage-" + [DateTime]::UtcNow.ToString('yyyy-MM') + ".jsonl"))).Count -eq 1) "P the ledger line is written as before"
Check ((LiveTeamFiles $c).Count -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $c.Team 'usage-logs'))) "P off by default: nothing is written to the team folder and no folder is made"

$null = UseSettings $true $monthStart
AppendToLedger 'p-on-1'
$null = WaitIdle
$files = LiveTeamFiles $c
Check ($files.Count -eq 1 -and (SameList (Ids $files[0].FullName) @('p-off-1', 'p-on-1'))) "P switched on: this month's lines so far and the new one reach the team folder"
Check ($files.Count -eq 1 -and ([IO.File]::ReadAllText($files[0].FullName) -notmatch 'SECRET')) "P without the error text or the project and client names"
Check ((TeamState 'Problem') -eq $null -and (TeamState 'LastOkUtc') -ne $null -and ($teamT.GetMethod('StatusLine', $Any).Invoke($null, @()) -like 'Up to date at*')) "P Settings can say when it was last up to date"

# No team folder set at all: nothing happens, no problem.
$c = Fresh; ResetTeam; UseFolders $c $null; $null = UseSettings $true $monthStart
AppendToLedger 'p-none-1'
$null = WaitIdle
Check ((TeamState 'Problem') -eq $null -and (LiveTeamFiles $c).Count -eq 0) "P ticked but no team folder set: nothing is written, no problem shown"

# A team folder that does not answer (an address nothing answers on).
$c = Fresh; ResetTeam; UseFolders $c '\\192.0.2.1\team\supervertaler'; $null = UseSettings $true $monthStart
$sw = [Diagnostics.Stopwatch]::StartNew()
AppendToLedger 'p-dead-1'
$first = $sw.ElapsedMilliseconds
AppendToLedger 'p-dead-2'; AppendToLedger 'p-dead-3'
$sw.Stop()
Check ($first -lt 500 -and $sw.ElapsedMilliseconds -lt 1000) "P a team folder that does not answer does not hold up the ledger write (first $first ms, three in $($sw.ElapsedMilliseconds) ms)"
Check ((Lines (Join-Path $c.Usage ("usage-" + [DateTime]::UtcNow.ToString('yyyy-MM') + ".jsonl"))).Count -eq 3) "P and all three lines are in the ledger"

# A failure makes the next try wait.
$c = Fresh; ResetTeam; UseFolders $c (Join-Path $Root 'no-such-team-folder'); $null = UseSettings $true $monthStart
# The dead share's thread from the case above may still be waiting; this case needs its own run.
if (-not (WaitIdle 60000)) { Check $false "P the copy to the dead share ended within a minute" }
ResetTeam
AppendToLedger 'p-fail-1'
$null = WaitIdle
$notBefore = $teamT.GetField('_notBeforeUtc', $Any).GetValue($null)
Check ((TeamState 'Problem') -ne $null -and $notBefore -gt [DateTime]::UtcNow.AddMinutes(3)) "P a failed copy is reported and the next try waits ($((TeamState 'Problem')))"
Check ($teamT.GetMethod('StatusLine', $Any).Invoke($null, @()) -like 'Not written since*kept in your own log*') "P Settings says the lines are kept in the person's own log"
New-Item -ItemType Directory -Force -Path (Join-Path $Root 'no-such-team-folder') | Out-Null
AppendToLedger 'p-fail-2'
$null = WaitIdle
Check (-not (Test-Path -LiteralPath (Join-Path $Root 'no-such-team-folder\usage-logs'))) "P within the wait the team folder is not tried again"
$teamT.GetField('_notBeforeUtc', $Any).SetValue($null, [DateTime]::MinValue)
AppendToLedger 'p-fail-3'
$null = WaitIdle
$files = @(Get-ChildItem -LiteralPath (Join-Path $Root 'no-such-team-folder\usage-logs') -File -ErrorAction SilentlyContinue)
Check ($files.Count -eq 1 -and (SameList (Ids $files[0].FullName) @('p-fail-1', 'p-fail-2', 'p-fail-3')) -and (TeamState 'Problem') -eq $null) "P after the wait all three lines arrive, once, and the problem is cleared"

# ── Q ── the ledger line of a real request record ──
$c = Fresh; ResetTeam; UseFolders $c $null
$s = UseSettings $false $null
$entry = [Activator]::CreateInstance($entryT)
$entry.Feature = 'Chat'; $entry.Provider = 'Prov'; $entry.Model = 'model-x'
$entry.EstimatedInputTokens = 10; $entry.EstimatedOutputTokens = 5
$loggerT.GetMethod('Record', $Any).Invoke($null, @($entry, $s))
$ledgerLines = @(Lines (Join-Path $c.Usage ("usage-" + [DateTime]::UtcNow.ToString('yyyy-MM') + ".jsonl")))
$obj = $ledgerLines[0] | ConvertFrom-Json
Check ($ledgerLines.Count -eq 1 -and $obj.user -eq [Environment]::UserName -and $obj.computer -eq [Environment]::MachineName -and $obj.memory_bank -eq 'acme-bank') "Q a request's ledger line names the user, the computer and the memory bank"
function Bank($v) { return $loggerT.GetMethod('ChosenBank', $Any).Invoke($null, @($v)) }
Check ((Bank 'default') -eq $null -and (Bank 'Default') -eq $null -and (Bank '') -eq $null -and (Bank $null) -eq $null -and (Bank ' acme ') -eq 'acme') "Q no bank chosen ('default', blank) is left out; a chosen bank is named"

Write-Host "RESULT $($script:checks) $($script:fails)"
