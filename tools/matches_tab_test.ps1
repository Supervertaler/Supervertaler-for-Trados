# The Matches tab of the Supervertaler Assistant (217).
#
# "TermLens and EverTM Matches, on a Matches tab"
# (Settings > General > Supervertaler Assistant pane; on for a new install, offered once to an existing one) moves the one TermLens panel and the one
# EverTM Matches control into a first tab of the Assistant, with the segment's comments in
# a third box below them. This test builds the real controls from the BUILT plugin, in
# windows placed far off-screen (never on screen, no taskbar entry), on a temporary data
# folder, and checks:
#
#  A  the layout rules (order and shares) without any window: defaults, every kind of
#     damaged saved layout, moving, resizing, the minimum share, a comma-decimal locale;
#  B  setting off: nothing moves, the Assistant has its four tabs with Chat first, the
#     panes get their own controls, the comment strip stays at the bottom of TermLens;
#  C  setting on, with a licence: the panes get a note, Matches is the first tab,
#     TermLens works while its tab has never been shown (numbered terms for Alt+digit,
#     the matches for the popup and TermPicker, the terms for the AI), EverTM Matches is
#     "not visible" on a hidden tab and told when the tab is shown, the comments box
#     folds and reopens at the share it had, a moved box and a dragged divider are saved
#     and come back in a new session, the last tab is remembered;
#  D  setting on, no licence: nothing moves;
#  E  failure paths: a damaged saved layout gives the default layout; a tab that cannot
#     be built gives every control back to its own pane;
#  F  on for a new install, off for an existing one (and for an unreadable settings file);
#  G  the one-time offer to an existing user: shown once, recorded first, not to someone who has the tab on
#     or no licence, Turn it on saves the setting; its dialogue off-screen, with a picture;
#  S  the tab at 100%, 125% and 250% (simulated in a 96 DPI process) and at the main
#     screen's real scaling: title bars whole, boxes in proportion, nothing overlapping.
#     Pictures are saved into -Pictures (default .dev\matches-tab, which is gitignored).
#
# What it cannot check: anything that needs Trados Studio itself (the panes' Initialize,
# Studio hiding and showing the Assistant pane, Translation Results). See the hand-over.
#
# Scale: the tab has three boxes whatever the document's size; nothing here grows.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\matches_tab_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-matches-tab-test"),
    [string]$Pictures,
    [string]$Case,
    [switch]$DpiAware,
    [int]$Simulate
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)
if (-not $Pictures) { $Pictures = Join-Path $repo '.dev\matches-tab' }

if (-not $Case) {
    if (-not $Dll) {
        $built = @('Release', 'Debug') | ForEach-Object { Join-Path $repo "src\Supervertaler.Trados\bin\Studio19\$_\Supervertaler.Trados.dll" } | Where-Object { Test-Path -LiteralPath $_ }
        $Dll = $built | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
        if (-not $Dll) { throw "Build first (bash build.sh): no Supervertaler.Trados.dll under $repo\src\Supervertaler.Trados\bin\Studio19" }
    }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $Dll = [IO.Path]::GetFullPath($Dll)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Root, $Pictures | Out-Null
    $runs = @(
        @('-Case', 'rules'), @('-Case', 'off'), @('-Case', 'on'), @('-Case', 'nolicence'), @('-Case', 'failures'),
        @('-Case', 'defaults'), @('-Case', 'upgraded'), @('-Case', 'offer-choices'), @('-Case', 'nolicence-offer'),
        @('-Case', 'offerdialog', '-Simulate', '100'), @('-Case', 'offerdialog', '-Simulate', '125'), @('-Case', 'offerdialog', '-Simulate', '250'), @('-Case', 'offerdialog', '-DpiAware'),
        @('-Case', 'scale', '-Simulate', '100'), @('-Case', 'scale', '-Simulate', '125'), @('-Case', 'scale', '-Simulate', '250'),
        @('-Case', 'scale', '-DpiAware')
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
function T($name) { $plugin.GetType($name, $true) }
function Field($obj, $name) {
    $t = $obj.GetType()
    while ($t) { $f = $t.GetField($name, $Any); if ($f) { return $f.GetValue($obj) }; $t = $t.BaseType }
    throw "no field $name"
}
function Call($obj, $name, $callArgs = @()) {
    $t = $obj.GetType()
    while ($t) { $m = $t.GetMethods($Any) | Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $callArgs.Count } | Select-Object -First 1; if ($m) { return $m.Invoke($obj, $callArgs) }; $t = $t.BaseType }
    throw "no method $name"
}
function Static($type, $name, $callArgs = @()) {
    $m = $type.GetMethods($Any) | Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $callArgs.Count } | Select-Object -First 1
    if (-not $m) { throw "no method $name" }
    return $m.Invoke($null, $callArgs)
}
function Prop($obj, $name) { $obj.GetType().GetProperty($name, $Any).GetValue($obj, $null) }
function Pump { [Windows.Forms.Application]::DoEvents() }

$LayoutT = T 'Supervertaler.Trados.Core.MatchesTabLayout'
$MatchesT = T 'Supervertaler.Trados.Core.MatchesTab'
$TabT = T 'Supervertaler.Trados.Controls.MatchesTabControl'
$AssistantT = T 'Supervertaler.Trados.Controls.AiAssistantControl'
$TermLensT = T 'Supervertaler.Trados.Controls.TermLensControl'
$PanelT = T 'Supervertaler.Trados.Controls.MainPanelControl'
$EverTmT = T 'Supervertaler.Trados.Controls.EverTmMatchesControl'
$SvcT = T 'Supervertaler.Trados.Settings.SettingsService'
$LicT = T 'Supervertaler.Trados.Licensing.LicenseManager'
$CommentT = T 'Supervertaler.Trados.Core.SegmentComment'
$EntryT = T 'Supervertaler.Core.Models.TermEntry'
$UiT = T 'Supervertaler.Trados.Core.UiScale'

function Use-DataRoot([string]$name, [bool]$licence) {
    $data = Join-Path $Root $name
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    (T 'Supervertaler.Core.SupervertalerPaths').GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    if ($licence) {
        # A made-up activated licence in THIS temporary folder only, as bridge_startup_test.ps1 writes it:
        # no server knows the key, and nothing here contacts the licence server.
        $lic = Join-Path $data 'licence'; New-Item -ItemType Directory -Force -Path $lic | Out-Null
        $ms = [long]([DateTime]::UtcNow - [DateTime]'1970-01-01').TotalMilliseconds
        [IO.File]::WriteAllText((Join-Path $lic 'licence.json'), '{"licenseKey":"TEST-KEY-NOT-REAL","instanceId":"test-instance","status":"active","lastValidatedAt":"\/Date(' + $ms + ')\/"}')
    }
    return $data
}
function Settings { $SvcT.GetProperty('Current').GetValue($null, $null) }
function Reload-Settings { $SvcT.GetMethod('Reload', $Any).Invoke($null, @()) | Out-Null; Settings }
function Update-Settings([scriptblock]$change) {
    $d = $change -as ([Action``1]).MakeGenericType((Settings).GetType())
    $SvcT.GetMethod('Update', $Any).Invoke($null, @($d)) | Out-Null
}
# What a pane hands Studio as its content (MatchesTab.PaneContent): its own control, or the note.
function Pane-Content($type, [string]$name, $control) {
    $d = { $control }.GetNewClosure() -as ([Func``1]).MakeGenericType($type)
    return , $MatchesT.GetMethod('PaneContent', $Any).MakeGenericMethod($type).Invoke($null, @($name, $d))
}
function Licensed { [bool](Prop ($LicT.GetProperty('Instance', $Any).GetValue($null, $null)) 'HasAssistantAccess') }
function Active { [bool]$MatchesT.GetProperty('Active', $Any).GetValue($null, $null) }
function SettingsPath { [string](T 'Supervertaler.Trados.Settings.UserDataPath').GetProperty('SettingsFilePath', $Any).GetValue($null, $null) }
# A settings file as an older version left it, written before the settings are first read.
function Write-SettingsFile([string]$json) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent (SettingsPath)) | Out-Null
    [IO.File]::WriteAllText((SettingsPath), $json)
}
function TakeOffer { [int](Static $MatchesT 'TakeOffer') }
$OfferT = $MatchesT.GetNestedType('Offer', $Any)
function Offer([int]$n) { [Enum]::ToObject($OfferT, $n) }
function AcceptOffer([int]$n) { [bool]$MatchesT.GetMethod('AcceptOffer', $Any).Invoke($null, @((Offer $n))) }
function OfferDialog([int]$n) { $MatchesT.GetMethod('CreateOfferDialog', $Any).Invoke($null, @((Offer $n))) }
function MarkSeen([string]$id) { (T 'Supervertaler.Trados.Settings.AnnouncementState').GetMethod('MarkShown', $Any).Invoke($null, @($id)) | Out-Null }
function OfferRecorded { [bool]((T 'Supervertaler.Trados.Settings.AnnouncementState').GetMethod('HasBeenShown', $Any).Invoke($null, @([string]$MatchesT.GetField('OfferId', $Any).GetValue($null)))) }

function New-OffscreenForm([int]$w, [int]$h) {
    $form = New-Object Windows.Forms.Form
    $form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::None
    $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
    $form.Location = New-Object Drawing.Point(-9000, -9000)
    $form.ShowInTaskbar = $false
    $form.FormBorderStyle = [Windows.Forms.FormBorderStyle]::None
    $form.ClientSize = New-Object Drawing.Size($w, $h)
    return $form
}
function New-Comment([string]$text, [string]$on, [string]$author, $severity) {
    $c = [Activator]::CreateInstance($CommentT)
    $c.SegmentKey = 'pu1:7'; $c.Text = $text; $c.Author = $author; $c.Date = [DateTime]'2026-12-18 10:00'
    if ($on) { $c.IsRange = $true; $c.On = $on }
    $c.Severity = $severity
    return $c
}
function Comment-List($items) {
    $list = [Activator]::CreateInstance(([Collections.Generic.List``1]).MakeGenericType($CommentT))
    foreach ($i in $items) { [void]$list.Add($i) }
    return , $list
}
function Sample-Comments {
    $sev = [Sdl.FileTypeSupport.Framework.NativeApi.Severity]
    Comment-List @(
        (New-Comment "The source says 'boutgat', probably a typo for 'boorgat'." $null 'translator' $sev::Low),
        (New-Comment 'Client wants the thread size written without the non-breaking spaces here, see the PROJ-001 style guide.' 'M8 x 20 mm' 'Acme reviewer' $sev::High))
}
# A made-up termbase in the temporary data folder, read into TermLens the way the plugin reads one
# (ReadTermbase on a database file, then SwapInTermbase).
function Load-Terms($termLens, [string]$data, $pairs) {
    $db = Join-Path $data ("terms-" + [Guid]::NewGuid().ToString('N') + ".db")
    (T 'Supervertaler.Trados.Core.TermbaseReader').GetMethod('CreateDatabase').Invoke($null, @([string]$db)) | Out-Null
    [void][Reflection.Assembly]::LoadFrom((Join-Path $pluginDir 'Microsoft.Data.Sqlite.dll'))
    $conn = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
    $conn.Open()
    try {
        $sql = @("INSERT INTO termbases (id, name, source_lang, target_lang) VALUES (1, 'Acme (PROJ-001)', 'Dutch', 'English');")
        foreach ($p in $pairs) { $sql += "INSERT INTO termbase_terms (source_term, target_term, termbase_id) VALUES ('$($p[0])', '$($p[1])', '1');" }
        foreach ($q in $sql) { $cmd = $conn.CreateCommand(); $cmd.CommandText = $q; [void]$cmd.ExecuteNonQuery(); $cmd.Dispose() }
    } finally { $conn.Close(); $conn.Dispose() }
    $readArgs = @([string]$db, $null, $false, 'Dutch (Netherlands)', $null)
    $read = $TermLensT.GetMethod('ReadTermbase', $Any).Invoke($null, $readArgs)
    if (-not $read) { throw "the test termbase could not be read: $($readArgs[4])" }
    $version = [int](Prop (Field $termLens '_matcher') 'Version')
    if (-not [bool]$termLens.SwapInTermbase($read, $version)) { throw 'the test termbase was not swapped in' }
}
# The three controls the Assistant takes in, as the view parts hold them: one of each.
function New-Parts {
    $termLens = [Activator]::CreateInstance($TermLensT)
    $panel = [Activator]::CreateInstance($PanelT, @($termLens))
    $everTm = [Activator]::CreateInstance($EverTmT)
    return @{ TermLens = $termLens; Panel = $panel; EverTm = $everTm }
}
function Build-Tab($parts) { Static $MatchesT 'Build' @($parts.Panel, $parts.TermLens, $parts.EverTm) }
function Box($tab, [string]$key) { (Field $tab '_boxes')[$key] }
function BoxPanel($tab, [string]$key) { Field (Box $tab $key) 'Panel' }
function Order($tab) { @(Prop $tab 'BoxOrder') -join ',' }
function Shares($tab) {
    $l = Field $tab '_layout'
    @('termlens', 'evertm', 'comments') | ForEach-Object { [Math]::Round([double](Call $l 'Share' @([string]$_)), 3) }
}
function Tab-Names($assistant) { @((Field $assistant '_tabControl').TabPages | ForEach-Object { $_.Text }) -join ' | ' }

try {
    switch ($Case) {

    # ================================================================== A: the layout rules
    'rules' {
        Write-Host "--- A: layout rules"
        $damaged = $false
        $parse = $LayoutT.GetMethod('Parse', $Any)
        function Parse-Layout([string]$s) { $a = @($s, $false); $l = $parse.Invoke($null, $a); return @{ L = $l; Damaged = [bool]$a[1] } }
        function Ser($l) { [string](Call $l 'Serialize') }
        $default = 'termlens:0.4,evertm:0.45,comments:0.15'

        $r = Parse-Layout $null
        Check ((Ser $r.L) -eq $default -and -not $r.Damaged) "A1 nothing saved: the default layout, top to bottom TermLens, EverTM Matches, comments ($(Ser $r.L))"
        $r = Parse-Layout 'evertm:0.5,comments:0.2,termlens:0.3'
        Check ((Ser $r.L) -eq 'evertm:0.5,comments:0.2,termlens:0.3' -and -not $r.Damaged) "A2 a saved layout is read back as saved"
        $r = Parse-Layout 'evertm:50,termlens:30,comments:20'
        Check ((Ser $r.L) -eq 'evertm:0.5,termlens:0.3,comments:0.2') "A3 shares are proportions: 50/30/20 is read as 0.5/0.3/0.2 ($(Ser $r.L))"

        $bad = @('garbage', 'termlens:0.5,evertm:0.5', 'termlens:0.4,evertm:0.4,comments:0.1,extra:0.1', 'termlens:0.5,termlens:0.3,comments:0.2',
            'termlens:0,evertm:0.5,comments:0.5', 'termlens:-1,evertm:1,comments:1', 'termlens:NaN,evertm:1,comments:1', 'termlens:Infinity,evertm:1,comments:1',
            'termlens:abc,evertm:1,comments:1', 'termlens;0.4,evertm;0.4,comments;0.2', ',,', 'termlens:0,4,evertm:0,45,comments:0,15', ('x' * 5000))
        $wrong = @($bad | Where-Object { $r = Parse-Layout $_; (Ser $r.L) -ne $default -or -not $r.Damaged })
        Check ($wrong.Count -eq 0) "A4 $($bad.Count) kinds of damaged layout all give the default layout and are reported as damaged ($($wrong.Count) wrong)"

        $r = Parse-Layout 'termlens:0.98,evertm:0.01,comments:0.01'
        $l = $r.L
        $sum = 0.0; $least = 1.0; foreach ($k in 'termlens', 'evertm', 'comments') { $v = [double](Call $l 'Share' @($k)); $sum += $v; if ($v -lt $least) { $least = $v } }
        Check ([Math]::Abs($sum - 1) -lt 1e-9 -and $least -ge 0.05 - 1e-9) "A5 a box saved as almost nothing is raised to 5% and the shares still add up to 1 ($(Ser $l))"

        $l = (Parse-Layout $null).L
        $up = [bool](Call $l 'Move' @('termlens', -1)); $down = [bool](Call $l 'Move' @('comments', 1))
        Check (-not $up -and -not $down -and (Ser $l) -eq $default) "A6 the top box cannot move up, the bottom box cannot move down"
        [void](Call $l 'Move' @('comments', -1))
        Check ((Ser $l) -eq 'termlens:0.4,comments:0.15,evertm:0.45') "A7 Move up swaps a box with the one above; each keeps its own share ($(Ser $l))"
        [void](Call $l 'Move' @('termlens', 1))
        Check ((Ser $l) -eq 'comments:0.15,termlens:0.4,evertm:0.45') "A8 Move down swaps with the one below ($(Ser $l))"

        $l = (Parse-Layout $null).L
        [void](Call $l 'Resize' @('termlens', 'evertm', [double]0.25))
        Check ((Ser $l) -eq 'termlens:0.2125,evertm:0.6375,comments:0.15') "A9 a dragged divider shares out the two boxes' joint height; the third is untouched ($(Ser $l))"
        [void](Call $l 'Resize' @('termlens', 'evertm', [double]0.0))
        Check ((Ser $l) -eq 'termlens:0.05,evertm:0.8,comments:0.15') "A10 dragged all the way: the squeezed box keeps 5% ($(Ser $l))"
        [void](Call $l 'Resize' @('termlens', 'evertm', [double]::NaN)); [void](Call $l 'Resize' @('termlens', 'nonsense', [double]0.5))
        Check ((Ser $l) -eq 'termlens:0.05,evertm:0.8,comments:0.15') "A11 a nonsensical resize changes nothing"

        $was = [Threading.Thread]::CurrentThread.CurrentCulture
        [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]'nl-NL'
        $l = (Parse-Layout 'evertm:0.5,comments:0.25,termlens:0.25').L
        $s = Ser $l; $back = Ser (Parse-Layout $s).L
        [Threading.Thread]::CurrentThread.CurrentCulture = $was
        Check ($s -eq 'evertm:0.5,comments:0.25,termlens:0.25' -and $back -eq $s) "A12 on a Dutch Windows (decimal comma) the layout is written and read the same ($s)"
    }

    # ================================================================== B: setting off
    'off' {
        Write-Host "--- B: setting off"
        [void](Use-DataRoot 'off' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0 }'
        $s = Settings
        Check (-not $s.MatchesInAssistantTab -and $s.MatchesTabLayout -eq $null -and $s.AssistantLastTab -eq $null) "B1 a settings file from before 217 has the setting off and nothing saved for it"
        Check ((Licensed) -and -not (Active)) "B2 with a licence and the setting off, nothing moves into the Assistant"

        $parts = New-Parts
        $content = Pane-Content $PanelT 'TermLens' $parts.Panel
        Check ([object]::ReferenceEquals($content, $parts.Panel)) "B3 the TermLens pane gets its own panel as its content"

        $assistant = [Activator]::CreateInstance($AssistantT)
        Check ((Tab-Names $assistant) -eq 'Chat | Batch Operations | Import/Export | Reports') "B4 the Assistant has its four tabs, Chat first ($(Tab-Names $assistant))"
        $form = New-OffscreenForm 420 500; $assistant.Dock = 'Fill'; $form.Controls.Add($assistant); $form.Show(); Pump
        Check ((Prop $assistant 'SelectedTabName') -eq 'Chat' -and -not [bool](Prop $assistant 'MatchesTabSelected')) "B5 it opens on Chat"
        $nums = @(); $tabs = Field $assistant '_tabControl'
        for ($i = 0; $i -lt $tabs.TabPages.Count; $i++) { $tabs.SelectedIndex = $i; $nums += [int](Call $assistant 'SelectedTabNumber') }
        Check (($nums -join ',') -eq '0,1,2,3') "B6 each tab's help is the one it had (tab numbers $($nums -join ','))"

        # TermLens's own pane has no box menu arrow, and its header is laid out as before.
        $tf = New-OffscreenForm 420 300; $parts.Panel.Dock = 'Fill'; $tf.Controls.Add($parts.Panel); $tf.Show(); Pump
        $gear = Field $parts.Panel '_btnSettings'; $help = Field $parts.Panel '_btnHelp'; $header = Field $parts.TermLens '_headerPanel'
        $buttons = @($parts.Panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] })
        Check ((Field $parts.Panel '_btnBoxMenu') -eq $null -and $buttons.Count -eq 2 -and $help.Left -eq $parts.Panel.Width - $help.Width - 2 -and $gear.Right -eq $help.Left -and $header.Padding.Right -eq 84 -and (Field $parts.TermLens '_headerRightClick') -eq $null) "B9 TermLens in its own pane: no arrow, help and gear where they were (help at $($help.Left) of $($parts.Panel.Width) px), header padding $($header.Padding.Right) px, right-click on the header does nothing"
        $tf.Controls.Remove($parts.Panel); $tf.Close(); $tf.Dispose()

        # The comment strip stays where it was: at the bottom of TermLens.
        $strip = Field $parts.TermLens '_commentStrip'
        [void]$parts.TermLens.UpdateComments((Sample-Comments), $true)
        Check ([object]::ReferenceEquals($strip.Parent, $parts.TermLens) -and $strip.Dock -eq 'Bottom' -and -not [bool](Prop $strip 'HostSized') -and $strip.Height -gt 0) "B7 comments are shown at the bottom of TermLens, as before ($($strip.Height) px tall)"
        [void]$parts.TermLens.UpdateComments((Comment-List @()), $true)
        Check ($strip.Height -eq 0) "B8 with no comments the strip takes no room, as before"
        $form.Close(); $form.Dispose(); $parts.Panel.Dispose(); $parts.EverTm.Dispose()
    }

    # ================================================================== D: setting on, no licence
    'nolicence' {
        Write-Host "--- D: setting on, no licence"
        [void](Use-DataRoot 'nolicence' $false)
        Update-Settings { param($x) $x.MatchesInAssistantTab = $true }
        Check ((Reload-Settings).MatchesInAssistantTab) "D1 the setting is on, and saved"
        Check (-not (Licensed)) "D2 this data folder has no licence"
        Check (-not (Active)) "D3 without a licence nothing moves into the Assistant, although the setting is on"
        $parts = New-Parts
        $content = Pane-Content $EverTmT 'EverTM Matches' $parts.EverTm
        Check ([object]::ReferenceEquals($content, $parts.EverTm)) "D4 the EverTM Matches pane gets its own control, not a note"
        $strip = Field $parts.TermLens '_commentStrip'
        Check ([object]::ReferenceEquals($strip.Parent, $parts.TermLens)) "D5 the comment strip stays in TermLens"
        $parts.Panel.Dispose(); $parts.EverTm.Dispose()
    }

    # ================================================================== C: setting on, with a licence
    'on' {
        Write-Host "--- C: setting on, with a licence"
        $data = Use-DataRoot 'on' $true
        Update-Settings { param($x) $x.MatchesInAssistantTab = $true }
        Check ((Licensed) -and (Active)) "C1 with a licence and the setting on, TermLens and EverTM Matches move into the Assistant"

        $parts = New-Parts
        $noteA = Pane-Content $PanelT 'TermLens' $parts.Panel
        $noteB = Pane-Content $EverTmT 'EverTM Matches' $parts.EverTm
        $textA = (Field $noteA '_label').Text; $textB = (Field $noteB '_label').Text
        Check ($noteA.GetType().Name -eq 'PaneNote' -and $textA -like 'TermLens is now on the Matches tab of the Supervertaler Assistant pane. To have it in this pane again, turn off*' -and $textA.Contains([string][char]0x201C + 'TermLens and EverTM Matches, on a Matches tab' + [string][char]0x201D + ' under Settings ' + [string][char]0x2192 + ' General ' + [string][char]0x2192 + ' Supervertaler Assistant pane and restart Trados Studio.')) "C2 the TermLens pane shows a note that says where TermLens went and names the setting"
        Check ($noteB.GetType().Name -eq 'PaneNote' -and $textB -like 'EverTM Matches is now on the Matches tab of the Supervertaler Assistant pane. *') "C3 so does the EverTM Matches pane"
        Check (-not ($textA + $textB).Contains([string][char]0x2014)) "C4 the notes have no em dash"

        $assistant = [Activator]::CreateInstance($AssistantT)
        $tab = Build-Tab $parts
        $assistant.EnsureMatchesTab($tab)
        $assistant.EnsureMatchesTab($tab)   # twice: once is enough
        Check ((Tab-Names $assistant) -eq 'Matches | Chat | Batch Operations | Import/Export | Reports') "C5 Matches is the first tab, before Chat, and is added once ($(Tab-Names $assistant))"
        Check ((Order $tab) -eq 'termlens,evertm,comments') "C6 its boxes are, top to bottom, TermLens, EverTM Matches, comments"
        Check ([object]::ReferenceEquals($parts.Panel.Parent, (BoxPanel $tab 'termlens')) -and [object]::ReferenceEquals($parts.EverTm.Parent, (BoxPanel $tab 'evertm'))) "C7 the very same TermLens panel and EverTM Matches control sit in the tab: moved, not copied"
        $strip = Field $parts.TermLens '_commentStrip'
        Check ([object]::ReferenceEquals($strip.Parent, (BoxPanel $tab 'comments')) -and [bool](Prop $strip 'HostSized')) "C8 TermLens's comment strip sits in the comments box"

        $tlBox = Box $tab 'termlens'; $arrow = Field $tlBox 'Menu'
        Check ((BoxPanel $tab 'termlens').Controls.Count -eq 1 -and [object]::ReferenceEquals((Field $tlBox 'Bar'), (Field $parts.TermLens '_headerPanel')) -and [object]::ReferenceEquals((Field $tlBox 'Title'), (Field $parts.TermLens '_headerLabel')) -and (Field $tlBox 'Title').Text -eq 'TermLens') "C8a the TermLens box has no title bar of its own: TermLens's header, with its bold 'TermLens', is the bar"
        Check ((BoxPanel $tab 'evertm').Controls.Count -eq 2 -and (BoxPanel $tab 'comments').Controls.Count -eq 2 -and (Field (Box $tab 'evertm') 'Title').Text -eq 'EverTM Matches') "C8b the EverTM Matches and comments boxes keep their small title bars"
        Check ($arrow.Text -eq [string][char]0x25BE -and [object]::ReferenceEquals($arrow.Parent, $parts.Panel) -and [object]::ReferenceEquals((Field $parts.Panel '_btnBoxMenu'), $arrow) -and (Field $parts.TermLens '_headerRightClick') -ne $null) "C8c its menu arrow is in TermLens's panel, and a right-click on the header is wired to the same menu"
        # A right-click on the header reaches the box's menu: the handler is called with the control clicked.
        $script:clicked = $null
        $old = Field $parts.TermLens '_headerRightClick'
        $TermLensT.GetField('_headerRightClick', $Any).SetValue($parts.TermLens, [Action[Windows.Forms.Control, Drawing.Point]] { param($c, $pt) $script:clicked = $c })
        $headerLabel = Field $parts.TermLens '_headerLabel'
        [void](Call $parts.TermLens 'OnHeaderMouseUp' @($headerLabel, [Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left, 1, 3, 3, 0)))
        $leftDid = $script:clicked
        [void](Call $parts.TermLens 'OnHeaderMouseUp' @($headerLabel, [Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Right, 1, 3, 3, 0)))
        $TermLensT.GetField('_headerRightClick', $Any).SetValue($parts.TermLens, $old)
        Check ($leftDid -eq $null -and [object]::ReferenceEquals($script:clicked, $headerLabel)) "C8d a right-click on the bold 'TermLens' asks for the menu; a left-click does not"

        # ---- the main risk: TermLens while nothing of it has ever been shown ----
        Check ($parts.TermLens.FindForm() -eq $null -and $assistant.Parent -eq $null) "C9 (set-up) the Assistant is in no window and no pane: TermLens has never been on screen"
        Load-Terms $parts.TermLens $data @(@('bout', 'bolt'), @('boorgat', 'drill hole'), @('moer', 'nut'))
        $parts.TermLens.UpdateSegment('De bout wordt in het boorgat gedraaid.')
        $first = $parts.TermLens.GetTermByIndex(1); $second = $parts.TermLens.GetTermByIndex(2)
        Check ($parts.TermLens.MatchCount -eq 2 -and $first.Item1.TargetTerm -eq 'bolt' -and $second.Item1.TargetTerm -eq 'drill hole') "C10 never shown: Alt+1 and Alt+2 have their terms ($($first.Item1.TargetTerm), $($second.Item1.TargetTerm); $($parts.TermLens.MatchCount) matches)"
        $picker = $parts.TermLens.GetCurrentMatches()
        Check ($picker.Count -eq 2 -and $picker[0].SourceText -eq 'bout' -and $picker[1].Index -eq 2) "C11 never shown: TermPicker gets the segment's two matches"
        Check ($parts.TermLens.GetAllLoadedTerms().Count -eq 3) "C12 never shown: the AI gets all three loaded terms"
        $popupT = T 'Supervertaler.Trados.Controls.TermLensPopupForm'
        $popup = [Activator]::CreateInstance($popupT, @($parts.TermLens, 'De bout wordt in het boorgat gedraaid.', [Action[int]] { param($i) }, (Sample-Comments)))
        $blocks = 0; $q = New-Object Collections.Queue; $q.Enqueue($popup)
        while ($q.Count) { $c = $q.Dequeue(); if ($c.GetType().Name -eq 'TermBlock') { $blocks++ }; foreach ($x in $c.Controls) { $q.Enqueue($x) } }
        $popup.Dispose()   # built, never shown
        Check ($blocks -eq 2) "C13 never shown: the TermLens popup is built with the two terms ($blocks term blocks)"

        # ---- shown, but on another tab ----
        $saved = New-Object Collections.ArrayList
        $assistant.RememberTab('Chat', [Action[string]] { param($n) [void]$saved.Add($n) }.GetNewClosure())
        $form = New-OffscreenForm 420 900
        $assistant.Dock = 'Fill'; $form.Controls.Add($assistant); $form.Show(); Pump
        $tabs = Field $assistant '_tabControl'
        Check ((Prop $assistant 'SelectedTabName') -eq 'Chat' -and -not [bool](Prop $assistant 'MatchesTabSelected')) "C14 the Assistant is showing with Chat in front; the Matches tab is hidden"
        Check (-not $parts.EverTm.Visible -and -not $parts.TermLens.Visible) "C15 on the hidden tab EverTM Matches and TermLens report 'not visible': EverTM Matches skips its lookups and the comments are not re-read"
        $parts.TermLens.UpdateSegment('Draai de moer op de bout.')
        $first = $parts.TermLens.GetTermByIndex(1)
        Check ($parts.TermLens.MatchCount -eq 2 -and $first.Item1.TargetTerm -eq 'nut' -and $parts.TermLens.GetCurrentMatches().Count -eq 2) "C16 on the hidden tab TermLens still follows the segment: Alt+1 is now '$($first.Item1.TargetTerm)'"

        $script:shown = 0; $script:hidden = 0
        $parts.EverTm.add_VisibleChanged({ if ($parts.EverTm.Visible) { $script:shown++ } else { $script:hidden++ } })
        $tabs.SelectedIndex = 0; Pump
        Check ([bool](Prop $assistant 'MatchesTabSelected') -and $parts.EverTm.Visible -and $script:shown -eq 1) "C17 choosing the Matches tab tells EverTM Matches it is visible (once): it catches up on the lookup it owes (told $($script:shown) times)"
        Check ($parts.TermLens.Visible -and $parts.TermLens.IsHandleCreated -and $parts.EverTm.IsHandleCreated -and $parts.TermLens.FindForm() -ne $null) "C18 and both are visible in a window: results can be drawn, and the comments are re-read every second again"
        $assistant.SwitchToChatTab(); Pump
        Check (-not $parts.EverTm.Visible -and -not $parts.TermLens.Visible) "C19 back on Chat, EverTM Matches and TermLens report 'not visible' again (Windows Forms sends no event for that; none is needed)"
        Check (($saved -join ',') -eq 'Matches,Chat') "C20 each change of tab is reported for saving ($($saved -join ','))"
        $nums = @(); for ($i = 0; $i -lt $tabs.TabPages.Count; $i++) { $tabs.SelectedIndex = $i; $nums += [int](Call $assistant 'SelectedTabNumber') }
        Check (($nums -join ',') -eq '-1,0,1,2,3') "C21 every tab keeps its own help although each moved one place along ($($nums -join ','))"
        $tabs.SelectedIndex = 0; Pump

        # ---- the comments box ----
        function Heights { @('termlens', 'evertm', 'comments') | ForEach-Object { (BoxPanel $tab $_).Height } }
        $bar = (Field (Box $tab 'comments') 'Bar').Height
        Check ([bool]$tab.IsFolded('comments') -and [Math]::Abs((BoxPanel $tab 'comments').Height - $bar) -le 2 -and $bar -gt 0 -and (Field (Box $tab 'comments') 'Title').Text -like 'Comments*none*') "C22 with no comments the comments box is a thin bar (box $((BoxPanel $tab 'comments').Height) px, its title bar $bar px: '$((Field (Box $tab 'comments') 'Title').Text)')"
        $h0 = Heights
        Check ([Math]::Abs($h0[0] / ($h0[0] + $h0[1]) - 0.40 / 0.85) -lt 0.01) "C23 TermLens and EverTM Matches share the rest 40:45 ($($h0[0]) and $($h0[1]) px)"
        [void]$parts.TermLens.UpdateComments((Sample-Comments), $true); Pump
        $h1 = Heights; $all = $h1[0] + $h1[1] + $h1[2]
        $cards = @((Field $strip '_flow').Controls | Where-Object { $_.GetType().Name -eq 'CommentCard' }).Count
        Check (-not [bool]$tab.IsFolded('comments') -and $cards -eq 2 -and (Field (Box $tab 'comments') 'Title').Text -eq 'Comments (2)') "C24 a segment with two comments opens the box and shows both ($cards cards, '$((Field (Box $tab 'comments') 'Title').Text)')"
        Check ([Math]::Abs($h1[2] / $all - 0.15) -lt 0.01 -and [Math]::Abs($h1[0] / $all - 0.40) -lt 0.01) "C25 the three boxes have their shares 40:45:15 ($($h1 -join ', ') px)"
        $widest = 0; foreach ($c in (Field $strip '_flow').Controls) { if ($c.Right -gt $widest) { $widest = $c.Right } }
        Check ($widest -le (Field $strip '_flow').ClientSize.Width) "C26 the comment cards fit the box's width: they wrap and scroll down, not sideways ($widest of $((Field $strip '_flow').ClientSize.Width) px)"
        $form.ClientSize = New-Object Drawing.Size(420, 600); Pump
        $h2 = Heights; $all2 = $h2[0] + $h2[1] + $h2[2]
        Check ($all2 -lt $all -and [Math]::Abs($h2[2] / $all2 - 0.15) -lt 0.01 -and [Math]::Abs($h2[0] / $all2 - 0.40) -lt 0.01) "C27 in a shorter pane the boxes keep their proportions ($($h2 -join ', ') px)"
        $form.ClientSize = New-Object Drawing.Size(420, 900); Pump

        # ---- dragging a divider ----
        $before = Heights
        $began = [bool](Call $tab 'BeginDrag' @(0, 1000)); [void](Call $tab 'DragTo' @(1060)); Pump
        $during = (Reload-Settings).MatchesTabLayout
        [void](Call $tab 'EndDrag'); Pump
        $after = Heights
        Check ($began -and [Math]::Abs(($after[0] - $before[0]) - 60) -le 2 -and [Math]::Abs(($before[1] - $after[1]) - 60) -le 2 -and $after[2] -eq $before[2]) "C28 dragging the first divider 60 px down: TermLens +$($after[0] - $before[0]) px, EverTM Matches $($after[1] - $before[1]) px, comments unchanged"
        $layout = [string](Prop $tab 'CurrentLayout')
        Check ($during -eq $null -and (Reload-Settings).MatchesTabLayout -eq $layout) "C29 the new layout is saved when the drag ends, not while dragging ($layout)"
        [void](Call $tab 'BeginDrag' @(0, 1000)); [void](Call $tab 'DragTo' @(9000)); [void](Call $tab 'EndDrag'); Pump
        $far = Heights; $everBar = (Field (Box $tab 'evertm') 'Bar').Height
        Check ($far[1] -gt $everBar -and [Math]::Abs($far[2] - $before[2]) -le 1) "C30 dragged far past the end: EverTM Matches keeps its title bar and some room ($($far[1]) px, bar $everBar px)"
        [void](Call $tab 'BeginDrag' @(0, 1000)); [void](Call $tab 'DragTo' @(-9000)); [void](Call $tab 'EndDrag'); Pump
        $far = Heights
        Check ($far[0] -gt (Field (Box $tab 'termlens') 'Bar').Height) "C31 and dragged far past the top: TermLens keeps its title bar and some room ($($far[0]) px)"
        [void](Call $tab 'BeginDrag' @(0, 1000)); [void](Call $tab 'DragTo' @(1000 + $before[0] - $far[0])); [void](Call $tab 'EndDrag'); Pump

        # ---- moving a box ----
        $commentsHeight = (BoxPanel $tab 'comments').Height
        Check ([bool]$tab.MoveBox('comments', -1) -and (Order $tab) -eq 'termlens,comments,evertm') "C32 Move up on the comments box puts it between the other two ($(Order $tab))"
        Pump
        $tops = @('termlens', 'comments', 'evertm') | ForEach-Object { (BoxPanel $tab $_).Top }
        Check ($tops[0] -lt $tops[1] -and $tops[1] -lt $tops[2] -and [Math]::Abs((BoxPanel $tab 'comments').Height - $commentsHeight) -le 1) "C33 on screen too, and the comments box took its height along ($((BoxPanel $tab 'comments').Height) px)"
        Check ((Reload-Settings).MatchesTabLayout -eq [string](Prop $tab 'CurrentLayout')) "C34 the new order is saved ($((Settings).MatchesTabLayout))"
        Check (-not [bool]$tab.MoveBox('termlens', -1) -and (Order $tab) -eq 'termlens,comments,evertm') "C35 Move up on the top box does nothing"
        $dividers = Field $tab '_dividers'
        [void]$parts.TermLens.UpdateComments((Comment-List @()), $true); Pump
        $rows = (Field $tab '_table').GetRowHeights()
        Check ($dividers[0].Visible -and -not $dividers[1].Visible -and $rows[3] -eq 0 -and $rows[1] -gt 0) "C36 with the comments box folded in the middle there is one divider, not two (rows $($rows -join ', ') px)"
        $b = Heights
        [void](Call $tab 'BeginDrag' @(0, 500)); [void](Call $tab 'DragTo' @(540)); [void](Call $tab 'EndDrag'); Pump
        $a = Heights
        Check ([Math]::Abs(($a[0] - $b[0]) - 40) -le 2 -and [Math]::Abs(($b[1] - $a[1]) - 40) -le 2) "C37 and it resizes TermLens against EverTM Matches across the folded box (+$($a[0] - $b[0]) / $($a[1] - $b[1]) px)"
        [void]$parts.TermLens.UpdateComments((Sample-Comments), $true); Pump
        Check ([Math]::Abs((BoxPanel $tab 'comments').Height - $commentsHeight) -le 3) "C38 when the comments box reopens it has the height it had ($((BoxPanel $tab 'comments').Height) px, was $commentsHeight)"

        # ---- the last tab ----
        $assistant.SwitchToReportsTab(); Pump
        $lastName = [string]$saved[$saved.Count - 1]
        Update-Settings { param($x) $x.AssistantLastTab = $lastName }.GetNewClosure()
        $savedLayout = [string](Prop $tab 'CurrentLayout'); $shares = Shares $tab
        $form.Close(); $form.Dispose()

        # ---- a new session ----
        $s = Reload-Settings
        Check ($s.AssistantLastTab -eq 'Reports' -and $s.MatchesTabLayout -eq $savedLayout -and $s.MatchesInAssistantTab) "C39 saved for the next session: last tab '$($s.AssistantLastTab)', layout $($s.MatchesTabLayout)"
        $parts2 = New-Parts; $assistant2 = [Activator]::CreateInstance($AssistantT); $tab2 = Build-Tab $parts2
        $assistant2.EnsureMatchesTab($tab2)
        $assistant2.RememberTab($s.AssistantLastTab, [Action[string]] { param($n) })
        $form2 = New-OffscreenForm 420 900; $assistant2.Dock = 'Fill'; $form2.Controls.Add($assistant2); $form2.Show(); Pump
        Check ((Order $tab2) -eq 'termlens,comments,evertm' -and ((Shares $tab2) -join ',') -eq ($shares -join ',')) "C40 a new session has the boxes in the saved order with the saved shares ($(Order $tab2); $((Shares $tab2) -join ', '))"
        Check ((Prop $assistant2 'SelectedTabName') -eq 'Reports') "C41 and opens on the tab used last (Reports)"
        $form2.Close(); $form2.Dispose()

        foreach ($last in @($null, 'SuperSearch', 'Nonsense')) {
            $p3 = New-Parts; $a3 = [Activator]::CreateInstance($AssistantT)
            $a3.EnsureMatchesTab((Build-Tab $p3)); $a3.RememberTab($last, [Action[string]] { param($n) })
            $f3 = New-OffscreenForm 420 500; $a3.Dock = 'Fill'; $f3.Controls.Add($a3); $f3.Show(); Pump
            Check ((Prop $a3 'SelectedTabName') -eq 'Matches') "C42 last tab '$last' (never used, or a tab that is not there): it opens on Matches"
            $f3.Close(); $f3.Dispose()
        }
    }

    # ================================================================== E: failure paths
    'failures' {
        Write-Host "--- E: failure paths"
        [void](Use-DataRoot 'failures' $true)
        Update-Settings { param($x) $x.MatchesInAssistantTab = $true; $x.MatchesTabLayout = 'comments:0.2,termlens:banana' }
        Check ((Active)) "E0 (set-up) setting on, licence present, and a damaged saved layout"

        # A damaged saved layout.
        $parts = New-Parts
        $tab = Build-Tab $parts
        Check ([bool](Prop $tab 'LayoutWasDamaged') -and (Order $tab) -eq 'termlens,evertm,comments' -and ((Shares $tab) -join ',') -eq '0.4,0.45,0.15') "E1 a damaged saved layout: the tab is built with the default layout ($(Order $tab))"
        $form = New-OffscreenForm 420 900; $tab.Dock = 'Fill'; $form.Controls.Add($tab); $form.Show(); Pump
        $tall = @('termlens', 'evertm') | ForEach-Object { (BoxPanel $tab $_).Height }
        Check ($tall[0] -gt 100 -and $tall[1] -gt 100) "E2 and no box is missing or flat ($($tall -join ', ') px)"
        [void]$tab.MoveBox('evertm', -1)
        Check ((Reload-Settings).MatchesTabLayout -eq 'evertm:0.45,termlens:0.4,comments:0.15') "E3 the next change saves a good layout over the damaged one ($((Settings).MatchesTabLayout))"

        # The layout cannot be saved (the settings file is read-only): the change still shows, nothing throws.
        $file = [string](T 'Supervertaler.Trados.Settings.TermLensSettings').GetProperty('SettingsFilePath', $Any).GetValue($null, $null)
        $threw = $null; $moved = $false
        try {
            [IO.File]::SetAttributes($file, [IO.FileAttributes]::ReadOnly)
            try { $moved = [bool]$tab.MoveBox('evertm', 1) } catch { $threw = $_.Exception.Message }
        } finally { [IO.File]::SetAttributes($file, [IO.FileAttributes]::Normal) }
        $onDisk = [IO.File]::ReadAllText($file)
        Check ($threw -eq $null -and $moved -and (Order $tab) -eq 'termlens,evertm,comments') "E4 settings file read-only: the box still moves on screen and nothing is thrown ($threw)"
        Check ($onDisk.Contains('evertm:0.45,termlens:0.4,comments:0.15')) "E5 and the file keeps the layout saved before (the next session starts from that)"
        $form.Close(); $form.Dispose()

        # The tab cannot be built: everything goes back to its own pane.
        $parts = New-Parts
        $noteA = Pane-Content $PanelT 'TermLens' $parts.Panel
        $noteB = Pane-Content $EverTmT 'EverTM Matches' $parts.EverTm
        $strip = Field $parts.TermLens '_commentStrip'
        $failed = $null
        try { [void](Static $MatchesT 'Build' @($parts.Panel, $parts.TermLens, $null)) } catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; $failed = $e.GetType().Name }
        Check ($failed -eq 'ArgumentNullException' -and [bool](Prop $strip 'HostSized')) "E6 (set-up) building the tab fails half-way, after the comment strip was taken out of TermLens ($failed)"
        [void](Static $MatchesT 'GiveBack' @($parts.TermLens, 'test'))
        Check (-not (Active)) "E7 after a failed build the Matches tab is off for the rest of the session"
        Check ([bool](Prop $noteA 'ShowsRealControl') -and [object]::ReferenceEquals($parts.Panel.Parent, $noteA) -and -not (Field $noteA '_label').Visible) "E8 the TermLens pane, which was showing the note, has TermLens back"
        Check ([bool](Prop $noteB 'ShowsRealControl') -and [object]::ReferenceEquals($parts.EverTm.Parent, $noteB)) "E9 the EverTM Matches pane has EverTM Matches back"
        [void]$parts.TermLens.UpdateComments((Sample-Comments), $true)
        Check ([object]::ReferenceEquals($strip.Parent, $parts.TermLens) -and $strip.Dock -eq 'Bottom' -and -not [bool](Prop $strip 'HostSized') -and $strip.Height -gt 0) "E10 the comment strip is back at the bottom of TermLens and shows comments ($($strip.Height) px)"
        [void]$parts.TermLens.UpdateComments((Comment-List @()), $true)
        Check ($strip.Height -eq 0) "E11 and takes no room without comments, as before"
        $later = Pane-Content $PanelT 'TermLens' $parts.Panel
        Check ([object]::ReferenceEquals($later, $parts.Panel)) "E12 a pane created after the failure gets its own control straight away"

        # A tab that was built and then given up (it could not be put in the Assistant): no arrow is left behind.
        $parts = New-Parts
        $tab = [Activator]::CreateInstance($TabT, @($parts.Panel, $parts.EverTm, $parts.TermLens.TakeCommentStrip(), $null))
        $had = (Field $parts.Panel '_btnBoxMenu') -ne $null
        [void](Static $MatchesT 'GiveBack' @($parts.TermLens, 'test'))
        $header = Field $parts.TermLens '_headerPanel'
        Check ($had -and (Field $parts.Panel '_btnBoxMenu') -eq $null -and @($parts.Panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] }).Count -eq 2 -and $header.Padding.Right -eq 84 -and (Field $parts.TermLens '_headerRightClick') -eq $null) "E12a given up after it was built: TermLens's panel has lost the box arrow and its header is as in its own pane"
        $parts = New-Parts
        $tab = [Activator]::CreateInstance($TabT, @($parts.Panel, $parts.EverTm, $parts.TermLens.TakeCommentStrip(), $null))
        $tab.Controls.Clear(); (BoxPanel $tab 'termlens').Controls.Clear(); $tab.Dispose()
        Check (-not $parts.Panel.IsDisposed -and (Field $parts.Panel '_btnBoxMenu') -eq $null) "E12b a Matches tab disposed while TermLens lives on elsewhere takes its arrow with it"

        # Taking the tab away again leaves what it held alive.
        $parts = New-Parts; $assistant = [Activator]::CreateInstance($AssistantT)
        $tab = [Activator]::CreateInstance($TabT, @($parts.Panel, $parts.EverTm, $parts.TermLens.TakeCommentStrip(), $null))
        $assistant.EnsureMatchesTab($tab); $assistant.RemoveMatchesTab()
        Check ((Tab-Names $assistant) -eq 'Chat | Batch Operations | Import/Export | Reports' -and -not $tab.IsDisposed -and -not $parts.Panel.IsDisposed -and -not $parts.EverTm.IsDisposed) "E13 the Matches tab can be taken out of the Assistant again without disposing TermLens or EverTM Matches"
        $assistant.Dispose()
    }

    # ================================================================== S: scaling, with pictures
    'scale' {
        $data = Use-DataRoot "scale-$Simulate-$([int][bool]$DpiAware)" $true
        $fSys = $UiT.GetField('_systemScale', $Any); $fUser = $UiT.GetField('_userFactor', $Any)
        $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = [int]$g.DpiX; $g.Dispose()
        if ($DpiAware) { $k = $dpi / 96.0; $fSys.SetValue($null, [single]$k); $fUser.SetValue($null, [single]1.0); $tag = "$([int]($k * 100))% real" }
        else { $k = $Simulate / 100.0; $fSys.SetValue($null, [single]1.0); $fUser.SetValue($null, [single]$k); $tag = "$Simulate% simulated" }
        Write-Host "--- S: the Matches tab at $tag (process sees $dpi DPI)"
        Update-Settings { param($x) $x.MatchesInAssistantTab = $true }

        $parts = New-Parts; $assistant = [Activator]::CreateInstance($AssistantT); $tab = Build-Tab $parts
        $assistant.EnsureMatchesTab($tab); $assistant.RememberTab($null, [Action[string]] { param($n) })
        Load-Terms $parts.TermLens $data @(@('bout', 'bolt'), @('boorgat', 'drill hole'), @('moer', 'nut'), @('sluitring', 'washer'))
        $form = New-OffscreenForm ([int](420 * $k)) ([int](900 * $k))
        $assistant.Dock = 'Fill'; $form.Controls.Add($assistant); $form.Show(); Pump
        $parts.TermLens.UpdateSegment('De bout wordt met een sluitring en een moer in het boorgat vastgezet.')
        $parts.EverTm.ShowMessage('Click a segment to see EverTM''s matches.')
        [void]$parts.TermLens.UpdateComments((Sample-Comments), $true); Pump

        function Rect($c) { $tab.RectangleToClient($c.RectangleToScreen($c.ClientRectangle)) }
        function Check-Bars([string]$when) {
            $badBars = @()
            foreach ($key in 'evertm', 'comments') {
                $box = Box $tab $key; $bar = Field $box 'Bar'; $title = Field $box 'Title'; $menu = Field $box 'Menu'
                $need = $title.GetPreferredSize([Drawing.Size]::Empty)   # what the label itself needs for its text
                if ($bar.Height -lt $need.Height -or $title.Height -lt $need.Height -or $title.Width -lt $need.Width) { $badBars += "$key title cut ($($title.Width)x$($title.Height), text needs $($need.Width)x$($need.Height))" }
                if ($title.Right -gt $menu.Left -or $menu.Right -gt $bar.ClientSize.Width -or $menu.Bottom -gt $bar.Height -or $menu.Height -lt $menu.GetPreferredSize([Drawing.Size]::Empty).Height - 1) { $badBars += "$key menu button" }
                $r = Rect $bar
                if ($r.Left -lt 0 -or $r.Right -gt $tab.ClientSize.Width -or $r.Top -lt 0 -or $r.Bottom -gt $tab.ClientSize.Height) { $badBars += "$key bar outside the tab" }
            }
            Check ($badBars.Count -eq 0) "S @${tag} ${when}: the EverTM Matches and comments boxes' title bars show their whole title and their menu button ($(if ($badBars.Count) { $badBars -join '; ' } else { 'bars ' + (Field (Box $tab 'evertm') 'Bar').Height + ' px' }))"

            # TermLens's box: its own header is the bar, at the very top of the box, with gear, help and the arrow
            # at its right-hand end, in that order, in front of the header and clear of the header's own buttons.
            $box = Box $tab 'termlens'; $header = Field $box 'Bar'; $arrow = Field $box 'Menu'
            $gear = Field $parts.Panel '_btnSettings'; $help = Field $parts.Panel '_btnHelp'
            $h = Rect $header; $b = Rect (BoxPanel $tab 'termlens'); $a = Rect $arrow
            $front = @($parts.Panel.Controls)[0..2]
            $rightmost = 0; foreach ($c in $header.Controls) { if ($c.Dock -eq 'Right' -and $c.Visible -and $c.Right -gt $rightmost) { $rightmost = $c.Right } }
            $bad = @()
            if ($h.Top -ne $b.Top -or $h.Left -ne $b.Left -or $h.Width -ne $b.Width) { $bad += "header not at the top of the box ($h in $b)" }
            if (-not ($arrow.Visible -and $gear.Visible -and $help.Visible)) { $bad += 'a button is hidden' }
            if ($arrow.Right -ne $parts.Panel.Width - 2 -or $help.Right -ne $arrow.Left -or $gear.Right -ne $help.Left) { $bad += "order gear, help, arrow broken (gear $($gear.Left), help $($help.Left), arrow $($arrow.Left) of $($parts.Panel.Width))" }
            if ($a.Top -lt $h.Top -or $a.Bottom -gt $h.Bottom) { $bad += "arrow outside the header ($($a.Top)-$($a.Bottom) in $($h.Top)-$($h.Bottom))" }
            if (@($front | Where-Object { $_ -eq $gear -or $_ -eq $help -or $_ -eq $arrow }).Count -ne 3) { $bad += 'not in front' }
            if ($rightmost -gt $gear.Left) { $bad += "the header's own buttons run under the gear ($rightmost > $($gear.Left))" }
            Check ($bad.Count -eq 0) "S @${tag} ${when}: TermLens's header is its box's title bar, with gear, help and the menu arrow at its right-hand end ($(if ($bad.Count) { $bad -join '; ' } else { "gear $($gear.Left), help $($help.Left), arrow $($arrow.Left) of $($parts.Panel.Width) px; header $($header.Height) px" }))"
            $label = Field $box 'Title'
            # The label is as wide as its text, but the header's right-docked parts (status text, font buttons)
            # lie over it when the pane is narrow and the status text long. Reported, not failed: older behaviour.
            $covered = $label.Right; foreach ($c in $header.Controls) { if ($c.Dock -eq 'Right' -and $c.Visible -and $c.Width -gt 0 -and $c.Left -lt $covered) { $covered = $c.Left } }
            Write-Host "     the bold 'TermLens' needs $($label.PreferredWidth) px and has $([Math]::Max(0, $covered - $label.Left)) px in view$(if ($covered -lt $label.Right) { ': CUT by the status text beside it (' + (Field $parts.TermLens '_statusLabel').Text + ')' })"
        }
        function Check-Stack([string]$when) {
            # Top to bottom: box, divider, box, divider, box, without gaps or overlaps, filling the tab.
            $order = @(Prop $tab 'BoxOrder'); $dividers = Field $tab '_dividers'
            $y = 0; $gaps = @()
            for ($i = 0; $i -lt 3; $i++) {
                $r = Rect (BoxPanel $tab $order[$i])
                if ([Math]::Abs($r.Top - $y) -gt 1) { $gaps += "$($order[$i]) starts at $($r.Top), expected $y" }
                $y = $r.Bottom
                if ($i -lt 2 -and $dividers[$i].Visible) { $y += $dividers[$i].Height }
            }
            Check ($gaps.Count -eq 0 -and [Math]::Abs($y - $tab.ClientSize.Height) -le 1) "S @${tag} ${when}: the boxes and dividers stack without gap or overlap and fill the tab ($y of $($tab.ClientSize.Height) px$(if ($gaps.Count) { '; ' + ($gaps -join '; ') }))"
        }

        Check ((Prop $assistant 'SelectedTabName') -eq 'Matches' -and $tab.Width -gt 0 -and $tab.Height -gt 0) "S @${tag}: first use opens on the Matches tab ($($tab.Width) x $($tab.Height) px)"
        $tabs = Field $assistant '_tabControl'
        $rt = $tabs.GetTabRect(0); $last = $tabs.GetTabRect($tabs.TabCount - 1)
        $needTab = [Windows.Forms.TextRenderer]::MeasureText('Matches', $tabs.Font)
        Check ($rt.Left -ge 0 -and $rt.Width -ge $needTab.Width -and $rt.Height -ge $needTab.Height) "S @${tag}: the Matches tab's label is whole ($($rt.Width) x $($rt.Height) px, text needs $($needTab.Width) x $($needTab.Height))"
        Write-Host "     the five tabs end at $($last.Right) px of $($tabs.Width) px (pane 420 px wide at 100%)$(if ($last.Right -gt $tabs.Width) { ': Windows shows its scroll arrows at this width' })"
        if (-not $script:sixMeasured) {
            $script:sixMeasured = $true
            try {
                $ss = [Activator]::CreateInstance((T 'Supervertaler.Trados.Controls.SuperSearchControl'))
                $assistant.EnsureSuperSearchTab($ss); Pump
                $last = $tabs.GetTabRect($tabs.TabCount - 1)
                Write-Host "     with SuperSearch as a tab too (a new install from 217): the $($tabs.TabCount) tabs end at $($last.Right) px of $($tabs.Width) px$(if ($last.Right -gt $tabs.Width) { ': Windows shows its scroll arrows at this width' })"
                $wide = [int][Math]::Ceiling($last.Right / [double]$tabs.Width * 420)
                Write-Host "     all six labels show in a pane at least $wide px wide (at 100%)"
            } catch { Write-Host "     (six tabs not measured: $($_.Exception.Message))" }
        }
        Check-Bars 'with comments'
        Check-Stack 'with comments'
        $h = @('termlens', 'evertm', 'comments') | ForEach-Object { (BoxPanel $tab $_).Height }; $sum = $h[0] + $h[1] + $h[2]
        Check ([Math]::Abs($h[0] / $sum - 0.40) -lt 0.01 -and [Math]::Abs($h[1] / $sum - 0.45) -lt 0.01 -and [Math]::Abs($h[2] / $sum - 0.15) -lt 0.01) "S @${tag}: the boxes have their shares 40:45:15 ($($h -join ', ') px)"
        $dividers = Field $tab '_dividers'
        Check ($dividers[0].Height -eq [int][Math]::Round(5 * $k) -and $dividers[1].Height -eq $dividers[0].Height) "S @${tag}: the dividers are $($dividers[0].Height) px (5 px at 100%)"
        $slack = @('termlens', 'evertm', 'comments') | ForEach-Object { $b = Box $tab $_; (Field $b 'Panel').ClientSize.Height - $(if ($_ -eq 'termlens') { 0 } else { (Field $b 'Bar').Height }) - (Field $b 'Content').Height }
        Check (@($slack | Where-Object { [Math]::Abs($_) -gt 1 }).Count -eq 0) "S @${tag}: TermLens, EverTM Matches and the comments each fill their box below its title bar"

        function Save-Picture([string]$name) {
            $form.Refresh(); Pump
            if (-not (Test-Path -LiteralPath $Pictures)) { New-Item -ItemType Directory -Force -Path $Pictures | Out-Null }
            $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
            $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
            # DrawToBitmap paints TermLens's floating buttons (gear, help, the box arrow) UNDER its header, so they
            # are painted again here, where they are on screen.
            foreach ($b in @((Field $parts.Panel '_btnSettings'), (Field $parts.Panel '_btnHelp'), (Field $parts.Panel '_btnBoxMenu'))) {
                if (-not $b -or -not $b.Visible) { continue }
                $at = $b.PointToScreen([Drawing.Point]::Empty)
                $b.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(($at.X - $form.Left), ($at.Y - $form.Top), $b.Width, $b.Height)))
            }
            $png = Join-Path $Pictures ("matches-tab-" + ($tag -replace '[% ]+', '-').Trim('-') + $name + ".png"); $bmp.Save($png); $bmp.Dispose()
            Write-Host "     picture: $png ($($form.Width) x $($form.Height))"
        }
        Save-Picture ''

        [void]$parts.TermLens.UpdateComments((Comment-List @()), $true); Pump
        Check-Bars 'comments folded'
        Check-Stack 'comments folded'
        Check ([Math]::Abs((BoxPanel $tab 'comments').Height - (Field (Box $tab 'comments') 'Bar').Height) -le 2) "S @${tag}: the folded comments box is just its title bar ($((BoxPanel $tab 'comments').Height) px)"
        Save-Picture '-no-comments'

        [void]$tab.MoveBox('comments', -1); [void]$parts.TermLens.UpdateComments((Sample-Comments), $true); Pump
        Check-Bars 'comments in the middle'
        Check-Stack 'comments in the middle'
        Save-Picture '-comments-in-the-middle'
        $form.Close(); $form.Dispose()
    }

    # ================================================================== F, G: on for a new install; the offer to an existing one
    'defaults' {
        Write-Host "--- F: on for a new install, off for an existing one"
        # First touch of the settings in this process: an unreadable file, so the very first load fails.
        $data = Use-DataRoot 'unreadable' $true
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "chatFontSize": 9'
        Check (-not (Settings).MatchesInAssistantTab) "F1 a settings file that cannot be read counts as an existing user: the setting is off"
        Check (-not (Settings).SuperSearchInAssistantTab -and (Settings).EverTmPaneStudioTms) "F1a ... SuperSearch stays in its own pane too; the Studio TMs, never chosen, are on"

        [void](Use-DataRoot 'newinstall' $true)
        Check (-not (Test-Path -LiteralPath (SettingsPath))) "F2 a new install has no settings file"
        Check ((Reload-Settings).MatchesInAssistantTab) "F3 a new install has the setting on"
        $s = Settings
        Check ($s.SuperSearchInAssistantTab -and $s.EverTmPaneStudioTms) "F3b a new install also has SuperSearch as a tab and the Studio TMs in EverTM Matches on"
        Check (-not (TakeOffer) -and (OfferRecorded)) "F3a with both tabs on nothing is offered, and the offer is recorded as seen"
        Update-Settings { param($x) $x.ChatFontSize = 10 }
        $json = [IO.File]::ReadAllText((SettingsPath))
        Check ($json -match '"matchesInAssistantTab"\s*:\s*true' -and (Reload-Settings).MatchesInAssistantTab) "F4 the first save writes it as on, and it reads back on"
        Update-Settings { param($x) $x.MatchesInAssistantTab = $false }
        Check (-not (Reload-Settings).MatchesInAssistantTab) "F5 a new install that turns it off keeps it off at the next start"
        Update-Settings { param($x) $x.SuperSearchInAssistantTab = $false; $x.EverTmPaneStudioTms = $false }
        $json = [IO.File]::ReadAllText((SettingsPath)); $s = Reload-Settings
        Check (-not $s.SuperSearchInAssistantTab -and -not $s.EverTmPaneStudioTms -and $json -match '"superSearchInAssistantTab"\s*:\s*false' -and $json -match '"everTmPaneStudioTms"\s*:\s*false') "F5a SuperSearch as a tab and the Studio TMs, switched off, are written as off and stay off at the next start"
        Check (-not (TakeOffer)) "F6 ... and is not offered it afterwards (it had the tab on at a start before)"

        Write-Host "--- G: the one-time offer to an existing user"
        [void](Use-DataRoot 'existing' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "chatFontSize": 9 }'
        Check (-not (Reload-Settings).MatchesInAssistantTab) "G1 a settings file from before 217 has the setting off"
        $s = Settings
        Check (-not $s.SuperSearchInAssistantTab -and $s.EverTmPaneStudioTms) "G1a ... SuperSearch stays in its own pane, and the Studio TMs, never chosen, are on"
        Check ((Licensed) -and (TakeOffer) -eq 3) "G2 with a licence, the offer is shown, for both tabs"
        Check ((OfferRecorded) -and -not (TakeOffer)) "G3 it is recorded before it is shown, and not shown a second time"
        Check (-not (Reload-Settings).MatchesInAssistantTab) "G4 showing it changes no setting"
        $before = Active   # decided as at a start, with the setting off
        $saved = AcceptOffer 3
        $s = Reload-Settings; $json = [IO.File]::ReadAllText((SettingsPath))
        Check ($saved -and $s.MatchesInAssistantTab -and $s.SuperSearchInAssistantTab -and $json -match '"matchesInAssistantTab"\s*:\s*true' -and $json -match '"superSearchInAssistantTab"\s*:\s*true') "G5 Turn on with both ticked: both settings are on and saved"
        Check (-not $before -and -not (Active)) "G6 ... but nothing moves until the next start (decided once a session)"

        [void](Use-DataRoot 'existing-readonly' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0 }'
        [void](Reload-Settings)
        $ann = Join-Path (Split-Path -Parent (SettingsPath)) 'announcements.json'
        New-Item -ItemType Directory -Force -Path $ann | Out-Null   # a folder where the file should be: it can be neither read nor written
        $first = TakeOffer; $second = TakeOffer
        Check ($first -eq 3 -and $second -eq 3) "G7 when the record cannot be written the offer is still shown, and would be again next start rather than never ($first, $second)"

        # The texts follow the house rules.
        $fv = { param($n) [string]$MatchesT.GetField($n, $Any).GetValue($null) }
        $done = @(1, 2, 3) | ForEach-Object { [string]$MatchesT.GetMethod('OfferDone', $Any).Invoke($null, @((Offer $_))) }
        $names = @('OfferIntroBoth', 'OfferIntroMatches', 'OfferIntroSuperSearch', 'OfferMessageBoth', 'OfferMessageMatches', 'OfferMessageSuperSearch',
            'ChoiceMatchesTitle', 'ChoiceMatchesText', 'ChoiceSuperSearchTitle', 'ChoiceSuperSearchText', 'OfferAccept', 'OfferAcceptBoth', 'OfferDecline', 'OfferLinkLabel', 'OfferNotSaved')
        $all = (($names | ForEach-Object { & $fv $_ }) + $done) -join ' '
        Check (-not $all.Contains([string][char]0x2014)) "G8 no em dash in the offer"
        $both = & $fv 'OfferMessageBoth'; $m1 = & $fv 'OfferMessageMatches'; $m2 = & $fv 'OfferMessageSuperSearch'
        Check ($both.Contains('Supervertaler Assistant pane') -and $both.Contains('TermLens and EverTM Matches, on a Matches tab') -and $both.Contains('SuperSearch, as a tab') -and $m1.Contains('TermLens and EverTM Matches, on a Matches tab') -and $m2.Contains('SuperSearch, as a tab')) "G9 each text names the pane and the setting(s) to untick to go back"
        Check ($both.Contains('close and reopen Trados Studio') -and $m1.Contains('close and reopen Trados Studio') -and $m2.Contains('close and reopen Trados Studio') -and @($done | Where-Object { -not $_.Contains('Close and reopen Trados Studio') }).Count -eq 0) "G9a every offer, and every confirmation after Turn on, says Studio must be closed and reopened by the user"
        $url = { param($n) [string]$MatchesT.GetMethod('OfferUrl', $Any).Invoke($null, @((Offer $n))) }
        Check ((& $url 3) -eq 'https://docs.supervertaler.com/trados/matches-tab/' -and (& $url 1) -eq 'https://docs.supervertaler.com/trados/matches-tab/' -and (& $url 2) -eq 'https://docs.supervertaler.com/trados/supersearch/') "G10 its link goes to the Matches tab's Help page (SuperSearch's alone: SuperSearch's page)"
    }

    'upgraded' {
        Write-Host "--- F: an upgraded install keeps what its settings file says"
        [void](Use-DataRoot 'upgraded-off' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "superSearchInAssistantTab": false, "everTmPaneStudioTms": false }'
        $s = Settings
        Check (-not $s.SuperSearchInAssistantTab -and -not $s.EverTmPaneStudioTms -and -not $s.MatchesInAssistantTab) "F7 both switched off before 217: both stay off (and no Matches tab)"
        [void](Use-DataRoot 'upgraded-on' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "superSearchInAssistantTab": true, "everTmPaneStudioTms": true }'
        $s = Reload-Settings
        Check ($s.SuperSearchInAssistantTab -and $s.EverTmPaneStudioTms) "F8 both switched on before 217: both stay on"
        [void](Use-DataRoot 'upgraded-default' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "superSearchInAssistantTab": false }'
        $s = Reload-Settings
        Check (-not $s.SuperSearchInAssistantTab -and $s.EverTmPaneStudioTms) "F9 a 216 file as it was saved (SuperSearch false is always written, the Studio TMs only when chosen): SuperSearch stays in its own pane, the Studio TMs come on"
    }

    'offer-choices' {
        Write-Host "--- H: what the notice offers, and either tab without the other"
        [void](Use-DataRoot 'h-matches-on' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "matchesInAssistantTab": true, "superSearchInAssistantTab": false }'
        [void](Reload-Settings)
        Check ((TakeOffer) -eq 2) "H1 Matches tab on, SuperSearch in its own pane: only SuperSearch as a tab is offered"
        [void](Use-DataRoot 'h-supersearch-on' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "superSearchInAssistantTab": true }'
        [void](Reload-Settings)
        Check ((TakeOffer) -eq 1) "H2 SuperSearch already a tab, no Matches tab: only the Matches tab is offered"
        [void](Use-DataRoot 'h-both-on' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "matchesInAssistantTab": true, "superSearchInAssistantTab": true }'
        [void](Reload-Settings)
        Check (-not (TakeOffer) -and (OfferRecorded)) "H3 both tabs on: nothing is offered, and it is recorded as seen"
        [void](Use-DataRoot 'h-saw-old-notice' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "matchesInAssistantTab": true, "superSearchInAssistantTab": false }'
        [void](Reload-Settings)
        MarkSeen 'matches-tab-offer-217'
        Check ((TakeOffer) -eq 2) "H4 someone who saw the earlier Matches-only notice (test builds) is offered SuperSearch as a tab once"

        [void](Use-DataRoot 'h-only-supersearch' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0 }'
        [void](Reload-Settings)
        $dlg = OfferDialog 3
        $boxes = @(); $stack = @($dlg)
        while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($k in $c.Controls) { $stack += $k; if ($k -is [Windows.Forms.CheckBox]) { $boxes += $k } } }
        Check ($boxes.Count -eq 2 -and $boxes[0].Checked -and $boxes[1].Checked) "H5 with both offered: two tick boxes, both ticked to start with"
        $boxes[0].Checked = $false
        $chosen = [int]$MatchesT.GetMethod('Chosen', $Any).Invoke($null, @($dlg, (Offer 3)))
        Check ($chosen -eq 2) "H6 Matches tab unticked: only SuperSearch as a tab is accepted ($chosen)"
        $saved = AcceptOffer $chosen
        $s = Reload-Settings
        Check ($saved -and $s.SuperSearchInAssistantTab -and -not $s.MatchesInAssistantTab) "H7 ... and only that setting changes"
        $boxes[1].Checked = $false
        Check (-not $dlg.AcceptButton.Enabled) "H8 with nothing ticked, Turn on is greyed out"
        $boxes[0].Checked = $true
        Check ($dlg.AcceptButton.Enabled -and [int]$MatchesT.GetMethod('Chosen', $Any).Invoke($null, @($dlg, (Offer 3))) -eq 1) "H9 only the Matches tab ticked: only it is accepted"
        $dlg.Dispose()
        $one = OfferDialog 2; $n = 0; $stack = @($one)
        while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($k in $c.Controls) { $stack += $k; if ($k -is [Windows.Forms.CheckBox]) { $n++ } } }
        Check ($n -eq 0 -and $one.Text -and [int]$MatchesT.GetMethod('Chosen', $Any).Invoke($null, @($one, (Offer 2))) -eq 2) "H10 with one tab offered: no tick boxes, Turn it on accepts that one"
        $one.Dispose()

        Write-Host "--- H: failure paths"
        # The once-a-session settings warning counts as shown, so no message box can appear during the test.
        (T 'Supervertaler.Trados.Settings.SettingsService').GetField('_saveFailureShown', $Any).SetValue($null, 1)
        [void](Use-DataRoot 'h-readonly-settings' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0 }'
        [void](Reload-Settings)
        $sp = SettingsPath
        $dir = Split-Path -Parent $sp
        # A read-only settings file: the save cannot replace it.
        Get-Item -LiteralPath $sp | ForEach-Object { $_.IsReadOnly = $true }
        $saved = AcceptOffer 3
        Get-Item -LiteralPath $sp | ForEach-Object { $_.IsReadOnly = $false }
        $s = Reload-Settings
        Check (-not $saved -and -not $s.MatchesInAssistantTab -and -not $s.SuperSearchInAssistantTab) "H11 settings that cannot be saved: Turn on reports it ($saved), and after a restart nothing has changed"
        $notSaved = [string]$MatchesT.GetField('OfferNotSaved', $Any).GetValue($null)
        Check ($notSaved.Contains('could not save') -and -not $notSaved.Contains('reopen')) "H12 ... and the user is told so, not told to restart"

        [void](Use-DataRoot 'h-unreadable' $true)
        Write-SettingsFile '{ "uiScaleFactor": 1.0, "matchesInAssistantTab": tr'
        [void](Reload-Settings)
        Check ((TakeOffer) -eq 3) "H13 a settings file that cannot be read: an existing user, offered both tabs"
    }

    'nolicence-offer' {
        Write-Host "--- G: the offer without a licence"
        [void](Use-DataRoot 'nolicence-offer' $false)
        Write-SettingsFile '{ "uiScaleFactor": 1.0 }'
        Check (-not (Settings).MatchesInAssistantTab -and -not (Licensed)) "G11 an existing user without a licence"
        Check (-not (TakeOffer) -and -not (OfferRecorded)) "G12 is offered neither tab (they would not appear), and nothing is recorded, so it is offered once they have one"
    }

    # The offer's dialogue, off-screen, at the scaling of this process.
    'offerdialog' {
        $k = if ($Simulate) { $Simulate / 100.0 } else { 1.0 }
        $tag = if ($DpiAware) { "real $([int]([Drawing.Graphics]::FromHwnd([IntPtr]::Zero).DpiX * 100 / 96))%" } else { "$Simulate%$(if ($Simulate -ne 100) { ' simulated' })" }
        Write-Host "--- G: the offer's dialogue ($tag)"
        [void](Use-DataRoot "offerdialog-$Simulate-$([int][bool]$DpiAware)" $true)
        $g = { param($n) [string]$MatchesT.GetField($n, $Any).GetValue($null) }
        foreach ($variant in @(@(3, 'both', 'OfferAcceptBoth'), @(1, 'matches', 'OfferAccept'), @(2, 'supersearch', 'OfferAccept'))) {
            $items = $variant[0]; $vn = $variant[1]
            $dlg = OfferDialog $items
            if ($k -ne 1.0) {
                # 125% in this 96 DPI process: fonts are in points, so they grow as they would at 120 DPI;
                # sizes in pixels (widths, margins, the column) are scaled as the form's DPI scaling does it.
                # Every font is noted before any changes: a control that inherits its parent's font would otherwise grow twice.
                $all = @(); $stack = @($dlg)
                while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($kid in $c.Controls) { $stack += $kid }; $all += ,@($c, $c.Font) }
                foreach ($pair in $all) { $pair[0].Font = New-Object Drawing.Font($pair[1].FontFamily, [single]($pair[1].SizeInPoints * $k), $pair[1].Style) }
                $dlg.Scale((New-Object Drawing.SizeF([single]$k, [single]$k)))
            }
            $dlg.StartPosition = 'Manual'; $dlg.Location = New-Object Drawing.Point(-9000, -9000)
            $dlg.Show(); Pump
            if ($k -ne 1.0) { . (Join-Path $PSScriptRoot 'uncap_window.ps1'); Uncap-Window $dlg }
            $buttons = @(); $labels = @(); $boxes = @(); $stack = @($dlg)
            while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($kid in $c.Controls) { $stack += $kid
                if ($kid -is [Windows.Forms.Button]) { $buttons += $kid } elseif ($kid -is [Windows.Forms.CheckBox]) { $boxes += $kid } elseif ($kid -is [Windows.Forms.Label]) { $labels += $kid } } }
            $accept = $buttons | Where-Object { $_.Text -eq (& $g $variant[2]) }
            $decline = $buttons | Where-Object { $_.Text -eq (& $g 'OfferDecline') }
            Check ($buttons.Count -eq 2 -and $accept -and $decline -and [object]::ReferenceEquals($dlg.AcceptButton, $accept) -and [object]::ReferenceEquals($dlg.CancelButton, $decline)) "G13 ${vn}: $($accept.Text) and Not now; Enter turns on, Esc is Not now"
            Check ($boxes.Count -eq $(if ($items -eq 3) { 2 } else { 0 })) "G14 ${vn}: $($boxes.Count) tick boxes"
            $outside = @(($buttons + $boxes + $labels) | Where-Object {
                $r = $dlg.RectangleToClient($_.RectangleToScreen($_.ClientRectangle))
                $r.Left -lt 0 -or $r.Right -gt $dlg.ClientSize.Width -or $r.Bottom -gt $dlg.ClientSize.Height -or ($_ -isnot [Windows.Forms.Label] -and $_.Width -lt $_.GetPreferredSize([Drawing.Size]::Empty).Width) })
            Check ($outside.Count -eq 0) "G15 ${vn}: buttons, tick boxes and texts whole and inside the dialogue ($($dlg.ClientSize.Width) x $($dlg.ClientSize.Height) px)$(if ($outside.Count) { ': ' + (($outside | ForEach-Object { $_.Text }) -join ' | ') })"
            $cut = @($labels | Where-Object { $_.Height -lt $_.GetPreferredSize((New-Object Drawing.Size($_.Width, 0))).Height - 1 })
            Check ($cut.Count -eq 0) "G16 ${vn}: no text cut off ($($labels.Count) labels)"
            $bmp = New-Object Drawing.Bitmap($dlg.Width, $dlg.Height); $dlg.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $dlg.Width, $dlg.Height)))
            $scaleName = if ($DpiAware) { 'real' } else { "$Simulate" }
            $bmp.Save((Join-Path $Pictures "offer-$vn-$scaleName.png")); $bmp.Dispose()
            $accept.PerformClick(); Pump
            Check ($dlg.DialogResult -eq [Windows.Forms.DialogResult]::Yes) "G17 ${vn}: $($accept.Text) closes it with Yes"
            $dlg.Close(); $dlg.Dispose()
        }

        # The existing one-button notice (the SuperMemory announcement) is unchanged.
        $DlgT = T 'Supervertaler.Trados.Controls.AnnouncementDialog'
        $old = [Activator]::CreateInstance($DlgT, [object[]]@('intro', 'message', 'https://example.invalid/', 'Read', 'Got it', $null, $null))
        $n = 0; $stack = @($old)
        while ($stack.Count) { $c = $stack[0]; $stack = @($stack | Select-Object -Skip 1); foreach ($kid in $c.Controls) { $stack += $kid; if ($kid -is [Windows.Forms.Button] -or $kid -is [Windows.Forms.CheckBox]) { $n++ } } }
        Check ($n -eq 1 -and $old.AcceptButton -eq $null) "G18 a notice without a second button still has just Got it"
        $old.Dispose()
    }

    default { throw "unknown case $Case" }
    }
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
