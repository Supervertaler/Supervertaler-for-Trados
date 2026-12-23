# The rarely used dialogs at 100%, at the screen's real scaling and at 125-250% (213).
#
# Until 213 several of them (Import termbase, Edit project template, Edit in
# EverTM) placed or sized their controls in 100% pixels: from 125% their rows
# ran into each other and their buttons were cut off. This runs tools\dpi_sweep.ps1
# over them, off-screen, from the BUILT plugin:
#   - once at 96 DPI (a DPI-unaware process);
#   - once at the screen's real DPI (a DPI-aware process; 240 on the ThinkPad's
#     own screen, 120 when an external monitor at 125% is the main one);
#   - once per scaling below, simulated at 96 DPI: DialogScale and UiScale are
#     told the factor and every font is enlarged by it, as Windows would.
# It fails when, at any of the high settings, a control falls outside its window
# or panel, two controls overlap, or a label or button is too small for its text
# - where the same was not already so at 100% - or when a dialog cannot be built.
# The two popups that size themselves to the screen (TermLens and the number
# popup) and Import from Workbench, which measures its own text, are checked at
# the real DPI only. Pictures go to the -Root folder.
#
# FigureLens (ImagesDialog) is here too: until 213 it sized itself once, as it
# was built, so when its text grew from 150% on its Result rows fell below the
# bottom edge, and on a screen too short for it the buttons covered Step 2.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\dpi_rare_dialogs_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-dpi-rare-test"),
    [string]$Scales = '125,150,175,200,250'
)
$ErrorActionPreference = 'Stop'
$dialogs = @(
    'AutoPromptBusyForm', 'EverTmEditDialog', 'ExampleProjectDialog', 'ImagesDialog', 'ImagesFolderQuestion', 'ImportTermbaseDialog',
    'LegacyMemoryBankMigrationDialog', 'MergePromptDialog', 'NameDialog', 'NoProjectBankDialog', 'NumberPopupForm',
    'ProjectTemplateEditDialog', 'SetupDialog', 'SuperMemoryAddSegmentsDialog', 'TermLensPopupForm',
    'UnsegmentedTextAlertForm', 'WorkbenchChoiceDialog'
)
$sweep = Join-Path $PSScriptRoot 'dpi_sweep.ps1'
$extra = @{}   # a hashtable: an array would pass '-Dll' as a value, not a parameter name
if ($Dll) { $extra['Dll'] = $Dll }
& $sweep -Root $Root -Only ($dialogs -join ',') -Scales $Scales -Pictures -Strict @extra
$code = $LASTEXITCODE
Write-Host ""
if ($code -eq 0) { Write-Host "PASS all $($dialogs.Count) dialogs fit at every scaling" } else { Write-Host "FAIL see above" }
exit $code
