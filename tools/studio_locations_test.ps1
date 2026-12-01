# Where Supervertaler puts a new project (28 Nov 2026): Studio's own projects
# folder (RecentProjectFolder in UserSettings.xml) instead of always
# Documents\Studio 20xx\Projects.
#
# Studio changes that setting to wherever the last project was created, so on
# Michael's PC Studio 2024's pointed into a client's job folder. Michael's choice:
# create_project follows it; the example project follows it only when it looks
# like a folder of projects, and an existing example is found where it is.
#
# Runs the BUILT plugin's code outside Studio. Writes only under -Root (%TEMP%);
# reads the real UserSettings.xml files only to print what they hold (INFO).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\studio_locations_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell.
param([string]$Dll, [string]$Root = (Join-Path $env:TEMP "sv-studio-locations-test"))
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
New-Item -ItemType Directory -Force -Path (Join-Path $Root 'data') | Out-Null

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class LocationsTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[LocationsTestResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [Reflection.Assembly]::LoadFrom($Dll)
$asm.GetType("Supervertaler.Core.SupervertalerPaths", $true).GetMethod("Set").Invoke($null, @([string](Join-Path $Root 'data')))

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "PASS  $what"; $script:pass++ } else { Write-Host "FAIL  $what"; $script:fail++ }
}
$S = [Reflection.BindingFlags]'Public,NonPublic,Static'
$SL = $asm.GetType('Supervertaler.Trados.Core.StudioLocations', $true)
function Call([string]$name, [object[]]$a) {
    $m = @($SL.GetMethods($S) | Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $a.Count })[0]
    $args2 = New-Object 'object[]' $a.Count
    for ($i = 0; $i -lt $a.Count; $i++) { $args2[$i] = if ($null -eq $a[$i]) { $null } else { $a[$i].psobject.BaseObject } }
    $r = $m.Invoke($null, $args2)
    if ($name -eq 'LooksLikeProjectsFolder') { return @($r, $args2[1]) }
    return $r
}
function Settings([string]$name, [string]$body) {
    $p = Join-Path $Root "settings\$name.xml"
    New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
    [IO.File]::WriteAllText($p, $body, (New-Object Text.UTF8Encoding($true)))
    return $p
}
$xmlHead = '<?xml version="1.0" encoding="utf-8"?><SettingsBundle><SettingsGroup Id="Sdl.TranslationStudio.Common.RecentFolders">'

# == the running Studio's settings file ========================================
Write-Host "-- which Studio's settings"
$key = Call 'RunningStudioKey' @()
$expect = if ($Dll -match '\\Studio19\\') { 'Studio19' } elseif ($Dll -match '\\Studio17\\') { 'Studio17' } else { 'Studio18' }
Check ($key -eq $expect) "outside Studio, the build's own Studio: $key"
$p19 = Call 'UserSettingsPath' @('Studio19'); $pBeta = Call 'UserSettingsPath' @('Studio19Beta')
Check ($p19 -like '*\Trados\Trados Studio\Studio19\UserSettings.xml' -and $pBeta -like '*\Trados\Trados Studio\Studio19Beta\UserSettings.xml') 'the 2026 beta has its own settings file, not the release''s'
Check ($null -eq (Call 'UserSettingsPath' @(''))) 'no Studio: no file'
foreach ($k in 'Studio17', 'Studio18', 'Studio19', 'Studio19Beta') {
    Write-Host "INFO  $k RecentProjectFolder: $(Call 'ReadRecentProjectFolder' @([string](Call 'UserSettingsPath' @($k))))"
}

# == reading RecentProjectFolder ===============================================
Write-Host "-- reading the setting"
$good = Settings 'good' ($xmlHead + '<Setting Id="RecentProjectOrTemplateFolder">D:\Backups</Setting><Setting Id="RecentProjectFolder">D:\Trados\Projects\</Setting><Setting Id="RecentCloudProjectFolder">D:\Cloud</Setting></SettingsGroup></SettingsBundle>')
Check ((Call 'ReadRecentProjectFolder' @($good)) -eq 'D:\Trados\Projects') 'the setting is read, not its neighbours, trailing \ dropped'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Settings 'missing' ($xmlHead + '<Setting Id="RecentCloudProjectFolder">D:\Cloud</Setting></SettingsGroup></SettingsBundle>'))))) 'setting missing: null'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Settings 'empty' ($xmlHead + '<Setting Id="RecentProjectFolder">  </Setting></SettingsGroup></SettingsBundle>'))))) 'setting empty: null'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Settings 'relative' ($xmlHead + '<Setting Id="RecentProjectFolder">Projects</Setting></SettingsGroup></SettingsBundle>'))))) 'a relative path: null'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Settings 'broken' ($xmlHead + '<Setting Id="Other">x</Setting><Setting'))))) 'unreadable XML: null, no exception'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Settings 'dtd' '<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><x><Setting Id="RecentProjectFolder">&e;</Setting></x>')))) 'a DTD is refused: null'
Check ($null -eq (Call 'ReadRecentProjectFolder' @((Join-Path $Root 'settings\nope.xml')))) 'no file: null'
Check ((Call 'ReadRecentProjectFolder' @((Settings 'root' ($xmlHead + '<Setting Id="RecentProjectFolder">D:\</Setting></SettingsGroup></SettingsBundle>')))) -eq 'D:\') 'a drive root keeps its backslash (D: alone means the current folder on D)'
$fs = [IO.File]::Open($good, 'Open', 'ReadWrite', 'ReadWrite')
try { Check ((Call 'ReadRecentProjectFolder' @($good)) -eq 'D:\Trados\Projects') 'read while Studio has the file open for writing' } finally { $fs.Dispose() }

# == create_project: follows Studio ============================================
Write-Host "-- create_project"
$docs = Join-Path $Root 'Documents\Studio 2026\Projects'
New-Item -ItemType Directory -Force -Path $docs | Out-Null
$job = Join-Path $Root 'Jobs\Acme\0191\2026-11-23_Acme (PROJ-001-BE-WO)'
New-Item -ItemType Directory -Force -Path $job | Out-Null
Set-Content -LiteralPath (Join-Path $job 'claims.docx') -Value 'x'
Check ((Call 'ForNewProject' @($job, $docs)) -eq $job) 'Studio''s folder, even a job folder (as Studio''s own New Project does)'
$new = Join-Path $Root 'Jobs\New folder'
Check ((Call 'ForNewProject' @($new, $docs)) -eq $new) 'a folder that can still be made (its parent is there)'
$gone = Join-Path $Root 'Gone\Also gone\Projects'
Check ((Call 'ForNewProject' @($gone, $docs)) -eq $docs) 'a folder whose parent is gone: Documents\Studio 20xx\Projects'
$free = @(70..90 | ForEach-Object { [char]$_ } | Where-Object { -not (Test-Path "$($_):\") })[0]
if ($free) { Check ((Call 'ForNewProject' @("$($free):\Trados\Projects", $docs)) -eq $docs) "a drive that is not there ($($free):): Documents" }
Check ((Call 'ForNewProject' @($null, $docs)) -eq $docs) 'not set: Documents'

# == the example project: only a folder of projects ============================
Write-Host "-- the example project"
$projects = Join-Path $Root 'Software\Trados\Projects'
New-Item -ItemType Directory -Force -Path (Join-Path $projects 'Job A'), (Join-Path $projects 'Job B') | Out-Null
Set-Content -LiteralPath (Join-Path $projects 'Job A\Job A.sdlproj') -Value '<Project/>'
Set-Content -LiteralPath (Join-Path $projects 'projects.xml') -Value '<ProjectServer/>'
Set-Content -LiteralPath (Join-Path $projects 'desktop.ini') -Value ''
$r = Call 'LooksLikeProjectsFolder' @($projects, $null)
Check ($r[0] -and (Call 'ForExample' @($projects, $docs)) -eq $projects) "a folder of project folders (projects.xml, desktop.ini beside them): used ($($r[1]))"
$r = Call 'LooksLikeProjectsFolder' @($job, $null)
Check (-not $r[0] -and (Call 'ForExample' @($job, $docs)) -eq $docs -and $r[1] -like '*claims.docx*') "a job folder holding documents: Documents instead ($($r[1]))"
$inProj = Join-Path $projects 'Job A\Images'
New-Item -ItemType Directory -Force -Path $inProj | Out-Null
$r = Call 'LooksLikeProjectsFolder' @($inProj, $null)
Check (-not $r[0] -and $r[1] -like '*Job A*Studio project*') "inside a project's folder: Documents instead ($($r[1]))"
$r = Call 'LooksLikeProjectsFolder' @((Join-Path $projects 'Job A'), $null)
Check (-not $r[0]) 'a project''s own folder: not used'
$hid = Join-Path $Root 'Hidden only'
New-Item -ItemType Directory -Force -Path $hid | Out-Null
$h = Join-Path $hid '.sync'; Set-Content -LiteralPath $h -Value ''; (Get-Item -LiteralPath $h -Force).Attributes = 'Hidden'
Check ((Call 'LooksLikeProjectsFolder' @($hid, $null))[0]) 'a hidden sync file does not make it a job folder'
Check (-not (Call 'LooksLikeProjectsFolder' @($gone, $null))[0] -and (Call 'ForExample' @($gone, $docs)) -eq $docs) 'a folder that is gone: Documents'
Check ((Call 'ForExample' @($null, $docs)) -eq $docs) 'not set: Documents'

# == an existing example is found where it is ==================================
Write-Host "-- an existing example, wherever it is"
$EP = $asm.GetType('Supervertaler.Trados.Core.ExampleProject', $true)
$data = $EP::Load(); $err = $null
$d = $EP::Direction($data, 'nl-NL', $true, 'en-US', [ref]$err)
$name = $EP::ProjectName($d)
$old = Join-Path $docs $name
New-Item -ItemType Directory -Force -Path $old | Out-Null
$m = New-Object Supervertaler.Trados.Core.ExampleMarker; $m.Source = $d.Source; $m.Target = $d.Target
$EP::WriteMarker($old, $m)
Set-Content -LiteralPath (Join-Path $old "$name.sdlproj") -Value '<Project/>'
$plan = $EP.GetMethods($S) | Where-Object { $_.Name -eq 'PlanFolder' -and $_.GetParameters()[0].ParameterType -ne [string] }
$none = New-Object 'System.Collections.Generic.List[string]'
function PlanAcross([string[]]$folders) {
    $l = New-Object 'System.Collections.Generic.List[string]'; foreach ($f in $folders) { $l.Add($f) }
    $a = New-Object 'object[]' 4; $a[0] = $l.psobject.BaseObject; $a[1] = $d.psobject.BaseObject; $a[2] = $none.psobject.BaseObject; $a[3] = $null
    $p = $plan.Invoke($null, $a); return @($p, $a[3])
}
$r = PlanAcross @($projects, $docs)
Check ($r[0].ExistingProjectFile -like "$old\*.sdlproj" -and $r[1] -eq $docs) "the example made in Documents before is found there, and Open / Start afresh use that folder: $($r[1])"
Remove-Item -LiteralPath $old -Recurse -Force
$r = PlanAcross @($projects, $docs)
Check ($null -eq $r[0].ExistingProjectFile -and $r[1] -eq $projects -and $r[0].Folder -eq (Join-Path $projects $name)) 'none yet: a new one goes in Studio''s projects folder'
$inStudio = Join-Path $projects $name
New-Item -ItemType Directory -Force -Path $inStudio | Out-Null
$EP::WriteMarker($inStudio, $m); Set-Content -LiteralPath (Join-Path $inStudio "$name.sdlproj") -Value '<Project/>'
$r = PlanAcross @($projects, $docs)
Check ($r[0].ExistingProjectFile -like "$inStudio\*" -and $r[1] -eq $projects) 'one in Studio''s projects folder is found first'
$r = PlanAcross @($docs)
Check ($null -eq $r[0].ExistingProjectFile -and $r[1] -eq $docs) 'only Documents (Studio''s folder not usable): planned there'

Write-Host ""
Write-Host "Passed $script:pass, failed $script:fail"
Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue
if ($script:fail -gt 0) { Write-Host "RESULT: FAILED"; exit 1 }
Write-Host "RESULT: all passed"
exit 0
