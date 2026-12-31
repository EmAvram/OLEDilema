using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>
    /// An error must not leave the monitor unprotected. A single one is logged and the app goes on. If it crashes or keeps
    /// failing, Windows starts it again, so no second process has to watch over it.
    /// </summary>
    internal static class Recovery
    {
        public const string Argument = "--restarted";
        const int Enough = 5, Window = 10 * 60000;
        const int MinRun = 65000;                    // Windows only restarts a program that ran for at least a minute

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterApplicationRestart(string arguments, int flags);

        public static bool Restarted;                // this instance was started by Windows after a crash
        static readonly uint started = Native.Now();
        static uint firstError;
        static int errors;

        public static void Start(string dataDir)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { OnError(e.Exception); };
            string arguments = Argument + (dataDir == null ? "" : " --data \"" + dataDir.TrimEnd('\\') + "\"");
            RegisterApplicationRestart(arguments, 4 | 8);      // not after an update or a reboot: startup does that
        }

        /// <summary>Without this, .NET would show its own error window, lit and with a button that closes the app.</summary>
        static void OnError(Exception e)
        {
            Log.Write("Error: " + e);
            uint now = Native.Now();
            if (GiveUp(now, Native.Diff(now, started))) Environment.FailFast("OLEDilema keeps failing", e);
        }

        /// <summary>After a restart it waits longer, so that an error that never goes away does not restart it every minute.</summary>
        static bool GiveUp(uint now, int ran)
        {
            if (errors == 0 || Native.Diff(now, firstError) > Window) { errors = 0; firstError = now; }
            errors++;
            return errors >= Enough && ran >= (Restarted ? Window : MinRun);
        }
    }
}
