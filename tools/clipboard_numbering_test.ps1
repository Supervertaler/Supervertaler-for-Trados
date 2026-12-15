# Clipboard Mode segment numbers (213). One number per segment in the whole
# clipboard text - Studio's, the one the grid, DOCUMENT CONTENT and the MCP tools
# use - and Paste from Clipboard matches the reply on it, never on a position.
#
# Before 213 the blocks and the TM match headers counted 1, 2, 3 down the copied
# list while DOCUMENT CONTENT used Studio's numbers: in the second file of a
# project (Studio numbering it 175-1176) "175." in the document was "Segment 1"
# in the blocks, and a merged document of five files ran 1 to 4075.
#
# Checked against the built plugin DLL, outside Studio, with the real
# ClipboardRelay (copy text, reply parser, paste plan) and core's prompt code.
#
#   1  one file, 1,002 segments numbered 175-1176: the document list, the TM
#      headers and the blocks all use the same numbers; a reply made from the
#      copy goes back to the right segment, every one, with its [[TC: ...]]
#   2  the replies a model may give: source lines cut short, no source lines,
#      a typo corrected in a source line
#   3  failure paths: a reply numbered 1, 2, 3 (with and without source lines),
#      a number that is not a copied segment, a block twice, a source line
#      that is another segment's, a bare numbered list, an empty reply, no
#      labels kept
#   4  a document of five files (4,075 segments), each numbered from 1: blocks
#      name their file and DOCUMENT CONTENT's file numbers; a reply without the
#      file, or with the wrong one, is not written
#   5  fallbacks: a split segment ("331 a"); a segment whose number is not
#      known, where the labels count 1, 2, 3 as before
#   6  time at 4,075 segments
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\clipboard_numbering_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\clipboard_numbering_test.ps1
#
# What it cannot reach: AiAssistantViewPart, which needs Studio. So the writing
# of each planned translation into its segment pair is not run here; it is the
# same loop as before, now fed the plan's segment index instead of number - 1.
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
public static class ClipNumTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[ClipNumTestResolver]::Install(@((Split-Path -Parent $Dll), $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)
# Plugin Core is compiled into the plugin DLL.
$coreAsm = $asm

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}

$relay = $asm.GetType('Supervertaler.Trados.Core.ClipboardRelay', $true)
$segType = $asm.GetType('Supervertaler.Trados.Core.BatchSegment', $true)
$docSegType = $coreAsm.GetType('Supervertaler.Core.DocumentSegment', $true)
$modeType = $coreAsm.GetType('Supervertaler.Core.StructureContextMode', $true)
$modeOff = [Enum]::Parse($modeType, 'Off')
$all = [System.Reflection.BindingFlags]'Static,Public,NonPublic'
$mLabels = $relay.GetMethod('BlockLabels', $all)
$mFormat = $relay.GetMethod('FormatForTranslation', $all)
$mPlan = $relay.GetMethod('PlanTranslationPaste', $all)
$mParse = $relay.GetMethod('ParseBlocks', $all)
$mAgrees = $relay.GetMethod('SourceAgrees', $all)

$SRC = 'Dutch (Netherlands)'; $TGT = 'English (United Kingdom)'

function NewSegList { , [Activator]::CreateInstance(([System.Collections.Generic.List`1]).MakeGenericType($segType)) }
function NewDocList { , [Activator]::CreateInstance(([System.Collections.Generic.List`1]).MakeGenericType($docSegType)) }
# Distinct sources, with the shared opening a patent claim set has on every few.
function SourceFor([int]$i) {
    $words = @('klep', 'behuizing', 'veer', 'as', 'sensor', 'pomp', 'deksel', 'motor')
    if ($i % 7 -eq 0) { return "Werkwijze volgens conclusie 1, waarbij de $($words[$i % 8]) nummer $i wordt bewogen." }
    return "Zin $i over de $($words[$i % 8]) en de $($words[($i * 3) % 8]) ($i)."
}
# files: @(@{Name=..; Count=..; First=..}, ...); one entry = a one-file document.
function MakeDoc($files) {
    $segs = NewSegList; $doc = NewDocList; $merged = $files.Count -gt 1; $i = 0
    foreach ($f in $files) {
        for ($k = 0; $k -lt $f.Count; $k++) {
            $i++
            $num = [string]($f.First + $k)
            $s = [Activator]::CreateInstance($segType)
            $s.Index = $i - 1; $s.Number = $num; $s.SourceText = (SourceFor $i); $s.ExistingTarget = ''
            if ($merged) { $s.File = $f.Name }
            if ($i % 10 -eq 0) { $s.TmSourceText = "TM bron $i"; $s.TmTargetText = "TM target $i"; $s.TmMatchPercent = 100 }
            $segs.Add($s)
            $doc.Add([Activator]::CreateInstance($docSegType, @([string]$s.SourceText, $num, $(if ($merged) { $f.Name } else { $null }))))
        }
    }
    @{ Segs = $segs; Doc = $doc }
}
function Labels($segs, $doc) { $mLabels.Invoke($null, @($segs, $doc)) }
function Format($segs, $doc, $labels) {
    $mFormat.Invoke($null, @($segs, $SRC, $TGT, $null, $null, $null, $doc, 100000, $true, $modeOff, $labels, $null))   # no project instructions
}
function Plan([string]$reply, $segs, $labels) { $mPlan.Invoke($null, @($reply, $segs, $labels, $TGT, $SRC, $modeOff)) }
# A reply made from the copy: from the first block on, each empty "English:" line
# filled with T<label>; every 50th with a [[TC: ...]] marker. $sourceEdit rewrites
# the "Dutch:" lines (null: unchanged).
function ReplyFrom([string]$copy, [scriptblock]$sourceEdit = $null) {
    $start = [regex]::Match($copy, '(?m)^Segment \d').Index
    $lines = $copy.Substring($start) -split "`r?`n"
    $out = New-Object System.Text.StringBuilder; $label = $null; $n = 0
    foreach ($l in $lines) {
        $m = [regex]::Match($l, '^Segment (.+?)(?: \[[^\]]*\])?:$')
        if ($m.Success) { $label = $m.Groups[1].Value; [void]$out.AppendLine($l); continue }
        if ($l -match '^Dutch: (.*)$' -and $sourceEdit) { $e = & $sourceEdit $Matches[1] $label; if ($null -ne $e) { [void]$out.AppendLine($e) }; continue }
        if ($l -match '^English: ?$') {   # the copy is trimmed: the last one has no space
            $n++
            $t = "English: T<$label>"
            if ($n % 50 -eq 0) { $t += " [[TC: The source repeats the claim number, please check this.]]" }
            [void]$out.AppendLine($t); continue
        }
        [void]$out.AppendLine($l)
    }
    $out.ToString()
}
# Every planned item is written to the segment its translation names.
function AllRight($plan, $labels) {
    foreach ($it in $plan.Items) {
        $want = 'T<' + $labels.Labels[$it.SegmentIndex] + '>'
        if (-not $it.Translation.StartsWith($want)) { return $false }
    }
    $true
}

try {
    # ── 1 ────────────────────────────────────────────────────────────────
    Write-Host "1 One file, 1,002 segments numbered 175-1176"
    $d = MakeDoc @(@{ Name = '02_Products.html'; Count = 1002; First = 175 })
    $labels = Labels $d.Segs $d.Doc
    Check (-not $labels.ByPosition -and -not $labels.Merged) "Studio's numbers used, one file"
    Check ($labels.Labels[0] -eq '175' -and $labels.Labels[1001] -eq '1176') "labels 175 ... 1176"
    $copy = Format $d.Segs $d.Doc $labels
    $docNums = [regex]::Matches($copy, '(?m)^(\d+)\. Zin|^(\d+)\. Werkwijze') | ForEach-Object { if ($_.Groups[1].Success) { $_.Groups[1].Value } else { $_.Groups[2].Value } }
    $blockNums = [regex]::Matches($copy, '(?m)^Segment (\d+) \[new\]:') | ForEach-Object { $_.Groups[1].Value }
    $tmNums = [regex]::Matches($copy, '(?m)^Segment (\d+) – ') | ForEach-Object { $_.Groups[1].Value }
    Check ($docNums.Count -eq 1002 -and $docNums[0] -eq '175') "DOCUMENT CONTENT: 175 ... ($($docNums.Count) lines)"
    Check ($blockNums.Count -eq 1002 -and $blockNums[0] -eq '175' -and $blockNums[1001] -eq '1176') "blocks: Segment 175 ... Segment 1176"
    Check (($docNums -join ',') -eq ($blockNums -join ',')) "the blocks use exactly DOCUMENT CONTENT's numbers"
    Check ($tmNums.Count -eq 100) "TM headers: 100 (every 10th segment)"
    $tmOk = $true; foreach ($t in $tmNums) { if ([int]$t -lt 175 -or ([int]$t - 174) % 10 -ne 0) { $tmOk = $false } }
    Check $tmOk "TM headers carry the same numbers (segment 184 is the first with a match)"
    Check ($copy -notmatch '(?m)^Segment [1-9]\d? \[new\]:') "no block numbered below 175"
    Check ($copy -match 'they need not start at 1') "the instructions say the numbers are the CAT tool's"

    $reply = ReplyFrom $copy
    $plan = Plan $reply $d.Segs $labels
    Check ($null -eq $plan.Refusal) "the reply is accepted"
    Check ($plan.Items.Count -eq 1002 -and $plan.Problems.Count -eq 0) "1,002 translations planned, no problems"
    Check (AllRight $plan $labels) "every translation goes to the segment its block names"
    $tc = @($plan.Items | Where-Object { $_.Translation -match '\[\[TC: ' })
    Check ($tc.Count -eq 20) "[[TC: ...]] markers kept with their translations (20)"
    Check (@($plan.Items | Where-Object { -not $_.SourceChecked }).Count -eq 0) "every block's source line checked"

    # ── 2 ────────────────────────────────────────────────────────────────
    Write-Host "2 The replies a model may give"
    $short = ReplyFrom $copy { param($s, $l) $c = $s.Substring(0, [Math]::Min(30, $s.Length)); "Dutch: $c…" }
    $p = Plan $short $d.Segs $labels
    Check ($null -eq $p.Refusal -and $p.Items.Count -eq 1002 -and (AllRight $p $labels)) "source lines cut to 30 characters: all 1,002 right"
    $len = $short.Length; $full = $reply.Length
    Write-Host "       (reply $full characters with full source lines, $len with 30)"
    $none = ReplyFrom $copy { param($s, $l) $null }
    $p = Plan $none $d.Segs $labels
    Check ($null -eq $p.Refusal -and $p.Items.Count -eq 1002 -and (AllRight $p $labels)) "no source lines: all 1,002 right, by number"
    $typo = ReplyFrom $copy { param($s, $l) if ($l -eq '500') { "Dutch: " + $s.Substring(0, $s.Length - 3) + "xx)." } else { "Dutch: $s" } }
    $p = Plan $typo $d.Segs $labels
    Check ($p.Items.Count -eq 1002) "a source line changed near its end still agrees"
    Check ([bool]$mAgrees.Invoke($null, @('Zin 5 over de as', 'Zin 5 over de as en de veer (5).'))) "a shortened source agrees"
    Check (-not [bool]$mAgrees.Invoke($null, @('Zin 6 over de veer', 'Zin 5 over de as en de veer (5).'))) "another segment's source does not"
    Check ([bool]$mAgrees.Invoke($null, @("Zin$([char]0xA0)5, over de as", 'Zin 5 over de as'))) "spacing, a non-breaking space and punctuation do not count"

    # ── 3 ────────────────────────────────────────────────────────────────
    Write-Host "3 Failure paths: nothing is written to the wrong segment"
    $script:n2 = 0; $old = [regex]::Replace($reply, '(?m)^Segment \d+', { $script:n2++; "Segment $script:n2" })
    $p = Plan $old $d.Segs $labels
    Check ($null -ne $p.Refusal -and $p.Items.Count -eq 0) "a reply renumbered 1-1002, with source lines: refused whole, nothing written"
    Write-Host "       $($p.Refusal.Substring(0, [Math]::Min(150, $p.Refusal.Length)))..."
    $script:n2 = 0; $oldNone = [regex]::Replace($none, '(?m)^Segment \d+', { $script:n2++; "Segment $script:n2" })
    $p = Plan $oldNone $d.Segs $labels
    Check ($null -ne $p.Refusal -and $p.Items.Count -eq 0) "renumbered 1-1002 WITHOUT source lines (828 numbers fit): refused whole"
    # One block with a number that is no copied segment.
    $bad1 = $reply -replace '(?m)^Segment 600 \[new\]:', 'Segment 99999 [new]:'
    $p = Plan $bad1 $d.Segs $labels
    Check ($null -eq $p.Refusal -and $p.Items.Count -eq 1001 -and $p.Problems.Count -eq 1 -and (AllRight $p $labels)) "one unknown number: that one left out, 1,001 right"
    Check ($p.Problems[0] -match '99999') "the log names it"
    # The same unknown number in a reply with no source lines: nothing can be checked.
    $bad1n = $none -replace '(?m)^Segment 600 \[new\]:', 'Segment 99999 [new]:'
    $p = Plan $bad1n $d.Segs $labels
    Check ($null -ne $p.Refusal -and $p.Items.Count -eq 0) "one unknown number and no source lines: refused whole"
    # A block twice.
    $m = [regex]::Match($reply, '(?ms)^Segment 300 \[new\]:.*?(?=^Segment )')
    $dup = $reply + "`r`n" + $m.Value
    $p = Plan $dup $d.Segs $labels
    Check ($p.Items.Count -eq 1002 -and $p.Problems.Count -eq 1 -and $p.Problems[0] -match 'twice') "a block twice: the first kept, the second left out"
    # Two blocks swapped by number (each with the other's source).
    $swap = $reply -replace '(?m)^Segment 401 \[new\]:', 'Segment XX [new]:' -replace '(?m)^Segment 402 \[new\]:', 'Segment 401 [new]:' -replace '(?m)^Segment XX \[new\]:', 'Segment 402 [new]:'
    $p = Plan $swap $d.Segs $labels
    Check ($p.Items.Count -eq 1000 -and $p.Problems.Count -eq 2 -and (AllRight $p $labels)) "two blocks with each other's numbers: both left out, nothing misplaced"
    # A bare numbered list.
    $plain = (1..1002 | ForEach-Object { "$_. T$_" }) -join "`r`n"
    $p = Plan $plain $d.Segs $labels
    Check ($null -ne $p.Refusal -and $p.Refusal -match 'Segment' -and $p.Items.Count -eq 0) "a bare numbered list (numbers ≠ positions): refused"
    $p = Plan '' $d.Segs $labels
    Check ($null -ne $p.Refusal -and $p.Refusal -match 'Could not parse') "an empty reply: refused"
    $p = Plan 'Sorry, I cannot help with that.' $d.Segs $labels
    Check ($null -ne $p.Refusal) "a reply with no segments: refused"
    $p = Plan $reply $d.Segs $null
    Check ($null -ne $p.Refusal -and $p.Refusal -match 'Copy to Clipboard again') "no labels kept: refused, copy again"

    # ── 4 ────────────────────────────────────────────────────────────────
    Write-Host "4 Five files, 4,075 segments, each file numbered from 1"
    $files = @(
        @{ Name = '01_Intro.html'; Count = 815; First = 1 }, @{ Name = '02_Products.html'; Count = 815; First = 1 },
        @{ Name = '03_Support.html'; Count = 815; First = 1 }, @{ Name = '04_Legal.html'; Count = 815; First = 1 },
        @{ Name = '05_Contact.html'; Count = 815; First = 1 })
    $m5 = MakeDoc $files
    $l5 = Labels $m5.Segs $m5.Doc
    Check ($l5.Merged -and -not $l5.ByPosition -and $l5.Files.Count -eq 5) "merged: five files, Studio's numbers"
    Check ($l5.Labels[0] -eq '1, file 1' -and $l5.Labels[815] -eq '1, file 2' -and $l5.Labels[4074] -eq '815, file 5') "labels '1, file 1' ... '815, file 5'"
    $c5 = Format $m5.Segs $m5.Doc $l5
    Check ($c5 -match '(?m)^## File 2 of 5: 02_Products\.html') "DOCUMENT CONTENT heads file 2 as 'File 2 of 5'"
    Check ($c5 -match '(?m)^  File 2: 02_Products\.html') "the instructions number the files the same way"
    Check ($c5 -match '(?m)^Segment 1, file 2 \[new\]:') "block 'Segment 1, file 2'"
    Check ($c5 -notmatch '(?m)^Segment 4075 ') "no continuous numbering (no 'Segment 4075')"
    Check ($c5 -match '(?m)^Segment 10, file 1 – 100% match') "TM header names the file too"
    $r5 = ReplyFrom $c5
    $p5 = Plan $r5 $m5.Segs $l5
    Check ($null -eq $p5.Refusal -and $p5.Items.Count -eq 4075 -and (AllRight $p5 $l5)) "a reply made from the copy: all 4,075 right"
    $nofile = [regex]::Replace($r5, '(?m)^(Segment \d+), file \d+', '$1')
    $p = Plan $nofile $m5.Segs $l5
    Check ($null -ne $p.Refusal -and $p.Items.Count -eq 0) "a reply without the files: refused whole"
    Check ($p.Refusal -match 'file') "the reason mentions the file"
    $wrongFile = $r5 -replace '(?m)^Segment 7, file 3 \[new\]:', 'Segment 7, file 4 [new]:'
    $p = Plan $wrongFile $m5.Segs $l5
    Check ($p.Items.Count -eq 4074 -and (AllRight $p $l5) -and $p.Problems.Count -eq 1) "one block with the wrong file: left out (its source is file 3's), the rest right"
    $case = $r5 -replace '(?m)^Segment (\d+), file (\d+)', 'SEGMENT $1 , File $2'
    $p = Plan $case $m5.Segs $l5
    Check ($p.Items.Count -eq 4075) "case and spacing in the header do not matter"

    # ── 5 ────────────────────────────────────────────────────────────────
    Write-Host "5 Fallbacks"
    $d3 = MakeDoc @(@{ Name = 'x'; Count = 3; First = 330 })
    $d3.Segs[1].Number = '331 a'; $d3.Segs[2].Number = '331 b'
    $l3 = Labels $d3.Segs $null
    Check (($l3.Labels -join '|') -eq '330|331 a|331 b') "a split segment keeps Studio's '331 a'"
    $c3 = Format $d3.Segs $null $l3
    $r3 = ReplyFrom $c3
    $p = Plan $r3 $d3.Segs $l3
    Check ($p.Items.Count -eq 3 -and (AllRight $p $l3)) "'Segment 331 a' and '331 b' go back to the right halves"
    $d4 = MakeDoc @(@{ Name = 'x'; Count = 4; First = 175 })
    $d4.Segs[2].Number = $null
    $l4 = Labels $d4.Segs $null
    Check ($l4.ByPosition -and ($l4.Labels -join '|') -eq '1|2|3|4') "a number not known: 1, 2, 3 for all, as before 213"
    $c4 = Format $d4.Segs $null $l4
    Check ($c4 -notmatch 'they need not start at 1') "and the copy does not claim they are the CAT tool's"
    $p = Plan "1. T<1>`r`n2. T<2>`r`n3. T<3>`r`n4. T<4>" $d4.Segs $l4
    Check ($null -eq $p.Refusal -and $p.Items.Count -eq 4 -and (AllRight $p $l4)) "there a bare numbered list is read, as before"
    $d5 = MakeDoc @(@{ Name = 'x'; Count = 3; First = 1 })
    $d5.Segs[2].Number = '2'
    Check ((Labels $d5.Segs $null).ByPosition) "two segments with one number: 1, 2, 3"

    # Parser details that must not regress.
    $blocks = $mParse.Invoke($null, @("Segment 7 [new]:`r`nDutch: a`r`nEnglish: First paragraph.`r`n`r`nNote: second paragraph.`r`nSegment 8 – 100% match`r`n  translation in memory: x", $TGT, $SRC))
    Check ($blocks.Count -eq 1 -and $blocks[0].Translation -match 'Note: second paragraph' -and $blocks[0].EchoedSource -eq 'a') "a second paragraph and 'Note:' stay in the translation; an echoed TM header is no block"

    Check ($copy -match 'repeat only the first few words of the source') "the copy asks for a shortened source line"

    # ── 7 ────────────────────────────────────────────────────────────────
    Write-Host "7 get_segments contains: a non-breaking space by entity"
    $esc = $asm.GetType('Supervertaler.Trados.Core.EntityEscapes', $true)
    $dec = $esc.GetMethod('Decode').Invoke($null, @('230&nbsp;V'))
    Check ($dec -eq "230$([char]0xA0)V") "'230&nbsp;V' decodes to 230, U+00A0, V"
    Check ("Spanning 230 V".IndexOf($dec, [StringComparison]::OrdinalIgnoreCase) -lt 0) "and does not match an ordinary space"
    Check ("Spanning 230$([char]0xA0)V".IndexOf($dec, [StringComparison]::OrdinalIgnoreCase) -ge 0) "but does match a non-breaking one"
    $bridgeSrc = [IO.File]::ReadAllText((Join-Path $root 'src\Supervertaler.Trados\Core\SupervertalerBridge.cs'))
    Check ($bridgeSrc -match 'qs\["decodeEntities"\][\s\S]{0,120}EntityEscapes\.Decode\(qs\["contains"\]\)') "the bridge decodes 'contains' only when decodeEntities=true"
    $toolsJson = [IO.File]::ReadAllText((Join-Path $root 'src\Supervertaler.Trados\Resources\mcp-tools.json')) | ConvertFrom-Json
    $gs = @($toolsJson.tools | Where-Object { $_.name -eq 'get_segments' })
    if ($gs.Count -eq 0) { $gs = @($toolsJson | Where-Object { $_.name -eq 'get_segments' }) }
    Check ($gs.Count -eq 1 -and $gs[0].inputSchema.properties.decodeEntities.type -eq 'boolean') "get_segments offers decodeEntities"

    # ── 8 ────────────────────────────────────────────────────────────────
    Write-Host "8 Revise in Clipboard Mode on a five-file merge (4,075 segments)"
    $bpType = $asm.GetType('Supervertaler.Trados.Core.BatchProofreader', $true)
    $inst = [System.Reflection.BindingFlags]'Instance,Public,NonPublic'
    $mUser = $bpType.GetMethod('UserPromptFor', $all)
    $mApply = $bpType.GetMethod('ApplyReviseReply', $inst)
    # As Studio gives them: Index is the position within its file.
    $rv = (MakeDoc $files).Segs
    foreach ($s in $rv) {
        $s.Index = [int]$s.Number - 1
        $s.ExistingTarget = "Target $([array]::IndexOf(@($files.Name), $s.File) + 1)-$($s.Number)."
    }
    $N = $rv.Count
    $req = $mUser.Invoke($null, @($rv, 0, $N, $false, $true, $false))
    Check ($req -match '(?m)^\[SEGMENT 0001, FILE 2\]\r?$' -and $req -match '(?m)^\[SEGMENT 0815, FILE 5\]\r?$') "the request heads each segment with its file: [SEGMENT 0001, FILE 2]"
    Check ($req -match '(?m)^  File 3: 03_Support\.html\r?$') "and lists which file is which"
    # A reply revising every segment, its text saying which segment it was for.
    $sbR = New-Object System.Text.StringBuilder
    foreach ($m in [regex]::Matches($req, '(?m)^\[SEGMENT (\d+), FILE (\d+)\]')) {
        $null = $sbR.AppendLine("[SEGMENT $($m.Groups[1].Value), FILE $($m.Groups[2].Value)] REVISED")
        $null = $sbR.AppendLine("Change: test")
        $null = $sbR.AppendLine("Revised: Rev $($m.Groups[2].Value)-$([int]$m.Groups[1].Value).")
    }
    $reviseReply = $sbR.ToString()
    function ApplyRevise([string]$reply) {
        $bp = [Activator]::CreateInstance($bpType)
        $got = New-Object System.Collections.ArrayList
        $bp.add_SegmentProofread({ param($s, $e) $null = $got.Add($e) }.GetNewClosure())
        $res = $mApply.Invoke($bp, @($reply, $rv, 0, $N))
        @{ Res = $res; Got = $got }
    }
    function ReviseAllRight($got) {
        foreach ($e in $got) {
            $k = [array]::IndexOf(@($files.Name), $e.Issue.FileName) + 1
            if ($e.NoVerdict -or $e.Issue.CorrectedTarget -ne "Rev $k-$($e.SegmentIndex + 1).") { return $false }
        }
        $true
    }
    $a = ApplyRevise $reviseReply
    Check ($a.Res.Item2 -eq 4075 -and $a.Got.Count -eq 4075 -and (ReviseAllRight $a.Got)) "every one of the 4,075 proposals lands on its own segment, file and number"
    $shuffled = (($reviseReply -split '(?=\[SEGMENT )' | Where-Object { $_ }) | Sort-Object { Get-Random -SetSeed 7 }) -join ''
    $a = ApplyRevise $shuffled
    Check ($a.Res.Item2 -eq 4075 -and (ReviseAllRight $a.Got)) "answers in another order: still all right"
    $noFileR = $reviseReply -replace ', FILE \d+\]', ']'
    $a = ApplyRevise $noFileR
    Check ($a.Res.Item1 + $a.Res.Item2 -eq 0 -and $a.Res.Item3 -eq 4075) "answers that drop the file: none used, all 4,075 'not answered'"
    $oneBad = $reviseReply -replace '(?m)^\[SEGMENT 0007, FILE 3\] REVISED', '[SEGMENT 0007] REVISED'
    $a = ApplyRevise $oneBad
    Check ($a.Res.Item2 -eq 4074 -and $a.Res.Item3 -eq 1 -and (ReviseAllRight ($a.Got | Where-Object { -not $_.NoVerdict }))) "one answer without its file: that segment not answered, no other touched"
    $a = ApplyRevise ($reviseReply -replace '(?m)^\[SEGMENT 0007, FILE 3\]', '[SEGMENT 0007, FILE 9]')
    Check ($a.Res.Item3 -eq 1 -and $a.Res.Item2 -eq 4074) "a file the request did not have: not used"
    $a = ApplyRevise ($reviseReply -replace ', FILE (\d+)\] REVISED', ', file $1] **REVISED**')
    Check ($a.Res.Item2 -eq 4075 -and (ReviseAllRight $a.Got)) "case and bold in the header do not matter"
    # A one-file request (every API request) reads as before, and a file named there must be file 1.
    $one = NewSegList; for ($k = 0; $k -lt 815; $k++) { $one.Add($rv[815 + $k]) }
    $reqOne = $mUser.Invoke($null, @($one, 0, 815, $false, $true, $false))
    Check ($reqOne -match '(?m)^\[SEGMENT 0001\]\r?$' -and $reqOne -notmatch 'FILE \d' -and $reqOne -match 'All of these segments are in the file "02_Products\.html"') "a request within one file: [SEGMENT 0001], as before"
    $bp1 = [Activator]::CreateInstance($bpType)
    $r1 = $mApply.Invoke($bp1, @("[SEGMENT 0003] UNCHANGED`r`n[SEGMENT 0004, FILE 1] UNCHANGED`r`n[SEGMENT 0005, FILE 2] UNCHANGED", $one, 0, 815))
    Check ($r1.Item1 -eq 2 -and $r1.Item3 -eq 813) "there a header with FILE 1 still counts, one with FILE 2 does not"
    $sw = [Diagnostics.Stopwatch]::StartNew(); $null = ApplyRevise $reviseReply
    Check ($sw.ElapsedMilliseconds -lt 5000) "reading a 4,075-answer Revise reply: $($sw.ElapsedMilliseconds) ms"

    # ── 6 ────────────────────────────────────────────────────────────────
    Write-Host "6 Time"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($k = 0; $k -lt 3; $k++) { $null = Plan $r5 $m5.Segs $l5 }
    $ms = $sw.ElapsedMilliseconds / 3
    Check ($ms -lt 3000) "planning a 4,075-segment paste: $([int]$ms) ms"
    $sw = [Diagnostics.Stopwatch]::StartNew(); $null = Format $m5.Segs $m5.Doc $l5
    Check ($sw.ElapsedMilliseconds -lt 5000) "formatting 4,075 segments: $($sw.ElapsedMilliseconds) ms"
}
catch {
    $script:fail++
    Write-Host "  FAIL threw: $($_.Exception.GetBaseException().Message)"
    Write-Host $_.ScriptStackTrace
}

Write-Host ""
Write-Host "$($script:pass) passed, $($script:fail) failed"
if ($script:fail -gt 0) { exit 1 }
