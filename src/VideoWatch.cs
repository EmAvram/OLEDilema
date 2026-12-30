using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OLEDilema
{
    /// <summary>
    /// Is a video or a game playing in a normal window on a monitor? Windows does not say it directly, so three things must be
    /// true: a program asks Windows to keep the screen on, a program plays sound, and that program has a large window there.
    /// Only asked once the monitor is about to dim or go black. The first question is almost free and usually ends it; the
    /// others run rarely, on another thread, because a stuck sound driver must not stop the protection.
    /// </summary>
    internal class VideoWatch
    {
        const int CheckMs = 30000;       // between two checks
        const int RecheckMs = 4000;      // while it is silent, it may be only a quiet scene
        const int HoldMs = 60000;        // still counts as playing this long after the last sound
        const int FirstHoldMs = 10000;   // the first check may fall on a quiet moment
        const int StuckMs = 10000;       // no answer after this long: counts as not playing
        const int Columns = 10, Rows = 6, LargePoints = 6;      // a large window covers a tenth of the monitor

        enum Found { Nothing, Silent, Sound }

        class Item
        {
            public Rectangle Area;
            public uint Started;         // the last check
            public volatile bool Busy;
            public volatile bool Heard;  // since the questions about this monitor began
            public volatile uint Until;  // counts as playing until then
            public bool Playing;         // the last answer, for the log
        }

        readonly List<Item> items = new List<Item>();
        static volatile bool loaded;     // Windows sound parts, loaded by the first check
        bool trimmed;

        /// <summary>True once, after the first check: what was only needed for loading can be given back.</summary>
        public bool JustLoaded
        {
            get
            {
                if (trimmed || !loaded) return false;
                return trimmed = true;
            }
        }

        /// <summary>Quick enough for the main timer: gives the last known answer and starts a new check when needed.</summary>
        public bool PlayingOn(Rectangle area)
        {
            Item i = items.Find(delegate(Item x) { return x.Area == area; });
            if (i == null)
            {
                i = new Item();
                i.Area = area;
                i.Started = i.Until = Native.Now() - 10 * CheckMs;
                items.Add(i);
            }
            bool playing = Ask(i, Native.Now());
            if (playing != i.Playing) Log.Write(playing ? "A video or game may be playing in a window" : "No video or game in a window any more");
            return i.Playing = playing;
        }

        /// <summary>For the menu: waits a moment for the answer.</summary>
        public bool PlayingNow(Rectangle area)
        {
            bool playing = PlayingOn(area);
            for (int n = 0; n < 10 && playing && items.Exists(delegate(Item x) { return x.Busy; }); n++) Thread.Sleep(10);
            return playing && PlayingOn(area);
        }

        static bool Ask(Item i, uint now)
        {
            int age = Native.Diff(now, i.Started);
            if (i.Busy) return age >= 0 && age < StuckMs && Holds(i, now);
            bool keptOn = ScreenKeptOn();
            // Nobody asked for a while, so the monitor was in use: start over. A negative age means 25 days have passed.
            if (age < 0 || age > CheckMs + 15000)
            {
                i.Heard = false;
                i.Until = keptOn ? unchecked(now + FirstHoldMs) : now;
                age = CheckMs;
            }
            bool holds = Holds(i, now);
            int left = Native.Diff(i.Until, now);
            bool quiet = holds && left < HoldMs - CheckMs - RecheckMs;
            if (keptOn && age >= (quiet ? RecheckMs : CheckMs))
            {
                i.Started = now;
                i.Busy = true;
                ThreadPool.QueueUserWorkItem(delegate { Check(i); });
            }
            else if (!keptOn && age >= CheckMs) i.Started = now;      // keeps the questions going, nothing else to do
            return holds;
        }

        static bool Holds(Item i, uint now)
        {
            int left = Native.Diff(i.Until, now);
            return left > 0 && left <= HoldMs;
        }

        static void Check(Item i)
        {
            try
            {
                Found f = Look(i.Area);
                uint now = Native.Now();
                if (f == Found.Sound) { i.Heard = true; i.Until = unchecked(now + HoldMs); }
                else if (f == Found.Nothing && !i.Heard) i.Until = now;
            }
            catch (Exception ex)
            {
                i.Until = Native.Now();      // for example no sound device: the normal times apply
                Log.Write("Video check: " + ex.Message);
            }
            finally { i.Busy = false; loaded = true; }
        }

        // ---------------------------------------------------------------- the three questions

        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, out uint output, uint outputSize);

        /// <summary>Does any program ask Windows not to turn the screen off? Video players do.</summary>
        static bool ScreenKeptOn()
        {
            uint state;
            return CallNtPowerInformation(16, IntPtr.Zero, 0, out state, 4) == 0 && (state & 2) != 0;     // ES_DISPLAY_REQUIRED
        }

        static Found Look(Rectangle area)
        {
            List<string> open = new List<string>(), loud = new List<string>();
            FindSound(open, loud);
            if (open.Count == 0) return Found.Nothing;
            if (HasLargeWindow(loud, area)) return Found.Sound;
            return HasLargeWindow(open, area) ? Found.Silent : Found.Nothing;
        }

        /// <summary>Programs with an open sound stream, and those heard right now.</summary>
        static void FindSound(List<string> open, List<string> loud)
        {
            object devices = null;
            IMMDeviceCollection list = null;
            try
            {
                devices = new MMDeviceEnumerator();
                // All of them: Windows can send each program to another device.
                Marshal.ThrowExceptionForHR(((IMMDeviceEnumerator)devices).EnumAudioEndpoints(0, 1, out list));
                uint count;
                list.GetCount(out count);
                for (uint n = 0; n < count; n++)
                {
                    IMMDevice device = null;
                    object manager = null;
                    IAudioSessionEnumerator sessions = null;
                    try
                    {
                        Guid id = typeof(IAudioSessionManager2).GUID;
                        if (list.Item(n, out device) != 0 || device.Activate(ref id, 23, IntPtr.Zero, out manager) != 0
                            || ((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) != 0) continue;
                        int total;
                        sessions.GetCount(out total);
                        for (int s = 0; s < total; s++) ReadSession(sessions, s, open, loud);
                    }
                    finally { Release(sessions); Release(manager); Release(device); }
                }
            }
            finally { Release(list); Release(devices); }
        }

        static void ReadSession(IAudioSessionEnumerator sessions, int index, List<string> open, List<string> loud)
        {
            IAudioSessionControl2 session = null;
            try
            {
                int state;
                uint process;
                float peak;
                if (sessions.GetSession(index, out session) != 0 || session.GetState(out state) != 0 || state != 1) return;
                session.GetProcessId(out process);
                string program = process == 0 ? null : ProgramOf(process);      // 0 = the sounds of Windows itself
                if (program == null) return;
                open.Add(program);
                if (((IAudioMeterInformation)session).GetPeakValue(out peak) == 0 && peak > 0) loud.Add(program);
            }
            finally { Release(session); }
        }

        static void Release(object o) { if (o != null) Marshal.ReleaseComObject(o); }

        /// <summary>
        /// Compared by program file, because browsers play the sound from another process than the one with the window.
        /// Looking at points of the monitor leaves out covered and minimized windows.
        /// </summary>
        static bool HasLargeWindow(List<string> programs, Rectangle area)
        {
            if (programs.Count == 0) return false;
            Dictionary<uint, bool> known = new Dictionary<uint, bool>();
            int points = 0;
            for (int n = 0; n < Columns * Rows; n++)
            {
                Native.POINT p;
                p.X = area.Left + (2 * (n % Columns) + 1) * area.Width / (2 * Columns);
                p.Y = area.Top + (2 * (n / Columns) + 1) * area.Height / (2 * Rows);
                IntPtr h = Native.WindowFromPoint(p), top = Native.GetAncestor(h, 2);
                if (h == IntPtr.Zero || Native.IsDesktop(top)) continue;
                // Store apps and programs with a browser inside: the part with the video belongs to another process than the frame.
                if (IsOneOf(h, programs, known) || (top != h && IsOneOf(top, programs, known))) points++;
            }
            return points >= LargePoints;
        }

        static bool IsOneOf(IntPtr window, List<string> programs, Dictionary<uint, bool> known)
        {
            uint process;
            bool yes;
            if (GetWindowThreadProcessId(window, out process) == 0) return false;
            if (!known.TryGetValue(process, out yes))
            {
                string program = ProgramOf(process);
                known[process] = yes = program != null && programs.Contains(program);
            }
            return yes;
        }

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        static string ProgramOf(uint process)
        {
            IntPtr h = OpenProcess(0x1000, false, process);      // limited information, also allowed for administrator programs
            if (h == IntPtr.Zero) return null;
            try
            {
                int size = 1024;
                StringBuilder name = new StringBuilder(size);
                return QueryFullProcessImageName(h, 0, name, ref size) ? name.ToString().ToLowerInvariant() : null;
            }
            finally { CloseHandle(h); }
        }

        // ---------------------------------------------------------------- Windows sound interfaces; unused methods only keep the order

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        interface IAudioSessionManager2
        {
            void Unused1(); void Unused2();
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);      // 1 = active
            void Unused1(); void Unused2(); void Unused3(); void Unused4(); void Unused5();
            void Unused6(); void Unused7(); void Unused8(); void Unused9(); void Unused10();
            [PreserveSig] int GetProcessId(out uint process);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }
    }
}
