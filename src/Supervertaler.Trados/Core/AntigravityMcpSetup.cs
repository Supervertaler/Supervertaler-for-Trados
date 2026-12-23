using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// One-click setup of Google Antigravity: the skill
    /// (<see cref="AntigravitySkillSetup"/>), the server exe (the same one, in
    /// the same place, as <see cref="ChatGptMcpSetup"/> keeps for ChatGPT) and
    /// the entry in Antigravity's <c>mcp_config.json</c> that connects the two.
    ///
    /// <para>Until 217 the button installed the skill only. The skill tells the
    /// agent to use the Supervertaler tools, and without the server entry there
    /// are none: a fresh Antigravity (2.42) creates <c>mcp_config.json</c> as an
    /// EMPTY file, so the dialog said "Installed and up to date." over an app
    /// that could not reach Trados at all. Adding the entry by hand means
    /// switching Antigravity's layout to find the list, or editing JSON with
    /// doubled backslashes in a dot-folder.</para>
    ///
    /// <para>This writes to another application's configuration file, so it
    /// changes only its own entry, keeps every other server, backs the file up
    /// first, writes in one step, and refuses a file it cannot read as JSON
    /// rather than replacing it.</para>
    /// </summary>
    public static class AntigravityMcpSetup
    {
        private const string LogCategory = "AntigravitySetup";

        /// <summary>The name the skill and the Help use for the server.</summary>
        internal const string ServerName = "supervertaler";
        private const string ExeName = "SupervertalerMcpServer.exe";

        public static string ConfigPath => ConfigPathIn(AntigravitySkillSetup.GeminiDir);

        /// <summary>Test seam, as <see cref="AntigravitySkillSetup.SkillPathIn"/>.</summary>
        internal static string ConfigPathIn(string geminiDir) =>
            Path.Combine(geminiDir, "config", "mcp_config.json");

        internal enum ConfigAction
        {
            /// <summary>Write <see cref="ConfigPlan.NewText"/>.</summary>
            Write,
            /// <summary>Our entry is there and points at the server already.</summary>
            NoChange,
            /// <summary>The server is registered by hand under another name; adding ours would show every tool twice.</summary>
            RegisteredUnderOtherName,
            /// <summary>Not JSON, or not the shape we know. Nothing may be written.</summary>
            Refuse,
        }

        internal class ConfigPlan
        {
            public ConfigAction Action;
            public string NewText;
            /// <summary>For <see cref="ConfigAction.RegisteredUnderOtherName"/>: that name.</summary>
            public string OtherName;
            /// <summary>For <see cref="ConfigAction.Refuse"/>: why, in the user's words.</summary>
            public string Problem;
        }

        /// <summary>
        /// What to do with the config file's text, without I/O. A round trip
        /// through the framework's own JSON reader and writer, not a text edit:
        /// every other server and key comes back as it was, in its order; only
        /// the white space is the writer's.
        ///
        /// <para>That reader is NOT a judge of what is JSON. It takes
        /// <c>{"a":{"b":1} "c":2}</c> and files "c" inside "a"; it reads
        /// <c>1 2</c> as 12. Rewriting a damaged file from such a reading would
        /// turn a typo into silent damage. So a strict parser reads the file
        /// first and decides whether it is touched at all, and reads the result
        /// afterwards: unless everything but our own entry is equal, nothing is
        /// written (<see cref="OnlyOurEntryDiffers"/>).</para>
        /// </summary>
        internal static ConfigPlan PlanConfig(string existing, string exePath)
        {
            object strictBefore = null;
            if (!string.IsNullOrWhiteSpace(existing))
            {
                try { strictBefore = StrictParse(existing); }
                catch (Exception ex)
                {
                    return new ConfigPlan
                    {
                        Action = ConfigAction.Refuse,
                        Problem = "The file is not valid JSON (" + FirstLine(ex.Message) + ")."
                    };
                }
            }

            XElement root;
            if (string.IsNullOrWhiteSpace(existing))
            {
                // What a fresh Antigravity leaves: a file of 0 bytes.
                root = new XElement("root", new XAttribute("type", "object"));
            }
            else
            {
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(existing);
                    using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                        bytes, XmlDictionaryReaderQuotas.Max))
                        root = XElement.Load(reader);
                }
                catch (Exception ex)
                {
                    return new ConfigPlan
                    {
                        Action = ConfigAction.Refuse,
                        Problem = "The file is not valid JSON (" + FirstLine(ex.Message) + ")."
                    };
                }
            }

            if (TypeOf(root) != "object")
                return new ConfigPlan
                {
                    Action = ConfigAction.Refuse,
                    Problem = "The file does not hold a JSON object."
                };

            var servers = root.Elements().FirstOrDefault(e => KeyOf(e) == "mcpServers");
            if (servers != null && TypeOf(servers) != "object")
                return new ConfigPlan
                {
                    Action = ConfigAction.Refuse,
                    Problem = "Its \"mcpServers\" entry is not a JSON object."
                };

            var ours = servers?.Elements().FirstOrDefault(e => KeyOf(e) == ServerName);
            if (ours != null && TypeOf(ours) != "object")
                return new ConfigPlan
                {
                    Action = ConfigAction.Refuse,
                    Problem = "Its \"" + ServerName + "\" entry is not a JSON object."
                };

            if (ours == null && servers != null)
            {
                var other = servers.Elements().FirstOrDefault(e => PointsAtOurServer(e));
                if (other != null)
                    return new ConfigPlan
                    {
                        Action = ConfigAction.RegisteredUnderOtherName,
                        OtherName = KeyOf(other)
                    };
            }

            if (ours != null)
            {
                var command = ours.Elements().FirstOrDefault(e => KeyOf(e) == "command");
                if (command != null && TypeOf(command) == "string"
                    && string.Equals(command.Value, exePath, StringComparison.OrdinalIgnoreCase))
                    return new ConfigPlan { Action = ConfigAction.NoChange };

                // Only the path is ours to set. A "disabled", "env" or "args"
                // the user added stays.
                if (command == null)
                    ours.AddFirst(StringMember("command", exePath));
                else
                    command.ReplaceWith(StringMember("command", exePath));
            }
            else
            {
                if (servers == null)
                {
                    servers = new XElement("mcpServers", new XAttribute("type", "object"));
                    root.Add(servers);
                }
                servers.Add(new XElement(ServerName, new XAttribute("type", "object"),
                    StringMember("command", exePath),
                    new XElement("args", new XAttribute("type", "array"))));
            }

            try
            {
                var newText = Serialise(root);
                if (!OnlyOurEntryDiffers(strictBefore, StrictParse(newText), exePath))
                    return new ConfigPlan
                    {
                        Action = ConfigAction.Refuse,
                        Problem = "The file could not be rewritten without changing other entries."
                    };
                return new ConfigPlan { Action = ConfigAction.Write, NewText = newText };
            }
            catch (Exception ex)
            {
                // Whatever the writer will not take, the file stays as it is.
                return new ConfigPlan
                {
                    Action = ConfigAction.Refuse,
                    Problem = "The file could not be rewritten safely (" + FirstLine(ex.Message) + ")."
                };
            }
        }

        private static object StrictParse(string json) =>
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json);

        /// <summary>
        /// The invariant of this class, checked on every write: after the
        /// rewrite the file holds what it held before, in the same order, plus
        /// or minus nothing but <c>mcpServers.supervertaler</c> - and that
        /// entry has our path and every other member it had.
        /// </summary>
        private static bool OnlyOurEntryDiffers(object before, object after, string exePath)
        {
            var a = after as Dictionary<string, object>;
            if (a == null) return false;
            var b = before as Dictionary<string, object> ?? new Dictionary<string, object>();

            var aServers = Get(a, "mcpServers") as Dictionary<string, object>;
            if (aServers == null) return false;
            var bServers = Get(b, "mcpServers") as Dictionary<string, object> ?? new Dictionary<string, object>();

            var aOurs = Get(aServers, ServerName) as Dictionary<string, object>;
            if (aOurs == null || !(Get(aOurs, "command") is string cmd) || cmd != exePath) return false;
            var bOurs = Get(bServers, ServerName) as Dictionary<string, object>;
            if (bOurs != null)
                foreach (var kv in bOurs)
                    if (kv.Key != "command" && (!aOurs.ContainsKey(kv.Key) || !Same(kv.Value, aOurs[kv.Key])))
                        return false;

            return Same(Without(b, "mcpServers"), Without(a, "mcpServers"))
                && Same(Without(bServers, ServerName), Without(aServers, ServerName));
        }

        private static object Get(Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) ? v : null;

        private static Dictionary<string, object> Without(Dictionary<string, object> d, string key) =>
            d.Where(kv => kv.Key != key).ToDictionary(kv => kv.Key, kv => kv.Value);

        private static bool Same(object x, object y)
        {
            if (x == null || y == null) return x == null && y == null;
            if (x is Dictionary<string, object> dx)
                return y is Dictionary<string, object> dy
                    && dx.Keys.SequenceEqual(dy.Keys)
                    && dx.All(kv => Same(kv.Value, dy[kv.Key]));
            if (x is object[] ax)
                return y is object[] ay && ax.Length == ay.Length
                    && !ax.Where((v, i) => !Same(v, ay[i])).Any();
            return x.Equals(y);
        }

        private static XElement StringMember(string name, string value) =>
            new XElement(name, new XAttribute("type", "string"), value);

        // The reader's mapping (JsonReaderWriterFactory): a member is an element
        // named after its key, or <a:item item="key"> when the key is not a
        // valid XML name ("my server"); its JSON type is in the "type" attribute.
        private static string KeyOf(XElement e) =>
            e.Attribute("item")?.Value ?? e.Name.LocalName;

        private static string TypeOf(XElement e) =>
            e.Attribute("type")?.Value ?? "string";

        private static bool PointsAtOurServer(XElement server)
        {
            if (TypeOf(server) != "object") return false;
            var command = server.Elements().FirstOrDefault(e => KeyOf(e) == "command");
            if (command == null || TypeOf(command) != "string") return false;
            var value = command.Value.Trim().Trim('"').Replace('/', '\\');
            return value.EndsWith("\\" + ExeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, ExeName, StringComparison.OrdinalIgnoreCase);
        }

        private static string Serialise(XElement root)
        {
            // The reader hands a null over as an element of type "null" holding
            // the text "null"; the writer takes the type and refuses the text.
            foreach (var e in root.DescendantsAndSelf().Where(e => TypeOf(e) == "null").ToList())
                e.RemoveNodes();

            string text;
            using (var ms = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                    ms, new UTF8Encoding(false), false, true, "  "))
                    root.WriteTo(writer);
                text = new UTF8Encoding(false).GetString(ms.ToArray());
            }

            // The writer escapes every "/" as "\/". Valid, but it turns another
            // server's "https://…" into something its owner will not recognise.
            // Undo it where the backslash is not itself an escaped one.
            text = Regex.Replace(text, @"(?<!\\)((?:\\\\)*)\\/", "$1/");
            return text.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n";
        }

        private static string FirstLine(string s)
        {
            s = (s ?? "").Trim();
            var cut = s.IndexOfAny(new[] { '\r', '\n' });
            return cut < 0 ? s : s.Substring(0, cut);
        }

        // ── Status, for the dialog ───────────────────────────────────────

        /// <summary>
        /// True when Antigravity's config names the server, under our name or
        /// by hand under another. Does not ask whether the exe is current:
        /// that is what running the setup again is for.
        /// </summary>
        public static bool IsRegistered() => IsRegisteredIn(AntigravitySkillSetup.GeminiDir);

        internal static bool IsRegisteredIn(string geminiDir)
        {
            try
            {
                var path = ConfigPathIn(geminiDir);
                if (!File.Exists(path)) return false;
                // The path asked about does not matter: any "supervertaler"
                // entry whose exe exists counts, as does one under another name.
                var plan = PlanConfig(File.ReadAllText(path), "\0");
                if (plan.Action == ConfigAction.RegisteredUnderOtherName) return true;
                if (plan.Action != ConfigAction.Write) return false;
                return RegisteredCommandIn(path) is string cmd && File.Exists(cmd);
            }
            catch { return false; }
        }

        /// <summary>The command of our entry as the file has it now, or null.</summary>
        private static string RegisteredCommandIn(string configPath)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(File.ReadAllText(configPath));
                XElement root;
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                    bytes, XmlDictionaryReaderQuotas.Max))
                    root = XElement.Load(reader);
                var command = root.Elements().FirstOrDefault(e => KeyOf(e) == "mcpServers")
                    ?.Elements().FirstOrDefault(e => KeyOf(e) == ServerName)
                    ?.Elements().FirstOrDefault(e => KeyOf(e) == "command");
                return command != null && TypeOf(command) == "string" ? command.Value : null;
            }
            catch { return null; }
        }

        // ── Writing the entry ────────────────────────────────────────────

        public class Result
        {
            public bool Success;
            public string Message;
            /// <summary>Copy of the config as it was, when it was changed and had anything in it.</summary>
            public string ConfigBackupPath;
            /// <summary>Copy of a skill the user had edited, when it was replaced.</summary>
            public string SkillBackupPath;
        }

        internal class RegisterResult
        {
            public bool Success;
            public ConfigAction Action;
            public string OtherName;
            public string BackupPath;
            public string Problem;
        }

        /// <summary>
        /// Puts the server's entry in <c>mcp_config.json</c> under the given
        /// .gemini directory. On any failure the file is as it was.
        /// </summary>
        internal static RegisterResult RegisterIn(string geminiDir, string exePath)
        {
            var path = ConfigPathIn(geminiDir);
            var result = new RegisterResult();
            try
            {
                var existing = File.Exists(path) ? File.ReadAllText(path) : "";
                var plan = PlanConfig(existing, exePath);
                result.Action = plan.Action;
                result.OtherName = plan.OtherName;

                switch (plan.Action)
                {
                    case ConfigAction.NoChange:
                    case ConfigAction.RegisteredUnderOtherName:
                        result.Success = true;
                        return result;
                    case ConfigAction.Refuse:
                        result.Problem = plan.Problem;
                        DiagnosticLog.Log(LogCategory, "Left " + path + " alone: " + plan.Problem);
                        return result;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path));

                // Nothing to keep of an empty file. Backup first: if it fails,
                // nothing has been written yet.
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    result.BackupPath = path + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(path, result.BackupPath, overwrite: true);
                }

                string failure = null;
                var outcome = global::Supervertaler.Core.AtomicFile.Write(
                    path, new UTF8Encoding(false).GetBytes(plan.NewText),
                    replaceExisting: true, log: m => failure = m);
                if (outcome != global::Supervertaler.Core.AtomicFile.Outcome.Written)
                {
                    result.Problem = "The file could not be written"
                                   + (failure != null ? " (" + FirstLine(failure) + ")." : ".");
                    return result;
                }

                DiagnosticLog.WriteAlways(LogCategory, "Registered " + exePath + " in " + path);
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log(LogCategory, "Could not register in " + path + ": " + ex);
                result.Problem = ex.Message;
                return result;
            }
        }

        /// <summary>
        /// The whole setup: skill, server, registration. Never throws. Each
        /// part is tried even when an earlier one failed, and the message says
        /// which parts are done, so a user without a connection still gets the
        /// skill and is told what is missing.
        /// </summary>
        public static Task<Result> RunAsync(Action<string> progress = null) =>
            RunInAsync(AntigravitySkillSetup.GeminiDir, ChatGptMcpSetup.ServerExePath,
                       ChatGptMcpSetup.EnsureServerAsync, progress);

        /// <summary>
        /// The setup against an explicit .gemini directory, server path and
        /// server step. Test seam: a test hands in a temporary folder and a
        /// step that puts a local file in place (or fails), so the whole run is
        /// covered without the user's profile or the network.
        /// </summary>
        internal static async Task<Result> RunInAsync(
            string geminiDir, string exePath,
            Func<Action<string>, Task<ChatGptMcpSetup.ServerOutcome>> ensureServer,
            Action<string> progress)
        {
            var configPath = ConfigPathIn(geminiDir);
            void Say(string s) { try { progress?.Invoke(s); } catch { } }
            var result = new Result();
            var done = new StringBuilder();
            var problems = new StringBuilder();

            try
            {
                Say("Installing the skill…");
                var skill = AntigravitySkillSetup.InstallTo(geminiDir);
                result.SkillBackupPath = skill.BackupPath;
                if (skill.Success)
                    done.AppendLine("✓  Skill installed: " + AntigravitySkillSetup.SkillPathIn(geminiDir));
                else
                    problems.AppendLine("•  " + skill.Message.Replace("\r\n\r\n", " "));

                var server = await ensureServer(Say).ConfigureAwait(false);
                var haveServer = File.Exists(exePath);
                if (server.Error != null)
                {
                    // An older server that could not be refreshed still works,
                    // so it is still registered; only having none stops here.
                    problems.AppendLine("•  " + server.Error);
                    if (!haveServer)
                        problems.AppendLine("•  The server was not registered with Antigravity, because it is not on this computer yet.");
                }
                if (haveServer)
                {
                    if (server.Error == null)
                        done.AppendLine((server.Updated ? "✓  MCP server updated: " : "✓  MCP server: ")
                                        + exePath);

                    Say("Updating the Antigravity configuration…");
                    var reg = RegisterIn(geminiDir, exePath);
                    result.ConfigBackupPath = reg.BackupPath;
                    if (!reg.Success)
                        problems.AppendLine("•  The server could not be registered in " + configPath
                            + ". " + reg.Problem + " The file was left as it is. Correct or delete it, "
                            + "then press this button again.");
                    else if (reg.Action == ConfigAction.RegisteredUnderOtherName)
                        done.AppendLine("✓  Antigravity already has the server, added by hand as “"
                            + reg.OtherName + "”. That entry was left as it is.");
                    else
                        done.AppendLine("✓  Registered with Antigravity: " + configPath);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Log(LogCategory, "Setup failed: " + ex);
                problems.AppendLine("•  " + ex.Message);
            }

            result.Success = problems.Length == 0;
            var msg = new StringBuilder();
            msg.AppendLine(result.Success
                ? "Antigravity is set up."
                : "Antigravity is not set up completely.");
            msg.AppendLine();
            if (done.Length > 0) msg.AppendLine(done.ToString().TrimEnd());
            if (problems.Length > 0)
            {
                if (done.Length > 0) msg.AppendLine();
                msg.AppendLine("Not done:");
                msg.AppendLine(problems.ToString().TrimEnd());
            }
            if (result.Success)
            {
                msg.AppendLine();
                msg.AppendLine("Quit Antigravity and start it again, start a NEW conversation, and ask:");
                msg.AppendLine();
                msg.AppendLine("    What Trados project is open?");
                msg.AppendLine();
                msg.Append("To see both in Antigravity: Plugins (left sidebar) → Installed → Skills & Rules "
                         + "and MCP Servers. The Knowledge Work layout hides those two lists; they work all the same.");
            }
            result.Message = msg.ToString().TrimEnd();
            return result;
        }
    }
}
