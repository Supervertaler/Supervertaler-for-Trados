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
    [switch]$Pictures,
    # Exit 1 when any dialog is broken at the high DPI or cannot be built: the
    # mode a test runs in (tools\dpi_rare_dialogs_test.ps1).
    [switch]$Strict,
    # Also lay every dialog out at these scalings (percent, comma-separated),
    # simulated in a 96 DPI process: DialogScale and UiScale are told the factor
    # and every font in points is enlarged by it, as Windows would. Lets a 100%
    # or 125% screen check 250%. Dialogs that size themselves to the screen or
    # measure their own text are only checked at the real DPI ($selfSizing).
    [string]$Scales,
    [int]$Simulate
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

if (-not $Child) {
    Add-Type -AssemblyName System.Drawing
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
    # This process is not DPI-aware, so it sees 96: ask Windows for the real figure.
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $realPct = [int]($g.DpiX * 100 / 96); $g.Dispose()
    $highs = [ordered]@{}
    & $ps -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -DpiAware -Dll $Dll -Root (Join-Path $Root 'hi') -Out $hi @extra | Out-Null
    $highs["$realPct% real"] = $hi
    if ($Scales) { foreach ($pct in ($Scales -split ',' | ForEach-Object { [int]$_.Trim() })) {
        $f = Join-Path $Root "sim$pct.tsv"; Remove-Item -LiteralPath $f -ErrorAction SilentlyContinue
        & $ps -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Simulate $pct -Dll $Dll -Root (Join-Path $Root "sim$pct") -Out $f @extra | Out-Null
        $highs["$pct% simulated"] = $f
    } }
    foreach ($f in @($lo) + @($highs.Values)) { if (-not (Test-Path $f)) { Write-Host "FAIL a run gave no result (killed? see Protection history): $f"; exit 1 } }
    $low = @{}; foreach ($l in Get-Content $lo -Encoding UTF8) { $low[$l] = $true }
    $byDialog = [ordered]@{}
    foreach ($run in $highs.Keys) {
        foreach ($l in Get-Content $highs[$run] -Encoding UTF8) {
            $parts = $l -split "`t", 2
            if (-not $byDialog.Contains($parts[0])) { $byDialog[$parts[0]] = New-Object Collections.ArrayList }
            if ($parts[1] -like 'STATUS not built*') { [void]$byDialog[$parts[0]].Add($parts[1]) }
            elseif ($parts[1] -notlike 'STATUS*' -and -not $low.ContainsKey($l.Replace('@HI', '@LO'))) { [void]$byDialog[$parts[0]].Add($parts[1].Replace('@HI', "@$run")) }
        }
    }
    $broken = 0; $ok = 0; $notBuilt = 0
    foreach ($k in $byDialog.Keys) {
        $items = @($byDialog[$k])
        $status = ($items | Where-Object { $_ -like 'STATUS*' } | Select-Object -First 1) -join ''
        $issues = @($items | Where-Object { $_ -notlike 'STATUS*' })
        if ($status -like 'STATUS not built*') { $notBuilt++; Write-Host ("NOT BUILT  {0}  {1}" -f $k, $status.Substring(16)); continue }
        if ($issues.Count -eq 0) { $ok++; Write-Host ("ok         {0}" -f $k); continue }
        $broken++
        Write-Host ("BROKEN     {0}  ({1} problem(s) only at high DPI)" -f $k, $issues.Count)
        $issues | Select-Object -First $(if ($Only) { 1000 } else { 6 }) | ForEach-Object { Write-Host "             $_" }
    }
    Write-Host ""
    Write-Host "$ok ok, $broken broken only at high DPI, $notBuilt not built"
    if ($Strict -and ($broken -gt 0 -or $notBuilt -gt 0 -or $byDialog.Count -eq 0)) { exit 1 }
    exit 0
}

if ($DpiAware) {
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
}
$tag = if ($DpiAware -or $Simulate) { '@HI' } else { '@LO' }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
. (Join-Path $PSScriptRoot 'uncap_window.ps1')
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
$k = 1.0
# Measured at the real DPI only: the two popups size themselves to the screen,
# and WorkbenchChoiceDialog measures its own text while it is built, before the
# simulation enlarges the fonts.
$selfSizing = @('NumberPopupForm', 'TermLensPopupForm', 'WorkbenchChoiceDialog')
if ($Simulate) {
    $k = $Simulate / 100.0
    $hook = $plugin.GetType('Supervertaler.Trados.Core.DialogScale', $true).GetField('SimulatedFactor', $Any)
    if (-not $hook) {
        [IO.File]::WriteAllLines($Out, [string[]]@("(simulated $Simulate%)`tSTATUS not built: this build has no DialogScale.SimulatedFactor (simulation needs 213 or later)"), (New-Object Text.UTF8Encoding($false)))
        exit 0
    }
    $hook.SetValue($null, [single]$k)
    $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true).GetField('_systemScale', $Any).SetValue($null, [single]$k)
}
# What Windows does to a dialog at k x 96 DPI that a 96 DPI process does not: every
# font given in points comes out k times larger. Fonts set on a control itself are
# enlarged; the rest inherit them, as they would.
$ownFont = [Windows.Forms.Control].GetMethod('ShouldSerializeFont', $Any)
function Enlarge-Fonts($form) {
    $all = New-Object Collections.ArrayList; $queue = New-Object Collections.Queue; $queue.Enqueue($form)
    while ($queue.Count) { $c = $queue.Dequeue(); [void]$all.Add($c); foreach ($x in $c.Controls) { $queue.Enqueue($x) } }
    $set = @($all | Where-Object { $_ -eq $form -or $ownFont.Invoke($_, @()) })
    foreach ($c in $set) {
        $f = $c.Font
        if ($f.Unit -eq [Drawing.GraphicsUnit]::Pixel) { continue }
        $c.Font = New-Object Drawing.Font($f.FontFamily, [single]($f.Size * $k), $f.Style, $f.Unit)
    }
}

$lines = New-Object Collections.ArrayList
function Emit($dialog, $text) { [void]$lines.Add("$dialog`t$text") }

function DefaultFor([Type]$t) {
    if ($t -eq [string]) { return '' }
    if ($t.IsValueType) { return [Activator]::CreateInstance($t) }
    if ($t.IsArray) { return ,[Array]::CreateInstance($t.GetElementType(), 0) }
    if ($t.IsGenericType -and $t.GetGenericTypeDefinition().Name -like 'List*') { return ,[Activator]::CreateInstance($t) }
    if ($t.IsInterface -and $t.IsGenericType) {
        $arg = $t.GetGenericArguments()
        if ($arg.Count -eq 1) { return ,[Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($arg[0])) }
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
    # EverTM's "Edit in EverTM" for one unit with a few fields.
    'EverTmEditDialog' = { param($t)
        $c = [Activator]::CreateInstance($plugin.GetType('Supervertaler.Core.SuperVault.VaultCandidate', $true))
        $c.Id = '1'; $c.SourceRaw = 'Inbouwcontactdoos voor vloeren, wanden en tafelbladen.'; $c.TargetRaw = 'Built-in receptacle for floors, walls and tabletops.'
        $c.Variant = 'nl-NL>en-GB'; $c.Created = [DateTime]::UtcNow.AddDays(-3); $c.CreatedBy = 'PC\user'
        $f = $t.GetConstructors()[0].Invoke(@($c, 'nl-NL', 'en-GB'))
        # With a message that needs two lines: until 218 it was cut off at 250%.
        $t.GetField('_problem', $Any).GetValue($f).Text = 'Target: Formatting marker ' + ((1..24) -join ', ') + ' is missing: put the text back around it, or Cancel.'
        $f }
    # The built-in example project, as Help > Open example project shows it.
    'AutoPromptBusyForm' = { param($t)
        # A call that never answers: with one that does, the window closes itself.
        $script:busyCall = New-Object 'System.Threading.Tasks.TaskCompletionSource[string]'
        $work = [Func[Threading.Tasks.Task[string]]] { $script:busyCall.Task }
        $msg = 'Reading the segment to extract the term pair and its abbreviation' + [char]0x2026
        $t.GetConstructors()[0].Invoke(@($work, 'Add term with abbreviation', $msg)) }
    'ExampleProjectDialog' = { param($t)
        $data = $plugin.GetType('Supervertaler.Trados.Core.ExampleProject', $true).GetMethod('Load', $Any).Invoke($null, @())
        $t.GetConstructors($Any)[0].Invoke(@($data, 'Dutch', $true, 'English')) }
    # A read .sdltb/.ttb with two languages and three concepts.
    'ImportTermbaseDialog' = { param($t)
        $tb = [Activator]::CreateInstance($plugin.GetType('Supervertaler.Trados.Models.ImportedTermbase', $true))
        $tb.FilePath = 'C:\Temp\Acme electrical.sdltb'; $tb.Format = 'sdltb'; $tb.Name = 'Acme electrical'
        $lT = $plugin.GetType('Supervertaler.Trados.Models.ImportLanguage', $true)
        foreach ($l in @(@(1, 'Dutch'), @(2, 'English (United Kingdom)'))) { $x = [Activator]::CreateInstance($lT); $x.Id = $l[0]; $x.Name = $l[1]; $tb.Languages.Add($x) }
        $cT = $plugin.GetType('Supervertaler.Trados.Models.ImportConcept', $true)
        $i = 1
        foreach ($p in @(@('inbouwcontactdoos', 'built-in receptacle'), @('aardlekschakelaar', 'residual current device'), @('groepenkast', 'consumer unit'))) {
            $x = [Activator]::CreateInstance($cT); $x.ConceptId = $i++
            $d = New-Object 'System.Collections.Generic.Dictionary[int,System.Collections.Generic.List[string]]'
            $s1 = New-Object 'System.Collections.Generic.List[string]'; $s1.Add($p[0]); $d[1] = $s1
            $s2 = New-Object 'System.Collections.Generic.List[string]'; $s2.Add($p[1]); $d[2] = $s2
            $x.TermsByLanguageId = $d; $tb.Concepts.Add($x)
        }
        foreach ($f in @('Definition', 'Note', 'Domain')) { $tb.DiscoveredFields.Add($f) }
        $t.GetConstructors()[0].Invoke(@($tb, [string](Join-Path $Root 'sweep-import.db'))) }
    # A template with a name and nothing else, as Project templates > Edit opens it.
    'ProjectTemplateEditDialog' = { param($t)
        $tp = [Activator]::CreateInstance($plugin.GetType('Supervertaler.Trados.Core.TemplateProfile', $true))
        $tp.Name = 'Acme patents'; $tp.Path = [string](Join-Path $Root 'Acme patents.sdltpl'); $tp.CustomerName = 'Acme'
        $t.GetConstructors()[0].Invoke(@(,$tp)) }
    # The Ctrl-tap popup over an empty TermLens panel: the source words, no terms.
    'TermLensPopupForm' = { param($t)
        $ctl = [Activator]::CreateInstance($plugin.GetType('Supervertaler.Trados.Controls.TermLensControl', $true))
        $act = [Action[int]] { param($n) }
        $t.GetConstructors()[0].Invoke(@($ctl, 'De uitvinding heeft betrekking op een inbouwcontactdoos voor een vloer.', $act, $null)) }
    # Two files with unsegmented text, one with two hits.
    'UnsegmentedTextAlertForm' = { param($t)
        $rT = $plugin.GetType('Supervertaler.Trados.Core.UnsegmentedFileResult', $true); $hT = $plugin.GetType('Supervertaler.Trados.Core.UnsegmentedHit', $true)
        $list = [Activator]::CreateInstance(([Collections.Generic.List``1].MakeGenericType($rT)))
        foreach ($f in @(@('PROJ-001 claims.docx.sdlxliff', 2), @('PROJ-001 description.docx.sdlxliff', 1))) {
            $r = [Activator]::CreateInstance($rT); $r.FilePath = 'C:\Projects\PROJ-001\nl-NL\' + $f[0]; $r.Ok = $true; $r.Segments = 120; $r.ParagraphCount = 80; $r.HitCount = $f[1]
            for ($k = 0; $k -lt $f[1]; $k++) { $h = [Activator]::CreateInstance($hT); $h.FilePath = $r.FilePath; $h.ParagraphUnitId = "pu$k"; $h.Text = 'Figuur 3 toont een doorsnede van de inbouwcontactdoos volgens de uitvinding.'; $r.Hits.Add($h) }
            $list.Add($r)
        }
        $t.GetConstructors()[0].Invoke(@('doc', 'results', $list)) }
    # Three segments to add, as "Add segments to SuperMemory" shows them.
    'SuperMemoryAddSegmentsDialog' = { param($t)
        $sT = $plugin.GetType('Supervertaler.Trados.Core.ReferenceSegment', $true)
        $list = [Activator]::CreateInstance(([Collections.Generic.List``1].MakeGenericType($sT)))
        $pairs = @(@('Inbouwcontactdoos voor vloeren.', 'Built-in receptacle for floors.'), @('De deksel sluit waterdicht af.', 'The lid closes watertight.'), @('Figuur 1 toont een bovenaanzicht.', 'Figure 1 shows a top view.'))
        $n = 1
        foreach ($p in $pairs) {
            $s = [Activator]::CreateInstance($sT); $s.File = 'PROJ-001 description.docx'; $s.Number = "$n"; $s.Value = $n; $s.Confirmed = $true
            $src = $p[0]; $tgt = $p[1]
            $s.Source = New-Object 'System.Lazy[string]' ([Func[string]]{ $src }.GetNewClosure())
            $s.Target = New-Object 'System.Lazy[string]' ([Func[string]]{ $tgt }.GetNewClosure())
            $list.Add($s); $n++
        }
        $t.GetConstructors()[0].Invoke(@($list, '', 'PROJ-001 description.docx', 1, 'PROJ-001 description.docx', 3, 'Dutch', 'English', 'acme', 'PROJ-001')) }
    # The voice number popup over a short sentence, filled as ShowFor fills it (not shown at the cursor).
    'NumberPopupForm' = { param($t)
        $form = $t.GetConstructors($Any)[0].Invoke(@())
        $wT = $t.GetNestedType('Word', $Any)
        $plain = 'De uitvinding heeft betrekking op een inbouwcontactdoos voor een vloer.'
        $words = [Activator]::CreateInstance(([Collections.Generic.List``1].MakeGenericType($wT)))
        foreach ($m in [regex]::Matches($plain, '\w+')) { $w = [Activator]::CreateInstance($wT); $w.Text = $m.Value; $w.Start = $m.Index; $words.Add($w) }
        $tags = [Activator]::CreateInstance(([Collections.Generic.List``1].MakeGenericType($plugin.GetType('Supervertaler.Trados.Core.SegmentTagHandler+TagMark', $true))))
        $t.GetMethod('Populate', $Any).Invoke($form, @($true, 'Source words', $words, $plain, $tags)) | Out-Null
        $form }
    # Three Workbench TMs to choose from, one unticked last time.
    'WorkbenchChoiceDialog' = { param($t)
        $db = [string](Join-Path $Root 'sweep-workbench.db')
        $unticked = [System.Collections.Generic.List[string]]::new(); $unticked.Add('Old project TM')
        $t.GetConstructors()[0].Invoke([object[]]@($db, [System.Collections.Generic.IEnumerable[string]]$unticked)) }
}

foreach ($t in $types) {
    $name = $t.Name
    # Which dialog a hung run stopped at (one that opens a message box, say).
    try { [IO.File]::WriteAllText((Join-Path $Root "current.txt"), $name) } catch { }
    $form = $null
    if ($Simulate -and $selfSizing -contains $name) { continue }
    if ($Cases.ContainsKey($name)) {
        try { $form = & $Cases[$name] $t }
        catch { $err = $_.Exception; while ($err.InnerException) { $err = $err.InnerException }; $form = $null }
        if (-not $form) { Emit $name ("STATUS not built: hand-made case failed: " + $err.GetType().Name + ': ' + $err.Message.Split("`n")[0]); continue }
    }
    if (-not $form) { foreach ($ctor in ($t.GetConstructors($Any) | Where-Object { -not $_.IsStatic } | Sort-Object { $_.GetParameters().Count })) {
        try {
            # One slot per parameter, filled one by one: in @(... | ForEach-Object)
            # an empty list or array argument unrolls to nothing and the call
            # fails with "Parameter count mismatch".
            $ps2 = $ctor.GetParameters(); $a = New-Object 'object[]' $ps2.Count
            for ($i = 0; $i -lt $ps2.Count; $i++) { if ($ps2[$i].HasDefaultValue) { $a[$i] = $ps2[$i].DefaultValue } else { $v = DefaultFor $ps2[$i].ParameterType; $a[$i] = $v } }
            $form = $ctor.Invoke($a); break
        } catch { $err = $_.Exception; while ($err.InnerException) { $err = $err.InnerException }; $form = $null }
    } }
    if (-not $form) { Emit $name ("STATUS not built: " + ($(if ($err) { $err.GetType().Name + ': ' + $err.Message.Split("`n")[0] } else { 'no public constructor' }))); continue }
    try {
        $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
        $form.Location = New-Object Drawing.Point(-8000, -8000)
        $form.ShowInTaskbar = $false
        if ($Simulate) { Enlarge-Fonts $form }
        $form.Show(); [Windows.Forms.Application]::DoEvents(); $form.PerformLayout(); [Windows.Forms.Application]::DoEvents()
        # Fonts enlarged after the controls were made: let every panel lay out
        # again, deepest first, as it would have with the large fonts from the start.
        if ($Simulate) { for ($pass = 0; $pass -lt 2; $pass++) {
            $stack = New-Object Collections.ArrayList; $queue = New-Object Collections.Queue; $queue.Enqueue($form)
            while ($queue.Count) { $c = $queue.Dequeue(); [void]$stack.Add($c); foreach ($x in $c.Controls) { $queue.Enqueue($x) } }
            # A combo box keeps the height it was made with as its layout height;
            # made before the fonts grew, that is the 100% height. Real high DPI
            # makes it at the large font. Re-set it so the panel sees the new one.
            foreach ($c in $stack) { if ($c -is [Windows.Forms.ComboBox] -and $pass -eq 0) { $h = $c.Height; $c.Height = $h + 1; $c.Height = $h } }
            for ($i = $stack.Count - 1; $i -ge 0; $i--) { $stack[$i].PerformLayout() }
            [Windows.Forms.Application]::DoEvents()
        }; Uncap-Window $form }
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
                # In a panel that scrolls: past the area it scrolls over, so no
                # scrolling brings it into view.
                if ($parent -is [Windows.Forms.ScrollableControl] -and $parent.AutoScroll -and $c.Width -gt 0 -and $c.Height -gt 0) {
                    $dr = $parent.DisplayRectangle
                    if ([Math]::Max($c.Right - $dr.Right, $c.Bottom - $dr.Bottom) -gt 2) { Emit $name "$tag out of scrolling reach: $(Label $c)" }
                }
                # A label with AutoEllipsis is meant to shorten long text with "..." (a
                # folder path, say), so text longer than it is not a fault. The
                # simulated runs show longer paths (their data folder is in sim<pct>\).
                if (($c -is [Windows.Forms.Label] -or $c -is [Windows.Forms.ButtonBase]) -and $c.Text -and -not $c.AutoSize -and -not ($c -is [Windows.Forms.Label] -and $c.AutoEllipsis) -and $c.Width -gt 0) {
                    $pref = $c.GetPreferredSize((New-Object Drawing.Size($c.Width, 0)))
                    $one = $c.GetPreferredSize([Drawing.Size]::Empty)
                    $tooNarrow = ($c -is [Windows.Forms.ButtonBase]) -and $one.Width -gt $c.Width + 2
                    $tooShort = $pref.Height -gt $c.Height + 2
                    if ($tooNarrow -or $tooShort) { Emit $name "$tag text does not fit: $(Label $c)" }
                }
                # A panel that scrolls is excused from the checks above for what is
                # in it, but text should still wrap to its width: sideways scrolling
                # means something did not.
                if ($c -is [Windows.Forms.ScrollableControl] -and $c.AutoScroll -and $c.HorizontalScroll.Visible) { Emit $name "$tag scrolls sideways: $(Label $c)" }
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
            if ($Simulate) { $pct = "$Simulate-simulated" }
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
