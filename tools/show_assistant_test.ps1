# Alt+A, "Show Supervertaler Assistant" (218): where the keyboard goes inside the pane.
#
# Builds AiAssistantControl from the BUILT plugin in an off-screen window, with a second
# control standing in for the editor, and checks for every tab that FocusSelectedTab puts
# the keyboard in the pane (the message box on Chat, the row of tabs elsewhere). That is
# also what makes the second press work: ToggleFocus goes back to the segment only when the
# pane has the keyboard. Then the [Shortcut] attribute, the failure path (no Studio: nothing
# thrown), and the About window's shortcut list: every row whole, at the screen's real scaling.
#
# What it cannot check: Studio itself - the pane coming forward from behind Translation
# Results or from auto-hide, and the cursor going back to the segment.
#
# Scale: a handful of tabs, one key press at a time; nothing grows with the document.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\show_assistant_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-show-assistant-test"),
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Release\Supervertaler.Trados.dll' }
if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
$Dll = [IO.Path]::GetFullPath($Dll); $Root = [IO.Path]::GetFullPath($Root)
if (-not $Child) {
    $win = if ($Dll -like '*Studio19*') { 'System32' } else { 'SysWOW64' }
    & (Join-Path $env:WINDIR "$win\WindowsPowerShell\v1.0\powershell.exe") -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $Dll -Root $Root
    exit $LASTEXITCODE
}
Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[Native.Dpi]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) })
$studio = if ($Dll -like '*Studio19*') { 'C:\Program Files\Trados\Trados Studio\Studio19' }
          elseif ($Dll -like '*Studio17*') { 'C:\Program Files (x86)\Trados\Trados Studio\Studio17' }
          else { 'C:\Program Files (x86)\Trados\Trados Studio\Studio18' }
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
function OffScreen($form) {
    $form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
    $form.Location = New-Object Drawing.Point(-9000, -9000)
    $form.ShowInTaskbar = $false
}

$data = Join-Path $Root 'data'; New-Item -ItemType Directory -Force -Path $data | Out-Null
$plugin.GetType('Supervertaler.Core.SupervertalerPaths', $true).GetMethod('Set', $Any).Invoke($null, @([string]$data)) | Out-Null

# 1. The keyboard, tab by tab
$ctlT = $plugin.GetType('Supervertaler.Trados.Controls.AiAssistantControl', $true)
$ctl = [Activator]::CreateInstance($ctlT)
$form = New-Object Windows.Forms.Form; OffScreen $form
$form.ClientSize = New-Object Drawing.Size(1200, 900)
$editor = New-Object Windows.Forms.TextBox; $editor.Dock = [Windows.Forms.DockStyle]::Top
$ctl.Dock = [Windows.Forms.DockStyle]::Fill
$form.Controls.Add($ctl); $form.Controls.Add($editor)
$form.Show(); $form.Activate(); [Windows.Forms.Application]::DoEvents()
$tabs = $ctlT.GetField('_tabControl', $Any).GetValue($ctl)
$chat = $ctlT.GetField('_chatPage', $Any).GetValue($ctl)
$txt = $ctlT.GetField('_txtInput', $Any).GetValue($ctl)
$focus = $ctlT.GetMethod('FocusSelectedTab', $Any)
Check ($tabs.TabPages.Count -ge 4) "the pane has its tabs ($($tabs.TabPages.Count))"
foreach ($page in @($tabs.TabPages)) {
    $tabs.SelectedTab = $page
    $editor.Focus() | Out-Null; [Windows.Forms.Application]::DoEvents()
    Check ($editor.Focused -and -not $ctl.ContainsFocus) "$($page.Text): the keyboard starts outside the pane"
    $focus.Invoke($ctl, @()) | Out-Null; [Windows.Forms.Application]::DoEvents()
    Check $ctl.ContainsFocus "$($page.Text): the pane has the keyboard"
    Check ($(if ($page -eq $chat) { $txt.Focused } else { $tabs.Focused })) "$($page.Text): in the $(if ($page -eq $chat) {'message box'} else {'row of tabs'})"
    Check ($tabs.SelectedTab -eq $page) "$($page.Text): the open tab has not changed"
}
$form.Close(); $form.Dispose()

# 2. The key, and no Studio around
$act = $plugin.GetType('Supervertaler.Trados.ShowAssistantAction', $true)
$key = @([Reflection.CustomAttributeData]::GetCustomAttributes($act) | Where-Object { $_.AttributeType.Name -eq 'ShortcutAttribute' })
Check ($key.Count -eq 1 -and [int]$key[0].ConstructorArguments[0].Value -eq 262209) "the shortcut is Alt+A"
$threw = $null
try { $plugin.GetType('Supervertaler.Trados.AiAssistantViewPart', $true).GetMethod('ToggleFocus', $Any).Invoke($null, @()) | Out-Null } catch { $threw = $_ }
Check ($null -eq $threw) "outside Studio nothing is thrown $threw"

# 3. The About window's list
$about = [Activator]::CreateInstance($plugin.GetType('Supervertaler.Trados.Controls.AboutDialog', $true), $true); OffScreen $about
$about.Show(); [Windows.Forms.Application]::DoEvents()
$rows = @($about.Controls | Where-Object { $_ -is [Windows.Forms.Label] })
Check (@($rows | Where-Object { $_.Text -eq 'Alt+A' }).Count -eq 1) "About lists Alt+A"
$cut = @($rows | Where-Object { $_.Right -gt $about.ClientSize.Width -or ($_.AutoSize -eq $false -and [Windows.Forms.TextRenderer]::MeasureText($_.Text, $_.Font).Width -gt $_.Width + 6 -and $_.Height -lt 2 * $_.Font.Height) })
Check ($cut.Count -eq 0) "About: no row cut off $(($cut | ForEach-Object { $_.Text }) -join ' | ')"
$area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea.Height
Write-Host "     About is $($about.Height) px high; the main screen has $area px"
$bmp = New-Object Drawing.Bitmap($about.Width, $about.Height); $about.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $about.Width, $about.Height)))
$bmp.Save((Join-Path $Root 'about.png')); $bmp.Dispose()
$about.Close(); $about.Dispose()

Write-Host "$($script:checks) checks, $($script:fails) failed"
if ($script:fails) { exit 1 }
exit 0
