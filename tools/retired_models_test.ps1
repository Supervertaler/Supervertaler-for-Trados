# Saved models the provider has shut down (213; core LlmModels.RetiredModels).
# Checked against the built plugin DLL, outside Studio: a settings file holding
# a retired model id - as the main model of a provider or as a per-task choice -
# reads back with the provider's replacement, a still-served or custom id is
# left alone, and a request built from those settings goes out with the
# replacement. Makes no AI request.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\retired_models_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's Release build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\retired_models_test.ps1
#
# Uses a data folder of its own under %TEMP%, deleted at the end. Reads no real
# settings or key file.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Release') } else { @('Studio18\Release', 'Studio17\Release') }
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

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class RetiredModelsResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[RetiredModelsResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}

$temp = Join-Path $env:TEMP ("sv-retired-models-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
$paths = $asm.GetType('Supervertaler.Core.SupervertalerPaths', $false)
if (-not $paths) { throw "SupervertalerPaths not found: the test will not run against the real data folder" }
$paths.GetMethod('Set').Invoke($null, @([string]$temp)) | Out-Null
Check ([string]::Equals([string]$paths.GetProperty('Root').GetValue($null, $null), $temp, [StringComparison]::OrdinalIgnoreCase)) "data folder is the temp folder"

try {
    $private = [Reflection.BindingFlags]"Static,NonPublic"
    $settingsType = $asm.GetType('Supervertaler.Trados.Settings.TermLensSettings')
    $parse = $settingsType.GetMethod('Parse', $private)
    $taskType = $asm.GetType('Supervertaler.Trados.Settings.AiTask')
    $Light = [Enum]::Parse($taskType, 'Light'); $Prompt = [Enum]::Parse($taskType, 'PromptWriting')

    # A settings file as an older plugin wrote it: every provider on a model
    # since retired, per-task choices on retired ones, and a custom endpoint whose
    # own model happens to share a retired OpenAI name.
    $json = @'
{"aiSettings":{"selectedProvider":"gemini","openaiModel":"gpt-5","claudeModel":"claude-sonnet-5","geminiModel":"gemini-4-argon","deepSeekModel":"deepseek-v4-flash","openRouterModel":"qwen/qwen3.8-27b:free","ollamaModel":"gemini-2.5-flash",
 "taskModels":[{"provider":"gemini","task":"light","model":"gemini-2.5-flash"},{"provider":"gemini","task":"autoprompt","model":"gemini-2.5-pro"},{"provider":"openai","task":"light","model":"gpt-5-mini"},{"provider":"custom_openai","task":"light","model":"gpt-5"}]}}
'@
    $s = $parse.Invoke($null, @([string]$json))
    $ai = $s.AiSettings
    Check ($ai.GeminiModel -eq 'gemini-4-carbon') "Gemini 4 Argon reads back as Carbon: $($ai.GeminiModel)"
    Check ($ai.OpenAiModel -eq 'gpt-6.2-sol') "GPT-5 reads back as GPT-6.2 Sol: $($ai.OpenAiModel)"
    Check ($ai.DeepSeekModel -eq 'deepseek-flash') "DeepSeek V4 Flash reads back as deepseek-flash: $($ai.DeepSeekModel)"
    Check ($ai.OpenRouterModel -eq 'qwen/qwen3.8-27b') "OpenRouter's withdrawn free Qwen reads back as the same model, paid: $($ai.OpenRouterModel)"
    Check ($ai.ClaudeModel -eq 'claude-sonnet-5') "a superseded model that still answers is kept: $($ai.ClaudeModel)"
    Check ($ai.OllamaModel -eq 'gemini-2.5-flash') "a local model is never renamed: $($ai.OllamaModel)"
    Check ($ai.GetSelectedModel() -eq 'gemini-4-carbon') "the Translation model is Carbon"
    Check ($ai.GetTaskModelChoice('gemini', $Light) -eq 'gemini-3.5-flash-lite') "Gemini Light: 2.5 Flash moved to 3.5 Flash-Lite"
    Check ($ai.GetTaskModelChoice('gemini', $Prompt) -eq 'gemini-3.8-flash') "Gemini AutoPrompt: 2.5 Pro moved to 3.8 Flash"
    Check ($ai.GetModelFor($Light) -eq 'gemini-3.5-flash-lite') "a Light request goes to 3.5 Flash-Lite"
    Check ($ai.GetTaskModelChoice('openai', $Light) -eq 'gpt-6.1-terra') "OpenAI Light: GPT-5 Mini moved to GPT-6.1 Terra"
    Check ($ai.GetTaskModelChoice('custom_openai', $Light) -eq 'gpt-5') "a custom endpoint's own 'gpt-5' is left alone"

    # Nothing retired: nothing changes, and the call says so.
    $clean = $parse.Invoke($null, @([string]'{"aiSettings":{"selectedProvider":"openai","openaiModel":"gpt-6.1-sol","geminiModel":"gemini-3.8-flash"}}'))
    Check ($clean.AiSettings.OpenAiModel -eq 'gpt-6.1-sol') "GPT-6.1 Sol, superseded but served, is kept"
    Check (-not $clean.AiSettings.MoveOffRetiredModels()) "a second pass finds nothing to move"
    Check (-not $ai.MoveOffRetiredModels()) "and nor does one over settings already moved"

    # A brand-new settings file starts on the new defaults.
    $fresh = $parse.Invoke($null, @([string]'{}'))
    Check ($fresh.AiSettings.OpenAiModel -eq 'gpt-6.2-sol') "a new installation starts on GPT-6.2 Sol: $($fresh.AiSettings.OpenAiModel)"

    # The request: the client sends the replacement even for an id that bypassed
    # the settings (typed into SuperBench, say).
    $clientType = $asm.GetType('Supervertaler.Core.LlmClient')
    $client = [Activator]::CreateInstance($clientType, @('gemini', 'gemini-2.5-pro', 'test-key', $null, 16384, 0))
    $model = $clientType.GetProperty('Model', [Reflection.BindingFlags]"Instance,NonPublic").GetValue($client, $null)
    Check ($model -eq 'gemini-3.8-flash') "a request for 2.5 Pro goes out as 3.8 Flash: $model"
    $client.Dispose()
}
finally {
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host ""
Write-Host "$script:pass passed, $script:fail failed"
if ($script:fail -gt 0) { exit 1 }
