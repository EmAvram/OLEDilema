using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OLEDilema
{
    internal class Settings
    {
        public double IdleMinutes = 5;          // desktop / ordinary applications
        public double FullscreenMinutes = 10;   // movie or game
        public double MovieMinutes = 0;         // full-screen movie while it plays with sound; 0 = no difference
        public double UnusedMinutes = 5;       // working only on other monitors; 0 = disabled
        public double DimMinutes = 2;           // lower brightness while you use another monitor; 0 = disabled
        public int FadeSeconds = 10;            // warning: dims gradually
        public bool Standby = true;             // after this many minutes in black, the protected monitor enters standby
        public double StandbyMinutes = 15;      // 0 = immediately
        public bool GamepadIsActivity = true;
        public bool ShortcutOn = true;          // key combination: all monitors to standby
        public Keys Shortcut = OLEDilema.Shortcut.Default;
        public bool MouseMoveWakes = false;     // clear movement over the black screen
        public bool LogEnabled = false;
        public bool DimOthers = false;          // the unprotected monitors too, while a movie or a game fills a protected one
        public bool DimWhenLocked = true;       // lowest brightness on the lock screen, if standby does not hold
        public bool WearMap = false;            // adds up the light shown by each area of the protected monitors
        public bool DarkTitles = false;         // dark title bars for old programs, in Windows dark mode
        public List<string> Monitors = new List<string>();   // EDID IDs, e.g. DELA2DE
        /// <summary>Missing monitors we already told about, with the monitors connected then: "DELA2DE>DELA25F,GSM5B7F".</summary>
        public readonly List<string> ToldMissing = new List<string>();

        // Settings and log live next to the program.
        public static string DataDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        static string FilePath { get { return Path.Combine(DataDir, "settings.ini"); } }

        /// <summary>Returns null if there are no saved settings yet.</summary>
        public static Settings Load()
        {
            if (!File.Exists(FilePath)) return null;
            Settings s = new Settings();
            foreach (string line in ReadLines())
            {
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                double d;
                bool num = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                           && d >= 0 && d <= 1440;
                switch (k)
                {
                    case "IdleMinutes": if (num && d > 0) s.IdleMinutes = d; break;
                    case "FullscreenMinutes": if (num && d > 0) s.FullscreenMinutes = d; break;
                    case "MovieMinutes": if (num) s.MovieMinutes = d; break;
                    case "UnusedMinutes": if (num) s.UnusedMinutes = d; break;
                    case "DimMinutes": if (num) s.DimMinutes = d; break;
                    case "FadeSeconds": if (num) s.FadeSeconds = (int)Math.Min(d, 60); break;
                    case "Standby": s.Standby = v != "0"; break;
                    case "StandbyMinutes": if (num) s.StandbyMinutes = d; break;
                    case "GamepadIsActivity": s.GamepadIsActivity = v == "1"; break;
                    case "ShortcutOn": s.ShortcutOn = v != "0"; break;
                    case "Shortcut": s.Shortcut = OLEDilema.Shortcut.Parse(v); break;
                    case "MouseMoveWakes": s.MouseMoveWakes = v == "1"; break;
                    case "DimOthers": s.DimOthers = v == "1"; break;
                    case "DimWhenLocked": s.DimWhenLocked = v != "0"; break;
                    case "WearMap": s.WearMap = v == "1"; break;
                    case "DarkTitles": s.DarkTitles = v == "1"; break;
                    case "LogEnabled": s.LogEnabled = v == "1"; break;
                    case "Missing": s.ToldMissing.AddRange(v.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)); break;
                    case "Brightness":
                        foreach (string one in v.Split(','))
                        {
                            string[] p = one.Split(':');
                            uint original, dimmed;
                            if (p.Length == 3 && uint.TryParse(p[1], out original) && uint.TryParse(p[2], out dimmed))
                                s.dimmed[p[0]] = new[] { original, dimmed };
                        }
                        break;
                    case "Monitors":
                        s.Monitors.AddRange(v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                        break;
                }
            }
            return s;
        }

        /// <summary>When the PC starts, an antivirus or a backup may hold the file for a few moments.</summary>
        static string[] ReadLines()
        {
            for (int i = 0; ; i++)
            {
                try { return File.ReadAllLines(FilePath); }
                catch (IOException) { if (i == 20) throw; }
                System.Threading.Thread.Sleep(250);
            }
        }

        string[] Lines()
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            List<string> lines = new List<string> {
                "IdleMinutes=" + IdleMinutes.ToString(ci),
                "FullscreenMinutes=" + FullscreenMinutes.ToString(ci),
                "MovieMinutes=" + MovieMinutes.ToString(ci),
                "UnusedMinutes=" + UnusedMinutes.ToString(ci),
                "DimMinutes=" + DimMinutes.ToString(ci),
                "FadeSeconds=" + FadeSeconds.ToString(ci),
                "Standby=" + (Standby ? "1" : "0"),
                "StandbyMinutes=" + StandbyMinutes.ToString(ci),
                "GamepadIsActivity=" + (GamepadIsActivity ? "1" : "0"),
                "ShortcutOn=" + (ShortcutOn ? "1" : "0"),
                "Shortcut=" + OLEDilema.Shortcut.ToText(Shortcut),
                "MouseMoveWakes=" + (MouseMoveWakes ? "1" : "0"),
                "DimOthers=" + (DimOthers ? "1" : "0"),
                "DimWhenLocked=" + (DimWhenLocked ? "1" : "0"),
                "WearMap=" + (WearMap ? "1" : "0"),
                "DarkTitles=" + (DarkTitles ? "1" : "0"),
                "LogEnabled=" + (LogEnabled ? "1" : "0"),
                "Monitors=" + string.Join(",", Monitors.ToArray())
            };
            if (ToldMissing.Count > 0) lines.Add("Missing=" + string.Join(";", ToldMissing.ToArray()));
            List<string> b = new List<string>();
            foreach (KeyValuePair<string, uint[]> d in dimmed) b.Add(d.Key + ":" + d.Value[0] + ":" + d.Value[1]);
            if (b.Count > 0) lines.Add("Brightness=" + string.Join(",", b.ToArray()));
            return lines.ToArray();
        }

        public override string ToString() { lock (dimmed) return string.Join(" ", Lines()); }

        public void Save()
        {
            lock (dimmed)
            {
                WriteFile(FilePath, new UTF8Encoding(false).GetBytes(string.Join("\r\n", Lines()) + "\r\n"));
            }
        }

        /// <summary>All or nothing, and all the way to disk: a power cut must not leave half a file.</summary>
        public static void WriteFile(string path, byte[] bytes)
        {
            Directory.CreateDirectory(DataDir);
            string temp = path + ".tmp";
            using (FileStream f = new FileStream(temp, FileMode.Create))
            {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        /// <summary>False if the folder is read-only or the file stays locked; the settings still apply until exit.</summary>
        public bool TrySave()
        {
            for (int i = 0; ; i++)
            {
                string error;
                try { Save(); return true; }
                catch (IOException e) { error = e.Message; }
                catch (UnauthorizedAccessException e) { error = e.Message; }
                if (i == 3) { Log.Write("Settings not saved: " + error); return false; }
                System.Threading.Thread.Sleep(50);       // an antivirus may hold the file for a moment
            }
        }

        // Original and lowered brightness, per monitor; only in the file while lowered (see MonitorControl).
        readonly Dictionary<string, uint[]> dimmed = new Dictionary<string, uint[]>();

        public bool AnyDimmed { get { lock (dimmed) return dimmed.Count > 0; } }

        public uint[] GetDimmed(string id)
        {
            uint[] v;
            lock (dimmed) return dimmed.TryGetValue(id, out v) ? v : null;
        }

        public void SetDimmed(string id, uint[] v)
        {
            lock (dimmed)
            {
                uint[] before = GetDimmed(id);
                if (v == null) dimmed.Remove(id);
                else dimmed[id] = v;
                try { Save(); }
                catch
                {
                    // Not on disk: a new record must not look saved, and a removed one is tried again.
                    if (before == null) dimmed.Remove(id);
                    else if (v == null) dimmed[id] = before;
                    throw;
                }
            }
        }
    }

    internal static class DesktopShortcut
    {
        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Black out monitor.lnk"); }
        }

        public static bool Exists { get { return File.Exists(FilePath); } }

        /// <summary>Creates the shortcut, or points it to the current executable if the program was moved.</summary>
        public static void Create()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(FilePath);
            link.TargetPath = exe;
            link.Arguments = "--black";
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            // By resource number, not ",0": Windows caches the icon by this text and could keep showing an old one.
            link.IconLocation = exe + ",-32512";
            link.Description = "Blacks out the protected monitors. Click the black screen to wake them.";
            link.Save();
            Native.IconChanged(FilePath);
        }
    }

    internal static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        // Windows remembers here what was disabled in Task Manager; an odd first byte = disabled.
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string Name = "OLEDilema";

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        /// <summary>True only if Windows really starts this executable, not a copy in another folder.</summary>
        public static bool Enabled
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    byte[] b = k == null ? null : k.GetValue(Name) as byte[];
                    if (b != null && b.Length > 0 && (b[0] & 1) == 1) return false;
                }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && string.Equals(k.GetValue(Name) as string, Command,
                        StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(Name, Command);
                    else k.DeleteValue(Name, false);
                }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                    if (value && k != null) k.DeleteValue(Name, false);
            }
        }
    }

    /// <summary>When and why the screen went black or woke up. Off by default, turned on from the menu.</summary>
    internal static class Log
    {
        public static bool Enabled;

        public static string FilePath { get { return Path.Combine(Settings.DataDir, "log.txt"); } }

        public static void Write(string text)
        {
            if (!Enabled) return;
            try
            {
                Directory.CreateDirectory(Settings.DataDir);
                string f = FilePath;
                FileInfo fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 200000) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
