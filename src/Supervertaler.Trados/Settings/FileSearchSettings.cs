using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Supervertaler.Trados.Settings
{
    /// <summary>
    /// The two settings of the MCP server's find_files tool: whether file
    /// search is allowed, and the folders that may be searched.
    ///
    /// <para>Kept in a file of their own, <c>&lt;data folder&gt;\settings\file-search.json</c>,
    /// and not in the plugin's settings.json: the MCP server program reads them
    /// on every call and must find them when Trados Studio is not running, and
    /// the same program serves memoQ, which has no business parsing this
    /// plugin's settings. The reader is <c>FileSearch.LoadSettings</c> in
    /// src\Supervertaler.McpServer; tools\file_search_test.ps1 checks that it
    /// reads what this class writes.</para>
    ///
    /// <para>No file means off. A file that cannot be read also means off.</para>
    /// </summary>
    [DataContract]
    public class FileSearchSettings
    {
        [DataMember(Name = "enabled")]
        public bool Enabled { get; set; }

        [DataMember(Name = "folders")]
        public List<string> Folders { get; set; } = new List<string>();

        public static string FilePath => PathIn(UserDataPath.Root);

        internal static string PathIn(string dataFolder) =>
            Path.Combine(dataFolder, "settings", "file-search.json");

        public static FileSearchSettings Load() => Load(FilePath);

        internal static FileSearchSettings Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new FileSearchSettings();
                var bytes = Supervertaler.Core.AtomicFile.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                {
                    var read = (FileSearchSettings)new DataContractJsonSerializer(typeof(FileSearchSettings)).ReadObject(ms);
                    if (read == null) return new FileSearchSettings();
                    if (read.Folders == null) read.Folders = new List<string>();
                    return read;
                }
            }
            catch
            {
                // Unreadable is off, here as in the server.
                return new FileSearchSettings();
            }
        }

        /// <summary>
        /// Writes the settings, unless nothing would change (so a person who
        /// never touches file search never gets the file). False when the file
        /// could not be written; <paramref name="problem"/> then says why.
        /// </summary>
        public bool Save(out string problem) => Save(FilePath, out problem);

        internal bool Save(string path, out string problem)
        {
            problem = null;
            var folders = Clean(Folders);
            var before = Load(path);
            if (before.Enabled == Enabled && before.Folders.SequenceEqual(folders, StringComparer.Ordinal)
                && (File.Exists(path) || (!Enabled && folders.Count == 0)))
                return true;

            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(FileSearchSettings))
                    .WriteObject(ms, new FileSearchSettings { Enabled = Enabled, Folders = folders });
                bytes = ms.ToArray();
            }

            string why = null;
            var outcome = Supervertaler.Core.AtomicFile.Write(path, bytes, true, m => why = m);
            if (outcome == Supervertaler.Core.AtomicFile.Outcome.Written) return true;
            problem = why ?? "the file could not be written";
            return false;
        }

        /// <summary>Trimmed, without blanks, without the same folder twice.</summary>
        internal static List<string> Clean(IEnumerable<string> folders)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var f in folders ?? Enumerable.Empty<string>())
            {
                var t = (f ?? "").Trim();
                if (t.Length > 3) t = t.TrimEnd('\\', '/');
                if (t.Length > 0 && seen.Add(t)) result.Add(t);
            }
            return result;
        }
    }
}
