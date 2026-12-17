using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Supervertaler.Trados.Settings
{
    /// <summary>
    /// Central resolver for all file-system paths used by the Supervertaler for Trados plugin.
    ///
    /// Both Supervertaler Workbench and this plugin share a single user-data root folder
    /// (default: ~/Supervertaler/).  The root is stored as "user_data_path" in a shared
    /// config pointer at %APPDATA%\Supervertaler\config.json – the same file Workbench
    /// reads and writes.
    ///
    /// Folder layout under the root:
    ///   prompt_library/     – prompt .md files shared between both products
    ///   resources/          – supervertaler.db (shared termbase, if present)
    ///   licence/            – the licence every product shares (core's SupervertalerLicence)
    ///   workbench/          – Supervertaler Workbench-specific data
    ///     settings/         – Workbench settings files
    ///   trados/
    ///     settings/         – Trados plugin settings
    ///       settings.json   – plugin preferences
    ///       license.json    – the licence before it was shared; now only read, once, as the source of a copy
    ///       chat_history.json – AI Assistant chat history
    ///     projects/         – per-project settings overlays
    ///
    /// Call <see cref="NeedsFirstRunSetup"/> before any path access to check whether the
    /// user has ever configured a data folder.  The first-run dialog calls
    /// <see cref="SetRoot"/> once to persist the chosen path and reset cached values.
    /// </summary>
    public static class UserDataPath
    {
        // Shared config pointer – same file used by Supervertaler Workbench
        private static readonly string ConfigFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Supervertaler", "config.json");

        // Legacy plugin-only directory (pre-unification)
        internal static readonly string LegacyDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Supervertaler.Trados");

        // Lazily resolved root; reset to null by SetRoot()
        private static string _root;

        // ── Root ─────────────────────────────────────────────────────

        /// <summary>
        /// Root of the shared Supervertaler user-data folder.
        ///
        /// Delegates to Supervertaler.Core rather than resolving it here: the
        /// memoQ plugin needs the same answer, and two implementations of "where
        /// does this user keep their data" is exactly the pair that would
        /// eventually disagree.
        /// </summary>
        public static string Root => SupervertalerPaths.Root;

        /// <summary>
        /// True when no config.json pointer exists yet (first run, no folder chosen).
        /// The caller should show <see cref="Controls.SetupDialog"/> in this case.
        /// </summary>
        public static bool NeedsFirstRunSetup => !File.Exists(ConfigFile);

        // ── Shared directories ───────────────────────────────────────

        /// <summary>Prompt .md files shared between Workbench and the Trados plugin.</summary>
        public static string PromptLibraryDir => SupervertalerPaths.PromptLibraryDir;

        /// <summary>Shared resources folder (supervertaler.db lives here).</summary>
        public static string ResourcesDir => SupervertalerPaths.ResourcesDir;

        /// <summary>
        /// Per-product runtime state for the Trados plugin (bridge handshake
        /// files, lockfiles, ephemeral state). Cleared on every plugin start
        /// and stop – nothing persistent should live here.
        /// </summary>
        public static string TradosRuntimeDir => Path.Combine(Root, "trados", "runtime");

        /// <summary>
        /// Handshake file written by <c>SupervertalerBridge</c> while the bridge
        /// is listening. Contains <c>port</c>, <c>token</c>, <c>pid</c>, and
        /// <c>startedAt</c> so external clients (notably Supervertaler
        /// Workbench's Sidekick Chat) can discover and authenticate to the
        /// bridge. Deleted on plugin shutdown; readers must validate
        /// <c>pid</c> liveness before trusting it.
        /// </summary>
        public static string SupervertalerBridgeFile => Path.Combine(TradosRuntimeDir, "bridge.json");

        /// <summary>
        /// One handshake file per live Studio process, so two Studio versions
        /// running side by side stay tellable apart. <see cref="SupervertalerBridgeFile"/>
        /// is still written (last writer wins, as before) for older MCP server
        /// exes and for Workbench's Sidekick Chat; new clients enumerate this
        /// folder instead and get <c>studioVersion</c> / <c>projectName</c> with
        /// each entry so they can name the instance they are talking to.
        /// See issue #72.
        /// </summary>
        public static string TradosInstancesDir => Path.Combine(TradosRuntimeDir, "instances");

        /// <summary>Handshake file for one Studio process: <c>bridge-&lt;pid&gt;.json</c>.</summary>
        public static string SupervertalerBridgeInstanceFile(int pid)
            => Path.Combine(TradosInstancesDir, "bridge-" + pid + ".json");

        // ── Memory banks (multi-bank layout) ─────────────────────────
        //
        // The Supervertaler Assistant supports several memory banks side by side,
        // each one a self-contained Obsidian-compatible vault. The on-disk layout is:
        //
        //     <Root>/memory-banks/<bank-name>/
        //
        // where <bank-name> is a filesystem-safe identifier (lowercase letters,
        // digits, hyphens, underscores). The Python Supervertaler Assistant uses
        // the same layout and the same naming rules, so banks created on either
        // side are immediately visible to the other.
        //
        // Backward compatibility:
        //   * Legacy installations have a single-bank layout at one of:
        //         <Root>/memory-bank/     (v1 rename target)
        //         <Root>/supermemory/     (original "SuperMemory" name)
        //     These are detected via <see cref="HasLegacySingleBank"/> and surfaced
        //     by the first-run migration dialog, which moves the whole folder into
        //     <Root>/memory-banks/<user-chosen-name>/ on the user's first session
        //     with a multi-bank-aware build.
        //
        //   * The obsolete single-bank property <see cref="MemoryBankDir"/> still
        //     exists so that any out-of-tree callers keep compiling during the
        //     transition. New code must use <see cref="GetMemoryBankDir"/> with an
        //     explicit bank name (normally <c>AiSettings.ActiveMemoryBankName</c>).

        /// <summary>Default bank name created on fresh installs with no legacy folder.</summary>
        public const string DefaultMemoryBankName = "default";

        /// <summary>
        /// The bank a WRITE goes to, or null when no project bank is chosen.
        ///
        /// <para>There is no "default" bank in the design: only <c>_shared</c>,
        /// loaded for every job, plus an optional project bank (#135). The
        /// setting still falls back to <see cref="DefaultMemoryBankName"/> when
        /// blank, and the settings loader writes that name in, so "default" with
        /// no folder behind it means "nothing chosen". Readers may resolve it -
        /// they find nothing and read <c>_shared</c> - but a writer that did made
        /// the folder: FigureLens wrote figures.md into a new
        /// memory-banks\default on 27 Nov 2026. A real folder called default is
        /// an ordinary bank and is returned as itself.</para>
        /// </summary>
        public static string BankToWriteTo(string activeSetting)
        {
            var name = (activeSetting ?? "").Trim();
            if (name.Length == 0) name = DefaultMemoryBankName;
            if (string.Equals(name, DefaultMemoryBankName, StringComparison.OrdinalIgnoreCase))
            {
                bool exists;
                try { exists = Directory.Exists(GetMemoryBankDir(name)); }
                catch { exists = false; }
                if (!exists) return null;
            }
            return name;
        }

        /// <summary>What a write that cannot ask (an MCP tool) says when
        /// <see cref="BankToWriteTo"/> finds no bank.</summary>
        public const string NoBankChosenForWrite =
            "No memory bank is chosen for this project, so nothing was written. Choose the project's bank in the "
            + "SuperMemory dropdown of the Supervertaler Assistant (or create one named after the project there), then try again.";

        /// <summary>
        /// Full spec-standard folder skeleton created inside every freshly made
        /// memory bank. Mirrors <c>SKELETON_FOLDERS</c> in the Python
        /// <c>supervertaler_assistant.memory_bank</c> module exactly – deviating
        /// would silently break cross-product compatibility because banks are
        /// shared between Workbench, the Python Assistant and this plugin via
        /// the same <c>memory-banks/</c> root.
        /// </summary>
        public static readonly string[] SkeletonFolders = new[]
        {
            "00_INBOX",
            "01_CLIENTS",
            "02_TERMINOLOGY",
            "03_DOMAINS",
            "04_STYLE",
            "05_INDICES",
            "06_TEMPLATES",
        };

        /// <summary>
        /// Root folder containing all memory banks: <c>&lt;Root&gt;/memory-banks/</c>,
        /// or the team folder's when one is set (see SupervertalerPaths.ContentRoot).
        /// Individual banks live in subfolders named after their sanitized bank name.
        /// </summary>
        public static string MemoryBanksRoot => SupervertalerPaths.MemoryBanksDir;

        // ── Team folder ──────────────────────────────────────────────

        /// <summary>
        /// The team folder as config.json says now (null when none), read fresh -
        /// for the settings dialog. What this session actually uses is
        /// SupervertalerPaths.ContentRoot, fixed at start-up.
        /// </summary>
        public static string ConfiguredTeamFolder
        {
            get
            {
                try
                {
                    if (!File.Exists(ConfigFile)) return null;
                    var v = ExtractJsonString(File.ReadAllText(ConfigFile, Encoding.UTF8), "team_folder");
                    return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
                }
                catch { return null; }
            }
        }

        /// <summary>
        /// Saves the team folder (null or blank clears it) in config.json, keeping
        /// every other key. Takes effect at the next start of Trados Studio. The
        /// file also points every Supervertaler product at the data folder, so it
        /// is written to a temporary file first and swapped in: a crash part-way
        /// through must never leave the user's data folder pointer half-written.
        /// </summary>
        public static void SaveTeamFolder(string path) => SaveConfigString("team_folder", (path ?? "").Trim());

        /// <summary>
        /// The data folder as config.json says now, read fresh - differs from
        /// <see cref="Root"/> after a move (or a hand edit) until Trados Studio restarts.
        /// </summary>
        public static string ConfiguredDataFolder => ResolveRoot();

        /// <summary>
        /// Points config.json at a data folder that DataFolderMover has already
        /// copied, for the next start. Deliberately not <see cref="SetRoot"/>: this
        /// session keeps the folder it has open, and unlike SetRoot this throws
        /// when the file cannot be written, so a move is never reported done
        /// without it.
        /// </summary>
        public static void SaveDataFolder(string path) => SaveConfigString("user_data_path", path);

        private static void SaveConfigString(string key, string value)
        {
            var existing = File.Exists(ConfigFile) ? Supervertaler.Core.AtomicFile.ReadAllText(ConfigFile) : "";
            var updated = SetJsonString(existing, key, value, Root);
            // Swapped in by a rename that works while the other products or a sync
            // tool are reading the file. File.Replace refused outright whenever it
            // was open anywhere (it lost project settings and Proofread report
            // state that way in October 2026). Still throws when the write fails.
            var bytes = new UTF8Encoding(false).GetBytes(updated);   // no BOM: Workbench (Python) reads this file too
            string why = null;
            if (Supervertaler.Core.AtomicFile.Write(ConfigFile, bytes, replaceExisting: true, m => why = m)
                != Supervertaler.Core.AtomicFile.Outcome.Written)
                throw new IOException(why ?? (Path.GetFileName(ConfigFile) + " could not be written."));

            // The fixed-name temporary file earlier builds wrote, left behind by
            // every write File.Replace refused.
            try { File.Delete(ConfigFile + ".tmp"); } catch { }
        }

        /// <summary>
        /// Sets one string value in a flat JSON object, keeping everything else as
        /// it is: replaces the value if the key is there, adds the key if not, and
        /// writes a fresh object (with user_data_path, so the data folder is not
        /// lost) when there is nothing to edit.
        /// </summary>
        internal static string SetJsonString(string json, string key, string value, string rootForNewFile)
        {
            string Esc(string v) => (v ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
            var quotedKey = "\"" + key + "\"";
            if (string.IsNullOrWhiteSpace(json) || json.IndexOf('{') < 0 || json.LastIndexOf('}') < 0)
                return string.Equals(key, "user_data_path", StringComparison.OrdinalIgnoreCase)
                    ? "{\n  \"user_data_path\": \"" + Esc(value) + "\"\n}"
                    : "{\n  \"user_data_path\": \"" + Esc(rootForNewFile) + "\",\n  " +
                      quotedKey + ": \"" + Esc(value) + "\"\n}";

            var idx = json.IndexOf(quotedKey, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var colon = json.IndexOf(':', idx + quotedKey.Length);
                var valStart = colon < 0 ? -1 : json.IndexOf('"', colon + 1);
                var valEnd = -1;
                for (int i = valStart + 1; valStart >= 0 && i < json.Length; i++)
                {
                    if (json[i] == '\\') { i++; continue; }
                    if (json[i] == '"') { valEnd = i; break; }
                }
                if (valEnd > valStart)
                    return json.Substring(0, valStart + 1) + Esc(value) + json.Substring(valEnd);
            }

            var close = json.LastIndexOf('}');
            var body = json.Substring(0, close).TrimEnd();
            var comma = body.EndsWith("{") ? "" : ",";
            return body + comma + "\n  " + quotedKey + ": \"" + Esc(value) + "\"\n" + json.Substring(close);
        }

        /// <summary>
        /// Copies this computer's memory banks and prompt library into
        /// <paramref name="teamFolder"/>, for the colleague who sets the team
        /// folder up. Never overwrites: a file already in the team folder is the
        /// team's and wins. Copies, so the user's own folders stay as they were.
        /// Returns the number of files copied.
        /// </summary>
        public static int CopySharedContentTo(string teamFolder)
        {
            int copied = 0;
            foreach (var name in new[] { "memory-banks", "prompt_library" })
            {
                var from = Path.Combine(SupervertalerPaths.ContentRoot, name);
                var to = Path.Combine(teamFolder, name);
                if (!Directory.Exists(from) || string.Equals(Path.GetFullPath(from).TrimEnd('\\'),
                        Path.GetFullPath(to).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                {
                    var rel = file.Substring(from.Length).TrimStart('\\', '/');
                    if (rel.StartsWith(".trash", StringComparison.OrdinalIgnoreCase)) continue;
                    var dest = Path.Combine(to, rel);
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(file, dest);
                    copied++;
                }
            }
            return copied;
        }

        /// <summary>
        /// Resolves the on-disk path for a specific memory bank. The returned path
        /// may or may not exist – callers should check with <see cref="Directory.Exists"/>
        /// and surface a user-facing message if it does not.
        /// </summary>
        /// <param name="bankName">
        /// Bank identifier. If null, empty or whitespace, falls back to
        /// <see cref="DefaultMemoryBankName"/>. The name is sanitized via
        /// <see cref="SanitizeBankName"/> to avoid accidental path traversal –
        /// except for the reserved shared bank, see <see cref="IsSharedBankName"/>.
        /// </param>
        public static string GetMemoryBankDir(string bankName)
        {
            // The shared overlay bank is the one name sanitisation must NOT
            // touch. Its leading underscore is exactly what SanitizeBankName
            // strips - deliberately, so nobody can create a colliding bank from
            // the New-bank dialog - but running an on-disk name through the
            // user-input rule turned "_shared" into "shared" and pointed every
            // caller at a folder that does not exist. Symptoms that fixing this
            // removes: _shared reporting 0 articles in list_supermemory_banks,
            // and selecting it in the toolbar silently emptying the active bank.
            if (IsSharedBankName(bankName))
                return Path.Combine(MemoryBanksRoot, MemoryBankReader.SharedBankName);

            // A bank whose folder is there is read under the folder's own name.
            // The list of banks shows folder names as they are on disk, and a
            // folder made outside the plugin (File Explorer, Obsidian, a copied
            // bank) need not be a name SanitizeBankName would make: run through
            // it, "_draft_Test" became "draft_test", a folder that does not
            // exist, and the bank shown as active sent nothing in any mode, with
            // nothing in the log. Sanitising is for names typed by a user.
            var onDisk = ExistingBankFolderName(bankName);
            if (onDisk != null)
                return Path.Combine(MemoryBanksRoot, onDisk);

            // No such folder: the path it would have. TypedBankName, not
            // SanitizeBankName, so a missing "_draft" is never answered with
            // the folder of a different bank called "draft".
            var safe = TypedBankName(bankName);
            if (string.IsNullOrEmpty(safe))
                safe = DefaultMemoryBankName;
            return Path.Combine(MemoryBanksRoot, safe);
        }

        /// <summary>
        /// The folder name, as it is on disk, of the bank called
        /// <paramref name="bankName"/> under <see cref="MemoryBanksRoot"/>; null
        /// when there is no such folder, or when the name could reach outside
        /// that folder or is one <see cref="ListMemoryBanks"/> never shows (a
        /// path separator, a wildcard or any other character a file name cannot
        /// hold, a leading dot such as <c>..</c> or <c>.trash</c>). The name on
        /// disk, not the one given: Windows matches folder names in any case,
        /// and the reader takes the bank's name from its folder.
        /// </summary>
        internal static string ExistingBankFolderName(string bankName)
        {
            if (string.IsNullOrWhiteSpace(bankName)) return null;
            if (bankName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            if (bankName.StartsWith(".", StringComparison.Ordinal)) return null;
            if (bankName != bankName.Trim()) return null;

            try
            {
                var root = MemoryBanksRoot;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return null;

                // Matched by name, not by listing every bank: a few microseconds,
                // and the same however many banks there are.
                foreach (var dir in new DirectoryInfo(root).GetDirectories(bankName, SearchOption.TopDirectoryOnly))
                {
                    // GetDirectories also matches 8.3 short names; only the real one counts.
                    if (string.Equals(dir.Name, bankName, StringComparison.OrdinalIgnoreCase))
                        return dir.Name;
                }
            }
            catch
            {
                // A banks folder that cannot be looked at: fall back to the sanitised name.
            }
            return null;
        }

        /// <summary>
        /// Whether a prompt for the bank at <paramref name="bankDir"/> has
        /// anything to read: the bank itself, or the <c>_shared</c> bank beside
        /// it, which goes with every bank. The one rule for every reader -
        /// translations, the chat, AutoPrompt and the MCP tools.
        ///
        /// <para>A project with no bank of its own resolves to the default bank,
        /// which most data folders do not have. That is not an error and must not
        /// hide <c>_shared</c>: each reader used to stop when the bank's own
        /// folder was missing, so such a project sent no house rules at all while
        /// the toolbar and the chat said the shared bank was in use.
        /// <see cref="MemoryBankReader.LoadContext"/> has always read
        /// <c>_shared</c> beside a bank that is not there.</para>
        /// </summary>
        public static bool HasBankToRead(string bankDir)
        {
            try
            {
                if (string.IsNullOrEmpty(bankDir)) return false;
                var reader = new MemoryBankReader(bankDir);
                if (reader.VaultExists) return true;
                if (reader.IsSharedBank) return false;   // it is its own shared bank, and it is empty

                var root = Path.GetDirectoryName(bankDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return !string.IsNullOrEmpty(root)
                    && new MemoryBankReader(Path.Combine(root, MemoryBankReader.SharedBankName)).VaultExists;
            }
            catch
            {
                return false;   // a folder that cannot be looked at has nothing to read
            }
        }

        /// <summary>
        /// True when the name refers to the reserved shared bank
        /// (<see cref="MemoryBankReader.SharedBankName"/>), which is loaded
        /// alongside every other bank rather than being a bank of its own.
        /// Deliberately does NOT sanitize: the whole point is that this name
        /// survives the sanitiser unchanged.
        /// </summary>
        public static bool IsSharedBankName(string bankName)
        {
            return !string.IsNullOrWhiteSpace(bankName) &&
                   string.Equals(bankName.Trim(), MemoryBankReader.SharedBankName,
                                 StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Enumerates the names of memory banks currently present under
        /// <see cref="MemoryBanksRoot"/>. Returns an empty list if the root does not
        /// exist yet. The list is sorted alphabetically (case-insensitive) so the
        /// toolbar dropdown shows banks in a stable order.
        /// </summary>
        public static List<string> ListMemoryBanks()
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(MemoryBanksRoot))
                    return result;

                foreach (var dir in Directory.GetDirectories(MemoryBanksRoot))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name)) continue;
                    // Skip hidden/system folders (e.g. .trash created by Obsidian)
                    if (name.StartsWith(".")) continue;
                    result.Add(name);
                }
            }
            catch
            {
                // Non-fatal – return whatever we managed to enumerate
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>
        /// Normalises a user-typed bank name into a filesystem-safe identifier.
        /// Mirrors the Python Assistant's rules exactly: converts to lowercase,
        /// replaces whitespace with hyphens, and strips any character that is not
        /// a lowercase letter, digit, hyphen or underscore. Returns an empty string
        /// if nothing valid remains.
        /// </summary>
        public static string SanitizeBankName(string raw)
        {
            return CleanBankName(raw, keepEdgeUnderscores: false);
        }

        /// <summary>
        /// The folder name for a bank name the USER typed (New memory bank,
        /// Rename): <see cref="SanitizeBankName"/>, except that underscores at
        /// the start and end are kept. A leading underscore is a naming habit
        /// (it sorts a bank to the end of the list), and since 215 a folder is
        /// read under whatever name it has, so there is nothing to protect by
        /// removing it. Names derived from a project name keep using
        /// <see cref="SanitizeBankName"/>: existing banks are named that way.
        /// A name with no letter or digit gives an empty string.
        /// </summary>
        public static string TypedBankName(string raw)
        {
            return CleanBankName(raw, keepEdgeUnderscores: true);
        }

        private static string CleanBankName(string raw, bool keepEdgeUnderscores)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch) && ch < 128)
                    sb.Append(ch);
                else if (ch == '-' || ch == '_')
                    sb.Append(ch);
                else if (char.IsWhiteSpace(ch))
                    sb.Append('-');
                // Everything else (punctuation, non-ASCII letters, …) is dropped.
            }

            // Trim separators from the ends. Hyphens always go (they are mostly
            // what a stray space became); underscores stay when the user typed them.
            if (!keepEdgeUnderscores) return sb.ToString().Trim('-', '_');

            var cleaned = sb.ToString().Trim('-');
            foreach (var ch in cleaned)
                if (char.IsLetterOrDigit(ch)) return cleaned;
            return string.Empty;   // only separators: not a name
        }

        /// <summary>
        /// The folder name New memory bank makes for <paramref name="rawName"/>:
        /// the sanitised name, except that the shared bank keeps its underscore.
        /// <see cref="SanitizeBankName"/> strips it, so typing <c>_shared</c> used
        /// to make an ordinary bank called "shared", which is never sent as the
        /// shared one. One rule for the dialog's preview and the folder it makes.
        /// </summary>
        public static string NewBankFolderName(string rawName)
        {
            return IsSharedBankName(rawName) ? MemoryBankReader.SharedBankName : TypedBankName(rawName);
        }

        /// <summary>
        /// Makes the shared bank when there is none, so nobody has to know it is
        /// a folder they must create by hand. Until 2026-10-23 nothing did, in
        /// either product, and the only route was File Explorer. Supervertaler for
        /// memoQ does the same at its own start.
        ///
        /// <para>Only when the folder is missing. A bank that exists is the
        /// translator's, and a file they deleted from it stays deleted.</para>
        ///
        /// <para>Costs no tokens: the files are core's skeletons, and the reader
        /// leaves out a file that is still exactly one, so the bank adds nothing
        /// to a prompt until someone writes in it.</para>
        ///
        /// <para>Not while an old single-folder bank waits to be moved: the
        /// migration is offered only while <c>memory-banks\</c> does not exist,
        /// and making <c>_shared</c> would create it and end the offer for good.
        /// And only inside Studio. Tests load this assembly into PowerShell, and
        /// must never write the translator's real banks.</para>
        ///
        /// <para>Called once per start, in the background. A failure is logged and
        /// the start carries on.</para>
        /// </summary>
        public static void EnsureSharedMemoryBank()
        {
            try { if (!InStudio) return; }
            catch { return; }

            EnsureSharedMemoryBank(MemoryBanksRoot,
                m => Supervertaler.Trados.Core.DiagnosticLog.WriteAlways("SuperMemory", m));
        }

        /// <summary><see cref="EnsureSharedMemoryBank()"/> under a given banks
        /// folder, for tests.</summary>
        internal static void EnsureSharedMemoryBank(string banksRoot, Action<string> log)
        {
            try
            {
                if (string.IsNullOrEmpty(banksRoot) || NeedsLegacyBankMigration) return;
                var dir = Path.Combine(banksRoot, MemoryBankReader.SharedBankName);
                if (Directory.Exists(dir)) return;

                Directory.CreateDirectory(dir);
                var problem = WriteNewBankSkeleton(dir, MemoryBankReader.SharedBankName);
                log?.Invoke(problem == null
                    ? "Made the shared memory bank at " + dir
                    : "Made the shared memory bank at " + dir + ", but " + problem);
            }
            catch (Exception ex)
            {
                // Never worth failing a start over: without the folder the shared
                // bank simply contributes nothing, which is what it does empty.
                log?.Invoke("Could not make the shared memory bank: " + ex.Message);
            }
        }

        /// <summary>True inside Trados Studio's own process (SDLTradosStudio.exe
        /// in every version).</summary>
        private static bool InStudio =>
            System.Diagnostics.Process.GetCurrentProcess().ProcessName
                .StartsWith("SDLTradosStudio", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Path to the legacy single-bank folder, if one exists. Checks both the
        /// v1 rename target (<c>memory-bank/</c>) and the original
        /// <c>supermemory/</c> name. Returns null if neither is present.
        /// </summary>
        public static string LegacySingleBankPath
        {
            get
            {
                var v1 = Path.Combine(Root, "memory-bank");
                if (Directory.Exists(v1)) return v1;

                var v0 = Path.Combine(Root, "supermemory");
                if (Directory.Exists(v0)) return v0;

                return null;
            }
        }

        /// <summary>True when a legacy single-bank folder is present on disk.</summary>
        public static bool HasLegacySingleBank => LegacySingleBankPath != null;

        /// <summary>
        /// True when the plugin should prompt the user to name their existing
        /// single-bank vault and move it into the new multi-bank layout. This is
        /// only the case when a legacy folder exists AND the multi-bank root does
        /// not (to avoid asking again if the user already migrated from Python).
        /// </summary>
        public static bool NeedsLegacyBankMigration =>
            HasLegacySingleBank && !Directory.Exists(MemoryBanksRoot);

        /// <summary>
        /// Moves the legacy single-bank folder into the new multi-bank layout at
        /// <c>&lt;Root&gt;/memory-banks/&lt;newName&gt;/</c>. The operation is atomic
        /// from the user's perspective: on success the legacy folder no longer
        /// exists and <see cref="ListMemoryBanks"/> includes the new name. On
        /// failure the legacy folder is left untouched and <paramref name="error"/>
        /// describes what went wrong.
        /// </summary>
        public static bool TryMigrateLegacySingleBank(string newName, out string error)
        {
            error = null;
            var src = LegacySingleBankPath;
            if (src == null)
            {
                error = "No legacy memory-bank folder was found to migrate.";
                return false;
            }

            var safeName = SanitizeBankName(newName);
            if (string.IsNullOrEmpty(safeName))
            {
                error = "The name must contain at least one lowercase letter, digit, hyphen or underscore.";
                return false;
            }

            var dst = GetMemoryBankDir(safeName);
            if (Directory.Exists(dst))
            {
                error = "A memory bank named '" + safeName + "' already exists at:\n  " + dst;
                return false;
            }

            try
            {
                Directory.CreateDirectory(MemoryBanksRoot);
                // Directory.Move fails across volumes, but src and dst live under the
                // same Root so this is always a plain rename on the same volume.
                Directory.Move(src, dst);
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not move\n  " + src + "\nto\n  " + dst + "\n\n" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Creates a fresh memory bank at <c>&lt;Root&gt;/memory-banks/&lt;name&gt;/</c>
        /// with the full <see cref="SkeletonFolders"/> layout. The user-supplied
        /// name is sanitised via <see cref="SanitizeBankName"/>, and the resulting
        /// identifier is returned via <paramref name="sanitisedName"/> so the
        /// caller can pre-select it in the toolbar dropdown afterwards.
        /// </summary>
        /// <param name="rawName">Name typed by the user; may contain spaces, mixed case, etc.</param>
        /// <param name="sanitisedName">
        /// On success, the filesystem-safe identifier actually used for the
        /// folder name. On failure, an empty string.
        /// </param>
        /// <param name="error">Human-readable error message on failure, otherwise null.</param>
        /// <returns>True if the bank folder and its skeleton were created; false otherwise.</returns>
        public static bool TryCreateMemoryBank(string rawName, out string sanitisedName, out string error)
        {
            sanitisedName = string.Empty;
            error = null;

            var safeName = NewBankFolderName(rawName);
            if (string.IsNullOrEmpty(safeName))
            {
                error = "The name must contain at least one letter or digit.";
                return false;
            }

            // The name as cleaned, never looked up: safeName holds only
            // a-z, 0-9, hyphens and underscores, so it cannot leave the root.
            var target = Path.Combine(MemoryBanksRoot, safeName);
            if (Directory.Exists(target))
            {
                error = IsSharedBankName(safeName)
                    ? "The shared memory bank '" + safeName + "' already exists. It is sent with every request, "
                      + "under whichever bank is active, so there is no need to create it or switch to it."
                    : "A memory bank named '" + safeName + "' already exists at:\n  " + target;
                return false;
            }

            var made = false;
            try
            {
                Directory.CreateDirectory(MemoryBanksRoot);
                Directory.CreateDirectory(target);
                made = true;
                // The skeleton reports a file it could not write rather than
                // throwing (right for _shared at start-up, which tries again next
                // time). A bank made here would be a folder without its files,
                // reported as created, so a write that went in next would land in
                // half a bank: it counts as failing.
                var problem = WriteNewBankSkeleton(target, safeName);
                if (problem != null) throw new IOException(problem);

                sanitisedName = safeName;
                return true;
            }
            catch (Exception ex)
            {
                // No half-made bank: a folder without its files is still listed
                // as a bank, and the next write would go into it.
                if (made)
                {
                    try { Directory.Delete(target, true); } catch { }
                }
                error = "Could not create memory bank at\n  " + target + "\n\n" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Renames a memory bank by moving its folder.
        ///
        /// <para><b>The caller must also update
        /// <c>AiSettings.ActiveMemoryBankName</c> if this bank was the active
        /// one.</b> That setting stores a NAME, so a rename leaves it pointing
        /// at a folder that no longer exists - and the reader treats a missing
        /// bank as an empty one, so SuperMemory would quietly contribute nothing
        /// to every prompt. Nothing would say so.</para>
        ///
        /// <para><c>_shared</c> cannot be renamed: the reader looks it up by
        /// that exact name to load it alongside the active bank.</para>
        /// </summary>
        public static bool TryRenameMemoryBank(string oldName, string rawNewName,
            out string sanitisedName, out string error)
        {
            sanitisedName = string.Empty;
            error = null;

            if (string.IsNullOrWhiteSpace(oldName))
            {
                error = "No memory bank was selected.";
                return false;
            }

            if (string.Equals(oldName, MemoryBankReader.SharedBankName,
                    StringComparison.OrdinalIgnoreCase))
            {
                error = "The '" + MemoryBankReader.SharedBankName + "' bank cannot be renamed - "
                      + "it is loaded alongside every other bank by that exact name.";
                return false;
            }

            var safeName = TypedBankName(rawNewName);
            if (string.IsNullOrEmpty(safeName))
            {
                error = "The name must contain at least one letter or digit.";
                return false;
            }

            // TypedBankName keeps a leading underscore, so "_shared" can now be
            // typed here. That name is the shared bank's and nothing else's.
            if (IsSharedBankName(safeName))
            {
                error = "'" + MemoryBankReader.SharedBankName + "' is the name of the shared memory bank, "
                      + "which is sent with every request. Choose another name.";
                return false;
            }

            if (string.Equals(safeName, oldName, StringComparison.Ordinal))
            {
                error = null;              // nothing to do, and not a failure
                sanitisedName = oldName;
                return true;
            }

            var source = GetMemoryBankDir(oldName);
            // The new name as typed and sanitised, never looked up on disk: for a
            // case-only rename (Acme -> acme) the lookup would find the old folder
            // itself, and the move would have nowhere to go.
            var target = Path.Combine(MemoryBanksRoot, safeName);

            if (!Directory.Exists(source))
            {
                error = "That memory bank no longer exists at\n  " + source;
                return false;
            }

            // Case-only renames would fail the Exists check on Windows, so let
            // those through: the move below takes them in two steps.
            if (Directory.Exists(target) &&
                !string.Equals(safeName, oldName, StringComparison.OrdinalIgnoreCase))
            {
                error = "A memory bank named '" + safeName + "' already exists.";
                return false;
            }

            try
            {
                if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                {
                    // Case only (Acme -> acme). .NET Framework refuses a move whose
                    // paths differ only in case ("Source and destination path must
                    // be different"), so it goes through a temporary name, and back
                    // to the old one if the second step fails.
                    // A dot name, which no list of banks shows, for the moment it exists.
                    var step = Path.Combine(MemoryBanksRoot, ".renaming-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.Move(source, step);
                    try { Directory.Move(step, target); }
                    catch
                    {
                        try { Directory.Move(step, source); } catch { /* the error below names the bank */ }
                        throw;
                    }
                }
                else
                {
                    Directory.Move(source, target);
                }
                sanitisedName = safeName;
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not rename the memory bank.\n\n" + ex.Message
                      + "\n\nIf Obsidian or another program has a file open in it, close that first.";
                return false;
            }
        }

        /// <summary>
        /// Removes a memory bank by moving it into <c>memory-banks/.trash/</c>.
        ///
        /// <para>Moved rather than deleted, and deliberately not to the Recycle
        /// Bin. A bank is months of accumulated decisions; recovering it should
        /// not depend on the Recycle Bin being enabled for that drive, or on the
        /// user finding it there. <see cref="ListMemoryBanks"/> already skips
        /// dot-prefixed folders, so the bank disappears from every list while
        /// staying restorable by renaming the folder back.</para>
        ///
        /// <para>Timestamped, so deleting two banks of the same name does not
        /// destroy the first.</para>
        /// </summary>
        public static bool TryDeleteMemoryBank(string name, out string movedTo, out string error)
        {
            movedTo = string.Empty;
            error = null;

            if (string.IsNullOrWhiteSpace(name))
            {
                error = "No memory bank was selected.";
                return false;
            }

            if (string.Equals(name, MemoryBankReader.SharedBankName,
                    StringComparison.OrdinalIgnoreCase))
            {
                error = "The '" + MemoryBankReader.SharedBankName + "' bank cannot be deleted - "
                      + "it holds the defaults loaded alongside every other bank.";
                return false;
            }

            var source = GetMemoryBankDir(name);
            if (!Directory.Exists(source))
            {
                error = "That memory bank no longer exists at\n  " + source;
                return false;
            }

            try
            {
                var trashRoot = Path.Combine(MemoryBanksRoot, ".trash");
                Directory.CreateDirectory(trashRoot);

                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var target = Path.Combine(trashRoot, name + "-" + stamp);

                Directory.Move(source, target);
                movedTo = target;
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not remove the memory bank.\n\n" + ex.Message
                      + "\n\nIf Obsidian or another program has a file open in it, close that first.";
                return false;
            }
        }

        /// <summary>
        /// Writes a fresh bank's three files plus <c>reference/</c>.
        ///
        /// Starter content matters more than it looks: an empty bank teaches the
        /// user nothing about the shape, and the shape is the whole design. Each
        /// file therefore arrives with its headings and a one-line explanation of
        /// what belongs in it. Failures do not stop the rest - a bank with a
        /// missing file still works, and the user can create it by hand - and
        /// the first one is returned for the caller to report (null when none).
        ///
        /// <para>The files must stay exactly core's <c>SkeletonBody</c> for the
        /// folder's name: the reader recognises an untouched file by comparing it
        /// with that, and leaves it out of the prompt. Any other wording would be
        /// sent with every request, as if the headings were the translator's
        /// decisions.</para>
        /// </summary>
        private static string WriteNewBankSkeleton(string bankDir, string bankName)
        {
            string problem = null;
            void Write(string fileName, string body)
            {
                var error = WriteIfMissing(Path.Combine(bankDir, fileName), body);
                if (problem == null && error != null) problem = fileName + " could not be written: " + error;
            }

            Write("brief.md", Supervertaler.Core.MemoryBanks.SkeletonBody("brief.md", bankName));
            Write("terminology.md", Supervertaler.Core.MemoryBanks.SkeletonBody("terminology.md", bankName));
            Write("style.md", Supervertaler.Core.MemoryBanks.SkeletonBody("style.md", bankName));

            WriteReferenceReadme(bankDir);
            return problem;
        }

        /// <summary>
        /// Writes the file only if it does not exist, in one step, and returns why
        /// it could not (null when written or already there). Trados and memoQ
        /// both make the shared bank at start-up, and in a team folder so does
        /// everyone else; a check followed by a write could put a skeleton over a
        /// file someone had just written.
        /// </summary>
        private static string WriteIfMissing(string path, string text)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                }
                return null;
            }
            catch (IOException) when (File.Exists(path))
            {
                return null;   // someone was first; theirs stands
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>Seeds <c>reference/README.md</c>. Never read by the prompt builder.</summary>
        private static void WriteReferenceReadme(string bankDir)
        {
            try
            {
                var refDir = Path.Combine(bankDir, MemoryBankReader.ReferenceFolder);
                Directory.CreateDirectory(refDir);
                var readme = Path.Combine(refDir, "README.md");
                WriteIfMissing(readme,
                    "# reference/\r\n\r\n" +
                    "Source material, kept **unmodified**: client style guides, PDFs,\r\n" +
                    "glossaries, tracked-changes harvests.\r\n\r\n" +
                    "Everything in brief.md, terminology.md and style.md is derived from\r\n" +
                    "what is in here. Keeping the original is what lets you check a rule\r\n" +
                    "that looks wrong - and find out whether it was mis-derived or the\r\n" +
                    "source really does say that.\r\n\r\n" +
                    "Nothing reads this folder automatically. It is the audit trail, not\r\n" +
                    "an inbox.\r\n");
            }
            catch { }
        }

        // ── Legacy (pre-2026-08-08) bank layout ──────────────────────────
        //
        // Banks used to be a seven-folder wiki with one file per fact. The new
        // reader only looks for brief/terminology/style at the bank root, so an
        // unconverted bank contributes NOTHING to a prompt - and would do so
        // silently, which is the one outcome worth engineering against. Detect
        // it, tell the user, offer to convert.

        /// <summary>
        /// True when the folder looks like an old seven-folder bank that has not
        /// been converted: it has at least one legacy content folder and none of
        /// the three new files.
        /// </summary>
        public static bool IsLegacyBankLayout(string bankDir)
        {
            try
            {
                if (!Directory.Exists(bankDir)) return false;
                if (MemoryBankReader.BankFiles.Any(
                        f => File.Exists(Path.Combine(bankDir, f))))
                    return false;

                return SkeletonFolders.Any(f => Directory.Exists(Path.Combine(bankDir, f)));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Names of banks under the root still on the legacy layout.</summary>
        public static List<string> ListLegacyBanks()
        {
            var result = new List<string>();
            foreach (var name in ListMemoryBanks())
            {
                if (IsLegacyBankLayout(GetMemoryBankDir(name)))
                    result.Add(name);
            }
            return result;
        }

        /// <summary>
        /// Folds a legacy bank into the three-file layout.
        ///
        /// Deliberately LOSSLESS AND DUMB: it concatenates each legacy folder's
        /// articles under the file they belong to, and does not try to distil 136
        /// term articles into a tidy table. Distilling needs judgement about which
        /// decisions still hold, and a machine that guesses wrong here produces
        /// exactly the confident-but-unreviewable content this redesign exists to
        /// end. The user prunes afterwards, with everything still in front of them.
        ///
        /// Nothing is deleted: the legacy folders are moved into
        /// <c>reference/_legacy/</c>, so a bad conversion can be inspected and
        /// redone by hand.
        /// </summary>
        public static bool TryConvertLegacyBank(string bankDir, out string error, out int articlesFolded)
        {
            error = null;
            articlesFolded = 0;

            try
            {
                if (!IsLegacyBankLayout(bankDir))
                {
                    error = "This bank is not on the legacy layout (or has already been converted).";
                    return false;
                }

                var bankName = new DirectoryInfo(bankDir).Name;

                // legacy folder -> target file. 05_INDICES and 06_TEMPLATES are
                // dropped: indices were generated FROM the articles, and templates
                // were prompts for the automation that no longer exists. Both were
                // already never read into a prompt.
                var map = new[]
                {
                    new { Folder = "01_CLIENTS",     Target = MemoryBankReader.BriefFile,       Heading = "Client notes" },
                    new { Folder = "02_TERMINOLOGY", Target = MemoryBankReader.TerminologyFile, Heading = "Terminology" },
                    new { Folder = "04_STYLE",       Target = MemoryBankReader.StyleFile,       Heading = "Style" },
                    new { Folder = "03_DOMAINS",     Target = MemoryBankReader.StyleFile,       Heading = "Domain knowledge" },
                };

                var buffers = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);

                foreach (var m in map)
                {
                    var dir = Path.Combine(bankDir, m.Folder);
                    if (!Directory.Exists(dir)) continue;

                    StringBuilder sb;
                    if (!buffers.TryGetValue(m.Target, out sb))
                    {
                        sb = new StringBuilder();
                        sb.AppendLine("# " + Path.GetFileNameWithoutExtension(m.Target) + " - " + bankName);
                        sb.AppendLine();
                        sb.AppendLine("> Converted from the old folder layout. Everything is preserved");
                        sb.AppendLine("> below, unedited. Prune it and, for terminology, rewrite it as a");
                        sb.AppendLine("> table - a table is what makes a wrong row findable.");
                        sb.AppendLine("> The originals are in `reference/_legacy/`.");
                        sb.AppendLine();
                        buffers[m.Target] = sb;
                    }

                    sb.AppendLine();
                    sb.AppendLine("---");
                    sb.AppendLine();
                    sb.AppendLine("## " + m.Heading + " (from " + m.Folder + ")");
                    sb.AppendLine();

                    foreach (var file in Directory.GetFiles(dir, "*.md", SearchOption.AllDirectories)
                                                  .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        if (MemoryBankReader.IsIgnoredSidecar(file)) continue;
                        var rel = file.Substring(bankDir.Length).TrimStart('\\', '/');
                        if (rel.IndexOf("_archive", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                        string body;
                        try { body = File.ReadAllText(file); } catch { continue; }
                        if (string.IsNullOrWhiteSpace(body)) continue;

                        var title = Path.GetFileNameWithoutExtension(file);
                        sb.AppendLine("### " + title);
                        sb.AppendLine();
                        sb.AppendLine(FoldArticleBody(StripFrontmatterBlock(body), title));
                        sb.AppendLine();
                        articlesFolded++;
                    }
                }

                foreach (var kv in buffers)
                {
                    var path = Path.Combine(bankDir, kv.Key);
                    if (File.Exists(path)) continue;
                    File.WriteAllText(path, kv.Value.ToString(), new UTF8Encoding(false));
                }

                // Anything the map did not cover still needs a home, and the raw
                // inbox is source material by definition.
                var legacyRoot = Path.Combine(bankDir, MemoryBankReader.ReferenceFolder, "_legacy");
                Directory.CreateDirectory(legacyRoot);
                foreach (var folder in SkeletonFolders)
                {
                    var src = Path.Combine(bankDir, folder);
                    if (!Directory.Exists(src)) continue;
                    var dst = Path.Combine(legacyRoot, folder);
                    try { if (!Directory.Exists(dst)) Directory.Move(src, dst); } catch { }
                }

                // A bank with no brief at all still reads as "not a bank".
                var briefPath = Path.Combine(bankDir, MemoryBankReader.BriefFile);
                if (!File.Exists(briefPath))
                {
                    File.WriteAllText(briefPath,
                        "# " + bankName + "\r\n\r\n" +
                        "Converted from the old folder layout; the previous bank had no\r\n" +
                        "client profile to fold in. Describe the client here.\r\n",
                        new UTF8Encoding(false));
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Could not convert the bank at\n  " + bankDir + "\n\n" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Prepares one article's body to sit UNDER an <c>###</c> heading.
        ///
        /// Three things have to happen or the merged file is worse than the
        /// folders it replaced:
        ///
        /// 1. Headings are demoted. An article written as a standalone note uses
        ///    <c>##</c> for its own sections; dropped verbatim under an <c>###</c>
        ///    term heading, those sections outrank the term that contains them, so
        ///    every "Preferred translation" reads as a sibling of the whole
        ///    terminology section rather than as part of one term. Folding and
        ///    outlining then show nonsense - and being scannable is the entire
        ///    reason for merging.
        /// 2. A leading title that just repeats the filename is dropped, since
        ///    the <c>###</c> heading already says it.
        /// 3. <c>[[wikilinks]]</c> are flattened. They pointed at sibling FILES
        ///    that no longer exist once everything is in one document; leaving
        ///    them is a promise of a link that goes nowhere.
        /// </summary>
        private static string FoldArticleBody(string body, string title)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";

            var lines = body.Replace("\r\n", "\n").Split('\n').ToList();

            // Drop a leading H1 that merely repeats the article title.
            for (int i = 0; i < lines.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var t = lines[i].TrimStart();
                if (t.StartsWith("#", StringComparison.Ordinal))
                {
                    var heading = t.TrimStart('#').Trim();
                    if (string.Equals(heading, title, StringComparison.OrdinalIgnoreCase))
                        lines.RemoveAt(i);
                }
                break;
            }

            // Shift by whatever puts the article's TOP heading at level 4, i.e.
            // one below the ### it is filed under. A fixed offset cannot do this:
            // articles that lead with ## and articles that lead with # would land
            // at different depths, and shifting ## by three leaves a hole at
            // level 4 that makes an outline view show a gap where the term's
            // first section should be.
            int topLevel = int.MaxValue;
            bool scanFence = false;
            foreach (var raw in lines)
            {
                var t = raw.TrimStart();
                if (t.StartsWith("```", StringComparison.Ordinal)) { scanFence = !scanFence; continue; }
                if (scanFence || !t.StartsWith("#", StringComparison.Ordinal)) continue;
                int n = 0;
                while (n < t.Length && t[n] == '#') n++;
                if (n < t.Length && t[n] == ' ' && n < topLevel) topLevel = n;
            }
            int shift = topLevel == int.MaxValue ? 0 : Math.Max(0, 4 - topLevel);

            var sb = new StringBuilder();
            bool inFence = false;
            foreach (var raw in lines)
            {
                var line = raw;

                // Never rewrite inside a code fence.
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    inFence = !inFence;

                if (!inFence)
                {
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("#", StringComparison.Ordinal))
                    {
                        int hashes = 0;
                        while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
                        if (hashes < trimmed.Length && trimmed[hashes] == ' ')
                        {
                            var demoted = Math.Min(6, hashes + shift);
                            line = new string('#', demoted) + trimmed.Substring(hashes);
                        }
                    }

                    line = WikiLinkPattern.Replace(line, m => m.Groups[1].Value);
                }

                sb.AppendLine(line);
            }

            return sb.ToString().Trim();
        }

        private static readonly System.Text.RegularExpressions.Regex WikiLinkPattern =
            new System.Text.RegularExpressions.Regex(@"\[\[([^\]|]+)(?:\|[^\]]*)?\]\]",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Removes a leading YAML frontmatter block, including the malformed
        /// "fenced frontmatter" variant (a ```yaml / ```markdown fence wrapping
        /// the ---...--- block) that an earlier generation of the automation
        /// produced in about 15% of articles.
        /// </summary>
        private static string StripFrontmatterBlock(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            var s = text.TrimStart('﻿', ' ', '\r', '\n', '\t');

            if (s.StartsWith("```", StringComparison.Ordinal))
            {
                var endFence = s.IndexOf("```", 3, StringComparison.Ordinal);
                if (endFence > 0)
                    s = s.Substring(endFence + 3).TrimStart('\r', '\n');
            }

            if (s.StartsWith("---", StringComparison.Ordinal))
            {
                var idx = s.IndexOf("\n---", StringComparison.Ordinal);
                if (idx > 0)
                {
                    var after = s.IndexOf('\n', idx + 1);
                    if (after > 0) s = s.Substring(after + 1);
                }
            }

            return s;
        }

        // ── Memory bank templates (embedded resources) ───────────────────

        /// <summary>
        /// Logical-name prefix used for memory bank template embedded resources.
        /// Defined in <c>Supervertaler.Trados.csproj</c> via the
        /// <c>&lt;LogicalName&gt;</c> metadata of the <c>EmbeddedResource</c>
        /// glob under <c>Resources/memory-bank-templates/</c>. A distinct
        /// prefix is used so that one of the bundled templates can contain
        /// spaces and parentheses in its filename without interfering with
        /// the normal assembly-qualified resource naming.
        /// </summary>
        private const string TemplateResourcePrefix = "MemoryBankTemplate.";

        /// <summary>
        /// Canonical template filenames that downstream features depend on.
        /// <see cref="GetMissingCanonicalTemplates"/> uses this list to decide
        /// whether an existing bank needs its <c>06_TEMPLATES/</c> folder healed.
        /// The bundled resource set may contain additional (non-canonical) files
        /// as Obsidian-side helpers; those are still written on fresh create but
        /// their absence on an existing bank does not trigger a heal prompt.
        /// </summary>
        public static readonly string[] CanonicalTemplateFiles = new[]
        {
            "compile.md",  // required by Process Inbox
            "lint.md",     // required by Health Check
        };

        /// <summary>
        /// Streams every embedded memory bank template resource into the
        /// <c>06_TEMPLATES/</c> sub-folder of <paramref name="bankDir"/>.
        /// Creates the folder if it does not yet exist.
        /// </summary>
        /// <param name="bankDir">Absolute path to the bank root directory.</param>
        /// <param name="overwrite">
        /// When true, existing template files are replaced. When false
        /// (the default on both create and heal paths), files that already
        /// exist on disk are left untouched – user edits to templates are
        /// per-bank and must not be clobbered by a plugin upgrade.
        /// </param>
        /// <param name="error">
        /// Human-readable error on total failure (e.g. cannot create the
        /// <c>06_TEMPLATES/</c> folder). Individual per-file write failures
        /// are swallowed so that one bad file does not prevent the rest
        /// from being written.
        /// </param>
        /// <returns>
        /// The number of files successfully written. Zero is not an error
        /// when <paramref name="overwrite"/> is false and every file already
        /// exists on disk.
        /// </returns>
        public static int WriteMemoryBankTemplates(string bankDir, bool overwrite, out string error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(bankDir))
            {
                error = "Bank directory path is empty.";
                return 0;
            }

            var templatesDir = Path.Combine(bankDir, "06_TEMPLATES");
            try
            {
                Directory.CreateDirectory(templatesDir);
            }
            catch (Exception ex)
            {
                error = "Could not create templates folder at\n  " + templatesDir + "\n\n" + ex.Message;
                return 0;
            }

            int written = 0;
            var asm = typeof(UserDataPath).Assembly;
            var allResources = asm.GetManifestResourceNames();

            foreach (var resource in allResources)
            {
                if (!resource.StartsWith(TemplateResourcePrefix, StringComparison.Ordinal))
                    continue;

                var fileName = resource.Substring(TemplateResourcePrefix.Length);
                var destPath = Path.Combine(templatesDir, fileName);

                if (File.Exists(destPath) && !overwrite)
                    continue;

                try
                {
                    using (var src = asm.GetManifestResourceStream(resource))
                    {
                        if (src == null) continue;
                        using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write))
                        {
                            src.CopyTo(dst);
                        }
                    }
                    written++;
                }
                catch
                {
                    // Skip this file – individual failures must not block the rest.
                }
            }

            return written;
        }

        /// <summary>
        /// Inspects <paramref name="bankDir"/> and returns the names of any
        /// <see cref="CanonicalTemplateFiles"/> that are missing from its
        /// <c>06_TEMPLATES/</c> sub-folder. An empty list means the bank is
        /// structurally sound; a non-empty list is the payload for the
        /// heal-on-activation prompt in the AI Assistant view part.
        /// </summary>
        public static List<string> GetMissingCanonicalTemplates(string bankDir)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(bankDir)) return missing;

            var templatesDir = Path.Combine(bankDir, "06_TEMPLATES");
            foreach (var name in CanonicalTemplateFiles)
            {
                var path = Path.Combine(templatesDir, name);
                if (!File.Exists(path))
                    missing.Add(name);
            }
            return missing;
        }

        /// <summary>
        /// Legacy single-bank property kept so out-of-tree callers compile during
        /// the multi-bank transition. New code must call <see cref="GetMemoryBankDir"/>
        /// with an explicit bank name (normally <c>AiSettings.ActiveMemoryBankName</c>).
        /// This getter returns the legacy path when one exists, otherwise the
        /// default bank under the new layout.
        /// </summary>
        [Obsolete("Use GetMemoryBankDir(bankName) with AiSettings.ActiveMemoryBankName. This shim exists only for the multi-bank transition.")]
        public static string MemoryBankDir =>
            LegacySingleBankPath ?? GetMemoryBankDir(DefaultMemoryBankName);

        /// <summary>
        /// Legacy alias for <see cref="MemoryBankDir"/>. Kept so existing callers compile
        /// unchanged during the gradual SuperMemory → memory bank rename. New code should
        /// use <see cref="GetMemoryBankDir"/> with an explicit bank name.
        /// </summary>
        [Obsolete("Use GetMemoryBankDir(bankName) instead. This alias exists for the SuperMemory → memory bank rename transition.")]
#pragma warning disable CS0618
        public static string SuperMemoryDir => MemoryBankDir;
#pragma warning restore CS0618

        // ── Trados-specific sub-directory ────────────────────────────

        /// <summary>Trados-specific sub-folder inside the shared root.</summary>
        public static string TradosDir => Path.Combine(Root, "trados");

        /// <summary>Settings sub-folder inside the Trados directory.</summary>
        public static string TradosSettingsDir => Path.Combine(TradosDir, "settings");

        /// <summary>Path to the plugin settings file.</summary>
        public static string SettingsFilePath => Path.Combine(TradosSettingsDir, "settings.json");

        /// <summary>
        /// Where the licence lived before it was shared. The layout migrations
        /// below still bring older files here, because core copies the shared
        /// licence from this path on first start.
        /// </summary>
        public static string LicenseFilePath => Path.Combine(TradosSettingsDir, "license.json");

        /// <summary>Path to the persisted AI Assistant chat history file.</summary>
        public static string ChatHistoryFilePath => Path.Combine(TradosSettingsDir, "chat_history.json");

        /// <summary>Folder where cleared chat sessions are archived (one JSON file per clear).</summary>
        public static string ChatArchiveDir => Path.Combine(TradosSettingsDir, "chat_archive");

        /// <summary>Returns a timestamped archive path for the current moment.</summary>
        public static string ChatArchiveFilePath(DateTime timestamp) =>
            Path.Combine(ChatArchiveDir, $"chat_{timestamp:yyyy-MM-dd_HH-mm-ss}.json");

        /// <summary>Folder containing per-project settings overlays.</summary>
        public static string ProjectsDir => Path.Combine(TradosDir, "projects");

        /// <summary>
        /// Folder where in-progress batch translation backups are written as TMX files.
        /// One .tmx file is created per batch translate run. If Trados crashes mid-run,
        /// the last-written TMX can be imported into a TM to recover the translations.
        /// </summary>
        public static string BatchBackupsDir => Path.Combine(TradosDir, "batch_backups");

        /// <summary>
        /// Folder where SuperSearch's Replace All keeps a copy of each SDLXLIFF file
        /// it changes on disk, one subfolder per run (see XliffDiskReplace).
        /// </summary>
        public static string ReplaceBackupsDir => Path.Combine(TradosDir, "replace_backups");

        /// <summary>
        /// Returns a timestamped TMX backup path for a batch translate run.
        /// The project name is embedded in the filename for easy identification.
        /// </summary>
        public static string BatchBackupFilePath(DateTime timestamp, string projectName = null)
        {
            var safe = string.IsNullOrEmpty(projectName)
                ? ""
                : "_" + string.Concat(projectName.Split(Path.GetInvalidFileNameChars()));
            // Trim to keep the filename reasonable
            if (safe.Length > 40) safe = safe.Substring(0, 40);
            return Path.Combine(BatchBackupsDir,
                $"batch_{timestamp:yyyy-MM-dd_HH-mm-ss}{safe}.tmx");
        }

        /// <summary>Folder holding the persistent token-usage ledger (JSONL files).</summary>
        public static string UsageDir => Path.Combine(TradosDir, "usage");

        /// <summary>
        /// Monthly-rotated usage ledger path, e.g. usage-2026-06.jsonl. One JSON
        /// object per AI call is appended. Plain JSONL so it opens in a spreadsheet
        /// or is parsed with a script. Pass a UTC timestamp.
        /// </summary>
        public static string UsageLogFilePath(DateTime timestampUtc) =>
            Path.Combine(UsageDir, $"usage-{timestampUtc:yyyy-MM}.jsonl");

        // ── Configuration ────────────────────────────────────────────

        /// <summary>
        /// Persists <paramref name="path"/> as "user_data_path" in the shared config.json
        /// and resets the cached root so subsequent accesses use the new value.
        /// </summary>
        public static void SetRoot(string path)
        {
            _root = path;
            SupervertalerPaths.Set(path);
            WriteConfigJson(path);
        }

        /// <summary>
        /// Returns the default root path proposed to new users:
        /// ~/Supervertaler/, the canonical default shared by every Supervertaler product.
        /// </summary>
        public static string DefaultRoot =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Supervertaler");

        /// <summary>
        /// Returns the shared Supervertaler data path read from config.json (written by
        /// any Supervertaler product), or null if not found. Used by the first-run
        /// dialog to surface an existing installation.
        /// </summary>
        public static string DetectSharedRoot()
        {
            try
            {
                if (!File.Exists(ConfigFile)) return null;
                var json = File.ReadAllText(ConfigFile, Encoding.UTF8);
                var path = ExtractJsonString(json, "user_data_path");
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    return path;
            }
            catch { }
            return null;
        }

        // ── Migration ────────────────────────────────────────────────

        /// <summary>
        /// One-time migration from the legacy %LocalAppData%\Supervertaler.Trados\ folder
        /// to the new unified location.  A .migrated flag file prevents re-running.
        /// After successful migration, removes the legacy folder.
        /// Also cleans up other stale AppData folders on every startup.
        /// Safe to call on every startup.
        /// </summary>
        public static void MigrateIfNeeded()
        {
            var flagFile = Path.Combine(TradosDir, ".migrated");

            // Run migration if legacy dir exists and hasn't been migrated yet
            if (Directory.Exists(LegacyDir) && !File.Exists(flagFile))
            {
                try
                {
                    Directory.CreateDirectory(TradosDir);

                    MigrateFile(
                        Path.Combine(LegacyDir, "settings.json"),
                        SettingsFilePath);

                    MigrateFile(
                        Path.Combine(LegacyDir, "license.json"),
                        LicenseFilePath);

                    MigrateDirectory(
                        Path.Combine(LegacyDir, "projects"),
                        ProjectsDir);

                    // Legacy plugin prompts → Trados's own prompt library (prompt_library_Trados since 22 Nov 2026)
                    MigrateDirectory(
                        Path.Combine(LegacyDir, "prompts"),
                        PromptLibraryDir);

                    File.WriteAllText(flagFile, DateTime.UtcNow.ToString("O"), Encoding.UTF8);
                }
                catch
                {
                    // Non-fatal – legacy files remain in place as a fallback
                }
            }

            // v2 layout migration: move trados/{settings,license,chat_history}.json
            // into trados/settings/ subfolder
            MigrateToSettingsSubfolder();

            // Clean up legacy/stale AppData folders (safe to run every startup)
            CleanupLegacyFolders();
        }

        /// <summary>
        /// v2 layout migration: moves settings.json, license.json and chat_history.json
        /// from trados/ into trados/settings/.  Gated on a .migrated_v2 flag file.
        /// Safe to call on every startup.
        /// </summary>
        private static void MigrateToSettingsSubfolder()
        {
            var flagFile = Path.Combine(TradosDir, ".migrated_v2");
            if (File.Exists(flagFile)) return;

            // Only migrate if old-layout files exist at the trados/ level
            var oldSettings    = Path.Combine(TradosDir, "settings.json");
            var oldLicense     = Path.Combine(TradosDir, "license.json");
            var oldChatHistory = Path.Combine(TradosDir, "chat_history.json");

            if (!File.Exists(oldSettings) && !File.Exists(oldLicense) && !File.Exists(oldChatHistory))
            {
                // Nothing to migrate – probably a fresh install.  Write the flag
                // so we don't check again, then create the settings dir.
                try
                {
                    Directory.CreateDirectory(TradosSettingsDir);
                    File.WriteAllText(flagFile, DateTime.UtcNow.ToString("O"), Encoding.UTF8);
                }
                catch { }
                return;
            }

            try
            {
                Directory.CreateDirectory(TradosSettingsDir);

                MigrateFile(oldSettings,    SettingsFilePath);
                MigrateFile(oldLicense,     LicenseFilePath);
                MigrateFile(oldChatHistory, ChatHistoryFilePath);

                // Delete old files after successful copy
                TryDelete(oldSettings);
                TryDelete(oldLicense);
                TryDelete(oldChatHistory);

                File.WriteAllText(flagFile, DateTime.UtcNow.ToString("O"), Encoding.UTF8);
            }
            catch
            {
                // Non-fatal – old files remain usable at the old paths
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>
        /// Removes the legacy plugin-only settings directory at
        /// <c>%LocalAppData%\Supervertaler.Trados\</c> after the one-time
        /// migration has completed (signalled by the <c>.migrated</c> flag
        /// inside the new Trados data directory).
        ///
        /// Earlier versions also tried to remove <c>%LocalAppData%\Supervertaler\</c>
        /// on every startup on the assumption that it was a stale Workbench
        /// artifact. That deletion was ungated – any user (or future-us) who
        /// happened to have data there would lose it on every Trados start.
        /// Removed in v4.19.55; the directory is now left untouched.
        /// </summary>
        private static void CleanupLegacyFolders()
        {
            var flagFile = Path.Combine(TradosDir, ".migrated");

            if (File.Exists(flagFile) && Directory.Exists(LegacyDir))
            {
                try { Directory.Delete(LegacyDir, true); } catch { }
            }
        }

        // ── Private helpers ──────────────────────────────────────────

        private static string ResolveRoot()
        {
            try
            {
                if (File.Exists(ConfigFile))
                {
                    var json = File.ReadAllText(ConfigFile, Encoding.UTF8);
                    var path = ExtractJsonString(json, "user_data_path");
                    if (!string.IsNullOrEmpty(path))
                        return path;
                }
            }
            catch { }

            return DefaultRoot;
        }

        private static void WriteConfigJson(string userDataPath)
        {
            try
            {
                var dir = Path.GetDirectoryName(ConfigFile);
                if (dir != null) Directory.CreateDirectory(dir);

                // Preserve any existing keys and only update user_data_path
                string existing = "";
                if (File.Exists(ConfigFile))
                    existing = File.ReadAllText(ConfigFile, Encoding.UTF8);

                var escaped = userDataPath
                    .Replace("\\", "\\\\")
                    .Replace("\"", "\\\"");

                string updated;
                var key = "\"user_data_path\"";
                var idx = existing.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    // Replace existing value
                    var valStart = existing.IndexOf('"', idx + key.Length + 1);
                    var valEnd   = existing.IndexOf('"', valStart + 1);
                    if (valStart >= 0 && valEnd > valStart)
                        updated = existing.Substring(0, valStart + 1) + escaped + existing.Substring(valEnd);
                    else
                        updated = "{\n  \"user_data_path\": \"" + escaped + "\"\n}";
                }
                else
                {
                    // No existing entry – write minimal JSON
                    updated = "{\n  \"user_data_path\": \"" + escaped + "\"\n}";
                }

                File.WriteAllText(ConfigFile, updated, new UTF8Encoding(false));   // no BOM: Workbench (Python) reads this file too
            }
            catch { }
        }

        private static string ExtractJsonString(string json, string key)
        {
            var searchKey = "\"" + key + "\"";
            var idx = json.IndexOf(searchKey, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;

            var valStart = json.IndexOf('"', idx + searchKey.Length + 1);
            if (valStart < 0) return null;

            var valEnd = json.IndexOf('"', valStart + 1);
            if (valEnd < 0) return null;

            return json.Substring(valStart + 1, valEnd - valStart - 1)
                       .Replace("\\\\", "\\")
                       .Replace("\\\"", "\"");
        }

        private static void MigrateFile(string src, string dst)
        {
            if (!File.Exists(src) || File.Exists(dst)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(src, dst);
            }
            catch { }
        }

        private static void MigrateDirectory(string srcDir, string dstDir)
        {
            if (!Directory.Exists(srcDir)) return;
            try
            {
                Directory.CreateDirectory(dstDir);
                foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                {
                    var rel = file.Substring(srcDir.Length)
                                  .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var dst = Path.Combine(dstDir, rel);
                    if (!File.Exists(dst))
                    {
                        var dstParent = Path.GetDirectoryName(dst);
                        if (dstParent != null) Directory.CreateDirectory(dstParent);
                        File.Copy(file, dst);
                    }
                }
            }
            catch { }
        }
    }
}
