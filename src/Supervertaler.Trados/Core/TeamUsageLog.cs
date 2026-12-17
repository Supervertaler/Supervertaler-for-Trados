using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Supervertaler.Core;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Copies one person's usage lines from their own ledger
    /// (<c>trados\usage\usage-YYYY-MM.jsonl</c>) to the team folder, as CSV:
    /// <c>&lt;team folder&gt;\usage-logs\usage_YYYY-MM_&lt;user&gt;_&lt;computer&gt;.csv</c>.
    ///
    /// <para><b>The ledger is the master; the team file is a copy that catches
    /// up.</b> Nothing is queued: what is still to copy is worked out each time
    /// from the two files - the id on the team file's last line is looked up in
    /// the ledger and everything after it is appended. So an outage loses
    /// nothing and there is no state that can grow or be left behind by a
    /// crash. The only thing remembered between copies is how far into the
    /// ledger this process has read, and forgetting it costs one reread of a
    /// month's ledger.</para>
    ///
    /// <para><b>One file per person, per computer, per month</b>, so no two
    /// computers ever write the same file: a sync client (Synology Drive,
    /// OneDrive, Dropbox) has nothing to conflict on, and a file left open in
    /// Excel holds up one person's lines only. Two Studio versions open at once
    /// on one computer DO share a file and a ledger. The file's own write lock
    /// is the only lock: whoever opens it for writing reads its last line and
    /// appends what is missing, in the same open handle; the other fails to
    /// open it and finds its lines already there next time.</para>
    ///
    /// <para><b>Never written here:</b> prompt, segment or chat text (the
    /// ledger has none), the provider's error text, and the project, file and
    /// client names. The ledger keeps those last four; the team file must not.
    /// See <see cref="Headers"/>: a column is only ever added at the end.</para>
    ///
    /// <para>A team file is never read whole: its first line (the header) and
    /// its last few kilobytes are, whatever its size.</para>
    /// </summary>
    public sealed class TeamUsageMirror
    {
        public const string FolderName = "usage-logs";

        /// <summary>The columns, in order. Add new ones at the END only: a file
        /// with another header is left alone and a second file started.</summary>
        internal static readonly string[] Headers =
        {
            "id", "timestamp_utc", "user", "computer", "product", "app_version", "task",
            "provider", "model", "memory_bank", "input_tokens", "input_cache_read",
            "input_cache_write", "output_tokens", "chars", "cost_usd", "cost_known",
            "source", "duration_s", "ok"
        };

        internal static string HeaderLine => string.Join(",", Headers);

        private const int TailBytes = 8192;

        private readonly string _usageDir;
        private readonly string _teamFolder;
        private readonly string _user;
        private readonly string _computer;

        // Per ledger file: how many of its bytes this process has dealt with.
        // Advanced only after a successful copy, so everything of ours before
        // it is in the team file.
        private readonly Dictionary<string, long> _read = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public TeamUsageMirror(string usageDir, string teamFolder, string user, string computer)
        {
            _usageDir = usageDir;
            _teamFolder = teamFolder;
            _user = user ?? "";
            _computer = computer ?? "";
        }

        public sealed class Result
        {
            /// <summary>Lines appended to the team folder by this call.</summary>
            public int Written;
            /// <summary>Why a month could not be copied; null when all went well.</summary>
            public string Problem;
        }

        /// <summary>
        /// Copies what is missing for the month of <paramref name="nowUtc"/> and
        /// the month before. Lines older than <paramref name="sinceUtc"/> (when
        /// the person agreed to share) are never copied. May block for as long
        /// as a dead network share takes to answer: call it from a background
        /// thread only. Never throws.
        /// </summary>
        public Result Flush(DateTime sinceUtc, DateTime nowUtc)
        {
            var result = new Result();
            try
            {
                if (string.IsNullOrWhiteSpace(_teamFolder) || !Path.IsPathRooted(_teamFolder))
                {
                    result.Problem = "No team folder is set.";
                    return result;
                }
                // The team folder itself is never created: a missing one is an
                // unplugged drive or a share that is down, not a new folder.
                if (!Directory.Exists(_teamFolder))
                {
                    result.Problem = "The team folder cannot be found: " + _teamFolder;
                    return result;
                }

                var thisMonth = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                foreach (var month in new[] { thisMonth.AddMonths(-1), thisMonth })
                {
                    // A month that ended before the person agreed has nothing to share.
                    if (month.AddMonths(1) <= sinceUtc) continue;
                    try { result.Written += CopyMonth(month, sinceUtc); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                                               || ex is NotSupportedException || ex is System.Security.SecurityException)
                    {
                        result.Problem = ex.Message;
                    }
                }
            }
            catch (Exception ex) { result.Problem = ex.Message; }
            return result;
        }

        private int CopyMonth(DateTime month, DateTime sinceUtc)
        {
            var ledger = Path.Combine(_usageDir, "usage-" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".jsonl");
            if (!File.Exists(ledger)) return 0;

            long done;
            _read.TryGetValue(ledger, out done);
            long length = new FileInfo(ledger).Length;
            if (length < done) done = 0;          // the ledger was replaced by a shorter one: start over
            var dir = Path.Combine(_teamFolder, FolderName);

            // Nothing new in the ledger and the team file still there: the
            // ordinary case between requests, and it touches nothing remote
            // but one existence check.
            if (length == done && done > 0 && TeamFileExists(dir, month)) return 0;

            Directory.CreateDirectory(dir);
            using (var team = OpenTeamFile(dir, month))
            {
                bool empty = team.Length == 0;
                // A deleted or emptied team file gets the whole month again.
                if (empty) done = 0;

                long newDone;
                var fresh = ReadLedger(ledger, done, out newDone);

                string lastId = empty ? null : LastId(team);
                int from = 0;
                bool known = false;
                if (lastId != null)
                {
                    for (int i = fresh.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(fresh[i].Id, lastId, StringComparison.Ordinal)) { from = i + 1; known = true; break; }
                    }
                }
                // Reading from the ledger's start and the team file ends on a
                // line the ledger does not have (someone edited the file, or
                // it holds lines only): nothing old is repeated, only what
                // comes after this moment is added.
                if (lastId != null && !known && done == 0) from = fresh.Count;

                var sb = new StringBuilder();
                int written = 0;
                if (empty) sb.Append(HeaderLine).Append("\r\n");
                else if (!EndsWithNewline(team)) sb.Append("\r\n");     // a line cut short by a full disk

                for (int i = from; i < fresh.Count; i++)
                {
                    var r = fresh[i];
                    if (!IsMine(r)) continue;
                    DateTime ts;
                    if (UsageReader.TryParseTs(r.Ts, out ts) && ts < sinceUtc) continue;
                    sb.Append(CsvLine(r, _user, _computer)).Append("\r\n");
                    written++;
                }

                if (written > 0 || empty)
                {
                    var bytes = (empty ? new UTF8Encoding(true) : new UTF8Encoding(false)).GetBytes(sb.ToString());
                    if (empty)
                    {
                        // With the byte-order mark Excel needs to read UTF-8.
                        var bom = new UTF8Encoding(true).GetPreamble();
                        team.Write(bom, 0, bom.Length);
                    }
                    team.Seek(0, SeekOrigin.End);
                    team.Write(bytes, 0, bytes.Length);
                    team.Flush(true);
                }

                _read[ledger] = newDone;
                return written;
            }
        }

        private bool IsMine(UsageRecord r)
        {
            // Lines from before 216 name nobody: they are taken as this person's.
            if (string.IsNullOrEmpty(r.User) && string.IsNullOrEmpty(r.Computer)) return true;
            return string.Equals(r.User ?? "", _user, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Computer ?? "", _computer, StringComparison.OrdinalIgnoreCase);
        }

        // ── The ledger ───────────────────────────────────────────────────────

        /// <summary>The complete lines of the ledger from byte <paramref name="from"/>.
        /// A last line another process is still writing is left for next time.</summary>
        private static List<UsageRecord> ReadLedger(string path, long from, out long upTo)
        {
            var list = new List<UsageRecord>();
            byte[] data;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (from > fs.Length) from = 0;
                fs.Seek(from, SeekOrigin.Begin);
                data = new byte[fs.Length - from];
                int got = 0;
                while (got < data.Length)
                {
                    int n = fs.Read(data, got, data.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < data.Length) Array.Resize(ref data, got);
            }

            int start = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != (byte)'\n') continue;
                var line = Encoding.UTF8.GetString(data, start, i - start).Trim();
                start = i + 1;
                if (line.Length == 0) continue;
                var rec = UsageReader.Deserialize(line);
                if (rec != null && !string.IsNullOrEmpty(rec.Id)) list.Add(rec);
            }
            upTo = from + start;
            return list;
        }

        // ── The team file ────────────────────────────────────────────────────

        private string TeamFileName(DateTime month, int n)
        {
            return "usage_" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "_" + FileSafe(_user) + "_"
                 + FileSafe(_computer) + (n > 1 ? "_" + n.ToString(CultureInfo.InvariantCulture) : "") + ".csv";
        }

        private bool TeamFileExists(string dir, DateTime month)
        {
            for (int n = 1; n <= 9; n++)
                if (File.Exists(Path.Combine(dir, TeamFileName(month, n)))) return true;
            return false;
        }

        /// <summary>
        /// Opens this person's file for the month, for writing, shut to other
        /// writers. A file whose header is another version's is left as it is
        /// and the next name (<c>…_2.csv</c>) is used. Throws IOException when
        /// the file is held by something else (Excel, a sync client, the other
        /// Studio): the caller tries again later.
        /// </summary>
        private FileStream OpenTeamFile(string dir, DateTime month)
        {
            for (int n = 1; ; n++)
            {
                var path = Path.Combine(dir, TeamFileName(month, n));
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                try
                {
                    if (fs.Length == 0 || n >= 9 || FirstLine(fs) == HeaderLine) return fs;
                }
                catch { fs.Dispose(); throw; }
                fs.Dispose();
            }
        }

        private static string FirstLine(FileStream fs)
        {
            var buf = new byte[(int)Math.Min(fs.Length, 2048)];
            fs.Seek(0, SeekOrigin.Begin);
            int got = fs.Read(buf, 0, buf.Length);
            var text = new UTF8Encoding(false).GetString(buf, 0, got).TrimStart('\uFEFF');
            int nl = text.IndexOf('\n');
            return (nl >= 0 ? text.Substring(0, nl) : text).TrimEnd('\r');
        }

        private static byte[] Tail(FileStream fs)
        {
            int size = (int)Math.Min(fs.Length, TailBytes);
            var buf = new byte[size];
            fs.Seek(-size, SeekOrigin.End);
            int got = 0;
            while (got < size)
            {
                int n = fs.Read(buf, got, size - got);
                if (n <= 0) break;
                got += n;
            }
            return buf;
        }

        private static bool EndsWithNewline(FileStream fs)
        {
            if (fs.Length == 0) return true;
            fs.Seek(-1, SeekOrigin.End);
            return fs.ReadByte() == '\n';
        }

        /// <summary>The id (first column) of the last COMPLETE line; null when
        /// there is none but the header.</summary>
        private static string LastId(FileStream fs)
        {
            var tail = Tail(fs);
            int end = tail.Length;
            // Drop a last line that has no line break: it was cut short.
            while (end > 0 && tail[end - 1] != (byte)'\n') end--;
            while (end > 0)
            {
                int lineEnd = end - 1;                       // the '\n'
                int lineStart = lineEnd;
                while (lineStart > 0 && tail[lineStart - 1] != (byte)'\n') lineStart--;
                // A line that starts at the very beginning of a partial tail may be cut at the front.
                bool whole = lineStart > 0 || tail.Length == fs.Length;
                var line = Encoding.UTF8.GetString(tail, lineStart, lineEnd - lineStart).Trim().TrimStart('\uFEFF');
                end = lineStart;
                if (line.Length == 0) continue;
                if (!whole) return null;
                int comma = line.IndexOf(',');
                var id = comma > 0 ? line.Substring(0, comma) : line;
                return id == Headers[0] ? null : id;
            }
            return null;
        }

        // ── One line ─────────────────────────────────────────────────────────

        /// <summary>One ledger record as a CSV line. Deliberately has no access
        /// to the error text or the project, file and client names.</summary>
        internal static string CsvLine(UsageRecord r, string user, string computer)
        {
            var inv = CultureInfo.InvariantCulture;
            long input = (long)r.InputRegular + r.InputCacheRead + r.InputCacheWrite;
            var fields = new[]
            {
                Text(r.Id), Text(r.Ts),
                Text(string.IsNullOrEmpty(r.User) ? user : r.User),
                Text(string.IsNullOrEmpty(r.Computer) ? computer : r.Computer),
                Text(r.Product), Text(r.AppVersion), Text(r.Task), Text(r.Provider), Text(r.Model),
                Text(r.MemoryBank),
                input.ToString(inv), r.InputCacheRead.ToString(inv), r.InputCacheWrite.ToString(inv),
                r.Output.ToString(inv),
                r.Characters.HasValue ? r.Characters.Value.ToString(inv) : "",
                r.CostUsd.ToString("0.######", inv),
                r.CostKnown ? "true" : "false",
                Text(r.Source),
                r.DurationS.ToString("0.###", inv),
                r.Ok ? "true" : "false"
            };
            return string.Join(",", fields);
        }

        /// <summary>A text field: no line breaks (one record, one line - the
        /// catch-up reads the file by lines), not read as a formula by a
        /// spreadsheet, quoted when it holds a comma or a quote.</summary>
        internal static string Text(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            if (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@' || s[0] == '\t') s = "'" + s;
            if (s.IndexOfAny(new[] { ',', '"' }) >= 0) return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        /// <summary>A user or computer name as part of a file name.</summary>
        internal static string FileSafe(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "unknown";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s.Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '-');
            return sb.Length > 60 ? sb.ToString(0, 60) : sb.ToString();
        }
    }

    /// <summary>
    /// The running copy to the team folder: the setting, one background worker
    /// and the pause after a failure. <see cref="Signal"/> is all the rest of
    /// the plugin calls, and it returns at once - a translation never waits
    /// for the team folder.
    /// </summary>
    public static class TeamUsageLog
    {
        /// <summary>After a failed copy, how long before the team folder is tried again.</summary>
        internal static TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

        private static readonly object _gate = new object();
        private static bool _running;          // a worker is copying
        private static bool _again;            // asked again while it was
        private static DateTime _notBeforeUtc = DateTime.MinValue;
        private static TeamUsageMirror _mirror;
        private static string _mirrorKey;

        /// <summary>When lines last reached the team folder (or it was found up to date), UTC; null before the first time.</summary>
        public static DateTime? LastOkUtc { get; private set; }
        /// <summary>Why the last copy failed; null when it worked.</summary>
        public static string Problem { get; private set; }
        /// <summary>Since when copies have been failing, UTC.</summary>
        public static DateTime? ProblemSinceUtc { get; private set; }

        /// <summary>The folder the files go to when a team folder is set; null otherwise.</summary>
        public static string Folder
        {
            get
            {
                var team = SupervertalerPaths.TeamFolder;
                return string.IsNullOrWhiteSpace(team) ? null : Path.Combine(team, TeamUsageMirror.FolderName);
            }
        }

        /// <summary>The first moment of the current UTC month: what a person
        /// agrees to share from when they tick the box.</summary>
        public static string StartOfThisMonth()
        {
            var now = DateTime.UtcNow;
            return new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Says there may be something to copy: after each line written to the
        /// ledger, and once at start-up. Returns at once. At most one worker
        /// runs; a call while it runs makes it look once more when it is done.
        /// </summary>
        public static void Signal()
        {
            try
            {
                var ai = SettingsService.Current?.AiSettings;
                if (ai == null || !ai.TeamUsageLog || !ai.IsUsageLogEnabled) return;

                lock (_gate)
                {
                    if (_running) { _again = true; return; }
                    if (DateTime.UtcNow < _notBeforeUtc) return;
                    _running = true;
                    _again = false;
                }
                var worker = new Thread(Work) { IsBackground = true, Name = "Supervertaler team usage log" };
                worker.Start();
            }
            catch
            {
                lock (_gate) { _running = false; }
            }
        }

        private static void Work()
        {
            try
            {
                while (true)
                {
                    bool ok = CopyOnce();
                    lock (_gate)
                    {
                        if (!ok) _notBeforeUtc = DateTime.UtcNow + RetryAfter;
                        if (!ok || !_again) { _running = false; return; }
                        _again = false;
                    }
                }
            }
            catch
            {
                lock (_gate) { _running = false; _notBeforeUtc = DateTime.UtcNow + RetryAfter; }
            }
        }

        private static bool CopyOnce()
        {
            var ai = SettingsService.Current?.AiSettings;
            if (ai == null || !ai.TeamUsageLog) return true;

            // The configured team folder, whether or not this session's banks
            // fell back from it at start-up: unlike the banks, the log can
            // start working again halfway through a session.
            var team = SupervertalerPaths.TeamFolder;
            if (string.IsNullOrWhiteSpace(team)) return true;

            DateTime since;
            if (!UsageReader.TryParseTs(ai.TeamUsageLogSince, out since))
            {
                var now = DateTime.UtcNow;
                since = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            }

            var usageDir = UserDataPath.UsageDir;
            var key = usageDir + "|" + team;
            TeamUsageMirror mirror;
            lock (_gate)
            {
                if (_mirror == null || _mirrorKey != key)
                {
                    _mirror = new TeamUsageMirror(usageDir, team, Environment.UserName, Environment.MachineName);
                    _mirrorKey = key;
                }
                mirror = _mirror;
            }

            var result = mirror.Flush(since, DateTime.UtcNow);
            if (result.Problem == null)
            {
                LastOkUtc = DateTime.UtcNow;
                Problem = null;
                ProblemSinceUtc = null;
                return true;
            }
            if (Problem == null)
            {
                ProblemSinceUtc = DateTime.UtcNow;
                DiagnosticLog.WriteAlways("TeamUsageLog", "Could not write to the team folder: " + result.Problem);
            }
            Problem = result.Problem;
            return false;
        }

        /// <summary>One line for Settings: where things stand, or null when there is nothing to say yet.</summary>
        public static string StatusLine()
        {
            if (Problem != null)
                return "Not written since " + (ProblemSinceUtc ?? DateTime.UtcNow).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)
                     + ": " + Problem.TrimEnd().TrimEnd('.') + ". Your lines are kept in your own log and are added when the folder can be written to again.";
            if (LastOkUtc.HasValue)
                return "Up to date at " + LastOkUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) + ".";
            return null;
        }
    }
}
