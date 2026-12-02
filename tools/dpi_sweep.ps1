# Every dialog at 100% and at the screen's real scaling: what breaks only when scaled.
#
# Finds each Form in the built plugin, builds it with the simplest arguments its
# smallest constructor takes (empty text, empty lists, nulls), opens it off-screen
# and measures: controls outside the window, sibling controls overlapping, and
# buttons, labels, check boxes and radio buttons too small for their own text.
# Runs once in a DPI-unaware process (96 DPI) and once DPI-aware (the screen's
# real DPI; 240 on the ThinkPad), and reports per dialog what is wrong at the high
# setting that was not wrong at 96. A dialog that cannot be built this way is
# listed as "not built" - it needs a hand-made case, not a verdict.
#
# Data folder: pointed at a temporary folder first. Nothing is clicked.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\dpi_sweep.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-dpi-sweep"),
    [switch]$Child,
    [switch]$DpiAware,
    [string]$Out,
    # Only these dialogs (type names, comma-separated), every problem listed.
    [string]$Only,
    # Save a picture of each dialog at each DPI into the -Root folder.
    [switch]$Pictures
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

if (-not $Child) {
    if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Debug\Supervertaler.Trados.dll' }
    $Dll = [IO.Path]::GetFullPath($Dll)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $lo = Join-Path $Root 'low.tsv'; $hi = Join-Path $Root 'high.tsv'
    Remove-Item -LiteralPath $lo, $hi -ErrorAction SilentlyContinue
    $extra = @()
    if ($Only) { $extra += @('-Only', $Only) }
    if ($Pictures) { $extra += '-Pictures' }
    & $ps -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $Dll -Root (Join-Path $Root 'lo') -Out $lo @extra | Out-Null
    & $ps -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -DpiAware -Dll $Dll -Root (Join-Path $Root 'hi') -Out $hi @extra | Out-Null
    if (-not (Test-Path $lo) -or -not (Test-Path $hi)) { Write-Host "FAIL a run gave no result (killed? see Protection history)"; exit 1 }
    $low = @{}; foreach ($l in Get-Content $lo -Encoding UTF8) { $low[$l] = $true }
    $byDialog = [ordered]@{}
    foreach ($l in Get-Content $hi -Encoding UTF8) {
        $parts = $l -split "`t", 2
        if (-not $byDialog.Contains($parts[0])) { $byDialog[$parts[0]] = New-Object Collections.ArrayList }
        if ($parts[1] -like 'STATUS*' -or -not $low.ContainsKey($l.Replace('@HI', '@LO'))) { [void]$byDialog[$parts[0]].Add($parts[1]) }
    }
    $broken = 0; $ok = 0; $notBuilt = 0
    foreach ($k in $byDialog.Keys) {
        $items = @($byDialog[$k])
        $status = ($items | Where-Object { $_ -like 'STATUS*' }) -join ''
        $issues = @($items | Where-Object { $_ -notlike 'STATUS*' })
        if ($status -like 'STATUS not built*') { $notBuilt++; Write-Host ("NOT BUILT  {0}  {1}" -f $k, $status.Substring(16)); continue }
        if ($issues.Count -eq 0) { $ok++; Write-Host ("ok         {0}" -f $k); continue }
        $broken++
        Write-Host ("BROKEN     {0}  ({1} problem(s) only at high DPI)" -f $k, $issues.Count)
        $issues | Select-Object -First $(if ($Only) { 1000 } else { 6 }) | ForEach-Object { Write-Host "             $_" }
    }
    Write-Host ""
    Write-Host "$ok ok, $broken broken only at high DPI, $notBuilt not built"
    exit 0
}

if ($DpiAware) {
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
}
$tag = if ($DpiAware) { '@HI' } else { '@LO' }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
# A dialog built with empty arguments can throw from a timer or Load handler. Left to
# WinForms that pops up ".NET Framework: unhandled exception" on the user's screen
# (it did, 2 Dec 2026). Swallow it here: the sweep reports layout, not behaviour.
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
New-Item -ItemType Directory -Force -Path $Root | Out-Null
$plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null
try { $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true).GetMethod('SeedSystemScale').Invoke($null, @()) | Out-Null } catch { }

$lines = New-Object Collections.ArrayList
function Emit($dialog, $text) { [void]$lines.Add("$dialog`t$text") }

function DefaultFor([Type]$t) {
    if ($t -eq [string]) { return '' }
    if ($t.IsValueType) { return [Activator]::CreateInstance($t) }
    if ($t.IsArray) { return [Array]::CreateInstance($t.GetElementType(), 0) }
    if ($t.IsGenericType -and $t.GetGenericTypeDefinition().Name -like 'List*') { return [Activator]::CreateInstance($t) }
    if ($t.IsInterface -and $t.IsGenericType) {
        $arg = $t.GetGenericArguments()
        if ($arg.Count -eq 1) { return [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($arg[0])) }
    }
    return $null
}

function Label($c) { "$($c.GetType().Name) '$((($c.Text -replace '\s+', ' ')).Substring(0, [Math]::Min(40, ($c.Text -replace '\s+', ' ').Length)))'" }

$types = $plugin.GetTypes() | Where-Object { [Windows.Forms.Form].IsAssignableFrom($_) -and -not $_.IsAbstract -and -not $_.IsNested } | Sort-Object Name
if ($Only) { $want = @($Only -split ',' | ForEach-Object { $_.Trim() }); $types = @($types | Where-Object { $want -contains $_.Name }) }
# Hand-made cases: dialogs that need real objects to build, or that build with
# empty arguments but then lay out nothing worth measuring. Each returns the form.
$Cases = @{
    'SuperVaultDialog' = { param($t)
        $lib = $plugin.GetType('Supervertaler.Core.SuperVault.VaultLibrary', $true).GetMethod('For').Invoke($null, @([string](Join-Path $Root 'evertm')))
        $t.GetConstructors($Any)[0].Invoke(@($lib, $false)) }
    'RemovedTranslationsDialog' = { param($t)
        $lib = $plugin.GetType('Supervertaler.Core.SuperVault.VaultLibrary', $true).GetMethod('For').Invoke($null, @([string](Join-Path $Root 'evertm')))
        $t.GetConstructors($Any)[0].Invoke(@($lib)) }
    # A real bank file: with none (or one outside a bank), Load shows "Could not open this file" off-screen and the sweep hangs.
    'BankFileEditorDialog' = { param($t)
        $bank = Join-Path (Join-Path $Root 'memory-banks') 'acme'; New-Item -ItemType Directory -Force -Path $bank | Out-Null
        $md = [string](Join-Path $bank 'style.md')
        [IO.File]::WriteAllText($md, "# Acme style`r`n`r`n- Use British spelling.`r`n- Keep claims literal.`r`n")
        $t.GetConstructors()[0].Invoke(@($md, 'acme', $true)) }
    # Alt+P with three matches, one of them with synonyms (opens expanded).
    'TermPickerDialog' = { param($t)
        $mT = $plugin.GetType('Supervertaler.Core.Models.TermPickerMatch', $true)
        $eT = $plugin.GetType('Supervertaler.Core.Models.TermEntry', $true)
        $list = [Activator]::CreateInstance(([Collections.Generic.List``1].MakeGenericType($mT)))
        $rows = @(@('inbouwcontactdoos', 'built-in socket outlet', 'flush-mounted socket'), @('aardlekschakelaar', 'residual current device', $null), @('groepenkast', 'consumer unit', 'distribution board'))
        $i = 1
        foreach ($r in $rows) {
            $m = [Activator]::CreateInstance($mT); $m.Index = $i; $m.SourceText = $r[0]; $m.MatchedSourceText = $r[0]
            foreach ($tgt in @($r[1], $r[2]) | Where-Object { $_ }) {
                $e = [Activator]::CreateInstance($eT); $e.Id = $i * 10 + $m.AllEntries.Count; $e.SourceTerm = $r[0]; $e.TargetTerm = $tgt; $e.TermbaseName = 'Acme electrical'
                $m.AllEntries.Add($e); if (-not $m.PrimaryEntry) { $m.PrimaryEntry = $e }
            }
            $list.Add($m); $i++
        }
        $t.GetConstructors()[0].Invoke([object[]]@(,$list)) }
    # A real (temporary) termbase with a few terms, as Settings > Termbases > Edit opens it.
    'TermbaseEditorDialog' = { param($t)
        $rT = $plugin.GetType('Supervertaler.Trados.Core.TermbaseReader', $true)
        $db = [string](Join-Path $Root 'sweep-termbase.db')
        Remove-Item -LiteralPath $db -ErrorAction SilentlyContinue
        $rT.GetMethod('CreateDatabase').Invoke($null, @([string]$db)) | Out-Null
        $id = $rT.GetMethod('CreateTermbase').Invoke($null, @([string]$db, 'Acme electrical', 'Dutch', 'English'))
        $ins = $rT.GetMethod('InsertTerm')
        foreach ($p in @(@('inbouwcontactdoos', 'built-in socket outlet'), @('aardlekschakelaar', 'residual current device'), @('groepenkast', 'consumer unit'))) {
            $a = @($ins.GetParameters() | ForEach-Object { if ($_.HasDefaultValue) { $_.DefaultValue } else { $null } })
            $a[0] = $db; $a[1] = [long]$id; $a[2] = $p[0]; $a[3] = $p[1]; $a[4] = 'Dutch'; $a[5] = 'English'
            $ins.Invoke($null, $a) | Out-Null
        }
        $iT = $plugin.GetType('Supervertaler.Core.Models.TermbaseInfo', $true)
        $info = [Activator]::CreateInstance($iT); $info.Id = [long]$id; $info.Name = 'Acme electrical'; $info.SourceLang = 'Dutch'; $info.TargetLang = 'English'
        $t.GetConstructors()[0].Invoke(@([string]$db, $info)) }
}

foreach ($t in $types) {
    $name = $t.Name
    # Which dialog a hung run stopped at (one that opens a message box, say).
    try { [IO.File]::WriteAllText((Join-Path $Root "current.txt"), $name) } catch { }
    $form = $null
    if ($Cases.ContainsKey($name)) {
        try { $form = & $Cases[$name] $t }
        catch { $err = $_.Exception; while ($err.InnerException) { $err = $err.InnerException }; $form = $null }
        if (-not $form) { Emit $name ("STATUS not built: hand-made case failed: " + $err.GetType().Name + ': ' + $err.Message.Split("`n")[0]); continue }
    }
    if (-not $form) { foreach ($ctor in ($t.GetConstructors() | Sort-Object { $_.GetParameters().Count })) {
        try {
            $a = @($ctor.GetParameters() | ForEach-Object { if ($_.HasDefaultValue) { $_.DefaultValue } else { DefaultFor $_.ParameterType } })
            $form = $ctor.Invoke($a); break
        } catch { $err = $_.Exception; while ($err.InnerException) { $err = $err.InnerException }; $form = $null }
    } }
    if (-not $form) { Emit $name ("STATUS not built: " + ($(if ($err) { $err.GetType().Name + ': ' + $err.Message.Split("`n")[0] } else { 'no public constructor' }))); continue }
    try {
        $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
        $form.Location = New-Object Drawing.Point(-8000, -8000)
        $form.ShowInTaskbar = $false
        $form.Show(); [Windows.Forms.Application]::DoEvents(); $form.PerformLayout(); [Windows.Forms.Application]::DoEvents()
        Emit $name "STATUS built"
        $client = $form.ClientRectangle

        function Check-Children($parent, [Drawing.Point]$origin, [bool]$scrolls) {
            $kids = @($parent.Controls | Where-Object { $_.Visible })
            foreach ($c in $kids) {
                $abs = New-Object Drawing.Rectangle(($origin.X + $c.Left), ($origin.Y + $c.Top), $c.Width, $c.Height)
                if (-not $scrolls -and $c.Width -gt 0 -and $c.Height -gt 0 -and -not $client.Contains($abs)) {
                    $over = [Math]::Max($abs.Right - $client.Right, $abs.Bottom - $client.Bottom)
                    if ($over -gt 2) { Emit $name "$tag outside the window: $(Label $c)" }
                }
                # Inside the window but clipped by the panel it sits in (a button
                # taller than its fixed-height button row, say).
                if (-not $scrolls -and $parent -isnot [Windows.Forms.Form] -and $c.Width -gt 0 -and $c.Height -gt 0) {
                    $pc = $parent.ClientRectangle
                    $cut = [Math]::Max($c.Right - $pc.Right, $c.Bottom - $pc.Bottom)
                    if ($cut -gt 2) { Emit $name "$tag cut off by its container: $(Label $c)" }
                }
                if (($c -is [Windows.Forms.Label] -or $c -is [Windows.Forms.ButtonBase]) -and $c.Text -and -not $c.AutoSize -and $c.Width -gt 0) {
                    $pref = $c.GetPreferredSize((New-Object Drawing.Size($c.Width, 0)))
                    $one = $c.GetPreferredSize([Drawing.Size]::Empty)
                    $tooNarrow = ($c -is [Windows.Forms.ButtonBase]) -and $one.Width -gt $c.Width + 2
                    $tooShort = $pref.Height -gt $c.Height + 2
                    if ($tooNarrow -or $tooShort) { Emit $name "$tag text does not fit: $(Label $c)" }
                }
                $childScrolls = $scrolls -or ($c -is [Windows.Forms.ScrollableControl] -and $c.AutoScroll) -or ($c -is [Windows.Forms.TabControl]) -or ($c -is [Windows.Forms.SplitContainer])
                if (-not ($c -is [Windows.Forms.DataGridView] -or $c -is [Windows.Forms.TextBoxBase] -or $c -is [Windows.Forms.ListView] -or $c -is [Windows.Forms.TreeView] -or $c -is [Windows.Forms.ComboBox] -or $c -is [Windows.Forms.WebBrowser])) {
                    Check-Children $c (New-Object Drawing.Point($abs.X, $abs.Y)) $childScrolls
                }
            }
            if ($parent -is [Windows.Forms.TabControl] -or $parent -is [Windows.Forms.SplitContainer]) { return }
            for ($i = 0; $i -lt $kids.Count; $i++) { for ($j = $i + 1; $j -lt $kids.Count; $j++) {
                $a = $kids[$i]; $b = $kids[$j]
                if ($a.Dock -ne 'None' -or $b.Dock -ne 'None') { continue }
                $x = [Drawing.Rectangle]::Intersect($a.Bounds, $b.Bounds)
                if ($x.Width -gt 2 -and $x.Height -gt 2) { Emit $name "$tag overlap: $(Label $a) and $(Label $b)" }
            } }
        }
        Check-Children $form (New-Object Drawing.Point(0, 0)) ([bool]$form.AutoScroll)
        # Enter, Esc and the first focus must be the same at both settings.
        $keyText = { param($b) if ($b -is [Windows.Forms.Control]) { if ($b -is [Windows.Forms.TextBoxBase]) { $b.GetType().Name } else { ($b.Text -replace '\s+', ' ') } } elseif ($b) { $b.GetType().Name } else { '(none)' } }
        Emit $name ("$tag keys: Enter=" + (& $keyText $form.AcceptButton) + ", Esc=" + (& $keyText $form.CancelButton) + ", focus=" + (& $keyText $form.ActiveControl))
        if ($Pictures) {
            $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $pct = [int]($g.DpiX * 100 / 96); $g.Dispose()
            $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
            $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
            $bmp.Save((Join-Path (Split-Path -Parent $Root) "$name-$pct.png")); $bmp.Dispose()
        }
    } catch {
        $e2 = $_.Exception; while ($e2.InnerException) { $e2 = $e2.InnerException }
        Emit $name ("STATUS not built: shown but failed: " + $e2.GetType().Name + ': ' + $e2.Message.Split("`n")[0])
    } finally {
        try { $form.Close(); $form.Dispose() } catch { }
    }
}
[IO.File]::WriteAllLines($Out, [string[]]$lines, (New-Object Text.UTF8Encoding($false)))
