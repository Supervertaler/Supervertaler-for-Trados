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
{"aiSettings":{"selectedProvider":"gemini","openaiModel":"gpt-5","claudeModel":"claude-sonnet-5","geminiModel":"gemini-4-argon","deepSeekModel":"deepseek-v4-flash","openRouterModel":"qwen/qwen3.8-27b:free","ollamaModel":"gemini-2.5-flash","mistralModel":"mistral-large-latest",
 "taskModels":[{"provider":"gemini","task":"light","model":"gemini-2.5-flash"},{"provider":"gemini","task":"autoprompt","model":"gemini-2.5-pro"},{"provider":"openai","task":"light","model":"gpt-5-mini"},{"provider":"custom_openai","task":"light","model":"gpt-5"},
  {"provider":"openai","task":"autoprompt","model":"gpt-4o"},{"provider":"claude","task":"light","model":"claude-sonnet-4-5"}]}}
'@
    $s = $parse.Invoke($null, @([string]$json))
    $ai = $s.AiSettings
    Check ($ai.GeminiModel -eq 'gemini-4-carbon') "Gemini 4 Argon reads back as Carbon: $($ai.GeminiModel)"
    Check ($ai.OpenAiModel -eq 'gpt-6.2-sol') "GPT-5 reads back as GPT-6.2 Sol: $($ai.OpenAiModel)"
    Check ($ai.DeepSeekModel -eq 'deepseek-flash') "DeepSeek V4 Flash reads back as deepseek-flash: $($ai.DeepSeekModel)"
    Check ($ai.OpenRouterModel -eq 'qwen/qwen3.8-27b:free') "OpenRouter's withdrawn free Qwen is NOT moved to the paid one (215): $($ai.OpenRouterModel)"
    Check ($ai.MistralModel -eq 'mistral-large') "mistral-large-latest reads back as mistral-large: $($ai.MistralModel)"
    Check ($ai.GetTaskModelChoice('openai', $Prompt) -eq 'gpt-6-luna') "OpenAI AutoPrompt: GPT-4o moved to GPT-6 Luna"
    Check ($ai.GetTaskModelChoice('claude', $Light) -eq 'claude-sonnet-5-6') "Claude Light: Sonnet 4.5 (retired) moved to Sonnet 5.6"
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
    # 216: Google routes 3.5 Flash to 3.6 Flash, but moving the setting lost
    # the "minimal" thinking level 3.5 is sent, so it stays.
    $g35 = $parse.Invoke($null, @([string]'{"aiSettings":{"selectedProvider":"gemini","geminiModel":"gemini-3.5-flash"}}'))
    Check ($g35.AiSettings.GeminiModel -eq 'gemini-3.5-flash' -and -not $g35.AiSettings.MoveOffRetiredModels()) "Gemini 3.5 Flash is kept, and nothing is left to move: $($g35.AiSettings.GeminiModel)"
    foreach ($old in @('gpt-4.1', 'gpt-4.1-mini', 'gpt-4o', 'gpt-4o-mini')) {
        $o = $parse.Invoke($null, @([string]('{"aiSettings":{"openaiModel":"' + $old + '"}}')))
        Check ($o.AiSettings.OpenAiModel -eq 'gpt-6-luna') "$old as the main model goes to GPT-6 Luna, not GPT-5.4 Mini as before 215: $($o.AiSettings.OpenAiModel)"
    }
    $o4 = $parse.Invoke($null, @([string]'{"aiSettings":{"openaiModel":"o4-mini"}}'))
    Check ($o4.AiSettings.OpenAiModel -eq 'gpt-5.6-terra') "o4-mini goes to OpenAI's named replacement, GPT-5.6 Terra: $($o4.AiSettings.OpenAiModel)"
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
    $client = [Activator]::CreateInstance($clientType, @('gemini', 'gemini-3.5-flash', 'test-key', $null, 16384, 0))
    $model = $clientType.GetProperty('Model', [Reflection.BindingFlags]"Instance,NonPublic").GetValue($client, $null)
    $level = $clientType.GetMethod('GeminiThinkingLevelFor', [Reflection.BindingFlags]"Static,NonPublic").Invoke($null, @([string]$model))
    Check ($model -eq 'gemini-3.5-flash' -and $level -eq 'minimal') "a request for 3.5 Flash goes out as 3.5 Flash, thinking level minimal: $model, $level"
    $client.Dispose()
    # ...but a request for the withdrawn free Qwen keeps its id, and fails saying why.
    $client = [Activator]::CreateInstance($clientType, @('openrouter', 'qwen/qwen3.8-27b:free', 'test-key', $null, 16384, 0))
    $model = $clientType.GetProperty('Model', [Reflection.BindingFlags]"Instance,NonPublic").GetValue($client, $null)
    Check ($model -eq 'qwen/qwen3.8-27b:free') "a request for the free Qwen keeps its id: $model"
    $err = $clientType.GetMethod('EnrichErrorMessage', [Reflection.BindingFlags]"Instance,NonPublic").Invoke($client, @('OpenRouter', 400, 'not a valid model ID', $model))
    Check ($err.StartsWith('OpenRouter has withdrawn the free Qwen') -and $err.Contains('choose another model')) "and its error says so first: $($err.Split([char]10)[0])"
    $client.Dispose()

    # ── The free Qwen (215): no longer moved, so no new notice ───────────────
    $qwen = 'qwen/qwen3.8-27b:free'
    function SaveAndRead($settings) {
        # What any save writes, read back the way the next start reads it.
        $ser = New-Object System.Runtime.Serialization.Json.DataContractJsonSerializer($settingsType)
        $ms = New-Object System.IO.MemoryStream
        $ser.WriteObject($ms, $settings)
        $json = [Text.Encoding]::UTF8.GetString($ms.ToArray())
        return @{ Json = $json; Settings = $parse.Invoke($null, @([string]$json)) }
    }
    # The comma keeps a one-item list a list: PowerShell would unroll it to its string.
    function Pending($a) { if ($a.PendingModelNotices) { return ,([string[]]$a.PendingModelNotices.ToArray()) } else { return ,([string[]]@()) } }

    # Two places held it (main model and a per-task choice): neither moves, no
    # notice is recorded, and a fetched list stops offering it.
    $q = $parse.Invoke($null, @([string]('{"aiSettings":{"selectedProvider":"openrouter","openRouterModel":"' + $qwen + '","taskModels":[{"provider":"openrouter","task":"light","model":"' + $qwen + '"}],' +
        '"FetchedModels":[{"Provider":"openrouter","Id":"' + $qwen + '"},{"Provider":"openrouter","Id":"qwen/qwen3.8-27b"}]}}')))
    $qa = $q.AiSettings
    Check ((Pending $qa).Count -eq 0) "a saved free Qwen records no notice: $((Pending $qa) -join ', ')"
    Check ($qa.OpenRouterModel -eq $qwen -and $qa.GetTaskModelChoice('openrouter', $Light) -eq $qwen) "both places keep the free Qwen (its requests explain themselves)"
    Check (@($qa.FetchedModels | Where-Object { $_.Id -eq $qwen }).Count -eq 0 -and @($qa.FetchedModels | Where-Object { $_.Id -eq 'qwen/qwen3.8-27b' }).Count -eq 1) "a fetched list no longer offers the withdrawn model, and keeps the rest"

    # ── A notice 213 or 214 left pending is still shown, at today's price ────
    # 214 moved the user to the paid Qwen and recorded the notice; the pane was
    # never opened before the update.
    $q = $parse.Invoke($null, @([string]('{"aiSettings":{"selectedProvider":"openrouter","openRouterModel":"qwen/qwen3.8-27b","pendingModelNotices":["' + $qwen + '"]}}')))
    $qa = $q.AiSettings
    Check ((Pending $qa).Count -eq 1 -and $qa.OpenRouterModel -eq 'qwen/qwen3.8-27b') "the pending notice and the paid model are read back as they were"
    $texts = $qa.PendingModelNoticeTexts()
    $text = if ($texts.Count -eq 1) { $texts[0].Value } else { '' }
    Check ($text.Contains('OpenRouter has withdrawn the free Qwen 3.8') -and $text.Contains('earlier version') -and $text.Contains('whichever provider') -and $text.Contains('$0.99') -and $text.Contains('$3.20') -and $text.Contains('AI Settings')) "the notice names the withdrawal, the earlier move, that the price depends on the provider, its range, and where to change it"
    Check (-not $text.Contains('$0.06') -and -not $text.Contains('$1.96') -and -not $text.Contains('$0.45')) "and not one provider's price"
    Check (-not $text.Contains([string][char]0x2014)) "the notice has no em dash"

    # The user never opens the pane, and something else saves: the notice is
    # still pending next time.
    $r1 = SaveAndRead $q
    Check ($r1.Json.Contains('"pendingModelNotices":["' + $qwen.Replace('/', '\/') + '"]') -or $r1.Json.Contains('"pendingModelNotices":["' + $qwen + '"]')) "a save before it was shown writes it as pending"
    Check ((Pending $r1.Settings.AiSettings).Count -eq 1 -and $r1.Settings.AiSettings.OpenRouterModel -eq 'qwen/qwen3.8-27b') "the next start still has it pending, once, with the paid model"

    # The notice could not be put in the chat: nothing is marked, it stays.
    Check (-not $r1.Settings.AiSettings.MarkModelNoticesShown([string[]]@())) "a notice that was not shown is not marked"
    Check ((Pending $r1.Settings.AiSettings).Count -eq 1) "and stays pending"

    # Shown: marked, saved, and never again.
    Check ($r1.Settings.AiSettings.MarkModelNoticesShown([string[]]@($qwen))) "a shown notice is marked"
    Check ((Pending $r1.Settings.AiSettings).Count -eq 0 -and $r1.Settings.AiSettings.PendingModelNoticeTexts().Count -eq 0) "nothing is left to show"
    $r2 = SaveAndRead $r1.Settings
    Check (-not $r2.Json.Contains('pendingModelNotices')) "the saved file no longer mentions it"
    Check ((Pending $r2.Settings.AiSettings).Count -eq 0) "the next start shows nothing"
    Check (-not $r2.Settings.AiSettings.MarkModelNoticesShown([string[]]@($qwen))) "marking again changes nothing (no extra save)"

    # Nobody else gets it: other moves are silent, and so is a file without the free Qwen.
    $others = $parse.Invoke($null, @([string]('{"aiSettings":{"openaiModel":"gpt-5","geminiModel":"gemini-4-argon","deepSeekModel":"deepseek-v4-flash","openRouterModel":"google/gemini-4-argon",' +
        '"taskModels":[{"provider":"gemini","task":"light","model":"gemini-2.5-flash"},{"provider":"openai","task":"light","model":"gpt-5-mini"}]}}')))
    Check ($others.AiSettings.GeminiModel -eq 'gemini-4-carbon' -and (Pending $others.AiSettings).Count -eq 0) "Argon, GPT-5, DeepSeek V4 Flash and Gemini 2.5 moves happen silently"
    Check ((Pending $ai).Count -eq 0) "the first file, which held the free Qwen as well, has no notice (215)"
    $plain = SaveAndRead $clean
    Check ((Pending $plain.Settings.AiSettings).Count -eq 0 -and -not $plain.Json.Contains('pendingModelNotices')) "settings with nothing retired carry no notice and write none"
    $paid = $parse.Invoke($null, @([string]'{"aiSettings":{"selectedProvider":"openrouter","openRouterModel":"qwen/qwen3.8-27b"}}'))
    Check ((Pending $paid.AiSettings).Count -eq 0) "someone already on the paid Qwen gets no notice"
    $unknown = $parse.Invoke($null, @([string]'{"aiSettings":{"pendingModelNotices":["no-such-model"]}}'))
    Check ($unknown.AiSettings.PendingModelNoticeTexts().Count -eq 0) "a pending id with no text (a later version's) shows nothing and does not fail"

    # The pane (source, read as text: it cannot run outside Studio).
    $vp = Join-Path $root 'src\Supervertaler.Trados\AiAssistantViewPart.cs'
    if (Test-Path $vp) {
        $src = [IO.File]::ReadAllText($vp)
        Check ($src.Contains('ShowPendingModelNotices();')) "the AI Assistant shows pending notices when it starts"
        $i = $src.IndexOf('private void ShowPendingModelNotices()')
        $body = if ($i -ge 0) { $src.Substring($i, 2200) } else { '' }
        $add = $body.IndexOf('AddNoticeMessage(notice.Value);'); $mark = $body.IndexOf('shown.Add(notice.Key);'); $save = $body.IndexOf('MarkModelNoticesShown(shown)')
        Check ($add -ge 0 -and $mark -gt $add -and $save -gt $mark) "a notice is marked shown only after it is in the chat, and saved after that"
        Check ($body.Contains('SettingsService.UpdateIf')) "the mark is saved through the shared settings"
    } else { Write-Host "  (source not beside this script: the pane checks skipped)" }
}
finally {
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host ""
Write-Host "$script:pass passed, $script:fail failed"
if ($script:fail -gt 0) { exit 1 }
