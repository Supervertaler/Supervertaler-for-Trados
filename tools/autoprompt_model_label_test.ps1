# The AI Assistant's status bar while AutoPrompt runs (213). The bar names the
# chat's provider and model; AutoPrompt runs on a model of its own (AI Settings >
# "AutoPrompt:"), so while it runs the bar reads "AutoPrompt: <model>", and
# every way out puts the chat's model back.
#
# Checked against the built plugin DLL, outside Studio, with the real
# AiAssistantControl. The control is created but never shown: no window opens.
#
#   1  the label text (AiAssistantViewPart.AutoPromptModelLabel)
#   2  the control: ShowTaskModel / ClearTaskModel, and a chat request ending
#      (SetThinking(false)) after an answer, an error, Stop or a declined cost
#      question - all of them end there - puts the chat's model back
#   3  a settings change during the run is shown once the run ends, not lost
#   4  SubmitMessage says when it sent nothing (a chat answer still running)
#   5  the source of AiAssistantViewPart (read as text, it cannot be run here):
#      the handler's finally puts the label back on every way out before the
#      chat took over, and Clipboard Mode leaves it alone
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\autoprompt_model_label_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\autoprompt_model_label_test.ps1
#
# Uses a data folder of its own under %TEMP% (SupervertalerPaths.Set), deleted
# at the end, also when a check throws.
#
# What it cannot reach: AiAssistantViewPart, which needs Studio. So the run of
# OnGeneratePromptRequested itself is checked through its source (section 5),
# and the chat request's end through SetThinking(false), which every end of
# OnSendRequested calls (answer, error, cancel, declined cost question).
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Debug', 'Studio19\Release') } else { @('Studio18\Debug', 'Studio18\Release', 'Studio17\Debug', 'Studio17\Release') }
    foreach ($c in $want) {
        $p = Join-Path $root "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }
Write-Host "Plugin: $Dll ($([IntPtr]::Size * 8)-bit process)"

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class ApLabelTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[ApLabelTestResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}

$temp = Join-Path $env:TEMP ("sv-ap-label-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
function FindType([string]$name) {
    $t = $asm.GetType($name, $false)
    if ($t) { return $t }
    foreach ($a in [AppDomain]::CurrentDomain.GetAssemblies()) { $t = $a.GetType($name, $false); if ($t) { return $t } }
    $coreDll = Join-Path (Split-Path -Parent $Dll) 'Supervertaler.Core.dll'
    if (Test-Path $coreDll) { return [System.Reflection.Assembly]::LoadFrom($coreDll).GetType($name, $false) }
    return $null
}
$paths = FindType 'Supervertaler.Core.SupervertalerPaths'
if (-not $paths) { throw "SupervertalerPaths not found: the test will not run against the real data folder" }
$paths.GetMethod('Set').Invoke($null, @([string]$temp)) | Out-Null
Check ([string]::Equals([string]$paths.GetProperty('Root').GetValue($null, $null), $temp, [StringComparison]::OrdinalIgnoreCase)) "data folder is the temp folder"

$chat = $null
try {
    $vpType = $asm.GetType('Supervertaler.Trados.AiAssistantViewPart', $true)
    $chatType = $asm.GetType('Supervertaler.Trados.Controls.AiAssistantControl', $true)
    $static = [System.Reflection.BindingFlags]'Static,NonPublic,Public'
    $inst = [System.Reflection.BindingFlags]'Instance,NonPublic,Public'

    # ── 1 ────────────────────────────────────────────────────────────────
    Write-Host "1 The label text"
    $mLabel = $vpType.GetMethod('AutoPromptModelLabel', $static)
    function Label($m) { $mLabel.Invoke($null, [object[]]@(, $m)) }
    Check ((Label 'claude-opus-5-5') -ceq 'AutoPrompt: claude-opus-5-5') "a model: 'AutoPrompt: claude-opus-5-5'"
    Check ((Label '  gpt-5.2 ') -ceq 'AutoPrompt: gpt-5.2') "spaces round the name are dropped"
    Check ($null -eq (Label '')) "no model: no label (the chat's model stays)"
    Check ($null -eq (Label $null)) "null model: no label"

    # ── 2 ────────────────────────────────────────────────────────────────
    Write-Host "2 Shown while it runs; every end of the chat request puts the chat's model back"
    $chat = [Activator]::CreateInstance($chatType)
    $pText = $chatType.GetProperty('StatusLabelText', $inst)
    function Shown { [string]$pText.GetValue($chat, $null) }
    $chat.UpdateProviderInfo('anthropic', 'claude-sonnet-5-5')
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "before: the chat's model"
    Check (-not $chat.IsThinking) "not thinking at the start"

    # An answer, an error and Stop all end OnSendRequested with SetThinking(false),
    # so in the control they are one case.
    $ends = @(
        @{ Name = 'the request ends (answer, error or Stop)'; Tool = $null },
        @{ Name = 'a tool status on the way';                 Tool = 'Searching the termbase' }
    )
    foreach ($e in $ends) {
        $chat.ShowTaskModel('AutoPrompt: claude-opus-5-5')
        Check ((Shown) -ceq 'AutoPrompt: claude-opus-5-5') "$($e.Name): AutoPrompt's model while it runs"
        $chat.SetThinking($true)
        if ($e.Tool) { $chat.SetThinking($true, $e.Tool); Check ((Shown) -ceq 'AutoPrompt: claude-opus-5-5') "$($e.Name): a status update keeps the label" }
        Check ((Shown) -ceq 'AutoPrompt: claude-opus-5-5') "$($e.Name): still shown while thinking"
        $chat.SetThinking($false)
        Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "$($e.Name): the chat's model is back"
    }

    # A declined cost question: thinking was set, then cleared before the call.
    $chat.ShowTaskModel('AutoPrompt: claude-opus-5-5'); $chat.SetThinking($true); $chat.SetThinking($false)
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "a declined cost question: the chat's model is back"

    # A run that never reached the chat (the handler's finally calls this).
    $chat.ShowTaskModel('AutoPrompt: claude-opus-5-5'); $chat.ClearTaskModel()
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "a run stopped before the chat: ClearTaskModel puts it back"
    $chat.ClearTaskModel()
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "ClearTaskModel twice: no change"
    $chat.SetThinking($false)
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "SetThinking(false) when nothing ran: no change"
    $chat.ShowTaskModel($null)
    Check ((Shown) -ceq 'anthropic / claude-sonnet-5-5') "ShowTaskModel(null): the chat's model"

    # ── 3 ────────────────────────────────────────────────────────────────
    Write-Host "3 A model change during the run"
    $chat.ShowTaskModel('AutoPrompt: claude-opus-5-5'); $chat.SetThinking($true)
    $chat.UpdateProviderInfo('openai', 'gpt-5.2')
    Check ((Shown) -ceq 'AutoPrompt: claude-opus-5-5') "the change does not replace AutoPrompt's label mid-run"
    $chat.SetThinking($false)
    Check ((Shown) -ceq 'openai / gpt-5.2') "after the run: the NEW chat model, not the old one"
    $chat.UpdateProviderInfo('', '')
    Check ((Shown) -ceq '') "no provider: empty, as before"
    $chat.UpdateProviderInfo('anthropic', 'claude-sonnet-5-5')

    # ── 4 ────────────────────────────────────────────────────────────────
    Write-Host "4 SubmitMessage says when it sent nothing"
    $mSubmit = $chatType.GetMethods() | Where-Object { $_.Name -eq 'SubmitMessage' -and $_.GetParameters().Count -eq 6 }
    Check ($mSubmit.ReturnType -eq [bool]) "SubmitMessage(text, display, ...) returns bool"
    $chat.SetThinking($true)
    $sent = $mSubmit.Invoke($chat, @('meta prompt', 'AutoPrompt', $null, $null, $true, $null))
    Check (-not $sent) "a chat answer still running: false (nothing sent)"
    $chat.SetThinking($false)
    $sent = $mSubmit.Invoke($chat, @('   ', 'AutoPrompt', $null, $null, $true, $null))
    Check (-not $sent) "empty text: false"

    # ── 5 ────────────────────────────────────────────────────────────────
    Write-Host "5 The AutoPrompt handler (source)"
    $src = [IO.File]::ReadAllText((Join-Path $root 'src\Supervertaler.Trados\AiAssistantViewPart.cs'))
    $start = $src.IndexOf('private void OnGeneratePromptRequested(')
    $end = $src.IndexOf('internal static string AutoPromptModelLabel(', $start)
    Check ($start -gt 0 -and $end -gt $start) "handler found"
    $h = $src.Substring($start, $end - $start)
    $iShow = $h.IndexOf('_control.Value.ShowTaskModel(autoPromptLabel)')
    $iFirstReturnAfterShow = $h.IndexOf('return;', $iShow)
    $mTry = [regex]::Match($h, '\n\s*try\s*\r?\n\s*\{')
    $iTry = if ($mTry.Success) { $mTry.Index } else { -1 }
    Check ($iTry -gt 0) "the handler's try found"
    Check ($iShow -gt $iTry) "label shown inside the try"
    Check ($h -match 'autoPromptLabel = clipboard \? null : AutoPromptModelLabel\(model\)') "Clipboard Mode: no label"
    Check ($h -match 'finally\s*\{[^}]*autoPromptLabel != null && !handedToChat[^}]*ClearTaskModel\(\)') "finally puts it back unless the chat took over"
    Check ($h -match 'handedToChat = sent && _control\.Value\.IsThinking') "handed over only when the chat request really started"
    Check ($h -match 'if \(!sent\)\s*AddErrorMessage\(') "a refused send is reported, not silent"
    $iDecl = $h.IndexOf('string autoPromptLabel = null;')
    Check ($iDecl -ge 0 -and $iDecl -lt $iTry) "state declared before the try (the finally can see it)"
    # The label is the same model the chat request will use.
    $sendSrc = $src.Substring($src.IndexOf('private void OnSendRequested('))
    Check ($sendSrc -match 'GetModelFor\(args\.Feature == PromptLogFeature\.PromptGeneration \? AiTask\.PromptWriting') "the request uses the AutoPrompt model the label names"
}
finally {
    if ($chat) { try { $chat.Dispose() } catch { } }
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Stop } catch { Write-Host "  (could not delete $temp)" }
}

Write-Host ""
Write-Host "$($script:pass) passed, $($script:fail) failed"
if ($script:fail -gt 0) { exit 1 }
