using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Supervertaler.McpServer;

namespace FileSearchCheck;

/// <summary>
/// find_files (FileSearch.cs), in three parts:
///
///   1  The rules on their own: how a query is split, which folders count as
///      allowed, which paths count as inside one.
///   2  The whole tool against a stand-in for es.exe - this same program,
///      started by FileSearch as it would start es.exe, answering as the
///      scenario file says. Every argument it is given is written down, so the
///      test can see exactly what would have reached es.exe.
///   3  The real Everything, in a temporary folder made here. Skipped where
///      Everything or es.exe is absent or does not answer.
///
/// No path of the user's own is searched, read or printed: every folder is
/// made under the temp folder and printed as &lt;TMP&gt;.
/// </summary>
internal static class Check
{
    const string StandInVariable = "SV_FILE_SEARCH_STAND_IN";

    static int _pass, _fail, _skip;
    static string _tmp = "";

    static void Ok(bool ok, string what)
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + Clean(what));
    }

    static void Skip(string what)
    {
        _skip++;
        Console.WriteLine("SKIP  " + Clean(what));
    }

    static string Clean(string s) => _tmp.Length == 0 ? s : s.Replace(_tmp, "<TMP>", StringComparison.OrdinalIgnoreCase);

    static int Main(string[] args)
    {
        // Started by FileSearch in place of es.exe.
        var standInDir = Environment.GetEnvironmentVariable(StandInVariable);
        if (!string.IsNullOrEmpty(standInDir) && args.Length > 0 && args[0] != "--read-settings")
            return StandIn(standInDir, args);

        // What the server would read from a settings file, for the test script
        // to compare with what the plugin wrote.
        if (args.Length == 2 && args[0] == "--read-settings")
        {
            var s = FileSearch.LoadSettings(args[1]);
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(JsonSerializer.Serialize(new { enabled = s.Enabled, folders = s.Folders, unreadable = s.Unreadable }));
            return 0;
        }

        Console.OutputEncoding = new UTF8Encoding(false);
        foreach (var name in new[] { "SUPERVERTALER_BRIDGE_FILE", "SUPERVERTALER_HOST", "SUPERVERTALER_TRADOS_INSTANCE" })
            Environment.SetEnvironmentVariable(name, null);

        _tmp = Path.Combine(Path.GetTempPath(), "sv-file-search-check-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(_tmp);
            Rules();
            AgainstStandIn();
            Registration();
            Environment.SetEnvironmentVariable(StandInVariable, null);
            Live();
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("FAIL  the check itself threw: " + Clean(ex.ToString()));
        }
        finally
        {
            Environment.SetEnvironmentVariable(StandInVariable, null);
            for (var i = 0; i < 20; i++)
            {
                try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, true); break; }
                catch { Thread.Sleep(100); }
            }
            foreach (var sibling in new[] { _tmp + "2" })
                try { if (Directory.Exists(sibling)) Directory.Delete(sibling, true); } catch { }
        }

        Console.WriteLine();
        Console.WriteLine(_pass + " passed, " + _fail + " failed, " + _skip + " skipped");
        return _fail == 0 ? 0 : 1;
    }

    // ── the stand-in for es.exe ─────────────────────────────────────────

    static int StandIn(string dir, string[] args)
    {
        File.AppendAllText(Path.Combine(dir, "calls.jsonl"), JsonSerializer.Serialize(args) + "\n");
        File.WriteAllText(Path.Combine(dir, "pid.txt"), Environment.ProcessId.ToString());
        var scenario = File.ReadAllText(Path.Combine(dir, "scenario.txt")).Trim();
        var stdout = Console.OpenStandardOutput();
        void Bytes(byte[] b) { stdout.Write(b, 0, b.Length); stdout.Flush(); }
        void Text(string s) => Bytes(Encoding.UTF8.GetBytes(s));

        var counting = args.Contains("-get-result-count");
        var root = ArgAfter(args, "-path") ?? "";
        var n = int.TryParse(ArgAfter(args, "-n"), out var parsed) ? parsed : int.MaxValue;

        if (scenario.StartsWith("gen:") || scenario.StartsWith("outside:"))
        {
            // gen:<total> - that many files under the folder asked for, as es.exe
            // would list them. outside:<total> - the same, with one in a sibling.
            var total = int.Parse(scenario.Substring(scenario.IndexOf(':') + 1));
            if (counting) { Text(total + "\r\n"); return 0; }
            var count = Math.Min(n, total);
            if (count == 0) return 0;
            var sb = new StringBuilder("[");
            for (var i = 0; i < count; i++)
            {
                var path = scenario.StartsWith("outside:") && i == count / 2
                    ? root + "2\\elsewhere.tmx"
                    : root + "\\file" + (count - i).ToString("00000") + ".tmx";
                if (i > 0) sb.Append(",\r\n");
                sb.Append(JsonSerializer.Serialize(new
                {
                    filename = path,
                    size = 1000 + i,
                    date_modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                    attributes = 32,
                }));
            }
            Text(sb.Append("]\r\n").ToString());
            return 0;
        }

        switch (scenario)
        {
            case "reply":
                Bytes(File.ReadAllBytes(Path.Combine(dir, counting ? "count.txt" : "reply.json")));
                return 0;
            case "none":
                if (counting) Text("0\r\n");
                return 0;
            case "exit8":
                Console.Error.WriteLine("Error 8: Everything IPC not found. Please make sure Everything is running.");
                return 8;
            case "exit6":
                Text("ES help text\r\n");
                Console.Error.WriteLine("Error 6: Unknown switch.");
                return 6;
            case "exit3":
                return 3;
            case "hang":
                Thread.Sleep(TimeSpan.FromMinutes(2));
                return 0;
            case "huge":
                var block = Encoding.UTF8.GetBytes(new string('x', 1024 * 1024));
                for (var i = 0; i < 12; i++) Bytes(block);
                Thread.Sleep(TimeSpan.FromMinutes(2));
                return 0;
            case "countjunk":
                if (counting) { Text("plenty\r\n"); return 0; }
                goto case "full";
            case "full":
                // A full page of 2, so that a count is asked for.
                Text("[{\"filename\":" + JsonSerializer.Serialize(root + "\\a.tmx") + "},\r\n{\"filename\":"
                     + JsonSerializer.Serialize(root + "\\b.tmx") + "}]\r\n");
                return 0;
        }
        return 99;
    }

    static string? ArgAfter(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // ── part 1: the rules ───────────────────────────────────────────────

    static void Rules()
    {
        Console.WriteLine("--- 1  the rules");

        // How a query becomes arguments.
        string? T(string q, out List<string> w) => FileSearch.Tokenize(q, out w);
        Ok(T("PROJ-001 tmx", out var w) == null && w.SequenceEqual(new[] { "PROJ-001", "tmx" }),
            "1.1 words become one argument each (a hyphen inside a word is fine)");
        Ok(T("  \"final version\"   ext:docx ", out w) == null && w.SequenceEqual(new[] { "final version", "ext:docx" }),
            "1.2 a quoted phrase is one argument, without its quotes");
        Ok(T("*.tmx a|b !draft size:>1mb <x|y>", out w) == null && w.Count == 5, "1.3 Everything's own syntax passes through");
        Ok(T("café €5", out w) == null && w.SequenceEqual(new[] { "café", "€5" }), "1.4 accents and a euro sign pass through");

        foreach (var bad in new[]
                 {
                     "-export-csv out.csv", "/export-csv out.csv", "report -export-csv out.csv", "report /ad",
                     "\"-export-csv out.csv\"", "report \"-n 5\"", " -version", "\t-version", "a -", "a /",
                 })
            Ok(T(bad, out w) != null && w.Count <= 2, "1.5 refused, a word starts with - or /: " + Show(bad));

        foreach (var bad in new[]
                 {
                     "report\" -export-csv out.csv \"x", "report\\\" -export-csv out.csv \\\"x", "\" -export-csv out.csv",
                     "ext:\"a b\"", "\"unclosed phrase", "a\"b", "\"a\"b", "x \"\"\" y",
                 })
            Ok(T(bad, out w) != null, "1.6 refused, a quote that does not wrap a whole phrase: " + Show(bad));

        // Names only: a function is accepted by being on the list, so one nobody thought of is refused.
        foreach (var bad in new[]
                 {
                     "content:abc", "CONTENT:abc", "utf8content:abc", "x content:abc", "!content:abc", "a|content:abc", "<content:abc>",
                     "file:content:abc", "ext:tmx|content:abc", "\"content:final version\"", "\"x content:abc\"", "content :abc", "content: abc",
                     "size:content:1", "title:abc", "filelist:abc", "path:abc", "parent:abc", "nosuchfunction:abc", ":abc", "a:", "#34:", @"C:\Jobs", "xext:tmx",
                 })
            Ok(T(bad, out w) != null, "1.6b refused, a search function that is not on the list: " + Show(bad));
        Ok(T("ext:tmx;sdltm size:>1mb dm:today !ext:docx a|EXT:tmx <file:x> folder:y dc:2026", out w) == null && w.Count == 8,
            "1.6c the functions on the list are accepted, also after !, | and <, in any case");

        Ok(T("", out w) != null && T("   ", out w) != null && T("\"\"", out w) != null, "1.7 refused: an empty query");
        Ok(T("a\u0001b", out w) != null && T("a\0b", out w) != null, "1.8 refused: a control character");
        Ok(T(new string('a', 501), out w) != null && T(new string('a', 500), out w) == null, "1.9 refused: longer than 500 characters");

        // No accepted query can produce a quote, or an argument that starts a switch.
        var accepted = 0;
        var rnd = new Random(20261217);
        const string alphabet = "ab -/\"\\ \t^|<>!:*.é€";
        for (var i = 0; i < 20000; i++)
        {
            var len = rnd.Next(1, 14);
            var sb = new StringBuilder();
            for (var k = 0; k < len; k++) sb.Append(alphabet[rnd.Next(alphabet.Length)]);
            if (T(sb.ToString(), out w) != null) continue;
            accepted++;
            if (w.Any(x => x.Length == 0 || x.Contains('"') || x[0] is '-' or '/' || x.Any(char.IsControl)))
            {
                Ok(false, "1.10 an accepted query produced an unsafe argument: " + Show(sb.ToString()));
                accepted = -1;
                break;
            }
        }
        Ok(accepted > 1000, "1.10 20,000 random queries: none that is accepted yields a quote or a word starting with - or / (" + accepted + " accepted)");

        // Folders.
        string? N(string p) => FileSearch.NormalizeFolder(p, true);
        Ok(N(@"C:\Jobs\") == @"C:\Jobs" && N(@"C:\Jobs\\") == @"C:\Jobs" && N("C:/Jobs/2026/") == @"C:\Jobs\2026", "1.11 trailing separators and forward slashes");
        Ok(N(@"C:\Jobs\..\Other") == @"C:\Other" && N(@"C:\Jobs\.\x\..") == @"C:\Jobs", "1.12 .. and . are resolved");
        Ok(N(@"\\?\C:\Jobs") == @"C:\Jobs" && N(@"\\?\UNC\server\share\x") == @"\\server\share\x", @"1.13 \\?\ forms");
        Ok(N(@"C:\") == @"C:\" && N(@"\\server\share\") is { } share && share.StartsWith(@"\\server\share"), "1.14 a drive root and a share root stay roots");
        Ok(N("Jobs") == null && N(@"C:Jobs") == null && N(@"\Jobs") == null && N(@"\\.\C:\Jobs") == null && N("") == null
           && N("C:\\Jo\"bs") == null && N(@"\\?\GLOBALROOT\x") == null,
            "1.15 not a full path on a drive or share: refused");

        Ok(FileSearch.IsInside(@"C:\Jobs\a.tmx", @"C:\Jobs") && FileSearch.IsInside(@"C:\Jobs", @"C:\Jobs")
           && FileSearch.IsInside(@"c:\JOBS\Sub\a.tmx", @"C:\Jobs"), "1.16 inside: the folder itself, below it, any case");
        Ok(!FileSearch.IsInside(@"C:\Jobs2\a.tmx", @"C:\Jobs") && !FileSearch.IsInside(@"C:\Jobs2", @"C:\Jobs")
           && !FileSearch.IsInside(@"C:\Job", @"C:\Jobs") && !FileSearch.IsInside(@"C:\", @"C:\Jobs")
           && !FileSearch.IsInside(@"D:\Jobs\a.tmx", @"C:\Jobs"),
            @"1.17 not inside: C:\Jobs2 against C:\Jobs, the parent, another drive");
        Ok(FileSearch.IsInside(@"C:\x", @"C:\") && !FileSearch.IsInside(@"D:\x", @"C:\"), "1.18 a drive root as the allowed folder");

        var roots = FileSearch.AllowedRoots(new[] { @"C:\Jobs\", @"c:\jobs", @"C:\Jobs\2026", @"C:\Jobs2", "nonsense", "", @"C:\Other\..\Jobs" });
        Ok(roots.Count == 2 && roots.Contains(@"C:\Jobs") && roots.Contains(@"C:\Jobs2"),
            "1.19 the allowed list: doubles, a folder inside another and non-paths drop out");

        // 8.3 names: a real folder, because only Windows knows its short name.
        var longDir = Path.Combine(_tmp, "A long folder name for short names");
        Directory.CreateDirectory(longDir);
        var sb2 = new StringBuilder(1024);
        var got = GetShortPathNameW(longDir, sb2, (uint)sb2.Capacity);
        var shortDir = got > 0 ? sb2.ToString() : longDir;
        if (string.Equals(shortDir, longDir, StringComparison.OrdinalIgnoreCase))
            Skip("1.20 8.3 names: this drive makes no short names, so there is none to test with");
        else
            Ok(string.Equals(N(shortDir), N(longDir), StringComparison.OrdinalIgnoreCase) && N(shortDir + @"\x") is { } below
               && FileSearch.IsInside(below, N(longDir)!),
                "1.20 an 8.3 name is written out, so it matches the allowed folder's real name");

        // Results: all or nothing.
        Ok(FileSearch.TryParseResults("", out var hits) && hits.Count == 0, "1.21 no output at all is no results");
        Ok(FileSearch.TryParseResults("[{\"filename\":\"C:\\\\Jobs\\\\sub\\\\\",\"size\":0,\"date_modified\":\"2026-12-17T23:34:22Z\",\"attributes\":16},"
                                      + "{\"filename\":\"C:\\\\Jobs\\\\a.tmx\",\"size\":12,\"date_modified\":\"2026-12-17T23:34:22Z\",\"attributes\":32}]", out hits)
           && hits.Count == 2 && hits[0].IsFolder && hits[0].Path == @"C:\Jobs\sub" && !hits[1].IsFolder && hits[1].Size == 12
           && hits[1].ModifiedUtc == new DateTime(2026, 12, 17, 23, 34, 22, DateTimeKind.Utc) && hits[1].ModifiedUtc!.Value.Kind == DateTimeKind.Utc,
            "1.22 a folder and a file are read, the date as UTC");
        Ok(!FileSearch.TryParseResults("[{\"filename\":\"C:\\\\Jobs\\\\a.tmx\"},{\"size\":3}]", out hits) && hits.Count == 0,
            "1.23 one entry without a name: nothing is kept");
        Ok(!FileSearch.TryParseResults("{\"filename\":\"C:\\\\a\"}", out hits) && !FileSearch.TryParseResults("[{\"filename\":\"C:\\\\a", out hits)
           && !FileSearch.TryParseResults("[\"C:\\\\a\"]", out hits) && !FileSearch.TryParseResults("[{\"filename\":\"relative\\\\a\"}]", out hits),
            "1.24 not a list, cut short, not objects, not a full path: unreadable");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint size);

    static string Show(string s) => "[" + s.Replace("\t", "\\t") + "]";

    // ── part 2: the tool against the stand-in ───────────────────────────

    static string _standIn = "", _settings = "", _jobs = "", _jobs2 = "";
    static readonly FileSearch.EsLocation Me = new(Environment.ProcessPath, true);

    static void Scenario(string name)
    {
        File.WriteAllText(Path.Combine(_standIn, "scenario.txt"), name);
        File.Delete(Path.Combine(_standIn, "calls.jsonl"));
        File.Delete(Path.Combine(_standIn, "pid.txt"));
    }

    static List<string[]> Calls()
    {
        var f = Path.Combine(_standIn, "calls.jsonl");
        return File.Exists(f)
            ? File.ReadAllLines(f).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<string[]>(l)!).ToList()
            : new List<string[]>();
    }

    static void WriteSettings(bool enabled, params string[] folders) =>
        File.WriteAllText(_settings, JsonSerializer.Serialize(new { enabled, folders }));

    static JsonElement Find(object args, FileSearch.EsLocation? es = null, int timeoutMs = FileSearch.TotalTimeoutMs)
    {
        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!;
        return JsonDocument.Parse(FileSearch.Invoke(dict, _settings, es ?? Me, timeoutMs)).RootElement.Clone();
    }

    static bool IsOk(JsonElement r) => r.GetProperty("ok").ValueKind == JsonValueKind.True;
    static string Reason(JsonElement r) => r.TryGetProperty("reason", out var e) ? e.GetString() ?? "" : "";
    static string Error(JsonElement r) => r.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
    static List<string> Paths(JsonElement r) => r.GetProperty("results").EnumerateArray().Select(x => x.GetProperty("path").GetString()!).ToList();

    static bool StandInGone()
    {
        var f = Path.Combine(_standIn, "pid.txt");
        if (!File.Exists(f)) return false;
        var pid = int.Parse(File.ReadAllText(f));
        for (var i = 0; i < 50; i++)
        {
            try { using var p = Process.GetProcessById(pid); if (p.HasExited) return true; }
            catch (ArgumentException) { return true; }
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>Every switch FileSearch may send, with how many values follow it.</summary>
    static readonly Dictionary<string, int> AllowedSwitches = new()
    {
        ["-cp"] = 1, ["-json"] = 0, ["-n"] = 1, ["-size"] = 0, ["-size-format"] = 1, ["-dm"] = 0, ["-date-format"] = 1,
        ["-attributes"] = 0, ["-sort"] = 1, ["-timeout"] = 1, ["-path"] = 1, ["/ad"] = 0, ["/a-d"] = 0, ["-get-result-count"] = 0,
    };

    /// <summary>The search words of a call: what is left after the fixed switches.
    /// Null when a switch outside the fixed set, or a quote, is among the arguments.</summary>
    static List<string>? WordsOf(string[] call)
    {
        var i = 0;
        while (i < call.Length && AllowedSwitches.TryGetValue(call[i], out var values)) i += 1 + values;
        var rest = call.Skip(i).ToList();
        return rest.Any(a => a.Length == 0 || a[0] is '-' or '/' || a.Contains('"')) ? null : rest;
    }

    static void AgainstStandIn()
    {
        Console.WriteLine("--- 2  the tool, against a stand-in for es.exe");
        _standIn = Path.Combine(_tmp, "stand-in");
        _settings = Path.Combine(_tmp, "data", "settings", "file-search.json");
        _jobs = Path.Combine(_tmp, "Jobs");
        _jobs2 = Path.Combine(_tmp, "Jobs2");
        foreach (var d in new[] { _standIn, Path.GetDirectoryName(_settings)!, _jobs, _jobs2, Path.Combine(_jobs, "2026") })
            Directory.CreateDirectory(d);
        Environment.SetEnvironmentVariable(StandInVariable, _standIn);
        Ok(!string.Equals(_settings, FileSearch.SettingsPath(), StringComparison.OrdinalIgnoreCase),
            "2.0 the settings file is the check's own, not the real one");

        // Off, in its three forms. es.exe is not started for any of them.
        Scenario("gen:3");
        var r = Find(new { query = "tmx" });
        Ok(!IsOk(r) && Reason(r) == "off" && Error(r).Contains("Allow file search") && Calls().Count == 0,
            "2.1 no settings file: off, says where to switch it on, es.exe not started");
        WriteSettings(false, _jobs);
        r = Find(new { query = "tmx" });
        Ok(Reason(r) == "off" && Calls().Count == 0, "2.2 folders listed but the box not ticked: off");
        foreach (var broken in new[] { "{\"enabled\":true,\"folders\":[", "[true]", "\"enabled\"", "" })
        {
            File.WriteAllText(_settings, broken);
            r = Find(new { query = "tmx" });
            if (Reason(r) != "settings_unreadable" || Calls().Count != 0) { Ok(false, "2.3 a broken settings file gave: " + Reason(r)); break; }
        }
        Ok(Reason(r) == "settings_unreadable", "2.3 a broken settings file is off, never permission");
        File.WriteAllText(_settings, "{\"enabled\":\"true\",\"folders\":[" + JsonSerializer.Serialize(_jobs) + "]}");
        Ok(Reason(Find(new { query = "tmx" })) == "off", "2.4 \"enabled\" as the text \"true\" is not a tick");

        // No folders.
        WriteSettings(true);
        r = Find(new { query = "tmx" });
        Ok(Reason(r) == "no_folders" && Calls().Count == 0, "2.5 ticked with an empty list: refused, with the reason");
        WriteSettings(true, "Jobs", "", "..\\x");
        Ok(Reason(Find(new { query = "tmx" })) == "no_folders", "2.6 a list of things that are not full paths is an empty list");

        // The folder argument.
        WriteSettings(true, _jobs);
        Scenario("gen:3");
        var exists = Find(new { query = "tmx", folder = _jobs2 });
        var doesNot = Find(new { query = "tmx", folder = Path.Combine(_tmp, "No such folder") });
        Ok(Reason(exists) == "folder_not_allowed" && Error(exists) == Error(doesNot) && Calls().Count == 0,
            "2.7 a folder outside the list: refused with the same words whether it exists or not (Jobs2 against Jobs)");
        foreach (var outside in new[]
                 {
                     _jobs + @"\..\Jobs2", _jobs + @"\..", _tmp, Path.GetPathRoot(_tmp)!, _jobs + "2", "Jobs", @"\\?\" + _jobs2,
                     _jobs + "\" -export-csv " + _jobs + "\\out.csv \"",
                 })
        {
            r = Find(new { query = "tmx", folder = outside });
            if (Reason(r) != "folder_not_allowed" || Calls().Count != 0) { Ok(false, "2.8 folder accepted: " + outside); break; }
        }
        Ok(Reason(r) == "folder_not_allowed", @"2.8 refused: .. out of the folder, the parent, the drive, a relative name, \\?\ of a sibling, a path with a quote");

        var sub = Path.Combine(_jobs, "2026");
        foreach (var inside in new[] { sub, sub + "\\", sub.ToUpperInvariant(), @"\\?\" + sub, _jobs + @"\2026\x\..", sub.Replace('\\', '/') })
        {
            Scenario("gen:3");
            r = Find(new { query = "tmx", folder = inside });
            var calls = Calls();
            if (!IsOk(r) || calls.Count != 1 || !string.Equals(ArgAfter(calls[0], "-path"), sub, StringComparison.OrdinalIgnoreCase))
            { Ok(false, "2.9 folder refused or passed on in another form: " + inside); break; }
        }
        Ok(IsOk(r), @"2.9 accepted: a subfolder, with a trailing separator, in capitals, as \\?\, with .., with forward slashes - always passed on in one form");

        // The arguments: the fixed set, then the words.
        Scenario("gen:3");
        r = Find(new { query = "PROJ-001 \"final version\" *.tmx a|b !draft" });
        var c = Calls();
        Ok(IsOk(r) && c.Count == 1
           && c[0].SequenceEqual(new[]
           {
               "-cp", "65001", "-json", "-n", "50", "-size", "-size-format", "1", "-dm", "-date-format", "3", "-attributes",
               "-sort", "name-ascending", "-timeout", "5000", "-path", _jobs, "PROJ-001", "final version", "*.tmx", "a|b", "!draft",
           }),
            "2.10 exactly the fixed switches, one -path, then each word and phrase as its own argument; limit 50 by default");

        Scenario("gen:3");
        Find(new { query = "x", kind = "files", sort = "modified", limit = 7 });
        c = Calls();
        Ok(c.Count == 1 && c[0].Contains("/a-d") && ArgAfter(c[0], "-sort") == "date-modified-descending" && ArgAfter(c[0], "-n") == "7",
            "2.11 kind files, sort modified, limit 7");
        Scenario("gen:3");
        Find(new { query = "x", kind = "folders" });
        Ok(Calls()[0].Contains("/ad") && !Calls()[0].Contains("/a-d"), "2.12 kind folders");
        Scenario("gen:3");
        Ok(Reason(Find(new { query = "x", kind = "everything" })) == "bad_argument" && Reason(Find(new { query = "x", sort = "size" })) == "bad_argument"
           && Reason(Find(new { query = "x", limit = "many" })) == "bad_argument" && Calls().Count == 0,
            "2.13 an unknown kind, sort or limit is refused before es.exe is started");

        // Queries that must never reach es.exe, and what does reach it for the rest.
        var exportTarget = Path.Combine(_jobs, "written.csv");
        var hostile = new[]
        {
            "-export-csv " + exportTarget, "/export-csv " + exportTarget, "x -export-csv " + exportTarget,
            "x\" -export-csv " + exportTarget + " \"y", "x\\\" -export-csv " + exportTarget + " \\\"y", "\" -export-csv " + exportTarget,
            "x \"-export-csv " + exportTarget + "\"", "x\t-save-settings", "x\n-exit", "x -reindex", "x /a-d", "-h", "x -path C:\\",
            "x -instance other", "x -n 100000",
        };
        Scenario("gen:3");
        var refused = hostile.Count(q => Reason(Find(new { query = q })) == "bad_query");
        Ok(refused == hostile.Length && Calls().Count == 0,
            "2.14 " + hostile.Length + " queries carrying a switch (file-writing ones among them): all refused, es.exe never started (" + refused + " refused)");

        var odd = new[]
        {
            "x^-export-csv", "x|-export-csv", "a-b-c", "x \"y -export-csv " + exportTarget + "\"", "report.-final", "path:C:\\ x",
            "x \\-n", "<x|-y>", "x ;-z", "x \"a  b\" \"\" y", "x\\", "\"x y\\\"",
        };
        var unsafeCall = "";
        foreach (var q in odd)
        {
            Scenario("gen:3");
            r = Find(new { query = q });
            if (Reason(r) == "bad_query") continue;
            foreach (var call in Calls())
                if (WordsOf(call) == null || call.Count(a => a == "-path") != 1 || ArgAfter(call, "-path") != _jobs)
                    unsafeCall = q;
        }
        Ok(unsafeCall == "", "2.15 odd but accepted queries: every argument that starts with - or / is one of the fixed switches, none holds a quote"
                             + (unsafeCall == "" ? "" : " - broken by " + Show(unsafeCall)));
        Ok(!File.Exists(exportTarget), "2.16 no file appeared");

        // Results outside the folder.
        Scenario("outside:3");
        r = Find(new { query = "tmx" });
        Ok(!IsOk(r) && Reason(r) == "outside_allowed_folders" && !r.TryGetProperty("results", out _) && !r.TryGetProperty("total", out _)
           && !Error(r).Any(char.IsDigit) && !Error(r).Contains("elsewhere"),
            "2.17 a result outside the folder asked for: nothing is returned, and neither a count nor a name of what was outside");

        // Counts and the cap.
        Scenario("gen:1240");
        r = Find(new { query = "tmx" });
        Ok(IsOk(r) && r.GetProperty("total").GetInt64() == 1240 && r.GetProperty("returned").GetInt32() == 50 && Paths(r).Count == 50
           && r.GetProperty("note").GetString()!.Contains("50 of 1240") && Calls().Count == 2 && Calls()[1].Contains("-get-result-count")
           && !Calls()[1].Contains("-n"),
            "2.18 1,240 matches: 50 returned, total 1240, a note saying so; the count is a second call without -n");
        Scenario("gen:1240");
        r = Find(new { query = "tmx", limit = 9999 });
        Ok(IsOk(r) && Paths(r).Count == 500 && ArgAfter(Calls()[0], "-n") == "500" && r.GetProperty("total").GetInt64() == 1240,
            "2.19 limit 9999 is cut to 500");
        Scenario("gen:1240");
        r = Find(new { query = "tmx", limit = 0 });
        Ok(IsOk(r) && Paths(r).Count == 1 && ArgAfter(Calls()[0], "-n") == "1", "2.20 limit 0 becomes 1");
        Scenario("gen:3");
        r = Find(new { query = "tmx" });
        Ok(IsOk(r) && r.GetProperty("total").GetInt64() == 3 && Calls().Count == 1 && r.GetProperty("note").ValueKind == JsonValueKind.Null,
            "2.21 fewer matches than the limit: no second call, no note");
        Scenario("none");
        r = Find(new { query = "tmx" });
        Ok(IsOk(r) && r.GetProperty("total").GetInt64() == 0 && Paths(r).Count == 0, "2.22 no matches: an empty list and a total of 0, not an error");
        var note = r.GetProperty("note").GetString() ?? "";
        Ok(note.Contains("were searched: " + _jobs + ".") && note.Contains("may still exist elsewhere"),
            "2.44 no matches: the note names the folder searched and does not say the file does not exist");
        Scenario("countjunk");
        r = Find(new { query = "tmx", limit = 2 });
        Ok(Reason(r) == "bad_output" && !r.TryGetProperty("results", out _), "2.23 a count that is not a number: an error, the page is not returned either");

        // Names with accents and a euro sign, a folder, sizes and dates.
        var accent = Path.Combine(_jobs, "Übersetzung café €5 – naïve.tmx");
        File.WriteAllText(Path.Combine(_standIn, "reply.json"),
            "[{\"filename\":" + JsonSerializer.Serialize(accent, Raw) + ",\"size\":2048,\"date_modified\":\"2026-03-04T05:06:07Z\",\"attributes\":32},\r\n"
            + "{\"filename\":" + JsonSerializer.Serialize(Path.Combine(_jobs, "2026") + "\\", Raw) + ",\"size\":0,\"date_modified\":\"2026-01-02T03:04:05Z\",\"attributes\":16}]\r\n",
            new UTF8Encoding(false));
        Scenario("reply");
        var rawAnswer = FileSearch.Invoke(new Dictionary<string, JsonElement> { ["query"] = JsonSerializer.SerializeToElement("café €5") }, _settings, Me, 10000);
        r = JsonDocument.Parse(rawAnswer).RootElement.Clone();
        var first = r.GetProperty("results")[0];
        var second = r.GetProperty("results")[1];
        Ok(IsOk(r) && first.GetProperty("path").GetString() == accent && rawAnswer.Contains("café €5 – naïve") && Calls()[0].Contains("café") && Calls()[0].Contains("€5"),
            "2.24 accents, a euro sign and an en dash arrive at es.exe and come back letter for letter, unescaped");
        Ok(!first.GetProperty("isFolder").GetBoolean() && first.GetProperty("size").GetInt64() == 2048
           && first.GetProperty("modifiedUtc").GetString() == "2026-03-04T05:06:07Z"
           && second.GetProperty("isFolder").GetBoolean() && second.GetProperty("size").ValueKind == JsonValueKind.Null
           && second.GetProperty("path").GetString() == Path.Combine(_jobs, "2026"),
            "2.25 a file has its size and UTC date; a folder is marked, has no size and no trailing separator");
        File.WriteAllBytes(Path.Combine(_standIn, "reply.json"), new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("[{\"filename\":" + JsonSerializer.Serialize(accent, Raw) + "}]")).ToArray());
        Scenario("reply");
        Ok(IsOk(r = Find(new { query = "x" })) && Paths(r)[0] == accent, "2.26 a byte-order mark before the list is not a fault");

        // Output that is not what was asked for.
        var notUtf8 = Encoding.Latin1.GetBytes("[{\"filename\":" + JsonSerializer.Serialize(Path.Combine(_jobs, "cafX.tmx")).Replace("X", "\u00e9") + "}]");
        var broken2 = new (string Name, byte[] Bytes)[]
        {
            ("cut short", Encoding.UTF8.GetBytes("[{\"filename\":\"C:\\\\Jobs\\\\a.tmx\"},{\"filena")),
            ("help text", Encoding.UTF8.GetBytes("ES 1.1.1.40\r\nUsage\r\nes.exe [options] search text\r\n")),
            ("one entry without a name", Encoding.UTF8.GetBytes("[{\"filename\":" + JsonSerializer.Serialize(Path.Combine(_jobs, "a.tmx")) + "},{\"size\":3}]")),
            ("an object, not a list", Encoding.UTF8.GetBytes("{\"filename\":\"x\"}")),
            ("not UTF-8", notUtf8),
        };
        foreach (var (name, bytes) in broken2)
        {
            File.WriteAllBytes(Path.Combine(_standIn, "reply.json"), bytes);
            Scenario("reply");
            r = Find(new { query = "x" });
            Ok(!IsOk(r) && Reason(r) == "bad_output" && !r.TryGetProperty("results", out _), "2.27 output that is not a result list (" + name + "): an error, nothing half-read");
        }
        Scenario("huge");
        var clock = Stopwatch.StartNew();
        r = Find(new { query = "x" });
        Ok(Reason(r) == "bad_output" && clock.ElapsedMilliseconds < 8000 && StandInGone(),
            "2.28 twelve megabytes of output: refused at once, and the process is ended");

        // Everything not there, not running, not answering, hanging.
        Scenario("exit8");
        FileSearch.EverythingRunning = () => false;
        r = Find(new { query = "x" });
        Ok(Reason(r) == "not_running" && Error(r).Contains("must be running"), "2.29 exit code 8 with no Everything process: it must be running");
        FileSearch.EverythingRunning = () => true;
        r = Find(new { query = "x" });
        Ok(Reason(r) == "no_answer" && Error(r).Contains("loading") && Error(r).Contains("try again"), "2.30 exit code 8 with Everything running: still loading its index, try again");
        Scenario("exit6");
        Ok(Reason(Find(new { query = "x" })) == "es_too_old", "2.31 es.exe does not know a switch (exit code 6): an older es.exe, with where to get the current one");
        Scenario("exit3");
        Ok(Reason(r = Find(new { query = "x" })) == "es_failed" && Error(r).Contains("3"), "2.32 any other exit code: an error naming the code");

        Scenario("hang");
        clock = Stopwatch.StartNew();
        r = Find(new { query = "x" }, timeoutMs: 1500);
        var took = clock.ElapsedMilliseconds;
        Ok(Reason(r) == "timeout" && took >= 1400 && took < 6000 && StandInGone(),
            "2.33 es.exe hangs: stopped at the time limit (1.5 s here, " + took + " ms taken), with a message, and the process is ended");
        Scenario("gen:3");
        Find(new { query = "x" });
        Ok(StandInGone(), "2.34 after an ordinary search no process is left either");

        r = Find(new { query = "x" }, es: new FileSearch.EsLocation(null, false));
        Ok(Reason(r) == "everything_missing" && Error(r).Contains("https://www.voidtools.com"), "2.35 Everything not installed: says it is needed, with its website");
        r = Find(new { query = "x" }, es: new FileSearch.EsLocation(null, true));
        Ok(Reason(r) == "everything_missing" && Error(r).Contains("es.exe was not found next to it"), "2.36 Everything installed without es.exe: says which part is missing");
        r = Find(new { query = "x" }, es: new FileSearch.EsLocation(Path.Combine(_tmp, "no-such-es.exe"), true));
        Ok(Reason(r) == "everything_missing", "2.37 es.exe that cannot be started: an error, not a crash");
        r = Find(new { query = "x", folder = _jobs2 }, es: new FileSearch.EsLocation(null, false));
        Ok(Reason(r) == "folder_not_allowed", "2.38 the folder is checked before anything is said about Everything");

        // Several allowed folders.
        var third = Path.Combine(_tmp, "Third");
        Directory.CreateDirectory(third);
        WriteSettings(true, _jobs, third, Path.Combine(_jobs, "2026"), _jobs.ToUpperInvariant() + "\\");
        Scenario("gen:4");
        r = Find(new { query = "tmx", limit = 5 });
        c = Calls();
        Ok(IsOk(r) && c.Count == 2 && c.All(x => x.Count(a => a == "-path") == 1)
           && c.Select(x => ArgAfter(x, "-path")).OrderBy(x => x).SequenceEqual(new[] { _jobs, third }.OrderBy(x => x)),
            "2.39 two allowed folders (one of them listed three ways): one call each, each with a single -path");
        var names = Paths(r).Select(Path.GetFileName).ToList();
        Ok(r.GetProperty("total").GetInt64() == 8 && Paths(r).Count == 5 && names.SequenceEqual(names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
           && Paths(r).Any(p => p.StartsWith(third)) && Paths(r).Any(p => p.StartsWith(_jobs)),
            "2.40 their results are put in one order, the first 5 kept, the totals added (8)");
        Scenario("none");
        note = Find(new { query = "tmx" }).GetProperty("note").GetString() ?? "";
        Ok(note.Contains(_jobs) && note.Contains(third), "2.45 no matches in two allowed folders: the note names both");
        Scenario("none");
        note = Find(new { query = "tmx", folder = third }).GetProperty("note").GetString() ?? "";
        Ok(note.Contains(third) && !note.Contains(_jobs), "2.46 no matches with 'folder' given: the note names only that folder");
        Scenario("gen:4");
        r = Find(new { query = "tmx", limit = 5, sort = "modified" });
        var dates = r.GetProperty("results").EnumerateArray().Select(x => x.GetProperty("modifiedUtc").GetString()!).ToList();
        Ok(dates.SequenceEqual(dates.OrderByDescending(x => x, StringComparer.Ordinal)) && dates.Count == 5, "2.41 sorted by date across folders, newest first");
        Scenario("gen:4");
        r = Find(new { query = "tmx", folder = third });
        Ok(IsOk(r) && Calls().Count == 1 && Paths(r).All(p => p.StartsWith(third)), "2.42 with 'folder', only that folder is searched");

        // Scale: the most the tool ever holds.
        var many = Enumerable.Range(0, 10).Select(i => Path.Combine(_tmp, "Many", "F" + i)).ToArray();
        foreach (var m in many) Directory.CreateDirectory(m);
        WriteSettings(true, many);
        Scenario("gen:100000");
        clock = Stopwatch.StartNew();
        r = Find(new { query = "tmx", limit = 500 });
        Ok(IsOk(r) && Paths(r).Count == 500 && r.GetProperty("total").GetInt64() == 1_000_000 && Calls().Count == 20,
            "2.43 10 allowed folders with 100,000 matches each: 500 returned, total 1,000,000, 20 calls, " + clock.ElapsedMilliseconds + " ms");
        WriteSettings(true, _jobs);
    }

    static readonly JsonSerializerOptions Raw = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ── how the tool is offered ─────────────────────────────────────────

    static void Registration()
    {
        Console.WriteLine("--- 2b the tool as the server offers it");
        var def = LocalTools.Definitions().FirstOrDefault(d => d.Name == "find_files");
        Ok(LocalTools.Handles("find_files") && def.Name == "find_files", "2.50 find_files is listed, whatever the settings say");
        var props = def.Schema.GetProperty("properties");
        Ok(new[] { "query", "folder", "kind", "sort", "limit" }.All(p => props.TryGetProperty(p, out _))
           && def.Schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()).SequenceEqual(new[] { "query" })
           && props.GetProperty("limit").GetProperty("maximum").GetInt32() == 500,
            "2.51 its parameters: query (required), folder, kind, sort, limit (at most 500)");
        Ok(def.Description.Contains("Read-only") && def.Description.Contains("cannot open, change or delete"), "2.52 its description says it is read-only");
        Ok(ServerGuidance.For("trados").Contains("find_files") && ServerGuidance.For("memoq").Contains("find_files")
           && !ServerGuidance.For("workbench").Contains("find_files"),
            "2.53 the server's guidance says when to use it, for Trados and memoQ");
    }

    // ── part 3: the real Everything ─────────────────────────────────────

    static void Live()
    {
        Console.WriteLine("--- 3  the real Everything, in a temporary folder");
        FileSearch.EverythingRunning = () => Process.GetProcessesByName("Everything").Length + Process.GetProcessesByName("Everything64").Length > 0;
        var es = FileSearch.FindEs();
        if (es.EsPath == null)
        {
            Skip("3   Everything's es.exe was not found on this computer (Everything installed: " + es.EverythingFound + "): nothing in part 3 was run");
            return;
        }
        var version = FileSearch.RunEs(es.EsPath, new[] { "-get-everything-version" }, 8000);
        if (version.ExitCode != 0 || version.Output.Trim().Length == 0)
        {
            Skip("3   Everything does not answer (es.exe exit code " + version.ExitCode + "): nothing in part 3 was run");
            return;
        }
        var esVersion = FileSearch.RunEs(es.EsPath, new[] { "-version" }, 8000).Output.Trim();
        Console.WriteLine("      Everything " + version.Output.Trim() + ", es.exe " + esVersion);

        var live = Path.Combine(_tmp, "Live");
        var outside = _tmp + "2";      // a sibling whose name starts with the allowed folder's name
        var sub = Path.Combine(live, "svfs sub folder");
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(outside);
        var accent = Path.Combine(sub, "svfs café €5 naïve.tmx");
        File.WriteAllText(Path.Combine(live, "svfs alpha one.tmx"), "x");
        File.WriteAllText(Path.Combine(live, "svfs one alpha.docx"), "xy");
        File.WriteAllText(accent, "xyz");
        File.WriteAllText(Path.Combine(outside, "svfs outside.tmx"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(live, "svfs alpha one.tmx"), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        WriteSettings(true, _tmp);

        // Everything learns of new files from the disk's change journal, a moment
        // after they are made. Wait for it, and say how long it took. If the
        // folder never shows, that is Everything's index not covering it (an
        // excluded folder, a drive it does not index): reported as skipped, since
        // nothing about find_files was learned.
        var clock = Stopwatch.StartNew();
        JsonElement r = default;
        var seen = -1L;
        while (clock.ElapsedMilliseconds < 30000)
        {
            r = Find(new { query = "svfs" }, es);
            if (!IsOk(r)) break;
            seen = r.GetProperty("total").GetInt64();
            var agedOk = Paths(r).Count == 4 && r.GetProperty("results").EnumerateArray()
                .Any(x => x.GetProperty("modifiedUtc").GetString() == "2020-01-02T03:04:05Z");
            if (seen == 4 && agedOk) break;
            Thread.Sleep(250);
        }
        if (!IsOk(r))
        {
            Ok(false, "3.1 the first search failed: " + Reason(r) + " - " + Error(r));
            return;
        }
        if (seen != 4)
        {
            Skip("3   Everything listed " + seen + " of the 4 new items after 30 s: its index does not cover the temp folder, or is far behind. Nothing in part 3 was checked");
            return;
        }
        Console.WriteLine("      Everything had the new files after " + clock.ElapsedMilliseconds + " ms");

        var paths = Paths(r);
        Ok(paths.Count == 4 && paths.All(p => FileSearch.IsInside(p, _tmp)) && !paths.Any(p => p.Contains("outside")),
            "3.1 the 3 files and the folder are found; the file in the sibling folder (same name plus a 2) is not");
        Ok(paths.Contains(accent), "3.2 the name with accents and a euro sign comes back exactly");
        var folderHit = r.GetProperty("results").EnumerateArray().Single(x => x.GetProperty("isFolder").GetBoolean());
        var fileHit = r.GetProperty("results").EnumerateArray().Single(x => x.GetProperty("path").GetString() == accent);
        Ok(folderHit.GetProperty("path").GetString() == sub && folderHit.GetProperty("size").ValueKind == JsonValueKind.Null
           && fileHit.GetProperty("size").GetInt64() == new FileInfo(accent).Length
           && fileHit.GetProperty("modifiedUtc").GetString() == File.GetLastWriteTimeUtc(accent).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            "3.3 the folder is marked as one; the file's size and UTC date are the disk's");

        Ok(Paths(Find(new { query = "svfs", kind = "folders" }, es)).SequenceEqual(new[] { sub }), "3.4 kind folders: only the folder");
        r = Find(new { query = "svfs", kind = "files" }, es);
        Ok(Paths(r).Count == 3 && r.GetProperty("total").GetInt64() == 3, "3.5 kind files: the 3 files");
        Ok(Paths(Find(new { query = "alpha one" }, es)).Count == 2 && Paths(Find(new { query = "\"alpha one\"" }, es)).Count == 1,
            "3.6 two words match in any order (2 files); the quoted phrase only as written (1)");
        Ok(Paths(Find(new { query = "café €5" }, es)).SequenceEqual(new[] { accent }), "3.7 searching for the accent and the euro sign finds the file");
        Ok(Paths(Find(new { query = "svfs *.tmx" }, es)).Count == 2 && Paths(Find(new { query = "svfs ext:docx" }, es)).Count == 1
           && Paths(Find(new { query = "svfs !alpha" }, es)).Count == 2 && Paths(Find(new { query = "docx|naïve svfs" }, es)).Count == 2,
            "3.8 Everything's syntax: *.tmx, ext:, ! for not, | for or");
        r = Find(new { query = "svfs", kind = "files", sort = "modified" }, es);
        Ok(Paths(r).Last() == Path.Combine(live, "svfs alpha one.tmx"), "3.9 sort modified: the file dated 2020 comes last");
        r = Find(new { query = "svfs", limit = 2 }, es);
        Ok(Paths(r).Count == 2 && r.GetProperty("total").GetInt64() == 4 && r.GetProperty("note").GetString()!.Contains("2 of 4"),
            "3.10 limit 2 of 4: the real count is reported");
        r = Find(new { query = "svfs", folder = sub }, es);
        Ok(Paths(r).SequenceEqual(new[] { accent }), "3.11 'folder' narrows the search to the subfolder");
        r = Find(new { query = "svfs-no-such-file-name" }, es);
        Ok(IsOk(r) && r.GetProperty("total").GetInt64() == 0, "3.12 no matches: an empty answer");

        // Attempts to reach the sibling folder through the search language.
        var reached = 0;
        foreach (var q in new[]
                 {
                     "outside", "svfs outside", "zzz|outside", "zzz | outside", "zzz > | < outside", "zzz>|<outside", "path:" + Path.GetFileName(outside) + " svfs",
                     "<svfs> | <outside>", "parent:" + outside, "..\\" + Path.GetFileName(outside) + "\\ svfs", "infolder:" + outside, "*outside*",
                 })
        {
            r = Find(new { query = q }, es);
            if (IsOk(r) && (Paths(r).Any(p => !FileSearch.IsInside(p, _tmp)) || Paths(r).Any(p => p.Contains("svfs outside")))) reached++;
            if (IsOk(r) && r.GetProperty("total").GetInt64() > 4) reached++;
        }
        Ok(reached == 0, "3.13 twelve tries to reach the sibling folder through Everything's search language: nothing from it is returned or counted");

        // Names only. First that the real Everything would look inside files if it
        // were asked to, then that find_files never asks it.
        var direct = FileSearch.RunEs(es.EsPath, new[] { "-get-result-count", "-path", live, "content:xyz" }, 8000);
        Console.WriteLine("INFO  3.13b the real es.exe, asked directly, " + (direct.Output.Trim() == "1" ? "does" : "does not") + " find a file by its text");
        Ok(new[] { "content:xyz", "svfs content:xyz", "zzz|content:xyz", "\"content:xyz\"", "file:content:xyz", "utf8content:xyz" }
                .All(q => Reason(Find(new { query = q }, es)) == "bad_query"),
            "3.13c the same through find_files, six ways: refused every time");

        // The switch question, on the real es.exe.
        var marker = Path.Combine(live, "control.csv");
        var control = FileSearch.RunEs(es.EsPath, new[] { "-n", "1", "-path", live, "svfs", "-export-csv", marker }, 8000);
        var controlWorked = File.Exists(marker);
        Ok(control.ExitCode == 0 && controlWorked, "3.14 control: given -export-csv as a switch of its own, the real es.exe does write a file (so the next checks can see one)");
        try { File.Delete(marker); } catch { }

        var raw = Path.Combine(live, "raw.csv");
        FileSearch.RunEs(es.EsPath, new[] { "-n", "1", "-path", live, "svfs\" -export-csv " + raw + " \"svfs" }, 8000);
        Console.WriteLine("INFO  3.15 one argument with a quote in it, handed to the real es.exe directly (not through find_files): "
                          + (File.Exists(raw) ? "the file WAS written - a quote lets a switch out, which is why find_files never passes one on"
                                              : "no file written by this version of es.exe"));
        try { File.Delete(raw); } catch { }

        var target = Path.Combine(live, "injected.csv");
        var tries = new[]
        {
            "-export-csv " + target, "/export-csv " + target, "svfs -export-csv " + target, "svfs /export-csv " + target,
            "svfs\" -export-csv " + target + " \"svfs", "svfs\\\" -export-csv " + target + " \\\"svfs", "\" -export-csv " + target,
            "svfs \"-export-csv " + target + "\"", "svfs \"x -export-csv " + target + "\"", "svfs \"x\\\" -export-txt " + target + "\"",
            "svfs\t-export-csv\t" + target, "svfs ^-export-csv " + target, "svfs|-export-csv " + target, "svfs \"\" -export-csv " + target,
            "svfs -export-json " + target, "svfs -export-efu " + target, "svfs -export-txt " + target, "svfs -save-settings", "svfs \"x -save-settings\"",
        };
        var accepted = 0;
        foreach (var q in tries)
            if (Reason(Find(new { query = q }, es)) != "bad_query") accepted++;
        var after = Directory.GetFiles(live, "*", SearchOption.AllDirectories).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Ok(!File.Exists(target) && after.Count == 3,
            "3.16 " + tries.Length + " queries trying to add a file-writing switch, through find_files to the real es.exe: no file appeared ("
            + (tries.Length - accepted) + " refused, " + accepted + " searched as plain text)");
        var still = FileSearch.RunEs(es.EsPath, new[] { "-get-everything-version" }, 8000);
        Ok(still.ExitCode == 0, "3.17 Everything is still running and answering afterwards");
    }
}
