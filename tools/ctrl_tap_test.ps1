# The opt-in Ctrl tap for the TermLens popup (211): CtrlTapDetector's decision,
# checked against the built plugin DLL, outside Studio. Then a short smoke test
# of CtrlTapHook itself: both low-level hooks go in, and come out on Dispose.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\ctrl_tap_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\ctrl_tap_test.ps1
#
# The detector is fed event sequences with made-up times, the way the hook
# would report them. Nothing is typed or clicked on this PC: the injected
# events are only described to the detector, never sent. What this cannot
# reach: real keyboards, real other programs, Studio's windows and the popup.
#
# Uses a data folder of its own under %TEMP% (SupervertalerPaths.Set), deleted
# at the end, so a hook failure can't write to the real diagnostic log.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Release', 'Studio19\Debug') } else { @('Studio18\Release', 'Studio18\Debug', 'Studio17\Release', 'Studio17\Debug') }
    foreach ($c in $want) {
        $p = Join-Path $root "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
Write-Host "Plugin: $Dll ($([IntPtr]::Size * 8)-bit process)"
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }

# PowerShell looks at a whole type's members when it touches an object, which
# pulls in Studio's own assemblies: resolve them from the Studio folder.
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class CtrlTapTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[CtrlTapTestResolver]::Install(@((Split-Path -Parent $Dll), $studio))

$asm = [Reflection.Assembly]::LoadFrom($Dll)
$Any = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$DetT = $asm.GetType('Supervertaler.Trados.CtrlTapDetector', $true)
$mKey = $DetT.GetMethod('OnKey', $Any)
$mMouse = $DetT.GetMethod('OnMouse', $Any)
$mConfirm = $DetT.GetMethod('TryConfirm', $Any)
$SETTLE = [int]$DetT.GetField('SettleMs').GetValue($null)
$MAXHOLD = [int]$DetT.GetField('MaxHoldMs').GetValue($null)

$CTRL = 0xA2; $RCTRL = 0xA3; $SHIFT = 0xA0; $C = 0x43; $J = 0x4A

$fails = 0; $checks = 0
function New-Det { [Activator]::CreateInstance($DetT, $true) }
# Events: @('k', vk, down, injected, time, mouseHeld) or @('m', time).
# Returns how many taps the detector confirmed, polling as the hook's timer
# would: after every event, and at the end once the settle time has passed.
function Run-Taps([object[]]$events) {
    $d = New-Det; $taps = 0; $last = 0
    foreach ($e in $events) {
        if ($e[0] -eq 'k') {
            [void]$mKey.Invoke($d, [object[]]@([int]$e[1], [bool]$e[2], [bool]$e[3], [int]$e[4], [bool]$e[5]))
            $last = [int]$e[4]
        } else {
            [void]$mMouse.Invoke($d, [object[]]@([int]$e[1]))
            $last = [int]$e[1]
        }
        if ($mConfirm.Invoke($d, [object[]]@([int]$last))) { $taps++ }
    }
    if ($mConfirm.Invoke($d, [object[]]@([int]($last + $SETTLE + 20)))) { $taps++ }
    if ($mConfirm.Invoke($d, [object[]]@([int]($last + $SETTLE + 500)))) { $taps++ }   # never twice
    return $taps
}
function Expect([string]$name, [object[]]$events, [int]$want) {
    $script:checks++
    $got = Run-Taps $events
    $ok = ($got -eq $want)
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $name -> $got tap(s)$(if (-not $ok) { " (want $want)" })"
}
function K($vk, $down, $t, [switch]$inj, [switch]$mouse) { ,@('k', $vk, $down, [bool]$inj, $t, [bool]$mouse) }
function M($t) { ,@('m', $t) }

Write-Host "Settle $SETTLE ms, max hold $MAXHOLD ms"

# The real thing
Expect 'real tap (100 ms hold) fires'               @((K $CTRL $true 1000), (K $CTRL $false 1100)) 1
Expect 'right Ctrl tap fires'                       @((K $RCTRL $true 1000), (K $RCTRL $false 1080)) 1
Expect 'tap after a quiet pause in typing fires'    @((K $C $true 1000), (K $C $false 1050), (K $CTRL $true 1400), (K $CTRL $false 1480)) 1

# Guard 1: short hold
Expect 'long hold (400 ms) ignored'                 @((K $CTRL $true 1000), (K $CTRL $false 1400)) 0
Expect 'held with auto-repeat ignored'              @((K $CTRL $true 1000), (K $CTRL $true 1250), (K $CTRL $true 1280), (K $CTRL $false 1600)) 0
Expect "hold of exactly $MAXHOLD ms still a tap"    @((K $CTRL $true 1000), (K $CTRL $false (1000 + $MAXHOLD))) 1

# Guard 2: another key during the hold
Expect 'Ctrl+C ignored'                             @((K $CTRL $true 1000), (K $C $true 1040), (K $C $false 1070), (K $CTRL $false 1100)) 0
Expect 'Ctrl+C, letter released after Ctrl'         @((K $CTRL $true 1000), (K $C $true 1040), (K $CTRL $false 1100), (K $C $false 1120)) 0
Expect 'Ctrl+Shift ignored'                         @((K $CTRL $true 1000), (K $SHIFT $true 1030), (K $SHIFT $false 1060), (K $CTRL $false 1100)) 0
Expect 'only the letter''s key-up seen'             @((K $CTRL $true 1000), (K $J $false 1060), (K $CTRL $false 1100)) 0

# Guard 3: injected input
Expect 'injected Ctrl tap ignored'                  @((K $CTRL $true 1000 -inj), (K $CTRL $false 1060 -inj)) 0
Expect 'injected press, real release ignored'       @((K $CTRL $true 1000 -inj), (K $CTRL $false 1060)) 0
Expect 'real press, injected release ignored'       @((K $CTRL $true 1000), (K $CTRL $false 1060 -inj)) 0
Expect 'injected key during hold (tool types)'      @((K $CTRL $true 1000), (K $J $true 1050 -inj), (K $J $false 1055 -inj), (K $CTRL $false 1100)) 0
Expect 'injected key just after release'            @((K $CTRL $true 1000), (K $CTRL $false 1100), (K $C $true 1160 -inj), (K $C $false 1165 -inj)) 0
Expect 'voice chord (SendKeys) ignored'             @((K $CTRL $true 1000 -inj), (K 0x12 $true 1001 -inj), (K 0x21 $true 1002 -inj), (K 0x21 $false 1003 -inj), (K 0x12 $false 1004 -inj), (K $CTRL $false 1005 -inj)) 0
Expect 'real tap right after an injected burst'     @((K $C $true 1000 -inj), (K $C $false 1001 -inj), (K $CTRL $true 1100), (K $CTRL $false 1180)) 0

# Guard 4: quiet before
Expect 'Ctrl right after a letter (fast typing)'    @((K $C $true 1000), (K $C $false 1040), (K $CTRL $true 1100), (K $CTRL $false 1180)) 0

# Guard 5: mouse
Expect 'Ctrl+click ignored'                         @((K $CTRL $true 1000), (M 1050), (M 1090), (K $CTRL $false 1150)) 0
Expect 'Ctrl+wheel ignored'                         @((K $CTRL $true 1000), (M 1050), (K $CTRL $false 1150)) 0
Expect 'button held at press ignored'               @((K $CTRL $true 1000 -mouse), (K $CTRL $false 1100)) 0
Expect 'button held at release ignored'             @((K $CTRL $true 1000), (K $CTRL $false 1100 -mouse)) 0
Expect 'tap 300 ms after a click ignored'           @((M 700), (K $CTRL $true 1000), (K $CTRL $false 1080)) 0
Expect 'tap 600 ms after a click fires'             @((M 400), (K $CTRL $true 1000), (K $CTRL $false 1080)) 1
Expect 'click just after release cancels'           @((K $CTRL $true 1000), (K $CTRL $false 1080), (M 1150)) 0

# Guard 6: settle time and odd sequences
Expect 'double tap opens once'                      @((K $CTRL $true 1000), (K $CTRL $false 1080), (K $CTRL $true 1150), (K $CTRL $false 1230)) 1
Expect 'release without a press ignored'            @((K $CTRL $false 1000)) 0
Expect 'tick counter wrapping mid-tap'              @((K $CTRL $true ([int]::MaxValue - 50)), (K $CTRL $false ([int]::MinValue + 49))) 1

# Not before the settle time is up, and only once
$checks++
$d = New-Det
[void]$mKey.Invoke($d, [object[]]@($CTRL, $true, $false, 1000, $false))
$armed = $mKey.Invoke($d, [object[]]@($CTRL, $false, $false, 1100, $false))
$early = $mConfirm.Invoke($d, [object[]]@([int](1100 + $SETTLE - 1)))
$onTime = $mConfirm.Invoke($d, [object[]]@([int](1100 + $SETTLE)))
$again = $mConfirm.Invoke($d, [object[]]@([int](1100 + $SETTLE + 1)))
if ($armed -and -not $early -and $onTime -and -not $again) { Write-Host 'PASS waits the settle time, fires once' }
else { $fails++; Write-Host "FAIL settle: armed=$armed early=$early onTime=$onTime again=$again" }

# Scale: per event the hook does a few comparisons; 200,000 mixed events
# through one detector must leave it working (no state that grows or sticks).
$checks++
$d = New-Det; $t = 0; $rnd = New-Object Random 7
$sw = [Diagnostics.Stopwatch]::StartNew()
for ($i = 0; $i -lt 200000; $i++) {
    $t += $rnd.Next(1, 40)
    switch ($rnd.Next(0, 4)) {
        0 { [void]$mKey.Invoke($d, [object[]]@($CTRL, ($rnd.Next(2) -eq 0), ($rnd.Next(5) -eq 0), $t, $false)) }
        1 { [void]$mKey.Invoke($d, [object[]]@($C, ($rnd.Next(2) -eq 0), $false, $t, $false)) }
        2 { [void]$mMouse.Invoke($d, [object[]]@($t)) }
        3 { [void]$mConfirm.Invoke($d, [object[]]@($t)) }
    }
}
$sw.Stop()
$t += 2000
[void]$mKey.Invoke($d, [object[]]@($CTRL, $false, $false, $t, $false))   # let go of anything held
$t += 2000
[void]$mKey.Invoke($d, [object[]]@($CTRL, $true, $false, $t, $false))
[void]$mKey.Invoke($d, [object[]]@($CTRL, $false, $false, ($t + 90), $false))
$after = $mConfirm.Invoke($d, [object[]]@([int]($t + 90 + $SETTLE)))
if ($after) { Write-Host "PASS 200,000 random events, then a clean tap still fires ($($sw.ElapsedMilliseconds) ms incl. reflection)" }
else { $fails++; Write-Host 'FAIL after 200,000 random events a clean tap no longer fires' }

# --- CtrlTapHook smoke test: real hooks, own data folder ---
$temp = Join-Path $env:TEMP ("ctrl-tap-test-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $paths = $asm.GetType('Supervertaler.Core.SupervertalerPaths', $true)
    [void]$paths.GetMethod('Set').Invoke($null, [object[]]@([string]$temp))
    $HookT = $asm.GetType('Supervertaler.Trados.CtrlTapHook', $true)
    $ctor = $HookT.GetConstructors($Any)[0]
    $onTap = [Action]{ }
    for ($round = 1; $round -le 3; $round++) {
        $checks++
        $h = $ctor.Invoke([object[]]@($onTap))
        $installed = $HookT.GetProperty('Installed', $Any).GetValue($h)
        $h.Dispose()
        $ended = $HookT.GetMethod('WaitForExit', $Any).Invoke($h, [object[]]@(3000))
        $h.Dispose()   # twice is harmless
        if ($installed -and $ended) { Write-Host "PASS hook round $round`: both hooks installed, thread ended on Dispose" }
        else { $fails++; Write-Host "FAIL hook round $round`: installed=$installed ended=$ended" }
    }

    # The UI-thread side: a tap report is acted on only while fresh, and a
    # handler that throws is logged (to the test's own folder), never raised.
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class CtrlTapTestPost {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
}
"@
    $WM_TAP = 0x8000 + 0x5E2
    $script:ran = 0
    $mode = 'count'
    $handler = [Action]{ $script:ran++; if ($script:mode -eq 'throw') { throw 'handler failure (test)' } }
    $h = $ctor.Invoke([object[]]@($handler))
    $hwnd = $HookT.GetField('_windowHandle', $Any).GetValue($h)
    function Post-Tap([int]$ageMs) {
        [void][CtrlTapTestPost]::PostMessage($hwnd, $WM_TAP, [IntPtr]([Environment]::TickCount - $ageMs), [IntPtr]::Zero)
        for ($i = 0; $i -lt 20; $i++) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 5 }
    }
    $checks++; $script:ran = 0; Post-Tap 0
    if ($script:ran -eq 1) { Write-Host 'PASS fresh tap report reaches the handler' } else { $fails++; Write-Host "FAIL fresh report: handler ran $($script:ran) times" }
    $checks++; $script:ran = 0; Post-Tap 1000
    if ($script:ran -eq 0) { Write-Host 'PASS a report 1 s late (Studio busy) is dropped' } else { $fails++; Write-Host 'FAIL a late report still opened the popup' }
    $checks++; $script:ran = 0; $script:mode = 'throw'
    try { Post-Tap 0; $raised = $false } catch { $raised = $true }
    $logged = (Test-Path (Join-Path $temp 'trados\logs\diagnostic.log')) -and
              ((Get-Content -Raw (Join-Path $temp 'trados\logs\diagnostic.log')) -match 'tap handler failed')
    if ($script:ran -eq 1 -and -not $raised -and $logged) { Write-Host 'PASS a throwing handler is caught and logged in the test folder' }
    else { $fails++; Write-Host "FAIL throwing handler: ran=$($script:ran) raised=$raised logged=$logged" }
    $h.Dispose()
} finally {
    Remove-Item -Recurse -Force -LiteralPath $temp -ErrorAction SilentlyContinue
}

# Michael's real log must not have gained a line from this run.
$checks++
$realLog = 'D:\Supervertaler\trados\logs\diagnostic.log'
if ((Test-Path $realLog) -and ((Get-Content -Raw $realLog) -match 'handler failure \(test\)')) { $fails++; Write-Host 'FAIL the real diagnostic log was written' }
else { Write-Host 'PASS the real diagnostic log has no line from this run' }

Write-Host ""
Write-Host "$($checks - $fails)/$checks passed"
if ($fails -gt 0) { exit 1 }
