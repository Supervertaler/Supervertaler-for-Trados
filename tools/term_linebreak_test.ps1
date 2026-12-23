# Terms with line breaks: stored clean, matched across soft returns (217).
#
# A term quick-added from a two-line segment (a patent title with a soft
# return) was stored with the line break in it. TermLens matched line by line,
# so it never showed the term for that segment, and adding it again said the
# term was already there. This checks the three parts of the fix:
#   1. every add path stores line breaks, tabs and runs of whitespace as one space;
#   2. TermLens matches a stored single-space term across a soft return
#      (LF, CR LF or CR), and the match lands on the segment's own characters;
#   3. the duplicate check compares the same way, older rows that still hold a
#      line break included.
# Plus one check at scale: 20,000 terms and a long multi-line segment.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\term_linebreak_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's Studio19 Debug build)
#
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\term_linebreak_test.ps1 -Dll <...\bin\Studio18\Debug\Supervertaler.Trados.dll>
#
# Works on fresh databases in %TEMP%, deleted afterwards. Never opens the real
# supervertaler.db or the real settings.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Debug', 'Studio19\Release') } else { @('Studio18\Debug', 'Studio18\Release', 'Studio17\Debug') }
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
Write-Host "Plugin: $Dll"

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection;
public static class TermLinebreakTestResolver {
    static string[] _dirs;
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
}
"@
[TermLinebreakTestResolver]::Install([string[]]@((Split-Path $Dll), $studio))

$plugin = [Reflection.Assembly]::LoadFrom($Dll)
$batteries = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $Dll) "SQLitePCLRaw.batteries_v2.dll"))
[void]$batteries.GetType("SQLitePCL.Batteries_V2").GetMethod("Init").Invoke($null, @())
$sqlite = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $Dll) "Microsoft.Data.Sqlite.dll"))
$R = $plugin.GetType("Supervertaler.Trados.Core.TermbaseReader")
$MatcherType = $plugin.GetType("Supervertaler.Trados.Core.TermMatcher")
$TermEntryType = $plugin.GetType("Supervertaler.Core.Models.TermEntry")
$RowType = $plugin.GetType("Supervertaler.Trados.Core.TermbaseReader+ImportTermRow")
$NP = [Reflection.BindingFlags]'NonPublic,Public,Static'
$NPI = [Reflection.BindingFlags]'NonPublic,Public,Instance'
function Sanitize([string]$s) { $R.GetMethod("SanitizeTermWhitespace", $NP).Invoke($null, @(,$s)) }
function FindSpans($matcher, [string]$text) { $MatcherType.GetMethod("FindSpans", $NPI).Invoke($matcher, @(,$text)) }

$work = Join-Path $env:TEMP ("sv-term-linebreak-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null

$script:fails = 0; $script:passes = 0
function Check([bool]$ok, [string]$what, [string]$got) {
    if ($ok) { Write-Host "PASS  $what"; $script:passes++ }
    else { Write-Host "FAIL  $what  (got: $got)" -ForegroundColor Red; $script:fails++ }
}
function Show([string]$s) { if ($null -eq $s) { return "<null>" }; return ($s -replace "`r", '\r' -replace "`n", '\n' -replace "`t", '\t') }
function NewDb([string]$name) {
    $db = Join-Path $work "$name.db"
    $R::CreateDatabase($db)
    $tb = $R::CreateTermbase($db, "Acme test", "nl-NL", "en-GB")
    return @{ Db = $db; Tb = [long]$tb }
}
function Termbases([string]$db) {
    $reader = [Activator]::CreateInstance($R, @(,$db))
    [void]$reader.Open()
    $list = $reader.GetTermbases()
    $reader.Dispose()
    return ,$list
}
function MatcherFor([string]$db) {
    $reader = [Activator]::CreateInstance($R, @(,$db))
    [void]$reader.Open()
    $index = $reader.LoadAllTerms($null, $false, "nl-NL")
    $reader.Dispose()
    $qm = [Activator]::CreateInstance($MatcherType)
    $qm.LoadIndex($index)
    return $qm
}
# Writes a row directly, bypassing every sanitiser: how a pre-217 build left it.
function RawInsert([string]$db, [long]$tb, [string]$src, [string]$tgt) {
    $conn = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
    $conn.Open()
    try {
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = "INSERT INTO termbase_terms (source_term, target_term, termbase_id, source_lang, target_lang, definition, domain, notes, forbidden, case_sensitive, is_nontranslatable, term_uuid) VALUES (@s, @t, @tb, 'nl-NL', 'en-GB', '', '', '', 0, 0, 0, @u); SELECT last_insert_rowid();"
        [void]$cmd.Parameters.AddWithValue("@s", $src)
        [void]$cmd.Parameters.AddWithValue("@t", $tgt)
        [void]$cmd.Parameters.AddWithValue("@tb", $tb)
        [void]$cmd.Parameters.AddWithValue("@u", [Guid]::NewGuid().ToString())
        return [long]$cmd.ExecuteScalar()
    } finally { $conn.Dispose() }
}
function MatchedTokens($tokens) { @($tokens | Where-Object { $_.HasMatch }) }

$title = "ZELFRIJDEND VOERTUIG, SYSTEEM EN WERKWIJZE VOOR HET BESTUREN VAN EEN ZELFRIJDEND VOERTUIG"
$titleTarget = "SELF-DRIVING VEHICLE, SYSTEM AND METHOD FOR CONTROLLING A SELF-DRIVING VEHICLE"
$breaks = [ordered]@{ "LF" = "`n"; "CRLF" = "`r`n"; "CR" = "`r"; "tab" = "`t"; "double space" = "  "; "LF with spaces" = " `n  " }

try {
    # ---- 1. The sanitiser every write goes through ----------------------------
    foreach ($k in $breaks.Keys) {
        $got = Sanitize ("BESTUREN" + $breaks[$k] + "VAN EEN")
        Check ($got -eq "BESTUREN VAN EEN") "sanitise: $k becomes one space" (Show $got)
    }
    $got = Sanitize "`r`n  term`t `n"
    Check ($got -eq "term") "sanitise: whitespace at the ends trimmed, line breaks included" (Show $got)
    $got = Sanitize ("10" + [char]0x00A0 + "mm")
    Check ($got -eq "10 mm") "sanitise: no-break space still folded as before" (Show $got)

    # ---- 2. Every add path stores one space -------------------------------------
    $t = NewDb "addpaths"
    $tbs = Termbases $t.Db
    $i = 0
    foreach ($k in $breaks.Keys) {
        $i++
        $src = "BESTUREN" + $breaks[$k] + "VAN EEN $i"
        $tgt = "CONTROLLING" + $breaks[$k] + "A $i"

        # MCP add_term
        $out = $R::InsertTermBatchDetailed($t.Db, $src, $tgt, "", "", "", $tbs, "nl-NL", $null, $null)
        $e = $R::GetTermById($t.Db, [long]$out[0].NewId)
        Check ($out[0].Status -eq "added" -and $e.SourceTerm -eq "BESTUREN VAN EEN $i" -and $e.TargetTerm -eq "CONTROLLING A $i") "add_term ($k): stored with one space" ("$($out[0].Status) " + (Show $e.SourceTerm) + " / " + (Show $e.TargetTerm))

        # Termbase Editor new row / Term Entry Editor (InsertTerm)
        $id = $R::InsertTerm($t.Db, $t.Tb, "editor$i" + $breaks[$k] + "term", "editor$i" + $breaks[$k] + "target", "nl-NL", "en-GB")
        $e = $R::GetTermById($t.Db, [long]$id)
        Check ($e.SourceTerm -eq "editor$i term" -and $e.TargetTerm -eq "editor$i target") "InsertTerm ($k): stored with one space" ((Show $e.SourceTerm) + " / " + (Show $e.TargetTerm))

        # MCP update_term / Termbase Editor cell edit (UpdateTerm)
        [void]$R::UpdateTerm($t.Db, [long]$id, "edited$i" + $breaks[$k] + "term", "edited$i" + $breaks[$k] + "target")
        $e = $R::GetTermById($t.Db, [long]$id)
        Check ($e.SourceTerm -eq "edited$i term" -and $e.TargetTerm -eq "edited$i target") "update_term ($k): stored with one space" ((Show $e.SourceTerm) + " / " + (Show $e.TargetTerm))
    }

    # Termbase import (ImportRows), a non-translatable row included
    $rows = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($RowType))
    foreach ($nt in @($false, $true)) {
        $row = [Activator]::CreateInstance($RowType)
        $row.SourceTerm = "imported`r`nterm $nt"; $row.TargetTerm = "imported`tterm $nt"
        $row.SourceLang = "nl-NL"; $row.TargetLang = "en-GB"; $row.IsNonTranslatable = $nt
        $row.SourceSynonyms.Add("import`nsynonym $nt")
        $rows.Add($row)
    }
    $res = $R::ImportRows($t.Db, $t.Tb, $rows)
    $list = $R::GetAllTermsByTermbaseId($t.Db, $t.Tb) | Where-Object { $_.SourceTerm -like "imported*" }
    Check ($res.Added -eq 2 -and @($list | Where-Object { $_.SourceTerm -match "^imported term (True|False)$" -and $_.TargetTerm -match "^imported term (True|False)$" }).Count -eq 2) "import: both rows stored with one space (non-translatable too)" (($list | ForEach-Object { Show $_.SourceTerm }) -join ", ")
    $syns = $R::GetSynonyms($t.Db, [long]($list | Select-Object -First 1).Id)
    Check (@($syns | Where-Object { $_.Text -match "^import synonym " }).Count -eq 1) "import: synonym stored with one space" (($syns | ForEach-Object { Show $_.Text }) -join ", ")

    # Non-translatable quick-add (InsertNonTranslatableBatch)
    $names = New-Object 'System.Collections.Generic.List[string]'
    $names.Add("Acme`r`nWidget Inc.")
    $nt = $R::InsertNonTranslatableBatch($t.Db, $t.Tb, "nl-NL", "en-GB", $names)
    $e = $R::GetTermById($t.Db, [long]$nt[0].Item2)
    Check ($e.SourceTerm -eq "Acme Widget Inc." -and $e.TargetTerm -eq "Acme Widget Inc.") "non-translatable: one space, trailing full stop kept" ((Show $e.SourceTerm) + " / " + (Show $e.TargetTerm))

    # ---- 3. Quick-add of a multi-line selection, then TermLens on its segment -----
    $q = NewDb "quickadd"
    $qtbs = Termbases $q.Db
    $segment = "ZELFRIJDEND VOERTUIG, SYSTEEM EN WERKWIJZE VOOR HET BESTUREN`nVAN EEN ZELFRIJDEND VOERTUIG"
    $segmentTarget = "SELF-DRIVING VEHICLE, SYSTEM AND METHOD FOR CONTROLLING`nA SELF-DRIVING VEHICLE"
    # What the quick-add actions (Ctrl+Shift+Down / Ctrl+Shift+Up) now do with the selection, in order.
    $selSource = Sanitize $segment.Trim()
    $selTarget = Sanitize $segmentTarget.Trim()
    Check ($selSource -eq $title -and $selTarget -eq $titleTarget) "quick-add: whole-segment selection cleaned to one line" (Show $selSource)
    $added = $R::InsertTermBatch($q.Db, $selSource, $selTarget, "", $qtbs, $false, "nl-NL")
    Check ($added.Count -eq 1) "quick-add: saved" "$($added.Count)"
    $e = $R::GetTermById($q.Db, [long]$added[0].Item2)
    Check ($e.SourceTerm -eq $title) "quick-add: stored without the line break" (Show $e.SourceTerm)

    # The index entry the action builds by hand (NotifyTermInserted -> AddEntry).
    $qm = [Activator]::CreateInstance($MatcherType)
    $qm.LoadIndex((New-Object 'System.Collections.Generic.Dictionary[string,System.Collections.Generic.List[Supervertaler.Core.Models.TermEntry]]'))
    $entry = [Activator]::CreateInstance($TermEntryType)
    $entry.Id = $added[0].Item2; $entry.SourceTerm = $selSource; $entry.TargetTerm = $selTarget; $entry.TermbaseId = $q.Tb
    $qm.AddEntry($entry)
    $hits = MatchedTokens ($qm.Tokenize($segment))
    Check ($hits.Count -eq 1 -and $hits[0].Text -eq $title) "quick-add: TermLens shows the new term on its own two-line segment" ("$($hits.Count) " + (Show $hits[0].Text))

    # A raw entry with the line break still in it (an older build's index entry) matches too.
    $raw = [Activator]::CreateInstance($TermEntryType)
    $raw.Id = 999; $raw.SourceTerm = $segment; $raw.TargetTerm = $segmentTarget; $raw.TermbaseId = $q.Tb
    $qm2 = [Activator]::CreateInstance($MatcherType)
    $qm2.LoadIndex((New-Object 'System.Collections.Generic.Dictionary[string,System.Collections.Generic.List[Supervertaler.Core.Models.TermEntry]]'))
    $qm2.AddEntry($raw)
    $hits = MatchedTokens ($qm2.Tokenize($title))
    Check ($hits.Count -eq 1) "index: an entry holding a line break still matches the one-line text" "$($hits.Count)"

    # Adding it again is a duplicate, and TermLens agrees it is there.
    $again = $R::InsertTermBatch($q.Db, (Sanitize $segment), (Sanitize $segmentTarget), "", $qtbs, $false, "nl-NL")
    Check ($again.Count -eq 0) "duplicate: re-adding the same multi-line selection is refused" "$($again.Count)"
    $hits = MatchedTokens ((MatcherFor $q.Db).Tokenize($segment))
    Check ($hits.Count -eq 1 -and $hits[0].Matches[0].Id -eq $added[0].Item2) "duplicate: and TermLens (full load) shows the stored term on that segment" "$($hits.Count)"

    # ---- 4. Matching across soft returns, every line-break form ------------------
    $s = NewDb "matching"
    [void]$R::InsertTerm($s.Db, $s.Tb, $title, $titleTarget, "nl-NL", "en-GB")
    [void]$R::InsertTerm($s.Db, $s.Tb, "besturen van een", "controlling a", "nl-NL", "en-GB")
    [void]$R::InsertTerm($s.Db, $s.Tb, "voertuig", "vehicle", "nl-NL", "en-GB")
    $sm = MatcherFor $s.Db
    foreach ($k in @("LF", "CRLF", "CR", "tab", "double space")) {
        $seg = $title.Replace("BESTUREN VAN", "BESTUREN" + $breaks[$k] + "VAN")
        $hits = MatchedTokens ($sm.Tokenize($seg))
        Check ($hits.Count -eq 1 -and $hits[0].Text -eq $title) "match ($k): stored one-space title found in the segment" ("$($hits.Count) " + (Show $hits[0].Text))
    }

    # Highlight positions: the span sits on the segment's own characters.
    $text = "Het systeem voor het BESTUREN`r`nVAN EEN voertuig, zie figuur 1."
    $spans = FindSpans $sm $text
    $mw = @($spans | Where-Object { $_.Entries -ne $null -and $_.Entries.Count -gt 0 -and $_.Text -eq "BESTUREN VAN EEN" })
    $want = "BESTUREN`r`nVAN EEN"
    Check ($mw.Count -eq 1 -and $mw[0].Start -eq $text.IndexOf("BESTUREN") -and $mw[0].Length -eq $want.Length -and $text.Substring($mw[0].Start, $mw[0].Length) -eq $want) "highlight: multi-word match across CR LF starts and ends on the right characters" ("start $($mw[0].Start) length $($mw[0].Length)")
    $vt = @($spans | Where-Object { $_.Text -eq "voertuig," -or $_.Text -eq "voertuig" })
    Check ($vt.Count -eq 1 -and $vt[0].Start -eq $text.IndexOf("voertuig") -and $vt[0].Entries.Count -eq 1) "highlight: the word after the match is still at its own position, and matched" ("start $($vt[0].Start)")
    $ok = $true
    foreach ($sp in $spans) {
        $piece = $text.Substring($sp.Start, $sp.Length)
        $collapsed = ($piece -replace '\s+', ' ')
        if ($collapsed -ne $sp.Text) { $ok = $false }
    }
    Check $ok "highlight: every span's text is the segment's own characters at Start/Length" ""
    # Double spaces and a tab before the match shift nothing.
    $text2 = "Een  methode`tvoor het besturen   van`neen voertuig"
    $mw = @((FindSpans $sm $text2) | Where-Object { $_.Text -eq "besturen van een" })
    Check ($mw.Count -eq 1 -and $text2.Substring($mw[0].Start, $mw[0].Length) -eq "besturen   van`neen") "highlight: runs of whitespace before and inside the match are mapped back" ("start $($mw[0].Start)")

    # Line breaks that no match spans are still reported, CR LF once.
    $toks = $sm.Tokenize("eerste regel`r`ntweede`n`nderde`rvierde")
    $lb = @($toks | Where-Object { $_.IsLineBreak }).Count
    Check ($lb -eq 4) "tokens: line-break tokens kept where no match spans them (CR LF counts once)" "$lb"
    $toks = $sm.Tokenize($title.Replace("BESTUREN VAN", "BESTUREN`nVAN"))
    Check (@($toks | Where-Object { $_.IsLineBreak }).Count -eq 0) "tokens: a break inside a match is part of the match, not a token" ""

    # Older row holding a line break: matches, and is a duplicate of the clean form.
    $l = NewDb "legacy"
    $legacyId = RawInsert $l.Db $l.Tb "BESTUREN`nVAN EEN" "CONTROLLING`r`nA"
    $hits = MatchedTokens ((MatcherFor $l.Db).Tokenize("het besturen van een voertuig"))
    Check ($hits.Count -eq 1 -and $hits[0].Matches[0].Id -eq $legacyId) "legacy row with a line break: TermLens matches it in a one-line segment" "$($hits.Count)"
    $hits = MatchedTokens ((MatcherFor $l.Db).Tokenize("het besturen`r`nvan een voertuig"))
    Check ($hits.Count -eq 1) "legacy row with a line break: and in a segment with a soft return" "$($hits.Count)"
    $dup = $R::InsertTerm($l.Db, $l.Tb, "besturen van een", "controlling a", "nl-NL", "en-GB")
    Check ($dup -eq -1) "legacy row: InsertTerm sees the clean form as a duplicate" "$dup"
    $ltbs = Termbases $l.Db
    $out = $R::InsertTermBatchDetailed($l.Db, "BESTUREN  VAN`tEEN", "CONTROLLING A", "", "", "", $ltbs, "nl-NL", $null, $null)
    Check ($out[0].Status -eq "duplicate" -and $out[0].ExistingId -eq $legacyId) "legacy row: add_term reports the duplicate and names the row" ("$($out[0].Status) $($out[0].ExistingId)")
    $other = $R::InsertTerm($l.Db, $l.Tb, "ander", "other", "nl-NL", "en-GB")
    $threw = $false
    try { [void]$R::UpdateTerm($l.Db, [long]$other, "besturen van een", "controlling a") } catch { $threw = $true }
    Check $threw "legacy row: update_term refuses to make a second copy of it" ""
    $irows = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($RowType))
    foreach ($pair in @(@("besturen`tvan een", "controlling a"), @("Controlling A", "BESTUREN VAN EEN"), @("nieuw term", "new term"), @("nieuw`r`nterm", "NEW TERM"))) {
        $row = [Activator]::CreateInstance($RowType)
        $row.SourceTerm = $pair[0]; $row.TargetTerm = $pair[1]; $row.SourceLang = "nl-NL"; $row.TargetLang = "en-GB"
        $irows.Add($row)
    }
    $ires = $R::ImportRows($l.Db, $l.Tb, $irows)
    Check ($ires.Added -eq 1 -and $ires.Duplicates -eq 3) "import: legacy row, its reverse and a repeat within the batch are duplicates" ("added $($ires.Added), duplicates $($ires.Duplicates)")
    $merge = $plugin.GetType("Supervertaler.Trados.Core.TermMergeChecker")::FindMergeMatches($l.Db, "besturen van een", "steering a", $ltbs, "nl-NL")
    Check (@($merge).Count -eq 1 -and $merge[0].TermId -eq $legacyId -and $merge[0].MatchType -eq "source") "legacy row: quick-add's merge prompt finds it by its source" "$(@($merge).Count)"

    # ---- 5. Scale: 20,000 terms, a long multi-line segment ---------------------
    $big = NewDb "scale"
    $rnd = New-Object Random 217
    $syll = @("ver", "sto", "rings", "be", "stu", "ren", "voer", "tuig", "klep", "lei", "ding", "druk", "meet", "sen", "sor", "plaat", "as", "wiel", "rem", "span")
    function Word() { -join (1..(2 + $rnd.Next(3)) | ForEach-Object { $syll[$rnd.Next($syll.Count)] }) }
    $rows = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($RowType))
    $n = 20000
    for ($j = 0; $j -lt $n; $j++) {
        $row = [Activator]::CreateInstance($RowType)
        $words = if ($j % 3 -eq 0) { 2 + $rnd.Next(3) } else { 1 }
        $row.SourceTerm = ((1..$words | ForEach-Object { Word }) -join " ") + " $j"
        $row.TargetTerm = "t$j"
        $row.SourceLang = "nl-NL"; $row.TargetLang = "en-GB"
        $rows.Add($row)
    }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $res = $R::ImportRows($big.Db, $big.Tb, $rows)
    $importMs = $sw.ElapsedMilliseconds
    Check ($res.Added -eq $n) "scale: $n terms imported ($importMs ms)" "$($res.Added)"
    # The import used to run one duplicate query per row over the whole termbase: about 60 s here.
    Check ($importMs -lt 30000) "scale: import of $n terms takes $importMs ms (limit 30000)" "$importMs ms"
    [void]$R::InsertTerm($big.Db, $big.Tb, "besturen van een zelfrijdend voertuig", "controlling a self-driving vehicle", "nl-NL", "en-GB")

    $sw.Restart()
    $bm = MatcherFor $big.Db
    $loadMs = $sw.ElapsedMilliseconds
    # ~6,000 characters over 60 lines, the known term crossing a soft return near the end.
    $lines = 1..60 | ForEach-Object { ((1..12 | ForEach-Object { Word }) -join " ") }
    $longSeg = ($lines -join "`r`n") + " het besturen van een`nzelfrijdend voertuig."
    [void]$bm.Tokenize($longSeg)   # warm-up: builds the multi-word cache
    $runs = 20
    $sw.Restart()
    for ($k2 = 0; $k2 -lt $runs; $k2++) { $toks = $bm.Tokenize($longSeg) }
    $perSeg = [math]::Round($sw.Elapsed.TotalMilliseconds / $runs, 1)
    $hits = @($toks | Where-Object { $_.HasMatch -and $_.Text -eq "besturen van een zelfrijdend voertuig" })
    Check ($hits.Count -eq 1) "scale: the term across a soft return is found in a $($longSeg.Length)-character segment" "$($hits.Count)"
    Check ($perSeg -lt 250) "scale: Tokenize of that segment against $n terms takes $perSeg ms (limit 250)" "$perSeg ms"
    Write-Host "      index load: $loadMs ms"

    $sw.Restart()
    $dupRuns = 10
    for ($k2 = 0; $k2 -lt $dupRuns; $k2++) { $d = $R::InsertTerm($big.Db, $big.Tb, "besturen van een`r`nzelfrijdend voertuig", "controlling a self-driving vehicle", "nl-NL", "en-GB") }
    $perDup = [math]::Round($sw.Elapsed.TotalMilliseconds / $dupRuns, 1)
    Check ($d -eq -1) "scale: duplicate found among $n terms" "$d"
    Check ($perDup -lt 500) "scale: one duplicate check + open over $n terms takes $perDup ms (limit 500)" "$perDup ms"
}
finally {
    [Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
    Start-Sleep -Milliseconds 200
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "$($script:passes) passed, $($script:fails) failed"
if ($script:fails -gt 0) { exit 1 }
