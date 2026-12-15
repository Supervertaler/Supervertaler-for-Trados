# The Supervertaler Assistant's Chat tab at 100-250% scaling, in tall and short panes (214).
#
# Until 214 the input panel placed its button row by hand, 30 unscaled pixels above the
# panel's bottom edge: at 250% the Send button (about 65 pixels tall) showed only a sliver
# of its top edge and the model line under the message box only the top half of its text.
# The panel is now laid out in rows that size themselves, and the message box is what
# gives way when the pane is short.
#
# Builds AiAssistantControl from the BUILT plugin in a window placed off-screen (never on
# screen, no taskbar entry), at two pane widths (300 and 460 logical pixels) and three
# heights (640, a short 300 and a very short 200), with a long model name in the status
# line, with and without the "documents still sent" line, and checks on the Chat tab:
#   - Send, Clear and the attach button are whole and inside the pane;
#   - the model line is as tall as its text and does not run into Send;
#   - the message box keeps at least one line and sits above the button row;
#   - nothing in the input panel overlaps;
#   - with Thinking shown, Stop is whole too.
#
# Two kinds of run, as in assistant_tabs_scaling_test.ps1:
#  - a DPI-unaware process (96 DPI) with UiScale set as a scaled screen sets it
#    (pixels x s, font points x s), at 100%, 125% and 250%;
#  - a DPI-aware process at the screen's real system DPI (240 on the ThinkPad panel).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\assistant_chat_scaling_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-assistant-chat-test"),
    [switch]$Child,
    [switch]$DpiAware
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)

if (-not $Child) {
    if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Release\Supervertaler.Trados.dll' }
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
# A control's rectangle in the coordinates of another (its ancestor).
function In($c, $root) { $root.RectangleToClient($c.RectangleToScreen($c.ClientRectangle)) }
function Whole($c, $root) {
    $r = In $c $root; $rc = $root.ClientRectangle
    return ($r.Left -ge 0 -and $r.Top -ge 0 -and $r.Right -le $rc.Right + 1 -and $r.Bottom -le $rc.Bottom + 1 -and $r.Height -gt 0)
}

try {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $data = Join-Path $Root 'data'; New-Item -ItemType Directory -Force -Path $data | Out-Null
    $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null
    $ui = $plugin.GetType('Supervertaler.Trados.Core.UiScale', $true)
    $fSys = $ui.GetField('_systemScale', $Any); $fUser = $ui.GetField('_userFactor', $Any)
    $ctlT = $plugin.GetType('Supervertaler.Trados.Controls.AiAssistantControl', $true)
    $F = { param($o, $n) $ctlT.GetField($n, $Any).GetValue($o) }

    $g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dpi = [int]$g.DpiX; $g.Dispose()
    Write-Host "--- process sees $dpi DPI ($([int]($dpi * 100 / 96))%)"
    $scales = if ($DpiAware) { @([double]($dpi / 96.0)) } else { @(1.0, 1.25, 2.5) }

    foreach ($s in $scales) {
      foreach ($paneW in @(300, 460)) {
        foreach ($paneH in @(640, 300, 200)) {
          foreach ($still in @($false, $true)) {
            if ($DpiAware) { $fSys.SetValue($null, [single]$s); $fUser.SetValue($null, [single]1.0) }
            else { $fSys.SetValue($null, [single]1.0); $fUser.SetValue($null, [single]$s) }
            $ctl = [Activator]::CreateInstance($ctlT)
            $form = New-Object Windows.Forms.Form
            $form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::None
            $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
            $form.Location = New-Object Drawing.Point(-9000, -9000)
            $form.ShowInTaskbar = $false
            $form.FormBorderStyle = [Windows.Forms.FormBorderStyle]::None
            $form.ClientSize = New-Object Drawing.Size([int]($paneW * $s), [int]($paneH * $s))
            $ctl.Dock = [Windows.Forms.DockStyle]::Fill
            $form.Controls.Add($ctl)
            $form.Show(); [Windows.Forms.Application]::DoEvents()

            # The model line as Michael's screenshot had it.
            $ctlT.GetField('_currentProvider', $Any).SetValue($ctl, 'gemini')
            $ctlT.GetField('_currentModel', $Any).SetValue($ctl, 'gemini-3.5-flash-lite')
            $ctlT.GetMethod('RefreshStatusLabel', $Any).Invoke($ctl, @()) | Out-Null
            if ($still) {
                # The "documents still sent" line, as ShowStillSent shows it.
                $lbl = & $F $ctl '_lblStillSent'
                $ctlT.GetField('_stillSentShown', $Any).SetValue($ctl, $true)
                $lbl.Text = 'Still sent with your next questions: Acme-PROJ-001-description.docx (2 more)'; $lbl.Visible = $true
                $ctlT.GetMethod('UpdateInputPanelHeight', $Any).Invoke($ctl, @()) | Out-Null
            }
            $ctl.PerformLayout(); [Windows.Forms.Application]::DoEvents()

            $tag = "w$paneW h$paneH @$([int][Math]::Round($s * 100))%$(if ($DpiAware) {' real'})$(if ($still) {' still-sent'})"
            $page = & $F $ctl '_chatPage'
            $panel = & $F $ctl '_inputPanel'
            $send = & $F $ctl '_btnSend'; $clear = & $F $ctl '_btnClear'; $attach = & $F $ctl '_btnAttach'
            $status = & $F $ctl '_lblStatus'; $txt = & $F $ctl '_txtInput'; $row = & $F $ctl '_buttonRow'

            Check ((Whole $send $page) -and (Whole $send $panel)) "${tag}: Send whole and inside the pane ($(In $send $page) in $($page.ClientRectangle))"
            Check ((Whole $clear $page) -and (Whole $attach $page)) "${tag}: Clear and attach whole and inside the pane"
            Check ($send.Height + 1 -ge $send.GetPreferredSize([Drawing.Size]::Empty).Height) "${tag}: Send as tall as its text"
            $need = [Windows.Forms.TextRenderer]::MeasureText('gemini / gemini-3.5-flash-lite', $status.Font).Height
            Check ((Whole $status $page) -and $status.Height -ge $need) "${tag}: model line whole ($($status.Height) px, text needs $need)"
            Check (-not (In $status $panel).IntersectsWith((In $send $panel))) "${tag}: model line does not run into Send"
            Check ($txt.Height -ge $txt.Font.Height) "${tag}: message box keeps at least one line ($($txt.Height) px)"
            Check ((In $txt $panel).Bottom -le (In $row $panel).Top) "${tag}: message box above the button row"
            if ($still) {
                $lbl = & $F $ctl '_lblStillSent'
                Check ((Whole $lbl $page) -and (In $lbl $panel).Bottom -le (In $txt $panel).Top) "${tag}: still-sent line whole, above the message box"
            }
            if ($paneH -eq 640) {
                Check ($panel.Height -ge [int]([Math]::Round(90 * $s)) - 2) "${tag}: a tall pane keeps the usual input height ($($panel.Height))"
            }

            # Thinking: Stop takes Send's place.
            $ctl.SetThinking($true) | Out-Null
            [Windows.Forms.Application]::DoEvents(); $ctl.PerformLayout(); [Windows.Forms.Application]::DoEvents()
            $stop = & $F $ctl '_btnStop'
            Check ($stop.Visible -and (Whole $stop $page) -and (Whole $stop $panel)) "${tag}: thinking, Stop whole and inside the pane"
            $ctl.SetThinking($false) | Out-Null

            if ($s -eq $scales[-1] -and $paneW -eq 300 -and -not $still) {
                $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height)
                $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bmp.Width, $bmp.Height)))
                $bmp.Save((Join-Path $Root "chat-w$paneW-h$paneH-$([int][Math]::Round($s * 100))$(if ($DpiAware) {'-real'}).png")); $bmp.Dispose()
            }
            $form.Close(); $form.Dispose()
          }
        }
      }
    }
} catch {
    $e2 = $_.Exception; while ($e2.InnerException) { $e2 = $e2.InnerException }
    Write-Host "FAIL exception: $($e2.GetType().Name): $($e2.Message)"
    $script:fails++; $script:checks++
}
Write-Host "RESULT $($script:checks) $($script:fails)"
