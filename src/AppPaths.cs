using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // Where Rz3 keeps the state the mouse cannot store.
    //
    // Before 1.5.0 each of these files lived next to Rz3.exe. Two things followed from that and the
    // user felt both: a new version folder started with a fresh configuration, and uninstalling a
    // version deleted the host actions with it (the installer's "keep my settings" answer asked
    // about %LOCALAPPDATA%\Rz3, a folder no older version ever created).
    //
    // They now live in ONE shared, version-independent folder - %LOCALAPPDATA%\Rz3 - so upgrading,
    // installing versions side by side and uninstalling an old version all leave the settings
    // alone. The program itself still installs per version, in
    // %LOCALAPPDATA%\Programs\Rz3\<version>.
    //
    // "--datadir <folder>" overrides the folder. The lab switches use it: before 1.5.0 a test run
    // was isolated simply by copying Rz3.exe into a scratch folder, and that trick stops working
    // once the state is shared - so isolation has to be explicit.
    // ---------------------------------------------------------------------------------------
    public static class AppPaths
    {
        public const string OverrideSwitch = "--datadir";

        // User state, not program files. Only these are migrated out of an older layout.
        static readonly string[] StateFiles = new string[]
        {
            "rz3_host.json", "rz3_names.json", "rz3_dpi.json", "rz3_ui.json",
            "rz3_rate_cal.json", "rz3_power.json", "rz3_rgb.json",
            "rz3_host.log", "rz3_crash.log"
        };

        static string _folder;
        static bool _overridden;
        static bool _fallback;
        static bool _migrated;

        // True when --datadir was given. A lab run must never touch the real configuration, and it
        // must not pull it in either.
        public static bool IsOverridden { get { Ensure(); return _overridden; } }

        public static string Folder { get { Ensure(); return _folder; } }

        public static string StateFile(string name) { return Path.Combine(Folder, name); }

        static void Ensure()
        {
            if (_folder != null) return;

            string wanted = OverrideFolder();
            _overridden = wanted != null;
            if (wanted == null)
                wanted = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rz3");

            string resolved = null;
            try
            {
                resolved = Path.GetFullPath(wanted);
                Directory.CreateDirectory(resolved);
            }
            catch { resolved = null; }

            if (resolved == null)
            {
                // A configuration folder we cannot create must never stop the program. Fall back to
                // the folder the program runs from, which is where the pre-1.5 versions kept
                // everything anyway.
                try { resolved = Path.GetFullPath(Application.StartupPath); } catch { resolved = "."; }
                _fallback = true;
            }
            _folder = resolved;
        }

        // "--datadir X", "--datadir=X". null = not given, "" = given without a value (ignored).
        static string OverrideFolder()
        {
            string[] args;
            try { args = Environment.GetCommandLineArgs(); } catch { return null; }
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == null) continue;
                if (a == OverrideSwitch)
                {
                    string value = i + 1 < args.Length ? args[i + 1] : "";
                    if (value == null) value = "";
                    value = value.Trim();
                    return value.Length > 0 ? value : null;
                }
                string prefix = OverrideSwitch + "=";
                if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string value = a.Substring(prefix.Length).Trim();
                    return value.Length > 0 ? value : null;
                }
            }
            return null;
        }

        // Copies pre-1.5 state into the shared folder: once, never overwriting, and only for files
        // that are not there yet. Returns a one-line report for the log ("" when nothing moved).
        //
        // Sources, in order: the folder the program runs from (an in-place upgrade, or a portable
        // copy), then every installed version folder, newest first - installing 1.5.0 next to 1.0.1
        // still has to find 1.0.1's host actions.
        public static string MigrateLegacy()
        {
            Ensure();
            if (_migrated) return "";
            _migrated = true;
            if (_overridden || _fallback) return "";
            return MigrateInto(_folder, LegacySources());
        }

        // The copy loop itself, separated out so a logic test can run it against two scratch folders
        // instead of the user's real ones.
        public static string MigrateInto(string targetFolder, List<string> sources)
        {
            if (targetFolder == null || sources == null) return "";
            int copied = 0;
            StringBuilder names = new StringBuilder();

            foreach (string name in StateFiles)
            {
                string target = Path.Combine(targetFolder, name);
                try { if (File.Exists(target)) continue; }
                catch { continue; }

                foreach (string dir in sources)
                {
                    try
                    {
                        string src = Path.Combine(dir, name);
                        if (!File.Exists(src)) continue;
                        if (SamePath(src, target)) break;      // running from the shared folder
                        File.Copy(src, target, false);
                        copied++;
                        if (names.Length > 0) names.Append(", ");
                        names.Append(name);
                        break;
                    }
                    catch { }
                }
            }

            if (copied == 0) return "";
            return "settings moved into " + targetFolder + " (" + copied + " file(s): " + names + ")";
        }

        static List<string> LegacySources()
        {
            List<string> list = new List<string>();
            try { Add(list, Application.StartupPath); } catch { }
            try
            {
                string root = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Rz3");
                if (Directory.Exists(root))
                {
                    List<DirectoryInfo> dirs = new List<DirectoryInfo>(new DirectoryInfo(root).GetDirectories());
                    dirs.Sort(delegate(DirectoryInfo a, DirectoryInfo b)
                    {
                        return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                    });
                    foreach (DirectoryInfo d in dirs) Add(list, d.FullName);
                }
            }
            catch { }
            return list;
        }

        static void Add(List<string> list, string dir)
        {
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                foreach (string existing in list)
                    if (SamePath(existing, full)) return;
                list.Add(full);
            }
            catch { }
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
