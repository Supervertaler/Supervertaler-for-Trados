# An AI provider's refusal in plain words (216; core ProviderErrorMessage).
# Checked against the built plugin DLL, outside Studio: for every provider and
# every kind of refusal, a canned response body goes in and one or two plain
# sentences come out, with a details line (status, error type, request id) and
# never the JSON, an API key or anything from the request.
#
# CALLS NO PROVIDER. The bodies are canned, written from each provider's own
# documentation (checked 2026-12-18). Where a provider documents no body shape
# (Mistral 401/429, xAI, DeepSeek) the OpenAI-compatible shape is assumed and
# the case says so. The one network use is a listener on 127.0.0.1 that plays a
# provider, to check that LlmClient passes the response headers on.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\provider_error_message_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's Release build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\provider_error_message_test.ps1
#
# Uses a data folder of its own under %TEMP%, deleted at the end. Reads no real
# settings or key file. Every key below is made up.
#
# This file is ASCII on purpose (Windows PowerShell reads a script without a
# BOM as ANSI): other characters are written as \uXXXX and unescaped.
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

Add-Type -AssemblyName System.Net.Http
Add-Type -ReferencedAssemblies System.dll -TypeDefinition @"
using System; using System.IO; using System.Net; using System.Reflection; using System.Text; using System.Threading;
using System.Collections.Generic;
public static class ProviderErrorResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
public static class ProviderErrorLog {
    public static readonly List<string> Lines = new List<string>();
    public static void Add(string line) { lock (Lines) Lines.Add(line); }
    public static Action<string> Sink() { return Add; }
    public static Action<string> Throwing() { return delegate(string s) { throw new InvalidOperationException("log is broken"); }; }
}
// Plays a provider on 127.0.0.1: every request gets the same canned reply.
public sealed class CannedProvider : IDisposable {
    readonly HttpListener _listener = new HttpListener();
    readonly Thread _thread;
    public int Status; public string Body; public string RequestId; public string RetryAfter;
    public int Requests;
    public readonly int Port;
    public CannedProvider() {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start(); Port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        _listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
        _listener.Start();
        _thread = new Thread(Serve); _thread.IsBackground = true; _thread.Start();
    }
    void Serve() {
        while (_listener.IsListening) {
            HttpListenerContext c;
            try { c = _listener.GetContext(); } catch { return; }
            try {
                Interlocked.Increment(ref Requests);
                using (var r = new StreamReader(c.Request.InputStream)) r.ReadToEnd();
                c.Response.StatusCode = Status;
                if (RequestId != null) c.Response.AddHeader("x-request-id", RequestId);
                if (RetryAfter != null) c.Response.AddHeader("Retry-After", RetryAfter);
                var bytes = Encoding.UTF8.GetBytes(Body ?? "");
                c.Response.ContentType = "application/json";
                c.Response.OutputStream.Write(bytes, 0, bytes.Length);
                c.Response.Close();
            } catch { }
        }
    }
    public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
}
"@
[ProviderErrorResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}
function U([string]$s) { return [regex]::Unescape($s) }

$temp = Join-Path $env:TEMP ("sv-provider-error-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
$paths = $asm.GetType('Supervertaler.Core.SupervertalerPaths', $false)
if (-not $paths) { throw "SupervertalerPaths not found: the test will not run against the real data folder" }
$paths.GetMethod('Set').Invoke($null, @([string]$temp)) | Out-Null
Check ([string]::Equals([string]$paths.GetProperty('Root').GetValue($null, $null), $temp, [StringComparison]::OrdinalIgnoreCase)) "data folder is the temp folder"

$pem = $asm.GetType('Supervertaler.Core.ProviderErrorMessage', $true)
$mExplain = $pem.GetMethod('Explain')
$mNoReply = $pem.GetMethod('ExplainNoReply')
$mIsError = $pem.GetMethod('IsErrorReply')

# Everything the function has said in this run, for the checks at the end that
# hold for every case: no JSON, no body, no key, a sane length.
$script:said = New-Object System.Collections.Generic.List[object]
$script:secrets = New-Object System.Collections.Generic.List[string]

function Explain([string]$provider, [int]$status, $body, $model = $null, $requestId = $null, $retryAfter = $null, $apiKey = $null) {
    $e = $mExplain.Invoke($null, [object[]]@($provider, $status, [string]$body, [string]$model, [string]$requestId, [string]$retryAfter, [string]$apiKey))
    $script:said.Add(@{ e = $e; body = [string]$body; provider = $provider; status = $status })
    return $e
}

# One case: a canned reply, the kind expected, and words the text must hold.
function Case([string]$what, [string]$provider, [int]$status, [string]$body, [string]$kind, [string[]]$has = @(),
              $model = $null, $requestId = $null, $retryAfter = $null, [string[]]$hasNot = @()) {
    $e = Explain $provider $status $body $model $requestId $retryAfter
    $text = [string]$e.Text
    $ok = ([string]$e.Kind -eq $kind)
    $why = ''
    if (-not $ok) { $why = " [kind $($e.Kind), wanted $kind]" }
    foreach ($h in $has) { if ($text.IndexOf($h, [StringComparison]::Ordinal) -lt 0) { $ok = $false; $why += " [missing '$h']" } }
    foreach ($h in $hasNot) { if ($text.IndexOf($h, [StringComparison]::Ordinal) -ge 0) { $ok = $false; $why += " [has '$h']" } }
    if (-not $ok) { $why += " => $text" }
    Check $ok "$what$why"
}

try {
    # ── 1 Anthropic ─────────────────────────────────────────────────────────
    Write-Host "1 Anthropic (Claude)"
    # The report this change answers: sent as it arrived, shown as a sentence.
    $credit = '{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the Anthropic API. Please go to Plans & Billing to upgrade or purchase credits."},"request_id":"req_011CSHoEeqs5C35K2UUqR7Fy"}'
    Case "credit balance too low (400) -> no credit, with the Billing page" 'Claude' 400 $credit 'NoCredit' @('Anthropic refused the request because your account has no credit left', 'platform.claude.com/spending/billing', 'Details: Claude, HTTP 400, invalid_request_error, request req_011CSHoEeqs5C35K2UUqR7Fy') -hasNot @('Plans & Billing')
    Case "402 billing_error" 'Claude' 402 '{"type":"error","error":{"type":"billing_error","message":"There is a problem with your billing."},"request_id":"req_01"}' 'NoCredit' @('no credit left', 'billing_error')
    Case "a spend limit the user set (400)" 'Claude' 400 '{"type":"error","error":{"type":"invalid_request_error","message":"You have reached your specified API usage limits. You will regain access on 2027-01-01 at 00:00 UTC."}}' 'NoCredit' @('reached its spending limit', 'platform.claude.com/spending/spend-limits')
    Case "the tier's spend cap (429, error_code enforced_spend_limit_reached)" 'Claude' 429 '{"type":"error","error":{"type":"rate_limit_error","message":"You have reached your API usage limits: your organization has reached its monthly spend limit.","details":{"error_code":"enforced_spend_limit_reached"}}}' 'NoCredit' @('reached its spending limit')
    Case "401 authentication_error" 'Claude' 401 '{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"},"request_id":"req_02"}' 'BadKey' @('Anthropic did not accept the API key', 'Settings > AI Settings', 'HTTP 401', 'request req_02')
    Case "403 permission_error" 'Claude' 403 '{"type":"error","error":{"type":"permission_error","message":"Your API key does not have permission to use the specified resource."}}' 'NotAllowed' @('not allowed to do it')
    Case "404 not_found_error names the model" 'Claude' 404 '{"type":"error","error":{"type":"not_found_error","message":"model: claude-nonexistent-9"}}' 'ModelNotFound' @((U 'does not offer the model \u201Cclaude-nonexistent-9\u201D'), 'Choose another model') -model 'claude-nonexistent-9'
    Case "413 request_too_large" 'Claude' 413 '{"type":"error","error":{"type":"request_too_large","message":"Request exceeds the maximum allowed number of bytes."}}' 'RequestTooLarge' @('too large for', 'Send less')
    Case "400 prompt is too long" 'Claude' 400 '{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 213548 tokens > 200000 maximum"}}' 'RequestTooLarge' @((U 'too large for \u201Cclaude-sonnet-5-5\u201D')) -model 'claude-sonnet-5-5'
    Case "429 rate_limit_error with retry-after" 'Claude' 429 '{"type":"error","error":{"type":"rate_limit_error","message":"This request would exceed your organization''s rate limit of 30,000 input tokens per minute."}}' 'RateLimited' @('rate limit', 'Try again in 20 seconds.') -retryAfter '20'
    Case "429 without a wait" 'Claude' 429 '{"type":"error","error":{"type":"rate_limit_error","message":"Number of request tokens has exceeded your per-minute rate limit"}}' 'RateLimited' @('Wait a minute and try again')
    Case "500 api_error" 'Claude' 500 '{"type":"error","error":{"type":"api_error","message":"Internal server error"}}' 'Overloaded' @('overloaded or temporarily unavailable', 'at their end')
    Case "529 overloaded_error" 'Claude' 529 '{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"},"request_id":"req_03"}' 'Overloaded' @('Anthropic is overloaded', 'HTTP 529', 'overloaded_error')
    Case "504 timeout_error" 'Claude' 504 '{"type":"error","error":{"type":"timeout_error","message":"Request timed out"}}' 'TimedOut' @('took too long to answer')
    Case "an error event in a stream that began with 200" 'Claude' 200 '{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}' 'Overloaded' @('Anthropic is overloaded')
    Case "another 400 says what Anthropic said, as a sentence" 'Claude' 400 '{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens: 65536 > 64000, which is the maximum allowed number of output tokens for this model"}}' 'Unknown' @('Anthropic did not accept the request. It said:', 'max_tokens: 65536 > 64000')

    # ── 2 OpenAI ────────────────────────────────────────────────────────────
    Write-Host "2 OpenAI"
    Case "429 insufficient_quota is no credit, not a rate limit" 'OpenAI' 429 '{"error":{"message":"You exceeded your current quota, please check your plan and billing details. For more information on this error, read the docs: https://platform.openai.com/docs/guides/error-codes/api-errors.","type":"insufficient_quota","param":null,"code":"insufficient_quota"}}' 'NoCredit' @('OpenAI refused the request because your account has no credit left', 'platform.openai.com/settings/organization/billing') -hasNot @('rate limit')
    Case "429 credit_balance_exhausted" 'OpenAI' 429 '{"error":{"message":"Your credit balance is exhausted.","type":"insufficient_quota","code":"credit_balance_exhausted"}}' 'NoCredit' @('no credit left')
    Case "429 project_spend_limit_exceeded" 'OpenAI' 429 '{"error":{"message":"This project has reached its monthly budget.","type":"invalid_request_error","code":"project_spend_limit_exceeded"}}' 'NoCredit' @('reached its spending limit', 'platform.openai.com/settings/organization/limits')
    $openAiKey = 'sk-proj-EXAMPLEnotARealKEY0000000000000000abcd'
    $script:secrets.Add($openAiKey)
    Case "401 incorrect key: the key is not repeated" 'OpenAI' 401 ('{"error":{"message":"Incorrect API key provided: ' + $openAiKey + '. You can find your API key at https://platform.openai.com/account/api-keys.","type":"invalid_request_error","param":null,"code":"invalid_api_key"}}') 'BadKey' @('OpenAI did not accept the API key', 'platform.openai.com/settings/organization/api-keys')
    Case "429 rate limit: the wait is read from the sentence" 'OpenAI' 429 '{"error":{"message":"Rate limit reached for gpt-6-luna in organization org-EXAMPLE on tokens per min (TPM): Limit 30000, Used 29000, Requested 2000. Please try again in 2.4s. Visit https://platform.openai.com/account/rate-limits to learn more.","type":"tokens","param":null,"code":"rate_limit_exceeded"}}' 'RateLimited' @('Try again in 3 seconds.')
    Case "429 rate limit: 1m30s" 'OpenAI' 429 '{"error":{"message":"Rate limit reached. Please try again in 1m30s.","type":"requests","code":"rate_limit_exceeded"}}' 'RateLimited' @('Try again in about 2 minutes.')
    Case "403 model_not_found" 'OpenAI' 403 '{"error":{"message":"Project `proj_EXAMPLE` does not have access to model `gpt-9`","type":"invalid_request_error","param":null,"code":"model_not_found"}}' 'ModelNotFound' @((U 'does not offer the model \u201Cgpt-9\u201D'), 'no access to it') -model 'gpt-9'
    Case "404 model does not exist" 'OpenAI' 404 '{"error":{"message":"The model `gpt-9` does not exist or you do not have access to it.","type":"invalid_request_error","param":null,"code":"model_not_found"}}' 'ModelNotFound' @('Choose another model')
    Case "400 context_length_exceeded" 'OpenAI' 400 '{"error":{"message":"This model''s maximum context length is 1050000 tokens. However, your messages resulted in 1200000 tokens.","type":"invalid_request_error","param":"messages","code":"context_length_exceeded"}}' 'RequestTooLarge' @('more text was sent than it can read at once')
    Case "400 content_policy_violation" 'OpenAI' 400 '{"error":{"message":"Your request was rejected as a result of our safety system.","type":"invalid_request_error","param":null,"code":"content_policy_violation"}}' 'ContentBlocked' @('OpenAI blocked the request with its safety filter', 'another model or provider')
    Case "403 country not supported" 'OpenAI' 403 '{"error":{"message":"Country, region, or territory not supported","type":"request_forbidden","param":null,"code":"unsupported_country_region_territory"}}' 'NotAllowed' @('does not offer this service in your country or region')
    Case "500 server error" 'OpenAI' 500 '{"error":{"message":"The server had an error while processing your request. Sorry about that!","type":"server_error","param":null,"code":null}}' 'Overloaded' @('OpenAI is overloaded or temporarily unavailable')
    Case "503 server_is_overloaded with Retry-After" 'OpenAI' 503 '{"error":{"message":"The engine is currently overloaded, please try again later.","type":"service_unavailable_error","code":"server_is_overloaded"}}' 'Overloaded' @('Try again in 30 seconds, or use another model') -retryAfter '30'
    Case "a 200 whose choice stopped at content_filter" 'OpenAI' 200 '{"id":"chatcmpl-1","choices":[{"index":0,"message":{"role":"assistant","content":null},"finish_reason":"content_filter"}]}' 'ContentBlocked' @('safety filter')

    # ── 3 Google Gemini ─────────────────────────────────────────────────────
    Write-Host "3 Google Gemini (generateContent shape, and the snake_case codes of the current error reference)"
    Case "400 API_KEY_INVALID is a key problem, not a bad request" 'Gemini' 400 '{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID","domain":"googleapis.com","metadata":{"service":"generativelanguage.googleapis.com"}}]}}' 'BadKey' @('Google (Gemini) did not accept the API key', 'aistudio.google.com/apikeys')
    Case "401 authentication" 'Gemini' 401 '{"error":{"code":"authentication","message":"Invalid API key."}}' 'BadKey' @('did not accept the API key')
    Case "403 a key reported as leaked" 'Gemini' 403 '{"error":{"code":403,"message":"Your API key was reported as leaked. Please use another API key.","status":"PERMISSION_DENIED"}}' 'BadKey' @('you can make a new one')
    Case "429 RESOURCE_EXHAUSTED: the wait is RetryInfo's retryDelay" 'Gemini' 429 '{"error":{"code":429,"message":"You exceeded your current quota, please check your plan and billing details.","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaMetric":"generativelanguage.googleapis.com/generate_content_free_tier_requests","quotaId":"GenerateRequestsPerMinutePerProjectPerModel-FreeTier"}]},{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"28s"}]}}' 'RateLimited' @('Google (Gemini) turned the request away', 'Try again in 28 seconds.')
    Case "429 quota_exceeded" 'Gemini' 429 '{"error":{"code":"quota_exceeded","message":"Daily quota exceeded."}}' 'RateLimited' @('Wait a minute and try again')
    Case "402 payment_required" 'Gemini' 402 '{"error":{"code":"payment_required","message":"Your prepaid credits are depleted."}}' 'NoCredit' @('no credit left', 'aistudio.google.com/billing')
    Case "400 failed_precondition: billing not set up" 'Gemini' 400 '{"error":{"code":400,"message":"Gemini API free tier is not available in your country. Please enable billing on your project in Google AI Studio.","status":"FAILED_PRECONDITION"}}' 'NoCredit' @('billing is not set up for this API key', 'aistudio.google.com/billing')
    Case "400 user location is not supported" 'Gemini' 400 '{"error":{"code":400,"message":"User location is not supported for the API use.","status":"FAILED_PRECONDITION"}}' 'NotAllowed' @('in your country or region')
    Case "403 PERMISSION_DENIED" 'Gemini' 403 '{"error":{"code":403,"message":"Permission denied on resource project example.","status":"PERMISSION_DENIED"}}' 'NotAllowed' @('not allowed to do it')
    Case "404 model_not_found" 'Gemini' 404 '{"error":{"code":"model_not_found","message":"Model gemini-9-ultra was not found."}}' 'ModelNotFound' @((U '\u201Cgemini-9-ultra\u201D')) -model 'gemini-9-ultra'
    Case "404 NOT_FOUND (generateContent)" 'Gemini' 404 '{"error":{"code":404,"message":"models/gemini-9-ultra is not found for API version v1beta, or is not supported for generateContent.","status":"NOT_FOUND"}}' 'ModelNotFound' @('Choose another model')
    Case "400 input token count" 'Gemini' 400 '{"error":{"code":400,"message":"The input token count (1200000) exceeds the maximum number of tokens allowed (1048576).","status":"INVALID_ARGUMENT"}}' 'RequestTooLarge' @('too large for this model')
    Case "503 UNAVAILABLE" 'Gemini' 503 '{"error":{"code":503,"message":"The model is overloaded. Please try again later.","status":"UNAVAILABLE"}}' 'Overloaded' @('Google (Gemini) is overloaded')
    Case "504 DEADLINE_EXCEEDED" 'Gemini' 504 '{"error":{"code":504,"message":"Deadline expired before operation could complete.","status":"DEADLINE_EXCEEDED"}}' 'TimedOut' @('took too long')
    Case "the error wrapped in an array (streamed endpoint)" 'Gemini' 503 '[{"error":{"code":503,"message":"The service is currently unavailable.","status":"UNAVAILABLE"}}]' 'Overloaded' @('UNAVAILABLE')
    Case "a 200 with promptFeedback.blockReason" 'Gemini' 200 '{"promptFeedback":{"blockReason":"SAFETY","safetyRatings":[{"category":"HARM_CATEGORY_DANGEROUS_CONTENT","probability":"HIGH"}]},"usageMetadata":{"promptTokenCount":12}}' 'ContentBlocked' @('Google (Gemini) blocked the request with its safety filter', 'blockReason SAFETY')
    Case "a 200 whose candidate stopped for PROHIBITED_CONTENT" 'Gemini' 200 '{"candidates":[{"finishReason":"PROHIBITED_CONTENT","index":0}],"usageMetadata":{"promptTokenCount":12}}' 'ContentBlocked' @('safety filter')

    # ── 4 OpenRouter ────────────────────────────────────────────────────────
    Write-Host "4 OpenRouter"
    Case "402 insufficient credits" 'OpenRouter' 402 '{"error":{"code":402,"message":"Insufficient credits. Add more using https://openrouter.ai/credits"}}' 'NoCredit' @('OpenRouter refused the request because your account has no credit left', 'openrouter.ai/credits')
    Case "401 no credentials" 'OpenRouter' 401 '{"error":{"code":401,"message":"No auth credentials found"}}' 'BadKey' @('OpenRouter did not accept the API key')
    Case "403 moderation (metadata.reasons)" 'OpenRouter' 403 '{"error":{"code":403,"message":"Your input was flagged.","metadata":{"reasons":["violence"],"flagged_input":"...","provider_name":"Acme","model_slug":"acme/model"}}}' 'ContentBlocked' @('blocked the request with its safety filter') -hasNot @('violence')
    Case "403 budget (metadata.limit_usd)" 'OpenRouter' 403 '{"error":{"code":403,"message":"Key limit exceeded.","metadata":{"limit_source":"key","scope":"monthly","limit_usd":10,"spend_usd":10.02}}}' 'NoCredit' @('reached its spending limit')
    Case "429 with the docs' own example body" 'OpenRouter' 429 '{"error":{"code":429,"message":"Rate limit exceeded","metadata":{"error_type":"rate_limit_exceeded","provider_code":"rate_limited"}}}' 'RateLimited' @('Try again in 12 seconds.') -retryAfter '12'
    Case "404 no endpoints for the model" 'OpenRouter' 404 '{"error":{"code":404,"message":"No endpoints found for acme/model-9."}}' 'ModelNotFound' @((U '\u201Cacme/model-9\u201D')) -model 'acme/model-9'
    Case "400 not a valid model ID" 'OpenRouter' 400 '{"error":{"code":400,"message":"acme/model-9 is not a valid model ID"}}' 'ModelNotFound' @('Choose another model')
    Case "400 context_length_exceeded in metadata" 'OpenRouter' 400 '{"error":{"code":400,"message":"This endpoint cannot take a request this long.","metadata":{"error_type":"context_length_exceeded"}}}' 'RequestTooLarge' @('too large')
    Case "408 timeout" 'OpenRouter' 408 '{"error":{"code":408,"message":"Your request timed out"}}' 'TimedOut' @('took too long')
    Case "502 model down" 'OpenRouter' 502 '{"error":{"code":502,"message":"Your chosen model is down or we received an invalid response from it"}}' 'Overloaded' @('OpenRouter is overloaded or temporarily unavailable')
    Case "503 no provider available" 'OpenRouter' 503 '{"error":{"code":503,"message":"There is no available model provider that meets your routing requirements"}}' 'Overloaded' @('use another model or provider')
    Case "an error at the top of a 200" 'OpenRouter' 200 '{"error":{"code":502,"message":"Provider returned error","metadata":{"error_type":"provider_overloaded"}}}' 'Overloaded' @('overloaded')
    Case "an error inside choices[0] of a 200" 'OpenRouter' 200 '{"id":"gen-1","choices":[{"finish_reason":"error","error":{"code":429,"message":"Upstream rate limit","metadata":{"error_type":"rate_limit_exceeded"}}}]}' 'RateLimited' @('rate limit')
    Case "a refusal the upstream model's provider passed on as JSON" 'OpenRouter' 400 '{"error":{"code":400,"message":"Provider returned error {\"error\":{\"message\":\"temperature must be 1\",\"type\":\"invalid_request_error\"}}","metadata":{"provider_name":"Acme"}}}' 'Unknown' @('It said:', 'Provider returned error')

    # ── 5 Mistral, xAI, DeepSeek ────────────────────────────────────────────
    Write-Host "5 Mistral, xAI (Grok), DeepSeek (401/429 body shapes are not documented by these providers: assumed)"
    Case "Mistral 401 (assumed shape)" 'Mistral' 401 '{"message":"Unauthorized","request_id":"0123456789abcdef0123456789abcdef"}' 'BadKey' @('Mistral did not accept the API key', 'console.mistral.ai/api-keys', 'request 0123456789abcdef0123456789abcdef')
    Case "Mistral 402 (free-mode key, code 2314)" 'Mistral' 402 '{"object":"error","message":"Payment required","type":"payment_required","code":"2314"}' 'NoCredit' @('no credit left', "on the provider's billing page", '2314')
    Case "Mistral 422 (the documented validation shape)" 'Mistral' 422 '{"detail":[{"loc":["body","temperature"],"msg":"Input should be less than or equal to 1.5","type":"less_than_equal","input":3}]}' 'Unknown' @('Mistral did not accept the request. It said:', 'Input should be less than or equal to 1.5')
    Case "Mistral 429 (assumed shape)" 'Mistral' 429 '{"object":"error","message":"Requests rate limit exceeded","type":"rate_limited","param":null,"code":"1300"}' 'RateLimited' @('Mistral turned the request away')
    $xaiKey = 'xai-EXAMPLEnotARealKEY000000000000000000000000'
    $script:secrets.Add($xaiKey)
    Case "xAI 400 for an incorrect key (it answers 400, not 401)" 'Grok' 400 ('{"code":"Client specified an invalid argument","error":"Incorrect API key provided: ' + $xaiKey + '. You can obtain an API key from https://console.x.ai."}') 'BadKey' @('xAI (Grok) did not accept the API key', 'console.x.ai')
    Case "xAI 404 model not found" 'Grok' 404 '{"code":"Some requested entity was not found","error":"The model grok-9 does not exist or your team does not have access to it."}' 'ModelNotFound' @('Choose another model')
    Case "xAI 429 with no body" 'Grok' 429 '' 'RateLimited' @('xAI (Grok) turned the request away', 'empty reply')
    Case "DeepSeek 402 Insufficient Balance" 'DeepSeek' 402 '{"error":{"message":"Insufficient Balance","type":"unknown_error","param":null,"code":"invalid_request_error"}}' 'NoCredit' @('DeepSeek refused the request because your account has no credit left', 'platform.deepseek.com/top_up')
    Case "DeepSeek 401 Authentication Fails" 'DeepSeek' 401 '{"error":{"message":"Authentication Fails, Your api key is invalid","type":"authentication_error","param":null,"code":"invalid_request_error"}}' 'BadKey' @('platform.deepseek.com/api_keys')
    Case "DeepSeek 503 Server Overloaded" 'DeepSeek' 503 '{"error":{"message":"Server Overloaded","type":"server_error"}}' 'Overloaded' @('DeepSeek is overloaded')

    # ── 6 Ollama and a custom server ────────────────────────────────────────
    Write-Host "6 Ollama and a custom OpenAI-compatible server"
    Case "Ollama: a model that was never pulled" 'Ollama' 404 '{"error":"model ''gemma9:27b'' not found"}' 'LocalModelMissing' @((U 'Ollama has not downloaded the model \u201Cgemma9:27b\u201D yet'), (U 'run \u201Collama pull gemma9:27b\u201D')) -model 'gemma9:27b'
    Case "Ollama: the same from its OpenAI-compatible endpoint" 'Ollama' 404 '{"error":{"message":"model \"gemma9:27b\" not found, try pulling it first","type":"api_error","param":null,"code":null}}' 'LocalModelMissing' @('ollama pull gemma9:27b') -model 'gemma9:27b'
    Case "Ollama: 500 says what Ollama said" 'Ollama' 500 '{"error":"the model failed to generate a response"}' 'Overloaded' @('Ollama ran into a problem while answering (error 500). It said:', 'the model failed to generate a response') -hasNot @('at their end')
    Case "custom server: 404 names the model and the base URL" 'Custom OpenAI' 404 '{"error":{"message":"The model `acme-large` does not exist","type":"invalid_request_error","code":"model_not_found"}}' 'ModelNotFound' @((U 'The server did not find the model \u201Cacme-large\u201D'), 'base URL') -model 'acme-large'
    Case "custom server: 401" 'Custom OpenAI' 401 '{"error":{"message":"Invalid token","type":"auth_error"}}' 'BadKey' @('Your custom AI provider did not accept the API key') -hasNot @('you can make a new one')
    Case "custom server: 402 names no page it cannot know" 'Custom OpenAI' 402 '{"error":{"message":"Payment required"}}' 'NoCredit' @("Add credit on the provider's billing page")
    Case "custom server: plain text instead of JSON" 'Custom OpenAI' 400 'the request exceeds the Context Window of this model' 'RequestTooLarge' @('too large')
    Case "a provider this build has no name for is named as given" 'Acme AI' 500 '{"error":{"message":"boom"}}' 'Overloaded' @('Acme AI is overloaded')

    # ── 7 Hostile replies ───────────────────────────────────────────────────
    Write-Host "7 Hostile replies"
    Case "no body at all, 500" 'Claude' 500 $null 'Overloaded' @('Anthropic is overloaded', 'empty reply')
    Case "an empty body, 400" 'OpenAI' 400 '' 'Unknown' @('OpenAI returned an error without saying why (error 400)', 'send the Details line below')
    Case "only white space" 'OpenAI' 418 "  `r`n`t " 'Unknown' @('without saying why (error 418)')
    $html502 = '<html><head><title>502 Bad Gateway</title></head><body><center><h1>502 Bad Gateway</h1></center><hr><center>nginx</center></body></html>'
    Case "an HTML error page from a proxy, 502" 'Claude' 502 $html502 'Overloaded' @('An error page came back instead of an answer (error 502)', 'proxy or gateway', (U 'an HTML page (\u201C502 Bad Gateway\u201D)')) -hasNot @('<', 'nginx')
    Case "an HTML page from a company proxy, 403: the key is not blamed" 'OpenAI' 403 "<!DOCTYPE html>`n<html><head><title>Access Denied &amp; Blocked</title></head><body>Blocked by policy. Your IP 10.0.0.1</body></html>" 'Unknown' @('An error page came back instead of an answer (error 403)', 'check your VPN or proxy', 'Access Denied & Blocked') -hasNot @('not allowed', '10.0.0.1')
    Case "an HTML page with a 200" 'Gemini' 200 '<html><body>Sign in to the hotel wifi</body></html>' 'Unknown' @('An error page came back') -hasNot @('hotel')
    Case "JSON cut off in the middle of the message, 529" 'Claude' 529 '{"type":"error","error":{"type":"overloaded_error","message":"Overloa' 'Overloaded' @('Anthropic is overloaded', 'overloaded_error')
    Case "JSON cut off, 429 quota" 'OpenAI' 429 '{"error":{"message":"You exceeded your current quota, please check your plan and bill' 'RateLimited' @('rate limit')
    Case "JSON cut off before anything useful, 400" 'OpenAI' 400 '{"error":{"mess' 'Unknown' @('without saying why')
    Case "JSON cut off, the sentence still shown, 400" 'OpenAI' 400 '{"error":{"message":"Unsupported value: temperature does not support 0.3 with this mod' 'Unknown' @('It said:', 'Unsupported value: temperature')
    Case "a 200 with an error object" 'OpenAI' 200 '{"error":{"message":"The server is busy.","type":"server_error"}}' 'Overloaded' @('overloaded')
    Case "a 200 with an error this build does not know" 'Custom OpenAI' 200 '{"error":{"message":"Tenant suspended","type":"tenant_error"}}' 'Unknown' @('answered with an error instead of a reply. It said:', 'Tenant suspended')
    foreach ($odd in @('null', '[]', '{}', '42', '"just a string"', '[1,2,3]', '{"error":null}', '{"error":[]}', '{"error":{"message":null}}', '{"error":{"message":{"deep":"er"}}}', '{"error":42}', '}{', '{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{{')) {
        $threw = $false
        try { $e = Explain 'OpenAI' 400 $odd } catch { $threw = $true; Write-Host "  $_" }
        Check (-not $threw -and [string]$e.Message -ne '') "does not throw and still says something: $odd"
    }

    # A very long message is capped; a huge body is not read to the end.
    $long = 'word ' * 10000
    $e = Explain 'OpenAI' 400 ('{"error":{"message":"' + $long + '","type":"invalid_request_error"}}')
    Check ([string]$e.Kind -eq 'Unknown' -and ([string]$e.Text).Length -lt 600 -and ([string]$e.ProviderMessage).EndsWith((U '\u2026'))) "a 50,000-character message is cut to $(([string]$e.ProviderMessage).Length) characters, ending in an ellipsis (text: $(([string]$e.Text).Length))"
    $huge = '{"error":{"message":"The server is busy.","type":"server_error","padding":"' + ('x' * 5000000) + '"}}'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $e = Explain 'OpenAI' 500 $huge
    $sw.Stop()
    Check ([string]$e.Kind -eq 'Overloaded' -and $sw.ElapsedMilliseconds -lt 1000) "a 5 MB body is explained in $($sw.ElapsedMilliseconds) ms (only its first 16 KB is read)"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt 2000; $i++) { $null = $mExplain.Invoke($null, [object[]]@('Claude', 400, $credit, 'claude-sonnet-5-5', $null, $null, $null)) }
    $sw.Stop()
    Check ($sw.ElapsedMilliseconds -lt 5000) "2,000 refusals explained in $($sw.ElapsedMilliseconds) ms"

    # Keys. One with a known prefix in a message nobody expected; one with no
    # prefix at all, known only because the request used it; one in a URL.
    $antKey = 'sk-ant-api03-EXAMPLEnotARealKEY-0000000000000000000000000000AA'
    $script:secrets.Add($antKey)
    $e = Explain 'Claude' 400 ('{"type":"error","error":{"type":"invalid_request_error","message":"header x-api-key ' + $antKey + ' is malformed"}}')
    Check (([string]$e.Text).Contains('sk-ant-') -and -not ([string]$e.Text).Contains('EXAMPLEnotARealKEY') -and ([string]$e.Text).Contains('rest of key hidden')) "a key in the provider's sentence is cut after its prefix: $($e.ProviderMessage)"
    $plainKey = 'ZXCVexample0key1234567890qwerty'
    $script:secrets.Add($plainKey)
    $e = Explain 'Custom OpenAI' 400 ('{"error":{"message":"token ' + $plainKey + ' rejected by tenant"}}') $null $null $null $plainKey
    Check (([string]$e.Text).Contains('token [API key] rejected') -and -not ([string]$e.LogLine).Contains($plainKey)) "the key the request used is replaced wherever it is echoed: $($e.ProviderMessage)"
    $urlKey = 'AIzaEXAMPLEnotARealKEY0000000000000000'
    $script:secrets.Add($urlKey)
    $e = Explain 'Gemini' 400 ('{"error":{"code":400,"message":"Bad request to https://generativelanguage.googleapis.com/v1beta/models?key=' + $urlKey + '&pageSize=5","status":"INVALID_ARGUMENT"}}')
    Check (-not ([string]$e.Text).Contains('EXAMPLEnotARealKEY')) "a key in a URL is hidden: $($e.ProviderMessage)"
    $e = Explain 'OpenAI' 400 '{"error":{"message":"Authorization: Bearer abcdefghijklmnop1234567890 was refused"}}'
    Check (-not ([string]$e.Text).Contains('abcdefghijklmnop1234567890')) "a bearer token is hidden: $($e.ProviderMessage)"
    $script:secrets.Add('abcdefghijklmnop1234567890')

    # Text that is not English, and text with line breaks and control characters.
    $chinese = U '\u8bf7\u6c42\u53c2\u6570\u65e0\u6548\uff1a\u6a21\u578b\u4e0d\u652f\u6301\u8be5\u53c2\u6570'
    $e = Explain 'DeepSeek' 400 ('{"error":{"message":"' + $chinese + '","type":"invalid_request_error"}}')
    Check (([string]$e.Text).Contains((U 'DeepSeek did not accept the request. It said: \u201C') + $chinese + (U '\u201D'))) "Chinese text is passed on whole, after an English lead"
    $e = Explain 'Mistral' 400 '{"message":"Le mod\u00e8le demand\u00e9 n\u2019accepte pas ce param\u00e8tre.\nVeuillez r\u00e9essayer."}'
    Check (([string]$e.ProviderMessage) -eq (U 'Le mod\u00e8le demand\u00e9 n\u2019accepte pas ce param\u00e8tre. Veuillez r\u00e9essayer.')) "French with \u escapes and a line break comes out as one line: $($e.ProviderMessage)"
    $e = Explain 'OpenAI' 400 ('{"error":{"message":"line one\r\n\tline two' + [char]7 + [char]0x1b + '[31m red"}}')
    Check (([string]$e.Text) -notmatch '[\x00-\x09\x0B-\x1F]') "control characters are removed: $($e.ProviderMessage)"

    # A model name or provider label must not smuggle anything in either.
    $e = Explain ('Claude{"x":1}' + "`n" + '<b>') 400 '{"error":{"message":"no"}}' ('{"evil":"model"}' + "`n")
    Check (-not ([string]$e.Text).Contains('{') -and -not ([string]$e.Text).Contains('<')) "braces and angle brackets in a provider label or model name are dropped"

    # The wait, whatever the header holds.
    function WaitOf($header) { return (Explain 'Claude' 429 '{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}' $null $null $header).RetryAfterSeconds }
    Check ((WaitOf '20') -eq 20 -and (WaitOf '1.5') -eq 2 -and (WaitOf '0') -eq 1) "retry-after 20 -> 20, 1.5 -> 2, 0 -> 1"
    Check ($null -eq (WaitOf '-5') -and $null -eq (WaitOf 'soon') -and $null -eq (WaitOf '99999999999') -and $null -eq (WaitOf '')) "a negative, a word, an absurd number and nothing: no wait is promised"
    $inAMinute = [DateTimeOffset]::UtcNow.AddSeconds(60).ToString('r')
    $w = WaitOf $inAMinute
    Check ($w -ge 55 -and $w -le 61) "an HTTP date a minute ahead -> $w seconds"
    Check ($null -eq (WaitOf ([DateTimeOffset]::UtcNow.AddHours(-1).ToString('r')))) "a date in the past: no wait is promised"
    $e = Explain 'Claude' 429 '{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}' $null $null '5400'
    Check (([string]$e.Message).Contains('Try again in about 2 hours.')) "5,400 seconds is said as about 2 hours"
    $e = Explain 'Claude' 401 '{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}' $null $null '30'
    Check ($null -eq $e.RetryAfterSeconds) "a wait is only promised for a rate limit or an overload"

    # ── 8 No reply at all ───────────────────────────────────────────────────
    Write-Host "8 No reply at all"
    function NoReply([string]$provider, $ex, $endpoint = $null) {
        $e = $mNoReply.Invoke($null, [object[]]@($provider, [Exception]$ex, [string]$endpoint, $null))
        $script:said.Add(@{ e = $e; body = ''; provider = $provider; status = 0 })
        return $e
    }
    function WebFailure([string]$status, [string]$message) {
        $web = New-Object System.Net.WebException($message, $null, [System.Net.WebExceptionStatus]$status, $null)
        return New-Object System.Net.Http.HttpRequestException('An error occurred while sending the request.', $web)
    }
    $e = NoReply 'Claude' (WebFailure 'NameResolutionFailure' "The remote name could not be resolved: 'api.anthropic.com'")
    Check ([string]$e.Kind -eq 'NoConnection' -and ([string]$e.Text).Contains('Could not reach Anthropic. Check your internet connection') -and ([string]$e.Details) -eq 'Claude, no reply, NameResolutionFailure') "no network: $($e.Details)"
    $e = NoReply 'Ollama' (WebFailure 'ConnectFailure' 'Unable to connect to the remote server') 'http://localhost:11434'
    Check ([string]$e.Kind -eq 'LocalServerNotRunning' -and ([string]$e.Message).StartsWith('Ollama is not answering at http://localhost:11434. Start Ollama')) "Ollama not running: $($e.Message)"
    $e = NoReply 'Custom OpenAI' (WebFailure 'ConnectFailure' 'Unable to connect to the remote server') 'http://127.0.0.1:1234/v1?key=ZZZZsecretZZZZ'
    Check ([string]$e.Kind -eq 'LocalServerNotRunning' -and ([string]$e.Message).StartsWith('The AI server at http://127.0.0.1:1234 is not answering') -and -not ([string]$e.Text).Contains('ZZZZ')) "a local custom server not running; only scheme, host and port of its address are shown"
    $e = NoReply 'Custom OpenAI' (WebFailure 'ConnectFailure' 'Unable to connect to the remote server') 'https://llm.example.com/v1'
    Check ([string]$e.Kind -eq 'NoConnection' -and ([string]$e.Message).Contains('Could not reach your custom AI provider at https://llm.example.com.')) "a remote custom server that cannot be reached"
    $e = NoReply 'OpenAI' (WebFailure 'SecureChannelFailure' 'The request was aborted: Could not create SSL/TLS secure channel.')
    Check ([string]$e.Kind -eq 'NoConnection' -and ([string]$e.Message).Contains('A secure connection to OpenAI could not be set up') -and ([string]$e.Message).Contains('IT support')) "a broken secure connection points at the proxy or antivirus"
    $e = NoReply 'Ollama' (New-Object System.Threading.Tasks.TaskCanceledException) 'http://localhost:11434'
    Check ([string]$e.Kind -eq 'LocalServerNotRunning') "Ollama that never answers the connection test"
    $threw = $false
    try { $e = NoReply $null $null $null; $e2 = NoReply '' (New-Object Exception 'x') 'not a url' } catch { $threw = $true; Write-Host "  $_" }
    Check (-not $threw -and [string]$e.Message -ne '' -and [string]$e2.Message -ne '') "no provider, no exception, an address that is not one: does not throw"

    # ── 9 A reply that is not a refusal is not taken for one ───────────────
    Write-Host "9 A reply that is not a refusal is not taken for one"
    function IsError($body) { return [bool]$mIsError.Invoke($null, [object[]]@([string]$body)) }
    Check (-not (IsError '{"id":"chatcmpl-1","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[]},"finish_reason":"stop"}]}')) "an OpenAI reply with no text is not an error reply"
    Check (-not (IsError '{"candidates":[{"content":{"parts":[],"role":"model"},"finishReason":"MAX_TOKENS"}]}')) "a Gemini reply cut at MAX_TOKENS is not an error reply"
    Check (-not (IsError '{"choices":[{"message":{"content":"The word \"error\" and {\"error\":1} in a translation"}}]}')) "the word error inside the text is not an error reply"
    Check (-not (IsError $null) -and -not (IsError '') -and -not (IsError 'plain text')) "nothing, an empty body and plain text are not error replies"
    Check ((IsError '{"error":{"message":"x"}}') -and (IsError '{"error":"x"}') -and (IsError '{"promptFeedback":{"blockReason":"OTHER"}}') -and (IsError '{"choices":[{"finish_reason":"error","error":{"message":"x"}}]}')) "an error object, an error string, a block and an error in a choice are"

    # ── 10 LlmClient throws it, with the headers, and logs one line ────────
    Write-Host "10 LlmClient"
    $clientType = $asm.GetType('Supervertaler.Core.LlmClient', $true)
    $apiEx = $asm.GetType('Supervertaler.Core.LlmApiException', $true)
    Check ([System.Net.Http.HttpRequestException].IsAssignableFrom($apiEx)) "LlmApiException is still an HttpRequestException, so nothing that catches one changes"
    $enrich = $clientType.GetMethod('EnrichErrorMessage', [Reflection.BindingFlags]"Instance,NonPublic")
    $clientKey = 'test-key-QWERTYnotARealKEY-1234567890'
    $script:secrets.Add($clientKey)
    $client = [Activator]::CreateInstance($clientType, @('claude', 'claude-sonnet-5-5', $clientKey, $null, 16384, 0))
    $text = [string]$enrich.Invoke($client, @('Claude', 400, $credit, 'claude-sonnet-5-5'))
    $expected = "Anthropic refused the request because your account has no credit left. Add credit on the Billing page of the Claude Console (platform.claude.com/spending/billing), then try again.`n`nDetails: Claude, HTTP 400, invalid_request_error, request req_011CSHoEeqs5C35K2UUqR7Fy"
    Check ($text -eq $expected) "the reported case, word for word: $($text.Replace("`n", ' | '))"
    $text = [string]$enrich.Invoke($client, @('Claude', 400, ('{"type":"error","error":{"type":"invalid_request_error","message":"bad header ' + $clientKey + '"}}'), 'claude-sonnet-5-5'))
    Check ($text.Contains('[API key]') -and -not $text.Contains($clientKey)) "the client's own key is never repeated"
    $client.Dispose()
    # A withdrawn model: its notice first, then what the provider said, as a sentence.
    $client = [Activator]::CreateInstance($clientType, @('openrouter', 'qwen/qwen3.8-27b:free', 'test-key', $null, 16384, 0))
    $text = [string]$enrich.Invoke($client, @('OpenRouter', 400, '{"error":{"message":"qwen/qwen3.8-27b:free is not a valid model ID","code":400}}', 'qwen/qwen3.8-27b:free'))
    Check ($text.StartsWith('OpenRouter has withdrawn the free Qwen') -and $text.Contains('choose another model') -and $text.Contains((U 'OpenRouter said: \u201Cqwen/qwen3.8-27b:free is not a valid model ID\u201D')) -and $text.Contains('Details: OpenRouter, HTTP 400') -and -not $text.Contains('{"')) "a withdrawn model: notice, the provider's sentence, details"
    $client.Dispose()

    # Against a listener on 127.0.0.1 playing a custom OpenAI-compatible server.
    $pem.GetProperty('Log').SetValue($null, [ProviderErrorLog]::Sink(), $null)
    $server = New-Object CannedProvider
    try {
        $base = "http://127.0.0.1:$($server.Port)/v1"
        function TestConnection([string]$provider, [string]$model, [string]$baseUrl) {
            $c = [Activator]::CreateInstance($clientType, @($provider, $model, $clientKey, $baseUrl, 16384, 0))
            try { return [string]$clientType.GetMethod('TestConnectionAsync').Invoke($c, @([System.Threading.CancellationToken]::None)).GetAwaiter().GetResult() }
            finally { $c.Dispose() }
        }
        $server.Status = 429; $server.RequestId = 'req_canned_0001'; $server.RetryAfter = '17'
        $server.Body = '{"error":{"message":"Rate limit reached","type":"requests","code":"rate_limit_exceeded"}}'
        [ProviderErrorLog]::Lines.Clear()
        $text = TestConnection 'custom_openai' 'acme-large' $base
        Check ($text.Contains('Try again in 17 seconds.') -and $text.Contains('request req_canned_0001') -and $text.Contains('Details: Custom OpenAI, HTTP 429')) "a 429 from a server: the wait and the request id come from the response headers: $($text.Replace("`n", ' | '))"
        Check ($server.Requests -eq 1) "and it was asked once: the wording changes nothing about retrying ($($server.Requests) request)"
        $line = [string]([ProviderErrorLog]::Lines | Select-Object -First 1)
        Check ([ProviderErrorLog]::Lines.Count -eq 1 -and $line.StartsWith('Custom OpenAI API error 429: kind=RateLimited') -and $line.Contains('request=req_canned_0001') -and $line.Contains('model=acme-large') -and $line.Contains('retryAfterS=17') -and $line.Contains('type=requests / rate_limit_exceeded')) "one line for the diagnostic log, with status, type, request id and model: $line"
        Check (-not $line.Contains($clientKey) -and -not $line.Contains('{"') -and -not $line.Contains('Hello')) "and no key, no JSON and nothing from the request in it"
        $script:said.Add(@{ e = (New-Object psobject -Property @{ Text = $text; LogLine = $line; Message = $text.Split([char]10)[0] }); body = $server.Body; provider = 'Custom OpenAI'; status = 429 })

        $server.Status = 200; $server.RequestId = $null; $server.RetryAfter = $null
        $server.Body = '{"error":{"message":"Tenant suspended","type":"tenant_error"}}'
        $text = TestConnection 'custom_openai' 'acme-large' $base
        Check ($text.Contains('answered with an error instead of a reply') -and $text.Contains('Tenant suspended') -and -not $text.Contains('Could not parse')) "an error object in a 200 is explained, not 'Could not parse OpenAI response'"
        $server.Body = '{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":"Hallo"},"finish_reason":"stop"}]}'
        Check ((TestConnection 'custom_openai' 'acme-large' $base) -eq '') "a real reply still connects"

        # A log that throws must not replace the error being reported.
        $pem.GetProperty('Log').SetValue($null, [ProviderErrorLog]::Throwing(), $null)
        $server.Status = 500; $server.Body = '{"error":{"message":"boom"}}'
        $text = TestConnection 'custom_openai' 'acme-large' $base
        Check ($text.Contains('overloaded or temporarily unavailable')) "a diagnostic log that throws does not replace the explanation"
        $pem.GetProperty('Log').SetValue($null, [ProviderErrorLog]::Sink(), $null)

        # Ollama's connection test reads the model list at /api/tags.
        $server.Status = 200; $server.Body = '{"models":[{"name":"llama3.2:latest"}]}'
        $text = TestConnection 'ollama' 'gemma9:27b' "http://127.0.0.1:$($server.Port)"
        Check ($text.StartsWith((U 'Ollama has not downloaded the model \u201Cgemma9:27b\u201D yet')) -and $text.Contains('ollama pull gemma9:27b')) "Ollama running without the model: $text"
        Check ((TestConnection 'ollama' 'llama3.2:latest' "http://127.0.0.1:$($server.Port)") -eq '') "Ollama running with the model connects"
    }
    finally { $server.Dispose() }
    # Nothing listens there any more: a refused connection.
    [ProviderErrorLog]::Lines.Clear()
    $text = TestConnection 'custom_openai' 'acme-large' $base
    Check ($text.StartsWith("The AI server at http://127.0.0.1:$($server.Port) is not answering. Start it") -and $text.Contains('Details: Custom OpenAI, no reply')) "a custom server that is not running: $($text.Replace("`n", ' | '))"
    Check ([ProviderErrorLog]::Lines.Count -eq 1 -and ([string][ProviderErrorLog]::Lines[0]).Contains('kind=LocalServerNotRunning')) "and it is in the log too"
    $text = TestConnection 'ollama' 'llama3.2:latest' "http://127.0.0.1:$($server.Port)"
    Check ($text.StartsWith("Ollama is not answering at http://127.0.0.1:$($server.Port). Start Ollama")) "Ollama that is not running: $($text.Replace("`n", ' | '))"
    $pem.GetProperty('Log').SetValue($null, $null, $null)

    # ── 11 What holds for everything said above ────────────────────────────
    Write-Host "11 What holds for every one of the $($script:said.Count) explanations above"
    $json = 0; $echo = 0; $leak = 0; $tooLong = 0; $empty = 0; $noStop = 0; $multi = 0
    foreach ($s in $script:said) {
        $text = [string]$s.e.Text; $line = [string]$s.e.LogLine; $msg = [string]$s.e.Message
        foreach ($out in @($text, $line)) {
            if ($out.Contains('{"') -or $out.Contains('"}') -or $out.Contains('":')) { $json++; Write-Host "    JSON in: $out" }
            if ($s.body.Length -ge 40 -and $s.body.TrimStart() -match '^[{\[<]' -and $out.Contains($s.body)) { $echo++; Write-Host "    body echoed in: $out" }
            foreach ($secret in $script:secrets) { if ($out.Contains($secret)) { $leak++; Write-Host "    key in: $out" } }
        }
        if ($text.Length -gt 900 -or $line.Length -gt 700) { $tooLong++; Write-Host "    too long ($($text.Length)/$($line.Length)): $text" }
        if ($msg.Trim().Length -lt 20) { $empty++; Write-Host "    nothing said for $($s.provider) $($s.status)" }
        if ($msg -notmatch ('[.' + (U '\u201D\u2026') + ']$')) { $noStop++; Write-Host "    does not end as a sentence: $msg" }
        if ($line -match "[\r\n]") { $multi++ }
    }
    Check ($json -eq 0) "none holds JSON: no {`" , no `"} and no `": anywhere"
    Check ($echo -eq 0) "none repeats a JSON or HTML response body"
    Check ($leak -eq 0) "none holds any of the $($script:secrets.Count) made-up keys in full"
    Check ($tooLong -eq 0) "none is longer than 900 characters (log line 700)"
    Check ($empty -eq 0) "every one says something"
    Check ($noStop -eq 0) "every message ends as a sentence"
    Check ($multi -eq 0) "every log line is one line"
}
finally {
    try { $pem.GetProperty('Log').SetValue($null, $null, $null) } catch { }
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Write-Host ""
Write-Host "$($script:pass) passed, $($script:fail) failed"
if ($script:fail -gt 0) { exit 1 }
