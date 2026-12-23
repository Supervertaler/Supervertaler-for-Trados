# The "? Help" link on each section heading of the Settings dialogue (216).
#
# Each link opens the Help site at the heading that explains its section. The
# targets are one table, SettingsHelpLinks.All in the plugin. This test reads
# that table from the BUILT plugin and fails when:
#   - a target's page is not a file in the Help repo, or has no heading that
#     gives the anchor (checked against the Help repo's files; no web requests);
#   - the dialogue does not show exactly the table's links, each on the line of
#     its own heading, on its own tab;
#   - a link is cut off, overlaps its heading or is narrower than its text, at
#     the dialogue's default size and at its narrowest, at each scaling;
#   - F1 or the title bar's ? menu opens, on any tab, a page other than that
#     tab's own (they went by tab number until 216, and were one tab out);
#   - Tab does not reach a link, or Enter or Space on it does not open its page;
#   - a browser that will not start makes anything throw.
# Nothing is opened in a browser: the plugin's test hook takes the URL instead.
#
# Anchors are made the way the Help site (Astro Starlight, github-slugger) makes
# them: lower case, punctuation dropped, each space a hyphen, and "-1", "-2" for
# a heading text that is on the page more than once.
#
# Scalings: a DPI-unaware process (96 DPI), a DPI-aware one (the main screen's
# real DPI) and, simulated in a 96 DPI process, -Scales (default 125,250).
# A fixed handful of links per tab: nothing here grows with the user's data.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\settings_help_links_test.ps1 [-Dll <path>] [-HelpRepo <folder>] [-Scales 125,250]
# -HelpRepo: the Supervertaler-Help checkout to check against. Default: the
# folder Supervertaler-Help beside this repository.
param(
    [string]$Dll,
    [string]$HelpRepo,
    [string]$Root = (Join-Path $env:TEMP "sv-settings-help-links-test"),
    [string]$Scales = '125,250',
    [switch]$Child,
    [switch]$DpiAware,
    [switch]$Targets,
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
    if (-not $HelpRepo) { $HelpRepo = Join-Path (Split-Path -Parent $repo) 'Supervertaler-Help' }
    if (-not (Test-Path -LiteralPath (Join-Path $HelpRepo 'trados'))) { throw "No Help repo at $HelpRepo (pass -HelpRepo)" }
    $HelpRepo = [IO.Path]::GetFullPath($HelpRepo)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $runs = @(, @('-Targets')) + @(, @('-DpiAware'))
    foreach ($pct in ($Scales -split ',' | Where-Object { $_.Trim() } | ForEach-Object { [int]$_.Trim() })) { $runs += , @('-Simulate', "$pct") }
    $total = 0; $failed = 0; $bad = $false
    foreach ($extra in $runs) {
        $a2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root, '-HelpRepo', $HelpRepo) + $extra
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
Add-Type -Namespace Native -Name Msg -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern System.IntPtr SendMessage(System.IntPtr hWnd, int msg, System.IntPtr wParam, System.IntPtr lParam);'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
$script:threadErrors = New-Object Collections.ArrayList
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) [void]$script:threadErrors.Add($e.Exception.Message) })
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

# The anchors of a Help page, as the site makes them.
function Get-Anchors([string]$file) {
    $seen = @{}; $anchors = @{}; $fence = $false
    foreach ($line in [IO.File]::ReadAllLines($file)) {
        if ($line -match '^\s*(```|~~~)') { $fence = -not $fence; continue }
        if ($fence -or $line -notmatch '^#{1,6}\s+(.+?)\s*#*\s*$') { continue }
        $text = $Matches[1]
        $text = [regex]::Replace($text, '!?\[([^\]]*)\]\([^)]*\)', '$1')   # links: their text
        $text = [regex]::Replace($text, '<[^>]+>', '')                     # inline HTML
        $text = $text -replace '[*`~]', ''                                 # emphasis and code marks (underscores are kept by the slugger)
        $slug = $text.ToLowerInvariant()
        $slug = [regex]::Replace($slug, '[^\p{L}\p{M}\p{N}\p{Pc}\- ]', '')
        $slug = $slug -replace ' ', '-'
        if ($seen.ContainsKey($slug)) { $n = $seen[$slug] + 1; $seen[$slug] = $n; $slug = "$slug-$n" } else { $seen[$slug] = 0 }
        $anchors[$slug] = $true
    }
    return $anchors
}
function Get-HelpFile([string]$page) {
    $rel = $page.Trim('/') -replace '/', '\'
    foreach ($c in @("$rel.md", "$rel.mdx", "$rel\README.md", "$rel\index.md", "$rel\index.mdx")) {
        $f = Join-Path $HelpRepo $c
        if (Test-Path -LiteralPath $f) { return $f }
    }
    return $null
}

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    # Its own data folder, never the real one.
    $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$Root)) | Out-Null

    $linksT = $plugin.GetType('Supervertaler.Trados.Settings.SettingsHelpLinks', $true)
    $table = @($linksT.GetProperty('All').GetValue($null, $null))
    $helpT = $plugin.GetType('Supervertaler.Trados.Core.HelpSystem', $true)
    $hook = $helpT.GetField('OpenUrlForTests', $Any)
    $script:opened = New-Object Collections.ArrayList
    $record = [Action[string]] { param($u) [void]$script:opened.Add($u) }
    $hook.SetValue($null, $record)

    if ($Targets) {
        Write-Host "--- link targets against $HelpRepo"
        Check ($table.Count -ge 10) "the table has its links ($($table.Count))"
        $keys = @{}
        foreach ($s in $table) {
            $name = "$($s.Tab) > $($s.Heading)"
            Check (-not $keys.ContainsKey($name)) "$name is in the table once"
            $keys[$name] = $true
            $page, $anchor = "$($s.Topic)" -split '#', 2
            $file = Get-HelpFile $page
            if (-not $file) { Check $false "$name -> $($s.Topic): the page is a file in the Help repo"; continue }
            if (-not $anchor) { Check $false "$name -> $($s.Topic): names a heading, not just a page"; continue }
            $anchors = Get-Anchors $file
            Check ($anchors.ContainsKey($anchor)) "$name -> $($s.Topic)  ($($file.Substring($HelpRepo.Length + 1)))"
        }
        # The check must be able to fail: a page and an anchor that do not exist.
        Check (-not (Get-HelpFile 'trados/settings/no-such-page/')) "a page that does not exist is not found"
        Check (-not (Get-Anchors (Get-HelpFile 'trados/settings/general/')).ContainsKey('no-such-heading')) "a heading that does not exist is not found"
    }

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
    Write-Host "--- $tag"

    $svc = $plugin.GetType('Supervertaler.Trados.Settings.SettingsService', $true)
    $settings = $svc.GetProperty('Current').GetValue($null, $null)
    $settings.SettingsFormWidth = 0; $settings.SettingsFormHeight = 0
    $formT = $plugin.GetType('Supervertaler.Trados.Settings.TermLensSettingsForm', $true)
    $form = $formT.GetConstructors()[0].Invoke(@($null, 0))
    $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
    $form.Location = New-Object Drawing.Point(-8000, -8000)   # off every screen
    $form.ShowInTaskbar = $false
    function All-Controls($root) {
        $list = New-Object Collections.ArrayList; $queue = New-Object Collections.Queue; $queue.Enqueue($root)
        while ($queue.Count) { $c = $queue.Dequeue(); [void]$list.Add($c); foreach ($x in $c.Controls) { $queue.Enqueue($x) } }
        return , $list
    }
    $all = All-Controls $form
    if ($Simulate) {
        # What Windows does at k x 96 DPI: every font in points comes out k times larger.
        $ownFont = [Windows.Forms.Control].GetMethod('ShouldSerializeFont', $Any)
        $grids = @($all | Where-Object { $_ -is [Windows.Forms.DataGridView] })
        $headerFonts = @($grids | ForEach-Object { $_.ColumnHeadersDefaultCellStyle.Font })
        function Bigger($f) { New-Object Drawing.Font($f.FontFamily, [single]($f.Size * $k), $f.Style, $f.Unit) }
        foreach ($c in @($all | Where-Object { $_ -eq $form -or $ownFont.Invoke($_, @()) })) { if ($c.Font.Unit -ne [Drawing.GraphicsUnit]::Pixel) { $c.Font = Bigger $c.Font } }
        for ($i = 0; $i -lt $grids.Count; $i++) { if ($headerFonts[$i]) { $grids[$i].ColumnHeadersDefaultCellStyle.Font = Bigger $headerFonts[$i] } }
    }
    function Settle {
        [Windows.Forms.Application]::DoEvents(); $form.PerformLayout(); [Windows.Forms.Application]::DoEvents()
        if ($Simulate) { for ($i = $all.Count - 1; $i -ge 0; $i--) { $all[$i].PerformLayout() }; [Windows.Forms.Application]::DoEvents() }
    }
    $form.Show(); Settle
    $tabs = $form.GetType().GetField('_tabControl', $Any).GetValue($form)
    $sectionT = $plugin.GetType('Supervertaler.Trados.Settings.SettingsHelpSection', $true)

    # The dialogue's heading links, tab by tab. A section shown only for some
    # choices (the custom endpoint) is made visible to be measured.
    $found = New-Object Collections.ArrayList
    foreach ($page in $tabs.TabPages) {
        $tabs.SelectedTab = $page; Settle
        foreach ($c in (All-Controls $page)) {
            if ($c -isnot [Windows.Forms.LinkLabel]) { continue }
            if ($c.Tag -ne $null -and $sectionT.IsInstanceOfType($c.Tag)) {
                if (-not $c.Parent.Visible) { $c.Parent.Visible = $true }
                [void]$found.Add([pscustomobject]@{ Page = $page; Link = $c; Section = $c.Tag })
            } elseif ($c.Text -eq '? Help') {
                Check $false "a '? Help' link on the $($page.Text) tab that is not in the table"
            }
        }
    }
    Settle
    Check ($found.Count -eq $table.Count) "the dialogue shows the table's links: $($found.Count) of $($table.Count)"
    $inOrder = $true
    for ($i = 0; $i -lt [Math]::Min($found.Count, $table.Count); $i++) { if (-not [object]::ReferenceEquals($found[$i].Section, $table[$i])) { $inOrder = $false } }
    Check $inOrder "in the table's order, each once"
    $rightPlace = @($found | Where-Object {
        $heading = $_.Link.Parent.GetControlFromPosition(0, 0)
        $_.Page.Text -eq $_.Section.Tab -and $heading -is [Windows.Forms.Label] -and $heading.Text -eq $_.Section.Heading -and $heading.Font.Bold
    })
    Check ($rightPlace.Count -eq $found.Count) "each on the line of its own bold heading, on its own tab ($($rightPlace.Count) of $($found.Count))"

    # General > Supervertaler Assistant pane (217): one lead line with the restart note, then the two tick
    # boxes, short, indented alike, each whole, in this order, and no second restart note between them.
    $tabs.SelectedTab = $tabs.TabPages[0]; Settle
    $ss = $form.GetType().GetField('_chkSuperSearchInTab', $Any).GetValue($form); $mt = $form.GetType().GetField('_chkMatchesTab', $Any).GetValue($form)
    $group = $ss.Parent
    $lead = @($group.Controls | Where-Object { $_ -is [Windows.Forms.Label] -and $_.Text -eq 'Show in the Supervertaler Assistant pane (restart required):' })
    $paneHeading = @($found | Where-Object { $_.Section.Heading -eq 'Supervertaler Assistant pane' })
    $bad = @()
    if ($lead.Count -ne 1) { $bad += "lead line found $($lead.Count) times" }
    if ($paneHeading.Count -ne 1) { $bad += 'no heading "Supervertaler Assistant pane" with a Help link' }
    if ($ss.Text -ne 'SuperSearch, as a tab' -or $mt.Text -ne 'TermLens and EverTM Matches, on a Matches tab') { $bad += "labels '$($ss.Text)' / '$($mt.Text)'" }
    if ($lead.Count -eq 1 -and $paneHeading.Count -eq 1) {
        $l = $lead[0]; $hTop = $paneHeading[0].Link.Parent.Top
        $rows = @($group.GetRow($paneHeading[0].Link.Parent), $group.GetRow($l), $group.GetRow($ss), $group.GetRow($mt))
        if (($rows -join ',') -ne (($rows[0]..($rows[0] + 3)) -join ',')) { $bad += "not four rows in a row (rows $($rows -join ','))" }
        if (-not ($hTop -lt $l.Top -and $l.Bottom -le $ss.Top -and $ss.Bottom -le $mt.Top)) { $bad += "overlap (heading $hTop, lead $($l.Top)-$($l.Bottom), boxes $($ss.Top)-$($ss.Bottom) and $($mt.Top)-$($mt.Bottom))" }
        foreach ($c in @($l, $ss, $mt)) { $p = $c.GetPreferredSize([Drawing.Size]::Empty); if ($c.Width -lt $p.Width -or $c.Height -lt $p.Height) { $bad += "'$($c.Text)' is $($c.Width) x $($c.Height) px, needs $($p.Width) x $($p.Height)" }; if ($c.Right -gt $group.ClientSize.Width) { $bad += "'$($c.Text)' runs past the page" } }
        if ($ss.Left -ne $mt.Left -or $ss.Left -le $l.Left) { $bad += "boxes not indented alike under the lead line (lead $($l.Left), boxes $($ss.Left) and $($mt.Left))" }
    }
    Check ($bad.Count -eq 0) "General > Supervertaler Assistant pane: lead line with the restart note, then 'SuperSearch, as a tab' and 'TermLens and EverTM Matches, on a Matches tab', whole and indented alike$(if ($bad.Count) { ' - ' + ($bad -join '; ') })"

    # Layout, at the default size and at the narrowest the dialogue allows.
    $default = $form.Size
    foreach ($size in @(@('default size', $default), @('narrowest', $form.MinimumSize))) {
        $form.Size = $size[1]; Settle
        $problems = New-Object Collections.ArrayList; $scrolled = 0; $wrapped = 0
        foreach ($f in $found) {
            $tabs.SelectedTab = $f.Page; Settle
            $link = $f.Link; $name = "$($f.Section.Tab) > $($f.Section.Heading)"
            $heading = $link.Parent.GetControlFromPosition(0, 0)
            $lr = $link.RectangleToScreen($link.ClientRectangle); $hr = $heading.RectangleToScreen($heading.ClientRectangle)
            if ($link.Width -lt $link.PreferredSize.Width) { [void]$problems.Add("$name`: link $($link.Width) px wide, its text needs $($link.PreferredSize.Width)") }
            # A heading too long for a narrow dialogue wraps onto a second line; it must then be tall enough for it.
            $fit = $heading.GetPreferredSize((New-Object Drawing.Size($heading.Width, 0)))
            if ($heading.Width -lt $heading.PreferredSize.Width) { $wrapped++ }
            if ($heading.Width -lt $heading.PreferredSize.Width -and ($heading.Height -lt $fit.Height -or $fit.Width -gt $heading.Width)) { [void]$problems.Add("$name`: heading $($heading.Width) x $($heading.Height) px, its text needs $($fit.Width) x $($fit.Height)") }
            if ($hr.Right -gt $lr.Left) { [void]$problems.Add("$name`: the heading runs $($hr.Right - $lr.Left) px into the link") }
            if ([Math]::Abs(($lr.Top + $lr.Bottom) - ($hr.Top + $hr.Bottom)) -gt $hr.Height) { [void]$problems.Add("$name`: the link is not on the heading's line") }
            # Cut off: beyond an ancestor's edge. Under a scrolling ancestor, beyond
            # what it can scroll to; a link it must scroll sideways to is counted.
            $a = $link.Parent
            while ($a -and $a -ne $form) {
                $ar = $a.RectangleToScreen($a.ClientRectangle)
                if ($a -is [Windows.Forms.ScrollableControl] -and $a.AutoScroll) {
                    $content = $a.RectangleToScreen($a.DisplayRectangle)
                    if ($lr.Right -gt [Math]::Max($content.Right, $ar.Right) + 1) { [void]$problems.Add("$name`: link beyond what the tab can scroll to") }
                    elseif ($lr.Right -gt $ar.Right + 1) { $scrolled++ }
                } elseif ($lr.Right -gt $ar.Right + 1 -or $lr.Left -lt $ar.Left - 1) { [void]$problems.Add("$name`: link cut off by its $($a.GetType().Name)") }
                $a = $a.Parent
            }
        }
        foreach ($p in $problems) { Write-Host "     $p" }
        Check ($problems.Count -eq 0) "$($size[0]) ($($form.Width) x $($form.Height)): no link cut off, too narrow or on its heading$(if ($scrolled) { " ($scrolled reached by scrolling the tab sideways)" })$(if ($wrapped) { " ($wrapped long heading wraps onto two lines)" })"
    }
    $form.Size = $default; Settle

    # Keyboard. Tab order: each link is a tab stop, straight after nothing of a
    # later section, i.e. in the order of the headings.
    # As Tab goes: a panel that manages its own focus (a UserControl) is walked by itself.
    function Add-TabStops($container, $into) {
        $c = $container.GetNextControl($container, $true); $guard = 0
        while ($c -and $guard++ -lt 5000) {
            if ($c -is [Windows.Forms.ContainerControl]) { Add-TabStops $c $into }
            elseif ($c.TabStop -and $c.CanSelect) { [void]$into.Add($c) }
            $c = $container.GetNextControl($c, $true)
        }
    }
    $orderOk = $true; $stops = 0
    foreach ($page in $tabs.TabPages) {
        $tabs.SelectedTab = $page; Settle
        $mine = @($found | Where-Object { $_.Page -eq $page } | ForEach-Object { $_.Link })
        if (-not $mine.Count) { continue }
        # A link becomes a tab stop when it is first painted; off-screen nothing paints by itself.
        $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
        $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height))); $bmp.Dispose()
        $walk = New-Object Collections.ArrayList; Add-TabStops $page $walk
        $seen = @($walk | Where-Object { $_ -is [Windows.Forms.LinkLabel] -and $mine -contains $_ })
        $stops += $seen.Count
        if ($seen.Count -ne $mine.Count) { $orderOk = $false; Write-Host "     $($page.Text): Tab reaches $($seen.Count) of $($mine.Count) links" }
        for ($i = 0; $i -lt [Math]::Min($seen.Count, $mine.Count); $i++) { if (-not [object]::ReferenceEquals($seen[$i], $mine[$i])) { $orderOk = $false } }
    }
    Check ($orderOk -and $stops -eq $found.Count) "Tab reaches every link, in the order of the headings ($stops)"

    # Enter and Space, as the dialogue hands a key to the control with the focus.
    function Press($link, [int]$vk) {
        # WinForms reads Shift, Ctrl and Alt from the real keyboard: wait out a key the person at it is holding.
        for ($w = 0; $w -lt 100 -and [Windows.Forms.Control]::ModifierKeys -ne [Windows.Forms.Keys]::None; $w++) { Start-Sleep -Milliseconds 100 }
        $m = [Windows.Forms.Message]::Create($link.Handle, 0x100, [IntPtr]$vk, [IntPtr]::Zero)
        if (-not $link.PreProcessMessage([ref]$m)) { [void][Native.Msg]::SendMessage($link.Handle, 0x100, [IntPtr]$vk, [IntPtr]::Zero) }
        [Windows.Forms.Application]::DoEvents()
    }
    $enterOk = 0; $spaceOk = 0
    foreach ($f in $found) {
        $tabs.SelectedTab = $f.Page; Settle
        $want = 'https://docs.supervertaler.com/' + $f.Section.Topic
        $form.ActiveControl = $f.Link
        $script:opened.Clear(); Press $f.Link 13
        if ($script:opened.Count -eq 1 -and $script:opened[0] -eq $want) { $enterOk++ } else { Write-Host "     Enter on $($f.Section.Heading): opened '$($script:opened -join "', '")', expected $want" }
        $script:opened.Clear(); Press $f.Link 32
        if ($script:opened.Count -eq 1 -and $script:opened[0] -eq $want) { $spaceOk++ } else { Write-Host "     Space on $($f.Section.Heading): opened '$($script:opened -join "', '")', expected $want" }
    }
    Check ($enterOk -eq $found.Count) "Enter on a link opens its page ($enterOk of $($found.Count))"
    Check ($spaceOk -eq $found.Count) "Space on a link opens its page ($spaceOk of $($found.Count))"
    Check ($form.Visible -and $form.DialogResult -eq [Windows.Forms.DialogResult]::None) "Enter on a link does not press OK"

    # The title bar's ? menu and F1: each tab opens its own page, whatever its
    # position. (GroupShare, Library, Licence and Backup opened their neighbour's
    # until 216: the pages were looked up by tab number.)
    $tabTopics = [ordered]@{
        'General' = 'trados/settings/general/'; 'Termbases' = 'trados/settings/termlens/'; 'AI Settings' = 'trados/settings/ai-settings/'
        'GroupShare' = 'trados/supersearch/#searching-groupshare-translation-memories'; 'Library' = 'trados/settings/prompts/'
        'Licence' = 'trados/licensing/'; 'Backup' = 'trados/settings/backup/'
    }
    Check ($tabs.TabPages.Count -eq $tabTopics.Count) "the test knows every tab ($($tabs.TabPages.Count))"
    $cmdKey = $form.GetType().GetMethod('ProcessCmdKey', $Any); $buildMenu = $form.GetType().GetMethod('BuildHelpMenu', $Any)
    $f1Ok = 0; $menuOk = 0; $labels = @{}
    foreach ($page in $tabs.TabPages) {
        $tabs.SelectedTab = $page; Settle
        $want = 'https://docs.supervertaler.com/' + $tabTopics[$page.Text]
        $script:opened.Clear()
        $keyArgs = @([Windows.Forms.Message]::Create($form.Handle, 0x100, [IntPtr]0x70, [IntPtr]::Zero), [Windows.Forms.Keys]::F1)
        $handled = $cmdKey.Invoke($form, $keyArgs)
        if ($handled -and $script:opened.Count -eq 1 -and $script:opened[0] -eq $want) { $f1Ok++ } else { Write-Host "     F1 on $($page.Text): opened '$($script:opened -join "', '")', expected $want" }
        $script:opened.Clear()
        if (-not $buildMenu) { continue }
        $menu = $buildMenu.Invoke($form, @())
        $labels[$menu.Items[0].Text] = $true
        $menu.Items[0].PerformClick()
        if ($script:opened.Count -eq 1 -and $script:opened[0] -eq $want) { $menuOk++ } else { Write-Host "     ? menu on $($page.Text) ('$($menu.Items[0].Text)'): opened '$($script:opened -join "', '")', expected $want" }
        $menu.Dispose()
    }
    Check ($f1Ok -eq $tabs.TabPages.Count) "F1 opens each tab's own page ($f1Ok of $($tabs.TabPages.Count))"
    Check ($menuOk -eq $tabs.TabPages.Count) "the ? menu's first item opens each tab's own page ($menuOk of $($tabs.TabPages.Count))"
    Check ($labels.Count -eq $tabs.TabPages.Count) "and is named for its tab ($($labels.Count) different names)"
    if ($Targets) {
        foreach ($t in $tabTopics.GetEnumerator()) {
            $page, $anchor = "$($t.Value)" -split '#', 2
            $file = Get-HelpFile $page
            Check ($file -and (-not $anchor -or (Get-Anchors $file).ContainsKey($anchor))) "$($t.Key) tab -> $($t.Value) is in the Help repo"
        }
    }

    # A browser that will not start: nothing throws, the dialogue stays as it was.
    $script:tried = 0
    $hook.SetValue($null, [Action[string]] { param($u) $script:tried++; throw (New-Object InvalidOperationException 'no browser') })
    $threw = $null; $script:threadErrors.Clear()
    try { foreach ($f in $found) { $tabs.SelectedTab = $f.Page; $form.ActiveControl = $f.Link; Press $f.Link 13; Press $f.Link 32 } } catch { $threw = $_.Exception.Message }
    Check ($script:tried -eq 2 * $found.Count -and -not $threw -and $script:threadErrors.Count -eq 0 -and $form.Visible) "a browser that will not start: tried $($script:tried) times, nothing thrown$(if ($threw) { " - threw: $threw" })"
    $hook.SetValue($null, $record)

    $form.Close()
}
catch {
    Check $false "the test ran to its end: $($_.Exception.Message) $($_.ScriptStackTrace -replace '\s+', ' ')"
}
Write-Host "RESULT $script:checks $script:fails"
