# Quick-add on Ctrl+Shift+Down / Ctrl+Shift+Up (217), and the one-time notice that frees the keys.
#
# Studio 2022, 2024 and 2026 hold both keys by default (Select Next/Previous Row Content) and Studio's
# own action wins, so Core\QuickAddKeys reads the four bindings at start-up and offers, once, to clear
# Studio's two (or, for someone still on Alt+Down/Up, to move quick-add as well). This test runs the BUILT
# plugin outside Studio, on a temporary data folder, with every window off-screen, and checks:
#
#  A  the defaults: the [Shortcut] attributes and the manifest ints of both quick-add actions;
#  B  Classify: every kind of user (new install, upgraded with the defaults, Michael's own setup,
#     still on Alt, mixed, own keys, a Studio action with a second key, unreadable bindings);
#  C  the reflection, against stand-ins with the 2024/2026 shape (IActionService.GetShortcuts /
#     UpdateShortcuts) and the 2022 shape (IActionInfo.Shortcuts): read, free the keys, switch,
#     a Studio action's other keys kept, and the failure paths (Studio refuses the change; a failure at
#     each of the four changes, which must all be put back; the undo failing too; a change Studio drops
#     silently; an action id Studio does not have; members missing);
#  D  the real Studio types (Sdl.Desktop.Platform.dll of the Studio this build is for) have what the
#     reflection looks for, and which API it would use;
#  S  the offer is recorded per Studio version, computer and Windows user (the settings folder is shared by
#     every Studio and may be synced), under a hash rather than the computer's name;
#  E  outside Studio there is no action service: the notice is neither shown nor recorded;
#  F  voice: "add term" / "add project term" run the actions directly; the built-in commands as saved
#     before 217 are moved over once, and the user's own commands on Alt+Down / Alt+Up are left alone;
#  G  both notices at 100%, 125% and 250% (simulated) and at the main screen's real scaling: buttons
#     and text whole. Pictures go into -Pictures (default .dev\quick-add-keys, gitignored).
#
# What it cannot check: Studio itself (that its Options page and editor follow the change at once, and
# that it saves it on exit). See the hand-over.
#
# Scale: four bindings; the action list Studio keeps (a few hundred) is walked once per binding.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\quick_add_keys_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-quick-add-keys-test"),
    [string]$Pictures,
    [string]$Case,
    [switch]$DpiAware,
    [int]$Simulate
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)
if (-not $Pictures) { $Pictures = Join-Path $repo '.dev\quick-add-keys' }

if (-not $Case) {
    if (-not $Dll) {
        $built = @('Release', 'Debug') | ForEach-Object { Join-Path $repo "src\Supervertaler.Trados\bin\Studio19\$_\Supervertaler.Trados.dll" } | Where-Object { Test-Path -LiteralPath $_ }
        $Dll = $built | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
        if (-not $Dll) { throw "Build first: no Supervertaler.Trados.dll under $repo\src\Supervertaler.Trados\bin\Studio19" }
    }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $Dll = [IO.Path]::GetFullPath($Dll)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*' -and $Dll -notlike '*build19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Root, $Pictures | Out-Null
    $runs = @(
        @('-Case', 'defaults'), @('-Case', 'classify'), @('-Case', 'reflection'), @('-Case', 'realtypes'),
        @('-Case', 'scope'), @('-Case', 'outside'), @('-Case', 'voice'),
        @('-Case', 'dialog', '-Simulate', '100'), @('-Case', 'dialog', '-Simulate', '125'), @('-Case', 'dialog', '-Simulate', '250'), @('-Case', 'dialog', '-DpiAware')
    )
    $total = 0; $failed = 0; $bad = $false
    foreach ($extra in $runs) {
        $a2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Dll', $Dll, '-Root', $Root, '-Pictures', $Pictures) + $extra
        $out = & $ps @a2 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL no result from '$($extra -join ' ')' (killed? see Protection history)"; $bad = $true; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }
    Write-Host ""
    Write-Host "$total checks, $failed failed"
    if ($failed -gt 0 -or $bad) { exit 1 }
    exit 0
}

# ------------------------------------------------------------------ one case, in a process of its own
if ($DpiAware) {
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) })
$is19 = $Dll -like '*Studio19*' -or $Dll -like '*build19*'
$is17 = $Dll -like '*Studio17*' -or $Dll -like '*build17*'
$studio = if ($is19) { 'C:\Program Files\Trados\Trados Studio\Studio19' } elseif ($is17) { 'C:\Program Files (x86)\Trados\Trados Studio\Studio17' } else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }
$pluginDir = Split-Path -Parent $Dll
$script:probed = @{}
[AppDomain]::CurrentDomain.add_AssemblyResolve([System.ResolveEventHandler] {
    param($s, $e)
    $name = ($e.Name -split ',')[0]
    if ($script:probed.ContainsKey($name)) { return $null }
    $script:probed[$name] = $true
    foreach ($dir in @($pluginDir, $studio)) {
        $c = Join-Path $dir "$name.dll"
        if (Test-Path $c) { try { return [Reflection.Assembly]::LoadFrom($c) } catch { return $null } }
    }
    return $null
})
$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$Any = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}
function T($name) { $plugin.GetType($name, $true) }
function Pump { [Windows.Forms.Application]::DoEvents() }

$QT = T 'Supervertaler.Trados.Core.QuickAddKeys'
$BindT = $QT.GetNestedType('Bindings', $Any)
$SitT = $QT.GetNestedType('Situation', $Any)
$ActT = $QT.GetNestedType('StudioActions', $Any)
function C([string]$n) { $QT.GetField($n, $Any).GetValue($null) }
function Sit([string]$n) { [Enum]::Parse($SitT, $n) }
function K([string]$s) {
    if (-not $s) { return [Windows.Forms.Keys]::None }
    $k = [Windows.Forms.Keys]::None
    foreach ($p in $s -split '\+') {
        switch ($p) { 'Ctrl' { $k = $k -bor [Windows.Forms.Keys]::Control } 'Shift' { $k = $k -bor [Windows.Forms.Keys]::Shift } 'Alt' { $k = $k -bor [Windows.Forms.Keys]::Alt } default { $k = $k -bor [Windows.Forms.Keys]$p } }
    }
    return $k
}
# A key list: "Ctrl+Shift+Down|Alt+Up"; "" is none; $null stays null (unreadable).
function KL($s) {
    if ($null -eq $s) { return $null }
    $list = New-Object 'System.Collections.Generic.List[System.Windows.Forms.Keys]'
    foreach ($p in ($s -split '\|')) { if ($p) { $list.Add((K $p)) } }
    return , $list.ToArray()
}
function Bindings($w, $p, $n, $v) {
    $b = [Activator]::CreateInstance($BindT)
    $BindT.GetField('Write').SetValue($b, (KL $w)); $BindT.GetField('Project').SetValue($b, (KL $p))
    $BindT.GetField('StudioNext').SetValue($b, (KL $n)); $BindT.GetField('StudioPrevious').SetValue($b, (KL $v))
    return $b
}
function Classify($b) { [string]$QT.GetMethod('Classify', $Any).Invoke($null, @($b)) }
function Describe($keys) { [string]$QT.GetMethod('Describe', $Any).Invoke($null, @(, $keys)) }

function Use-DataRoot([string]$name) {
    $data = Join-Path $Root $name
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    (T 'Supervertaler.Core.SupervertalerPaths').GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    return $data
}

try {
    # Every part, before anything runs: Apply writes to the log, which is in the data folder.
    [void](Use-DataRoot "case-$Case")
    switch ($Case) {

    'defaults' {
        Write-Host "--- A: the defaults"
        foreach ($pair in @(@('Supervertaler.Trados.QuickAddTermAction', 'Ctrl+Shift+Down', 196648, 'TermLens_QuickAddTerm'),
                            @('Supervertaler.Trados.QuickAddProjectTermAction', 'Ctrl+Shift+Up', 196646, 'TermLens_QuickAddProjectTerm'))) {
            $t = T $pair[0]
            $sc = [Reflection.CustomAttributeData]::GetCustomAttributes($t) | Where-Object { $_.AttributeType.Name -eq 'ShortcutAttribute' }
            $v = [int]$sc.ConstructorArguments[0].Value
            Check ($v -eq $pair[2] -and $v -eq [int](K $pair[1])) "A1 $($t.Name): [Shortcut] is $($pair[1]) ($v)"
            $act = [Reflection.CustomAttributeData]::GetCustomAttributes($t) | Where-Object { $_.AttributeType.Name -eq 'ActionAttribute' }
            Check ([string]$act.ConstructorArguments[0].Value -eq $pair[3]) "A2 $($t.Name): action id still $($pair[3]) (users' own keys are stored under it)"
        }
        $manifest = [IO.File]::ReadAllText((Join-Path $repo 'src\Supervertaler.Trados\Supervertaler.Trados.plugin.xml'), [Text.Encoding]::Unicode)
        foreach ($pair in @(@('QuickAddTermAction', 196648, 262184), @('QuickAddProjectTermAction', 196646, 262182))) {
            $i = $manifest.IndexOf('<extension type="Supervertaler.Trados.' + $pair[0] + ',')
            $j = $manifest.IndexOf('</extension>', $i)
            $block = $manifest.Substring($i, $j - $i)
            Check ($block.Contains('>' + $pair[1] + '</arg>') -and -not $block.Contains('>' + $pair[2] + '</arg>')) "A3 manifest: $($pair[0]) registers $($pair[1]), not the old $($pair[2])"
        }
        Check ([int](C 'NewWriteKeys') -eq 196648 -and [int](C 'NewProjectKeys') -eq 196646 -and [int](C 'OldWriteKeys') -eq 262184 -and [int](C 'OldProjectKeys') -eq 262182) "A4 QuickAddKeys agrees with the manifest"
    }

    'classify' {
        Write-Host "--- B: who sees what"
        $N = 'Ctrl+Shift+Down'; $P = 'Ctrl+Shift+Up'
        $rows = @(
            @('B1 new install: both on the new keys, Studio still holds both', $N, $P, $N, $P, 'Blocked'),
            @('B2 upgraded, never changed the keys: same as a new install', $N, $P, $N, $P, 'Blocked'),
            @("B3 Michael's setup: new keys, Studio's two cleared", $N, $P, '', '', 'Nothing'),
            @('B4 still on Alt+Down / Alt+Up (set by hand)', 'Alt+Down', 'Alt+Up', $N, $P, 'OldKeys'),
            @('B5 still on Alt, Studio already cleared', 'Alt+Down', 'Alt+Up', '', '', 'OldKeys'),
            @('B6 one on Alt, the other blocked: blocked wins', 'Alt+Down', $P, $N, $P, 'Blocked'),
            @('B7 own keys for both (F9, F10)', 'F9', 'F10', $N, $P, 'Nothing'),
            @('B8 quick-add cleared entirely', '', '', $N, $P, 'Nothing'),
            @('B9 Studio action with the new key AND another', $N, $P, "$N|F11", $P, 'Blocked'),
            @('B10 Studio action moved to another key', $N, $P, 'F11', 'F12', 'Nothing'),
            @('B11 a binding that cannot be read', $N, $null, $N, $P, 'Unknown'),
            @('B12 a Studio action that does not exist', $N, $P, $null, $P, 'Unknown')
        )
        foreach ($r in $rows) {
            $got = Classify (Bindings $r[1] $r[2] $r[3] $r[4])
            Check ($got -eq $r[5]) "$($r[0]) -> $got"
        }
        Check ((Classify $null) -eq 'Unknown') "B13 no bindings at all -> Unknown"
        Check ((Describe (KL 'Ctrl+Shift+Down')) -eq 'Ctrl+Shift+Down' -and (Describe (KL 'Alt+Up|Ctrl+Shift+Up')) -eq 'Alt+Up or Ctrl+Shift+Up' -and (Describe (KL '')) -eq 'no shortcut') "B14 keys described as Studio writes them"
    }

    'reflection' {
        Write-Host "--- C: reading and changing the bindings, both API shapes"
        Add-Type -ReferencedAssemblies System.Windows.Forms, System.Core -TypeDefinition @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
namespace QakFake
{
    public interface IInfo { string Id { get; } }
    public interface IService { IEnumerable Actions { get; } Keys[] GetShortcuts(string id); void UpdateShortcuts(IInfo info, Keys[] keys); }
    public interface IInfo22 { string Id { get; } Keys[] Shortcuts { get; set; } }
    public interface IService22 { IEnumerable Actions { get; } }
    public interface INoWay { IEnumerable Actions { get; } }
    // Every change through either API counts as one call: FailAt makes call n throw (FailFrom: n and every later
    // one, so the undo fails too), IgnoreId makes changes to that action vanish without a word.
    public static class Fault
    {
        public static bool Refuse; public static int FailAt; public static bool FailFrom; public static int Calls; public static string IgnoreId;
        public static void Reset() { Refuse = false; FailAt = 0; FailFrom = false; Calls = 0; IgnoreId = null; }
        public static bool Hit(string id)
        {
            if (Refuse) throw new InvalidOperationException("refused");
            Calls++;
            if (FailAt > 0 && (Calls == FailAt || (FailFrom && Calls > FailAt))) throw new InvalidOperationException("refused at call " + Calls);
            return id != IgnoreId;
        }
    }
    public class Info : IInfo, IInfo22
    {
        Keys[] _keys = new Keys[0];
        public string Id { get; set; }
        public void SetRaw(Keys[] k) { _keys = k; }
        public Keys[] Shortcuts { get { return _keys; } set { if (Fault.Hit(Id)) _keys = value; } }
    }
    public class Service : IService, IService22, INoWay
    {
        public List<Info> List = new List<Info>();
        public int Updates;
        public IEnumerable Actions { get { return List; } }
        public Keys[] GetShortcuts(string id) { return List.First(i => i.Id == id).Shortcuts; }
        public void UpdateShortcuts(IInfo info, Keys[] keys) { bool take = Fault.Hit(info.Id); Updates++; if (take) ((Info)info).SetRaw(keys); }
        public Info Add(string id, params Keys[] keys) { var i = new Info { Id = id }; i.SetRaw(keys); List.Add(i); return i; }
    }
}
'@
        function Get-Actions($svc, [Type]$st, [Type]$it) {
            $m = $ActT.GetMethod('From', $Any)
            # The stand-in itself, not PowerShell's wrapper round it (Studio hands over the real object).
            $raw = if ($svc -ne $null) { $svc.PSObject.BaseObject } else { $null }
            $a = [object[]]@($raw, $st, $it, $null)
            $r = $m.Invoke($null, $a)
            return @{ Actions = $r; Why = $a[3] }
        }
        function Apply($sa, [string]$sit) { [bool]$QT.GetMethod('Apply', $Any).Invoke($null, @($sa, (Sit $sit))) }
        function Read($sa) { $ActT.GetMethod('Read').Invoke($sa, @()) }
        function Outcome([bool]$ok, $b, $n) { [string]$QT.GetMethod('Outcome', $Any).Invoke($null, @($ok, $b, $n)) }
        function KeysOf($svc, [string]$id) { ($svc.List | Where-Object { $_.Id -eq $id }).Shortcuts }
        # A null piped on runs the block once, so drop nulls (an empty key list reads back as null).
        function Same($a, $s) { $b = KL $s; ((@($a) | Where-Object { $_ -ne $null } | ForEach-Object { [int]$_ }) -join ',') -eq ((@($b) | Where-Object { $_ -ne $null } | ForEach-Object { [int]$_ }) -join ',') }
        function Api($sa) { if ($sa -eq $null) { return $null }; [string]$ActT.GetProperty('Api', $Any).GetValue($sa) }
        $IdW = [string](C 'WriteActionId'); $IdP = [string](C 'ProjectActionId'); $IdN = [string](C 'StudioNextRowContentId'); $IdV = [string](C 'StudioPreviousRowContentId')

        foreach ($shape in @(@('2024/2026', [QakFake.IService], [QakFake.IInfo], 'service'), @('2022', [QakFake.IService22], [QakFake.IInfo22], 'info'))) {
            $name = $shape[0]
            function New-Service([string]$w, [string]$p, [string]$n, [string]$v) {
                $s = New-Object QakFake.Service
                [void]$s.Add('SomeOtherAction', (K 'Ctrl+S'))
                [void]$s.Add($IdW, (KL $w)); [void]$s.Add($IdP, (KL $p)); [void]$s.Add($IdN, (KL $n)); [void]$s.Add($IdV, (KL $v))
                return $s
            }
            # Free the keys (Blocked).
            $svc = New-Service 'Ctrl+Shift+Down' 'Ctrl+Shift+Up' 'Ctrl+Shift+Down|F11' 'Ctrl+Shift+Up'
            $f = Get-Actions $svc $shape[1] $shape[2]
            Check ($f.Actions -ne $null -and (Api $f.Actions) -eq $shape[3]) "C1 ${name}: found, through the $($shape[3]) ($($f.Why))"
            Check ((Classify (Read $f.Actions)) -eq 'Blocked') "C2 ${name}: reads the four bindings (Blocked)"
            Check (Apply $f.Actions 'Blocked') "C3 ${name}: Free the keys reports success"
            Check ((Same (KeysOf $svc $IdN) 'F11') -and (Same (KeysOf $svc $IdV) '')) "C4 ${name}: Studio's two lose the new keys; a second key (F11) is kept"
            Check ((Same (KeysOf $svc $IdW) 'Ctrl+Shift+Down') -and (Same (KeysOf $svc $IdP) 'Ctrl+Shift+Up') -and (Same (KeysOf $svc 'SomeOtherAction') 'Ctrl+S')) "C5 ${name}: quick-add and every other action untouched"
            if ($shape[3] -eq 'service') { Check ($svc.Updates -eq 2) "C6 ${name}: two changes made, through UpdateShortcuts ($($svc.Updates))" }

            # Switch (OldKeys), with Studio's two still on the keys.
            $svc = New-Service 'Alt+Down' 'Alt+Up' 'Ctrl+Shift+Down' 'Ctrl+Shift+Up'
            $f = Get-Actions $svc $shape[1] $shape[2]
            Check ((Classify (Read $f.Actions)) -eq 'OldKeys') "C7 ${name}: someone on Alt reads as OldKeys"
            Check (Apply $f.Actions 'OldKeys') "C8 ${name}: Switch reports success"
            Check ((Same (KeysOf $svc $IdW) 'Ctrl+Shift+Down') -and (Same (KeysOf $svc $IdP) 'Ctrl+Shift+Up') -and (Same (KeysOf $svc $IdN) '') -and (Same (KeysOf $svc $IdV) '')) "C9 ${name}: quick-add on the new keys, Studio's two cleared"

            # Switch when Studio's two are already free: only quick-add changes.
            $svc = New-Service 'Alt+Down' 'Alt+Up' '' ''
            $f = Get-Actions $svc $shape[1] $shape[2]
            Check ((Apply $f.Actions 'OldKeys') -and (Same (KeysOf $svc $IdW) 'Ctrl+Shift+Down') -and (Same (KeysOf $svc $IdN) '')) "C10 ${name}: Switch with Studio's two already cleared"

            # Studio refuses the change.
            $svc = New-Service 'Ctrl+Shift+Down' 'Ctrl+Shift+Up' 'Ctrl+Shift+Down' 'Ctrl+Shift+Up'
            $f = Get-Actions $svc $shape[1] $shape[2]
            [QakFake.Fault]::Reset(); [QakFake.Fault]::Refuse = $true
            $ok = Apply $f.Actions 'Blocked'
            [QakFake.Fault]::Reset()
            Check (-not $ok -and (Same (KeysOf $svc $IdN) 'Ctrl+Shift+Down')) "C11 ${name}: Studio refuses: reported as not done, nothing claimed"

            # A failure at each change in turn: everything changed so far is put back, and the message says nothing changed.
            # Order: Studio's next, Studio's previous, then (Switch only) quick-add write, quick-add project.
            foreach ($fc in @(@('Blocked', 'Ctrl+Shift+Down', 'Ctrl+Shift+Up', 2), @('OldKeys', 'Alt+Down', 'Alt+Up', 4))) {
                for ($n = 1; $n -le $fc[3]; $n++) {
                    $svc = New-Service $fc[1] $fc[2] 'Ctrl+Shift+Down|F11' 'Ctrl+Shift+Up'
                    $f = Get-Actions $svc $shape[1] $shape[2]
                    $before = Read $f.Actions
                    [QakFake.Fault]::Reset(); [QakFake.Fault]::FailAt = $n
                    $ok = Apply $f.Actions $fc[0]
                    [QakFake.Fault]::Reset()
                    $now = Read $f.Actions
                    $msg = Outcome $ok $before $now
                    $back = (Same (KeysOf $svc $IdW) $fc[1]) -and (Same (KeysOf $svc $IdP) $fc[2]) -and (Same (KeysOf $svc $IdN) 'Ctrl+Shift+Down|F11') -and (Same (KeysOf $svc $IdV) 'Ctrl+Shift+Up')
                    Check (-not $ok -and $back -and $msg -eq [string]$QT.GetField('NotDone', $Any).GetValue($null)) "C16 ${name}: $($fc[0]), change $n of $($fc[3]) fails: all four put back, 'nothing has changed' is true"
                }
            }
            # The undo fails too, from the write action on: Studio's keys are free, quick-add stays on Alt (never on keys
            # Studio holds), and the message says what quick-add is on now.
            $svc = New-Service 'Alt+Down' 'Alt+Up' 'Ctrl+Shift+Down' 'Ctrl+Shift+Up'
            $f = Get-Actions $svc $shape[1] $shape[2]
            $before = Read $f.Actions
            [QakFake.Fault]::Reset(); [QakFake.Fault]::FailAt = 3; [QakFake.Fault]::FailFrom = $true
            $ok = Apply $f.Actions 'OldKeys'
            [QakFake.Fault]::Reset()
            $now = Read $f.Actions
            $msg = Outcome $ok $before $now
            Check (-not $ok -and (Same (KeysOf $svc $IdW) 'Alt+Down') -and (Same (KeysOf $svc $IdP) 'Alt+Up') -and (Classify $now) -ne 'Blocked') "C17 ${name}: undo fails as well: quick-add still works, on Alt+Down / Alt+Up"
            Check ($msg -like 'Supervertaler could change only some*' -and $msg -like '*Alt+Down*' -and $msg -like '*Alt+Up*') "C18 ${name}: and the message says so, with the keys quick-add is on: $($msg.Substring(0, [Math]::Min(90, $msg.Length)))..."
            # A change that does not take, without an error: put back as well.
            $svc = New-Service 'Alt+Down' 'Alt+Up' 'Ctrl+Shift+Down' 'Ctrl+Shift+Up'
            $f = Get-Actions $svc $shape[1] $shape[2]
            [QakFake.Fault]::Reset(); [QakFake.Fault]::IgnoreId = $IdP
            $ok = Apply $f.Actions 'OldKeys'
            [QakFake.Fault]::Reset()
            Check (-not $ok -and (Same (KeysOf $svc $IdW) 'Alt+Down') -and (Same (KeysOf $svc $IdN) 'Ctrl+Shift+Down')) "C19 ${name}: a change Studio silently drops: reported as not done, the rest put back"

            # An action id Studio does not have.
            $svc = New-Service 'Ctrl+Shift+Down' 'Ctrl+Shift+Up' 'Ctrl+Shift+Down' 'Ctrl+Shift+Up'
            $svc.List.RemoveAll([Predicate[QakFake.Info]] { param($i) $i.Id -eq $IdV }) | Out-Null
            $f = Get-Actions $svc $shape[1] $shape[2]
            Check ((Classify (Read $f.Actions)) -eq 'Unknown') "C12 ${name}: a Studio action renamed or gone -> Unknown (nothing shown)"
            Check (-not (Apply $f.Actions 'Blocked')) "C13 ${name}: and changing it is reported as not done"
        }

        $f = Get-Actions (New-Object QakFake.Service) ([QakFake.INoWay]) ([QakFake.IInfo])
        Check ($f.Actions -eq $null -and $f.Why -like '*no way*') "C14 no way to read and change a shortcut -> not found ($($f.Why))"
        $f = Get-Actions (New-Object QakFake.Service) ([QakFake.IService]) ([string])
        Check ($f.Actions -eq $null -and $f.Why) "C15 an info type without Id -> not found ($($f.Why))"
    }

    'realtypes' {
        Write-Host "--- D: the real Studio types ($studio)"
        $platform = [Reflection.Assembly]::LoadFrom((Join-Path $studio 'Sdl.Desktop.Platform.dll'))
        $st = $platform.GetType('Sdl.Desktop.Platform.CommandBars.IActionService', $true)
        $it = $platform.GetType('Sdl.Desktop.Platform.CommandBars.IActionInfo', $true)
        $a = [object[]]@($null, $st, $it, $null)
        $r = $ActT.GetMethod('From', $Any).Invoke($null, $a)
        $want = if ($is17) { 'info' } else { 'service' }
        Check ($r -ne $null -and [string]$ActT.GetProperty('Api', $Any).GetValue($r) -eq $want) "D1 IActionService / IActionInfo have what the reflection needs, through the $want ($($a[3]))"
        $sp = $platform.GetType('Sdl.Desktop.Platform.StudioPlatform', $true)
        $win = $platform.GetType('Sdl.Desktop.Platform.IStudioWindow', $true)
        $iss = $platform.GetType('Sdl.Desktop.Platform.IStudio', $true)
        Check ($sp.GetProperty('Studio', [Reflection.BindingFlags]'Public,Static') -and $iss.GetProperty('ActiveWindow') -and $win.GetProperty('ActionService')) "D2 StudioPlatform.Studio.ActiveWindow.ActionService exists"
        Check (-not $sp.IsNotPublic -and -not $win.IsNotPublic -and -not $st.IsNotPublic) "D3 and every step of it is public"
        $sm = [Reflection.Assembly]::LoadFrom((Join-Path $studio 'Sdl.TranslationStudio.Editor.dll'))
        foreach ($cls in @('SelectNextRowContentAction', 'SelectPreviousRowContentAction')) {
            $t = $sm.GetType("Sdl.TranslationStudio.Editor.TranslationEditor.Actions.$cls", $false)
            $sc = if ($t) { [Reflection.CustomAttributeData]::GetCustomAttributes($t) | Where-Object { $_.AttributeType.Name -eq 'ShortcutAttribute' } } else { $null }
            $v = if ($sc) { [int]$sc.ConstructorArguments[0].Value } else { 0 }
            $want = if ($cls -like '*Next*') { 196648 } else { 196646 }
            Check ($v -eq $want) "D4 Studio's $cls is on $want by default ($v)"
        }
    }

    'scope' {
        Write-Host "--- S: where the offer is recorded"
        function Id([int]$s, [string]$m, [string]$u) { [string]$QT.GetMethod('OfferIdFor', $Any).Invoke($null, @($s, $m, $u)) }
        $a18 = Id 18 'LAPTOP-A' 'mb'; $a19 = Id 19 'LAPTOP-A' 'mb'; $b18 = Id 18 'LAPTOP-B' 'mb'; $o18 = Id 18 'LAPTOP-A' 'someone'
        Check ($a18 -ne $a19 -and $a18 -ne $b18 -and $a18 -ne $o18) "S1 a different id per Studio version, computer and Windows user ($a18, $a19, $b18)"
        Check ($a18 -eq (Id 18 'laptop-a' 'MB')) "S2 the same place gives the same id (case does not matter)"
        Check ($a18 -like 'quick-add-keys-217-s18-*' -and $a18 -notmatch 'laptop' -and $a18.Length -le 40) "S3 the computer and user go in as a short hash, not by name"
        $here = [string]$QT.GetProperty('OfferId', $Any).GetValue($null)
        $major = if ($is19) { 19 } elseif ($is17) { 17 } else { 18 }
        Check ($here -eq (Id $major $env:COMPUTERNAME $env:USERNAME)) "S4 this build records under Studio $major on this computer ($here)"
        [void](Use-DataRoot 'scope')
        $AS = T 'Supervertaler.Trados.Settings.AnnouncementState'
        function Shown([string]$id) { [bool]$AS.GetMethod('HasBeenShown', $Any).Invoke($null, @($id)) }
        function Mark([string]$id) { $AS.GetMethod('MarkShown', $Any).Invoke($null, @($id)) | Out-Null }
        Mark $a18
        Check (-not (Shown $a19)) "S5 shown in Studio 2024 is still offered in Studio 2026 on the same computer"
        Check (-not (Shown $b18)) "S6 shown on computer A is still offered on computer B (synced settings folder)"
        Check (Shown $a18) "S7 shown once in a place is not offered there again"
        Mark $a18
        $file = Get-ChildItem -Path (Join-Path $Root 'scope') -Recurse -Filter 'announcements.json' | Select-Object -First 1
        $text = if ($file) { Get-Content -LiteralPath $file.FullName -Raw } else { '' }
        Check ($file -and ([regex]::Matches($text, [regex]::Escape($a18))).Count -eq 1 -and $text -notmatch 'LAPTOP') "S8 recorded once, and the synced file names no computer"
    }

    'outside' {
        Write-Host "--- E: outside Studio"
        [void](Use-DataRoot 'outside')
        $a = [object[]]@($null)
        $found = $ActT.GetMethod('Find', $Any).Invoke($null, $a)
        Check ($found -eq $null -and $a[0]) "E1 no action service outside Studio, and it says why: $($a[0])"
        $form = New-Object Windows.Forms.Form
        $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point(-9000, -9000); $form.ShowInTaskbar = $false; $form.Size = New-Object Drawing.Size(200, 100)
        $form.Show(); Pump
        $QT.GetMethod('OfferOnce', $Any).Invoke($null, [object[]]@($form.PSObject.BaseObject)) | Out-Null
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $log =[string](T 'Supervertaler.Trados.Core.DiagnosticLog').GetProperty('LogFilePath', $Any).GetValue($null)
        while ($sw.ElapsedMilliseconds -lt 8000) { Pump; Start-Sleep -Milliseconds 50; if ((Test-Path $log) -and (Get-Content $log -Raw) -match 'QuickAddKeys') { break } }
        for ($i = 0; $i -lt 10; $i++) { Pump; Start-Sleep -Milliseconds 30 }
        $text = if (Test-Path $log) { Get-Content $log -Raw } else { '' }
        Check ($text -match '\[QuickAddKeys\] not checked') "E2 the check ran and logged that it could not check"
        $shown = [bool](T 'Supervertaler.Trados.Settings.AnnouncementState').GetMethod('HasBeenShown', $Any).Invoke($null, @([string]$QT.GetProperty('OfferId', $Any).GetValue($null)))
        Check (-not $shown) "E3 nothing recorded, so it is tried again at the next start"
        Check ([Windows.Forms.Application]::OpenForms.Count -eq 1) "E4 no dialogue opened"
        $form.Close(); $form.Dispose()
    }

    'voice' {
        Write-Host "--- F: voice"
        $data = Use-DataRoot 'voice'
        $SetT = T 'Supervertaler.Trados.VoiceControl.VoiceCommandSet'
        $defaults = $SetT.GetMethod('Defaults', $Any).Invoke($null, @())
        $add = $defaults | Where-Object { $_.Phrase -eq 'add term' }
        $proj = $defaults | Where-Object { $_.Phrase -eq 'add project term' }
        Check ($add.ActionType -eq 'internal' -and $add.Action -eq 'quick_add_term' -and $proj.ActionType -eq 'internal' -and $proj.Action -eq 'quick_add_project_term') "F1 the defaults run quick-add directly, whatever its keys"
        Check (-not ($defaults | Where-Object { $_.ActionType -eq 'keystroke' -and $_.Action -match '^alt\+(up|down)$' })) "F2 no default presses Alt+Up or Alt+Down"
        $ExT = T 'Supervertaler.Trados.VoiceControl.VoiceCommandExecutor'
        $ex = [Activator]::CreateInstance($ExT, $true)
        $handlers = $ExT.GetField('_internalHandlers', $Any).GetValue($ex)
        Check ($handlers.ContainsKey('quick_add_term') -and $handlers.ContainsKey('quick_add_project_term')) "F3 the executor knows both actions"

        $path = [string]$SetT.GetProperty('CommandsFilePath', $Any).GetValue($null)
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        $version = [int]$SetT.GetField('CurrentDefaultsVersion', $Any).GetValue($null)
        $json = '{"commands":[' +
            '{"phrase":"add term","aliases":["new term"],"action_type":"keystroke","action":"alt+down","description":"Quick-add selection to the write termbases (Alt+Down)","category":"termlens","enabled":true},' +
            '{"phrase":"glossary up","aliases":[],"action_type":"keystroke","action":"Alt + Up","description":"my own","category":"termlens","enabled":true},' +
            '{"phrase":"project glossary","aliases":[],"action_type":"keystroke","action":"alt+up","description":"Quick-add selection to the project termbase (Alt+Up)","category":"termlens","enabled":true},' +
            '{"phrase":"add project term","aliases":[],"action_type":"keystroke","action":"alt+down","description":"odd","category":"termlens","enabled":true},' +
            '{"phrase":"undo that","aliases":[],"action_type":"keystroke","action":"ctrl+z","description":"Undo","category":"editing","enabled":true},' +
            '{"phrase":"previous row","aliases":[],"action_type":"keystroke","action":"alt+shift+up","description":"rows","category":"editing","enabled":true}' +
            '],"defaults_version":' + $version + '}'
        [IO.File]::WriteAllText($path, $json)
        $loaded = $SetT.GetMethod('Load', $Any).Invoke($null, @())
        $l1 = $loaded | Where-Object { $_.Phrase -eq 'add term' }
        $l2 = $loaded | Where-Object { $_.Phrase -eq 'glossary up' }
        $l3 = $loaded | Where-Object { $_.Phrase -eq 'undo that' }
        $l4 = $loaded | Where-Object { $_.Phrase -eq 'previous row' }
        Check ($l1.ActionType -eq 'internal' -and $l1.Action -eq 'quick_add_term' -and $l1.Description -like '*(Ctrl+Shift+Down)') "F4 a saved 'add term' that pressed Alt+Down now runs quick-add (description updated)"
        $l5 = $loaded | Where-Object { $_.Phrase -eq 'project glossary' }
        $l6 = $loaded | Where-Object { $_.Phrase -eq 'add project term' }
        Check ($l2.ActionType -eq 'keystroke' -and $l2.Action -eq 'Alt + Up') "F5 the user's own command pressing Alt+Up (Studio's Focus Previous Row) is left alone"
        Check ($l5.ActionType -eq 'internal' -and $l5.Action -eq 'quick_add_project_term' -and $l5.Description -like '*(Ctrl+Shift+Up)') "F5b the built-in project command under a new phrase (known by its description) is moved"
        Check ($l6.ActionType -eq 'keystroke' -and $l6.Action -eq 'alt+down') "F5c 'add project term' pressing the OTHER key is not the built-in one: left alone"
        Check ($l3.Action -eq 'ctrl+z' -and $l4.Action -eq 'alt+shift+up' -and $l4.ActionType -eq 'keystroke') "F6 other keystrokes untouched (Alt+Shift+Up is not Alt+Up)"
        $onDisk = [IO.File]::ReadAllText($path)
        Check ($onDisk -match 'quick_add_term' -and $onDisk -notmatch '\(Alt\+(Down|Up)\)') "F7 saved, so it happens once"
        $before = (Get-Item $path).LastWriteTimeUtc; Start-Sleep -Milliseconds 1100
        [void]$SetT.GetMethod('Load', $Any).Invoke($null, @())
        Check ((Get-Item $path).LastWriteTimeUtc -eq $before) "F8 the next load finds nothing to change and does not write"
    }

    'dialog' {
        $k = if ($Simulate) { $Simulate / 100.0 } else { 1.0 }
        $tag = if ($DpiAware) { "real $([int]([Drawing.Graphics]::FromHwnd([IntPtr]::Zero).DpiX * 100 / 96))%" } else { "$Simulate%$(if ($Simulate -ne 100) { ' simulated' })" }
        Write-Host "--- G: the notices ($tag)"
        [void](Use-DataRoot "dialog-$Simulate-$([int][bool]$DpiAware)")
        foreach ($variant in @(@('Blocked', 'blocked', 'BlockedAccept', 'Decline'), @('OldKeys', 'oldkeys', 'OldKeysAccept', 'OldKeysDecline'))) {
            $vn = $variant[1]
            $dlg = $QT.GetMethod('CreateDialog', $Any).Invoke($null, @((Sit $variant[0])))
            if ($k -ne 1.0) {
                $all = @(); $stack = @($dlg)
                while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($kid in $c.Controls) { $stack += $kid }; $all += ,@($c, $c.Font) }
                foreach ($pair in $all) { $pair[0].Font = New-Object Drawing.Font($pair[1].FontFamily, [single]($pair[1].SizeInPoints * $k), $pair[1].Style) }
                $dlg.Scale((New-Object Drawing.SizeF([single]$k, [single]$k)))
            }
            $dlg.StartPosition = 'Manual'; $dlg.Location = New-Object Drawing.Point(-9000, -9000)
            $dlg.Show(); Pump
            $buttons = @(); $labels = @(); $stack = @($dlg)
            while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($kid in $c.Controls) { $stack += $kid
                if ($kid -is [Windows.Forms.Button]) { $buttons += $kid } elseif ($kid -is [Windows.Forms.Label]) { $labels += $kid } } }
            $accept = $buttons | Where-Object { $_.Text -eq [string](C $variant[2]) }
            $decline = $buttons | Where-Object { $_.Text -eq [string](C $variant[3]) }
            Check ($buttons.Count -eq 2 -and $accept -and $decline -and [object]::ReferenceEquals($dlg.AcceptButton, $accept) -and [object]::ReferenceEquals($dlg.CancelButton, $decline)) "G1 ${vn}: '$($accept.Text)' and '$($decline.Text)'; Enter accepts, Esc declines"
            $outside = @(($buttons + $labels) | Where-Object {
                $r = $dlg.RectangleToClient($_.RectangleToScreen($_.ClientRectangle))
                $r.Left -lt 0 -or $r.Right -gt $dlg.ClientSize.Width -or $r.Bottom -gt $dlg.ClientSize.Height -or ($_ -isnot [Windows.Forms.Label] -and $_.Width -lt $_.GetPreferredSize([Drawing.Size]::Empty).Width) })
            Check ($outside.Count -eq 0) "G2 ${vn}: buttons and texts whole and inside ($($dlg.ClientSize.Width) x $($dlg.ClientSize.Height) px)$(if ($outside.Count) { ': ' + (($outside | ForEach-Object { $_.Text }) -join ' | ') })"
            $cut = @($labels | Where-Object { $_.Height -lt $_.GetPreferredSize((New-Object Drawing.Size($_.Width, 0))).Height - 1 })
            Check ($cut.Count -eq 0) "G3 ${vn}: no text cut off ($($labels.Count) labels)"
            $screen = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
            # Only at the real scaling: a simulated 250% dialogue is compared with a screen measured at 100%.
            if ($DpiAware) { Check ($dlg.Height -le $screen.Height) "G4 ${vn}: fits on the main screen ($($dlg.Height) of $($screen.Height) px)" }
            $bmp = New-Object Drawing.Bitmap($dlg.Width, $dlg.Height); $dlg.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $dlg.Width, $dlg.Height)))
            $scaleName = if ($DpiAware) { 'real' } else { "$Simulate" }
            $bmp.Save((Join-Path $Pictures "notice-$vn-$scaleName.png")); $bmp.Dispose()
            $accept.PerformClick(); Pump
            Check ($dlg.DialogResult -eq [Windows.Forms.DialogResult]::Yes) "G5 ${vn}: '$($accept.Text)' closes it with Yes"
            $dlg.Close(); $dlg.Dispose()
        }
        $texts = @('BlockedIntro', 'BlockedMessage', 'OldKeysIntro', 'OldKeysMessage', 'NotDone', 'LinkLabel') | ForEach-Object { [string](C $_) }
        Check (-not ($texts | Where-Object { $_.Contains([char]0x2014) })) "G6 no em dashes in the notices"
        Check (-not ($texts | Where-Object { $_ -match '\b(color|customize|behavior|dialog\b|analyze)' })) "G7 British spelling"
    }

    default { throw "unknown case $Case" }
    }
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
