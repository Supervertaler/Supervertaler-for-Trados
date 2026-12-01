# FigureLens step 1 and "Start afresh" (28 Nov 2026): images are never mixed
# silently into a folder of other images, the folder offered by default is
# "Images" next to the project, and the example project's "Start afresh" does
# not hand the old project's images folder to the new one.
#
# Why: Michael tried FigureLens on the example project, chose a test folder
# holding one unrelated drawing, then started the example afresh. The new
# project inherited that folder from the old project's settings file, and step 1
# extracted the two figures into it without a word: three images, and step 2
# would have described all three.
#
# Runs the BUILT plugin's code outside Studio, on the example project's own Word
# document. No Studio, no AI. Writes only under -Root (%TEMP%), and sets the
# plugin's data folder and %TMP% there first.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\figurelens_step1_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\figurelens_step1_test.ps1
param([string]$Dll, [string]$Root = (Join-Path $env:TEMP "sv-figurelens-step1-test"))
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Release', 'Studio19\Debug') } else { @('Studio18\Release', 'Studio18\Debug', 'Studio17\Release', 'Studio17\Debug') }
    foreach ($c in $want) {
        $p = Join-Path $repo "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$Root = [IO.Path]::GetFullPath($Root)
if ($Root -like 'D:\Supervertaler*' -or $Root.Length -lt 10) { throw "Refusing to use $Root as the test root." }
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }
Write-Host "Plugin: $Dll ($([IntPtr]::Size * 8)-bit process)"

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $Root 'data'), (Join-Path $Root 'tmp') | Out-Null
$tmp = Join-Path $Root 'tmp'
$env:TMP = $tmp; $env:TEMP = $tmp

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class Step1TestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[Step1TestResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [Reflection.Assembly]::LoadFrom($Dll)
$asm.GetType("Supervertaler.Core.SupervertalerPaths", $true).GetMethod("Set").Invoke($null, @([string](Join-Path $Root 'data')))

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "PASS  $what"; $script:pass++ } else { Write-Host "FAIL  $what"; $script:fail++ }
}
$S = [Reflection.BindingFlags]'Public,NonPublic,Static'
$FE = $asm.GetType('Supervertaler.Trados.Core.FigureExtraction', $true)
$Answer = $asm.GetType('Supervertaler.Trados.Core.OtherImagesAnswer', $true)
$EP = $asm.GetType('Supervertaler.Trados.Core.ExampleProject', $true)
$PS = $asm.GetType('Supervertaler.Trados.Settings.ProjectSettings', $true)

$projectsDir = [string]$PS.GetProperty('ProjectsDir', $S).GetValue($null)
if (-not $projectsDir.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { throw "Project settings would be written to $projectsDir, outside the test root." }

# The example project's Word document: two figures.
$data = $EP::Load()
$err = $null
$dir = $EP::Direction($data, 'de-DE', $false, 'en-US', [ref]$err)
$docx = Join-Path $Root 'job\AquaLine AL-50 guide.docx'
New-Item -ItemType Directory -Force -Path (Split-Path $docx) | Out-Null
$EP::WriteDocx($docx, $data, $dir)
$docx2 = Join-Path $Root 'job\Second document.docx'
Copy-Item -LiteralPath $docx -Destination $docx2

# The question, answered by the test: records each call.
$asked = New-Object System.Collections.ArrayList
function Asker([string]$reply) {
    $value = [Enum]::Parse($Answer, $reply)
    $rec = $asked
    $t = [Func``3].MakeGenericType([string], [int], $Answer)
    return [System.Management.Automation.LanguagePrimitives]::ConvertTo(
        { param($f, $n) [void]$rec.Add(@($f, $n)); $value }.GetNewClosure(), $t)
}
function Run($docs, [string]$folder, [string]$reply) {
    $asked.Clear()
    $list = New-Object 'System.Collections.Generic.List[string]'
    foreach ($d in $docs) { $list.Add($d) }
    $ask = Asker $reply
    $a = New-Object 'object[]' 3
    $a[0] = $list.psobject.BaseObject; $a[1] = $folder; $a[2] = $ask.psobject.BaseObject
    return $FE.GetMethod('Run', $S).Invoke($null, $a)
}
function Images([string]$folder) { @(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -match '^\.(png|jpe?g|gif|bmp|tiff?|webp|emf|wmf)$' } | ForEach-Object { $_.Name } | Sort-Object) }
function TempLeft { @(Get-ChildItem -LiteralPath $tmp -Directory -Filter 'sv-figurelens-*' -ErrorAction SilentlyContinue).Count }

# A stand-in for someone else's drawing.
$foreign = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==')

# == 3  the folder offered by default ===========================================
Write-Host "-- the default folder"
$proj = Join-Path $Root 'job\Supervertaler example (English to German).sdlproj'
Check ($FE::DefaultFolder($proj) -eq (Join-Path $Root 'job\Images')) "Images next to the project: $($FE::DefaultFolder($proj))"
Check ($null -eq $FE::DefaultFolder('')) 'no project: no default'

# == 2  never mixed silently ====================================================
Write-Host "-- extracting into a folder that does not exist yet"
$f1 = Join-Path $Root 'job\Images'
$r = Run @($docx) $f1 'Cancel'
Check ($null -eq $r.Error -and -not $r.NotRun -and $r.Total -eq 2) "two images extracted (error: $($r.Error))"
Check ((Images $f1) -join '|' -eq 'Figure 01.png|Figure 02.png') "the folder was made and holds them: $((Images $f1) -join ', ')"
Check ($asked.Count -eq 0) 'nothing asked: there was nothing else there'
Check ((TempLeft) -eq 0) 'the temporary folder is gone'

Write-Host "-- extracting again into the same folder"
$r = Run @($docx) $f1 'Cancel'
Check ($asked.Count -eq 0 -and $r.Total -eq 2 -and (Images $f1).Count -eq 2) 'an earlier extraction is replaced, not asked about'

Write-Host "-- a folder that holds someone else's drawing"
$f2 = Join-Path $Root 'Downloads\Drawings test folder'
New-Item -ItemType Directory -Force -Path $f2 | Out-Null
[IO.File]::WriteAllBytes((Join-Path $f2 'Unrelated drawing.png'), $foreign)
Set-Content -LiteralPath (Join-Path $f2 'notes.pdf') -Value 'not an image'
$r = Run @($docx) $f2 'Cancel'
Check ($asked.Count -eq 1 -and $asked[0][0] -eq $f2 -and $asked[0][1] -eq 1) "asked first, naming the folder and 1 other image (asked: $($asked.Count))"
Check ($r.NotRun -and $null -eq $r.Error -and $r.Total -eq 0) 'Cancel: nothing extracted'
Check ((Images $f2) -join '|' -eq 'Unrelated drawing.png') 'Cancel: the folder is as it was'
Check ((TempLeft) -eq 0) 'Cancel: the temporary folder is gone'
$r = Run @($docx) $f2 'ChooseAnother'
Check ($r.NotRun -and "$($r.Answer)" -eq 'ChooseAnother' -and (Images $f2).Count -eq 1) 'Choose another folder: nothing written, and the caller is told to ask for one'
$r = Run @($docx) $f2 'ExtractAnyway'
Check (-not $r.NotRun -and $r.Total -eq 2 -and (Images $f2).Count -eq 3) "Extract there anyway: the user's own choice, 3 images now"
Check ((TempLeft) -eq 0) 'the temporary folder is gone'

Write-Host "-- two documents with images: one subfolder each"
$f3 = Join-Path $Root 'job\Images two'
$r = Run @($docx, $docx2) $f3 'Cancel'
Check ($asked.Count -eq 0 -and $r.Total -eq 4 -and (Images (Join-Path $f3 'AquaLine AL-50 guide')).Count -eq 2 -and (Images (Join-Path $f3 'Second document')).Count -eq 2) 'four images in two subfolders, nothing asked'
[IO.File]::WriteAllBytes((Join-Path $f3 'loose.png'), $foreign)
[IO.File]::WriteAllBytes((Join-Path $f3 'Second document\extra.png'), $foreign)
$r = Run @($docx, $docx2) $f3 'Cancel'
Check ($asked.Count -eq 1 -and $asked[0][1] -eq 2) "an image beside the subfolders and one inside them count: 2 (got $(if ($asked.Count) { $asked[0][1] } else { 'no question' }))"

Write-Host "-- failures"
$blocker = Join-Path $Root 'job\not a folder'
Set-Content -LiteralPath $blocker -Value 'a file where the folder should be'
$r = Run @($docx) $blocker 'Cancel'
Check ($null -ne $r.Error -and $r.Error -like "*$blocker*") "a folder that cannot be made: said, naming it ($($r.Error))"
Check ((TempLeft) -eq 0) '... and the temporary folder is gone'
$r = Run @() $f1 'Cancel'
Check ($null -ne $r.Error) "no documents with images: said ($($r.Error))"
$r = Run @($docx) '' 'Cancel'
Check ($null -ne $r.Error) 'no folder: said'
$r = Run @((Join-Path $Root 'job\gone.docx')) (Join-Path $Root 'job\Images gone') 'Cancel'
Check ($null -ne $r.Error -and -not (Test-Path -LiteralPath (Join-Path $Root 'job\Images gone')) -and (TempLeft) -eq 0) 'a document that has gone: said, no folder made, nothing left behind'

# == 1  Start afresh forgets the old project's settings ==========================
Write-Host "-- Start afresh: the old project's settings"
$save = $PS.GetMethod('SaveFile', $S)
function NewSettings([string]$path, [string]$name, [string]$images) {
    $ps = [Activator]::CreateInstance($PS)
    $ps.ProjectPath = $path; $ps.ProjectName = $name; $ps.ReferenceImagesFolder = $images; $ps.ActivePromptPath = 'Translate/Mine.svprompt'
    $save.Invoke($null, @($path, $ps, 'test'))
}
$other = Join-Path $Root 'job2\Real job.sdlproj'
NewSettings $proj 'Supervertaler example (English to German)' $f2
NewSettings $other 'Real job' 'C:\Real job\Images'
$key = $PS::GetProjectKey($proj)
Set-Content -LiteralPath (Join-Path $projectsDir "$key.json") -Value '{"projectPath":"old hash-only file"}'
Check ($PS::HasProjectSettings($proj)) 'the example has a settings file, with an images folder'
$n = $PS.GetMethod('Forget', $S).Invoke($null, @([string]$proj))
Check ($n -eq 2 -and -not $PS::HasProjectSettings($proj)) "Forget deletes both of its files: $n"
Check ($PS::Load($other).ReferenceImagesFolder -eq 'C:\Real job\Images') 'another project''s settings are untouched'
Check ($PS.GetMethod('Forget', $S).Invoke($null, @([string]$proj)) -eq 0) 'a second time: nothing to delete, no error'
# A new project at the same path starts clean.
$fresh = $PS::Load($proj)
Check ($null -eq $fresh) 'the new example at the same path finds no settings to inherit'
# A file that cannot be deleted is an error the caller sees (Remove logs it and carries on).
NewSettings $proj 'Supervertaler example (English to German)' $f2
$file = @(Get-ChildItem -LiteralPath $projectsDir -Filter "$key*.json")[0].FullName
$lock = [IO.File]::Open($file, 'Open', 'Read', 'None')
$threw = $false
try { [void]$PS.GetMethod('Forget', $S).Invoke($null, @([string]$proj)) } catch { $threw = $true } finally { $lock.Dispose() }
Check $threw 'a locked settings file: Forget says so rather than pretending'

Write-Host ""
Write-Host "Passed $script:pass, failed $script:fail"
Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue
if ($script:fail -gt 0) { Write-Host "RESULT: FAILED"; exit 1 }
Write-Host "RESULT: all passed"
exit 0
