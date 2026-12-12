# The AI Assistant's Batch Operations, Import/Export and Reports tabs at 100-250% scaling (#142).
#
# Builds each tab from the BUILT plugin in a window placed off-screen, never on screen,
# at three pane widths (narrow 300, usual 460, wide 900 logical pixels), and checks:
# no two visible sibling controls overlap, no control runs past the pane's right edge,
# no label, check box, radio button, link or button is smaller than its own text, and
# the log box keeps a usable height. Batch Operations is checked in
# Translate, Proofread, Revise and Clipboard Mode, once more after Proofread and back
# and after Revise then Proofread (three radios, 213),
# so the TMX row ("Auto-backup translations to TMX" + "Open folder...") is seen after
# it was hidden. Import/Export is checked as usual, with a merged document of 12 files
# (the file list rows in order, panel-wide, scrolling), and in a short pane (it scrolls).
# Reports is checked empty, with a proofreading report (finding cards, one with a long
# merged-document file name; two request cards, one with a section open) and with a
# Revise report (segments not answered); its header row must be as tall as its buttons.
# A label cut with "..." on purpose (AutoEllipsis) needs only one whole line.
# No control may be stretched tall, and no layout table may leave an empty band between
# rows: both are what a row that measured its wrapped text wrong looks like.
# Pictures go to -Root.
#
# Two kinds of run, as in update_dialog_scaling_test.ps1:
#  - a DPI-unaware process (96 DPI) with UiScale set as a scaled screen sets it
#    (pixels x s, font points x s): the same arithmetic Windows does at s;
#  - a DPI-aware process at the screen's real system DPI (240 on the ThinkPad panel).
#
# An overlap one pixel thick is not counted: at 100% the Import/Export status heading
# touches the first status tick box by 1 px, which nobody can see.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\assistant_tabs_scaling_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-assistant-tabs-test"),
    [switch]$Child,
    [switch]$DpiAware
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)

if (-not $Child) {
    if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Debug\Supervertaler.Trados.dll' }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $Dll = [IO.Path]::GetFullPath($Dll)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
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
# A control built outside Studio can throw from a timer; never let WinForms show that on screen.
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
function Name($c) { $t = ($c.Text -replace '\s+', ' '); "$($c.GetType().Name) '$($t.Substring(0, [Math]::Min(30, $t.Length)))'" }

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $data = Join-Path $Root 'data'; New-Item -ItemType Directory -Force -Path $data | Out-Null
    $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    $ui = $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true)
    $fSys = $ui.GetField('_systemScale', $Any); $fUser = $ui.GetField('_userFactor', $Any)

    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = [int]$g.DpiX; $g.Dispose()
    Write-Host "--- process sees $dpi DPI ($([int]($dpi * 100 / 96))%)"
    $scales = if ($DpiAware) { @([double]($dpi / 96.0)) } else { @(1.0, 1.25, 1.5, 2.0, 2.5) }

    $tabs = @(
        @{ Type = 'BatchTranslateControl'; States = @('translate', 'proofread', 'clipboard', 'proofread-and-back', 'revise', 'revise-then-proofread') },
        @{ Type = 'ImportExportControl';   States = @('default', 'multifile', 'short') },
        @{ Type = 'ReportsControl';        States = @('default', 'findings', 'revise') }
    )
    foreach ($tab in $tabs) {
        $ctlT = $plugin.GetType('Supervertaler.Trados.Controls.' + $tab.Type, $true)
        foreach ($s in $scales) {
          foreach ($paneW in @(300, 460, 900)) {
            foreach ($state in $tab.States) {
                # The current UiScale: pixels x SystemScale x UserFactor, fonts x UserFactor.
                if ($DpiAware) { $fSys.SetValue($null, [single]$s); $fUser.SetValue($null, [single]1.0) }
                else { $fSys.SetValue($null, [single]1.0); $fUser.SetValue($null, [single]$s) }
                $ctl = [Activator]::CreateInstance($ctlT)
                $form = New-Object Windows.Forms.Form
                $form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::None
                $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
                $form.Location = New-Object Drawing.Point(-9000, -9000)
                $form.ShowInTaskbar = $false
                $form.FormBorderStyle = [Windows.Forms.FormBorderStyle]::None
                $paneH = if ($state -eq 'short') { 360 } else { 640 }
                $form.ClientSize = New-Object Drawing.Size([int]($paneW * $s), [int]($paneH * $s))
                $ctl.Dock = [Windows.Forms.DockStyle]::Fill
                $form.Controls.Add($ctl)
                $form.Show(); [Windows.Forms.Application]::DoEvents()
                if ($state -like 'proofread*') { $ctlT.GetField('_rbProofread', $Any).GetValue($ctl).Checked = $true; [Windows.Forms.Application]::DoEvents() }
                if ($state -eq 'proofread-and-back') { $ctlT.GetField('_rbTranslate', $Any).GetValue($ctl).Checked = $true }
                if ($state -like 'revise*' -and $tab.Type -eq 'BatchTranslateControl') { $ctlT.GetField('_rbRevise', $Any).GetValue($ctl).Checked = $true; [Windows.Forms.Application]::DoEvents() }
                if ($state -eq 'revise-then-proofread') { $ctlT.GetField('_rbProofread', $Any).GetValue($ctl).Checked = $true }
                if ($state -eq 'clipboard') { $ctlT.GetField('_chkClipboardMode', $Any).GetValue($ctl).Checked = $true }
                if ($state -eq 'multifile') {
                    # A merged document of 12 files: more rows than the file panel shows.
                    $feT = $plugin.GetType('Supervertaler.Trados.Controls.ImportExportControl+FileEntry', $true)
                    $files = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($feT))
                    for ($n = 1; $n -le 12; $n++) {
                        $fe = [Activator]::CreateInstance($feT); $fe.FileId = "f$n"; $fe.FileName = "Acme-PROJ-001-part-$n.docx"; $fe.SegmentCount = 10 * $n
                        $files.Add($fe)
                    }
                    $ctlT.GetMethod('SetFileList').Invoke($ctl, @($files, 'f2')) | Out-Null
                }
                if ($tab.Type -eq 'ReportsControl' -and $state -ne 'default') {
                    # A report with cards: one that can be applied, one with evidence and a
                    # long merged-document file name, one whose correction is refused; then
                    # two request cards. Revise also has segments with no answer.
                    $repT = $plugin.GetType('Supervertaler.Trados.Models.ProofreadingReport', $true)
                    $issT = $plugin.GetType('Supervertaler.Trados.Models.ProofreadingIssue', $true)
                    $rep = [Activator]::CreateInstance($repT)
                    $rep.TotalSegmentsChecked = 120; $rep.Duration = [TimeSpan]::FromSeconds(42.5); $rep.TargetOnly = $true
                    $rep.Revise = ($state -eq 'revise')
                    if ($rep.Revise) { for ($n = 40; $n -lt 52; $n++) { $rep.NotAnswered.Add("$n") } }
                    $specs = @(
                        @(3, $null, 'The translation leaves out the second claim reference.', $null, 'Add "as claimed in claim 2".', 'The device as claimed in claim 2, wherein the housing is sealed.'),
                        @(17, 'Acme-PROJ-001-description-with-a-long-file-name.docx.sdlxliff', 'Inconsistent term: "housing" is translated two ways in this document.', 'Segments 12, 15 and 22 use "housing".', $null, 'The housing is closed by a lid.'),
                        @(28, $null, 'Number mismatch: 25 mm in the source, 2.5 mm in the translation.', $null, 'Use 25 mm.', "Line one`nline two")
                    )
                    foreach ($sp in $specs) {
                        $iss = [Activator]::CreateInstance($issT)
                        $iss.SegmentNumber = $sp[0]; $iss.SegmentIndex = $sp[0] - 1; $iss.FileName = $sp[1]
                        $iss.IssueDescription = $sp[2]; $iss.Evidence = $sp[3]; $iss.Suggestion = $sp[4]
                        $iss.SourceText = 'Die Vorrichtung nach Anspruch 2.'; $iss.TargetText = 'The device.'; $iss.CorrectedTarget = $sp[5]
                        $rep.Issues.Add($iss)
                    }
                    $ctlT.GetMethod('SetResults').Invoke($ctl, @($rep)) | Out-Null
                    $pleT = $plugin.GetType('Supervertaler.Core.Models.PromptLogEntry', $true)
                    foreach ($n in 1..2) {
                        $ple = [Activator]::CreateInstance($pleT)
                        $ple.PromptName = 'Default Proofreading Prompt'; $ple.Provider = 'Anthropic'; $ple.Model = 'claude-opus-5-5'; $ple.DisplayModel = 'Claude Opus 5.5'
                        $ple.SystemPrompt = 'You are a proofreader.'; $ple.UserPrompt = 'Check these segments.'; $ple.Response = 'OK'
                        $ple.EstimatedInputTokens = 12000; $ple.EstimatedOutputTokens = 800; $ple.EstimatedCost = 0.12; $ple.Duration = [TimeSpan]::FromSeconds(9)
                        $ctlT.GetMethod('AddPromptLog').Invoke($ctl, @($ple)) | Out-Null
                    }
                    [Windows.Forms.Application]::DoEvents()
                    if ($state -eq 'findings') {
                        # Open the newest request card's first section: its text box must
                        # push the sections under it down, not lie over them.
                        $cards = $ctlT.GetField('_promptCards', $Any).GetValue($ctl)
                        $toggle = @($cards[$cards.Count - 1].Controls | Where-Object { $_.Tag -eq 'toggle' })[0]
                        [Windows.Forms.Control].GetMethod('OnClick', $Any).Invoke($toggle, @([EventArgs]::Empty)) | Out-Null
                        [Windows.Forms.Application]::DoEvents()
                    }
                }
                $form.PerformLayout(); [Windows.Forms.Application]::DoEvents()

                $pct = [int][Math]::Round($s * 100)
                $tag = "$($tab.Type.Replace('Control', '')) $state w$paneW @${pct}%$(if ($DpiAware) {' (real DPI)'})"

                # Siblings in every container, containers included.
                $overlaps = New-Object Collections.ArrayList
                $texts = New-Object Collections.ArrayList
                $queue = New-Object Collections.Queue; $queue.Enqueue($ctl)
                while ($queue.Count -gt 0) {
                    $parent = $queue.Dequeue()
                    $kids = @($parent.Controls | Where-Object { $_.Visible -and $_.Width -gt 0 -and $_.Height -gt 0 })
                    for ($i = 0; $i -lt $kids.Count; $i++) {
                        for ($j = $i + 1; $j -lt $kids.Count; $j++) {
                            $r = [Drawing.Rectangle]::Intersect($kids[$i].Bounds, $kids[$j].Bounds)
                            if ($r.Width -gt 1 -and $r.Height -gt 1) { [void]$overlaps.Add("$(Name $kids[$i]) x $(Name $kids[$j]) ($($r.Width)x$($r.Height))") }
                        }
                        $k = $kids[$i]
                        if ($k -is [Windows.Forms.Label] -or $k -is [Windows.Forms.ButtonBase]) { [void]$texts.Add($k) }
                        if ($k.Controls.Count -gt 0 -and -not ($k -is [Windows.Forms.ComboBox]) -and -not ($k -is [Windows.Forms.UpDownBase])) { $queue.Enqueue($k) }
                    }
                }
                Check ($overlaps.Count -eq 0) "${tag}: no controls overlap ($($overlaps.Count))"
                $overlaps | Select-Object -First 4 | ForEach-Object { Write-Host "       $_" }

                $cut = New-Object Collections.ArrayList
                foreach ($t in $texts) {
                    if (-not $t.Text) { continue }
                    # An AutoSize control stretched across a table cell wraps there: measure it at that width.
                    $wraps = $t.AutoSize -and $t.Parent -is [Windows.Forms.TableLayoutPanel] -and
                             ($t.Anchor -band [Windows.Forms.AnchorStyles]::Left) -and ($t.Anchor -band [Windows.Forms.AnchorStyles]::Right)
                    if ($wraps) { $p = $t.GetPreferredSize((New-Object Drawing.Size($t.Width, 0))); $p = New-Object Drawing.Size([Math]::Min($p.Width, $t.Width), $p.Height) }
                    elseif ($t.AutoSize) { $p = $t.GetPreferredSize([Drawing.Size]::Empty) }
                    # Cut with "..." on purpose (a card's long file name): one whole line is enough.
                    elseif ($t.AutoEllipsis) { $p = New-Object Drawing.Size($t.Width, $t.GetPreferredSize([Drawing.Size]::Empty).Height) }
                    else { $p = $t.GetPreferredSize((New-Object Drawing.Size($t.Width, 0))); $p = New-Object Drawing.Size($t.Width, $p.Height) }
                    if ($t.Width -lt $p.Width -or $t.Height -lt $p.Height) { [void]$cut.Add("$(Name $t) $($t.Width)x$($t.Height) < $($p.Width)x$($p.Height)") }
                }
                Check ($cut.Count -eq 0) "${tag}: no text cut off ($($cut.Count) of $($texts.Count))"
                $cut | Select-Object -First 4 | ForEach-Object { Write-Host "       $_" }

                # A row that measured wrong shows as a stretched control (its text centred in
                # a tall empty box) or as an empty band between two rows of a layout table.
                $tall = @($texts | Where-Object { $_.AutoSize -and $_.Height -gt [int](80 * $s) } | ForEach-Object { "$(Name $_) $($_.Height) px" })
                Check ($tall.Count -eq 0) "${tag}: no label, button or tick box stretched tall ($($tall -join ', '))"
                $bands = New-Object Collections.ArrayList
                $queue = New-Object Collections.Queue; $queue.Enqueue($ctl)
                while ($queue.Count -gt 0) {
                    $parent = $queue.Dequeue()
                    $kids = @($parent.Controls | Where-Object { $_.Visible -and $_.Height -gt 0 })
                    if ($parent -is [Windows.Forms.TableLayoutPanel]) {
                        $col0 = @($kids | Where-Object { $parent.GetColumn($_) -eq 0 } | Sort-Object Top)
                        for ($i = 1; $i -lt $col0.Count; $i++) {
                            $g = $col0[$i].Top - $col0[$i - 1].Bottom
                            if ($g -gt [int](24 * $s)) { [void]$bands.Add("$(Name $col0[$i - 1]) .. $(Name $col0[$i]) $g px") }
                        }
                    }
                    foreach ($k in $kids) { if ($k.Controls.Count -gt 0 -and -not ($k -is [Windows.Forms.ComboBox]) -and -not ($k -is [Windows.Forms.UpDownBase])) { $queue.Enqueue($k) } }
                }
                Check ($bands.Count -eq 0) "${tag}: no empty band between rows ($($bands.Count))"
                $bands | Select-Object -First 4 | ForEach-Object { Write-Host "       $_" }

                # Past the right edge: every visible control, in the tab's own coordinates.
                $past = New-Object Collections.ArrayList
                $stack = New-Object Collections.Stack; $stack.Push($ctl)
                while ($stack.Count -gt 0) {
                    $p = $stack.Pop()
                    foreach ($k in $p.Controls) {
                        if (-not $k.Visible -or $k.Width -le 0) { continue }
                        $kr = $ctl.RectangleToClient($k.RectangleToScreen($k.ClientRectangle))
                        $isContainer = $k.Controls.Count -gt 0 -and -not ($k -is [Windows.Forms.ComboBox]) -and -not ($k -is [Windows.Forms.UpDownBase])
                        if ($isContainer) { $stack.Push($k) }
                        elseif ($kr.Right -gt $ctl.ClientSize.Width + 1) { [void]$past.Add("$(Name $k) right $($kr.Right) > $($ctl.ClientSize.Width)") }
                    }
                }
                Check ($past.Count -eq 0) "${tag}: nothing past the right edge ($($past.Count))"
                $past | Select-Object -First 4 | ForEach-Object { Write-Host "       $_" }

                if ($tab.Type -eq 'BatchTranslateControl') {
                    $log = $ctlT.GetField('_txtLog', $Any).GetValue($ctl)
                    Check ($log.Height -ge [int](40 * $s)) "${tag}: log box at least 40 px tall ($($log.Height))"
                }
                if ($tab.Type -eq 'ImportExportControl') {
                    $log = $ctlT.GetField('_txtLog', $Any).GetValue($ctl)
                    Check ($log.Height -ge [int](160 * $s) - 1) "${tag}: log box at least 160 px tall ($($log.Height))"
                    if ($state -eq 'short') {
                        $tbl = $ctl.Controls[0]
                        Check ($tbl.VerticalScroll.Visible) "${tag}: a short pane scrolls"
                    }
                    if ($state -eq 'multifile') {
                        $pnl = $ctlT.GetField('_pnlFiles', $Any).GetValue($ctl)
                        $rows = @($ctlT.GetField('_fileCheckBoxes', $Any).GetValue($ctl))
                        $inOrder = $true
                        for ($n = 1; $n -lt $rows.Count; $n++) { if ($rows[$n].Top -le $rows[$n - 1].Top) { $inOrder = $false } }
                        $fullWidth = @($rows | Where-Object { $_.Width -lt $pnl.ClientSize.Width - 1 }).Count -eq 0
                        Check ($pnl.Visible -and $rows.Count -eq 12 -and $inOrder -and $fullWidth -and $pnl.VerticalScroll.Visible) ("${tag}: 12 file rows shown top-down in order, panel-wide, scrolling (first '{0}')" -f $rows[0].Text)
                    }
                }

                if ($tab.Type -eq 'ReportsControl') {
                    # The header row is as tall as its buttons, however they wrap: not
                    # taller (an empty band under them) and not shorter (a wrapped row
                    # running over the count).
                    $clear = $ctlT.GetField('_btnClear', $Any).GetValue($ctl)
                    $flow = $clear.Parent; $row = $flow.Parent
                    $bottom = ($flow.Controls | ForEach-Object { $_.Bottom } | Measure-Object -Maximum).Maximum + $flow.Top
                    Check ($bottom -le $row.Height -and $row.Height - $bottom -le [int](6 * $s)) "${tag}: header row fits its buttons (row $($row.Height), buttons to $bottom)"
                }

                if ($tab.Type -eq 'BatchTranslateControl') {
                    $chk =$ctlT.GetField('_chkTmxBackup', $Any).GetValue($ctl)
                    $lnk = $ctlT.GetField('_lnkOpenBackupFolder', $Any).GetValue($ctl)
                    # The TMX row shows in Translate without Clipboard Mode only.
                    $shown = $state -eq 'translate' -or $state -eq 'proofread-and-back'
                    if ($shown) {
                        $chkR = $ctl.RectangleToClient($chk.RectangleToScreen($chk.ClientRectangle))
                        $lnkR = $ctl.RectangleToClient($lnk.RectangleToScreen($lnk.ClientRectangle))
                        # Beside the tick box on its line, or - in a narrow pane - on the next line.
                        $beside = $lnkR.Left -ge $chkR.Right -and [Math]::Abs(($lnkR.Top + $lnkR.Bottom) - ($chkR.Top + $chkR.Bottom)) -le [int](8 * $s)
                        $below = $lnkR.Top -ge $chkR.Bottom
                        $ok = $chk.Visible -and $lnk.Visible -and ($beside -or $below) -and $lnkR.Right -le $ctl.ClientSize.Width
                        Check $ok ("${tag}: 'Open folder...' visible, beside or below the tick box (box {0},{1}-{2},{3}, link {4},{5}-{6},{7})" -f $chkR.Left, $chkR.Top, $chkR.Right, $chkR.Bottom, $lnkR.Left, $lnkR.Top, $lnkR.Right, $lnkR.Bottom)
                    } else {
                        Check (-not $chk.Visible -and -not $lnk.Visible) "${tag}: TMX row hidden"
                    }
                }

                $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
                $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
                $bmp.Save((Join-Path $Root ("{0}-{1}-w{2}-{3}{4}.png" -f $tab.Type, $state, $paneW, $pct, $(if ($DpiAware) {'-real'})))); $bmp.Dispose()
                $form.Close(); $form.Dispose()
            }
          }
        }
    }
}
catch {
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
    Check $false ("the run threw at line " + $_.InvocationInfo.ScriptLineNumber + ": " + $ex.GetType().Name + ": " + $ex.Message)
}
Write-Host "RESULT $($script:checks) $($script:fails)"
