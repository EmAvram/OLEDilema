using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OLEDilema
{
    /// <summary>
    /// Optional: dark title bars for old programs. Windows draws the title bar and keeps a light/dark switch for each window,
    /// but old programs never turn it on, so we do. Nothing is loaded into them and their processes are not opened.
    /// Windows tells us when another window becomes active; in between nothing runs.
    /// </summary>
    internal sealed class DarkTitles : IDisposable
    {
        const string Mark = "OLEDilema.DarkTitle";       // left on the windows we changed, so it can be undone after a restart too
        const int DarkMode = 20;                         // DWMWA_USE_IMMERSIVE_DARK_MODE

        delegate void WinEvent(IntPtr hook, uint what, IntPtr h, int idObject, int idChild, uint thread, uint time);
        delegate bool EnumProc(IntPtr h, IntPtr unused);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEvent call, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc call, IntPtr unused);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder name, int size);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr h, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h, string name);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

        readonly WinEvent onActive;                      // kept here, otherwise .NET would free it while Windows still calls it
        IntPtr hook;

        /// <summary>Only while Windows itself uses dark mode for programs.</summary>
        public static bool Wanted(bool on)
        {
            if (!on || SystemInformation.HighContrast) return false;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                return v is int && (int)v == 0;
            }
        }

        public DarkTitles()
        {
            // The window may still be hidden: some dialogs become active before they are shown, and no other event follows.
            onActive = delegate(IntPtr from, uint what, IntPtr h, int idObject, int idChild, uint thread, uint time) { Darken(h); };
            hook = SetWinEventHook(3, 3, IntPtr.Zero, onActive, 0, 0, 2);     // EVENT_SYSTEM_FOREGROUND; out of context, not our own windows
            if (hook == IntPtr.Zero) Log.Write("Dark title bars: Windows refused");
            EnumWindows(delegate(IntPtr h, IntPtr unused) { if (IsWindowVisible(h)) Darken(h); return true; }, IntPtr.Zero);
        }

        static void Darken(IntPtr h)
        {
            int dark;
            uint process;
            if ((Native.GetWindowLong(h, -16) & 0xC00000) != 0xC00000) return;      // no title bar
            if (DwmGetWindowAttribute(h, DarkMode, out dark, 4) != 0 || dark != 0) return;
            if (GetProp(h, Mark) != IntPtr.Zero) return;                      // the program made it light again: its choice
            GetWindowThreadProcessId(h, out process);
            if (process == GetCurrentProcessId()) return;
            StringBuilder name = new StringBuilder(64);
            GetClassName(h, name, name.Capacity);
            string type = name.ToString();
            if (type == "ApplicationFrameWindow" || type == "WinUIDesktopWin32WindowClass") return;     // new apps choose for themselves
            dark = 1;
            if (DwmSetWindowAttribute(h, DarkMode, ref dark, 4) == 0) SetProp(h, Mark, new IntPtr(1));
        }

        /// <summary>The title bars go back to how they were.</summary>
        public static void Restore()
        {
            EnumWindows(delegate(IntPtr h, IntPtr unused)
            {
                if (GetProp(h, Mark) == IntPtr.Zero) return true;
                int dark = 0;
                DwmSetWindowAttribute(h, DarkMode, ref dark, 4);
                RemoveProp(h, Mark);
                return true;
            }, IntPtr.Zero);
        }

        /// <summary>On exit the windows changed so far stay dark; new ones are light.</summary>
        public void Dispose()
        {
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            hook = IntPtr.Zero;
        }
    }
}
