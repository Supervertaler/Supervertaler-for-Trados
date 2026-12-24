# One-click Antigravity setup (217): the button in Connect AI assistant used to
# install the skill only, so "Installed and up to date." stood over an Antigravity
# whose mcp_config.json was empty - no server, no tools. It now also registers the
# server in %UserProfile%\.gemini\config\mcp_config.json.
#
# Checked against the built plugin DLL, outside Studio, in a temp folder: the real
# .gemini folder is never read or written, nothing is downloaded, no window opens.
#
#   A  the plan for a config's text (no I/O): empty file, {}, other servers kept in
#      order with their values, our entry with an old path, already right, added by
#      hand under another name, keys that are not XML names, URLs not mangled
#   B  refusals: broken JSON, an array, mcpServers or our entry of the wrong type
#   C  on disk: missing folder, 0-byte file (what Antigravity 2.42 creates), backup
#      only when there was something to keep, second run changes nothing, no BOM
#   D  failure paths: broken JSON and a read-only file are left byte for byte as
#      they were, with no temporary file beside them
#   E  status: IsRegisteredIn, and every case of the dialogue's status line
#   F  size: a config with 2,000 other servers
#   H  the whole run through a seam (temp profile, a local file for the server):
#      new user, second click, offline, refresh failed, damaged config, a throw
#   G  the dialogue, built and never shown: the button and texts of the section
#
# Run:  powershell -NoProfile -File tools\antigravity_setup_test.ps1
$ErrorActionPreference = 'Stop'
$root   = Split-Path $PSScriptRoot -Parent
$dll    = Join-Path $root 'src\Supervertaler.Trados\bin\Studio19\Release\Supervertaler.Trados.dll'
$studio = 'C:\Program Files\Trados\Trados Studio\Studio19'
if (-not (Test-Path $dll)) { throw "Build first: $dll" }

$script:probed = @{}
[AppDomain]::CurrentDomain.add_AssemblyResolve([System.ResolveEventHandler] {
    param($s, $e)
    $n = ($e.Name -split ',')[0]
    if ($script:probed.ContainsKey($n)) { return $null }
    $script:probed[$n] = $true
    foreach ($d in @((Split-Path $dll), $studio)) {
        $c = Join-Path $d "$n.dll"
        if (Test-Path $c) { try { return [Reflection.Assembly]::LoadFrom($c) } catch { return $null } }
    }
    return $null
})
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Web.Extensions
$asm = [Reflection.Assembly]::LoadFrom($dll)
# Never the real data folder: the code under test writes to the diagnostic log.
$svData = Join-Path $env:TEMP 'sv-antigravity-log'
New-Item -ItemType Directory -Force -Path $svData | Out-Null
$asm.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', [Reflection.BindingFlags]'Public,NonPublic,Static').Invoke($null, @([string]$svData)) | Out-Null
$T = $asm.GetType('Supervertaler.Trados.Core.AntigravityMcpSetup')
$D = $asm.GetType('Supervertaler.Trados.Controls.McpConnectDialog')
if (-not $T) { throw 'AntigravityMcpSetup not found' }

$script:fails = 0; $script:passes = 0
function Assert($cond, $label) {
    if ($cond) { $script:passes++; Write-Host "PASS $label" } else { $script:fails++; Write-Host "FAIL $label" }
}
$NPS = [Reflection.BindingFlags]'NonPublic,Public,Static'
$NPI = [Reflection.BindingFlags]'NonPublic,Public,Instance'
function Call($type, [string]$name, [object[]]$argv) { return $type.GetMethod($name, $NPS).Invoke($null, $argv) }
function F($obj, [string]$name) { return $obj.GetType().GetField($name, $NPI).GetValue($obj) }
function Plan([string]$text, [string]$exe) { return Call $T 'PlanConfig' @($text, $exe) }
function Parse([string]$json) {
    return (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($json)
}

$exe = 'C:\Users\someone\Supervertaler\trados\mcp\SupervertalerMcpServer.exe'

# ── A: the plan ──────────────────────────────────────────────────────────
foreach ($empty in @('', "  `r`n", '{}')) {
    $p = Plan $empty $exe
    $j = Parse (F $p 'NewText')
    Assert ((F $p 'Action').ToString() -eq 'Write' -and $j['mcpServers']['supervertaler']['command'] -eq $exe -and
            $j['mcpServers']['supervertaler']['args'].Count -eq 0) "A  '$($empty.Trim())' -> our entry, command and empty args"
}

$others = @'
{
  "theme": "dark",
  "mcpServers": {
    "chrome-devtools": { "command": "npx", "args": ["-y", "chrome-devtools-mcp@latest"], "env": { "A": "1" } },
    "my remote server": { "url": "https://mcp.example.com/mcp", "disabled": true, "timeout": 12.5 },
    "back\\slash": { "command": "C:\\tools\\x.exe", "note": "a \"quoted\" word, a / and an é" }
  },
  "last": [1, 2, null]
}
'@
$p = Plan $others $exe
$text = F $p 'NewText'
$j = Parse $text
Assert ((F $p 'Action').ToString() -eq 'Write') 'A  other servers: a write is planned'
Assert ($j['mcpServers']['supervertaler']['command'] -eq $exe) 'A  other servers: ours is added'
Assert ((@($j['mcpServers'].Keys) -join '|') -eq 'chrome-devtools|my remote server|back\slash|supervertaler') 'A  other servers stay, in their order, ours last'
Assert ((@($j.Keys) -join '|') -eq 'theme|mcpServers|last') 'A  top-level keys stay in their order'
Assert ($j['mcpServers']['chrome-devtools']['args'][1] -eq 'chrome-devtools-mcp@latest' -and $j['mcpServers']['chrome-devtools']['env']['A'] -eq '1') 'A  args and env of another server unchanged'
Assert ($j['mcpServers']['my remote server']['url'] -eq 'https://mcp.example.com/mcp' -and $j['mcpServers']['my remote server']['disabled'] -eq $true -and $j['mcpServers']['my remote server']['timeout'] -eq 12.5) 'A  a key with a space, a boolean and a number unchanged'
Assert ($j['mcpServers']['back\slash']['command'] -eq 'C:\tools\x.exe' -and $j['mcpServers']['back\slash']['note'] -eq 'a "quoted" word, a / and an é') 'A  backslashes, quotes, slash and accent unchanged'
Assert ($j['last'].Count -eq 3 -and $null -eq $j['last'][2]) 'A  an array with null unchanged'
Assert ($text.Contains('"https://mcp.example.com/mcp"')) 'A  a URL is written with plain slashes'
Assert ($text.Contains('SupervertalerMcpServer.exe') -and $text.Contains('C:\\Users\\someone\\')) 'A  our path is written with doubled backslashes'
Assert ($text -match "`r`n  ""mcpServers""") 'A  the file is indented, one key per line'

# a second plan over the result: nothing to do
$p2 = Plan $text $exe
Assert ((F $p2 'Action').ToString() -eq 'NoChange') 'A  planning again over the result: no change'
$p2b = Plan $text $exe.ToUpperInvariant()
Assert ((F $p2b 'Action').ToString() -eq 'NoChange') 'A  the same path in another case: no change'

# our entry with an old path and keys the user added
$old = '{"mcpServers":{"supervertaler":{"command":"D:\\old\\SupervertalerMcpServer.exe","args":["--x"],"disabled":true,"env":{"K":"v"}},"z":{"command":"z"}}}'
$p = Plan $old $exe
$j = Parse (F $p 'NewText')
Assert ((F $p 'Action').ToString() -eq 'Write' -and $j['mcpServers']['supervertaler']['command'] -eq $exe) 'A  an old path is replaced'
Assert ($j['mcpServers']['supervertaler']['args'][0] -eq '--x' -and $j['mcpServers']['supervertaler']['disabled'] -eq $true -and $j['mcpServers']['supervertaler']['env']['K'] -eq 'v') 'A  args, disabled and env the user set on our entry stay'
Assert ((@($j['mcpServers'].Keys) -join '|') -eq 'supervertaler|z') 'A  our entry keeps its place'

$nocmd = '{"mcpServers":{"supervertaler":{"disabled":false}}}'
$j = Parse (F (Plan $nocmd $exe) 'NewText')
Assert ($j['mcpServers']['supervertaler']['command'] -eq $exe -and $j['mcpServers']['supervertaler']['disabled'] -eq $false) 'A  our entry without a command gets one'

# added by hand under another name: do not add a second copy of every tool
foreach ($cmd in @('C:\\Users\\x\\Supervertaler\\mcp\\SupervertalerMcpServer.exe', 'C:/tools/supervertalermcpserver.EXE', 'SupervertalerMcpServer.exe')) {
    $hand = '{"mcpServers":{"Supervertaler MCP Server":{"command":"' + $cmd + '"}}}'
    $p = Plan $hand $exe
    Assert ((F $p 'Action').ToString() -eq 'RegisteredUnderOtherName' -and (F $p 'OtherName') -eq 'Supervertaler MCP Server' -and $null -eq (F $p 'NewText')) "A  by hand under another name ($cmd): left alone, name reported"
}
$notours = '{"mcpServers":{"other":{"command":"C:\\x\\NotSupervertalerMcpServer.exe.bak"},"memoq":{"command":"C:\\x\\Other.exe","args":["SupervertalerMcpServer.exe"]}}}'
Assert ((F (Plan $notours $exe) 'Action').ToString() -eq 'Write') 'A  a different exe is not taken for ours'

# ── B: refusals ──────────────────────────────────────────────────────────
$bad = @(
    @('{"mcpServers": {', 'cut off'),

    @("// comment`n{}", 'a comment'),
    @('[1,2]', 'an array'),
    @('"text"', 'a string'),
    @('{"mcpServers": []}', 'mcpServers is an array'),
    @('{"mcpServers": null}', 'mcpServers is null'),
    @('{"mcpServers": {"supervertaler": "x"}}', 'our entry is a string')
)
foreach ($b in $bad) {
    $p = Plan $b[0] $exe
    Assert ((F $p 'Action').ToString() -eq 'Refuse' -and $null -eq (F $p 'NewText') -and (F $p 'Problem').Length -gt 10) "B  refused: $($b[1])"
}

# The framework reader the rewrite goes through misreads these instead of failing
# (it files "oops" inside "mine", and reads 1 2 as 12). The strict check refuses them.
$lenient = @(
    @('{"mcpServers": {"mine": {"command": "x"} "oops": 1}}', 'a missing comma'),
    @('{"mcpServers": {"mine": {"command": "x"},}', 'trailing comma and last brace missing'),
    @('{"a":1 2}', 'two numbers'),
    @('{"a":1}}', 'a brace too many')
)
foreach ($b in $lenient) {
    $p = Plan $b[0] $exe
    Assert ((F $p 'Action').ToString() -eq 'Refuse' -and $null -eq (F $p 'NewText')) "B  refused although the framework reader accepts it: $($b[1])"
}

# ── C, D: on disk ────────────────────────────────────────────────────────
$sandbox = Join-Path $env:TEMP ("sv-agy-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $sandbox | Out-Null
try {
    # a real file to point at, so IsRegisteredIn's "exe exists" holds
    [string]$fakeExe = Join-Path $sandbox 'SupervertalerMcpServer.exe'
    [IO.File]::WriteAllText($fakeExe, 'x')

    function NewHome { $g = Join-Path $sandbox ([Guid]::NewGuid().ToString('N').Substring(0, 6) + '\.gemini'); return $g }
    function Cfg($g) { return Join-Path $g 'config\mcp_config.json' }
    function Strays($g) { return @(Get-ChildItem (Split-Path (Cfg $g)) -Force | Where-Object { $_.Name -ne 'mcp_config.json' }) }

    # C1: nothing there at all
    [string]$g = NewHome
    Assert ((Call $T 'IsRegisteredIn' @($g)) -eq $false) 'C  no .gemini folder: not registered'
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and (Test-Path (Cfg $g)) -and $null -eq (F $r 'BackupPath')) 'C  no folder: file created, no backup'
    $bytes = [IO.File]::ReadAllBytes((Cfg $g))
    Assert (-not ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB)) 'C  written without a BOM'
    Assert ((Parse ([IO.File]::ReadAllText((Cfg $g))))['mcpServers']['supervertaler']['command'] -eq $fakeExe) 'C  the file reads back as JSON with our path'
    Assert ((Call $T 'IsRegisteredIn' @($g)) -eq $true) 'C  now registered'
    Assert ((Strays $g).Count -eq 0) 'C  no temporary or backup file left beside it'

    # C2: second run
    $before = [IO.File]::ReadAllBytes((Cfg $g)); $stamp = (Get-Item (Cfg $g)).LastWriteTimeUtc
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and (F $r 'Action').ToString() -eq 'NoChange' -and $null -eq (F $r 'BackupPath') -and
            (Get-Item (Cfg $g)).LastWriteTimeUtc -eq $stamp -and (Strays $g).Count -eq 0) 'C  second run: nothing written, no backup'

    # C3: the 0-byte file a fresh Antigravity 2.42 leaves
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllBytes((Cfg $g), [byte[]]@())
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and $null -eq (F $r 'BackupPath') -and (Call $T 'IsRegisteredIn' @($g))) 'C  0-byte file: filled in, no backup of nothing'

    # C4: other servers, with a BOM -> backup holds the old bytes
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllText((Cfg $g), $others, (New-Object Text.UTF8Encoding($true)))
    $orig = [IO.File]::ReadAllBytes((Cfg $g))
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    $bk = F $r 'BackupPath'
    Assert ((F $r 'Success') -and $bk -and (Test-Path $bk)) 'C  other servers: a backup is made'
    Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($bk)) -eq [Convert]::ToBase64String($orig)) 'C  the backup is the old file, byte for byte'
    $j = Parse ([IO.File]::ReadAllText((Cfg $g)))
    Assert ($j['mcpServers'].Count -eq 4 -and $j['mcpServers']['my remote server']['url'] -eq 'https://mcp.example.com/mcp') 'C  the others are still there on disk'

    # C5: by hand under another name
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    $hand = '{"mcpServers":{"Supervertaler MCP Server":{"command":"C:/x/SupervertalerMcpServer.exe"}}}'
    [IO.File]::WriteAllText((Cfg $g), $hand)
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and (F $r 'OtherName') -eq 'Supervertaler MCP Server' -and [IO.File]::ReadAllText((Cfg $g)) -eq $hand -and (Strays $g).Count -eq 0) 'C  by hand under another name: file untouched'
    Assert ((Call $T 'IsRegisteredIn' @($g)) -eq $true) 'C  ... and it counts as registered'

    # C6: our entry pointing at a file that is gone -> not registered, repaired by a run
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllText((Cfg $g), '{"mcpServers":{"supervertaler":{"command":"C:\\gone\\SupervertalerMcpServer.exe"}}}')
    Assert ((Call $T 'IsRegisteredIn' @($g)) -eq $false) 'C  our entry with a path that no longer exists: not registered'
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and (Call $T 'IsRegisteredIn' @($g))) 'C  ... a run repairs it'

    # D1: broken JSON is never replaced
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    $broken = '{"mcpServers": {"mine": {"command": "x"} "oops": 1}}'
    [IO.File]::WriteAllText((Cfg $g), $broken)
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert (-not (F $r 'Success') -and (F $r 'Problem') -match 'not valid JSON' -and [IO.File]::ReadAllText((Cfg $g)) -eq $broken -and
            $null -eq (F $r 'BackupPath') -and (Strays $g).Count -eq 0) 'D  broken JSON: refused, file as it was, nothing beside it'
    Assert ((Call $T 'IsRegisteredIn' @($g)) -eq $false) 'D  broken JSON: not registered'

    # D2: a file that cannot be written
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllText((Cfg $g), '{"mcpServers":{"a":{"command":"a"}}}')
    $orig = [IO.File]::ReadAllText((Cfg $g))
    $lock = [IO.File]::Open((Cfg $g), 'Open', 'Read', 'Read')   # another program holds it, no delete sharing
    try { $r = Call $T 'RegisterIn' @($g, $fakeExe) } finally { $lock.Dispose() }
    Assert (-not (F $r 'Success') -and (F $r 'Problem')) 'D  a locked file: reported as not done'
    Assert ([IO.File]::ReadAllText((Cfg $g)) -eq $orig) 'D  a locked file: content as it was'
    $left = @(Strays $g | Where-Object { $_.Name -notlike 'mcp_config.json.backup-*' })
    Assert ($left.Count -eq 0) "D  a locked file: no temporary file left (found: $($left.Name -join ', '))"
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    Assert ((F $r 'Success') -and (Call $T 'IsRegisteredIn' @($g))) 'D  ... and the next run, with the file free, works'

    # H: the whole run, through the seam: a temp .gemini, and a server step that
    # copies a local file into place (or fails) instead of downloading.
    $SO = $asm.GetType('Supervertaler.Trados.Core.ChatGptMcpSetup+ServerOutcome')
    $FT = [Func`2].MakeGenericType([Action[string]], [System.Threading.Tasks.Task`1].MakeGenericType($SO))
    $FromResult = [System.Threading.Tasks.Task].GetMethod('FromResult').MakeGenericMethod($SO)
    function Run([string]$g, [string]$exePath, $step) {
        $said = New-Object System.Collections.Generic.List[string]
        $progress = [Action[string]] { param($m) $said.Add($m) }.GetNewClosure()
        $task = Call $T 'RunInAsync' @($g, $exePath, $step, $progress)
        if (-not $task.Wait(30000)) { throw 'RunInAsync did not finish' }
        return @{ R = $task.Result; Said = $said }
    }
    function StepOf([scriptblock]$sb) { return $sb -as $FT }

    # H1: a new user: nothing there, server arrives, everything is set up
    [string]$g = NewHome
    [string]$target = Join-Path (Split-Path (Split-Path $g)) 'data\trados\mcp\SupervertalerMcpServer.exe'
    New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
    $ok = StepOf { param($say) $say.Invoke('Downloading the MCP server…'); [IO.File]::Copy($fakeExe, $target, $true); $o = [Activator]::CreateInstance($SO, $true); $SO.GetField('Downloaded', $NPI).SetValue($o, $true); $FromResult.Invoke($null, @($o)) }
    $run = Run $g $target $ok
    $res = $run.R
    Assert ($res.Success -and $res.Message -like 'Antigravity is set up.*') 'H  new user: success'
    Assert ((Test-Path (Join-Path $g 'config\skills\supervertaler-trados\SKILL.md')) -and (Call $T 'IsRegisteredIn' @($g))) 'H  new user: skill on disk and server registered'
    Assert ((Parse ([IO.File]::ReadAllText((Cfg $g))))['mcpServers']['supervertaler']['command'] -eq $target) 'H  new user: the registered path is the server in the data folder'
    Assert ($res.Message -like '*Plugins (left sidebar)*Installed*' -and $res.Message -notlike '*Customizations*' -and $res.Message -like '*What Trados project is open?*') 'H  the message points to Plugins > Installed and says what to ask'
    Assert ($res.Message.Contains($g) -and -not $res.Message.Contains((Join-Path $env:USERPROFILE '.gemini'))) 'H  the run stayed in the temp folder'
    Assert ($null -eq $res.ConfigBackupPath -and $null -eq $res.SkillBackupPath) 'H  new user: nothing to back up'
    Assert ($run.Said.Count -ge 3) "H  progress was reported ($($run.Said -join ' / '))"

    # H2: again: still success, nothing rewritten
    $stamp = (Get-Item (Cfg $g)).LastWriteTimeUtc
    $res = (Run $g $target $ok).R
    Assert ($res.Success -and (Get-Item (Cfg $g)).LastWriteTimeUtc -eq $stamp -and $null -eq $res.ConfigBackupPath) 'H  second click: success, config not rewritten'

    # H3: no connection and no server yet: skill installed, server part reported, not success
    [string]$g = NewHome
    [string]$missing = Join-Path (Split-Path (Split-Path $g)) 'data\none\SupervertalerMcpServer.exe'
    $offline = StepOf { param($say) $o = [Activator]::CreateInstance($SO, $true); $SO.GetField('Error', $NPI).SetValue($o, 'Could not find the MCP server download on the latest release.'); $FromResult.Invoke($null, @($o)) }
    $res = (Run $g $missing $offline).R
    Assert (-not $res.Success -and $res.Message -like 'Antigravity is not set up completely.*' -and $res.Message -like '*Could not find the MCP server download*' -and $res.Message -like '*not registered with Antigravity*') 'H  offline, no server: not success, says what is missing'
    Assert ((Test-Path (Join-Path $g 'config\skills\supervertaler-trados\SKILL.md')) -and -not (Test-Path (Cfg $g))) 'H  offline, no server: skill installed all the same, no config written'
    Assert ($res.Message -notlike '*What Trados project is open?*') 'H  ... and it does not tell the user to go and ask'

    # H4: an older server that could not be refreshed still gets registered
    [string]$g = NewHome
    $res = (Run $g $fakeExe $offline).R
    Assert (-not $res.Success -and (Call $T 'IsRegisteredIn' @($g)) -and $res.Message -like '*Registered with Antigravity*') 'H  refresh failed but a server exists: registered, failure still reported'

    # H5: a damaged config: skill and server fine, config untouched, not success
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllText((Cfg $g), '{"mcpServers": {')
    $res = (Run $g $target $ok).R
    Assert (-not $res.Success -and [IO.File]::ReadAllText((Cfg $g)) -eq '{"mcpServers": {' -and $res.Message -like '*not valid JSON*' -and $res.Message -like '*left as it is*') 'H  damaged config: reported, file untouched'

    # H6: the server step throws
    [string]$g = NewHome
    $boom = StepOf { param($say) throw 'boom' }
    $res = (Run $g $target $boom).R
    Assert (-not $res.Success -and $res.Message -like '*boom*') 'H  a step that throws: reported, nothing thrown at the dialogue'

    # F: size
    $sb = New-Object Text.StringBuilder
    [void]$sb.Append('{"mcpServers":{')
    for ($i = 0; $i -lt 2000; $i++) { [void]$sb.Append('"server-' + $i + '":{"command":"C:\\\\tools\\\\s' + $i + '.exe","args":["--port","' + $i + '"]},') }
    [void]$sb.Append('"tail":{"url":"https://example.com/mcp"}}}')
    [string]$g = NewHome; New-Item -ItemType Directory -Path (Split-Path (Cfg $g)) -Force | Out-Null
    [IO.File]::WriteAllText((Cfg $g), $sb.ToString())
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Call $T 'RegisterIn' @($g, $fakeExe)
    $ms = $sw.ElapsedMilliseconds
    $ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer; $ser.MaxJsonLength = [int]::MaxValue
    $j = $ser.DeserializeObject([IO.File]::ReadAllText((Cfg $g)))
    Assert ((F $r 'Success') -and $j['mcpServers'].Count -eq 2002 -and $j['mcpServers']['server-1999']['args'][1] -eq '1999' -and $ms -lt 3000) "F  2,000 other servers: all kept, $ms ms"
}
finally {
    Remove-Item -Recurse -Force $sandbox -ErrorAction SilentlyContinue
}

# ── E: the dialogue's status line ────────────────────────────────────────
function Status([bool]$server, [bool]$skill, [bool]$outdated, [bool]$app) { return Call $D 'AntigravityStatusText' @($server, $skill, $outdated, $app) }
Assert ((Status $true $true $false $true) -like 'Already set up*') 'E  both parts: already set up'
Assert ((Status $false $false $false $true) -eq 'Not set up yet.') 'E  neither part: not set up yet'
Assert ((Status $false $false $false $false) -like '*does not appear to be on this PC*') 'E  neither part, no Antigravity found: says so'
$s = Status $false $true $false $true
Assert ($s -like 'Not set up completely*' -and $s -like '*server is not registered*' -and $s -notlike '*up to date*') 'E  skill only (the case found on a fresh Antigravity): not called complete'
Assert ((Status $true $false $false $true) -like '*skill is not installed*') 'E  server only: names the missing skill'
Assert ((Status $true $true $true $true) -like '*skill differs*') 'E  skill edited or older: says it will be backed up'
$all = @((Status $true $true $false $true), (Status $false $false $false $true), (Status $false $false $false $false), (Status $false $true $false $true), (Status $true $false $false $true), (Status $true $true $true $true)) -join ' '
Assert ($all.IndexOf([char]0x2014) -lt 0) 'E  no em dash in any status text'

# ── G: the dialogue itself, built and never shown ────────────────────────
# Reads this computer's real status (read-only); nothing is clicked.
$dlg = [Activator]::CreateInstance($D)
try {
    $all = New-Object System.Collections.ArrayList
    function Walk($c) { [void]$all.Add($c); foreach ($k in $c.Controls) { Walk $k } }
    Walk $dlg
    $buttons = @($all | Where-Object { $_ -is [System.Windows.Forms.Button] } | ForEach-Object { $_.Text })
    $labels  = @($all | Where-Object { $_ -is [System.Windows.Forms.Label] } | ForEach-Object { $_.Text })
    Assert (@($buttons | Where-Object { $_ -eq 'Set up Antigravity' -or $_ -eq 'Re-run setup' }).Count -ge 1) "G  the Antigravity button is a setup button (buttons: $($buttons -join ' | '))"
    Assert (@($buttons | Where-Object { $_ -like '*Antigravity skill*' }).Count -eq 0) 'G  no skill-only button is left'
    Assert (@($labels | Where-Object { $_ -like '*registers it in Antigravity*' }).Count -eq 1) 'G  the section says it registers the server'
    Assert (@($labels | Where-Object { $_ -eq 'Installed and up to date.' }).Count -eq 0) 'G  the old skill-only status text is gone'
    Assert ((($labels + $buttons) -join ' ').IndexOf([char]0x2014) -lt 0) 'G  no em dash anywhere in the dialogue'
}
finally { $dlg.Dispose() }

Write-Host ""
Write-Host "$script:passes passed, $script:fails failed"
if ($script:fails -gt 0) { exit 1 }
