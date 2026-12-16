# Term Entry Editor at 100% and at the screen's real scaling (212).
#
# Until 212 the editor placed its fields at 96-DPI pixel positions that nothing
# scaled, so at 250% the labels sat under the fields and the bottom check boxes
# fell off the dialog. It is now scaled once by DialogScale.Apply, its two
# language columns are laid out in screen pixels, and a dialog taller than the
# screen scrolls instead of being cut off. This opens it off-screen from the
# BUILT plugin in a DPI-unaware process (96 DPI) and a DPI-aware one (the screen's
# real DPI; 240 on the ThinkPad) and checks:
#   - the two columns are equally wide and line up with the full-width fields;
#   - the synonym buttons sit beside their list, inside the column;
#   - expanding Definition grows it by the scaled amount;
#   - squeezed to half its height, the content scrolls, every field can still be
#     reached, and Add / Cancel stay on the dialog;
#   - Enter adds, Esc cancels.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\term_entry_editor_scaling_test.ps1
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-term-editor-test"),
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
        $a2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root)
        if ($aware) { $a2 += '-DpiAware' }
        $out = & $ps @a2 2>&1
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
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) })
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
function Field($obj, $name) { $obj.GetType().GetField($name, $Any).GetValue($obj) }

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null

    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = $g.DpiX; $g.Dispose()
    $k = $dpi / 96; $pct = [int]($dpi * 100 / 96)
    function Px($n) { [int][Math]::Round($n * $k) }
    Write-Host "--- process sees $dpi DPI ($pct%)"

    $dlgT = $plugin.GetType('Supervertaler.Trados.Controls.TermEntryEditorDialog', $true)
    $ctor = $dlgT.GetConstructors() | Where-Object { $p = $_.GetParameters(); $p.Count -ge 2 -and $p[0].ParameterType -eq [string] } | Select-Object -First 1
    $a = @($ctor.GetParameters() | ForEach-Object { if ($_.HasDefaultValue) { $_.DefaultValue } else { $null } })
    $a[0] = 'inbouwcontactdoos'; $a[1] = 'built-in socket outlet'; $a[2] = ''
    $dlg = $ctor.Invoke($a)
    $dlg.StartPosition = [Windows.Forms.FormStartPosition]::Manual
    $dlg.Location = New-Object Drawing.Point(-8000, -8000)
    $dlg.ShowInTaskbar = $false
    $dlg.Show(); [Windows.Forms.Application]::DoEvents()

    $panel = Field $dlg '_contentPanel'
    $src = Field $dlg '_txtSource'; $tgt = Field $dlg '_txtTarget'
    $srcList = Field $dlg '_lstSourceSynonyms'; $tgtList = Field $dlg '_lstTargetSynonyms'
    $def = Field $dlg '_txtDefinition'; $url = Field $dlg '_txtUrl'
    $forbidden = Field $dlg '_chkForbidden'

    Check ([Math]::Abs($src.Width - $tgt.Width) -le 1) "@${pct}%: source and target fields equally wide ($($src.Width), $($tgt.Width))"
    Check ([Math]::Abs($src.Left - $url.Left) -le 1 -and [Math]::Abs($tgt.Right - $url.Right) -le 2) "@${pct}%: the columns line up with the full-width fields (src $($src.Left)/url $($url.Left), tgt $($tgt.Right)/url $($url.Right))"
    $gap = $tgt.Left - $src.Right
    Check ($gap -ge (Px 10) -and $gap -le (Px 22)) "@${pct}%: gutter between the columns is scaled ($gap px)"
    $rev = @($panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] -and $_.Text -eq [string][char]0x21C4 }) | Select-Object -First 1
    Check ($rev -ne $null -and -not $rev.Bounds.IntersectsWith($src.Bounds) -and -not $rev.Bounds.IntersectsWith($tgt.Bounds) -and $rev.Left -ge $src.Right -and $rev.Right -le $tgt.Left) "@${pct}%: the swap button sits in the gutter, on neither head term (button $($rev.Left)-$($rev.Right), fields end $($src.Right) / start $($tgt.Left))"
    $btns = @($panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] -and $_.Top -ge $srcList.Top -and $_.Top -lt $srcList.Bottom })
    $outside = @($btns | Where-Object { $_.Right -gt $panel.ClientSize.Width })
    $onList = @($btns | Where-Object { $_.Bounds.IntersectsWith($srcList.Bounds) -or $_.Bounds.IntersectsWith($tgtList.Bounds) })
    Check ($btns.Count -eq 6 -and $outside.Count -eq 0 -and $onList.Count -eq 0) "@${pct}%: six synonym buttons beside their lists ($($btns.Count), $($outside.Count) outside, $($onList.Count) on a list)"

    $h0 = $def.Height
    $expand = @($panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] -and $_.Text -eq [string][char]0x25BE -and [Math]::Abs($_.Top - ($def.Top - (Px 18))) -le (Px 4) })
    if ($expand.Count -eq 1) {
        $below = @($panel.Controls | Where-Object { $_.Top -ge $def.Bottom -and $_.Visible } | Sort-Object Top | Select-Object -First 1)
        $expand[0].PerformClick(); [Windows.Forms.Application]::DoEvents()
        $grown = $def.Height - $h0
        Check ([Math]::Abs($h0 - (Px 60)) -le (Px 4) -and $grown -eq (Px 60)) "@${pct}%: Definition is about $(Px 60) px and expands by $(Px 60) ($h0, +$grown)"
        Check ($below.Count -eq 1 -and $below[0].Top -ge $def.Bottom) "@${pct}%: expanded, the next row moved down with it (next at $($below[0].Top), box ends $($def.Bottom))"
        $expand[0].PerformClick(); [Windows.Forms.Application]::DoEvents()
        Check ($def.Height -eq $h0) "@${pct}%: collapsing restores the height ($($def.Height))"
    } else { Check $false "@${pct}%: found the Definition expand button ($($expand.Count))" }

    $accept = if ($dlg.AcceptButton) { $dlg.AcceptButton.Text } else { '(none)' }
    $cancel = if ($dlg.CancelButton) { $dlg.CancelButton.Text } else { '(none)' }
    Check ($accept -eq 'Add' -and $cancel -eq 'Cancel') "@${pct}%: Enter adds, Esc cancels ($accept, $cancel)"

    $bmp = New-Object Drawing.Bitmap($dlg.Width, $dlg.Height)
    $dlg.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
    $png = Join-Path $Root "term-editor-$pct.png"; $bmp.Save($png); $bmp.Dispose()
    Write-Host "     picture: $png ($($dlg.Width) x $($dlg.Height))"

    # A screen too short for the dialog: the content must scroll, not be cut off.
    $dlg.MinimumSize = New-Object Drawing.Size(0, 0)
    $dlg.Height = [int]($dlg.Height / 2); [Windows.Forms.Application]::DoEvents()
    $client = $dlg.ClientRectangle
    $okBtn = $dlg.AcceptButton; $abs = $dlg.RectangleToClient($okBtn.RectangleToScreen($okBtn.ClientRectangle))
    Check ($panel.VerticalScroll.Visible) "@${pct}%: half height, the fields scroll"
    $reach = $panel.DisplayRectangle.Height
    Check ($forbidden.Bottom - $panel.AutoScrollPosition.Y -le $reach) "@${pct}%: half height, the last check box can be scrolled to"
    Check ($client.Contains($abs)) "@${pct}%: half height, Add stays on the dialog"
    Check ([Math]::Abs($src.Width - $tgt.Width) -le 1 -and $tgt.Right -le $panel.ClientSize.Width) "@${pct}%: half height, columns still fit beside the scroll bar"
    Check ($rev -ne $null -and -not $rev.Bounds.IntersectsWith($src.Bounds) -and -not $rev.Bounds.IntersectsWith($tgt.Bounds)) "@${pct}%: half height, the swap button is still on neither head term (button $($rev.Left)-$($rev.Right), fields end $($src.Right) / start $($tgt.Left))"

    $dlg.Close(); $dlg.Dispose()
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
