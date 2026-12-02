# TermLens popup: the words selected in the editor are highlighted in the popup too (212).
#
# The popup builds its own chips, and until 212 it never got the docked panel's
# selection highlight. Checked against the BUILT plugin, outside Studio: the docked
# panel shows a segment, a selection is highlighted there, then a popup is opened
# for the same text and its words are compared one by one. Also the cases where
# nothing may be copied: the popup for a different text, no selection, a selection
# that is gone. How it looks with real term chips is checked in Studio.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\popup_selection_test.ps1
#   powershell ... -File tools\popup_selection_test.ps1 -Dll <one Supervertaler.Trados.dll>
#
# Studio 2022/2024 builds are 32-bit and run in 32-bit PowerShell; Studio 2026 in 64-bit.
# The data folder is pointed at a temporary folder first, so the real diagnostic log is
# never written.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-popup-selection-test"),
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)
if ($Root.Length -lt 10) { throw "Refusing to use $Root as the test root." }

function PowerShellFor([string]$dll) {
    if ($dll -like '*Studio19*') { Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
    else { Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
}

if (-not $Child) {
    $dlls = @()
    if ($Dll) { $dlls = @([IO.Path]::GetFullPath($Dll)) }
    else {
        foreach ($v in @('Studio17', 'Studio18', 'Studio19')) {
            $d = Join-Path $repo "src\Supervertaler.Trados\bin\$v\Debug\Supervertaler.Trados.dll"
            if (Test-Path -LiteralPath $d) { $dlls += $d }
        }
    }
    if ($dlls.Count -eq 0) { throw "No Debug build found; build first." }
    $total = 0; $failed = 0; $bad = $false
    foreach ($d in $dlls) {
        $sub = Join-Path $Root ([IO.Path]::GetFileName((Split-Path -Parent (Split-Path -Parent $d))))
        Write-Host "=== $d"
        $out = & (PowerShellFor $d) -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $d -Root $sub 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL no result for $d (killed? see Protection history)"; $bad = $true; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }
    Write-Host ""
    Write-Host "$total checks over $($dlls.Count) build(s), $failed failed"
    if ($failed -gt 0 -or $bad) { exit 1 }
    exit 0
}

# ── Child: one build ─────────────────────────────────────────────────────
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
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$Any = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T($name) { return $plugin.GetType($name, $true) }

$script:checks = 0; $script:fails = 0
function Check($ok, $label) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label"
}

try {
    if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $paths = T 'Supervertaler.Core.SupervertalerPaths'
    $paths.GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null

    $tlcT = T 'Supervertaler.Trados.Controls.TermLensControl'
    $popT = T 'Supervertaler.Trados.Controls.TermLensPopupForm'
    $wlT = T 'Supervertaler.Trados.Controls.WordLabel'
    $tbT = T 'Supervertaler.Trados.Controls.TermBlock'

    $text = 'Volgens een verdere uitvoeringsvorm omvat de inrichting perifere wanden die de afscherming dragen'
    $tlc = [Activator]::CreateInstance($tlcT)
    $tlc.Width = 900; $tlc.Height = 300
    $tlc.UpdateSegment($text)

    function Words($container) {
        $list = @()
        foreach ($c in $container.Controls) { if ($wlT.IsInstanceOfType($c) -or $tbT.IsInstanceOfType($c)) { $list += $c } }
        return ,$list
    }
    function Lit($c) { return [bool]$c.GetType().GetProperty('SelectionHighlighted').GetValue($c) }
    function TextOf($c) { if ($tbT.IsInstanceOfType($c)) { return $c.SourceText } else { return $c.Text } }
    function PanelOf($form) { return $popT.GetField('_flowPanel', $Any).GetValue($form) }
    function Popup($t) { return $popT.GetConstructors($Any)[0].Invoke(@($tlc, $t, [Action[int]] { param($i) }, $null)) }
    $dockPanel = $tlcT.GetField('_flowPanel', $Any).GetValue($tlc)

    $dock = Words $dockPanel
    Check ($dock.Count -ge 12) "the docked panel shows the segment as words ($($dock.Count))"

    # 1. A selection in the docked panel is copied word for word.
    $tlc.HighlightEditorSelection('perifere wanden', 0)
    $litDock = @($dock | Where-Object { Lit $_ } | ForEach-Object { TextOf $_ })
    Check (($litDock -join ' ') -eq 'perifere wanden') "docked panel: 'perifere wanden' lit ($($litDock -join ' | '))"
    $p = Popup $text
    $pw = Words (PanelOf $p)
    $litPop = @($pw | Where-Object { Lit $_ } | ForEach-Object { TextOf $_ })
    Check (($litPop -join ' ') -eq 'perifere wanden') "popup: the same two words lit ($($litPop -join ' | '))"
    $same = $true
    for ($i = 0; $i -lt [Math]::Min($dock.Count, $pw.Count); $i++) { if ((Lit $dock[$i]) -ne (Lit $pw[$i])) { $same = $false } }
    Check ($same -and $dock.Count -eq $pw.Count) "popup: every word lit exactly where the docked panel's is"

    # The band between the words is painted by the popup's own panel.
    $p.StartPosition = [Windows.Forms.FormStartPosition]::Manual; $p.Location = New-Object Drawing.Point(-3000, -3000)
    $p.Show(); [Windows.Forms.Application]::DoEvents()
    $bmp = New-Object Drawing.Bitmap($p.Width, $p.Height)
    $p.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
    $png = Join-Path $Root 'popup-selection.png'; $bmp.Save($png); $bmp.Dispose()
    $first = $pw | Where-Object { Lit $_ } | Select-Object -First 1
    $second = $pw | Where-Object { Lit $_ } | Select-Object -Skip 1 -First 1
    $panel = PanelOf $p
    $gapX = [int](($first.Right + $second.Left) / 2); $gapY = [int]($first.Top + $first.Height / 3)
    $pb = New-Object Drawing.Bitmap($panel.Width, $panel.Height)
    $panel.DrawToBitmap($pb, (New-Object Drawing.Rectangle(0, 0, $pb.Width, $pb.Height)))
    $px = $pb.GetPixel([Math]::Min($gapX, $pb.Width - 1), [Math]::Max(0, $gapY)); $pb.Dispose()
    Check ($second.Left -le $first.Right -or ($px.R -eq 255 -and $px.G -eq 249 -and $px.B -eq 176)) "popup: the gap between the two lit words is filled, one band (pixel $($px.R),$($px.G),$($px.B))"
    $p.Close(); $p.Dispose()

    # 2. A popup for a different text gets nothing (no anchor beats a wrong one).
    $p = Popup 'Een geheel andere zin met perifere wanden erin'
    $ws = Words (PanelOf $p)
    $lit = @($ws | Where-Object { Lit $_ })
    Check ($lit.Count -eq 0) "popup for a different text: nothing lit ($($lit.Count))"
    $p.Dispose()

    # 3. No selection: nothing lit.
    $tlc.ClearEditorSelectionHighlight()
    $p = Popup $text
    $ws = Words (PanelOf $p)
    $lit = @($ws | Where-Object { Lit $_ })
    Check ($lit.Count -eq 0) "no selection in the editor: nothing lit in the popup"
    $p.Dispose()

    # 4. A selection the panel cannot place (an inline tag, say): nothing lit there, nothing in the popup.
    $tlc.HighlightEditorSelection('woord dat er niet staat', 0)
    $p = Popup $text
    $ws = Words (PanelOf $p)
    $lit = @($ws | Where-Object { Lit $_ })
    Check ($lit.Count -eq 0) "a selection the panel cannot place: nothing lit in the popup"
    $p.Dispose()

    # 5. A popup with nothing but comments (empty text) still opens.
    $tlc.HighlightEditorSelection('perifere wanden', 0)
    $p = Popup ''
    Check ($p -ne $null) "a popup for empty text still opens (comments-only case)"
    $p.Dispose()

}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
