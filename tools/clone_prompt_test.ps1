# Clone makes an editable copy (213, found live-testing Revise: the Default Revise
# Prompt has to be edited before Revise does anything, and its clone opened locked).
#
# Until 213 Clone copied the file verbatim, "default: true" included, so the copy was
# as locked in the Prompt Editor as the shipped prompt. Now core's
# PromptLibrary.ClonePrompt drops the shipped-only keys and moves a copy of a prompt in
# a Default folder one folder up (Revise/Default -> Revise), and Refresh no longer takes
# "default: true" alone as the mark of a shipped prompt: it needs a shipped prompt's
# name too, so copies made before 213 open editable without anyone touching them.
# Checked against the built plugin DLL, outside Studio, with the real PromptLibrary,
# PromptEditorDialog (built, never shown) and PromptManagerPanel's Clone handler:
#
#   A  a clone of each default kind (Translate, Proofread, Revise, QuickLauncher, a
#      transform): one folder up, "Name (2)", no default key, category moved along,
#      other keys kept, unlocked in the editor
#   B  the shipped prompts stay locked and stay the modes' defaults (BatchPromptChoice)
#   C  a clone already on disk in Revise/Default with "default: true" removed by hand
#   D  a clone made before 213, "default: true" still in it: editable now, and saving
#      it writes no default key
#   E  a clone of a clone: "Name (3)", not "Name (2) (2)"
#   F  CRLF + BOM and LF without BOM: each copy keeps its own, body byte-identical
#   G  failure: no free name up to (99) -> null and nothing written; a missing file ->
#      null; a file without front matter is copied as it is
#   H  the panel's Clone (by reflection, never shown): selects the new copy
#   I  EnsureDefaultPrompts afterwards leaves the clones alone and the defaults locked
#   J  (fresh data folder) a shipped file edited in a text editor: the Library shows and
#      runs the file's text, not the built-in definition, and nothing writes it back
#   K  Michael's layout: an untagged "Default Revise Prompt (2).md" in Revise/Default
#      beside the tagged shipped file. App-tag sync leaves it alone, a new clone gets a
#      name no prompt has (no second "(2)" in the Revise list), and its first save
#      gives it the [Trados] marker in the same folder
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\clone_prompt_test.ps1
#   ... -Dll <path to Supervertaler.Trados.dll>   (default: this repo's build)
# 32-bit builds (Studio 2024 / 2022) need the 32-bit PowerShell:
#   C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\clone_prompt_test.ps1 -Dll <...\bin\Studio18\Debug\Supervertaler.Trados.dll>
#
# Everything is written under a data folder in %TEMP% (SupervertalerPaths.Set), deleted
# afterwards; the real prompt libraries and settings are checked unchanged at the end.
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

# Real files that must not change.
$real = @()
$cfg = Join-Path $env:APPDATA "Supervertaler\config.json"
$real += $cfg
if (Test-Path -LiteralPath $cfg) {
    try {
        $dataDir = (Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json).user_data_path
        if ($dataDir) {
            $real += (Join-Path $dataDir "trados\settings\settings.json")
            $real += (Join-Path $dataDir "prompt_library_Trados\Revise\Default")
            $real += (Join-Path $dataDir "prompt_library_Trados\Translate\Default")
            $real += (Join-Path $dataDir "prompt_library_Trados\QuickLauncher\Default")
        }
    } catch { }
}
function Snap($paths) { $paths | ForEach-Object { if (Test-Path -LiteralPath $_) { $i = Get-Item -LiteralPath $_; if ($i.PSIsContainer) { "$_|" + ((Get-ChildItem -LiteralPath $_ | ForEach-Object { "$($_.Name):$($_.LastWriteTimeUtc.Ticks)" }) -join ',') } else { "$_|$($i.LastWriteTimeUtc.Ticks)|$($i.Length)" } } else { "$_|absent" } } }
$before = Snap $real

$temp = Join-Path $env:TEMP ("sv-clone-prompt-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $temp | Out-Null

Add-Type -AssemblyName System.Windows.Forms
[void][Reflection.Assembly]::LoadFrom($Dll)
Add-Type -ReferencedAssemblies @('System.Windows.Forms', 'System.Drawing', 'System.Runtime.Serialization', $Dll) -TypeDefinition @"
using System; using System.IO; using System.Linq; using System.Text; using System.Reflection; using System.Collections.Generic; using System.Windows.Forms;
using Supervertaler.Core; using Supervertaler.Core.Models;
using Supervertaler.Trados.Controls; using Supervertaler.Trados.Settings;

public static class ClonePromptTest {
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

    static string Lib { get { return PromptLibrary.PromptsFolderPath; } }
    static PromptTemplate Find(PromptLibrary lib, string rel) {
        return lib.GetAllPrompts().FirstOrDefault(p => string.Equals(p.RelativePath, rel, StringComparison.OrdinalIgnoreCase));
    }
    static PromptTemplate ByName(PromptLibrary lib, string name) {
        return lib.GetAllPrompts().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    // The editor's lock, read from the dialog itself (constructed, never shown).
    static bool EditorLocked(PromptTemplate p) {
        using (var dlg = new PromptEditorDialog(p)) {
            var content = (TextBox)typeof(PromptEditorDialog).GetField("_txtContent", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(dlg);
            var name = (TextBox)typeof(PromptEditorDialog).GetField("_txtName", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(dlg);
            return content.ReadOnly || name.ReadOnly || dlg.Text.Contains("built-in");
        }
    }
    static string FrontMatter(string text) {
        var t = text.TrimStart((char)0xFEFF);
        var i = t.IndexOf("---", 3, StringComparison.Ordinal);
        return i > 0 ? t.Substring(0, i) : "";
    }
    static string Body(string text) {
        var t = text.TrimStart((char)0xFEFF);
        var i = t.IndexOf("---", 3, StringComparison.Ordinal);
        return i > 0 ? t.Substring(i + 3) : t;
    }
    static bool IsCopyName(string n) { return System.Text.RegularExpressions.Regex.IsMatch(n, @"\(\d+\)$"); }
    static bool HasBom(string path) { var b = File.ReadAllBytes(path); return b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF; }
    static string Raw(string path) { return Encoding.UTF8.GetString(File.ReadAllBytes(path)); }
    static bool MixedEndings(string s) { var lf = s.Replace("\r\n", "").Contains("\n"); return s.Contains("\r\n") && lf; }

    static Type Choice;
    static string DefaultPath(List<PromptTemplate> prompts, Supervertaler.Trados.Models.BatchMode mode) {
        return (string)Choice.GetMethod("DefaultPath").Invoke(null, new object[] { prompts, mode });
    }

    public static void Run(string temp, string[] dirs) {
        _dirs = dirs; AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        SupervertalerPaths.Set(temp);
        SupervertalerPaths.SetProduct("Trados");
        Check(Lib.StartsWith(temp, StringComparison.OrdinalIgnoreCase), "prompt library is under the temp folder: " + Lib);
        Choice = typeof(PromptManagerPanel).Assembly.GetType("Supervertaler.Trados.Core.BatchPromptChoice", true);

        var lib = new PromptLibrary();
        lib.EnsureDefaultPrompts();
        lib.Refresh();

        Console.WriteLine("A/B  a clone of each default kind; the shipped prompts stay locked");
        var kinds = new[] {
            new { Name = "Default Translation Prompt", Parent = "Translate" },
            new { Name = "Default Proofreading Prompt", Parent = "Proofread" },
            new { Name = PromptLibrary.DefaultRevisePromptName, Parent = "Revise" },
            new { Name = "Define", Parent = "QuickLauncher" },
            new { Name = "Strip U+2028", Parent = null as string },
        };
        foreach (var k in kinds) {
            var src = ByName(lib, k.Name);
            Check(src != null && src.IsDefault, k.Name + ": shipped prompt found, IsDefault");
            if (src == null) continue;
            var srcBytes = File.ReadAllBytes(src.FilePath);
            var srcText = Raw(src.FilePath);
            var srcRelDir = Path.GetDirectoryName(src.RelativePath).Replace('\\', '/');
            var parent = k.Parent ?? string.Join("/", srcRelDir.Split('/').Where(s => s != "Default"));

            var clone = lib.ClonePrompt(src);
            Check(clone != null, k.Name + ": clone returned");
            if (clone == null) continue;
            var cloneRelDir = Path.GetDirectoryName(clone.RelativePath).Replace('\\', '/');
            Check(clone.Name == k.Name + " (2)", k.Name + ": named \"" + clone.Name + "\"");
            Check(cloneRelDir == parent, k.Name + ": filed in " + cloneRelDir + " (want " + parent + ")");
            Check(!clone.IsDefault && !clone.IsReadOnly, k.Name + ": clone is not default, not read-only");
            Check(!EditorLocked(clone), k.Name + ": clone opens unlocked in the Prompt Editor");
            var text = Raw(clone.FilePath);
            var fm = FrontMatter(text);
            Check(!fm.Contains("default:") && !fm.Contains("built_in:") && !fm.Contains("read_only:"), k.Name + ": no shipped-only key in the copy");
            var srcCat = FrontMatter(srcText).Contains("category:");
            Check(!srcCat || fm.Contains("category: \"" + parent + "\""), k.Name + ": category follows the folder");
            Check(clone.Category == parent, k.Name + ": loads with category " + clone.Category);
            Check(clone.IsQuickLauncher == src.IsQuickLauncher && clone.IsTransform == src.IsTransform && clone.App == src.App,
                  k.Name + ": QuickLauncher/transform/app as the original");
            Check(Body(text) == Body(srcText), k.Name + ": body byte-identical");
            Check(HasBom(clone.FilePath) == HasBom(src.FilePath) && !MixedEndings(text), k.Name + ": BOM and line endings as the original");
            Check(Path.GetFileName(clone.FilePath).EndsWith(PromptLibrary.AppTag(src.App) + ".md"), k.Name + ": filename carries the app marker (" + Path.GetFileName(clone.FilePath) + ")");

            var srcAfter = Find(lib, src.RelativePath);
            Check(srcAfter != null && srcAfter.IsDefault && EditorLocked(srcAfter), k.Name + ": shipped prompt still default and locked");
            Check(File.ReadAllBytes(src.FilePath).SequenceEqual(srcBytes), k.Name + ": shipped file untouched");
        }
        var all = lib.GetAllPrompts();
        foreach (var m in new[] { Supervertaler.Trados.Models.BatchMode.Translate, Supervertaler.Trados.Models.BatchMode.Proofread, Supervertaler.Trados.Models.BatchMode.Revise }) {
            var dp = DefaultPath(all, m) ?? "";
            Check(dp.Contains("\\Default\\") && !dp.Contains("(2)"), m + ": the mode's default is still the shipped copy (" + dp + ")");
        }

        Console.WriteLine("C    a clone on disk in Revise/Default, default: true removed by hand");
        var reviseDefault = Path.Combine(Lib, "Revise", "Default");
        var michael = Path.Combine(reviseDefault, "Default Revise Prompt (2).md");
        var michaelText = "---\r\ntype: prompt\r\nname: \"Default Revise Prompt (2)\"\r\ndescription: \"Template for a Revise run\"\r\ncategory: \"Revise/Default\"\r\napp: \"trados\"\r\n---\r\n\r\n# The change to make\r\n\r\nDescribe the change here.\r\n";
        File.WriteAllText(michael, michaelText, new UTF8Encoding(false));
        lib.Refresh();
        var m1 = Find(lib, Path.Combine("Revise", "Default", "Default Revise Prompt (2).md"));
        Check(m1 != null && !m1.IsDefault && !EditorLocked(m1), "hand-edited clone: editable");
        Check(Raw(michael) == michaelText, "hand-edited clone: file not touched by loading");
        File.Delete(michael);

        Console.WriteLine("D    a clone made before 213, default: true still in it");
        var old = Path.Combine(reviseDefault, "Default Revise Prompt (2).md");
        File.WriteAllText(old, michaelText.Replace("app: \"trados\"\r\n", "app: \"trados\"\r\ndefault: true\r\n"), new UTF8Encoding(false));
        lib.Refresh();
        var o1 = Find(lib, Path.Combine("Revise", "Default", "Default Revise Prompt (2).md"));
        Check(o1 != null && !o1.IsDefault && !EditorLocked(o1), "pre-213 clone: editable without being touched");
        var dpRevise = DefaultPath(lib.GetAllPrompts(), Supervertaler.Trados.Models.BatchMode.Revise) ?? "";
        Check(dpRevise.EndsWith("Default Revise Prompt [Trados].md"), "pre-213 clone: not taken for the shipped Revise prompt (" + dpRevise + ")");
        o1.Content = o1.Content.Replace("Describe the change here.", "Use vous, not tu.");
        lib.SavePrompt(o1);
        var o2 = lib.GetAllPrompts().FirstOrDefault(p => p.Name == "Default Revise Prompt (2)" && Path.GetDirectoryName(p.RelativePath) == Path.Combine("Revise", "Default"));
        Check(o2 != null && !FrontMatter(Raw(o2.FilePath)).Contains("default:"), "pre-213 clone: saving writes no default key (" + (o2 == null ? "?" : o2.RelativePath) + ")");
        Check(o2 != null && !o2.IsDefault && o2.Content.Contains("vous"), "pre-213 clone: saved edit loads back, still editable");
        if (o2 != null) File.Delete(o2.FilePath);
        lib.Refresh();

        Console.WriteLine("E    a clone of a clone");
        var c2 = Find(lib, Path.Combine("Revise", "Default Revise Prompt (2) [Trados].md"));
        Check(c2 != null, "Revise clone from A is there");
        if (c2 != null) {
            var c3 = lib.ClonePrompt(c2);
            Check(c3 != null && c3.Name == "Default Revise Prompt (3)", "clone of \"(2)\" is \"" + (c3 == null ? "null" : c3.Name) + "\"");
            Check(c3 != null && Path.GetDirectoryName(c3.RelativePath) == "Revise" && !c3.IsDefault && !EditorLocked(c3), "clone of a clone: same folder, editable");
            Check(c3 != null && Body(Raw(c3.FilePath)) == Body(Raw(c2.FilePath)), "clone of a clone: body identical");
        }

        Console.WriteLine("F    CRLF + BOM and LF without BOM");
        var lfPath = Path.Combine(Lib, "Translate", "My LF prompt.md");
        var lfText = "---\ntype: prompt\ndescription: \"lf\"\ncategory: \"Translate\"\ncustom_key: kept\n---\n\nLine one\nLine two\n";
        File.WriteAllText(lfPath, lfText, new UTF8Encoding(false));
        var crPath = Path.Combine(Lib, "Translate", "My CRLF prompt.md");
        var crText = lfText.Replace("\n", "\r\n").Replace("\"lf\"", "\"crlf\"");
        File.WriteAllText(crPath, crText, new UTF8Encoding(true));
        lib.Refresh();
        foreach (var pair in new[] { new { P = lfPath, T = lfText, Bom = false, Nl = "\n" }, new { P = crPath, T = crText, Bom = true, Nl = "\r\n" } }) {
            var src = lib.GetAllPrompts().First(p => string.Equals(p.FilePath, pair.P, StringComparison.OrdinalIgnoreCase));
            var c = lib.ClonePrompt(src);
            var t = Raw(c.FilePath);
            var label = pair.Bom ? "CRLF+BOM" : "LF";
            Check(HasBom(c.FilePath) == pair.Bom, label + ": BOM kept as it was");
            Check(!MixedEndings(t) && (pair.Nl == "\n" ? !t.Contains("\r") : t.Contains("\r\n")), label + ": line endings kept");
            Check(t.TrimStart((char)0xFEFF) == pair.T.TrimStart((char)0xFEFF), label + ": a user prompt's copy is byte-for-byte the original (no shipped keys, same folder)");
            Check(Path.GetDirectoryName(c.RelativePath) == "Translate" && !c.IsDefault && !EditorLocked(c), label + ": same folder, editable");
        }
        // Mixed: CRLF front matter with default: true, LF body (how a shipped prompt
        // looks when its C# source has LF line endings).
        var mixDir = Path.Combine(Lib, "Translate", "Default");
        var mixPath = Path.Combine(mixDir, "Default Translation Prompt.md");
        var mixOrig = File.ReadAllBytes(mixPath);
        var mixText = "---\r\ntype: prompt\r\ncategory: \"Translate/Default\"\r\ndefault: true\r\n---\r\n\r\nLine one\nLine two\n\nLast\r\n";
        File.WriteAllText(mixPath, mixText, new UTF8Encoding(true));
        lib.Refresh();
        var mc = lib.ClonePrompt(ByName(lib, "Default Translation Prompt"));
        var mt = mc == null ? "" : Raw(mc.FilePath).TrimStart((char)0xFEFF);
        Check(mt == "---\r\ntype: prompt\r\ncategory: \"Translate\"\r\n---\r\n\r\nLine one\nLine two\n\nLast\r\n", "mixed endings: only the front matter changes, every line keeps its own ending");
        File.WriteAllBytes(mixPath, mixOrig);
        if (mc != null) File.Delete(mc.FilePath);
        // Unterminated front matter: the loader reads it all as content, so does Clone.
        var unt = Path.Combine(Lib, "Translate", "Unterminated.md");
        File.WriteAllText(unt, "---\ndefault: true\nno closing marker\n");
        lib.Refresh();
        var uc = lib.ClonePrompt(lib.GetAllPrompts().First(p => p.Name == "Unterminated"));
        Check(uc != null && Raw(uc.FilePath) == "---\ndefault: true\nno closing marker\n", "unterminated front matter: copied as it is");
        lib.Refresh();

        Console.WriteLine("G    failure modes");
        var full = Path.Combine(Lib, "Proofread", "Full.md");
        File.WriteAllText(full, "---\ntype: prompt\n---\nx\n");
        for (int i = 2; i <= 99; i++) File.WriteAllText(Path.Combine(Lib, "Proofread", "Full (" + i + ").md"), "x");
        lib.Refresh();
        var countBefore = Directory.GetFiles(Path.Combine(Lib, "Proofread")).Length;
        var fullP = lib.GetAllPrompts().First(p => p.Name == "Full");
        Check(lib.ClonePrompt(fullP) == null, "no free name up to (99): null");
        Check(Directory.GetFiles(Path.Combine(Lib, "Proofread")).Length == countBefore, "no free name: nothing written");
        var gone = new PromptTemplate { Name = "Gone", FilePath = Path.Combine(Lib, "Gone.md") };
        Check(lib.ClonePrompt(gone) == null && lib.ClonePrompt(null) == null, "missing file / null: null");
        var plain = Path.Combine(Lib, "Translate", "Plain.md");
        File.WriteAllText(plain, "No front matter here.\n");
        lib.Refresh();
        var pc = lib.ClonePrompt(lib.GetAllPrompts().First(p => p.Name == "Plain"));
        Check(pc != null && Raw(pc.FilePath) == "No front matter here.\n", "no front matter: copied as it is");

        Console.WriteLine("H    the panel's Clone handler");
        using (var panel = new PromptManagerPanel()) {
            panel.PopulateFromSettings(new AiSettings(), lib);
            var tv = (TreeView)typeof(PromptManagerPanel).GetField("_tvPrompts", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(panel);
            var find = typeof(PromptManagerPanel).GetMethod("FindNodeByTag", BindingFlags.NonPublic | BindingFlags.Instance);
            var shipped = ByName(lib, "Default Proofreading Prompt");
            tv.SelectedNode = (TreeNode)find.Invoke(panel, new object[] { tv.Nodes, shipped.FilePath });
            Check(tv.SelectedNode != null, "shipped Proofreading prompt selected in the tree");
            typeof(PromptManagerPanel).GetMethod("OnClonePrompt", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(panel, new object[] { null, EventArgs.Empty });
            var sel = tv.SelectedNode == null ? null : tv.SelectedNode.Tag as PromptTemplate;
            Check(sel != null && sel.Name == "Default Proofreading Prompt (3)" && Path.GetDirectoryName(sel.RelativePath) == "Proofread",
                  "panel Clone selects the new copy: " + (sel == null ? "null" : sel.RelativePath));
            Check(sel != null && !sel.IsDefault && !EditorLocked(sel), "panel Clone: the selected copy opens unlocked");
        }

        Console.WriteLine("I    EnsureDefaultPrompts afterwards");
        var snapshot = Directory.GetFiles(Lib, "*.md", SearchOption.AllDirectories).Where(f => IsCopyName(Path.GetFileNameWithoutExtension(f).Replace(" [Trados]", ""))).ToDictionary(f => f, f => File.ReadAllText(f));
        var lib2 = new PromptLibrary();
        lib2.EnsureDefaultPrompts();
        lib2.Refresh();
        Check(snapshot.All(kv => File.Exists(kv.Key) && File.ReadAllText(kv.Key) == kv.Value), "clones untouched by EnsureDefaultPrompts (" + snapshot.Count + " files)");
        var defaults = lib2.GetAllPrompts().Where(p => p.IsDefault).ToList();
        Check(defaults.Count > 0 && defaults.All(p => p.RelativePath.Contains("Default\\") && !IsCopyName(p.Name)), "every IsDefault prompt is a shipped one in a Default folder (" + defaults.Count + ")");
        Check(defaults.All(p => EditorLocked(p)), "every shipped prompt still opens locked");
        Check(lib2.GetAllPrompts().Where(p => IsCopyName(p.Name)).All(p => !p.IsDefault), "no clone is IsDefault");

        Console.WriteLine("J    a shipped file edited by hand (fresh data folder)");
        var temp2 = Path.Combine(temp, "fresh");
        Directory.CreateDirectory(temp2);
        SupervertalerPaths.Set(temp2);
        var lib3 = new PromptLibrary();
        lib3.EnsureDefaultPrompts();
        lib3.Refresh();
        var shippedRevise = ByName(lib3, PromptLibrary.DefaultRevisePromptName);
        Check(shippedRevise != null && Path.GetFileName(shippedRevise.FilePath) == "Default Revise Prompt [Trados].md", "shipped Revise file is \"Default Revise Prompt [Trados].md\"");
        var shippedText = File.ReadAllText(shippedRevise.FilePath);
        var edited = shippedText.Replace(PromptLibrary.RevisePlaceholder, "Replace \"appliance\" with \"water heater\".");
        Check(edited != shippedText, "placeholder found in the shipped file");
        File.WriteAllText(shippedRevise.FilePath, edited.Replace("\r\n", "\n"), new UTF8Encoding(true));
        lib3.Refresh();
        var er = ByName(lib3, PromptLibrary.DefaultRevisePromptName);
        Check(er.Content.Contains("water heater") && !er.Content.Contains(PromptLibrary.RevisePlaceholder), "edited shipped file: the Library shows the file's text");
        Check(er.IsDefault && EditorLocked(er), "edited shipped file: still the shipped prompt, still locked");
        var lib4 = new PromptLibrary();
        lib4.EnsureDefaultPrompts();
        lib4.SyncDefaultPromptApps();
        Check(File.ReadAllText(er.FilePath).Contains("water heater"), "edited shipped file: start-up (EnsureDefaultPrompts, SyncDefaultPromptApps) does not write it back");
        lib3.Refresh();

        Console.WriteLine("K    an untagged pre-213 clone beside the tagged shipped file");
        var kDir = Path.Combine(PromptLibrary.PromptsFolderPath, "Revise", "Default");
        var kPath = Path.Combine(kDir, "Default Revise Prompt (2).md");
        var kText = "---\ntype: prompt\nname: \"Default Revise Prompt (2)\"\ndescription: \"d\"\ncategory: \"Revise/Default\"\napp: \"trados\"\n---\n\n# The change to make\n\nReplace \"appliance\" with \"water heater\".\n";
        File.WriteAllText(kPath, kText, new UTF8Encoding(false));
        new PromptLibrary().EnsureDefaultPrompts();
        new PromptLibrary().SyncDefaultPromptApps();
        Check(File.Exists(kPath) && File.ReadAllText(kPath) == kText, "app-tag sync and start-up leave the untagged clone as it is");
        lib3.Refresh();
        var kc = lib3.GetAllPrompts().First(p => string.Equals(p.FilePath, kPath, StringComparison.OrdinalIgnoreCase));
        Check(!kc.IsDefault && !EditorLocked(kc), "untagged clone: editable");
        var kn = lib3.ClonePrompt(ByName(lib3, PromptLibrary.DefaultRevisePromptName));
        Check(kn != null && kn.Name == "Default Revise Prompt (3)" && Path.GetDirectoryName(kn.RelativePath) == "Revise",
              "a new clone skips a name in use in another folder: " + (kn == null ? "null" : kn.RelativePath));
        var reviseNames = lib3.GetAllPrompts().Where(p => p.RelativePath.StartsWith("Revise")).Select(p => p.Name).ToList();
        Check(reviseNames.Count == reviseNames.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "no two Revise prompts share a name (" + string.Join(", ", reviseNames) + ")");
        var dpK = DefaultPath(lib3.GetAllPrompts(), Supervertaler.Trados.Models.BatchMode.Revise) ?? "";
        Check(dpK.EndsWith("Revise\\Default\\Default Revise Prompt [Trados].md"), "the Revise default is still the shipped file (" + dpK + ")");
        lib3.SavePrompt(kc);
        Check(!File.Exists(kPath) && File.Exists(Path.Combine(kDir, "Default Revise Prompt (2) [Trados].md")), "untagged clone: its first save adds the [Trados] marker, same folder");
    }
}
"@

try {
    [ClonePromptTest]::Run($temp, @((Split-Path $Dll), $studio))
} catch {
    Write-Host "  FAIL exception: $($_.Exception.ToString())"
    [ClonePromptTest]::Fail++
} finally {
    Remove-Item -Recurse -Force -LiteralPath $temp -ErrorAction SilentlyContinue
}
$after = Snap $real
$same = (($before -join "`n") -eq ($after -join "`n"))
if ($same) { Write-Host "  ok   real prompt library and settings unchanged" } else { Write-Host "  FAIL real files changed"; [ClonePromptTest]::Fail++ }
Write-Host ""
Write-Host "Passed: $([ClonePromptTest]::Pass)  Failed: $([ClonePromptTest]::Fail)"
if ([ClonePromptTest]::Fail -gt 0) { exit 1 }
