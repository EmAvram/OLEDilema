using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace OLEDilema
{
    internal static class Native
    {
        public const int WM_INPUT = 0x00FF;
        public const int WM_SETCURSOR = 0x0020;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int WM_SYSCOMMAND = 0x0112;
        public const int SC_MONITORPOWER = 0xF170;

        public const int WS_EX_TRANSPARENT = 0x20;
        public const int WS_EX_TOPMOST = 0x8;
        public const int WS_EX_TOOLWINDOW = 0x80;
        public const int WS_EX_LAYERED = 0x80000;
        public const int WS_EX_NOACTIVATE = 0x8000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort UsagePage, Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_STATE
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LX, LY, RX, RY;
        }

        public const int WM_CLOSE = 0x10;
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid setting, int flags);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("xinput1_4.dll")] public static extern int XInputGetState(int user, out XINPUT_STATE state);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        /// <summary>Any key or mouse button held right now.</summary>
        public static bool AnyKeyDown()
        {
            for (int key = 1; key < 255; key++) if (GetAsyncKeyState(key) < 0) return true;
            return false;
        }

        [DllImport("user32.dll")] static extern bool GetWindowBand(IntPtr h, out uint band);   // undocumented
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);

        /// <summary>
        /// Windows does not count controllers as activity, so playing would not stop it from turning the monitors off.
        /// If it already did, only real input lights them, so we send a mouse movement of zero pixels.
        /// </summary>
        public static void KeepMonitorsOn(bool lightThem)
        {
            SetThreadExecutionState(3);              // ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED: once, it only restarts the timers
            if (lightThem) mouse_event(1, 0, 0, 0, UIntPtr.Zero);
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>
        /// Start, Search, Task View etc. live in a layer above "topmost" windows, so they would stay
        /// lit above the black. If one is open, we close it with Esc. True = check again shortly.
        /// </summary>
        public static bool DismissShellPanel()
        {
            try
            {
                uint band;
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero || !GetWindowBand(h, out band) || band <= 1)
                {
                    // A click on our tray icon gives the focus to the taskbar and leaves Start open: Esc would not reach it.
                    IntPtr panel = h == IntPtr.Zero || IsShell(h) ? ShellPanel(System.Windows.Forms.SystemInformation.VirtualScreen) : IntPtr.Zero;
                    if (panel == IntPtr.Zero || !SetForegroundWindow(panel)) return false;
                    if (GetForegroundWindow() != panel) return true;
                }
            }
            catch (EntryPointNotFoundException) { return false; }
            keybd_event(0x1B, 1, 0, UIntPtr.Zero);
            keybd_event(0x1B, 1, 2, UIntPtr.Zero);
            return true;
        }

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);

        /// <summary>Does the window belong to the same process as the taskbar?</summary>
        static bool IsShell(IntPtr h)
        {
            uint process, shell;
            GetWindowThreadProcessId(h, out process);
            GetWindowThreadProcessId(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null), out shell);
            return process == shell;
        }

        /// <summary>Start, Search or a similar open panel in this area; notifications (layer 4) are handled separately.</summary>
        static IntPtr ShellPanel(Rectangle area)
        {
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero)
            {
                uint band;
                if (IsWindowVisible(h) && GetWindowBand(h, out band) && band > 1 && band != 4 && Covers(h, area, 100)) return h;
            }
            return IntPtr.Zero;
        }

        /// <summary>While a panel is open, Windows raises the taskbar above the black too.</summary>
        static bool TaskbarRaised(Rectangle area)
        {
            foreach (string type in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr h = IntPtr.Zero;
                uint band;
                while ((h = FindWindowEx(IntPtr.Zero, h, type, null)) != IntPtr.Zero)
                    if (GetWindowBand(h, out band) && band > 1 && IsWindowVisible(h) && Covers(h, area, 10)) return true;
            }
            return false;
        }

        /// <summary>Is the window really drawn, over at least this many pixels of the area in both directions?</summary>
        static bool Covers(IntPtr h, Rectangle area, int least)
        {
            RECT r;
            int cloaked;
            if (!GetWindowRect(h, out r) || DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0 || cloaked != 0) return false;
            Rectangle seen = Rectangle.Intersect(area, Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
            return seen.Width > least && seen.Height > least;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(int evt, uint flags, string item, IntPtr item2);

        /// <summary>Tells the desktop to redraw the file's icon.</summary>
        public static void IconChanged(string path) { SHChangeNotify(0x2000, 0x1005, path, IntPtr.Zero); }

        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        /// <summary>
        /// Gives back memory only used at startup, by the settings window or by finished work. Takes about 20 ms of CPU
        /// time, so it is called rarely.
        /// </summary>
        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(new IntPtr(-1), new IntPtr(-1), new IntPtr(-1));
        }

        /// <summary>Tick (ms, 32-bit) of the last keyboard/mouse input, from any application.</summary>
        public static uint LastInputTick()
        {
            LASTINPUTINFO i = new LASTINPUTINFO();
            i.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            return GetLastInputInfo(ref i) ? i.dwTime : Now();
        }

        public static uint Now() { return unchecked((uint)Environment.TickCount); }

        /// <summary>The difference a-b in ms, correct even when the 32-bit counter wraps around.</summary>
        public static int Diff(uint a, uint b) { return unchecked((int)(a - b)); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);

        /// <summary>
        /// Windows notifications on screen now. They live in a layer (band 4) above any normal window, so above the black too.
        /// </summary>
        public static List<IntPtr> Toasts()
        {
            List<IntPtr> found = new List<IntPtr>();
            try
            {
                IntPtr h = IntPtr.Zero;
                while ((h = FindWindowEx(IntPtr.Zero, h, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero)
                {
                    uint band;
                    int cloaked;
                    if (IsWindowVisible(h) && GetWindowBand(h, out band) && band == 4
                        && DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked == 0) found.Add(h);
                }
            }
            catch (EntryPointNotFoundException) { }
            return found;
        }

        /// <summary>Moves the window's bottom right corner, without activating it or changing its size.</summary>
        public static void MoveCorner(IntPtr h, int right, int bottom)
        {
            RECT r;
            if (GetWindowRect(h, out r))
                SetWindowPos(h, IntPtr.Zero, right - (r.Right - r.Left), bottom - (r.Bottom - r.Top), 0, 0, 0x4015);
        }

        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint direction);

        /// <summary>
        /// A visible window in a layer above any normal window, so above the black too: for example Task Manager with
        /// "Always on top". We cannot cover it, and administrator windows cannot even be moved.
        /// </summary>
        public static bool AnyAboveBlack(Rectangle area)
        {
            try
            {
                // The list below leaves out the panels of Windows itself.
                if (ShellPanel(area) != IntPtr.Zero || TaskbarRaised(area)) return true;
                // The high layers come first, so we stop at the first window of the normal layer.
                for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2))
                {
                    uint band;
                    if (!GetWindowBand(h, out band)) continue;
                    if (band <= 1) return false;
                    if (!IsWindowVisible(h) || (GetWindowLong(h, -20) & WS_EX_TRANSPARENT) != 0) continue;
                    if (Covers(h, area, 100)) return true;
                }
            }
            catch (EntryPointNotFoundException) { }
            return false;
        }

        [DllImport("wtsapi32.dll")]
        static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr data, out int size);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
        public static bool? LockOverride = null;      // for tests only

        /// <summary>The real session state, in case the lock or unlock event was missed.</summary>
        public static bool SessionLocked()
        {
            if (LockOverride.HasValue) return LockOverride.Value;
            IntPtr p;
            int size;
            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 25, out p, out size)) return false;    // WTSSessionInfoEx
            try { return size >= 20 && Marshal.ReadInt32(p) == 1 && Marshal.ReadInt32(p, 16) == 0; }
            finally { WTSFreeMemory(p); }
        }

        public static bool IsDesktop(IntPtr h)
        {
            StringBuilder cls = new StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            string c = cls.ToString();
            return c == "Progman" || c == "WorkerW";
        }

        /// <summary>Is there a full-screen window (movie, game) on this monitor?</summary>
        public static bool IsFullscreenOn(Rectangle b)
        {
            // Center and corners: a small window kept on top (Task Manager, a chat) must not hide the movie.
            const int e = 10;
            return IsFullscreenAt(b, b.Left + b.Width / 2, b.Top + b.Height / 2)
                || IsFullscreenAt(b, b.Left + e, b.Top + e) || IsFullscreenAt(b, b.Right - e, b.Top + e)
                || IsFullscreenAt(b, b.Left + e, b.Bottom - e) || IsFullscreenAt(b, b.Right - e, b.Bottom - e);
        }

        static bool IsFullscreenAt(Rectangle b, int x, int y)
        {
            POINT p; p.X = x; p.Y = y;
            IntPtr h = WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            h = GetAncestor(h, 2);
            if (IsDesktop(h)) return false;
            RECT r;
            if (!GetWindowRect(h, out r)) return false;
            if (r.Left > b.Left || r.Top > b.Top || r.Right < b.Right || r.Bottom < b.Bottom) return false;
            const int WS_CAPTION = 0xC00000;
            return (GetWindowLong(h, -16) & WS_CAPTION) != WS_CAPTION;
        }
    }
}
