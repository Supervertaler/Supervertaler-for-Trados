using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Supervertaler.McpServer;

/// <summary>
/// find_files: files and folders by NAME, inside the folders the user has
/// allowed, through the user's own copy of Everything (voidtools) and its
/// command line tool es.exe. Read-only: paths, sizes and dates come back,
/// never contents, and nothing can be opened, changed or deleted.
///
/// <para>Stateless. Each call reads the two settings from
/// <c>&lt;data folder&gt;\settings\file-search.json</c>, starts es.exe once or
/// twice per folder searched, and keeps nothing afterwards. Never more than
/// <see cref="MaxLimit"/> results per folder are held.</para>
///
/// <para><b>What was measured on ES 1.1.1.40 (17 Dec 2026), and why the code is
/// shaped as it is:</b></para>
/// <list type="bullet">
/// <item>es.exe does not use the arguments Windows hands it: it reads the raw
/// command line and splits it itself. A double quote only switches quoting on
/// and off, and a backslash before it means nothing. So the way .NET escapes a
/// quote inside an argument (<c>\"</c>) does NOT hold: the one argument
/// <c>x" -export-csv C:\out.csv "y</c> wrote the file. Hence
/// <see cref="Tokenize"/>: the query is split into words here, a quote may only
/// wrap a whole phrase, and no quote character is ever passed on. What reaches
/// es.exe is either a bare word with no space and no quote, or a phrase that
/// .NET wraps in exactly two quotes.</item>
/// <item>A word starting with <c>-</c> or <c>/</c> is a switch (some write
/// files, save settings or close Everything), so such a word is refused, also
/// inside a phrase.</item>
/// <item>Everything's search language has functions that look INSIDE files, and
/// this tool promises names only. So a colon is accepted only after one of the
/// few functions in <see cref="NameFunctions"/>; a list of what is allowed, not
/// of what is not, because Everything adds functions and users can define their
/// own.</item>
/// <item>Several <c>-path</c> switches are combined as AND (no results), so
/// each folder is searched with a call of its own.</item>
/// <item>Output through a pipe is in the console code page unless
/// <c>-cp 65001</c> is given (not in es.exe's help; in its source). Without it
/// an accent or a euro sign comes back as "?".</item>
/// <item><c>-json</c> prints nothing at all for no results, and
/// <c>-get-result-count</c> is capped by <c>-n</c>, so the count is a call of
/// its own, made only when the page came back full.</item>
/// <item>Exit code 8 means both "Everything is not running" and "its index had
/// not loaded within -timeout": es.exe does not tell them apart, so this looks
/// for the Everything process to choose the message.</item>
/// </list>
///
/// <para>Not done: Everything 1.5 (alpha) answers under an instance name of its
/// own. No machine with 1.5 was at hand to check the name, so no
/// <c>-instance</c> is sent and 1.5 alone is not found.</para>
/// </summary>
public static class FileSearch
{
    public const string ToolName = "find_files";

    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 500;
    internal const int TotalTimeoutMs = 10_000;
    private const int IndexWaitMs = 5_000;
    private const int MaxQueryChars = 500;
    private const int MaxOutputBytes = 8 * 1024 * 1024;
    private const int DirectoryAttribute = 0x10;

    public const string Description =
        "Find files and folders by name on this computer, inside the folders the user has allowed in "
        + "Supervertaler's settings. Read-only: it returns full paths, sizes and dates, never what is "
        + "in a file, and it cannot open, change or delete anything. It searches names, not text inside "
        + "files, through the user's own copy of the program Everything. Every word of the query must "
        + "appear in the name, in any order; wrap an exact phrase in double quotes; Everything's own "
        + "wildcards and ext:, size:, dm:, dc:, a|b for either and !word work too; its other functions are "
        + "refused. The answer gives the total number of "
        + "matches as well as the ones returned: when there are more, narrow the query. It is off until "
        + "the user switches it on; when it is off, the answer says where. Works without the "
        + "translation program running.";

    public const string SchemaJson =
        "{\"type\":\"object\",\"properties\":{"
        + "\"query\":{\"type\":\"string\",\"description\":\"Words that must appear in the file or folder name. "
        + "Examples: PROJ-001 tmx; *.sdltm; \\\"final version\\\" ext:docx. A word may not start with - or /.\"},"
        + "\"folder\":{\"type\":\"string\",\"description\":\"Optional. Search only this folder (full path) and "
        + "what is under it. It must be one of the allowed folders or lie inside one.\"},"
        + "\"kind\":{\"type\":\"string\",\"enum\":[\"any\",\"files\",\"folders\"],\"description\":\"Files, folders or both. Default: any.\"},"
        + "\"sort\":{\"type\":\"string\",\"enum\":[\"name\",\"modified\"],\"description\":\"name (default), or modified for newest first.\"},"
        + "\"limit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":500,\"description\":\"How many results to return. Default 50, at most 500.\"}"
        + "},\"required\":[\"query\"],\"additionalProperties\":false}";

    // ── settings ────────────────────────────────────────────────────────

    /// <summary>The two settings, as the plugin's settings page wrote them.</summary>
    internal sealed record Settings(bool Enabled, IReadOnlyList<string> Folders, bool Unreadable);

    /// <summary>
    /// In the shared data folder, not under trados\ or memoq\: the same server
    /// program serves both, and it must find the file with neither running.
    /// </summary>
    internal static string SettingsPath() =>
        Path.Combine(BridgeClient.SharedRootSource.Root, "settings", "file-search.json");

    /// <summary>A missing file is "off". A file that cannot be read or parsed is
    /// also off, and says so: a broken file must never count as permission.</summary>
    internal static Settings LoadSettings(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Settings(false, Array.Empty<string>(), false);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new Settings(false, Array.Empty<string>(), true);

            var enabled = root.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            var folders = new List<string>();
            if (root.TryGetProperty("folders", out var f) && f.ValueKind == JsonValueKind.Array)
                foreach (var item in f.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                        folders.Add(s);
            return new Settings(enabled, folders, false);
        }
        catch
        {
            return new Settings(false, Array.Empty<string>(), true);
        }
    }

    // ── the tool ────────────────────────────────────────────────────────

    public static string Invoke(IReadOnlyDictionary<string, JsonElement> args)
        => Invoke(args, SettingsPath(), FindEs(), TotalTimeoutMs);

    /// <summary>The same, with the settings file, es.exe and the time limit given. Test seam.</summary>
    internal static string Invoke(IReadOnlyDictionary<string, JsonElement> args, string settingsPath,
        EsLocation es, int totalTimeoutMs)
    {
        var settings = LoadSettings(settingsPath);
        if (settings.Unreadable)
            return Fail("settings_unreadable",
                "File search is off: its settings file could not be read. The user can set it again in "
                + WhereToTurnOn() + ".");
        if (!settings.Enabled)
            return Fail("off",
                "File search is switched off. The user can switch it on, and list the folders that may be "
                + "searched, in " + WhereToTurnOn() + ". Until then no file or folder names can be looked up.");

        var allowed = AllowedRoots(settings.Folders);
        if (allowed.Count == 0)
            return Fail("no_folders",
                "File search is switched on, but no folders are allowed yet. The user can list the folders "
                + "that may be searched in " + WhereToTurnOn() + ".");

        var query = Text(args, "query");
        var problem = Tokenize(query, out var words);
        if (problem != null) return Fail("bad_query", problem);

        var kind = (Text(args, "kind") ?? "any").Trim().ToLowerInvariant();
        if (kind is not ("any" or "files" or "folders"))
            return Fail("bad_argument", "kind must be \"any\", \"files\" or \"folders\".");

        var sort = (Text(args, "sort") ?? "name").Trim().ToLowerInvariant();
        if (sort is not ("name" or "modified"))
            return Fail("bad_argument", "sort must be \"name\" or \"modified\".");

        var limit = DefaultLimit;
        if (args.TryGetValue("limit", out var lim) && lim.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (!(lim.ValueKind == JsonValueKind.Number && lim.TryGetInt32(out limit))
                && !(lim.ValueKind == JsonValueKind.String && int.TryParse(lim.GetString(), out limit)))
                return Fail("bad_argument", "limit must be a whole number from 1 to " + MaxLimit + ".");
            limit = Math.Clamp(limit, 1, MaxLimit);
        }

        // The folder to search: the one asked for, if it is allowed, else every allowed one.
        IReadOnlyList<string> roots = allowed;
        var folderArg = Text(args, "folder");
        if (!string.IsNullOrWhiteSpace(folderArg))
        {
            var wanted = NormalizeFolder(folderArg, expandShortNames: true);
            // One message for "outside the list" and "not a folder path at all":
            // the answer must not say whether a folder exists.
            if (wanted == null || !allowed.Any(a => IsInside(wanted, a)))
                return Fail("folder_not_allowed",
                    "That folder is not one of the folders the user has allowed for file search, and is not "
                    + "inside one. Leave 'folder' out to search every allowed folder.");
            roots = new[] { wanted };
        }

        if (es.EsPath == null)
            return Fail("everything_missing", es.EverythingFound
                ? "File search needs es.exe, the command line tool of the program Everything. Everything is "
                  + "installed on this computer, but es.exe was not found next to it. It is a separate free "
                  + "download from https://www.voidtools.com/downloads/ (\"Download Everything Command-line "
                  + "Interface\") and belongs in the same folder as Everything.exe."
                : "File search needs the program Everything (voidtools) and its command line tool es.exe, "
                  + "and neither was found on this computer. Both are free downloads from "
                  + "https://www.voidtools.com/downloads/; es.exe belongs in the same folder as Everything.exe.");

        var clock = Stopwatch.StartNew();
        var hits = new List<Hit>();
        long total = 0;

        foreach (var root in roots)
        {
            var remaining = totalTimeoutMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) return TimedOut();

            var page = RunEs(es.EsPath, SearchArguments(root, kind, sort, limit, words), remaining);
            if (Failure(page) is { } failed) return failed;

            if (!TryParseResults(page.Output, out var found))
                return Fail("bad_output",
                    "Everything answered with something that could not be read as a result list, so nothing "
                    + "is returned.");

            // The real guard. es.exe was asked for this folder only, but the query
            // is in Everything's own search language, so what comes back is checked
            // one by one. A single path outside means the query reached out, and
            // then the count cannot be trusted either: nothing is returned, and the
            // answer does not say how many were outside.
            var outside = found.Count(h => !IsInside(h.Path, root));
            if (outside > 0)
            {
                Console.Error.WriteLine(
                    $"find_files: {outside} result(s) lay outside the folder searched; the answer was withheld.");
                return Fail("outside_allowed_folders",
                    "This search returned something outside the allowed folders, so nothing is returned. "
                    + "Search by words from the file name. If an ordinary search does this, the folder may be "
                    + "listed under another name than its real location (a mapped drive or a link): the user "
                    + "can list it by its real path.");
            }

            hits.AddRange(found);

            if (found.Count < limit)
            {
                total += found.Count;
                continue;
            }

            // A full page: ask how many there are in all.
            remaining = totalTimeoutMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) return TimedOut();
            var count = RunEs(es.EsPath, CountArguments(root, kind, words), remaining);
            if (Failure(count) is { } countFailed) return countFailed;
            if (!long.TryParse(count.Output.Trim(), out var n) || n < found.Count)
                return Fail("bad_output",
                    "Everything answered with something that could not be read as a count, so nothing is returned.");
            total += n;
        }

        // One folder: Everything's own order. Several: each came sorted, so put
        // them in one order and keep the first 'limit'.
        if (roots.Count > 1)
        {
            hits = (sort == "modified"
                    ? hits.OrderByDescending(h => h.ModifiedUtc ?? DateTime.MinValue)
                          .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
                    : hits.OrderBy(h => Path.GetFileName(h.Path), StringComparer.OrdinalIgnoreCase)
                          .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase))
                .Take(limit).ToList();
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            total,
            returned = hits.Count,
            results = hits.Select(h => new
            {
                path = h.Path,
                isFolder = h.IsFolder,
                size = h.IsFolder ? null : h.Size,
                modifiedUtc = h.ModifiedUtc?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            }),
            note = total > hits.Count
                ? $"{hits.Count} of {total} matches shown. Narrow the query, or name a folder, to see the rest."
                : total == 0 ? NothingFound(roots) : null,
        }, WriteOptions);
    }

    /// <summary>An empty answer says where it looked, so that "not found" is not
    /// passed on as "does not exist".</summary>
    private static string NothingFound(IReadOnlyList<string> roots) =>
        "No matches. Only these folders, and what is under them, were searched: "
        + string.Join("; ", roots) + ". The file or folder may still exist elsewhere on this computer: "
        + "tell the user which folders were searched, not that it does not exist.";

    private static string? Failure(EsRun run)
    {
        if (run.StartError) return Fail("everything_missing",
            "es.exe, the command line tool of the program Everything, could not be started.");
        if (run.TimedOut) return TimedOut();
        if (run.TooLarge) return Fail("bad_output",
            "Everything answered with far more than was asked for, so nothing is returned.");
        if (run.ExitCode == 0) return null;

        if (run.ExitCode == 8)
            return EverythingRunning()
                ? Fail("no_answer",
                    "Everything is running but did not answer within five seconds. It may still be loading "
                    + "its index: try again in a moment. If it keeps happening, Everything may be running as "
                    + "administrator or as another user, or it is the 1.5 alpha version, which this tool does "
                    + "not reach yet.")
                : Fail("not_running",
                    "The program Everything must be running for file search, and it is not. Ask the user to "
                    + "start Everything, then try again.");

        if (run.ExitCode is 4 or 6)
            return Fail("es_too_old",
                "The copy of es.exe on this computer did not accept the request (its error " + run.ExitCode
                + "). It is probably an older version; the current one is a free download from "
                + "https://www.voidtools.com/downloads/ (\"Download Everything Command-line Interface\").");

        return Fail("es_failed", "es.exe, Everything's command line tool, failed with its error "
                                 + run.ExitCode + ". Nothing is returned.");
    }

    private static string TimedOut() => Fail("timeout",
        "Everything did not finish within ten seconds, so the search was stopped. Try again, or name a "
        + "folder to search fewer places.");

    private static string WhereToTurnOn() => BridgeClient.IsMemoQ
        ? "Supervertaler for Trados (Settings > AI Settings > External AI assistants (MCP) > Allow file "
          + "search); Supervertaler for memoQ has no such setting of its own yet"
        : "Trados Studio: Supervertaler's Settings > AI Settings > External AI assistants (MCP) > Allow file search";

    // ── the query ───────────────────────────────────────────────────────

    /// <summary>
    /// Splits the query into the words and phrases that go to es.exe, one
    /// argument each. Returns what is wrong with it, or null. See the class
    /// comment for why a quote never leaves this method and a leading - or /
    /// is refused.
    /// </summary>
    internal static string? Tokenize(string? query, out List<string> words)
    {
        words = new List<string>();
        if (string.IsNullOrWhiteSpace(query))
            return "query is required: one or more words from the file or folder name.";
        if (query.Length > MaxQueryChars)
            return "The query is too long (at most " + MaxQueryChars + " characters).";

        const string quoteRule =
            "A double quote may only wrap a whole phrase, with a space or the end of the query after it, "
            + "for example: \"final version\" ext:docx.";

        var i = 0;
        while (i < query.Length)
        {
            var c = query[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            string word;
            if (c == '"')
            {
                var close = query.IndexOf('"', i + 1);
                if (close < 0) return "The query has an opening double quote without a closing one. " + quoteRule;
                if (close + 1 < query.Length && !char.IsWhiteSpace(query[close + 1])) return quoteRule;
                word = query.Substring(i + 1, close - i - 1).Trim();
                i = close + 1;
                if (word.Length == 0) continue;
            }
            else
            {
                var start = i;
                while (i < query.Length && !char.IsWhiteSpace(query[i])) i++;
                word = query.Substring(start, i - start);
                if (word.Contains('"')) return quoteRule;
            }

            if (word.Any(char.IsControl))
                return "The query contains a control character, which cannot be searched for.";
            if (word[0] is '-' or '/')
                return "A word in the query may not start with - or / (\"" + word + "\"): Everything would "
                     + "read it as a command, not as text to find. Leave the sign out; to exclude a word, "
                     + "put ! in front of it.";
            if (RefusedFunction(word))
                return "In a query, a colon may only follow one of these: " + string.Join(", ", NameFunctions.Select(f => f + ":"))
                     + ". Everything's other search functions are not available here (\"" + word + "\"); this tool finds "
                     + "names, never what is in a file. To search one folder, use 'folder'.";
            words.Add(word);
        }

        return words.Count == 0 ? "query is required: one or more words from the file or folder name." : null;
    }

    /// <summary>The functions of Everything's search language that may be used:
    /// file type, size, date modified, date created, files only, folders only.
    /// All of them are about what the tool returns anyway.</summary>
    internal static readonly string[] NameFunctions = { "ext", "size", "dm", "dc", "file", "folder" };

    /// <summary>
    /// Whether the word uses a function that is not in <see cref="NameFunctions"/>.
    /// Every colon is looked at, with the letters, digits and other name
    /// characters straight before it: a colon after anything else, or after
    /// nothing, is refused too. No file or folder name can contain a colon, so
    /// no ordinary search is lost.
    /// </summary>
    internal static bool RefusedFunction(string word)
    {
        for (var colon = word.IndexOf(':'); colon >= 0; colon = word.IndexOf(':', colon + 1))
        {
            var start = colon;
            while (start > 0 && !(char.IsWhiteSpace(word[start - 1]) || word[start - 1] is '!' or '<' or '>' or '|' or ':')) start--;
            var name = word.Substring(start, colon - start);
            if (!NameFunctions.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// The complete argument list of a search. Only these switches are ever
    /// sent: -cp, -json, -n, -size, -size-format, -dm, -date-format,
    /// -attributes, -sort, -timeout, -path, /ad, /a-d, -get-result-count.
    /// </summary>
    internal static List<string> SearchArguments(string root, string kind, string sort, int limit,
        IReadOnlyList<string> words)
    {
        var a = new List<string>
        {
            "-cp", "65001", "-json", "-n", limit.ToString(),
            "-size", "-size-format", "1", "-dm", "-date-format", "3", "-attributes",
            "-sort", sort == "modified" ? "date-modified-descending" : "name-ascending",
            "-timeout", IndexWaitMs.ToString(),
            "-path", root,
        };
        if (kind == "files") a.Add("/a-d");
        else if (kind == "folders") a.Add("/ad");
        a.AddRange(words);
        return a;
    }

    internal static List<string> CountArguments(string root, string kind, IReadOnlyList<string> words)
    {
        var a = new List<string> { "-get-result-count", "-timeout", IndexWaitMs.ToString(), "-path", root };
        if (kind == "files") a.Add("/a-d");
        else if (kind == "folders") a.Add("/ad");
        a.AddRange(words);
        return a;
    }

    // ── folders ─────────────────────────────────────────────────────────

    /// <summary>The allowed folders in one form, without the ones that lie
    /// inside another (searching both would count their files twice).</summary>
    internal static List<string> AllowedRoots(IEnumerable<string> folders)
    {
        var all = folders.Select(f => NormalizeFolder(f, expandShortNames: true))
            .Where(f => f != null).Select(f => f!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(f => !all.Any(o => !string.Equals(o, f, StringComparison.OrdinalIgnoreCase) && IsInside(f, o)))
            .ToList();
    }

    /// <summary>
    /// A folder path in the one form everything is compared in: absolute, with
    /// ".." resolved, backslashes, no trailing separator (except "C:\"), no
    /// \\?\ prefix, and short (8.3) names written out where the folder exists.
    /// Null for anything that is not a full path on a drive or a network share.
    /// </summary>
    internal static string? NormalizeFolder(string? raw, bool expandShortNames)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var p = raw.Trim().Replace('/', '\\');
        if (p.Contains('"') || p.Any(char.IsControl)) return null;

        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);

        var isDrive = p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\';
        var isShare = p.StartsWith(@"\\", StringComparison.Ordinal) && p.Length > 2 && p[2] is not ('?' or '.' or '\\');
        if (!isDrive && !isShare) return null;

        try { p = Path.GetFullPath(p); }
        catch { return null; }

        if (expandShortNames && p.Contains('~')) p = LongPath(p);

        var rootLength = Path.GetPathRoot(p)?.Length ?? 0;
        while (p.Length > rootLength && p[^1] == '\\') p = p.Substring(0, p.Length - 1);
        return p;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or
    /// lies under it. Both in <see cref="NormalizeFolder"/>'s form. "C:\Jobs2"
    /// is not inside "C:\Jobs": the separator is part of the comparison.</summary>
    internal static bool IsInside(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = root.EndsWith('\\') ? root : root + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, StringBuilder longPath, uint size);

    private static string LongPath(string path)
    {
        try
        {
            var sb = new StringBuilder(1024);
            var n = GetLongPathNameW(path, sb, (uint)sb.Capacity);
            if (n > sb.Capacity)
            {
                sb = new StringBuilder((int)n + 1);
                n = GetLongPathNameW(path, sb, (uint)sb.Capacity);
            }
            return n > 0 && n <= sb.Capacity ? sb.ToString() : path;
        }
        catch { return path; }
    }

    // ── results ─────────────────────────────────────────────────────────

    internal sealed record Hit(string Path, bool IsFolder, long? Size, DateTime? ModifiedUtc);

    /// <summary>All of it or none of it: one entry that is not what was asked
    /// for makes the whole answer unreadable. Nothing at all is "no results".</summary>
    internal static bool TryParseResults(string output, out List<Hit> hits)
    {
        hits = new List<Hit>();
        if (string.IsNullOrWhiteSpace(output)) return true;
        try
        {
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
            var parsed = new List<Hit>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return false;
                if (!item.TryGetProperty("filename", out var name) || name.ValueKind != JsonValueKind.String) return false;
                var raw = name.GetString();
                if (string.IsNullOrEmpty(raw)) return false;

                // A folder ends in a separator, and has the directory attribute.
                var isFolder = raw.EndsWith('\\');
                if (item.TryGetProperty("attributes", out var attr) && attr.ValueKind == JsonValueKind.Number
                    && attr.TryGetInt64(out var bits))
                    isFolder = (bits & DirectoryAttribute) != 0;

                var path = NormalizeFolder(raw, expandShortNames: false);
                if (path == null) return false;

                long? size = item.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
                             && s.TryGetInt64(out var bytes) ? bytes : null;
                DateTime? modified = item.TryGetProperty("date_modified", out var d) && d.ValueKind == JsonValueKind.String
                                     && DateTime.TryParse(d.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                                         System.Globalization.DateTimeStyles.AdjustToUniversal
                                         | System.Globalization.DateTimeStyles.AssumeUniversal, out var when)
                    ? when : null;
                parsed.Add(new Hit(path, isFolder, size, modified));
            }
            hits = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ── es.exe ──────────────────────────────────────────────────────────

    internal sealed record EsLocation(string? EsPath, bool EverythingFound);

    internal sealed record EsRun(int ExitCode, string Output, bool TimedOut, bool TooLarge, bool StartError);

    /// <summary>
    /// es.exe next to the installed Everything.exe, else on the PATH. Never
    /// downloaded, never bundled, never the current folder.
    /// </summary>
    internal static EsLocation FindEs()
    {
        var folders = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(@"SOFTWARE\voidtools\Everything");
                    if (key?.GetValue("InstallLocation") is string s && !string.IsNullOrWhiteSpace(s)) folders.Add(s.Trim());
                }
                catch { /* no such key, or not readable: try the next place */ }
            }
        }
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var pf = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(pf)) folders.Add(Path.Combine(pf, "Everything"));
        }

        var everythingFound = false;
        foreach (var folder in folders)
        {
            try
            {
                var es = Path.Combine(folder, "es.exe");
                if (File.Exists(es)) return new EsLocation(es, true);
                if (File.Exists(Path.Combine(folder, "Everything.exe"))) everythingFound = true;
            }
            catch { }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = dir.Trim().Trim('"');
                if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed)) continue;
                var es = Path.Combine(trimmed, "es.exe");
                if (File.Exists(es)) return new EsLocation(es, true);
            }
            catch { }
        }

        return new EsLocation(null, everythingFound);
    }

    /// <summary>Replaced by tools\FileSearchCheck to produce both answers to exit code 8.</summary>
    internal static Func<bool> EverythingRunning = IsEverythingRunning;

    private static bool IsEverythingRunning()
    {
        foreach (var name in new[] { "Everything", "Everything64" })
        {
            Process[] found;
            try { found = Process.GetProcessesByName(name); }
            catch { continue; }
            foreach (var p in found) p.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Starts es.exe with an argument list (no shell, no command string), waits
    /// at most <paramref name="timeoutMs"/>, and ends the process whatever
    /// happened: on success it has already gone, on a hang, an oversized answer
    /// or an exception it is killed here.
    /// </summary>
    internal static EsRun RunEs(string esPath, IReadOnlyList<string> arguments, int timeoutMs)
    {
        var psi = new ProcessStartInfo(esPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(esPath) ?? "",
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        Process? p = null;
        try
        {
            try { p = Process.Start(psi); }
            catch { return new EsRun(-1, "", false, false, true); }
            if (p == null) return new EsRun(-1, "", false, false, true);

            try { p.StandardInput.Close(); } catch { }
            _ = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var reading = ReadCapped(p.StandardOutput.BaseStream);

            // Whichever comes first: the answer is complete, it is too large, or time is up.
            var clock = Stopwatch.StartNew();
            var exited = false;
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                if (reading.IsCompleted && reading.Status == TaskStatus.RanToCompletion && reading.Result.TooLarge)
                    return new EsRun(-1, "", false, true, false);
                if (p.WaitForExit(50)) { exited = true; break; }
            }
            if (!exited) return new EsRun(-1, "", true, false, false);

            if (!reading.Wait(2000) || reading.Result.TooLarge)
                return new EsRun(-1, "", !reading.IsCompleted, reading.IsCompleted, false);

            string text;
            try
            {
                var bytes = reading.Result.Bytes;
                var skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, skip, bytes.Length - skip);
            }
            catch
            {
                // Not UTF-8: an answer that cannot be trusted letter for letter.
                return new EsRun(p.ExitCode, "\0", false, false, false);
            }
            return new EsRun(p.ExitCode, text, false, false, false);
        }
        catch
        {
            return new EsRun(-1, "", false, false, true);
        }
        finally
        {
            if (p != null)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(2000); } catch { }
                p.Dispose();
            }
        }
    }

    private static async Task<(byte[] Bytes, bool TooLarge)> ReadCapped(Stream stream)
    {
        var all = new MemoryStream();
        var buffer = new byte[64 * 1024];
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (all.Length + n > MaxOutputBytes) return (Array.Empty<byte>(), true);
                all.Write(buffer, 0, n);
            }
        }
        catch
        {
            // The pipe closed under us (the process was killed): what there is, is all there is.
        }
        return (all.ToArray(), false);
    }

    // ── helpers ─────────────────────────────────────────────────────────

    private static string? Text(IReadOnlyDictionary<string, JsonElement> args, string name) =>
        args.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Fail(string reason, string message) =>
        JsonSerializer.Serialize(new { ok = false, reason, error = message }, WriteOptions);

    // Paths are returned as they are (é, €), not as \u escapes: the reader is a
    // model, and an escaped path is one more thing to get wrong when repeating it.
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
