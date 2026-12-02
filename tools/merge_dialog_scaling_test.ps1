# "Similar Term Found" (MergePromptDialog) at 100% and at 250% display scaling (212).
#
# Until 212 the dialog placed its controls at computed pixel positions with
# fixed-size labels; at 250% the lines overlapped and the buttons were cut off.
# This opens it off-screen twice from the BUILT plugin: once in a DPI-unaware
# process (Windows treats it as 96 DPI, i.e. 100%) and once in a process made
# DPI-aware, which then sees the screen's real scaling. On the ThinkPad that is
# 250%. Each run checks: every control inside the form, no two rows overlapping,
# no label shorter than its text needs, all four buttons fully visible, and the
# longest realistic text (long terms, a long termbase name, "2 more matches").
# Pictures are saved for a look by eye.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\merge_dialog_scaling_test.ps1
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-merge-dialog-test"),
    [switch]$Child,
    [switch]$DpiAware
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)

if (-not $Child) {
    if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Debug\Supervertaler.Trados.dll' }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    $total = 0; $failed = 0; $bad = $false
    foreach ($aware in @($false, $true)) {
        $args2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root)
        if ($aware) { $args2 += '-DpiAware' }
        $out = & $ps @args2 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL no result (killed? see Protection history)"; $bad = $true; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }
    Write-Host ""
    Write-Host "$total checks, $failed failed"
    if ($failed -gt 0 -or $bad) { exit 1 }
    exit 0
}

if ($DpiAware) {
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$studio = if ($Dll -like '*Studio19*') { 'C:\Program Files\Trados\Trados Studio\Studio19' } else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }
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

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $paths = $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true)
    $paths.GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null

    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = [int]$g.DpiX; $g.Dispose()
    $pct = [int]($dpi * 100 / 96)
    Write-Host "--- process sees $dpi DPI ($pct%)"

    $mmT = $plugin.GetType('Supervertaler.Trados.Core.MergeMatch', $true)
    $listT = [Collections.Generic.List``1].MakeGenericType($mmT)
    $dlgT = $plugin.GetType('Supervertaler.Trados.Controls.MergePromptDialog', $true)

    function Match($src, $tgt, $tb, $type) {
        $m = [Activator]::CreateInstance($mmT)
        $m.SourceTerm = $src; $m.TargetTerm = $tgt; $m.TermbaseName = $tb; $m.MatchType = $type
        return $m
    }
    $cases = @(
        @{ Name = 'short'; Src = 'voor'; Tgt = 'contacts'; M = @((Match 'contacten' 'contacts' 'Acme (PROJ-001)' 'target')) },
        @{ Name = 'long'; Src = 'inbouwcontactdoos met afwateringskanaal voor vloeren'; Tgt = 'built-in socket outlet with drainage channel for floors'
           M = @((Match 'inbouwcontactdoos met afwateringskanaal' 'built-in socket outlet with a drainage channel' 'Acme Engineering Terminology (PROJ-001, all projects 2026)' 'source'),
                 (Match 'x' 'y' 'Second' 'source'), (Match 'x' 'y' 'Third' 'source')) }
    )

    foreach ($c in $cases) {
        $list = [Activator]::CreateInstance($listT)
        foreach ($m in $c.M) { $list.Add($m) }
        $dlg = $dlgT.GetConstructors()[0].Invoke(@($list, $c.Src, $c.Tgt))
        $dlg.StartPosition = [Windows.Forms.FormStartPosition]::Manual
        $dlg.Location = New-Object Drawing.Point(-5000, -5000)
        $dlg.Show(); [Windows.Forms.Application]::DoEvents(); $dlg.PerformLayout(); [Windows.Forms.Application]::DoEvents()

        $client = $dlg.ClientRectangle
        $panel = $dlg.Controls[0]
        $rows = @($panel.Controls)
        $all = New-Object Collections.ArrayList
        function Walk($ctl, $origin) {
            foreach ($ch in $ctl.Controls) {
                $abs = New-Object Drawing.Rectangle(($origin.X + $ch.Left), ($origin.Y + $ch.Top), $ch.Width, $ch.Height)
                [void]$all.Add(@{ C = $ch; R = $abs })
                Walk $ch (New-Object Drawing.Point($abs.X, $abs.Y))
            }
        }
        Walk $dlg (New-Object Drawing.Point(0, 0))

        $outside = @($all | Where-Object { $_.C.Visible -and -not $client.Contains($_.R) })
        Check ($outside.Count -eq 0) "$($c.Name) @${pct}%: every control inside the dialog ($($outside.Count) outside)"

        $overlap = 0
        for ($i = 0; $i -lt $rows.Count; $i++) { for ($j = $i + 1; $j -lt $rows.Count; $j++) {
            if ($rows[$i].Bounds.IntersectsWith($rows[$j].Bounds)) { $overlap++ } } }
        Check ($overlap -eq 0) "$($c.Name) @${pct}%: no two rows overlap ($overlap)"

        $short = @($rows | Where-Object { $_ -is [Windows.Forms.Label] -and $_.Text -and $_.Height -lt ($_.GetPreferredSize((New-Object Drawing.Size($_.Width, 0))).Height) })
        Check ($short.Count -eq 0) "$($c.Name) @${pct}%: no label shorter than its text ($($short.Count))"

        $btns = @($all | Where-Object { $_.C -is [Windows.Forms.Button] })
        $cut = @($btns | Where-Object { $_.C.Width -lt $_.C.GetPreferredSize([Drawing.Size]::Empty).Width -or -not $client.Contains($_.R) })
        Check ($btns.Count -eq 4 -and $cut.Count -eq 0) "$($c.Name) @${pct}%: four buttons, none cut off ($($btns.Count), $($cut.Count) cut)"

        $names = ($btns | Sort-Object { $_.R.Y }, { $_.R.X } | ForEach-Object { $_.C.Text }) -join ' | '
        Check ($names -match '^Add as &Synonym \| Add && &Edit.+ \| &Keep Both \| Cancel$') "$($c.Name) @${pct}%: buttons in order ($names)"
        $focus = if ($dlg.ActiveControl) { $dlg.ActiveControl.Text } else { '(none)' }
        Check ($focus -eq 'Add as &Synonym') "$($c.Name) @${pct}%: Add as Synonym has the focus, so Enter adds ($focus)"
        $tabs = ($btns | Sort-Object { $_.C.TabIndex } | ForEach-Object { $_.C.Text }) -join ' | '
        Check ($tabs -match '^Add as &Synonym \| Add && &Edit.+ \| &Keep Both \| Cancel$') "$($c.Name) @${pct}%: Tab goes left to right ($tabs)"
        $ys = @($btns | ForEach-Object { $_.R.Y } | Sort-Object -Unique)
        Check ($ys.Count -eq 1) "$($c.Name) @${pct}%: the four buttons on one row ($($ys.Count) rows)"

        $bmp = New-Object Drawing.Bitmap($dlg.Width, $dlg.Height)
        $dlg.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
        $png = Join-Path $Root ("merge-" + $c.Name + "-" + $pct + ".png"); $bmp.Save($png); $bmp.Dispose()
        Write-Host "     picture: $png ($($dlg.Width) x $($dlg.Height))"
        $dlg.Close(); $dlg.Dispose()
    }
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
