# PDFs and other attachments in the AI Assistant chat (211). Checked against the
# built plugin DLL, outside Studio, with the real AiAssistantControl, the real
# ChatAttachments and the real LlmClient request builders.
#
#   1  the chat's own copies are gone: core's ChatMarkdown and ChatDocumentText do
#      the work, iTextSharp is not shipped, PdfPig is; which files are attachable
#   2  reading: a text PDF page by page (PdfPig), a scanned one, one half scanned,
#      a Word file as text
#   3  the chat pane: a PDF goes as PDF by default, "Send as text only" on the
#      chip, what each costs in the tooltip; a model that cannot read PDFs (Grok)
#      gets the text and refuses a scan with the reason, keeping what was typed;
#      a picture is attached as before
#   4  what is sent: the PDF as a Claude document block / OpenAI file part, text
#      in front of the question after its segment tag, a note for a PDF a model
#      cannot read or one no longer there, a document leaving after its question
#      and the next two, a question saved before 211 sent as it always was
#   5  the chat history file: no PDF bytes saved; a file from before 211 (text in
#      the question) loads and is sent as before; old PDF bytes let go of in memory
#   6  each Studio's binding rules: PdfPig needs
#      System.Memory 4.0.2.0 and Studio 2022 ships 4.0.1.2, so in an application
#      domain set up like Studio 2022's, the plugin's own resolver must supply its
#      copy and the text must still come out
#   7  from Michael's Studio 2022 test: the chip's remove corner and badge fit at
#      100-200%; the badge's menu mark and tooltip; the line naming what is still
#      sent, counting down and cleared; the same file twice sent once, with a
#      cancelled or failed send losing neither copy; 2,000 questions x 5 documents
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\chat_pdf_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\chat_pdf_test.ps1 -Dll src\Supervertaler.Trados\bin\Studio17\Release\Supervertaler.Trados.dll
#
# Uses a data folder of its own under %TEMP% (SupervertalerPaths.Set), deleted at
# the end. Sends nothing anywhere: requests are built, never sent.
#
# What it cannot reach: AiAssistantViewPart, which needs Studio - so the cost
# dialog itself and the view part's own Save/LoadChatHistory are not run (the same
# ChatAttachments calls and serialiser are). Section 6 copies Studio 2022's binding
# rules; it is not Studio 2022 itself.
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dll) {
    $want = if ([IntPtr]::Size -eq 8) { @('Studio19\Release', 'Studio19\Debug') } else { @('Studio18\Release', 'Studio18\Debug', 'Studio17\Release', 'Studio17\Debug') }
    foreach ($c in $want) {
        $p = Join-Path $root "src\Supervertaler.Trados\bin\$c\Supervertaler.Trados.dll"
        if (Test-Path $p) { $Dll = $p; break }
    }
}
if (-not $Dll -or -not (Test-Path $Dll)) { throw "Build the plugin first (no Supervertaler.Trados.dll found)" }
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$pluginDir = Split-Path -Parent $Dll
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }
Write-Host "Plugin: $Dll ($([IntPtr]::Size * 8)-bit process)"

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Runtime.Serialization
Add-Type -AssemblyName System.IO.Compression
# C#: PdfPig is loaded on the thread that reads an attached PDF, and a PowerShell
# script block run there would end the process.
Add-Type -TypeDefinition @"
using System; using System.Collections.Generic; using System.IO; using System.Reflection;
public static class ChatPdfTestResolver {
    static string[] _dirs;
    static readonly Dictionary<string, Assembly> _found = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
    public static void Install(string[] dirs) { _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve; }
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        lock (_found) {
            Assembly a;
            if (_found.TryGetValue(n, out a)) return a;
            _found[n] = null;
            foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) { a = Assembly.LoadFrom(p); break; } }
            _found[n] = a;
            return a;
        }
    }
}
"@
[ChatPdfTestResolver]::Install(@($pluginDir, $studio))
$asm = [System.Reflection.Assembly]::LoadFrom($Dll)

$script:pass = 0; $script:fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "  ok   $what" }
    else { $script:fail++; Write-Host "  FAIL $what" }
}

$real = @('D:\Supervertaler\trados\settings\settings.json', 'D:\Supervertaler\settings\api-keys.json',
          (Join-Path $env:APPDATA 'Supervertaler\api-keys.locked.json'), (Join-Path $env:APPDATA 'Supervertaler\config.json'))
function Snap { $real | ForEach-Object { if (Test-Path -LiteralPath $_) { $i = Get-Item -LiteralPath $_; "$_|$($i.LastWriteTimeUtc.Ticks)|$($i.Length)" } else { "$_|absent" } } }
$before = Snap

$temp = Join-Path $env:TEMP ("sv-chat-pdf-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
$paths = $asm.GetType('Supervertaler.Core.SupervertalerPaths', $true)
$paths.GetMethod('Set').Invoke($null, @([string]$temp)) | Out-Null
Check ([string]::Equals([string]$paths.GetProperty('Root').GetValue($null, $null), $temp, [StringComparison]::OrdinalIgnoreCase)) "data folder is the temp folder"

$S = [System.Reflection.BindingFlags]'Static,Public,NonPublic'
$I = [System.Reflection.BindingFlags]'Instance,Public,NonPublic'

# A real PDF: one page per string; an empty string is a page with no text (a scan).
function MakePdf([string]$path, [string[]]$pages) {
    $objs = New-Object 'System.Collections.Generic.List[string]'
    $objs.Add('<< /Type /Catalog /Pages 2 0 R >>')
    $kids = (0..($pages.Count - 1) | ForEach-Object { "$(4 + 2 * $_) 0 R" }) -join ' '
    $objs.Add("<< /Type /Pages /Kids [$kids] /Count $($pages.Count) >>")
    $objs.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>')
    for ($i = 0; $i -lt $pages.Count; $i++) {
        $objs.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents $(5 + 2 * $i) 0 R >>")
        $stream = if ($pages[$i]) { "BT /F1 12 Tf 72 720 Td ($($pages[$i])) Tj ET" } else { '0 0 m 300 300 l S' }
        $objs.Add("<< /Length $($stream.Length) >>`nstream`n$stream`nendstream")
    }
    $sb = New-Object Text.StringBuilder
    [void]$sb.Append("%PDF-1.4`n")
    $offsets = @()
    for ($i = 0; $i -lt $objs.Count; $i++) { $offsets += $sb.Length; [void]$sb.Append("$($i + 1) 0 obj`n$($objs[$i])`nendobj`n") }
    $xref = $sb.Length
    [void]$sb.Append("xref`n0 $($objs.Count + 1)`n0000000000 65535 f `n")
    foreach ($o in $offsets) { [void]$sb.Append(('{0:D10} 00000 n ' -f $o) + "`n") }
    [void]$sb.Append("trailer`n<< /Size $($objs.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF")
    [IO.File]::WriteAllText($path, $sb.ToString(), [Text.Encoding]::ASCII)
}
$textPdf = Join-Path $temp 'report.pdf'; MakePdf $textPdf @('Page one says the bolt is M8.', 'Page two says the nut is hexagonal.', 'Page three lists torque values.')
$scanPdf = Join-Path $temp 'scan.pdf'; MakePdf $scanPdf @('', '')
$halfPdf = Join-Path $temp 'half.pdf'; MakePdf $halfPdf @('Only this page has words on it.', '')
$docx = Join-Path $temp 'terms.docx'
$zs = [IO.File]::Create($docx); $zip = New-Object IO.Compression.ZipArchive($zs, [IO.Compression.ZipArchiveMode]::Create)
$e = $zip.CreateEntry('word/document.xml'); $w = New-Object IO.StreamWriter($e.Open())
$w.Write('<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Schroefdraad means screw thread.</w:t></w:r></w:p></w:body></w:document>')
$w.Dispose(); $zip.Dispose(); $zs.Dispose()
$png = Join-Path $temp 'shot.png'
$bmp = New-Object System.Drawing.Bitmap(40, 30); $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()

$hosts = @()
try {
    $msgType = $asm.GetType('Supervertaler.Core.Models.ChatMessage', $true)
    $docType = $asm.GetType('Supervertaler.Core.Models.DocumentAttachment', $true)
    $roleType = $asm.GetType('Supervertaler.Core.Models.ChatRole', $true)
    $listType = ([System.Collections.Generic.List`1]).MakeGenericType($msgType)
    $docListType = ([System.Collections.Generic.List`1]).MakeGenericType($docType)
    $roleUser = [Enum]::Parse($roleType, 'User'); $roleAssistant = [Enum]::Parse($roleType, 'Assistant')
    $files = $asm.GetType('Supervertaler.Trados.Core.ChatAttachmentFiles', $true)
    $att = $asm.GetType('Supervertaler.Trados.Core.ChatAttachments', $true)
    $chatType = $asm.GetType('Supervertaler.Trados.Controls.AiAssistantControl', $true)
    $client = $asm.GetType('Supervertaler.Core.LlmClient', $true)

    # ── 1 ────────────────────────────────────────────────────────────────
    Write-Host "1 The chat's own copies are gone; core does the work; PdfPig replaces iTextSharp"
    Check ($null -eq $asm.GetType('Supervertaler.Trados.Core.MarkdownToRtf', $false) -and $null -eq $asm.GetType('Supervertaler.Trados.Core.DocumentTextExtractor', $false)) "MarkdownToRtf and DocumentTextExtractor are no longer in the plugin"
    Check ($null -ne $asm.GetType('Supervertaler.Core.ChatMarkdown', $false) -and $null -ne $asm.GetType('Supervertaler.Core.ChatDocumentText', $false) -and $null -ne $asm.GetType('Supervertaler.Core.ChatPdfText', $false)) "core's ChatMarkdown, ChatDocumentText and ChatPdfText are compiled in"
    $rtf = $asm.GetType('Supervertaler.Core.ChatMarkdown').GetMethod('Convert').Invoke($null, @('**bold** and a list:' + "`n- one"))
    Check ($rtf -match '\\b ' -and $rtf -match 'bold') "ChatMarkdown renders the chat's Markdown"
    Check (-not (Test-Path (Join-Path $pluginDir 'itextsharp.dll')) -and -not (Test-Path (Join-Path $pluginDir 'BouncyCastle.Cryptography.dll'))) "iTextSharp and BouncyCastle are not in the build output"
    Check (Test-Path (Join-Path $pluginDir 'UglyToad.PdfPig.dll')) "PdfPig is"
    $refs = @($asm.GetReferencedAssemblies() | ForEach-Object Name)
    Check (-not ($refs -contains 'itextsharp')) "the plugin does not reference iTextSharp"
    $pkg = Get-Content -Raw (Join-Path $root 'package_plugin.py')
    $manifests = @('pluginpackage.manifest.xml', 'pluginpackage.manifest.17.xml', 'pluginpackage.manifest.19.xml') | ForEach-Object { Get-Content -Raw (Join-Path $root "src\Supervertaler.Trados\$_") }
    $pdfDlls = @(Get-ChildItem $pluginDir -Filter 'UglyToad.PdfPig*.dll' | ForEach-Object Name) + 'Microsoft.Bcl.HashCode.dll'
    $missing = @($pdfDlls | Where-Object { $n = $_; ($pkg -notmatch [regex]::Escape("`"$n`"")) -or @($manifests | Where-Object { $_ -notmatch [regex]::Escape("<File>$n</File>") }).Count -gt 0 })
    Check ($missing.Count -eq 0 -and $pkg -notmatch 'itextsharp') "every PdfPig DLL ($($pdfDlls.Count)) is packaged and in all three manifests; iTextSharp is not ($($missing -join ', '))"
    $resolver = @($asm.GetType('Supervertaler.Trados.AppInitializer', $true).GetField('ManagedAssemblies', $S).GetValue($null))
    Check (@($pdfDlls | Where-Object { $resolver -notcontains [IO.Path]::GetFileNameWithoutExtension($_) }).Count -eq 0) "and the plugin's resolver knows each of them"
    Check ($files.GetMethod('IsDocumentFile').Invoke($null, @('a.pdf')) -and $files.GetMethod('IsDocumentFile').Invoke($null, @('a.docx')) -and -not $files.GetMethod('IsDocumentFile').Invoke($null, @('a.exe'))) "PDF and Word are attachable, an .exe is not"
    Check ($files.GetMethod('IsImageFile').Invoke($null, @('a.PNG')) -and -not $files.GetMethod('IsImageFile').Invoke($null, @('a.pdf'))) "pictures are told from documents"

    # ── 2 ────────────────────────────────────────────────────────────────
    Write-Host "2 Reading attachments"
    $read = $chatType.GetMethod('ReadPdf', $S)
    $r = $read.Invoke($null, @([string]$textPdf))
    Check ($null -eq $r.Problem -and $r.Document.Data.Length -eq (Get-Item $textPdf).Length -and $r.Document.MimeType -eq 'application/pdf' -and $r.Document.Pages -eq 3) "a PDF is kept as the file (3 pages)"
    Check ($r.Choice.HasText -and $r.Choice.Text -match '\[Page 1\]' -and $r.Choice.Text -match 'bolt is M8' -and $r.Choice.Text -match '\[Page 3\]' -and $null -eq $r.Choice.Remark) "and its text is read page by page"
    $rs = $read.Invoke($null, @([string]$scanPdf))
    Check (-not $rs.Choice.HasText -and $rs.Choice.Remark -match 'scanned') "a scan has no text and says so: $($rs.Choice.Remark)"
    $rh = $read.Invoke($null, @([string]$halfPdf))
    Check ($rh.Choice.HasText -and $rh.Choice.Remark -match '1 of 2 pages have no text') "half a scan says how many pages: $($rh.Choice.Remark)"
    $fake = Join-Path $temp 'fake.pdf'; [IO.File]::WriteAllText($fake, 'not a pdf')
    Check ($read.Invoke($null, @([string]$fake)).Problem -match 'not a PDF') "a file called .pdf that is not one is refused"
    $wordText = $asm.GetType('Supervertaler.Core.ChatDocumentText').GetMethod('ExtractText').Invoke($null, @([string]$docx))
    Check ($wordText -match 'Schroefdraad means screw thread') "a Word file is read as text by core"

    # ── 3 ────────────────────────────────────────────────────────────────
    Write-Host "3 The chat pane"
    $form = New-Object System.Windows.Forms.Form
    $hosts += $form
    $form.StartPosition = 'Manual'; $form.Location = New-Object System.Drawing.Point(-32000, -32000); $form.Size = New-Object System.Drawing.Size(700, 800)
    $chat = [Activator]::CreateInstance($chatType); $chat.Dock = 'Fill'
    $form.Controls.Add($chat); $form.Show(); [System.Windows.Forms.Application]::DoEvents()
    function F($name) { $chatType.GetField($name, $I).GetValue($chat) }
    function Pump([scriptblock]$until, [double]$seconds) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.Elapsed.TotalSeconds -lt $seconds -and -not (& $until)) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20 } }
    function Attach([string]$path) { $chatType.GetMethod('AddDocumentFromFile', $I).Invoke($chat, @($path)) | Out-Null; Pump { (F '_readingPdfs') -eq 0 } 20 }
    function Badge([string]$name) {
        $chip = @((F '_attachmentStrip').Controls) | Where-Object { $_.Tag -ne $null -and $_.Tag.FileName -eq $name }
        # Without the menu mark (section 7 checks it is there)
        (@($chip.Controls) | Where-Object { $_.Name -eq 'pdfBadge' }).Text -replace " $([char]0x25BE)$", ''
    }
    function Choice([string]$name) { $d = @(F '_pendingDocuments') | Where-Object { $_.FileName -eq $name }; (F '_pdfChoices')[$d.PSObject.BaseObject] }
    function SetMode($c, [bool]$asText) { $chatType.GetMethod('SetPdfMode', $I).Invoke($chat, [object[]]@($c.PSObject.BaseObject, $asText)) | Out-Null }

    $chat.UpdateProviderInfo('claude', 'claude-sonnet-5-5')
    Attach $textPdf; Attach $scanPdf; Attach $docx
    $chatType.GetMethod('AddImageFromFile', $I).Invoke($chat, @([string]$png)) | Out-Null
    Check (@(F '_pendingDocuments').Count -eq 3 -and @(F '_pendingImages').Count -eq 1) "two PDFs, a Word file and a picture wait under the box"
    Check ((Badge 'report.pdf') -eq 'PDF' -and (Badge 'scan.pdf') -eq 'PDF') "Claude: both PDFs go as PDF by default"
    $c = Choice 'report.pdf'
    $reportDoc = (@(F '_pendingDocuments') | Where-Object { $_.FileName -eq 'report.pdf' }).PSObject.BaseObject
    $tip = $chatType.GetMethod('PdfTip', $I).Invoke($chat, [object[]]@($reportDoc, $c.PSObject.BaseObject))
    Check ($tip -match 'As PDF: about 6,750 tokens, roughly \$' -and $tip -match 'As text only: about \d+ tokens' -and $tip -match '3 pages') "the tooltip says what each way costs: $($tip -replace "`r?`n", ' / ')"
    SetMode $c $true
    Check ((Badge 'report.pdf') -eq 'TEXT') "Send as text only is chosen on the chip"
    $prep = $chatType.GetMethod('PreparedDocuments', $I).Invoke($chat, @())
    $pr = $prep | Where-Object { $_.FileName -eq 'report.pdf' }
    Check ($pr.Data -eq $null -and $pr.ExtractedText -match 'nut is hexagonal' -and $pr.Pages -eq 3) "as text only it goes as its text"
    Check ((@($prep | Where-Object { $_.FileName -eq 'scan.pdf' })[0].Data) -ne $null -and (@($prep | Where-Object { $_.FileName -eq 'terms.docx' })[0].ExtractedText) -match 'screw thread') "the scan goes as the file, Word as its text"
    SetMode $c $false
    Check ((Badge 'report.pdf') -eq 'PDF') "and back to Send as PDF"

    $chat.UpdateProviderInfo('grok', 'grok-4')
    Check ((Badge 'report.pdf') -eq 'TEXT' -and (Badge 'scan.pdf') -eq "CAN'T SEND") "Grok cannot read PDFs: the PDF goes as text, the scan cannot go"
    $problem = $chatType.GetMethod('UnsendablePdfProblem', $I).Invoke($chat, @())
    Check ($problem -match 'scan.pdf cannot be sent: this model cannot read PDFs') "and says why: $problem"
    $sent = New-Object System.Collections.ArrayList
    $chat.add_SendRequested({ param($s, $a) [void]$sent.Add($a) })
    function DoSend { $chatType.GetMethod('DoSend', $I).Invoke($chat, @()) | Out-Null; [System.Windows.Forms.Application]::DoEvents() }
    $flow = F '_messageFlow'
    $bubbles = $flow.Controls.Count
    (F '_txtInput').Text = 'Is the bolt size right?'
    DoSend
    Check ($sent.Count -eq 0 -and (F '_txtInput').Text -eq 'Is the bolt size right?' -and @(F '_pendingDocuments').Count -eq 3) "with the scan waiting nothing is sent, and the question stays in the box"
    Check ($flow.Controls.Count -eq $bubbles + 1) "a notice in the chat says why"
    $scanDoc = (@(F '_pendingDocuments') | Where-Object { $_.FileName -eq 'scan.pdf' }).PSObject.BaseObject
    $chatType.GetMethod('RemoveDocument', $I).Invoke($chat, @($scanDoc)) | Out-Null
    DoSend
    Check ($sent.Count -eq 1 -and @($sent[0].Documents).Count -eq 2 -and (@($sent[0].Documents | Where-Object { $_.FileName -eq 'report.pdf' })[0].ExtractedText -match 'bolt is M8') -and @($sent[0].Images).Count -eq 1) "without it: sent, the PDF as its text, Word and the picture with it"
    Check (@(F '_pendingDocuments').Count -eq 0 -and (F '_pdfChoices').Count -eq 0) "and the strip is empty again"

    # ── 4 ────────────────────────────────────────────────────────────────
    Write-Host "4 What is sent"
    $forModel = $att.GetMethod('ForModel')
    $pdfBytes = [IO.File]::ReadAllBytes($textPdf)
    # A PDF (bytes, or -Pdf for one whose bytes are gone) has a MIME type; text is set only when given.
    function Doc([string]$name, $data, $text, [switch]$Pdf) { $d = [Activator]::CreateInstance($docType); $d.FileName = $name; $d.Data = $data; if ($data -or $Pdf) { $d.MimeType = 'application/pdf'; $d.Pages = 3 }; if ($data) { $d.FileSize = $data.Length }; if ($null -ne $text) { $d.ExtractedText = [string]$text }; $d }
    function Q([string]$text, $docs, [string]$asked) { $m = [Activator]::CreateInstance($msgType); $m.Role = $roleUser; $m.Content = $text; $m.AskedWhile = $asked; if ($docs) { $l = [Activator]::CreateInstance($docListType); foreach ($d in $docs) { $l.Add($d) }; $m.Documents = $l }; $m }
    function A([string]$text) { $m = [Activator]::CreateInstance($msgType); $m.Role = $roleAssistant; $m.Content = $text; $m }
    function L { $l = [Activator]::CreateInstance($listType); foreach ($m in $args) { $l.Add($m) }; , $l }
    function Send($list, [bool]$accepts) { , $forModel.Invoke($null, [object[]]@($list, $accepts)) }

    # The line break ChatPrompt puts after the tag, not this file's own (CRLF in a Windows checkout).
    $q = Q "[Asked while segment 4 of 54 was active]`nCheck the bolt." @((Doc 'report.pdf' $pdfBytes $null), (Doc 'terms.docx' $null 'Schroefdraad means screw thread.')) 'segment 4 of 54'
    $out = Send (L $q) $true
    Check ($out[0].Content -match '^\[Asked while segment 4 of 54 was active\]\n\[Attached file: terms.docx\]\nSchroefdraad' -and $out[0].Content -match 'Check the bolt\.$') "text in front of the question, after its segment tag"
    Check (@($out[0].Documents).Count -eq 1 -and $out[0].Documents[0].FileName -eq 'report.pdf' -and $out[0].Documents[0].Data.Length -eq $pdfBytes.Length) "the PDF stays a file for a model that reads PDFs"
    Check ($q.Content -notmatch 'Attached file' -and @($q.Documents).Count -eq 2) "the question itself is not changed"
    $claude = [Activator]::CreateInstance($client, [object[]]@('claude', 'claude-sonnet-5-5', 'test-key', $null, 16384, 0))
    $body = $client.GetMethod('BuildClaudeChatBody', $I).Invoke($claude, [object[]]@($out, 'sys', 4096, $false, $null, $false))
    Check ($body -match '"type":"document"' -and $body -match '"media_type":"application/pdf"' -and $body -match [regex]::Escape([Convert]::ToBase64String($pdfBytes).Substring(0, 40))) "Claude gets it as a document block"
    $openai = [Activator]::CreateInstance($client, [object[]]@('openai', 'gpt-6', 'test-key', $null, 16384, 0))
    $body = $client.GetMethod('BuildOpenAiChatBody', $I).Invoke($openai, [object[]]@($out, 'sys', 4096, $false, $null, $false))
    Check ($body -match '"type":"file"' -and $body -match 'data:application/pdf;base64,') "OpenAI gets it as a file part"
    Check (-not $client.GetMethod('ProviderAcceptsPdf').Invoke($null, @('grok')) -and -not $client.GetMethod('ProviderAcceptsPdf').Invoke($null, @('ollama')) -and $client.GetMethod('ProviderAcceptsPdf').Invoke($null, @('openrouter'))) "Grok and Ollama do not take PDFs, OpenRouter does"
    $out = Send (L $q) $false
    Check ($out[0].Documents -eq $null -and $out[0].Content -match 'report.pdf was left out: this model cannot read PDFs') "a PDF in the chat and a model that cannot read it: left out, the AI is told"
    $lost = Q 'Read this' @((Doc 'old.pdf' $null $null -Pdf)) $null
    $out = Send (L $lost) $true
    Check ($out[0].Content -match '^\[old.pdf is no longer available') "a PDF whose bytes are gone (an earlier session): the AI is told"

    $long = L (Q 'Read this' @((Doc 'report.pdf' $pdfBytes $null), (Doc 'terms.docx' $null 'Schroefdraad means screw thread.')) $null) (A 'ok') (Q 'Second' $null $null) (A 'ok') (Q 'Third' $null $null)
    $out = Send $long $true
    Check (@($out[0].Documents).Count -eq 1 -and $out[0].Content -match 'Schroefdraad') "with its question and the next two, the documents still go"
    $long.Add((A 'ok')); $long.Add((Q 'Fourth' $null $null))
    $out = Send $long $true
    Check ($out[0].Documents -eq $null -and $out[0].Content -notmatch 'Schroefdraad' -and $out[0].Content -match 'the user attached report.pdf \(3 pages\), terms.docx' -and $out[0].Content -match 'Read this$') "the fourth question goes without them, a note in their place"

    $legacy = Q "[Attached file: old.docx]`nOld text in the question.`n`nWhat about this?" @((Doc 'old.docx' $null 'Old text in the question.')) $null
    $out = Send (L $legacy (A 'ok') (Q '2' $null $null) (A 'ok') (Q '3' $null $null) (A 'ok') (Q '4' $null $null)) $true
    Check ([object]::ReferenceEquals($out[0], $legacy) -and ([regex]::Matches($out[0].Content, 'Old text in the question')).Count -eq 1) "a question saved before 211 (text inside) goes exactly as it always did, text once"

    # ── 5 ────────────────────────────────────────────────────────────────
    Write-Host "5 The chat history file"
    $history = L (Q 'Read this' @((Doc 'report.pdf' $pdfBytes $null)) $null) (A 'ok')
    $ser = New-Object System.Runtime.Serialization.Json.DataContractJsonSerializer($listType)
    $file = Join-Path $temp 'chat_history.json'
    $fs = [IO.File]::Create($file); $ser.WriteObject($fs, $att.GetMethod('ForSaving').Invoke($null, @(, $history))); $fs.Dispose()
    $json = Get-Content -Raw $file
    Check ($json -match 'report.pdf' -and $json -notmatch [regex]::Escape([Convert]::ToBase64String($pdfBytes).Substring(0, 40)) -and (Get-Item $file).Length -lt 2000) "saved: the PDF's name and pages, not its bytes ($((Get-Item $file).Length) bytes)"
    Check ($history[0].Documents[0].Data.Length -eq $pdfBytes.Length) "while the chat in memory keeps them"
    $fs = [IO.File]::OpenRead($file); $loaded = $ser.ReadObject($fs); $fs.Dispose()
    $out = Send $loaded $true
    Check ($out[0].Content -match 'no longer available') "after a restart the PDF is gone, and the AI is told"
    $oldFile = Join-Path $temp 'old_history.json'
    [IO.File]::WriteAllText($oldFile, '[{"content":"[Attached file: notes.txt]\nThe old notes.\n\nSummarise.","displayContent":"\ud83d\udcce notes.txt (1 KB)\n\nSummarise.","documents":[{"extractedText":"The old notes.","fileName":"notes.txt","fileSize":1024}],"role":0,"timestamp":"\/Date(1764000000000)\/"},{"content":"A summary.","role":1,"timestamp":"\/Date(1764000001000)\/"}]', [Text.UTF8Encoding]::new($false))
    $fs = [IO.File]::OpenRead($oldFile); $old = $ser.ReadObject($fs); $fs.Dispose()
    $out = Send $old $true
    Check ($old.Count -eq 2 -and ([regex]::Matches($out[0].Content, 'The old notes')).Count -eq 1 -and $out[0].Content -match 'Summarise\.$') "a history file from before 211 loads, and its question is sent as before"

    $many = L
    $many.Add((Q 'First' @((Doc 'a.pdf' $pdfBytes $null)) $null)); foreach ($n in 2..5) { $many.Add((A 'ok')); $many.Add((Q "Q$n" $null $null)) }
    $att.GetMethod('ForgetRetiredPdfBytes').Invoke($null, @(, $many))
    Check ($many[0].Documents[0].Data -eq $null -and $many[0].Documents[0].FileName -eq 'a.pdf') "a PDF no longer sent is let go of in memory (its name kept)"
    $tokens = $att.GetMethod('EstimatedTokens').Invoke($null, @((Q 'x' @((Doc 'big.pdf' $pdfBytes $null)) $null), 'claude', 'claude-sonnet-5-5', $true))
    Check ($tokens -eq 6750) "the estimate for the cost warning: 3 pages for Claude = $tokens tokens"

    # ── 7 ────────────────────────────────────────────────────────────────
    Write-Host "7 From the Studio 2022 test (211): chips at 125%, the menu mark, what is still sent, the same file twice"
    $uiScale = $asm.GetType('Supervertaler.Trados.Core.UiScale', $true)
    $cost = $asm.GetType('Supervertaler.Core.ChatAttachmentCost', $true)
    $chat.UpdateProviderInfo('claude', 'claude-sonnet-5-5')
    foreach ($factor in 1.0, 1.25, 1.5, 1.75, 2.0) {
        # Test processes run at 96 DPI, so the user factor stands in for Windows' 125%.
        $uiScale.GetProperty('UserFactor').SetValue($null, [single]$factor, $null)
        Attach $textPdf; Attach $docx
        $chatType.GetMethod('AddImageFromFile', $I).Invoke($chat, @([string]$png)) | Out-Null
        [System.Windows.Forms.Application]::DoEvents()
        $strip = F '_attachmentStrip'
        $cut = @()
        foreach ($chip in @($strip.Controls)) {
            foreach ($part in @($chip.Controls)) {
                if ($part.Left -lt 0 -or $part.Top -lt 0 -or $part.Right -gt $chip.ClientSize.Width -or $part.Bottom -gt $chip.ClientSize.Height) { $cut += "$($chip.Tag.FileName): $($part.GetType().Name) $($part.Bounds)" }
            }
            if ($chip.Bottom -gt $strip.MaximumSize.Height) { $cut += "$($chip.Tag.FileName): chip below the strip" }
        }
        Check ($cut.Count -eq 0) "at $([int]($factor * 100))%: the remove corner, the badge and the picture fit inside each chip$(if ($cut) { ': ' + ($cut -join '; ') })"
        # The ✕ itself, measured as WinForms draws it, fits its box; a tooltip says what it does;
        # it does not overlap the PDF badge (Studio 2026 at 125% showed a clipped "v", 211).
        $removeTips = F '_removeTips'
        $bad = @()
        foreach ($chip in @($strip.Controls)) {
            # Inside the picture (a child of it, 28 Nov), so it never sits on the picture's border.
            $picture = @($chip.Controls) | Where-Object { @($_.Controls | Where-Object { $_.Name -eq 'removeCorner' }).Count -gt 0 } | Select-Object -First 1
            $corner = if ($picture) { @($picture.Controls) | Where-Object { $_.Name -eq 'removeCorner' } | Select-Object -First 1 }
            if (-not $corner) { $bad += "$($chip.Tag.FileName): no remove corner inside the picture"; continue }
            # Like Studio's pane close button: a little margin from the border all round.
            $margin = [int][Math]::Round(2 * $factor)
            if ($corner.Top -lt $margin - 1 -or ($picture.ClientSize.Width - $corner.Right) -lt $margin - 1) { $bad += "$($chip.Tag.FileName): no margin from the border ($($corner.Bounds) in $($picture.ClientRectangle))" }
            if ($corner.Font.Bold) { $bad += "$($chip.Tag.FileName): the ✕ is bold, not thin" }
            if (-not $picture.ClientRectangle.Contains($corner.Bounds)) { $bad += "$($chip.Tag.FileName): corner $($corner.Bounds) not inside the picture's border $($picture.ClientRectangle)" }
            $cornerInChip = New-Object System.Drawing.Rectangle(($picture.Left + $corner.Left), ($picture.Top + $corner.Top), $corner.Width, $corner.Height)
            $glyph = [System.Windows.Forms.TextRenderer]::MeasureText($corner.Text, $corner.Font, [System.Drawing.Size]::Empty, [System.Windows.Forms.TextFormatFlags]::NoPadding)
            if ($glyph.Width -gt $corner.ClientSize.Width -or $glyph.Height -gt $corner.ClientSize.Height) { $bad += "$($chip.Tag.FileName): glyph $glyph in $($corner.ClientSize)" }
            if ($removeTips.GetToolTip($corner) -ne 'Remove this attachment') { $bad += "$($chip.Tag.FileName): tooltip '$($removeTips.GetToolTip($corner))'" }
            $badge = @($chip.Controls) | Where-Object { $_.Name -eq 'pdfBadge' }
            if ($badge -and $badge.Bounds.IntersectsWith($cornerInChip)) { $bad += "$($chip.Tag.FileName): the corner overlaps the badge" }
            # Small and quiet (28 Nov): 16 px at 100%, scaled; grey at rest, red under the mouse.
            $want = [int][Math]::Round(14 * $factor)
            if ([Math]::Abs($corner.Width - $want) -gt 1 -or $corner.Width -ne $corner.Height) { $bad += "$($chip.Tag.FileName): corner $($corner.Size), want about $want px" }
            if ($corner.BackColor -ne [System.Drawing.Color]::Transparent -or $corner.ForeColor.R -gt 140) { $bad += "$($chip.Tag.FileName): not a plain grey ✕ at rest ($($corner.BackColor), $($corner.ForeColor))" }
            # At rest no pixel of the corner lies on the picture's border: draw the chip with and
            # without it and compare the border's pixels.
            $w = $chip.Width; $hh = $chip.Height
            $with = New-Object System.Drawing.Bitmap($w, $hh); $chip.DrawToBitmap($with, (New-Object System.Drawing.Rectangle(0, 0, $w, $hh)))
            $corner.Visible = $false
            $without = New-Object System.Drawing.Bitmap($w, $hh); $chip.DrawToBitmap($without, (New-Object System.Drawing.Rectangle(0, 0, $w, $hh)))
            $corner.Visible = $true
            $pb = $picture.Bounds; $changed = 0
            for ($x = $pb.Left; $x -lt $pb.Right; $x++) { foreach ($y in $pb.Top, ($pb.Bottom - 1)) { if ($with.GetPixel($x, $y) -ne $without.GetPixel($x, $y)) { $changed++ } } }
            for ($y = $pb.Top; $y -lt $pb.Bottom; $y++) { foreach ($x in $pb.Left, ($pb.Right - 1)) { if ($with.GetPixel($x, $y) -ne $without.GetPixel($x, $y)) { $changed++ } } }
            $inside = 0; for ($x = $cornerInChip.Left; $x -lt $cornerInChip.Right; $x++) { for ($y = $cornerInChip.Top; $y -lt $cornerInChip.Bottom; $y++) { if ($with.GetPixel($x, $y) -ne $without.GetPixel($x, $y)) { $inside++ } } }
            $with.Dispose()
            if ($changed -gt 0) { $bad += "$($chip.Tag.FileName): $changed border pixels covered at rest" }
            if ($factor -eq 1.0 -and $chip -eq @($strip.Controls)[0]) {
                # The check itself: a solid corner moved onto the border must be caught.
                $keep = $corner.Location; $corner.BackColor = [System.Drawing.Color]::Black; $corner.Left = $picture.ClientSize.Width - $corner.Width + 4
                $bm = New-Object System.Drawing.Bitmap($w, $hh); $chip.DrawToBitmap($bm, (New-Object System.Drawing.Rectangle(0, 0, $w, $hh)))
                $caught = 0; for ($y = $pb.Top; $y -lt $pb.Bottom; $y++) { $x = $pb.Right - 1; if ($bm.GetPixel($x, $y) -ne $without.GetPixel($x, $y)) { $caught++ } }
                $bm.Dispose(); $corner.Location = $keep; $corner.BackColor = [System.Drawing.Color]::Transparent
                if ($caught -eq 0) { $bad += "the border check cannot see a corner on the border" }
            }
            $without.Dispose()
            if ($inside -eq 0) { $bad += "$($chip.Tag.FileName): the ✕ draws nothing (the pixel check would prove nothing)" }
            $onEnter = [System.Windows.Forms.Control].GetMethod('OnMouseEnter', $I); $onLeave = [System.Windows.Forms.Control].GetMethod('OnMouseLeave', $I)
            $onEnter.Invoke($corner, @([EventArgs]::Empty))
            if ($corner.BackColor -eq [System.Drawing.Color]::Transparent -or $corner.BackColor.R -lt 190 -or [Math]::Abs($corner.BackColor.R - $corner.BackColor.G) -gt 10) { $bad += "$($chip.Tag.FileName): no subtle grey highlight under the mouse ($($corner.BackColor))" }
            $glyphHover = [System.Windows.Forms.TextRenderer]::MeasureText($corner.Text, $corner.Font, [System.Drawing.Size]::Empty, [System.Windows.Forms.TextFormatFlags]::NoPadding)
            if ($glyphHover.Width -gt $corner.ClientSize.Width -or $glyphHover.Height -gt $corner.ClientSize.Height) { $bad += "$($chip.Tag.FileName): glyph under the mouse $glyphHover" }
            $onLeave.Invoke($corner, @([EventArgs]::Empty))
            if ($corner.BackColor -ne [System.Drawing.Color]::Transparent) { $bad += "$($chip.Tag.FileName): stays red after the mouse leaves" }
        }
        Check ($bad.Count -eq 0) "at $([int]($factor * 100))%: the remove corner: a whole ✕, the tooltip 'Remove this attachment', apart from the badge, about 14 px, a thin dark-grey ✕ inside the picture with a margin and its border untouched, a light grey highlight under the mouse$(if ($bad) { ': ' + ($bad -join '; ') })"
        $chatType.GetMethod('ClearAttachments', $I).Invoke($chat, @()) | Out-Null
    }
    $uiScale.GetProperty('UserFactor').SetValue($null, [single]1.0, $null)

    Attach $textPdf
    $chip = @((F '_attachmentStrip').Controls)[0]
    $badgeText = (@($chip.Controls) | Where-Object { $_.Name -eq 'pdfBadge' }).Text
    Check ($badgeText -eq "PDF $([char]0x25BE)") "the badge shows it opens a menu: '$badgeText'"
    $c = Choice 'report.pdf'
    $reportDoc = (@(F '_pendingDocuments') | Where-Object { $_.FileName -eq 'report.pdf' }).PSObject.BaseObject
    $tip = $chatType.GetMethod('PdfTip', $I).Invoke($chat, [object[]]@($reportDoc, $c.PSObject.BaseObject))
    Check ($tip.Split("`n")[0] -eq 'Click to choose: send as PDF or as text only.') "and the tooltip says so first: $($tip.Split("`n")[0])"
    $chatType.GetMethod('ClearAttachments', $I).Invoke($chat, @()) | Out-Null

    # What is still sent: the line above the box
    $stillSent = $cost.GetMethod('StillSent')
    function Still($h) { , $stillSent.Invoke($null, @(, $h)) }
    $label = F '_lblStillSent'; $box = F '_txtInput'; $panel = F '_inputPanel'
    $emptyHeight = $panel.Height
    $text = Doc 'EP.pdf' $null 'the text'; $text.FileSize = $pdfBytes.Length; $text.Pages = 3
    $h = L (Q 'Read this' @((Doc 'EP.pdf' $pdfBytes $null), (Doc 'terms.docx' $null 'Schroefdraad.')) $null) (A 'ok')
    $chat.ShowStillSent((Still $h)); [System.Windows.Forms.Application]::DoEvents()
    Check ($label.Text -eq 'Still sent with your next questions: EP.pdf as PDF (2 more), terms.docx (2 more)') "after the question: $($label.Text)"
    Check ((F '_stillSentShown') -and $label.Bottom -le $box.Top -and $panel.Height -gt $emptyHeight) "above the box, which moves down for it"
    $h.Add((Q 'Second' $null $null)); $h.Add((A 'ok'))
    $chat.ShowStillSent((Still $h))
    Check ($label.Text -match 'EP.pdf as PDF \(1 more\)') "it counts down: $($label.Text)"
    $h.Add((Q 'Third' $null $null))
    $chat.ShowStillSent((Still $h)); [System.Windows.Forms.Application]::DoEvents()
    Check (-not (F '_stillSentShown') -and $panel.Height -eq $emptyHeight -and $box.Top -lt 12) "after the third question it goes, and the box takes the space back"
    $h2 = L (Q 'Read this' @((Doc 'EP.pdf' $pdfBytes $null)) $null) (A 'ok')
    $chat.ShowStillSent((Still $h2))
    $chat.ShowStillSent((Still (L)))
    Check (-not (F '_stillSentShown')) "Clear (an empty chat) clears it"

    # The same file twice: first as PDF, then as text
    $pdfCopy = Doc 'EP.pdf' $pdfBytes $null
    $h = L (Q 'Read this' @($pdfCopy) $null) (A 'ok') (Q 'Now as text' @($text) $null)
    $out = Send $h $true
    Check ($out[0].Documents -eq $null -and $out[0].Content -match '^\[The user attached EP.pdf \(3 pages\) here too; a newer copy' -and $out[2].Content -match 'the text' -and $out[2].Documents -eq $null) "sent once, the newest copy (as text); the PDF copy gets a note"
    $chat.ShowStillSent((Still $h))
    Check ($label.Text -eq 'Still sent with your next questions: EP.pdf as text (2 more)') "and only the newest copy is listed: $($label.Text)"
    # The send is cancelled at the cost warning, or fails (an error answer): the pane has
    # already let go of PDFs no longer sent, as it does before the warning.
    $att.GetMethod('ForgetRetiredPdfBytes').Invoke($null, @(, $h))
    Check ($pdfCopy.Data.Length -eq $pdfBytes.Length -and @($h[2].Documents).Count -eq 1) "cancelled: both copies are still in the chat, the PDF with its bytes"
    $h.Add((A 'Error: the request failed'))
    $h.Add((Q 'Try again' $null $null))
    $out = Send $h $true
    Check ($out[2].Content -match 'the text' -and $out[0].Documents -eq $null) "failed: the next question still sends the newest copy, once"
    $h.RemoveAt(2)
    $out = Send $h $true
    Check (@($out[0].Documents).Count -eq 1 -and $out[0].Documents[0].Data.Length -eq $pdfBytes.Length) "without the newer copy, the older one goes again: nothing was lost"

    # A long chat: 2,000 questions with 5 documents each (10,000 documents, 4,000 messages)
    $big = L
    $pdfMsgType = $asm.GetType('Supervertaler.Trados.Core.ChatPrompt', $true)
    for ($n = 0; $n -lt 2000; $n++) {
        $docs = @(); for ($k = 0; $k -lt 5; $k++) { $d = Doc "f$n-$k.docx" $null "text $n $k"; $d.FileSize = 100 + $k; $docs += $d }
        $big.Add((Q "q$n" $docs $null)); $big.Add((A "a$n"))
    }
    $window = $pdfMsgType.GetMethod('MessageWindow').Invoke($null, [object[]]@($big, 10))
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($n = 0; $n -lt 200; $n++) { $null = Send $window $true; $still = Still $big; $chat.ShowStillSent($still) }
    $sw.Stop()
    Check ($still.Count -eq 10 -and $sw.ElapsedMilliseconds -lt 5000) "4,000 messages, 10,000 documents: 200 sends with the line updated took $($sw.ElapsedMilliseconds) ms ($([math]::Round($sw.ElapsedMilliseconds / 200.0, 2)) ms each); 10 documents listed"
    $sw.Restart(); $att.GetMethod('ForgetRetiredPdfBytes').Invoke($null, @(, $big)); $sw.Stop()
    Check ($sw.ElapsedMilliseconds -lt 1000) "and letting go of old PDFs over the whole chat: $($sw.ElapsedMilliseconds) ms"
    $chat.ShowStillSent((Still (L)))

    # ── 6 ────────────────────────────────────────────────────────────────
    $studioName = if ($Dll -match '\\Studio17\\') { 'Studio 2022' } elseif ($Dll -match '\\Studio19\\') { 'Studio 2026' } else { 'Studio 2024' }
    if ($true) {
        Write-Host "6 $studioName's binding rules: PdfPig still reads"
        $probeSrc = @"
using System; using System.IO; using System.Linq; using System.Reflection;
public static class Probe {
    public static int Main(string[] args) {
        var d = AppDomain.CurrentDomain;
        var asm = Assembly.LoadFrom(args[0]);
        var m = asm.GetType("Supervertaler.Trados.AppInitializer").GetMethod("OnAssemblyResolve", BindingFlags.NonPublic | BindingFlags.Static);
        d.AssemblyResolve += (ResolveEventHandler)Delegate.CreateDelegate(typeof(ResolveEventHandler), m);
        try {
            var r = asm.GetType("Supervertaler.Core.ChatPdfText").GetMethod("Read").Invoke(null, new object[] { File.ReadAllBytes(args[1]) });
            d.SetData("text", (string)r.GetType().GetField("Text").GetValue(r));
        } catch (Exception ex) { d.SetData("error", ex.ToString()); }
        d.SetData("memory", string.Join("; ", d.GetAssemblies().Where(a => a.GetName().Name == "System.Memory").Select(a => a.GetName().Version + " " + a.Location)));
        return 0;
    }
}
"@
        $probeExe = Join-Path $temp 'probe.exe'
        Add-Type -TypeDefinition $probeSrc -OutputAssembly $probeExe -OutputType ConsoleApplication -ReferencedAssemblies 'System.Core'
        $setup = New-Object AppDomainSetup
        $setup.ApplicationBase = $studio
        $setup.ConfigurationFile = Join-Path $studio 'SDLTradosStudio.exe.config'
        $domain = [AppDomain]::CreateDomain('StudioRules', $null, $setup)
        try {
            [void]$domain.ExecuteAssembly($probeExe, [string[]]@([string]$Dll, [string]$textPdf))
            $err = $domain.GetData('error'); $text = $domain.GetData('text'); $mem = $domain.GetData('memory')
            Check ($null -eq $err -and $text -match 'bolt is M8') "with $studioName's redirects the text still comes out$(if ($err) { ': ' + $err.Split("`n")[0] })"
            if ($studioName -eq 'Studio 2022') {
                # Studio has 4.0.1.2 and redirects only up to that: the plugin's resolver supplies its own.
                Check ($mem -match '^4\.0\.2\.0 .*\\bin\\Studio17\\' ) "PdfPig got the plugin's System.Memory 4.0.2.0, through the plugin's resolver: $mem"
            }
            else {
                # Studio has 4.0.5.0 and redirects every older request to it.
                Check ($mem -match '^4\.0\.5\.0 .*Trados Studio') "PdfPig got Studio's own System.Memory 4.0.5.0: $mem"
            }
        }
        finally { [AppDomain]::Unload($domain) }
    }
}
finally {
    foreach ($h1 in $hosts) { try { $h1.Close(); $h1.Dispose() } catch { } }
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

Check (((Snap) -join "`n") -eq ($before -join "`n")) "the real settings and API-key files are as they were"

Write-Host ""
Write-Host "$script:pass passed, $script:fail failed"
if ($script:fail -gt 0) { exit 1 }
