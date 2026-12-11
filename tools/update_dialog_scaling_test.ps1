# "Signed Copy Available" / "Update Available" (UpdateDialog) at 100-250% scaling (213).
#
# Opens the dialogue off-screen from the BUILT plugin, never on screen, and
# checks: every control inside the window, no label shorter than its text, the
# three buttons fully visible on one row, the window growing in step with the
# scaling. Pictures go to -Root.
#
# Two kinds of run:
#  - a DPI-unaware process (96 DPI) given the font a scaled screen would give it
#    (9 pt x 1.25 / 1.5 / 2 / 2.5): the layout is taken from the font height
#    only, so this is the same arithmetic Windows does at that scaling;
#  - a DPI-aware process, which sees the screen's real system DPI (240 on the
#    ThinkPad panel), with the dialogue's own 9 pt font: the real thing.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\update_dialog_scaling_test.ps1
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-update-dialog-test"),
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
    $total = 0; $failed = 0; $bad = $false
    foreach ($aware in @($false, $true)) {
        $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root)
        if ($aware) { $a += '-DpiAware' }
        $out = & $ps @a 2>&1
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
$studio = 'C:\Program Files\Trados\Trados Studio\Studio19'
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
    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = [int]$g.DpiX; $g.Dispose()
    $real = [int]($dpi * 100 / 96)
    Write-Host "--- process sees $dpi DPI ($real%)"

    $dlgT = $plugin.GetType('Supervertaler.Trados.Controls.UpdateDialog', $true)
    $ctor = $dlgT.GetConstructors($Any)[0]
    function Field($o, $n) { $dlgT.GetField($n, $Any).GetValue($o) }

    $cases = @(
        @{ Name = 'signed';   Signed = $true;  OneClick = $true;  Folder = $true;  Status = $null },
        @{ Name = 'update';   Signed = $false; OneClick = $true;  Folder = $true;  Status = $null },
        @{ Name = 'download'; Signed = $false; OneClick = $false; Folder = $false; Status = $null },
        @{ Name = 'failed';   Signed = $false; OneClick = $true;  Folder = $true;  Status = 'Download failed. Opening release page instead...' },
        @{ Name = 'allusers'; Signed = $true;  OneClick = $true;  Folder = $true;  Status = 'Installed for all users – ask your administrator.' }
    )
    # Unaware run: simulate each scaling through the font. Aware run: real DPI, real font.
    $scales = if ($DpiAware) { @(0) } else { @(100, 125, 150, 200, 250) }

    $widthAt100 = @{}
    foreach ($sc in $scales) {
        foreach ($c in $cases) {
            $dlg = $ctor.Invoke(@('18.20.212', '18.20.212', $c.Signed, $c.OneClick, $c.Folder))
            $pct = $real
            if ($sc -gt 0) { $dlg.Font = New-Object Drawing.Font('Segoe UI', (9.0 * $sc / 100)); $pct = $sc }
            $tag = "$($c.Name) @${pct}%$(if ($DpiAware) {' (real DPI)'})"
            $dlg.StartPosition = [Windows.Forms.FormStartPosition]::Manual
            $dlg.Location = New-Object Drawing.Point(-9000, -9000)
            $dlg.ShowInTaskbar = $false
            $dlg.Show(); [Windows.Forms.Application]::DoEvents()
            if ($c.Status) { $st = Field $dlg 'StatusLabel'; $st.Text = $c.Status; $st.Visible = $true }
            $dlg.PerformLayout(); [Windows.Forms.Application]::DoEvents()

            $client = $dlg.ClientRectangle
            $all = New-Object Collections.ArrayList
            function Walk($ctl, $origin) {
                foreach ($ch in $ctl.Controls) {
                    if (-not $ch.Visible) { continue }
                    $abs = New-Object Drawing.Rectangle(($origin.X + $ch.Left), ($origin.Y + $ch.Top), $ch.Width, $ch.Height)
                    [void]$all.Add(@{ C = $ch; R = $abs })
                    Walk $ch (New-Object Drawing.Point($abs.X, $abs.Y))
                }
            }
            Walk $dlg (New-Object Drawing.Point(0, 0))

            $outside = @($all | Where-Object { -not $client.Contains($_.R) })
            Check ($outside.Count -eq 0) "${tag}: every control inside the window ($($outside.Count) outside)"

            $labels = @($all | Where-Object { $_.C -is [Windows.Forms.Label] -and $_.C.Text })
            $short = @($labels | Where-Object { $_.C.Height -lt $_.C.GetPreferredSize((New-Object Drawing.Size($_.C.Width, 0))).Height -or
                                                 $_.C.Width -lt [Math]::Min($_.C.MaximumSize.Width, $_.C.GetPreferredSize([Drawing.Size]::Empty).Width) })
            Check ($short.Count -eq 0) "${tag}: no label cut off ($($short.Count) of $($labels.Count))"

            $msgRows = @($labels | Sort-Object { $_.R.Y })
            $overlap = 0
            for ($i = 0; $i -lt $msgRows.Count; $i++) { for ($j = $i + 1; $j -lt $msgRows.Count; $j++) {
                if ($msgRows[$i].R.IntersectsWith($msgRows[$j].R)) { $overlap++ } } }
            Check ($overlap -eq 0) "${tag}: no two text rows overlap ($overlap)"

            $btns = @($all | Where-Object { $_.C -is [Windows.Forms.Button] })
            $cut = @($btns | Where-Object { $_.C.Width -lt $_.C.GetPreferredSize([Drawing.Size]::Empty).Width -or $_.C.Height -lt $_.C.GetPreferredSize([Drawing.Size]::Empty).Height })
            Check ($btns.Count -eq 3 -and $cut.Count -eq 0) "${tag}: three buttons visible, none cut off ($($btns.Count), $($cut.Count) cut)"
            $ys = @($btns | ForEach-Object { $_.R.Y } | Sort-Object -Unique)
            $names = ($btns | Sort-Object { $_.R.X } | ForEach-Object { $_.C.Text }) -join ' | '
            Check ($ys.Count -eq 1) "${tag}: buttons on one row ($names)"
            $lowestText = ($labels | ForEach-Object { $_.R.Bottom } | Measure-Object -Maximum).Maximum
            Check (($btns | Where-Object { $_.R.Y -lt $lowestText }).Count -eq 0) "${tag}: buttons below all text"
            $focus = if ($dlg.ActiveControl) { $dlg.ActiveControl.Text } else { '(none)' }
            Check ($focus -eq (Field $dlg 'InstallButton').Text) "${tag}: Install has the focus, so Enter installs ($focus)"

            if ($sc -eq 100) { $widthAt100[$c.Name] = $client.Width }
            if ($sc -gt 100 -and $widthAt100.ContainsKey($c.Name)) {
                $ratio = $client.Width / $widthAt100[$c.Name]
                Check ([Math]::Abs($ratio - $sc / 100) -lt 0.12) ("${tag}: window width grows with the scaling ({0:N2}x)" -f $ratio)
            }

            $bmp = New-Object Drawing.Bitmap($dlg.Width, $dlg.Height)
            $dlg.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
            $png = Join-Path $Root ("update-" + $c.Name + "-" + $pct + $(if ($DpiAware) {'-real'}) + ".png"); $bmp.Save($png); $bmp.Dispose()
            Write-Host "     picture: $png ($($dlg.Width) x $($dlg.Height))"
            $dlg.Close(); $dlg.Dispose()
        }
    }
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
