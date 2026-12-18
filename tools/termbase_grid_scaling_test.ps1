# The termbase list on Settings > Termbases at 100%, 125% and 250% (216).
#
# Until 216 its tick-box columns and the Terms column had fixed widths in pixels
# (80, 80, 90, 56, 56, 80) that nothing scaled, while the header text grew with
# Windows display scaling: at 250% the headers read "Re...", "W...", "Pro..." and
# "Te...", and a large count "13,...". The columns now size themselves to their
# header text, and Terms to its widest count (never less than a seven-digit one).
#
# Opens the Settings dialogue off-screen from the BUILT plugin, on a temporary
# data folder with made-up termbases (one with 1,234,567 terms, one with a long
# name), and checks at each scaling:
#   - every column is at least as wide as its header text needs;
#   - the Terms column fits its widest count and 1,234,567;
#   - Termbase is the widest column and Languages fits its text;
#   - the header tooltips are still there; sorting, ticking and filtering work;
#   - the strip above the list (label, filter box, buttons) lines up;
#   - the list still fills with 1,000 termbases as fast as before (timed).
#
# Scalings: a DPI-unaware process (96 DPI), a DPI-aware one (the main screen's real
# DPI) and, simulated in a 96 DPI process, -Scales (default 125,250): UiScale and
# DialogScale are told the factor and every font in points is enlarged by it, as
# Windows would. A simulated run is a layout check, not a pixel-exact picture.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\termbase_grid_scaling_test.ps1 [-Dll <path>] [-Scales 125,250]
# Pictures (termbase-grid-<scaling>.png) are saved into -Root.
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-termbase-grid-test"),
    [string]$Scales = '125,250',
    [switch]$Child,
    [switch]$DpiAware,
    [int]$Simulate
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)

if (-not $Child) {
    if (-not $Dll) {
        # The newest Studio 2026 build there is: build.sh makes Release, Visual Studio Debug.
        $built = @('Release', 'Debug') | ForEach-Object { Join-Path $repo "src\Supervertaler.Trados\bin\Studio19\$_\Supervertaler.Trados.dll" } | Where-Object { Test-Path -LiteralPath $_ }
        $Dll = $built | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
        if (-not $Dll) { throw "Build first (bash build.sh): no Supervertaler.Trados.dll under $repo\src\Supervertaler.Trados\bin\Studio19\Release or \Debug" }
    }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $runs = @(, @()) + @(, @('-DpiAware'))
    foreach ($pct in ($Scales -split ',' | Where-Object { $_.Trim() } | ForEach-Object { [int]$_.Trim() })) { $runs += , @('-Simulate', "$pct") }
    $total = 0; $failed = 0; $bad = $false
    foreach ($extra in $runs) {
        $a2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root) + $extra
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
[Windows.Forms.Application]::EnableVisualStyles()   # as Studio does: themed, DPI-sized tick boxes
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) })
$studio = if ($Dll -like '*Studio19*') { 'C:\Program Files\Trados\Trados Studio\Studio19' } elseif ($Dll -like '*Studio17*') { 'C:\Program Files (x86)\Trados\Trados Studio\Studio17' } else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }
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

# Made-up termbases. Raw SQL: 1,234,567 terms and 1,000 termbases in a second or two.
function Sql($db, [string[]]$statements) {
    $conn = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
    $conn.Open()
    try { foreach ($s in $statements) { $cmd = $conn.CreateCommand(); $cmd.CommandText = $s; [void]$cmd.ExecuteNonQuery(); $cmd.Dispose() } }
    finally { $conn.Close(); $conn.Dispose() }
}
function New-Db($db, [string[]]$statements) {
    if (Test-Path -LiteralPath $db) { return }
    $tmp = "$db.making"
    Remove-Item -LiteralPath $tmp, "$tmp-wal", "$tmp-shm" -ErrorAction SilentlyContinue
    $plugin.GetType('Supervertaler.Trados.Core.TermbaseReader', $true).GetMethod('CreateDatabase').Invoke($null, @([string]$tmp)) | Out-Null
    [void][Reflection.Assembly]::LoadFrom((Join-Path $pluginDir 'Microsoft.Data.Sqlite.dll'))
    Sql $tmp ($statements + 'PRAGMA wal_checkpoint(TRUNCATE);')
    [Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
    Remove-Item -LiteralPath "$tmp-wal", "$tmp-shm" -ErrorAction SilentlyContinue
    Move-Item -LiteralPath $tmp -Destination $db
}
$terms = "INSERT INTO termbase_terms (source_term, target_term, termbase_id) WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < {1}) SELECT 's' || x, 't' || x, '{0}' FROM c;"

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null

    $names = @('_scratch termbase for testing', 'Acme (PROJ-001)', 'Acme (PROJ-002 - Project AB1234)', 'annual reports (nl-en)',
        'Acme electrical engineering, patents and utility models, all clients, 2019 to 2026 (PROJ-003-BE-EP, PROJ-004-BE-EP, PROJ-005-BE-EP)',
        'Bicycle lamp (demo)', 'Globex (PROJ-010)', 'Globex (PROJ-011)', 'Initech main', 'Initech (PROJ-020-BE-WO)', 'Umbrella legal', 'Umbrella medical')
    $counts = @(301, 95, 14, 6, 18, 17, 1, 0, 1234567, 31, 13456, 7)
    $picture = Join-Path $Root 'picture.db'
    $st = @(); for ($i = 0; $i -lt $names.Count; $i++) {
        $pair = if ($i % 3 -eq 0) { "'English', 'Dutch'" } else { "'Dutch', 'English'" }
        $st += "INSERT INTO termbases (id, name, source_lang, target_lang) VALUES ($($i + 1), '$($names[$i])', $pair);"
        if ($counts[$i] -gt 0) { $st += ($terms -f ($i + 1), $counts[$i]) }
    }
    New-Db $picture $st
    $thousand = Join-Path $Root 'thousand.db'
    New-Db $thousand @("INSERT INTO termbases (name, source_lang, target_lang) WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 1000) SELECT 'Acme (PROJ-' || substr('0000' || x, -4) || ')', 'Dutch', 'English' FROM c;",
        "INSERT INTO termbase_terms (source_term, target_term, termbase_id) WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 20000) SELECT 's' || x, 't' || x, CAST(1 + (x * x) % 1000 AS TEXT) FROM c;")

    $k = 1.0
    if ($Simulate) {
        $k = $Simulate / 100.0
        $plugin.GetType('Supervertaler.Trados.Core.DialogScale', $true).GetField('SimulatedFactor', $Any).SetValue($null, [single]$k)
        $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true).GetField('_systemScale', $Any).SetValue($null, [single]$k)
        $tag = "$Simulate% simulated"
    } else {
        $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $k = $g.DpiX / 96; $g.Dispose()
        $tag = "$([int]($k * 100))%" + $(if ($DpiAware) { ' real' } else { '' })
    }
    function Px($n) { [int][Math]::Round($n * $k) }
    Write-Host "--- $tag"

    $svc = $plugin.GetType('Supervertaler.Trados.Settings.SettingsService', $true)
    $settings = $svc.GetProperty('Current').GetValue($null, $null)
    $settings.TermbasePath = [string]$picture
    $settings.SettingsFormWidth = 0; $settings.SettingsFormHeight = 0

    $formT = $plugin.GetType('Supervertaler.Trados.Settings.TermLensSettingsForm', $true)
    $form = $formT.GetConstructors()[0].Invoke(@($null, 1))
    $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
    $form.Location = New-Object Drawing.Point(-8000, -8000)
    $form.ShowInTaskbar = $false
    $form.MaximumSize = New-Object Drawing.Size(0, 0)
    $form.Size = New-Object Drawing.Size((Px 1000), (Px 780))   # the size of the dialogue in the report
    $grid = Field $form '_dgvTermbases'
    if ($Simulate) {
        # What Windows does at k x 96 DPI: every font in points comes out k times
        # larger, the grid's own header font included.
        $ownFont = [Windows.Forms.Control].GetMethod('ShouldSerializeFont', $Any)
        $all = New-Object Collections.ArrayList; $queue = New-Object Collections.Queue; $queue.Enqueue($form)
        while ($queue.Count) { $c = $queue.Dequeue(); [void]$all.Add($c); foreach ($x in $c.Controls) { $queue.Enqueue($x) } }
        function Bigger($f) { New-Object Drawing.Font($f.FontFamily, [single]($f.Size * $k), $f.Style, $f.Unit) }
        # A grid whose Font is set takes that font for its headers too, so the
        # header font is noted first and put back, enlarged, afterwards.
        $grids = @($all | Where-Object { $_ -is [Windows.Forms.DataGridView] })
        $headerFonts = @($grids | ForEach-Object { $_.ColumnHeadersDefaultCellStyle.Font })
        foreach ($c in @($all | Where-Object { $_ -eq $form -or $ownFont.Invoke($_, @()) })) { if ($c.Font.Unit -ne [Drawing.GraphicsUnit]::Pixel) { $c.Font = Bigger $c.Font } }
        for ($i = 0; $i -lt $grids.Count; $i++) {
            $c = $grids[$i]
            if ($headerFonts[$i]) { $c.ColumnHeadersDefaultCellStyle.Font = Bigger $headerFonts[$i] }
            $c.RowTemplate.Height = [int]($c.RowTemplate.Height * $k)
            foreach ($r in $c.Rows) { $r.Height = [int]($r.Height * $k) }
        }
    }
    $form.Show(); [Windows.Forms.Application]::DoEvents(); $form.PerformLayout(); [Windows.Forms.Application]::DoEvents()
    if ($Simulate) { for ($pass = 0; $pass -lt 2; $pass++) {
        foreach ($c in $all) { if ($c -is [Windows.Forms.ComboBox] -and $pass -eq 0) { $h = $c.Height; $c.Height = $h + 1; $c.Height = $h } }
        for ($i = $all.Count - 1; $i -ge 0; $i--) { $all[$i].PerformLayout() }
        [Windows.Forms.Application]::DoEvents()
    } }

    $hf = $grid.ColumnHeadersDefaultCellStyle.Font
    Write-Host "     grid font $($grid.Font.SizeInPoints) pt, header font $($hf.SizeInPoints) pt $($hf.Style), header height $($grid.ColumnHeadersHeight), row height $($grid.Rows[0].Height)"
    Check ($grid.Rows.Count -eq $names.Count) "@${tag}: the list shows the $($names.Count) made-up termbases ($($grid.Rows.Count))"

    # Every header readable: the column is as wide as its header text needs.
    $short = @()
    foreach ($col in $grid.Columns) {
        $need = $col.HeaderCell.PreferredSize.Width
        if ($col.Width -lt $need) { $short += "$($col.HeaderText) $($col.Width) < $need" }
    }
    Check ($short.Count -eq 0) "@${tag}: every header fits its column ($(if ($short.Count) { $short -join '; ' } else { ($grid.Columns | ForEach-Object { "$($_.HeaderText) $($_.Width)" }) -join ', ' }))"

    $terms2 = $grid.Columns['colTermCount']; $name = $grid.Columns['colName']; $lang = $grid.Columns['colLanguages']
    $widest = 0; $big = $null
    foreach ($r in $grid.Rows) { $w = $r.Cells[$terms2.Index].PreferredSize.Width; if ($w -gt $widest) { $widest = $w }; if ("$($r.Cells[$terms2.Index].Value)" -eq (1234567).ToString('N0')) { $big = $r } }
    Check ($big -ne $null -and $terms2.Width -ge $widest) "@${tag}: Terms fits 1,234,567 without an ellipsis (column $($terms2.Width), text needs $widest)"
    $langNeed = 0; foreach ($r in $grid.Rows) { $w = $r.Cells[$lang.Index].PreferredSize.Width; if ($w -gt $langNeed) { $langNeed = $w } }
    Check ($lang.Width -ge $langNeed) "@${tag}: Languages fits its text (column $($lang.Width), text needs $langNeed)"
    $others = @($grid.Columns | Where-Object { $_ -ne $name } | ForEach-Object { $_.Width } | Measure-Object -Maximum).Maximum
    Check ($name.Width -gt $others) "@${tag}: Termbase takes the remaining width and is the widest column ($($name.Width), next $others)"
    $sum = 0; foreach ($col in $grid.Columns) { $sum += $col.Width }
    Check ($sum -le $grid.ClientSize.Width -and -not ($grid.Controls | Where-Object { $_ -is [Windows.Forms.HScrollBar] -and $_.Visible })) "@${tag}: the columns fit the list, no sideways scrolling ($sum of $($grid.ClientSize.Width))"

    $tips = @('colRead', 'colWrite', 'colProject', 'colCS', 'colAi' | Where-Object { -not $grid.Columns[$_].ToolTipText })
    Check ($tips.Count -eq 0) "@${tag}: the five tick-box headers keep their tooltips"

    # Sort, tick, filter: as before.
    $grid.Sort($name, [ComponentModel.ListSortDirection]::Descending)
    $first = "$($grid.Rows[0].Cells[$name.Index].Value)"
    $grid.Sort($name, [ComponentModel.ListSortDirection]::Ascending)
    Check ($first -eq 'Umbrella medical' -and "$($grid.Rows[0].Cells[$name.Index].Value)" -eq '_scratch termbase for testing') "@${tag}: sorting by name works both ways"
    $cell = $grid.Rows[1].Cells[$grid.Columns['colWrite'].Index]
    $cell.Value = $true
    Check ($cell.Value -eq $true -and -not $cell.ReadOnly) "@${tag}: a Write box can be ticked"
    $cell.Value = $false
    $filter = Field $form '_txtTermbaseFilter'
    $filter.Text = 'globex'; [Windows.Forms.Application]::DoEvents()
    $shown = @($grid.Rows | Where-Object { $_.Visible }).Count
    $filter.Text = ''; [Windows.Forms.Application]::DoEvents()
    Check ($shown -eq 2 -and @($grid.Rows | Where-Object { $_.Visible }).Count -eq $names.Count) "@${tag}: the filter box shows 2 of $($names.Count) for 'globex' and all again when cleared ($shown)"

    # The strip above the list: label, filter box and buttons on one line.
    $label = Field $form '_lblTermbasesHeader'; $add = Field $form '_btnAddTermbase'
    function MidY($c) { $r = $c.RectangleToScreen($c.ClientRectangle); $r.Top + $r.Height / 2.0 }
    $dl = [Math]::Round(((MidY $label) - (MidY $filter)) / $k, 1); $db = [Math]::Round(((MidY $add) - (MidY $filter)) / $k, 1)
    Check ([Math]::Abs($dl) -le 3 -and [Math]::Abs($db) -le 3) "@${tag}: label, filter box and buttons are level (label $dl, buttons $db px at 100% from the box's middle)"
    $gap = ($filter.RectangleToScreen($filter.ClientRectangle).Left - $label.RectangleToScreen($label.ClientRectangle).Right) / $k
    # A simulated 250% can be capped by the screen: only a dialogue of the asked width is held to the box's width.
    $roomy = $form.Width -lt (Px 1000) -or $filter.Width -ge (Px 120)
    Check ($gap -ge 6 -and $gap -le 20 -and $roomy) "@${tag}: the filter box sits beside the label and has room ($([Math]::Round($gap, 1)) px gap at 100%, $($filter.Width) px wide, dialogue $($form.Width))"
    $host2 = $add.Parent
    Check ($host2.Width -ge $host2.PreferredSize.Width -and $add.Right -le $host2.ClientSize.Width) "@${tag}: all six buttons are fully shown"

    $form.Refresh(); [Windows.Forms.Application]::DoEvents()
    $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
    $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
    $png = Join-Path $Root ("termbase-grid-" + ($tag -replace '[% ]+', '-').Trim('-') + ".png"); $bmp.Save($png); $bmp.Dispose()
    Write-Host "     picture: $png ($($form.Width) x $($form.Height))"

    # Scale: 1,000 termbases, shown. Best of three, the first being the cold read.
    $fill = $formT.GetMethod('PopulateTermbaseList', $Any)
    $best = [double]::MaxValue; $times = @()
    for ($i = 0; $i -lt 3; $i++) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $fill.Invoke($form, @([string]$thousand)) | Out-Null
        [Windows.Forms.Application]::DoEvents()
        $sw.Stop(); $times += [int]$sw.ElapsedMilliseconds; if ($sw.ElapsedMilliseconds -lt $best) { $best = $sw.ElapsedMilliseconds }
    }
    # The same call without the list: reading the 1,000 termbases from the database.
    $readerT = $plugin.GetType('Supervertaler.Trados.Core.TermbaseReader', $true)
    $read = [double]::MaxValue
    for ($i = 0; $i -lt 3; $i++) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $rd = [Activator]::CreateInstance($readerT, @([string]$thousand)); [void]$rd.Open(); [void]$rd.GetTermbases(); $rd.Dispose()
        $sw.Stop(); if ($sw.ElapsedMilliseconds -lt $read) { $read = $sw.ElapsedMilliseconds }
    }
    $list = [int]($best - $read)
    # Measured 17 Dec 2026 with the dialogue open: 1.1-1.5 s for the list, before and
    # after the columns were made to fit (0.1 s when the dialogue is not shown yet).
    # The bound catches a column mode that measures every row again for each row added.
    Check ($grid.Rows.Count -eq 1000 -and $list -lt 3000) "@${tag}: 1,000 termbases: the list itself takes under 3 s ($list ms; whole fill $($times -join ', ') ms, of which reading the database $([int]$read) ms)"
    $short = @($grid.Columns | Where-Object { $_.Width -lt $_.HeaderCell.PreferredSize.Width })
    Check ($short.Count -eq 0) "@${tag}: with 1,000 termbases (and a scroll bar) every header still fits"

    $form.Close(); $form.Dispose()
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
