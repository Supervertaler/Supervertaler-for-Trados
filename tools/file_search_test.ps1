# find_files: the MCP server's file search through Everything (voidtools).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\file_search_test.ps1
#
# The tool is src\Supervertaler.McpServer\FileSearch.cs, a .NET 8 program that
# Windows PowerShell cannot load, so most checks are a program of their own,
# tools\FileSearchCheck, which this script builds and runs:
#
#   1  The rules on their own: how a query is split into arguments (a word may
#      not start with - or /, a quote may only wrap a whole phrase, and 20,000
#      random queries never yield an unsafe argument); which folders count as
#      allowed and which paths as inside one (.., trailing separators, case,
#      C:\Jobs2 against C:\Jobs, \\?\ and 8.3 forms).
#   2  The whole tool against a STAND-IN for es.exe (the check program itself,
#      which writes down every argument it is given): off, no folders, a folder
#      outside the list, a result outside the list, Everything missing, not
#      running (exit code 8), still loading, a hang, output that is not a
#      result list, no matches, queries carrying a file-writing switch, names
#      with accents and a euro sign, the cap of 500, several allowed folders.
#   3  The real Everything, where it is installed and running: only in a
#      temporary folder made for the test, with a sibling folder to try to
#      reach. Skipped, and reported as skipped, where Everything or es.exe is
#      absent, does not answer, or does not list the new folder in 30 seconds.
#
# Then, in this script:
#
#   4  The settings file. The plugin's settings page writes it
#      (FileSearchSettings in each built Supervertaler.Trados.dll) and the
#      server reads it: what one writes, the other must read. Needs a plugin
#      build; skipped, and reported, without one. Studio 2022 and 2024 builds
#      run in 32-bit PowerShell, Studio 2026 in 64-bit.
#
# Everything happens in temporary folders. The real data folder is not read or
# written, none of the user's own folders is searched, and no path of theirs is
# printed. No window is shown and no AI request is made.
#
#   5  The tick box and the folder list on the settings page (AiSettingsPanel),
#      built in a window placed far off the screen, with a temporary data
#      folder: unticked and empty for a new user, the wording beside the box,
#      nothing overlapping, and OK writing what the server then reads.
#
# What it cannot reach: how the settings page looks to the eye, and at other
# display scalings than this session's; the Add folder... window (a Windows
# folder picker); the MCP protocol around the tool (Program.cs); an older
# es.exe; Everything 1.5.
param(
    [string]$Dll,
    [string]$Checker,
    [switch]$Child
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ($Child) {
    # ── part 4, for one plugin build ─────────────────────────────────────
    $fails = 0; $checks = 0
    function Check($ok, $label) {
        $script:checks++
        if (-not $ok) { $script:fails++ }
        Write-Host "$(if ($ok) {'PASS '} else {'FAIL '}) $label"
    }
    $tag = Split-Path -Leaf (Split-Path -Parent (Split-Path -Parent $Dll))
    [string]$tmp = [IO.Path]::Combine($env:TEMP, "sv-file-search-settings-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        # The plugin references Studio's assemblies; outside Studio nothing finds
        # them, so they are resolved from this build's own Studio.
        $studioDir = if ($tag -eq 'Studio19') { Join-Path $env:ProgramFiles "Trados\Trados Studio\$tag" }
                     else { Join-Path ${env:ProgramFiles(x86)} "Trados\Trados Studio\$tag" }
        $script:probed = @{}
        [AppDomain]::CurrentDomain.add_AssemblyResolve([System.ResolveEventHandler] {
            param($s, $e)
            $name = ($e.Name -split ',')[0]
            if ($script:probed.ContainsKey($name)) { return $null }
            $script:probed[$name] = $true
            $c = Join-Path $studioDir "$name.dll"
            if (Test-Path -LiteralPath $c) { try { return [Reflection.Assembly]::LoadFrom($c) } catch { return $null } }
            return $null
        })
        $plugin = [Reflection.Assembly]::LoadFrom($Dll)
        $type = $plugin.GetType('Supervertaler.Trados.Settings.FileSearchSettings')
        if (-not $type) { throw "FileSearchSettings is not in $Dll" }
        $flags = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
        $save = $type.GetMethod('Save', $flags, $null, [Type[]]@([string], [string].MakeByRefType()), $null)
        $load = $type.GetMethod('Load', $flags, $null, [Type[]]@([string]), $null)
        $pathIn = $type.GetMethod('PathIn', $flags)

        function Save-Settings([string]$path, [bool]$enabled, [string[]]$folders) {
            $s = [Activator]::CreateInstance($type)
            $s.Enabled = $enabled
            $list = New-Object 'System.Collections.Generic.List[string]'
            foreach ($f in $folders) { $list.Add($f) }
            $s.Folders = $list
            $callArgs = New-Object object[] 2
            $callArgs[0] = [string]$path
            $ok = $save.Invoke($s, $callArgs)
            return @{ Ok = $ok; Problem = $callArgs[1] }
        }
        function Read-AsServer([string]$path) { (& $Checker --read-settings $path) | ConvertFrom-Json }

        [string]$file = $pathIn.Invoke($null, [object[]]@([string]$tmp))
        Check ($file -eq (Join-Path $tmp 'settings\file-search.json')) "4.1 [$tag] the file is <data folder>\settings\file-search.json"

        $r = Save-Settings $file $false @()
        Check ($r.Ok -and -not (Test-Path -LiteralPath $file)) "4.2 [$tag] nothing ticked, nothing listed: no file is written"
        $server = Read-AsServer $file
        Check (-not $server.enabled -and -not $server.unreadable) "4.3 [$tag] the server reads a missing file as off"

        [string]$accent = [IO.Path]::Combine($tmp, 'Vertalingen caf' + [char]0xE9 + ' ' + [char]0x20AC + '5')
        [string]$plain = [IO.Path]::Combine($tmp, 'Jobs')
        $r = Save-Settings $file $true @($plain, ($plain + '\'), $plain.ToUpper(), '  ', $accent)
        $server = Read-AsServer $file
        Check ($r.Ok -and $server.enabled -and $server.folders.Count -eq 2 -and $server.folders[0] -eq $plain -and $server.folders[1] -eq $accent) `
            "4.4 [$tag] ticked with folders (one listed three ways, one with an accent and a euro sign): the server reads the tick and both folders, letter for letter"

        $stamp = (Get-Item -LiteralPath $file).LastWriteTimeUtc
        Start-Sleep -Milliseconds 1100
        $r = Save-Settings $file $true @($plain, $accent)
        Check ($r.Ok -and (Get-Item -LiteralPath $file).LastWriteTimeUtc -eq $stamp) "4.5 [$tag] saving with nothing changed does not rewrite the file"

        $r = Save-Settings $file $false @($plain, $accent)
        $server = Read-AsServer $file
        Check ($r.Ok -and -not $server.enabled -and $server.folders.Count -eq 2) "4.6 [$tag] box unticked: the server reads it as off, the folders are kept for next time"
        $back = $load.Invoke($null, [object[]]@([string]$file))
        Check (-not $back.Enabled -and $back.Folders.Count -eq 2 -and $back.Folders[1] -eq $accent) "4.7 [$tag] the settings page reads its own file back"

        [IO.File]::WriteAllText($file, '{"enabled":true,"folders":[')
        $back = $load.Invoke($null, [object[]]@([string]$file))
        $server = Read-AsServer $file
        Check (-not $back.Enabled -and $back.Folders.Count -eq 0 -and -not $server.enabled -and $server.unreadable) "4.8 [$tag] a file cut short: off for the settings page and off for the server"

        # A place that cannot be written: the 'settings' folder is a file.
        [string]$blocked = [IO.Path]::Combine($tmp, 'blocked')
        New-Item -ItemType Directory -Path $blocked | Out-Null
        [IO.File]::WriteAllText((Join-Path $blocked 'settings'), 'in the way')
        $r = Save-Settings ([string]$pathIn.Invoke($null, [object[]]@([string]$blocked))) $true @($plain)
        $left = @(Get-ChildItem -LiteralPath $blocked -Force)
        Check (-not $r.Ok -and $r.Problem -and $left.Count -eq 1) "4.9 [$tag] the file cannot be written: reported with the reason, no exception, nothing left behind"

        # ── part 5: the tick box and the list on the settings page ───────
        # The page is built in a window placed far off the screen, with a data
        # folder of its own, set before the page reads anything.
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        [string]$data = [IO.Path]::Combine($tmp, 'page-data')
        New-Item -ItemType Directory -Path $data | Out-Null
        $paths = $plugin.GetType('Supervertaler.Core.SupervertalerPaths', $false)
        if (-not $paths) { throw "SupervertalerPaths not found: part 5 will not run against the real data folder" }
        $paths.GetMethod('Set').Invoke($null, [object[]]@([string]$data)) | Out-Null
        if (-not [string]::Equals([string]$paths.GetProperty('Root').GetValue($null, $null), $data, [StringComparison]::OrdinalIgnoreCase)) {
            throw "the data folder is not the temp folder: part 5 not run"
        }
        [string]$pageFile = $type.GetProperty('FilePath').GetValue($null, $null)
        Check ($pageFile -eq [IO.Path]::Combine($data, 'settings\file-search.json')) "5.1 [$tag] the settings page's file is in the temp data folder"

        $private = [Reflection.BindingFlags]'NonPublic,Instance'
        $panelType = $plugin.GetType('Supervertaler.Trados.Controls.AiSettingsPanel', $true)
        $aiType = $plugin.GetType('Supervertaler.Trados.Settings.AiSettings', $true)
        function AllControls($c) { foreach ($k in $c.Controls) { $k; AllControls $k } }
        $form = New-Object System.Windows.Forms.Form
        try {
            $form.ShowInTaskbar = $false
            $form.StartPosition = 'Manual'; $form.Location = New-Object System.Drawing.Point(-32000, -32000)
            $form.Size = New-Object System.Drawing.Size(900, 900)
            $panel = [Activator]::CreateInstance($panelType)
            $panel.Dock = 'Fill'
            $form.Controls.Add($panel)
            $form.Show(); [System.Windows.Forms.Application]::DoEvents()

            $chk = $panelType.GetField('_chkFileSearch', $private).GetValue($panel)
            $lst = $panelType.GetField('_lstFileSearchFolders', $private).GetValue($panel)
            $ai = [Activator]::CreateInstance($aiType)
            $panel.PopulateFromSettings($ai)
            Check (-not $chk.Checked -and $lst.Items.Count -eq 0 -and $chk.Text -like 'Allow file search*') "5.2 [$tag] a new user sees 'Allow file search' unticked and an empty list"

            $all = @(AllControls $panel)
            $note = @($all | Where-Object { $_ -is [System.Windows.Forms.Label] -and $_.Text -like '*sent to the AI provider you are using*' })
            Check ($note.Count -eq 1 -and $note[0].Text -like '*What is in the files is not sent*' -and $note[0].Text -like '*Nothing can be opened, changed or deleted*' -and $note[0].Text -like '*Everything*') `
                "5.3 [$tag] the text beside it says names go to the AI provider, contents do not, and nothing can be opened, changed or deleted"
            $buttons = @($all | Where-Object { $_ -is [System.Windows.Forms.Button] -and ($_.Text -eq ('Add folder' + [char]0x2026) -or $_.Text -eq 'Remove') })
            Check ($buttons.Count -eq 2) "5.4 [$tag] 'Add folder...' and 'Remove' are there"

            # Laid out: each has a size, nothing overlaps, nothing sticks out of the page.
            function Box($c) { $c.RectangleToScreen($c.ClientRectangle) }
            $parts = @($chk, $note[0], $lst) + $buttons
            $pageBox = Box $panel
            $overlap = 0
            for ($i = 0; $i -lt $parts.Count; $i++) { for ($j = $i + 1; $j -lt $parts.Count; $j++) { if ((Box $parts[$i]).IntersectsWith((Box $parts[$j]))) { $overlap++ } } }
            $sized = @($parts | Where-Object { $_.Width -gt 10 -and $_.Height -gt 10 }).Count
            $inside = @($parts | Where-Object { (Box $_).Left -ge $pageBox.Left -and (Box $_).Right -le $pageBox.Right }).Count
            Check ($overlap -eq 0 -and $sized -eq $parts.Count -and $inside -eq $parts.Count) "5.5 [$tag] laid out off-screen: all five parts have a size, none overlaps another, none is cut off at the side (overlaps $overlap)"

            $panel.ApplyToSettings($ai)
            Check (-not (Test-Path -LiteralPath $pageFile)) "5.6 [$tag] OK with nothing ticked writes no file"

            $chk.Checked = $true
            [void]$lst.Items.Add($plain); [void]$lst.Items.Add($accent)
            $panel.ApplyToSettings($ai)
            $server = Read-AsServer $pageFile
            Check ($server.enabled -and $server.folders.Count -eq 2 -and $server.folders[1] -eq $accent) "5.7 [$tag] ticked, two folders, OK: the server reads the tick and both folders"

            $lst.SelectedIndex = 0
            ($buttons | Where-Object { $_.Text -eq 'Remove' }).PerformClick()
            $chk.Checked = $false
            $panel.ApplyToSettings($ai)
            $server = Read-AsServer $pageFile
            Check (-not $server.enabled -and $server.folders.Count -eq 1 -and $server.folders[0] -eq $accent) "5.8 [$tag] Remove takes the selected folder out; unticked and OK: the server reads it as off"

            $panel2 = [Activator]::CreateInstance($panelType)
            $panel2.PopulateFromSettings([Activator]::CreateInstance($aiType))
            $chk2 = $panelType.GetField('_chkFileSearch', $private).GetValue($panel2)
            $lst2 = $panelType.GetField('_lstFileSearchFolders', $private).GetValue($panel2)
            Check (-not $chk2.Checked -and $lst2.Items.Count -eq 1 -and [string]$lst2.Items[0] -eq $accent) "5.9 [$tag] opened again, the page shows what was saved"
            $panel2.Dispose()
        }
        finally {
            try { $form.Close(); $form.Dispose() } catch { }
        }
    }
    catch {
        $fails++
        Write-Host "FAIL  [$tag] parts 4 and 5 threw: $($_.Exception.Message)"
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "PARTS 4-5 [$tag]: $checks checks, $fails failed"
    exit $(if ($fails -eq 0) { 0 } else { 1 })
}

# ── parts 1 to 3 ─────────────────────────────────────────────────────────
$project = Join-Path $root 'tools\FileSearchCheck\FileSearchCheck.csproj'
$build = & dotnet build $project -c Debug -v q --nologo 2>&1
if ($LASTEXITCODE -ne 0) {
    $build | ForEach-Object { Write-Host $_ }
    Write-Host "RESULT: FAILED (tools\FileSearchCheck does not build)"
    exit 1
}
$exe = Join-Path $root 'tools\FileSearchCheck\bin\Debug\net8.0\FileSearchCheck.exe'
if (-not (Test-Path -LiteralPath $exe)) { Write-Host "RESULT: FAILED (no $exe)"; exit 1 }

$failed = $false
& $exe
if ($LASTEXITCODE -ne 0) { $failed = $true }

# ── part 4 ───────────────────────────────────────────────────────────────
Write-Host ""
Write-Host "--- 4 and 5  the settings file and the settings page, for each plugin build"
$dlls = @()
if ($Dll) { $dlls = @([IO.Path]::GetFullPath($Dll)) }
else {
    foreach ($v in @('Studio17', 'Studio18', 'Studio19')) {
        $d = Join-Path $root "src\Supervertaler.Trados\bin\$v\Release\Supervertaler.Trados.dll"
        if (Test-Path -LiteralPath $d) { $dlls += $d }
    }
}
$skipped4 = $false
if ($dlls.Count -eq 0) {
    Write-Host "SKIP  4   no plugin build found (src\Supervertaler.Trados\bin\Studio*\Release): part 4 was not run. Build first."
    $skipped4 = $true
}
foreach ($d in $dlls) {
    $ps = if ($d -like '*Studio19*') { Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
          else { Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    & $ps -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child -Dll $d -Checker $exe
    if ($LASTEXITCODE -ne 0) { $failed = $true }
}

Write-Host ""
if ($failed) { Write-Host "RESULT: FAILED"; exit 1 }
if ($skipped4) { Write-Host "RESULT: passed, but part 4 was skipped (no plugin build)"; exit 0 }
Write-Host "RESULT: all passed (see any SKIP lines above for what was not run)"
exit 0
