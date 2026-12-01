using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Where Supervertaler puts a new project, following Studio's own choice.
    ///
    /// <para>Studio keeps the folder its New Project wizard proposes as
    /// <c>RecentProjectFolder</c> in <c>%APPDATA%\Trados\Trados Studio\&lt;StudioXX&gt;\UserSettings.xml</c>.
    /// File &gt; Setup &gt; Locations ("Download path for local projects") edits it,
    /// but so does Studio itself: it becomes the parent of whichever project was
    /// last created somewhere else, so it can point into a client's job folder.
    /// No public API exposes it (checked: it appears only in
    /// Sdl.TranslationStudio.Common, not in the automation API).</para>
    ///
    /// <para>So (Michael's choice, 28 Nov 2026): create_project follows it, and its
    /// reply names the folder; the example project follows it only when it looks
    /// like a folder of projects, not a job folder, and otherwise goes to
    /// Documents\Studio 20xx\Projects.</para>
    /// </summary>
    internal static class StudioLocations
    {
        /// <summary>The running Studio's folder name under Roaming\Trados\Trados Studio: Studio17, Studio18, Studio19, Studio19Beta.</summary>
        internal static string RunningStudioKey()
        {
            // The plugin runs inside SDLTradosStudio.exe, whose folder has the
            // name Studio uses for its settings too ("Studio19Beta" for the beta).
            try
            {
                var name = Path.GetFileName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'));
                if (name != null && name.StartsWith("Studio", StringComparison.OrdinalIgnoreCase)) return name;
            }
            catch { }
#if STUDIO17
            return "Studio17";
#elif STUDIO19
            return "Studio19";
#else
            return "Studio18";
#endif
        }

        /// <summary>UserSettings.xml of Studio <paramref name="studioKey"/>, or null.</summary>
        internal static string UserSettingsPath(string studioKey)
        {
            if (string.IsNullOrWhiteSpace(studioKey)) return null;
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(roaming)) return null;
            return Path.Combine(roaming, "Trados", "Trados Studio", studioKey, "UserSettings.xml");
        }

        /// <summary>
        /// Studio's RecentProjectFolder in <paramref name="userSettingsXml"/>, or
        /// null when the file is missing, cannot be read or parsed, or has no
        /// such setting. Never throws. Streamed: the file can be several MB.
        /// </summary>
        internal static string ReadRecentProjectFolder(string userSettingsXml)
        {
            if (string.IsNullOrEmpty(userSettingsXml) || !File.Exists(userSettingsXml)) return null;
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
                // Studio may be writing the file: read it shared.
                using (var fs = new FileStream(userSettingsXml, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = XmlReader.Create(fs, settings))
                {
                    while (r.Read())
                    {
                        if (r.NodeType != XmlNodeType.Element || r.LocalName != "Setting") continue;
                        if (r.GetAttribute("Id") != "RecentProjectFolder") continue;
                        var v = r.ReadElementContentAsString()?.Trim();
                        if (string.IsNullOrEmpty(v) || !Path.IsPathRooted(v)) return null;
                        // "D:\Projects\" → "D:\Projects", but a drive root keeps its
                        // backslash: "D:" alone means the current folder on D.
                        var trimmed = v.TrimEnd('\\', '/');
                        return trimmed.Length <= 2 ? v : trimmed;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// The folder create_project uses when the request names none: Studio's
        /// RecentProjectFolder when it exists or can be made (its parent exists),
        /// else <paramref name="documentsProjects"/>.
        /// </summary>
        internal static string ForNewProject(string recent, string documentsProjects)
        {
            if (!string.IsNullOrEmpty(recent))
            {
                try
                {
                    if (Directory.Exists(recent)) return recent;
                    var parent = Path.GetDirectoryName(recent);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return recent;
                }
                catch { }
            }
            return documentsProjects;
        }

        /// <summary>
        /// The folder the example project goes in: <paramref name="recent"/> when
        /// <see cref="LooksLikeProjectsFolder"/>, else <paramref name="documentsProjects"/>.
        /// </summary>
        internal static string ForExample(string recent, string documentsProjects) =>
            LooksLikeProjectsFolder(recent, out _) ? recent : documentsProjects;

        // Files a folder of projects may hold beside the project folders.
        private static readonly HashSet<string> Harmless = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "projects.xml", "desktop.ini", "thumbs.db", ".ds_store" };

        /// <summary>
        /// True when <paramref name="folder"/> exists and reads as a folder of
        /// projects, not a job: no .sdlproj in it or in any folder above it (it
        /// would be inside a project), and no files of its own beyond
        /// <see cref="Harmless"/> ones (a job folder holds the client's documents,
        /// a package, a PO...). Only the folder's own files are listed, and each
        /// parent is checked for *.sdlproj only, so this stays quick on a big
        /// projects folder. <paramref name="why"/> says why not, for the log.
        /// </summary>
        internal static bool LooksLikeProjectsFolder(string folder, out string why)
        {
            why = null;
            if (string.IsNullOrWhiteSpace(folder)) { why = "Studio has no projects folder set"; return false; }
            try
            {
                if (!Directory.Exists(folder)) { why = folder + " does not exist"; return false; }
                var own = Directory.EnumerateFiles(folder)
                    .Where(f => !Harmless.Contains(Path.GetFileName(f))
                                && (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .Take(1).ToList();
                if (own.Count > 0) { why = folder + " holds files of its own (" + Path.GetFileName(own[0]) + "), so it looks like a job folder"; return false; }
                for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
                {
                    if (d.EnumerateFiles("*.sdlproj").Any())
                    {
                        why = (string.Equals(d.FullName.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                            ? folder : d.FullName) + " holds a Studio project, so it looks like a job folder";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex) { why = folder + " could not be read (" + ex.Message + ")"; return false; }
        }
    }
}
