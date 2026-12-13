# Settings > Library: the preview says it is a preview, double-clicking it edits, and the
# top-level folders follow Batch Operations (213).
#
# A user typed into the Library's right-hand content box, found nothing happened, and took
# the prompt for locked: the box is a read-only preview and said nothing. It now has a line
# above it (PromptManagerPanel.PreviewHint), and double-clicking it opens the same editor as
# Edit. Checked with the BUILT plugin's PromptManagerPanel in a window placed off-screen
# (-9000,-9000; never on screen, no taskbar entry), against a temp data folder:
#
#   A  the hint's wording: editable prompt vs built-in prompt; no em dash
#   B  at 125% and 250% (Michael's two screens) and two window widths: the hint is shown,
#      wraps rather than being cut (its height fits its text at its width), stays inside
#      the pane, and overlaps neither the preview box nor the heading above it
#   C  the preview's MouseDoubleClick is wired to OnPreviewDoubleClick
#   D  folder order: Translate, Proofread, Revise, QuickLauncher, then other folders
#      alphabetically, then SuperMemory; System Prompt and AutoTagger first; the prompts
#      inside QuickLauncher keep their sort_order (the menu order)
#
# Two kinds of run, as in the other scaling tests:
#  - a DPI-unaware process (96 DPI) with the window scaled by s (pixels and fonts x s);
#  - a DPI-aware process at the screen's real system DPI.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\library_preview_hint_test.ps1 [-Dll <path>]
param(
    [string]$Dll,
    [string]$Root = (Join-Path $env:TEMP "sv-library-hint-test"),
    [switch]$Child,
    [switch]$DpiAware
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)

if (-not $Child) {
    if (-not $Dll) { $Dll = Join-Path $repo 'src\Supervertaler.Trados\bin\Studio19\Debug\Supervertaler.Trados.dll' }
    if (-not (Test-Path -LiteralPath $Dll)) { throw "Build first: $Dll" }
    $Dll = [IO.Path]::GetFullPath($Dll)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ($Dll -notlike '*Studio19*') { $ps = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe' }
    $total = 0; $failed = 0; $bad = $false
    foreach ($aware in @($false, $true)) {
        $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Child', '-Dll', $Dll, '-Root', $Root)
        if ($aware) { $a += '-DpiAware' }
        $out = & $ps @a 2>&1
        $out | ForEach-Object { Write-Host $_ }
        $summary = @($out | Where-Object { "$_" -match '^RESULT (\d+) (\d+)$' })
        if ($summary.Count -ne 1) { Write-Host "FAIL no result (killed? see Protection history)"; $bad = $true; continue }
        $null = "$($summary[0])" -match '^RESULT (\d+) (\d+)$'
        $total += [int]$Matches[1]; $failed += [int]$Matches[2]
    }
    Write-Host ""
    Write-Host "$total checks, $failed failed"
    if ($failed -gt 0 -or $bad) { exit 1 }
    exit 0
}

if ($DpiAware) {
    Add-Type -Namespace Native -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
    [Native.Dpi]::SetProcessDPIAware() | Out-Null
}
$studio = if ($Dll -match '\\Studio19\\') { "C:\Program Files\Trados\Trados Studio\Studio19" }
          elseif ($Dll -match '\\Studio17\\') { "C:\Program Files (x86)\Trados\Trados Studio\Studio17" }
          else { "C:\Program Files (x86)\Trados\Trados Studio\Studio18" }
$temp = Join-Path $env:TEMP ("sv-library-hint-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null
New-Item -ItemType Directory -Path $Root -Force | Out-Null

Add-Type -AssemblyName System.Windows.Forms
[void][Reflection.Assembly]::LoadFrom($Dll)
Add-Type -ReferencedAssemblies @('System.Windows.Forms', 'System.Drawing', 'System.Runtime.Serialization', $Dll) -TypeDefinition @"
using System; using System.IO; using System.Linq; using System.Text; using System.Reflection; using System.Drawing;
using System.Collections.Generic; using System.Windows.Forms;
using Supervertaler.Core; using Supervertaler.Core.Models;
using Supervertaler.Trados.Controls; using Supervertaler.Trados.Settings;

public static class LibraryHintTest {
    static string[] _dirs;
    static Assembly Resolve(object sender, ResolveEventArgs e) {
        var n = new AssemblyName(e.Name).Name;
        foreach (var d in _dirs) { var p = Path.Combine(d, n + ".dll"); if (File.Exists(p)) return Assembly.LoadFrom(p); }
        return null;
    }
    public static int Pass, Fail;
    static void Check(bool ok, string what) {
        if (ok) { Pass++; Console.WriteLine("  ok   " + what); } else { Fail++; Console.WriteLine("  FAIL " + what); }
    }
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    static T F<T>(object o, string name) { return (T)o.GetType().GetField(name, Any).GetValue(o); }

    static void ScaleFonts(Control c, float s) {
        c.Font = new Font(c.Font.FontFamily, c.Font.SizeInPoints * s, c.Font.Style);
        foreach (Control k in c.Controls) ScaleFonts(k, s);
    }
    static TreeNode FindByPath(TreeNodeCollection nodes, string filePath) {
        foreach (TreeNode n in nodes) {
            var p = n.Tag as PromptTemplate;
            if (p != null && string.Equals(p.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) return n;
            var k = FindByPath(n.Nodes, filePath); if (k != null) return k;
        }
        return null;
    }
    static Rectangle In(Control c, Control root) { return root.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)); }

    public static void Run(string temp, string[] dirs, bool aware, string root) {
        _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        SupervertalerPaths.Set(temp);
        SupervertalerPaths.SetProduct("Trados");
        var lib = new PromptLibrary();
        lib.EnsureDefaultPrompts();
        Directory.CreateDirectory(Path.Combine(PromptLibrary.PromptsFolderPath, "Acme"));
        Directory.CreateDirectory(Path.Combine(PromptLibrary.PromptsFolderPath, "Zeta"));
        File.WriteAllText(Path.Combine(PromptLibrary.PromptsFolderPath, "Acme", "Client rules.md"), "---\ntype: prompt\n---\nBe brief.\n");
        lib.Refresh();
        var shipped = lib.GetAllPrompts().First(p => p.Name == PromptLibrary.DefaultRevisePromptName);
        var mine = lib.ClonePrompt(shipped);

        Console.WriteLine("A    wording");
        var hint = typeof(PromptManagerPanel).GetMethod("PreviewHint", Any);
        var hMine = (string)hint.Invoke(null, new object[] { mine });
        var hShipped = (string)hint.Invoke(null, new object[] { shipped });
        Check(hMine.StartsWith("Preview (read-only).") && hMine.Contains("double-click") && hMine.Contains("Edit"), "editable prompt: " + hMine);
        Check(hShipped.StartsWith("Built-in prompt (read-only).") && hShipped.Contains("Clone"), "built-in prompt: " + hShipped);
        Check(!hMine.Contains("\u2014") && !hShipped.Contains("\u2014"), "no em dash");

        var g = Graphics.FromHwnd(IntPtr.Zero); var dpi = g.DpiX; g.Dispose();
        var scales = aware ? new[] { dpi / 96f } : new[] { 1.25f, 2.5f };
        Console.WriteLine((aware ? "B    real DPI " + dpi : "B    simulated scaling") );
        foreach (var s in scales) {
            foreach (var w in new[] { 760, 1100 }) {
                using (var form = new Form()) {
                    form.AutoScaleMode = AutoScaleMode.None;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-9000, -9000);
                    form.ShowInTaskbar = false;
                    form.FormBorderStyle = FormBorderStyle.None;
                    var panel = new PromptManagerPanel { Dock = DockStyle.Fill };
                    form.Controls.Add(panel);
                    panel.PopulateFromSettings(new AiSettings(), lib);
                    if (!aware) { ScaleFonts(panel, s); panel.Scale(new SizeF(s, s)); }
                    form.ClientSize = new Size((int)(w * s), (int)(620 * s));
                    form.Show(); Application.DoEvents();
                    var tv = F<TreeView>(panel, "_tvPrompts");
                    var lbl = F<Label>(panel, "_lblPreviewHint");
                    var box = F<TextBox>(panel, "_txtPromptContent");
                    var detail = F<Panel>(panel, "_panelPromptDetail");
                    foreach (var p in new[] { mine, shipped }) {
                        tv.SelectedNode = FindByPath(tv.Nodes, p.FilePath);
                        Application.DoEvents(); detail.PerformLayout(); Application.DoEvents();
                        var tag = (p == mine ? "editable" : "built-in") + " w" + w + " @" + (int)Math.Round(s * 100) + "%";
                        var lr = In(lbl, detail); var br = In(box, detail);
                        var pref = lbl.GetPreferredSize(new Size(lbl.Width, 0));
                        Check(detail.Visible && lbl.Visible && lbl.Text == (string)hint.Invoke(null, new object[] { p }), tag + ": hint shown");
                        Check(lbl.Height >= pref.Height && pref.Width <= lbl.Width + 1, tag + ": hint fits its text (" + lbl.Width + "x" + lbl.Height + ", needs " + pref.Width + "x" + pref.Height + ")");
                        Check(lr.Right <= detail.ClientSize.Width && lr.Left >= 0, tag + ": hint inside the pane");
                        Check(!Rectangle.Intersect(lr, br).IsEmpty == false && lr.Bottom <= br.Top, tag + ": hint above the preview, no overlap");
                        Check(br.Height >= (int)(80 * s), tag + ": preview keeps a usable height (" + br.Height + ")");
                        var info = detail.Controls.Cast<Control>().Where(c => c is Panel && c.Dock == DockStyle.Top).ToList();
                        Check(info.All(c => !In(c, detail).IntersectsWith(lr)), tag + ": hint clear of the heading");
                        using (var bmp = new Bitmap(detail.Width, detail.Height)) {
                            detail.DrawToBitmap(bmp, new Rectangle(Point.Empty, detail.Size));
                            bmp.Save(Path.Combine(root, (p == mine ? "editable" : "builtin") + "-w" + w + "-" + (int)Math.Round(s * 100) + (aware ? "-real" : "") + ".png"));
                        }
                    }
                    if (s == scales[0] && w == 760) {
                        Console.WriteLine("C    double-click");
                        var ev = typeof(Control).GetField("EventMouseDoubleClick", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        var list = (System.ComponentModel.EventHandlerList)typeof(System.ComponentModel.Component).GetProperty("Events", Any).GetValue(box, null);
                        var d = list[ev];
                        Check(d != null && d.GetInvocationList().Any(x => x.Method.Name == "OnPreviewDoubleClick"), "preview MouseDoubleClick opens the editor (OnPreviewDoubleClick)");

                        Console.WriteLine("D    folder order");
                        var top = tv.Nodes.Cast<TreeNode>().Select(n => n.Text.Replace("\U0001F4C1 ", "").Trim()).ToList();
                        var want = new[] { "System Prompt", "AutoTagger Instruction", "Translate", "Proofread", "Revise", "QuickLauncher", "Acme", "Zeta" };
                        Check(top.Take(want.Length).SequenceEqual(want), "top level: " + string.Join(" | ", top));
                        Check(top.Count > want.Length && top[want.Length].Contains("SuperMemory"), "SuperMemory after the folders");
                        var ql = tv.Nodes.Cast<TreeNode>().First(n => n.Tag as string == "QuickLauncher");
                        var qlDefault = ql.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag as string == "QuickLauncher/Default");
                        var shown = (qlDefault ?? ql).Nodes.Cast<TreeNode>().Select(n => n.Tag as PromptTemplate).Where(p => p != null).ToList();
                        var sorted = shown.OrderBy(p => p.SortOrder).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
                        Check(shown.Count > 1 && shown.SequenceEqual(sorted), "QuickLauncher entries keep their sort_order (" + shown.Count + ")");
                        var trNode = tv.Nodes.Cast<TreeNode>().First(n => n.Tag as string == "Translate");
                        Check(trNode.Nodes.Count > 0 && (trNode.Nodes[0].Tag as string) == "Translate/Default", "subfolders inside a folder as before");
                        var onDisk = Directory.GetDirectories(PromptLibrary.PromptsFolderPath).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                        Check(onDisk.SequenceEqual(new[] { "Acme", "Proofread", "QuickLauncher", "Revise", "Translate", "Zeta" }, StringComparer.OrdinalIgnoreCase), "nothing on disk renamed or moved: " + string.Join(", ", onDisk));
                    }
                    form.Hide();
                }
            }
        }
    }
}
"@
try { [LibraryHintTest]::Run($temp, @((Split-Path $Dll), $studio), [bool]$DpiAware, $Root) }
catch { Write-Host "  FAIL exception: $($_.Exception.ToString())"; [LibraryHintTest]::Fail++ }
finally { Remove-Item -Recurse -Force -LiteralPath $temp -ErrorAction SilentlyContinue }
Write-Host "RESULT $([LibraryHintTest]::Pass + [LibraryHintTest]::Fail) $([LibraryHintTest]::Fail)"
