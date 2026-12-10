# AutoPrompt in Clipboard Mode: what a pasted chat reply is worth, checked
# against the built plugin DLL, outside Studio, with the real
# AutoPromptClipboard, PromptGenerator and PromptValidator.
#
# What it must do: refuse an empty clipboard, a reply that is not an AutoPrompt
# prompt, a reply cut off before its closing delimiter and a reply cut inside its
# last sections - each with a message, and never with a prompt to save; accept a
# whole reply even when the chat wrapped it in a code fence or a sentence of its
# own; word the "request copied" line and the large-document question for
# Clipboard Mode (no cost figure). Also: a reply of a megabyte is checked quickly.
#
# What it cannot reach: the clipboard itself, the buttons, the name dialog and
# the save. Those need Trados Studio. No AI request is made.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\autoprompt_clipboard_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\autoprompt_clipboard_test.ps1
#
# Uses a data folder of its own under %TEMP% (SupervertalerPaths.Set), deleted
# at the end. Reads and writes no settings file.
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

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class AutoPromptClipTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[AutoPromptClipTestResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}

function CoreType([string]$name) {
    foreach ($a in [AppDomain]::CurrentDomain.GetAssemblies()) { $t = $a.GetType($name, $false); if ($t) { return $t } }
    $t = $asm.GetType($name, $false)
    if ($t) { return $t }
    $coreDll = Join-Path (Split-Path -Parent $Dll) 'Supervertaler.Core.dll'
    if (Test-Path $coreDll) { return [System.Reflection.Assembly]::LoadFrom($coreDll).GetType($name, $false) }
    return $null
}

$temp = Join-Path $env:TEMP ("sv-autoprompt-clip-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
$paths = CoreType 'Supervertaler.Core.SupervertalerPaths'
if (-not $paths) { throw "SupervertalerPaths not found: the test will not run against the real data folder" }
$paths.GetMethod('Set').Invoke($null, @([string]$temp)) | Out-Null

try {
    $clip = $asm.GetType('Supervertaler.Trados.Core.AutoPromptClipboard', $true)
    $mCheck = $clip.GetMethod('Check'); $mCopied = $clip.GetMethod('CopiedLine')
    $size = $asm.GetType('Supervertaler.Trados.Core.AutoPromptSizeCheck', $true)
    $mForClip = $size.GetMethod('ForClipboard')
    $threshold = [int]$size.GetField('ThresholdTokens').GetValue($null)
    $gen = CoreType 'Supervertaler.Core.PromptGenerator'
    if (-not $gen) { throw "PromptGenerator not found" }

    function Run($text, $domain) { return $mCheck.Invoke($null, [object[]]@($text, $domain)) }
    function V($r) { return [string]$r.Verdict }

    # A finished prompt with every section the domain's template asks for, in
    # the shape the model writes: numbered Markdown headings, each with a body.
    function MakePrompt([string]$domain, [int]$dropLast = 0) {
        $sections = @($gen.GetMethod('SectionsFor').Invoke($null, @($domain)))
        $sb = New-Object System.Text.StringBuilder
        for ($i = 0; $i -lt $sections.Count - $dropLast; $i++) {
            [void]$sb.AppendLine("## $($i + 1). $($sections[$i])")
            [void]$sb.AppendLine("")
            [void]$sb.AppendLine("Instructions for this section, written for Acme's PROJ-001.")
            [void]$sb.AppendLine("")
        }
        return $sb.ToString()
    }
    $S = '===PROMPT_START==='; $E = '===PROMPT_END==='
    $whole = MakePrompt 'patent'
    $reply = "$S`n$whole$E`n"

    Write-Host "1 Empty clipboard"
    foreach ($t in @($null, '', "   `r`n  ")) {
        $r = Run $t 'patent'
        Check ((V $r) -eq 'Empty') "empty or blank text is Empty"
        Check ($null -eq $r.Prompt -and $null -eq $r.Headline -and $r.LogLine -match 'empty') "no prompt, no dialog, a log line"
    }

    Write-Host "2 A reply that is not an AutoPrompt prompt"
    $translations = "1. The device comprises a housing.`n2. The housing is made of steel.`n"
    $r = Run $translations 'patent'
    Check ((V $r) -eq 'NotAPrompt') "numbered translations are NotAPrompt"
    Check ($null -eq $r.Prompt) "no prompt to save"
    Check ($r.Headline -and $r.Detail -match 'Nothing has been saved') "dialog says nothing was saved"
    $r = Run $whole 'patent'
    Check ((V $r) -eq 'NotAPrompt') "a prompt without the delimiters is NotAPrompt (the request asks for them)"
    $r = Run "I'm sorry, I can't help with that." 'patent'
    Check ((V $r) -eq 'NotAPrompt') "the chat's own words are NotAPrompt"

    Write-Host "3 A reply cut off before its closing delimiter"
    $half = $reply.Substring(0, [int]($reply.Length / 2))
    $r = Run $half 'patent'
    Check ((V $r) -eq 'Truncated') "half a reply is Truncated"
    Check ($null -eq $r.Prompt) "no prompt to save"
    Check ($r.Detail -match 'Copy button' -and $r.Detail -match 'do not ask the chat to\s+continue') "says to use the Copy button and not to ask for a continuation"
    $r = Run "$S`n$whole" 'patent'
    Check ((V $r) -eq 'Truncated') "the whole body without the end delimiter is Truncated"
    $r = Run "$S`n$E" 'patent'
    Check ((V $r) -eq 'Truncated') "delimiters with nothing between them are refused as Truncated"

    Write-Host "4 A reply cut inside its last sections (delimiters complete)"
    $r = Run "$S`n$(MakePrompt 'patent' 2)$E" 'patent'
    Check ((V $r) -eq 'FailedChecks') "two sections missing off the end is FailedChecks"
    Check ($null -eq $r.Prompt) "no prompt to save"
    Check ($r.Detail -match 'never arrived') "names the sections that never arrived"

    Write-Host "5 A whole reply"
    $r = Run $reply 'patent'
    Check ((V $r) -eq 'Ok') "a whole reply is Ok"
    Check ($r.Prompt -and $r.Prompt.StartsWith('## 1.') -and $r.Prompt -notmatch 'PROMPT_') "the prompt is the body, without the delimiters"
    Check ($null -eq $r.LogLine -and $null -eq $r.Headline) "no refusal text"
    $r = Run ("Here is your prompt:`r`n`r`n``````text`r`n" + $reply.Replace("`r`n", "`n").Replace("`n", "`r`n") + "``````") 'patent'
    Check ((V $r) -eq 'Ok') "Ok with CRLF, a code fence and a sentence of the chat's own"
    Check ($r.Prompt -notmatch '```' -and $r.Prompt -notmatch 'Here is') "the fence and the sentence stay out"
    $r = Run "$S`n$(MakePrompt 'general')$E" $null
    Check ((V $r) -eq 'Ok') "no domain recorded: checked against the general template"

    Write-Host "6 The request-copied line and the large-document question"
    $line = [string]$mCopied.Invoke($null, @([string]('x' * 155430)))
    Check ($line -match '155,430 characters' -and $line -match 'about 39,000 tokens') "gives characters and rounded tokens ($line)"
    Check ($line -match 'Paste prompt from Clipboard') "names the paste button"
    Check ($null -eq $mForClip.Invoke($null, [object[]]@(276, 24000, [string]('x' * (($threshold - 1) * 4))))) "below the threshold nothing is asked"
    $q = [string]$mForClip.Invoke($null, [object[]]@(900, 80000, [string]('x' * ($threshold * 4))))
    Check ($q -match 'Copy the request anyway\?' -and $q -match '900 segments') "at the threshold it asks, with the size"
    Check ($q -notmatch '\$' -and $q -notmatch 'cost') "and gives no cost: no API is used"
    Check ($q -notmatch [char]0x2014) "no em dash"

    Write-Host "7 Scale: a reply of about a megabyte"
    $big = New-Object System.Text.StringBuilder
    [void]$big.AppendLine($S)
    [void]$big.Append($whole)
    $row = "| source term | target term | note |"
    [void]$big.AppendLine("| Source | Target | Note |"); [void]$big.AppendLine("|---|---|---|")
    for ($i = 0; $i -lt 25000; $i++) { [void]$big.AppendLine($row) }
    [void]$big.AppendLine($E)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $r = Run $big.ToString() 'patent'
    $sw.Stop()
    Check ((V $r) -eq 'Ok') "a $([int]($big.Length / 1024)) KB reply is Ok"
    Check ($sw.ElapsedMilliseconds -lt 3000) "and checked in $($sw.ElapsedMilliseconds) ms (under 3 s)"
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "$script:pass passed, $script:fail failed"
if ($script:fail -gt 0) { exit 1 }
