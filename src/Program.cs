using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("OLEDilema")]
[assembly: AssemblyProduct("OLEDilema")]
[assembly: AssemblyDescription("Burn-in protection for OLED monitors")]
[assembly: AssemblyVersion("1.6.3.0")]

namespace OLEDilema
{
    internal static class Program
    {
        const string MutexName = "OLEDilema.SingleInstance";

        /// <summary>Sends a command to the instance already running.</summary>
        static bool Send(int message)
        {
            IntPtr h = Native.FindWindow(null, TrayApp.HostTitle);
            return h != IntPtr.Zero && Native.PostMessage(h, message, IntPtr.Zero, IntPtr.Zero);
        }

        // Arguments: --install (start with Windows, desktop shortcut, launch), --quit, --black (black out now),
        //            --all-off (all monitors to standby),
        //            --restarted (Windows starts it again after a crash),
        //            --data <folder> (separate settings, for tests), --make-icon <file>
        [STAThread]
        static int Main(string[] args)
        {
            bool welcome = false, black = false;
            string dataDir = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--make-icon" && i + 1 < args.Length) { IconArt.WriteIco(args[i + 1]); return 0; }
                if (args[i] == "--data" && i + 1 < args.Length) Settings.DataDir = dataDir = Path.GetFullPath(args[++i]);
                else if (args[i] == "--quit") return StopRunning() ? 0 : 1;
                else if (args[i] == "--black")
                {
                    if (Send(TrayApp.MsgBlack)) return 0;
                    black = true;       // not running yet: start it and black out at once
                }
                else if (args[i] == "--all-off") return Send(TrayApp.MsgAllOff) ? 0 : 1;
                else if (args[i] == "--install") return Install();
                else if (args[i] == "--welcome") welcome = true;
                else if (args[i] == Recovery.Argument) Recovery.Restarted = true;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Recovery.Start(dataDir);
            bool first;
            using (Mutex mutex = new Mutex(true, MutexName, out first))
            {
                if (!first)
                {
                    if (!Recovery.Restarted) Send(TrayApp.MsgShowSettings);     // started by hand in the meantime
                    return 0;
                }
                using (TrayApp app = new TrayApp(welcome, black))
                    Application.Run();
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static bool StopRunning()
        {
            for (int i = 0; i < 80; i++)
            {
                bool free;
                using (new Mutex(false, MutexName, out free)) { }
                if (free) return true;
                if (i % 10 == 0) Send(TrayApp.MsgQuit);
                Thread.Sleep(100);
            }
            return false;
        }

        static int Install()
        {
            if (!StopRunning())
            {
                MessageBox.Show("Could not close the version that is already running.", "OLEDilema");
                return 1;
            }
            Startup.Enabled = true;
            DesktopShortcut.Create();
            Process.Start(Assembly.GetExecutingAssembly().Location, "--welcome");
            return 0;
        }
    }
}
