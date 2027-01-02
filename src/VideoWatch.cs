using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace OLEDilema
{
    /// <summary>
    /// Is a video or a game playing in a normal window on a monitor? Windows does not say it directly, so three things must be
    /// true: a program asks Windows to keep the screen on, a program plays sound, and that program has a large window there.
    /// Only asked once the monitor is about to dim or go black, or while it is not used and something fills it, to notice a
    /// pause. The first question is almost free and usually ends it; the
    /// others run rarely, on another thread, because a stuck sound driver must not stop the protection.
    /// </summary>
    internal class VideoWatch
    {
        const int CheckMs = 30000;       // between two checks
        const int RecheckMs = 4000;      // while it is silent, it may be only a quiet scene
        const int HoldMs = 60000;        // still counts as playing this long after the last sound
        const int FirstHoldMs = 10000;   // the first check may fall on a quiet moment
        const int StuckMs = 10000;       // no answer after this long: counts as not playing
        const int Lines = 8, Step = 4;   // to see movement: this many thin lines of the monitor, every fourth pixel
        const int SampleMs = 25000;      // at least this long between two looks, so that a calm scene still changes
        const int MovesLimit = 3;        // this many with one: plays again. Our own dimming is at most two of them
        const int StillLimit = 2;        // this many looks without any change: paused
        const int Columns = 10, Rows = 6, LargePoints = 6;      // a large window covers a tenth of the monitor

        enum Found { Nothing, Silent, Sound }

        class Item
        {
            public Rectangle Area;
            public uint Started;         // the last check
            public volatile bool Busy;
            public volatile bool Heard;  // since the questions about this monitor began
            public volatile uint Until;  // counts as playing until then
            public volatile string Program;      // who plays the sound; null = not known yet
            public volatile bool Game;
            public volatile uint MovieAsked;     // only then is it worth looking for movement
            public volatile int Still;           // looks in a row without any change
            public volatile int Moves;           // looks in a row with a change
            public volatile uint Alive;          // the last time it surely played
            public volatile bool Played;         // full screen: it was heard since it fills the monitor
            public bool Paused, WhileSound;      // full screen: it stopped; WhileSound = something else of the same program is heard
            public int[] Seen;                   // the last look, used only by the check
            public uint SeenAt;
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

        /// <summary>What was heard on this monitor is over, and when it was last heard.</summary>
        public Action<Rectangle, uint> Stopped;

        /// <summary>Quick enough for the main timer: gives the last known answer and starts a new check when needed.</summary>
        public bool PlayingOn(Rectangle area)
        {
            Item i = ItemFor(area);
            bool playing = Ask(i, Native.Now());
            if (playing != i.Playing) Log.Write(playing ? "A video or game may be playing in a window" : "No video or game in a window any more");
            bool stopped = i.Playing && !playing && i.Heard;
            i.Playing = playing;
            if (stopped && Stopped != null) Stopped(area, i.Alive);
            return playing;
        }

        Item ItemFor(Rectangle area)
        {
            Item i = items.Find(delegate(Item x) { return x.Area == area; });
            if (i != null) return i;
            i = new Item();
            i.Area = area;
            i.Started = i.Until = i.MovieAsked = i.Alive = Native.Now() - 10 * CheckMs;
            items.Add(i);
            return i;
        }

        /// <summary>
        /// For a full-screen movie: also not a game, because its sound goes on in a menu too, and the picture must move. The sound
        /// may come from another window of the same program, while the movie here is paused.
        /// </summary>
        public bool MovieOn(Rectangle area)
        {
            Item i = ItemFor(area);
            i.MovieAsked = Native.Now();
            return PlayingOn(area) && !i.Game && i.Still < StillLimit;
        }

        /// <summary>
        /// For something that fills the monitor: true once, when it is paused or ended on its last picture. What was never heard,
        /// like a silent game, is left alone. Noticed within about a minute, because a quiet scene is not a pause.
        /// </summary>
        /// <param name="since">The last time it surely played.</param>
        public bool JustPaused(Rectangle area, out uint since)
        {
            Item i = ItemFor(area);
            i.MovieAsked = Native.Now();
            bool sound = PlayingOn(area);
            since = i.Alive;
            if (sound && !i.Heard) return false;         // not known yet
            if (sound) i.Played = true;
            if (i.Paused)
            {
                if ((sound && !i.WhileSound) || i.Moves >= MovesLimit) i.Paused = false;
                return false;
            }
            bool still = !i.Game && i.Still >= StillLimit;
            // Players stop asking Windows to keep the screen on when paused. If another program still asks, the picture decides.
            if (!i.Played || (!still && (sound || ScreenKeptOn()))) return false;
            i.Paused = true;
            i.WhileSound = sound;
            i.Moves = 0;
            Log.Write("The full-screen movie or game is paused or over");
            return true;
        }

        /// <summary>The last answer of JustPaused.</summary>
        public bool Paused(Rectangle area)
        {
            return items.Exists(delegate(Item x) { return x.Area == area && x.Paused; });
        }

        /// <summary>You used it, so it may play again; or, if it does not fill the monitor any more, forget it.</summary>
        public void Again(Rectangle area, bool gone)
        {
            Item i = items.Find(delegate(Item x) { return x.Area == area; });
            if (i == null) return;
            i.Paused = false;
            if (gone && i.Played) { i.Played = false; i.Still = 0; }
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
                i.Heard = i.Game = false;
                i.Program = null;
                i.Still = 0;
                i.Seen = null;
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
                string program;
                Found f = Look(i.Area, out program);
                if (f == Found.Sound && program != i.Program)
                {
                    i.Game = IsGame(program);
                    i.Program = program;
                }
                if ((f == Found.Sound || i.Played) && !i.Game && Native.Diff(Native.Now(), i.MovieAsked) < 5000) LookForMovement(i);
                uint now = Native.Now();
                if (f == Found.Sound && (i.Game || i.Still == 0)) i.Alive = now;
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

        /// <summary>
        /// Compares a few thin lines of the monitor with those from half a minute ago. A paused movie is exactly the same.
        /// The pixels only stay in memory until the next look.
        /// </summary>
        static void LookForMovement(Item i)
        {
            uint now = Native.Now();
            if (i.Seen != null && Native.Diff(now, i.SeenAt) < SampleMs) return;
            bool black;
            int[] seen;
            try { seen = ReadLines(i.Area, out black); }
            catch (System.ComponentModel.Win32Exception) { i.Still = 0; return; }      // for example while Windows asks for permission
            // All black: a protected movie that cannot be read, or a dark scene. Then only the sound counts.
            if (black || i.Seen == null) i.Still = 0;
            else if (Moved(i.Seen, seen)) { i.Still = 0; i.Moves = i.Moves + 1; }
            else { i.Still = i.Still + 1; i.Moves = 0; }
            i.Seen = seen;
            i.SeenAt = now;
            if (i.Still == StillLimit) Log.Write("The full-screen picture stands still");
        }

        static int[] ReadLines(Rectangle area, out bool black)
        {
            int columns = area.Width / Step, lit = 0;
            int[] seen = new int[columns * Lines];
            using (Bitmap b = new Bitmap(area.Width, Lines, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                    for (int n = 0; n < Lines; n++)
                        g.CopyFromScreen(area.Left, area.Top + (2 * n + 1) * area.Height / (2 * Lines), 0, n, new Size(area.Width, 1));
                BitmapData d = b.LockBits(new Rectangle(0, 0, area.Width, Lines), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int n = 0; n < seen.Length; n++)
                    {
                        seen[n] = Marshal.ReadInt32(d.Scan0, n / columns * d.Stride + n % columns * Step * 4) & 0xFFFFFF;
                        if (Difference(seen[n], 0) > 24) lit++;
                    }
                }
                finally { b.UnlockBits(d); }
            }
            black = lit < seen.Length / 200;
            return seen;
        }

        /// <summary>More than one pixel in a thousand is clearly different.</summary>
        static bool Moved(int[] before, int[] after)
        {
            int changed = 0;
            for (int n = 0; n < after.Length; n++) if (Difference(before[n], after[n]) > 24) changed++;
            return changed > after.Length / 1000;
        }

        static int Difference(int a, int b)
        {
            return Math.Abs((a & 255) - (b & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16 & 255) - (b >> 16 & 255));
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

        static Found Look(Rectangle area, out string program)
        {
            program = null;
            List<string> open = new List<string>(), loud = new List<string>();
            FindSound(open, loud);
            if (open.Count == 0) return Found.Nothing;
            program = WithLargeWindow(loud, area);
            if (program != null) return Found.Sound;
            return WithLargeWindow(open, area) != null ? Found.Silent : Found.Nothing;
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
        /// The first of these programs that covers a tenth of the monitor, or null. Compared by program file, because browsers
        /// play the sound from another process than the one with the window. Looking at points of the monitor leaves out covered
        /// and minimized windows.
        /// </summary>
        static string WithLargeWindow(List<string> programs, Rectangle area)
        {
            if (programs.Count == 0) return null;
            Dictionary<uint, string> known = new Dictionary<uint, string>();
            Dictionary<string, int> points = new Dictionary<string, int>();
            for (int n = 0; n < Columns * Rows; n++)
            {
                Native.POINT p;
                p.X = area.Left + (2 * (n % Columns) + 1) * area.Width / (2 * Columns);
                p.Y = area.Top + (2 * (n / Columns) + 1) * area.Height / (2 * Rows);
                IntPtr h = Native.WindowFromPoint(p), top = Native.GetAncestor(h, 2);
                if (h == IntPtr.Zero || Native.IsDesktop(top)) continue;
                // Store apps and programs with a browser inside: the part with the video belongs to another process than the frame.
                string program = OneOf(h, programs, known) ?? (top != h ? OneOf(top, programs, known) : null);
                if (program == null) continue;
                int count;
                points.TryGetValue(program, out count);
                if (count + 1 >= LargePoints) return program;
                points[program] = count + 1;
            }
            return null;
        }

        /// <summary>The program of the window if it is in the list, otherwise null.</summary>
        static string OneOf(IntPtr window, List<string> programs, Dictionary<uint, string> known)
        {
            uint process;
            string program;
            if (GetWindowThreadProcessId(window, out process) == 0) return null;
            if (!known.TryGetValue(process, out program))
            {
                program = ProgramOf(process);
                if (program != null && !programs.Contains(program)) program = null;
                known[process] = program;
            }
            return program;
        }

        /// <summary>Windows keeps a list of the games it recognised, for its Game Bar.</summary>
        static bool IsGame(string program)
        {
            using (RegistryKey games = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children"))
            {
                if (games == null) return false;
                foreach (string name in games.GetSubKeyNames())
                    using (RegistryKey game = games.OpenSubKey(name))
                    {
                        string path = game == null ? null : game.GetValue("MatchedExeFullPath") as string;
                        if (path != null && string.Equals(path, program, StringComparison.OrdinalIgnoreCase)) return true;
                    }
            }
            return false;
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
