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
#   C  a real double-click in the preview (WM_LBUTTONDOWN/UP/DBLCLK/UP posted to the box's
#      message loop) opens the editor, for your own prompt and a built-in one; the
#      preview's right-click menu (Edit, Clone for a built-in prompt, Copy) and its Edit
#      and Clone work; the hint names only what works. The editor's window is never
#      created: a CBT hook refuses it and records that the open path got there
#   D  folder order: Translate, Proofread, Revise, QuickLauncher, then other folders
#      alphabetically, then SuperMemory; System Prompt and AutoTagger first; the prompts
#      inside QuickLauncher keep their sort_order (the menu order)
#   E  every kind of node the detail pane renders (System Prompt, AutoTagger, a folder,
#      a built-in prompt, your own prompt with a long name and a long description, a
#      QuickLauncher entry with its shortcut row, SuperMemory, a bank, a bank file,
#      figures.md with its reference-images row, the reference folder), at 100%, 125%
#      and 250% and two widths: no text cut off (each label at least as tall as its text
#      needs at its width, none wider than it), no two controls overlapping, everything
#      inside the pane, the content box below the header with a usable height. Before
#      213 the header was a fixed-height panel with labels at pixel positions: at 250%
#      the name was cut off and the lines lay on top of each other.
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
    // F  (214) the Library toolbar: every button whole and inside the toolbar, none on top
    // of another, each as big as its text. Until 214 the buttons were placed by hand from
    // the right edge in a 46-pixel row: cut off at 250%, pushed off the left edge when narrow.
    static void ToolbarFits(Control panel, string tag) {
        var bar = (Panel)F<Control>(panel, "_shell").GetType().GetProperty("Toolbar").GetValue(F<Control>(panel, "_shell"), null);
        var buttons = bar.Controls.OfType<Button>().Where(b => b.Visible).ToList();
        bool inside = true, whole = true, apart = true;
        foreach (var b in buttons) {
            if (b.Left < 0 || b.Top < 0 || b.Right > bar.ClientSize.Width || b.Bottom > bar.ClientSize.Height) inside = false;
            var need = b.GetPreferredSize(Size.Empty);
            if (b.Width + 1 < need.Width || b.Height + 1 < need.Height) whole = false;
            foreach (var o in buttons) if (o != b && b.Bounds.IntersectsWith(o.Bounds)) apart = false;
        }
        Check(buttons.Count == 8, "toolbar " + tag + ": all 8 buttons shown (" + buttons.Count + ")");
        Check(inside, "toolbar " + tag + ": every button inside the toolbar (" + bar.ClientSize.Width + "x" + bar.ClientSize.Height + ")");
        Check(whole, "toolbar " + tag + ": every button as big as its text");
        Check(apart, "toolbar " + tag + ": no button on top of another");
    }

    static Rectangle In(Control c, Control root) { return root.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)); }

    static string KindOf(TreeNode n) {
        var t = n.Tag;
        if (t is string) {
            var k = (string)t;
            if (k == "__SYSTEM_PROMPT__") return "system";
            if (k == "__AUTOTAGGER__") return "autotagger";
            return k.Contains("/") ? null : "folder";
        }
        var p = t as PromptTemplate;
        if (p != null) {
            if (p.Name.StartsWith("A rather long")) return "long-prompt";
            if (p.IsDefault) return p.IsQuickLauncher ? "builtin-quicklauncher" : "builtin-prompt";
            return null;
        }
        if (t != null && t.GetType().Name == "BankNode") {
            var kind = t.GetType().GetField("Kind").GetValue(t).ToString();
            var fp = (string)t.GetType().GetField("FilePath").GetValue(t) ?? "";
            if (kind == "File") return Path.GetFileName(fp) == "figures.md" ? "bank-figures" : (fp.Contains("reference") ? null : "bank-file");
            return "bank-" + kind.ToLowerInvariant();
        }
        return null;
    }
    static void Leaves(Control c, List<Control> into) {
        foreach (Control k in c.Controls) {
            if (!k.Visible) continue;
            if (k is Label || k is ButtonBase || k is TextBoxBase || k is ComboBox) into.Add(k);
            else Leaves(k, into);
        }
    }
    static readonly string[] AllKinds = { "system", "autotagger", "folder", "builtin-prompt", "builtin-quicklauncher", "long-prompt",
                                          "bank-root", "bank-bank", "bank-file", "bank-figures", "bank-referencefolder" };

    static void Sweep(PromptManagerPanel panel, TreeView tv, float s, int w, bool aware, string root) {
        var found = new List<KeyValuePair<string, TreeNode>>();
        var seen = new HashSet<string>();
        Action<TreeNodeCollection> walk = null;
        walk = nodes => { foreach (TreeNode n in nodes) { var k = KindOf(n); if (k != null && seen.Add(k)) found.Add(new KeyValuePair<string, TreeNode>(k, n)); walk(n.Nodes); } };
        walk(tv.Nodes);
        var pct = (int)Math.Round(s * 100);
        Check(AllKinds.All(seen.Contains), "w" + w + " @" + pct + "%: every node kind found (" + string.Join(", ", AllKinds.Where(k => !seen.Contains(k))) + " missing)");
        var host = F<Panel>(panel, "_rightPanel");
        var tol = 1;
        foreach (var kv in found) {
            tv.SelectedNode = kv.Value;
            Application.DoEvents();
            var det = host.Controls.Cast<Control>().FirstOrDefault(c => c.Visible);
            var tag = kv.Key + " w" + w + " @" + pct + "%" + (aware ? " real" : "");
            if (det == null) { Check(false, tag + ": a detail view is shown"); continue; }
            det.PerformLayout(); Application.DoEvents();
            var leaves = new List<Control>(); Leaves(det, leaves);
            var bad = new List<string>();
            foreach (var c in leaves) {
                var r = In(c, det);
                if (r.Left < -tol || r.Top < -tol || r.Right > det.ClientSize.Width + tol || r.Bottom > det.ClientSize.Height + tol)
                    bad.Add("outside: " + c.GetType().Name + " '" + Short(c.Text) + "' " + r);
                var lbl = c as Label;
                if (lbl != null && lbl.Height > 3 && !string.IsNullOrEmpty(lbl.Text)) {
                    var pref = lbl.GetPreferredSize(new Size(lbl.Width, 0));
                    if (lbl.Height + tol < pref.Height || pref.Width > lbl.Width + tol)
                        bad.Add("cut: '" + Short(lbl.Text) + "' " + lbl.Size + " needs " + pref);
                }
            }
            for (int i = 0; i < leaves.Count; i++)
                for (int j = i + 1; j < leaves.Count; j++) {
                    var x = Rectangle.Intersect(In(leaves[i], det), In(leaves[j], det));
                    if (x.Width > tol && x.Height > tol)
                        bad.Add("overlap: '" + Short(leaves[i].Text) + "' / '" + Short(leaves[j].Text) + "' " + x);
                }
            var boxes = leaves.Where(c => (c is TextBoxBase) && ((TextBoxBase)c).Multiline).ToList();
            Check(bad.Count == 0, tag + ": nothing cut off, overlapping or outside" + (bad.Count == 0 ? "" : " -> " + string.Join(" | ", bad.Take(4))));
            if (boxes.Count > 0) {
                var top = boxes.Min(b => In(b, det).Top);
                var labelsAbove = leaves.Where(c => c is Label && ((Label)c).Height > 3 && In(c, det).Top < top).ToList();
                Check(boxes.Max(b => b.Height) >= (int)(60 * s) && boxes.All(b => b.Height >= (int)(40 * s)), tag + ": content boxes keep a usable height (" + string.Join(",", boxes.Select(b => b.Height)) + ")");
                Check(labelsAbove.All(l => In(l, det).Bottom <= top + tol), tag + ": header lines end above the content box");
            }
            using (var bmp = new Bitmap(det.Width, det.Height)) {
                det.DrawToBitmap(bmp, new Rectangle(Point.Empty, det.Size));
                bmp.Save(Path.Combine(root, "E-" + kv.Key + "-w" + w + "-" + pct + (aware ? "-real" : "") + ".png"));
            }
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    static void AllText(Control c, StringBuilder sb) { foreach (Control k in c.Controls) { if (k is TextBoxBase) sb.Append(k.Text).Append(" | "); AllText(k, sb); } }
    // Runs the action and says whether it got as far as opening the prompt editor.
    // The editor's window is never created: a CBT hook on this thread refuses the
    // top-level window titled "Edit Prompt..." and records it, so nothing appears on
    // screen (a CenterParent dialogue is pulled back onto the screen otherwise).
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct CREATESTRUCT { public IntPtr lpCreateParams, hInstance, hMenu, hwndParent; public int cy, cx, y, x, style; public IntPtr lpszName, lpszClass; public int exStyle; }
    static bool _blocked; static string _unexpected;
    static bool _threadHooked;
    static bool OpensEditor(Action act) {
        if (!_threadHooked) {
            _threadHooked = true;
            Application.ThreadException += (s, e) => { if (!(e.Exception is System.ComponentModel.Win32Exception) || !_blocked) _unexpected = e.Exception.ToString(); };
        }
        _blocked = false; _unexpected = null;
        HookProc proc = (code, w, l) => {
            if (code == 3 && !_blocked) {                       // HCBT_CREATEWND
                var cs = (CREATESTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(System.Runtime.InteropServices.Marshal.ReadIntPtr(l), typeof(CREATESTRUCT));
                var name = cs.lpszName == IntPtr.Zero ? null : System.Runtime.InteropServices.Marshal.PtrToStringUni(cs.lpszName);
                if ((cs.style & 0x40000000) == 0 && name != null && name.StartsWith("Edit Prompt")) { _blocked = true; return (IntPtr)1; }
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        };
        var hook = SetWindowsHookEx(5, proc, IntPtr.Zero, GetCurrentThreadId());
        if (hook == IntPtr.Zero) { Check(false, "CBT hook could not be set: step skipped, so no editor opens on screen"); return false; }
        // Backstop: should an editor ever get past the hook, close it at once rather
        // than leave a modal dialogue waiting on the screen.
        var backstop = new Timer { Interval = 10 };
        backstop.Tick += (s, e) => { foreach (var f in Application.OpenForms.Cast<Form>().Where(x => x.GetType().Name == "PromptEditorDialog").ToList()) { _unexpected = "an editor window was created despite the hook"; f.DialogResult = DialogResult.Cancel; f.Close(); } };
        backstop.Start();
        try {
            try { act(); } catch (System.ComponentModel.Win32Exception) { if (!_blocked) throw; }
            var until = DateTime.UtcNow.AddSeconds(2);
            while (!_blocked && DateTime.UtcNow < until) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
            Application.DoEvents();
        } finally { backstop.Stop(); backstop.Dispose(); UnhookWindowsHookEx(hook); GC.KeepAlive(proc); }
        if (_unexpected != null) Check(false, "unexpected exception: " + _unexpected);
        return _blocked;
    }
    static string Short(string t) { t = (t ?? "").Replace("\r", " ").Replace("\n", " "); return t.Length > 30 ? t.Substring(0, 30) + "..." : t; }

    public static void Run(string temp, string[] dirs, bool aware, string root) {
        _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        SupervertalerPaths.Set(temp);
        SupervertalerPaths.SetProduct("Trados");
        var lib = new PromptLibrary();
        lib.EnsureDefaultPrompts();
        Directory.CreateDirectory(Path.Combine(PromptLibrary.PromptsFolderPath, "Acme"));
        Directory.CreateDirectory(Path.Combine(PromptLibrary.PromptsFolderPath, "Zeta"));
        File.WriteAllText(Path.Combine(PromptLibrary.PromptsFolderPath, "Acme", "Client rules.md"), "---\ntype: prompt\n---\nBe brief.\n");
        File.WriteAllText(Path.Combine(PromptLibrary.PromptsFolderPath, "Translate", "A rather long prompt name for a client with long rules.md"),
            "---\ntype: prompt\ndescription: \"A long description that has to wrap onto several lines in a narrow pane: house style for the client's patents, with the terminology list, the units and the register to use, and what to leave alone.\"\n---\nBe brief.\n");
        var bank = Path.Combine(SupervertalerPaths.Root, "memory-banks", "acme-test");
        Directory.CreateDirectory(Path.Combine(bank, "reference"));
        File.WriteAllText(Path.Combine(bank, "terminology.md"), "# Terminology\n\n| a | b |\n|---|---|\n| x | y |\n");
        File.WriteAllText(Path.Combine(bank, "figures.md"), "# Figures\n\nFigure 1 shows the front.\n");
        File.WriteAllText(Path.Combine(bank, "reference", "note.md"), "A note.\n");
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
        var scales = aware ? new[] { dpi / 96f } : new[] { 1f, 1.25f, 2.5f };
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
                        var nameR = In(F<Label>(panel, "_lblPromptName"), detail);
                        Check(nameR.Top >= 0 && nameR.Bottom <= lr.Top, tag + ": hint below the prompt's name");
                        using (var bmp = new Bitmap(detail.Width, detail.Height)) {
                            detail.DrawToBitmap(bmp, new Rectangle(Point.Empty, detail.Size));
                            bmp.Save(Path.Combine(root, (p == mine ? "editable" : "builtin") + "-w" + w + "-" + (int)Math.Round(s * 100) + (aware ? "-real" : "") + ".png"));
                        }
                    }
                    Sweep(panel, tv, s, w, aware, root);
                    ToolbarFits(panel, "w" + w + " @" + (int)Math.Round(s * 100) + "%" + (aware ? " real" : ""));
                    // A narrow tree pane: the buttons wrap onto a second row rather than leave it.
                    var split = F<SplitContainer>(F<Control>(panel, "_shell"), "_splitter");
                    split.SplitterDistance = (int)(200 * s); Application.DoEvents(); panel.PerformLayout(); Application.DoEvents();
                    ToolbarFits(panel, "narrow pane w" + w + " @" + (int)Math.Round(s * 100) + "%" + (aware ? " real" : ""));
                    if (s == scales[0] && w == 760) {
                        Console.WriteLine("C    double-click and right-click in the preview");
                        foreach (var p in new[] { mine, shipped }) {
                            tv.SelectedNode = FindByPath(tv.Nodes, p.FilePath); Application.DoEvents();
                            var who = p == mine ? "editable" : "built-in";
                            var opened = OpensEditor(() => {
                                // A real double-click, as Windows delivers it: down, up, dblclk, up,
                                // posted through the control's own message loop.
                                var at = (IntPtr)((20 << 16) | 20);
                                PostMessage(box.Handle, 0x201, (IntPtr)1, at); PostMessage(box.Handle, 0x202, IntPtr.Zero, at);
                                PostMessage(box.Handle, 0x203, (IntPtr)1, at); PostMessage(box.Handle, 0x202, IntPtr.Zero, at);
                            });
                            Check(opened, who + ": a real double-click in the preview opens the editor");
                            var menu = box.ContextMenuStrip;
                            Check(menu != null, who + ": the preview has a right-click menu");
                            if (menu != null) {
                                menu.Show(box, new Point(5, 5)); Application.DoEvents();
                                var shownItems = menu.Items.Cast<ToolStripItem>().Where(i => i.Visible && !(i is ToolStripSeparator)).Select(i => i.Text).ToList();
                                menu.Close(); Application.DoEvents();
                                var wantItems = p == mine ? new[] { "Edit", "Copy" } : new[] { "Edit", "Clone", "Copy" };
                                Check(shownItems.SequenceEqual(wantItems), who + ": right-click menu shows " + string.Join(", ", shownItems));
                                var edit = menu.Items.Cast<ToolStripItem>().First(i => i.Text == "Edit");
                                Check(OpensEditor(() => edit.PerformClick()), who + ": its Edit opens the editor");
                            }
                            var h = (string)hint.Invoke(null, new object[] { p });
                            Check(p == mine ? (h.Contains("double-click it") && h.Contains("right-click")) : (h.Contains("right-click") && h.Contains("Clone")), who + ": the hint names what works: " + h);
                        }
                        // Clone from the preview's menu makes the copy, like the list's Clone.
                        tv.SelectedNode = FindByPath(tv.Nodes, shipped.FilePath); Application.DoEvents();
                        var before = Directory.GetFiles(PromptLibrary.PromptsFolderPath, "*.md", SearchOption.AllDirectories).Length;
                        box.ContextMenuStrip.Items.Cast<ToolStripItem>().First(i => i.Text == "Clone").PerformClick(); Application.DoEvents();
                        var after = Directory.GetFiles(PromptLibrary.PromptsFolderPath, "*.md", SearchOption.AllDirectories).Length;
                        var sel = tv.SelectedNode == null ? null : tv.SelectedNode.Tag as PromptTemplate;
                        Check(after == before + 1 && sel != null && !sel.IsDefault && sel.Name.Contains("(3)"), "built-in: the preview's Clone makes an editable copy and selects it (" + (sel == null ? "none" : sel.Name) + ")");
                        if (sel != null && !sel.IsDefault) { File.Delete(sel.FilePath); lib.Refresh(); panel.PopulateFromSettings(new AiSettings(), lib); Application.DoEvents(); }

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
        // Last: built before the panels, it changed their layout in this test process.
        Console.WriteLine("G    the name dialogue (Create new memory bank, Rename memory bank, New Folder)");
        var ndT = typeof(PromptManagerPanel).Assembly.GetType("Supervertaler.Trados.Controls.NameDialog", true);
        using (var nd = (Form)Activator.CreateInstance(ndT, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { "Create new memory bank", "Short name.", "", "Create", true }, null)) {
            var ndTxt = F<TextBox>(nd, "_txtName"); var ndPrev = F<Label>(nd, "_lblPreview"); var ndOk = F<Button>(nd, "_btnOk");
            Check(!ndOk.Enabled && ndPrev.Text == "Folder name: \u2013", "empty: Create greyed out, no folder name");
            ndTxt.Text = "Acme Legal 2026";
            Check(ndOk.Enabled && ndPrev.Text == "Folder name: acme-legal-2026", "typed: the folder name it will get (" + ndPrev.Text + ")");
            Check(nd.AcceptButton == ndOk && nd.CancelButton != null, "Enter creates, Esc cancels");
        }
        using (var nd = (Form)Activator.CreateInstance(ndT, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { "New Folder", "Folder name:", "", "OK", false }, null)) {
            var ndTxt = F<TextBox>(nd, "_txtName"); var ndOk = F<Button>(nd, "_btnOk");
            Check(!ndOk.Enabled, "New Folder: OK greyed out while empty");
            ndTxt.Text = "Client work";
            Check(ndOk.Enabled && !F<Label>(nd, "_lblPreview").IsHandleCreated && F<Label>(nd, "_lblPreview").Parent == null, "New Folder: OK once named, no bank folder line");
        }

    }
}
"@
try { [LibraryHintTest]::Run($temp, @((Split-Path $Dll), $studio), [bool]$DpiAware, $Root) }
catch { Write-Host "  FAIL exception: $($_.Exception.ToString())"; [LibraryHintTest]::Fail++ }
finally { Remove-Item -Recurse -Force -LiteralPath $temp -ErrorAction SilentlyContinue }
Write-Host "RESULT $([LibraryHintTest]::Pass + [LibraryHintTest]::Fail) $([LibraryHintTest]::Fail)"
