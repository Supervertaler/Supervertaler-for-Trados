# SuperSearch follows the screen's scaling (217).
#
# At 250% its rows, headers, status line and preview kept their 100% heights while the
# text grew, so everything was cut off. Builds the real control from the BUILT plugin in a
# window far off-screen, at this screen's real scaling and with 100%, 125%, 150%, 200% and
# 250% set by hand, and checks that every fixed height holds its text at that scaling.
# Pictures go to .dev\supersearch-scaling (gitignored).
#
# Scale: heights do not depend on the number of results; 5,000 rows are loaded once.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\supersearch_scaling_test.ps1 -Dll <path>
param([Parameter(Mandatory = $true)][string]$Dll)
$ErrorActionPreference = 'Stop'
Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[Native.Dpi]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$Dll = [IO.Path]::GetFullPath($Dll)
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
# Never the real data folder.
$data = Join-Path $env:TEMP 'sv-supersearch-scaling'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null

$T = $plugin.GetType('Supervertaler.Trados.Controls.SuperSearchControl', $true)
$ResT = $plugin.GetType('Supervertaler.Trados.Core.SearchResult', $true)
$scale = $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true).GetField('_systemScale', $Any)
$real = [single]$scale.GetValue($null)
$pictures = Join-Path (Split-Path -Parent $PSScriptRoot) '.dev\supersearch-scaling'
New-Item -ItemType Directory -Force -Path $pictures | Out-Null
$script:checks = 0; $script:fails = 0
function Check($ok, $label) { $script:checks++; if (-not $ok) { $script:fails++ }; Write-Host "$(if ($ok) {'PASS'} else {'FAIL'}) $label" }
function Field($o, $n) { $T.GetField($n, $Any).GetValue($o) }
function Results([int]$n) {
    $list = [Activator]::CreateInstance(([Collections.Generic.List``1]).MakeGenericType($ResT))
    for ($i = 1; $i -le $n; $i++) {
        $r = [Activator]::CreateInstance($ResT)
        $r.FileName = 'AquaLine AL-50 guide.docx'; $r.SegmentNumber = $i; $r.Status = 'Translated'
        $r.SourceText = 'Het toestel moet door een gekwalificeerde elektricien worden aangesloten.'
        $r.TargetText = 'The appliance must be connected by a qualified electrician.'
        $list.Add($r)
    }
    return , $list
}

foreach ($k in @(1.0, 1.25, 1.5, 2.0, 2.5, $real)) {
    $isReal = $k -eq $real
    $scale.SetValue($null, [single]$k)
    $tag = "$([int]($k * 100))%"
    $c = [Activator]::CreateInstance($T)
    $form = New-Object Windows.Forms.Form
    $form.AutoScaleMode = 'None'; $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point(-9000, -9000)
    $form.ShowInTaskbar = $false; $form.FormBorderStyle = 'None'
    $form.ClientSize = New-Object Drawing.Size(([int](660 * $k)), ([int](700 * $k)))
    $c.Dock = 'Fill'; $form.Controls.Add($c); $form.Show(); [Windows.Forms.Application]::DoEvents()
    $n = if ($isReal) { 5000 } else { 15 }
    $T.GetMethod('SetResults', $Any).Invoke($c, @(, (Results $n))) | Out-Null
    [Windows.Forms.Application]::DoEvents()

    $grid = Field $c '_grid'; $status = Field $c '_lblStatus'
    # The height a font needs at this scaling, whatever this process's own DPI is.
    function Need($font) { [Math]::Ceiling($font.GetHeight([single](96 * $k))) }
    $row = $grid.Rows[0].Height
    Check ($grid.Rows.Count -eq $n) "$tag results are listed ($($grid.Rows.Count))"
    Check ($row -ge (Need $grid.Font) + 4) "$tag a row holds its text ($row px, text $(Need $grid.Font))"
    Check ($grid.Rows[$n - 1].Height -eq $row) "$tag the last row is as high as the first"
    $hf = $grid.ColumnHeadersDefaultCellStyle.Font
    Check ($grid.ColumnHeadersHeight -ge (Need $hf) + 4) "$tag the headers hold their text ($($grid.ColumnHeadersHeight) px, text $(Need $hf))"
    Check ($status.Height -ge (Need $status.Font)) "$tag the status line holds its text ($($status.Height) px, text $(Need $status.Font))"
    foreach ($name in '_lblPreviewSource', '_lblPreviewTarget') {
        $l = Field $c $name
        Check ($l.Height -ge (Need $l.Font) + $l.Padding.Top) "$tag $name holds its text ($($l.Height) px, text $(Need $l.Font))"
    }
    $rtb = Field $c '_rtbPreviewSource'
    $first = $grid.Rows[0].Tag
    Check ($first.SourceText -and $rtb.Text -eq $first.SourceText -and (Field $c '_rtbPreviewTarget').Text -eq $first.TargetText) "$tag the preview shows the first result without a click"
    Check ($rtb.Height -ge 2 * (Need $rtb.Font)) "$tag the preview shows two lines ($($rtb.Height) px, line $(Need $rtb.Font))"
    if ($isReal) {
        # Bar: nothing overlaps, nothing outside. Only at the real scaling, where the text is the real size.
        $bar = Field $c '_searchPanel'
        $shown = @($bar.Controls | Where-Object { $_.Visible })
        $clash = @(); for ($i = 0; $i -lt $shown.Count; $i++) {
            if ($shown[$i].Right -gt $bar.Width -or $shown[$i].Bottom -gt $bar.Height -or $shown[$i].Left -lt 0) { $clash += "$($shown[$i].Text) outside" }
            for ($j = $i + 1; $j -lt $shown.Count; $j++) { if ($shown[$i].Bounds.IntersectsWith($shown[$j].Bounds)) { $clash += "$($shown[$i].Text) / $($shown[$j].Text)" } }
        }
        Check ($clash.Count -eq 0) "$tag real: the search bar's $($shown.Count) controls are clear of each other $($clash -join '; ')"
        $combo = Field $c '_cboMode'
        $w = [Windows.Forms.TextRenderer]::MeasureText('Project files', $combo.Font).Width + [Windows.Forms.SystemInformation]::VerticalScrollBarWidth
        Check ($combo.Width -ge $w) "$tag real: the scope list shows its longest name ($($combo.Width) px, needs $w)"
        $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
        $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
        $png = Join-Path $pictures "supersearch-$([int]($k * 100)).png"; $bmp.Save($png); $bmp.Dispose()
        Write-Host "     picture: $png"

        # The yellow highlight covers its word: read off the painted pixels of the third row (not selected).
        $T.GetField('_highlightSource', $Any).SetValue($c, 'toestel')
        $grid.Invalidate(); [Windows.Forms.Application]::DoEvents()
        $bmp = New-Object Drawing.Bitmap($grid.Width, $grid.Height)
        $grid.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
        $cell = $grid.GetCellDisplayRectangle(2, 2, $true)
        $edge = $cell.Top + [int](4 * $k)
        $yellow = @(for ($x = $cell.Left; $x -lt $cell.Right; $x++) { $p = $bmp.GetPixel($x, $edge); if ($p.R -gt 240 -and $p.G -gt 220 -and $p.B -lt 160) { $x } })
        $ink = @(for ($x = $cell.Left; $x -lt $cell.Right - 2; $x++) {
            for ($y = $cell.Top + 3; $y -lt $cell.Bottom - 3; $y++) { $p = $bmp.GetPixel($x, $y); if ($p.R -lt 130 -and $p.G -lt 130 -and $p.B -lt 130) { $x; break } } })
        $bmp.Save((Join-Path $pictures 'highlight.png')); $bmp.Dispose()
        Check ($yellow.Count -gt 0) "$tag real: the match is highlighted"
        if ($yellow.Count -gt 0) {
            $l = $yellow[0]; $r = $yellow[-1]
            $inside = @($ink | Where-Object { $_ -ge $l -and $_ -le $r })
            $near = [Math]::Ceiling(1.6 * $k)   # a letter's own side space
            Check (($inside[0] - $l) -le $near) "$tag real: the highlight starts at its word ($($inside[0] - $l) px before it, at most $near)"
            Check (($r - $inside[-1]) -le $near) "$tag real: the highlight ends at its word ($($r - $inside[-1]) px after it, at most $near)"
            $after = @($ink | Where-Object { $_ -gt $r })[0] - $r
            Check ($after -gt $near) "$tag real: no letter of the word is left outside (next ink $after px on)"
        }
    }
    $T.GetMethod('SetResults', $Any).Invoke($c, @(, (Results 0))) | Out-Null
    Check ($grid.Rows.Count -eq 0 -and $rtb.Text -eq '') "$tag a search without results empties the preview"
    $form.Close(); $form.Dispose()
}
$scale.SetValue($null, $real)
Write-Host "$($script:checks) checks, $($script:fails) failed"
if ($script:fails -gt 0) { exit 1 }
