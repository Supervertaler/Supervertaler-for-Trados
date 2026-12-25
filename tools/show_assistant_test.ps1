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

$back = $null; $threw = $null
try { $back = $plugin.GetType('Supervertaler.Trados.Core.StudioPanes', $true).GetMethod('ReturnToSegment', $Any).Invoke($null, @()) } catch { $threw = $_ }
Check ($null -eq $threw -and $back -eq $false) "back to the segment outside Studio: false, nothing thrown $threw"
# Nothing may go back to EditorController.Activate() for this: it does nothing while the Editor view is showing.
$left = @(Get-ChildItem (Join-Path $repo 'src\Supervertaler.Trados') -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } | Select-String -Pattern 'StudioEditor\.Controller\?*\.Activate\(\)')
Check ($left.Count -eq 0) "no pane relies on EditorController.Activate() $($left -join ' ')"

# 3. The second press: the covered pane comes back and the document gets the keyboard.
#    Stand-ins shaped like Studio's docking view, then the real Studio types' members.
Add-Type -TypeDefinition @"
using System; using System.Collections.Generic;
public interface IPart { bool IsInView { get; } }
public class Inner { public object Descriptor { get { return 1; } } }
public class InnerDoc : Inner { public new string Descriptor { get { return "d"; } } }
public class Doc { internal InnerDoc InternalDocument { get; set; } public static Doc Make(InnerDoc i) { return new Doc { InternalDocument = i }; } }
public class Part : IPart { public string Name; public bool Visible; public bool Broken; bool IPart.IsInView { get { if (Broken) throw new InvalidOperationException(); return Visible; } } }
public interface IDocPart { object Document { get; } }
public class DocPart : Part, IDocPart { public object D; object IDocPart.Document { get { return D; } } }
public class ViewBase { public List<Part> ViewParts { get; set; } public Part ActiveViewPart { get; set; } public Part Shown; public void ShowViewPart(Part p, bool selectTab = true) { Shown = selectTab ? p : null; p.Visible = true; } }
public class EdView : ViewBase { }
public class PartRef { public Part P; public bool IsInitialized { get { return P != null; } } public Part ViewPart { get { if (P == null) throw new InvalidOperationException("would create it"); return P; } } }
public class View22 { public List<PartRef> ViewParts { get; set; } public PartRef ActiveViewPart { get; set; } public PartRef Shown; public void ShowViewPart(PartRef r, bool selectTab = true) { Shown = selectTab ? r : null; } }
"@
$panes = $plugin.GetType('Supervertaler.Trados.Core.StudioPanes', $true)
function Call($n, $a) {   # unwrapped: reflection would otherwise be handed PowerShell's own wrappers
    $raw = New-Object object[] $a.Count
    for ($i = 0; $i -lt $a.Count; $i++) { $raw[$i] = if ($null -eq $a[$i]) { $null } else { $a[$i].PSObject.BaseObject } }
    return ,$panes.GetMethod($n, $Any).Invoke($null, $raw)
}
$i1 = New-Object InnerDoc; $i2 = New-Object InnerDoc
$tr = New-Object Part -Property @{ Name = 'TR'; Visible = $true }
$bad = New-Object Part -Property @{ Name = 'broken'; Broken = $true }
$as = New-Object Part -Property @{ Name = 'Assistant' }
$d1 = New-Object DocPart -Property @{ Name = 'one'; Visible = $true; D = $i1 }
$d2 = New-Object DocPart -Property @{ Name = 'two'; Visible = $true; D = $i2 }
$v = New-Object EdView; $v.ViewParts = New-Object 'Collections.Generic.List[Part]'
foreach ($p in $tr, $bad, $as, $d1, $d2) { $v.ViewParts.Add($p) }
$names = (Call 'InView' @($v) | ForEach-Object { $_ } | ForEach-Object { $_.Name }) -join ','
Check ($names -eq 'TR,one,two') "panes in view: $names (one that can't be read is skipped)"
$tr.Visible = $false
Check ((Call 'Show' @($v, $tr)) -and $v.Shown -eq $tr -and $null -eq $v.ActiveViewPart) "the covered pane is shown, without the keyboard"
Check ((Call 'FocusDocument' @($v, [Doc]::Make($i2))) -and $v.ActiveViewPart -eq $d2) "with two documents open, the active one gets the keyboard"
$v.ActiveViewPart = $as
Check (-not (Call 'FocusDocument' @($v, [Doc]::Make((New-Object InnerDoc))))) "a document without a pane: nothing done"
Check (-not (Call 'FocusDocument' @($v, $null)) -and -not (Call 'FocusDocument' @($null, [Doc]::Make($i1))) -and -not (Call 'Show' @($null, $tr)) -and $v.ActiveViewPart -eq $as) "no document or no view: nothing done, nothing thrown"
Check ((Call 'InView' @($null)).Count -eq 0) "no view: no panes"

# Studio 2022: a list of references, one of them to a pane that was never opened
$r0 = New-Object PartRef; $r1 = New-Object PartRef -Property @{ P = $tr }; $r2 = New-Object PartRef -Property @{ P = $d1 }
$w = New-Object View22; $w.ViewParts = New-Object 'Collections.Generic.List[PartRef]'
foreach ($r in $r0, $r1, $r2) { $w.ViewParts.Add($r) }
$list = Call 'InView' @($w)
Check ($list.Count -eq 2 -and $list[0] -eq $r1 -and $list[1] -eq $r2) "2022: panes in view, by reference; the unopened one is not created"
Check ((Call 'Show' @($w, $r1)) -and $w.Shown -eq $r1) "2022: the covered pane is shown"
Check ((Call 'FocusDocument' @($w, [Doc]::Make($i1))) -and $w.ActiveViewPart -eq $r2) "2022: the document gets the keyboard"

$find = $panes.GetMethod('Find', $Any)
$platform = [Reflection.Assembly]::LoadFrom((Join-Path $studio 'Sdl.Desktop.Platform.dll'))
$dock = $platform.GetType('Sdl.Desktop.Platform.AbstractDockingView', $true)
$apv = $find.Invoke($null, @($dock, 'ActiveViewPart'))
Check ($null -ne $apv -and $apv.CanWrite) "Studio: ActiveViewPart can be set"
Check ($null -ne $find.Invoke($null, @($dock, 'ViewParts'))) "Studio: ViewParts"
Check (@($dock.GetMethods() | Where-Object { $_.Name -eq 'ShowViewPart' -and $_.GetParameters().Length -eq 2 -and $_.GetParameters()[1].Name -eq 'selectTab' }).Count -eq 1) "Studio: ShowViewPart"
$item = $dock.GetProperty('ViewParts').PropertyType.BaseType.GetGenericArguments()[0]
$members = @($item.GetProperties() | ForEach-Object { $_.Name })
Check (($members -contains 'IsInView') -or (($members -contains 'IsInitialized') -and ($members -contains 'ViewPart'))) "Studio: the panes are of a known shape ($($item.Name))"
Check ($null -ne $platform.GetType('Sdl.Desktop.Platform.IViewPart', $true).GetProperty('IsInView')) "Studio: IsInView"
$api = [Reflection.Assembly]::LoadFrom((Join-Path $studio 'Sdl.TranslationStudioAutomation.IntegrationApi.dll'))
Check ($null -ne $find.Invoke($null, @($api.GetType('Sdl.TranslationStudioAutomation.IntegrationApi.Document', $true), 'InternalDocument'))) "Studio: Document.InternalDocument"
$ed = [Reflection.Assembly]::LoadFrom((Join-Path $studio 'Sdl.TranslationStudio.Editor.dll'))
$dp = $ed.GetType('Sdl.TranslationStudio.Editor.TranslationEditor.TranslatableDocumentViewPart', $true)
Check ($null -ne $find.Invoke($null, @($dp, 'Document'))) "Studio: a document pane gives its document"

# 4. The voice command
$setT = $plugin.GetType('Supervertaler.Trados.VoiceControl.VoiceCommandSet', $true)
$cmd = @($setT.GetMethod('Defaults', $Any).Invoke($null, @()) | Where-Object { $_.Phrase -eq 'assistant' })
Check ($cmd.Count -eq 1 -and $cmd[0].ActionType -eq 'internal' -and $cmd[0].Action -eq 'show_assistant') "voice: 'assistant' is a built-in command"
$exT = $plugin.GetType('Supervertaler.Trados.VoiceControl.VoiceCommandExecutor', $true)
$ex = [Activator]::CreateInstance($exT, $true)
Check ($exT.GetField('_internalHandlers', $Any).GetValue($ex).ContainsKey('show_assistant')) "voice: it has a handler"
$cmdT = $plugin.GetType('Supervertaler.Trados.VoiceControl.VoiceCommand', $true)
$saved = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($cmdT))
$newer = @($setT.GetMethod('NewDefaultsFor', $Any).Invoke($null, @($saved, 13)) | ForEach-Object { $_.Phrase })
Check (($newer -join ',') -eq 'assistant') "voice: someone with a saved command list gets it, and only it ($($newer -join ','))"

# 5. The About window's list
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
