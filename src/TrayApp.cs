using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OLEDilema
{
    /// <summary>The hidden window that receives raw input; it also holds the application logic.</summary>
    internal class TrayApp : Form
    {
        enum State { Watching, Fading, Black }

        public static readonly int MsgShowSettings = Native.RegisterWindowMessage("OLEDilema.ShowSettings");
        public static readonly int MsgBlack = Native.RegisterWindowMessage("OLEDilema.Black");
        public static readonly int MsgAllOff = Native.RegisterWindowMessage("OLEDilema.AllOff");
        public static readonly int MsgQuit = Native.RegisterWindowMessage("OLEDilema.Quit");

        public const string HostTitle = "OLEDilemaHost";
        // While watching, a few seconds more or less do not matter, so we check rarely.
        const int WatchTick = 2000, FadeTick = 40, BlackTick = 1000;
        const int ClickGraceMs = 400;  // clicks only reach us on the black screen, so a shorter wait is enough
        const int GraceMs = 1000;      // after "Black out now", ignore the click/key that gave the command
        const int MoveGraceMs = 3000;  // the hand still leaves the mouse after that click
        const int OffWaitMs = 10000;   // all monitors in standby, but a bump lit them: send them back after this long
        const int MissingMs = 60000;   // a monitor coming back from standby needs a few seconds
        const int MovieLeadMs = 75000; // two comparisons, half a minute apart, and a little more
        const int TrimMs = 30 * 60 * 1000;
        const int ClearMove = 150;     // mouse steps within a second, a few millimetres: more than a bump
        const int RestMs = 350;        // the mouse must stay this long to count as use: it often just crosses the middle monitor

        Settings cfg;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Timer timer = new Timer();
        readonly VideoWatch video = new VideoWatch();
        readonly UnusedDimmer dimmer;
        WearMap wear;             // null while the option is off
        DarkTitles darkTitles;    // null while off
        Icon iconOn, iconPaused;
        bool iconsLight;
        readonly List<Overlay> overlays = new List<Overlay>();
        readonly Dictionary<IntPtr, Point> movedToasts = new Dictionary<IntPtr, Point>();   // bottom right corner before the move
        readonly ToolStripMenuItem miStatus, miBlack, miPause, miResume, miWear, miLog, miOpenLog;

        State state = State.Watching;
        int forgottenPauseMs = 4 * 3600 * 1000;     // longer than almost any movie
        int pauseMs;              // 0 = not paused, -1 = until resumed by hand
        uint pauseStart;          // measured like everything else, so changing the clock does not make a pause longer
        uint lastActivity;        // last real activity: keys, mouse moved, controller buttons
        uint lastOledUse;         // last click, scroll, key or clear mouse movement on a protected monitor
        uint lastOledMouse;       // last mouse movement over a protected monitor
        uint lastOledClear;       // the same, but clear movement, not a bump
        bool wasFull;             // a movie or a game filled a protected monitor at the last look
        uint lastLook;            // when we last looked for one
        uint endCounted;          // lastOledUse as set by the end of one, to notice real use since then
        bool unusedMode;          // going black because the work is on another monitor: activity there does not cancel the warning
        List<MonitorInfo> targets;    // cached; null = recalculate
        List<Rectangle> oledBounds = new List<Rectangle>();
        uint stateStart;
        readonly InputReader input;
        uint lastSystemInput;     // last value seen in the Windows counter
        uint noiseStart;
        bool noiseOn, noisy;      // the Windows counter keeps growing for no reason
        uint moveStart;
        int moveSum;
        bool trimPending = true;  // after startup and after the settings window closes
        uint lastTrim;
        bool standbySent, locked;
        bool displayOn = true;
        uint lockTimer;           // the lock, or the last time the monitors lit up while locked
        int lockWait;             // wait before standby; grows if something wakes them right away
        int lockWaitMin = 75000;  // a little over the Windows minute, so Windows goes first
        uint lockStandbyAt;           // when we requested standby; 0 = not requested, or someone woke them
        bool dimRequested, quitting;
        bool coverAll;            // black on all monitors, not only the protected ones
        bool allProtected;        // when it went black, there was no unprotected monitor to work on
        bool allOff;              // the shortcut or the menu sent all monitors to standby: any key or click wakes them all
        bool offPending;          // waiting for the keys to be released, otherwise releasing them would wake the monitors
        uint offAt, litAt;        // when we sent them to standby, and when something lit them again
        int offWait;              // wait before sending them back; grows if something keeps lighting them
        uint offWokenAt;
        SettingsForm settingsForm;
        Notice notice, missingNotice;
        bool missing, missingDone;    // a protected monitor is not connected; already handled for the current monitors
        bool missingAll;              // the message says that none was found
        List<string> lost = new List<string>();      // their IDs
        uint missingSince;
        readonly List<string> missingTold = new List<string>();     // what we already told about since the start
        readonly uint[] padPacket = new uint[4];
        readonly bool[] padPresent = new bool[4];
        uint lastPadPoll, lastPadScan, lastKeepOn, lastTopmost;

        public TrayApp(bool showWelcome, bool startBlack)
        {
            // Never shown. ShowInTaskbar must stay on: otherwise it gets a hidden owner window, and a request to close that one
            // would destroy this window without us knowing.
            Text = HostTitle;
            dimmer = new UnusedDimmer(video);
            // Full screen has its own rule, because there a silent scene is not the end. See JustPaused.
            video.Stopped = delegate(Rectangle b, uint when) { if (OnOled(b) && !Native.IsFullscreenOn(b)) MovieOver(when); };
            dimmer.MouseStayed = delegate { lastOledUse = Native.Now(); };
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Touch();
            // Not 0: after 25 days without a restart the Windows counter passes the halfway point and 0 would look like the future.
            lastOledMouse = lastOledClear = moveStart = lastPadPoll = lastPadScan = lastKeepOn = lastTopmost = offWokenAt = litAt = lastLook = Native.Now() - 60000;

            cfg = Settings.Load();
            bool sure = true, saved = true;
            if (cfg == null || cfg.Monitors.Count == 0)      // missing or broken file: without monitors nothing would be protected
            {
                if (cfg == null) cfg = new Settings();
                sure = PickDefaultMonitors();
                saved = cfg.TrySave();
            }
            Log.Enabled = cfg.LogEnabled;

            ContextMenuStrip menu = new ContextMenuStrip();
            miStatus = new ToolStripMenuItem(""); miStatus.Enabled = false;
            miBlack = new ToolStripMenuItem("Black out monitor now", null, delegate { ToggleBlack(false); });
            ToolStripMenuItem all = new ToolStripMenuItem("All monitors");
            all.DropDownItems.Add("Black out", null, delegate { ToggleBlack(true); });
            all.DropDownItems.Add("Standby", null, delegate { AllOff(); });
            miPause = new ToolStripMenuItem("Pause");
            AddPause("30 minutes", 30);
            AddPause("1 hour", 60);
            AddPause("2 hours", 120);
            AddPause("3 hours", 180);
            miPause.DropDownItems.Add(new ToolStripSeparator());
            AddPause("Until I resume", 0);
            miResume = new ToolStripMenuItem("Resume protection", null, delegate { Resume(); });
            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miBlack);
            menu.Items.Add(all);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPause);
            menu.Items.Add(miResume);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Settings…", null, delegate { OpenSettings(); });
            miWear = new ToolStripMenuItem("Wear map");
            miWear.DropDownItems.Add("Show", null, delegate { ShowWearMap(); });
            miWear.DropDownItems.Add("Start over", null, delegate { ResetWearMap(); });
            menu.Items.Add(miWear);
            miLog = new ToolStripMenuItem("Log", null, delegate { ToggleLog(); });
            miOpenLog = new ToolStripMenuItem("Open log", null, delegate { OpenLog(); });
            menu.Items.Add(miLog);
            menu.Items.Add(miOpenLog);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit OLEDilema", null, delegate { Quit(); });
            StyleMenus(menu);
            menu.Opening += delegate { RefreshMenu(); };

            tray.ContextMenuStrip = menu;
            MakeIcons(Theme.TaskbarIsLight());
            tray.Text = "OLEDilema";
            tray.DoubleClick += delegate { ToggleBlack(false); };
            tray.Visible = true;

            CreateHandle();            // no Show(): the window stays hidden
            lastSystemInput = Native.LastInputTick();
            input = new InputReader(OnInputThread);
            Guid display = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");   // GUID_CONSOLE_DISPLAY_STATE
            Native.RegisterPowerSettingNotification(Handle, ref display, 0);
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.SessionSwitch += OnSession;
            SystemEvents.UserPreferenceChanged += OnPreference;
            SystemEvents.PowerModeChanged += OnPower;

            if (Native.SessionLocked()) StartLocked();
            MonitorControl.Init(cfg);
            SwitchWearMap();
            SwitchDarkTitles();
            SetShortcut();

            timer.Tick += delegate { Tick(); };
            timer.Interval = WatchTick;
            timer.Start();
            Log.Write("Started. Protected monitors: " + string.Join(",", cfg.Monitors.ToArray()));

            if (!saved)
                Tell("OLEDilema cannot save its settings",
                    "Exit it, move OLEDilema.exe to a folder of its own where you can save files, then start it again.", 0);
            else if (Recovery.Restarted)
                Tell("OLEDilema started again", "It stopped because of an error. The protection is on again.", 0);
            if (startBlack) ToggleBlack(false);
            else if (!sure) OpenSettings();
            else if (showWelcome && saved)
                Tell("OLEDilema is active",
                    "Double-click the icon to black out the monitor, click the black screen to wake it. Right-click for settings.", 20);
        }

        static void StyleMenus(ToolStripDropDownMenu menu)
        {
            Theme.StyleMenu(menu);
            menu.ShowImageMargin = false;
            menu.Padding = new Padding(2, 4, 2, 4);
            foreach (ToolStripItem i in menu.Items)
            {
                ToolStripMenuItem m = i as ToolStripMenuItem;
                if (m == null) continue;
                m.Padding = new Padding(4, 3, 4, 3);
                if (m.HasDropDownItems) StyleMenus((ToolStripDropDownMenu)m.DropDown);
            }
        }

        void AddPause(string text, int minutes)
        {
            miPause.DropDownItems.Add(text, null, delegate { Pause(minutes); });
        }

        bool PickDefaultMonitors()
        {
            List<MonitorInfo> all = MonitorInfo.All();
            foreach (MonitorInfo m in all) if (m.LooksOled) cfg.Monitors.Add(m.Id);
            if (cfg.Monitors.Count > 0) return true;
            // Unknown name: suggest the ultrawide, otherwise the primary monitor, and ask for confirmation.
            foreach (MonitorInfo m in all) if (m.Bounds.Width > 2 * m.Bounds.Height) cfg.Monitors.Add(m.Id);
            if (cfg.Monitors.Count > 0) return false;
            foreach (MonitorInfo m in all) if (m.Primary) cfg.Monitors.Add(m.Id);
            return false;
        }

        List<MonitorInfo> Targets()
        {
            if (targets == null)
            {
                targets = FindTargets();
                lost = cfg.Monitors.FindAll(delegate(string id) { return !targets.Exists(delegate(MonitorInfo m) { return m.Id == id; }); });
                oledBounds = targets.ConvertAll(delegate(MonitorInfo m) { return m.Bounds; });
                dimmer.SetMonitors(oledBounds, lastOledUse);
                if (cfg.DimOthers && targets.Count > 0)
                    foreach (Screen s in Screen.AllScreens) if (!oledBounds.Contains(s.Bounds)) dimmer.AddOthers(new[] { s.Bounds });
                if (wear != null) wear.SetMonitors(targets);
            }
            return targets;
        }

        List<MonitorInfo> FindTargets()
        {
            return MonitorInfo.All().FindAll(delegate(MonitorInfo m) { return cfg.Monitors.Contains(m.Id); });
        }

        // ---------------------------------------------------------------- states

        bool Paused { get { return pauseMs != 0; } }

        bool FullscreenOnOled()
        {
            return Targets().Exists(delegate(MonitorInfo m) { return Native.IsFullscreenOn(m.Bounds); });
        }

        /// <summary>Full screen or in a window, and not paused.</summary>
        bool VideoOnOled()
        {
            return Targets().Exists(delegate(MonitorInfo m)
            {
                return !video.Paused(m.Bounds) && (Native.IsFullscreenOn(m.Bounds) || video.PlayingOn(m.Bounds));
            });
        }

        /// <summary>A movie that really plays: full screen, with sound, moving, and not a game.</summary>
        bool MovieOnOled()
        {
            return cfg.MovieMinutes > cfg.FullscreenMinutes
                && Targets().Exists(delegate(MonitorInfo m)
                {
                    return !video.Paused(m.Bounds) && Native.IsFullscreenOn(m.Bounds) && video.MovieOn(m.Bounds);
                });
        }

        double LimitMinutes()
        {
            bool longer = Targets().Exists(delegate(MonitorInfo m)
            {
                return !video.Paused(m.Bounds) && (Native.IsFullscreenOn(m.Bounds) || video.PlayingNow(m.Bounds));
            });
            return MovieOnOled() ? cfg.MovieMinutes : longer ? cfg.FullscreenMinutes : cfg.IdleMinutes;
        }

        void Touch() { lastActivity = lastOledUse = Native.Now(); }

        /// <summary>
        /// The movie, video or game closed, ended or was paused: the normal times, counted from then, otherwise it would go
        /// black at once. Only once until you use the monitor, so it cannot go on forever.
        /// </summary>
        void MovieOver(uint when)
        {
            if (lastOledUse == endCounted) return;
            if (Native.Diff(when, lastOledUse) > 0) lastOledUse = when;
            if (Native.Diff(when, lastActivity) > 0) lastActivity = when;
            endCounted = lastOledUse;
            dimmer.CountFrom(lastOledUse);
            Log.Write("Movie or game over: counting again");
        }

        bool OnOled(Rectangle r)
        {
            return oledBounds.Exists(delegate(Rectangle b) { return b.IntersectsWith(r); });
        }

        bool CursorOnOled() { return OnOled(CursorArea()); }

        static Rectangle CursorArea()
        {
            Native.POINT p;
            return Native.GetCursorPos(out p) ? new Rectangle(p.X, p.Y, 1, 1) : Rectangle.Empty;
        }

        bool CursorOnBlack()
        {
            Native.POINT p;
            return Native.GetCursorPos(out p) && overlays.Exists(delegate(Overlay o) { return o.Bounds.Contains(p.X, p.Y); });
        }

        bool FocusOnOled() { return OnOled(FocusArea()); }

        /// <summary>The monitor of the active window. The desktop spans all monitors, so there the mouse decides.</summary>
        static Rectangle FocusArea()
        {
            Rectangle window = ActiveWindowArea();
            return window.IsEmpty ? CursorArea() : window;
        }

        /// <summary>Empty if only the desktop is active.</summary>
        static Rectangle ActiveWindowArea()
        {
            IntPtr h = Native.GetForegroundWindow();
            return h == IntPtr.Zero || Native.IsDesktop(h) ? Rectangle.Empty : Screen.FromHandle(h).Bounds;
        }

        /// <summary>
        /// A key wakes the screen you type on: a protected monitor stays black while you work on another, however it went black.
        /// If all are protected, any key wakes them, otherwise you would type without seeing anything. That is remembered from
        /// the moment it went black, because some monitors disappear from Windows while in standby.
        /// </summary>
        bool KeyIsForOled() { return FocusOnOled() || allProtected || Targets().Count >= Screen.AllScreens.Length; }

        bool MouseJustOnOled() { return Native.Diff(Native.Now(), lastOledMouse) < 5000 && CursorOnOled(); }

        int IdleMs() { return Math.Max(0, Native.Diff(Native.Now(), lastActivity)); }

        /// <summary>
        /// Windows recorded input that we did not receive directly (e.g. typing in a window started as administrator).
        /// The counter alone cannot be trusted: a noisy device can increase it forever,
        /// in which case we ignore it until it calms down.
        /// </summary>
        bool UnexplainedInput(uint now)
        {
            uint last = Native.LastInputTick();
            bool changed = last != lastSystemInput;
            lastSystemInput = last;
            bool wasNoisy = noisy;
            bool quiet = Native.Diff(now, last) >= 500;
            if (quiet) noisy = noiseOn = false;
            if (!changed || Math.Abs(Native.Diff(input.LastRaw, last)) <= input.Period + 400) return false;
            if (!quiet)
            {
                if (!noiseOn) { noiseOn = true; noiseStart = now; }
                else if (Native.Diff(now, noiseStart) > 3000) noisy = true;
            }
            return !wasNoisy && !noisy;
        }

        /// <summary>
        /// If another program listens to the controller, Windows keeps counting its reports. In standby they are noise from the
        /// start, not an unknown key that would wake the screens.
        /// </summary>
        void SetPadMode()
        {
            bool ask = !locked && (cfg.GamepadIsActivity || !allOff);
            if ((allOff && !input.NewPresses) || (!ask && input.AskPads)) noisy = true;
            input.NewPresses = allOff;
            input.AskPads = ask;
        }

        void Tick()
        {
            uint now = Native.Now();
            if (pauseMs > 0 && now - pauseStart >= pauseMs) Resume("the time is up");
            SetPadMode();
            PollGamepads(now);
            bool unexplained = UnexplainedInput(now);
            if (locked) TickLocked(now);
            if (unexplained && state != State.Black)
            {
                lastActivity = now;
                if (FocusOnOled()) lastOledUse = now;
            }

            if (state == State.Watching)
            {
                // A forgotten "Until I resume" pause: after this many hours without activity nobody is at the PC.
                if (pauseMs < 0 && IdleMs() >= forgottenPauseMs) Resume("forgotten pause");
                bool paused = Paused;
                UpdateIcon();
                string tip = "OLEDilema - " + (paused ? PauseText() : Targets().Count == 0 ? "no protected monitor" : "active");
                if (tray.Text != tip) tray.Text = tip;
                if (trimPending || video.JustLoaded || now - lastTrim > TrimMs)
                {
                    trimPending = false;
                    lastTrim = now;
                    Native.TrimMemory();
                }
                // Also while paused: the monitor is lit, so it ages.
                if (wear != null && !locked && displayOn) { Targets(); wear.Tick(now); }
                if (paused || locked) { dimmer.Clear(); return; }
                CheckMissing(now);
                int still = Native.Diff(now, lastOledClear);
                bool mouseOn = still >= 0 && still < 2 * WatchTick && CursorOnOled();
                if (mouseOn && still >= RestMs) lastOledUse = lastOledClear;
                // Just used: the countdowns are fresh, so there is nothing to look for.
                bool away = Math.Max(IdleMs(), Native.Diff(now, lastOledUse)) >= 10000;
                // Its end must be noticed at once, its start not.
                bool look = cfg.DimOthers || (away && (wasFull || Native.Diff(now, lastLook) >= 10000));
                if (look) lastLook = now;
                bool fills = look && FullscreenOnOled();
                if (away && wasFull && !fills) MovieOver(now);
                wasFull = fills;
                if (look || !away) foreach (Rectangle b in oledBounds)
                {
                    uint since;
                    if (!away) video.Again(b, false);
                    else if (!fills || !Native.IsFullscreenOn(b)) video.Again(b, true);
                    else if (video.JustPaused(b, out since)) MovieOver(since);
                }
                dimmer.DimOthers = cfg.DimOthers && fills;
                if (cfg.DimMinutes > 0 || cfg.DimOthers) dimmer.Tick(now, cfg.DimMinutes, cfg.FullscreenMinutes / 2, ActiveWindowArea());
                input.Period = dimmer.Active ? InputReader.Medium : InputReader.Slow;     // a click must light it at once
                // "Is a movie or a game on it?" is only checked once the shortest interval has already passed.
                bool idleDue = IdleMs() >= FadeStart(Math.Min(cfg.IdleMinutes, cfg.FullscreenMinutes));
                bool unusedDue = cfg.UnusedMinutes > 0 && Native.Diff(now, lastOledUse) >= FadeStart(cfg.UnusedMinutes);
                if (!idleDue && !unusedDue) return;
                if (mouseOn && still < RestMs) return;       // it just arrived: the next tick knows if it stays
                bool full = VideoOnOled();
                // Starts looking for movement early, so the answer is ready in time.
                int longest = Math.Max(IdleMs(), Native.Diff(now, lastOledUse));
                if (full && longest >= FadeStart(cfg.FullscreenMinutes) - MovieLeadMs) MovieOnOled();
                idleDue = IdleMs() >= FadeStart(full ? cfg.FullscreenMinutes : cfg.IdleMinutes);
                // A movie on the OLED while you work elsewhere gets at least the movie time.
                unusedDue = unusedDue && Native.Diff(now, lastOledUse) >= FadeStart(full ? cfg.FullscreenMinutes : cfg.UnusedMinutes);
                if ((idleDue || unusedDue) && MovieOnOled())
                {
                    idleDue = IdleMs() >= FadeStart(cfg.MovieMinutes);
                    unusedDue = unusedDue && Native.Diff(now, lastOledUse) >= FadeStart(cfg.MovieMinutes);
                }
                if (idleDue) StartFade(false);
                else if (unusedDue) StartFade(true);
            }
            else if (state == State.Fading)
            {
                if (Native.Diff(unusedMode ? lastOledUse : lastActivity, stateStart) > 0)
                {
                    Wake("activity during the warning");
                    return;
                }
                double t = Native.Diff(now, stateStart) / (cfg.FadeSeconds * 1000.0);
                if (t >= 1) GoBlack(unusedMode ? "working on another monitor" : "idle");
                else foreach (Overlay o in overlays) o.SetAlpha(t);
            }
            else TickBlack(now, unexplained);
        }

        /// <summary>
        /// We cannot draw black over the lock screen and do not receive its keys, so we request standby for all monitors.
        /// Windows wakes them on any key by itself. It usually turns them off by itself too, but a connected
        /// controller can prevent that.
        /// </summary>
        void TickLocked(uint now)
        {
            if (!displayOn) return;
            // The standby we requested did not hold (usually because of a controller), so only brightness is left.
            bool dimDue = cfg.DimWhenLocked && !dimRequested && lockStandbyAt != 0 && Native.Diff(now, lockStandbyAt) >= 4000;
            bool offDue = Native.Diff(now, lockTimer) >= lockWait;
            if (!dimDue && !offDue) return;
            if (!Native.SessionLocked()) { EndLocked(); return; }      // the unlock event was missed
            if (dimDue)
            {
                dimRequested = true;
                MonitorControl.Dim(Targets().ConvertAll(delegate(MonitorInfo m) { return m.Id; }));
            }
            if (!offDue) return;
            lockTimer = lockStandbyAt = now;
            Log.Write("PC locked: standby for all monitors");
            MonitorsOff();
        }

        void StartLocked()
        {
            locked = true;
            dimRequested = false;
            lockTimer = Native.Now();
            lockWait = lockWaitMin;
            lockStandbyAt = 0;
        }

        void EndLocked()
        {
            locked = false;
            MonitorControl.Restore();
            Touch();
        }

        void OnDisplayPower(int d)
        {
            Log.Write("Windows: monitors " + (d == 0 ? "off" : d == 1 ? "on" : "dimmed"));
            bool on = d != 0;
            if (on == displayOn) return;
            displayOn = on;
            if (on) standbySent = false;      // while Windows had them off, the command may not have reached the monitor
            if (on) litAt = Native.Now();
            if (!on || !locked) return;
            uint now = Native.Now();
            // They lit up right after we turned them off: not a person. Try less often, so the monitors do not flicker.
            if (lockStandbyAt != 0 && Native.Diff(now, lockStandbyAt) < 10000) lockWait = Math.Min(lockWait * 2, lockWaitMin * 8);
            else { lockWait = lockWaitMin; lockStandbyAt = 0; }
            lockTimer = now;
        }

        void TickBlack(uint now, bool unexplained)
        {
            if (offPending) { TickOffPending(now); return; }
            if (Native.Diff(now, stateStart) < GraceMs)
            {
                // Only in the first part of the grace period, so the Esc we send does not wake the screen.
                if (!allOff && Native.Diff(now, stateStart) < GraceMs - 400
                    && (!unusedMode || FocusOnOled()) && Native.DismissShellPanel())
                    Log.Write("Windows panel closed (Start/Search)");
                return;
            }
            if (timer.Interval != BlackTick) timer.Interval = BlackTick;
            // The Windows counter wraps: after 25 days in black this moment would look like the future and no key would wake it.
            if (Native.Diff(now, stateStart) > 1 << 30) stateStart = now - (1 << 29);
            // We do not know what it was, so better to wake than to leave you with a black screen.
            if (unexplained)
            {
                if (KeyIsForOled()) { Wake("unknown input"); return; }
                UncoverOthers("unknown input", GraceMs);
                if (state != State.Black) return;
            }
            if (allOff) TickAllOff(now);

            if (Native.Diff(now, lastTopmost) >= 1000)
            {
                lastTopmost = now;
                foreach (Overlay o in overlays) o.Place();
                MoveToasts();
            }

            int black = Native.Diff(now, stateStart);
            if (cfg.Standby && !standbySent && (black >= cfg.StandbyMinutes * 60000 || (black >= 10000 && SomethingAbove())))
            {
                standbySent = true;
                MonitorControl.Standby(Targets().ConvertAll(delegate(MonitorInfo m) { return m.Id; }));
            }
        }

        void TickOffPending(uint now)
        {
            int waited = Native.Diff(now, stateStart);
            if (Native.AnyKeyDown() && waited < 10000) return;       // not forever, in case Windows believes a key is stuck
            if (waited < 10000 && Native.DismissShellPanel()) return;    // only without held keys: Ctrl+Shift+Esc opens Task Manager
            if (waited < 1000) return;
            offPending = false;
            stateStart = offAt = now;
            offWait = OffWaitMs;
            Log.Write("All monitors to standby");
            MonitorsOff();
        }

        /// <summary>A bump of the mouse makes Windows light the monitors, still black: send them back.</summary>
        void TickAllOff(uint now)
        {
            if (!displayOn || Native.Diff(now, litAt) < offWait || IdleMs() < 5000 || Native.Diff(now, offAt) < offWait) return;
            // Something other than a person keeps lighting them: try less often, so they do not flicker.
            offWait = Native.Diff(litAt, offAt) < 10000 ? Math.Min(offWait * 2, OffWaitMs * 32) : OffWaitMs;
            offAt = now;
            Log.Write("All monitors back to standby");
            MonitorsOff();
        }

        /// <summary>The black does not cover such a window, but standby does, so we stop waiting.</summary>
        bool SomethingAbove()
        {
            return Targets().Exists(delegate(MonitorInfo m) { return Native.AnyAboveBlack(m.Bounds); });
        }

        /// <summary>Milliseconds until dimming starts, so that full black comes exactly on time.</summary>
        double FadeStart(double minutes)
        {
            double limit = minutes * 60000;
            return limit - Math.Min(cfg.FadeSeconds * 1000, limit / 2);
        }

        void StartFade(bool unused)
        {
            if (!ShowOverlays()) return;
            unusedMode = unused;
            stateStart = Native.Now();
            state = State.Fading;
            SetPace(FadeTick, InputReader.Fast);
        }

        /// <summary>
        /// Covers the monitors, as they are now. If they are black already, a monitor that is still in the same place keeps
        /// its window, so what is below does not show for a moment when the monitors come back from standby.
        /// </summary>
        bool ShowOverlays()
        {
            List<Overlay> old = new List<Overlay>(overlays);
            overlays.Clear();
            foreach (MonitorInfo m in coverAll ? MonitorInfo.All() : Targets())
            {
                Rectangle where = m.Bounds;
                Overlay o = old.Find(delegate(Overlay x) { return x.Area == where && !x.IsDisposed; });
                if (o != null)
                {
                    old.Remove(o);
                    o.Place();
                    overlays.Add(o);
                    continue;
                }
                o = new Overlay();
                o.Clicked += delegate
                {
                    if (OnOled(where)) WakeByUser("click", ClickGraceMs);
                    else UncoverOthers("click", ClickGraceMs);
                };
                o.ShowOn(m.Bounds, state == State.Black);
                overlays.Add(o);
            }
            foreach (Overlay o in old) o.Dispose();      // only after the new ones are in place
            if (overlays.Count == 0) RestoreToasts();
            return overlays.Count > 0;
        }

        void GoBlack(string reason)
        {
            if (state == State.Watching && !ShowOverlays()) return;
            foreach (Overlay o in overlays) o.MakeSolid();
            dimmer.Clear();
            state = State.Black;
            stateStart = lastTopmost = Native.Now();
            standbySent = false;
            allProtected = Targets().Count >= Screen.AllScreens.Length;
            SetPace(200, InputReader.Fast);      // more often in the first second, for open Windows panels
            tray.Text = "OLEDilema - " + BlackText();
            Log.Write("Black (" + reason + ")");
        }

        void Wake(string reason)
        {
            if (state == State.Watching) return;
            Log.Write((state == State.Black ? "Woken (" : "Cancelled (") + reason + ")");
            CloseOverlays();
            if (state == State.Black) dimmer.Clear();
            if (allOff) offWokenAt = Native.Now();
            coverAll = allOff = offPending = false;
            SetPadMode();
            unusedMode = false;
            state = State.Watching;
            MonitorControl.WakeUp();
            Touch();
            SetPace(WatchTick, InputReader.Slow);
        }

        void SetPace(int tick, int read)
        {
            timer.Interval = tick;
            input.Period = read;
        }

        /// <summary>
        /// An alarm, a call or a notification waiting for an answer would stay lit above the black. Move it to a lit monitor,
        /// where it can be seen and closed; if all are black, off-screen until one wakes up.
        /// </summary>
        void MoveToasts()
        {
            foreach (IntPtr h in Native.Toasts())
            {
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) continue;
                Rectangle where = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if (!overlays.Exists(delegate(Overlay o) { return o.Bounds.IntersectsWith(where); })) continue;
                if (!movedToasts.ContainsKey(h)) movedToasts[h] = new Point(r.Right, r.Bottom);
                Screen lit = LitScreen();
                if (lit != null) Native.MoveCorner(h, lit.WorkingArea.Right, lit.WorkingArea.Bottom);
                else Native.MoveCorner(h, SystemInformation.VirtualScreen.Right + where.Width + 50, r.Bottom);
                Log.Write("Notification moved " + (lit != null ? "to a lit monitor" : "off-screen"));
            }
        }

        /// <summary>The lit monitor you work on or, if unknown, the first lit one.</summary>
        Screen LitScreen()
        {
            Predicate<Screen> isLit = delegate(Screen s)
            {
                return !overlays.Exists(delegate(Overlay o) { return o.Bounds.IntersectsWith(s.Bounds); });
            };
            Screen active = Screen.FromHandle(Native.GetForegroundWindow());
            return isLit(active) ? active : Array.Find(Screen.AllScreens, isLit);
        }

        void RestoreToasts()
        {
            foreach (KeyValuePair<IntPtr, Point> t in movedToasts) Native.MoveCorner(t.Key, t.Value.X, t.Value.Y);
            movedToasts.Clear();
        }

        void CloseOverlays()
        {
            RestoreToasts();
            foreach (Overlay o in overlays) o.Dispose();
            overlays.Clear();
        }

        // ---------------------------------------------------------------- input

        void OnInputThread(InputBatch b)
        {
            try { BeginInvoke(new Action<InputBatch>(OnInput), b); }
            catch (InvalidOperationException) { }      // the window is just closing
        }

        void OnInput(InputBatch b)
        {
            uint now = Native.Now();
            if (b.MouseButton || b.MouseMove > 0) OnMouse(now, b.MouseButton, b.Click, b.MouseMove);
            if (b.PadButton && cfg.GamepadIsActivity) OnPad(now, true);
            if (b.Key)
            {
                dimmer.Used(FocusArea());
                if (KeyIsForOled()) WakeByUser("keyboard");
                else UncoverOthers("keyboard", GraceMs);
                lastActivity = now;
                // During the warning any key counts while the mouse is on it: one extra cancel does no harm.
                if (FocusOnOled() || (state == State.Fading && MouseJustOnOled())) lastOledUse = now;
            }
            // The mouse can land on the OLED while you type on another monitor, so letters are not enough to wake it.
            if (b.Tap && MouseJustOnOled())
            {
                dimmer.Used(CursorArea());
                WakeByUser("Shift, Ctrl or Alt with the mouse on it");
            }
        }

        void OnMouse(uint now, bool button, bool click, int move)
        {
            // A few pixels per second = a jittery sensor or a bumped desk, not activity.
            if (Native.Diff(now, moveStart) > 1000) { moveStart = now; moveSum = 0; }
            moveSum += move;
            if (!button && moveSum < 8) return;
            lastActivity = now;
            if (button) dimmer.Used(CursorArea());
            else if (moveSum >= ClearMove) dimmer.MouseAt(CursorArea().Location, Native.Diff(now, lastOledUse) < 10000);
            if (CursorOnOled())
            {
                lastOledMouse = now;
                if (moveSum >= ClearMove) lastOledClear = now;      // counts as use if it stays there, see Tick
                // During the warning there is no time to wait.
                if (button || (state == State.Fading && moveSum >= ClearMove)) lastOledUse = now;
            }
            // We read the mouse twice a second, so it may have left right after the click. The clicked window is still active.
            else if (click && FocusOnOled()) lastOledUse = now;
            if (cfg.MouseMoveWakes && moveSum >= ClearMove) OnClearMove(now);
        }

        /// <summary>Optional: movement over a black screen wakes it, like a click.</summary>
        void OnClearMove(uint now)
        {
            // If the only monitor disappeared from Windows while in standby, there is no "over it" to check.
            bool onIt = CursorOnOled() || (allProtected && Targets().Count == 0);
            if (onIt) WakeByUser("mouse movement", MoveGraceMs);
            else if (CursorOnBlack()) UncoverOthers("mouse movement", MoveGraceMs);
        }

        void WakeByUser(string reason, int grace = GraceMs)
        {
            if (state == State.Black && !offPending && Native.Diff(Native.Now(), stateStart) >= grace) Wake(reason);
        }

        /// <summary>After "All monitors": wakes only the unprotected monitors; the protected ones wait until they are used.</summary>
        void UncoverOthers(string reason, int grace)
        {
            if (allOff) { WakeByUser(reason, grace); return; }
            if (!coverAll || state != State.Black || Native.Diff(Native.Now(), stateStart) < grace) return;
            Targets();
            List<Overlay> others = overlays.FindAll(delegate(Overlay o) { return !OnOled(o.Bounds); });
            if (others.Count == overlays.Count) { Wake(reason); return; }
            coverAll = false;
            RestoreToasts();           // the ones moved off-screen come back and land on a lit monitor
            lastTopmost = Native.Now() - 1000;
            foreach (Overlay o in others) { overlays.Remove(o); o.Dispose(); }
            tray.Text = "OLEDilema - " + BlackText();
            Log.Write("Unprotected monitors woken (" + reason + ")");
        }

        void PollGamepads(uint now)
        {
            if (!cfg.GamepadIsActivity || Native.Diff(now, lastPadPoll) < 200) return;
            lastPadPoll = now;
            bool scan = Native.Diff(now, lastPadScan) > 5000;   // empty slots are slow, so check them rarely
            if (scan) lastPadScan = now;
            for (int i = 0; i < 4; i++)
            {
                if (!padPresent[i] && !scan) continue;
                Native.XINPUT_STATE s;
                padPresent[i] = Native.XInputGetState(i, out s) == 0;
                if (!padPresent[i] || s.Packet == padPacket[i]) continue;
                padPacket[i] = s.Packet;
                bool button = s.Buttons != 0 || s.LeftTrigger > 60 || s.RightTrigger > 60;
                bool stick = Big(s.LX) || Big(s.LY) || Big(s.RX) || Big(s.RY);
                if (!button && !stick) continue;
                OnPad(now, button);
            }
        }

        /// <summary>Same rule as for keys: it belongs to the monitor you play on. A stick alone wakes nothing, it may drift.</summary>
        void OnPad(uint now, bool button)
        {
            if (button)
            {
                if (KeyIsForOled()) WakeByUser("controller");
                else UncoverOthers("controller", GraceMs);
            }
            lastActivity = now;
            dimmer.Used(FocusArea());
            if (FocusOnOled()) lastOledUse = now;
            // A stick may drift, so alone it does not light monitors turned off by Windows. In standby, Wake comes first.
            if (locked || allOff || (!displayOn && !button)) return;
            if (displayOn && Native.Diff(now, lastKeepOn) < 10000) return;
            lastKeepOn = now;
            Native.KeepMonitorsOn(!displayOn);
        }

        static bool Big(short v) { return Math.Abs((int)v) > 12000; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == MsgShowSettings) { OpenSettings(); return; }
            else if (m.Msg == MsgBlack) { if (state != State.Black) ToggleBlack(false); return; }
            else if (m.Msg == MsgAllOff) { AllOff(); return; }
            else if (m.Msg == Shortcut.WM_HOTKEY) { OnShortcut(); return; }
            else if (m.Msg == 0x218 && m.WParam.ToInt64() == 0x8013)      // PBT_POWERSETTINGCHANGE
            {
                OnDisplayPower(Marshal.ReadInt32(m.LParam, 20));
            }
            // Asked to close by us or by another program, or the PC is shutting down (WM_ENDSESSION). Without this window
            // the program would keep running but receive no keys.
            else if (m.Msg == MsgQuit || m.Msg == Native.WM_CLOSE || (m.Msg == 0x16 && m.WParam != IntPtr.Zero)) { Quit(); return; }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------------------- Windows events

        /// <summary>Windows tells us when the theme changes, so there is no need to poll it.</summary>
        void OnPreference(object sender, UserPreferenceChangedEventArgs e)
        {
            bool light = Theme.TaskbarIsLight();
            if (light != iconsLight) MakeIcons(light);
            SwitchDarkTitles();
        }

        void MakeIcons(bool light)
        {
            Icon oldOn = iconOn, oldPaused = iconPaused;
            int size = SystemInformation.SmallIconSize.Width;
            iconOn = IconArt.Make(size, IconArt.Mode.Active, light);
            iconPaused = IconArt.Make(size, IconArt.Mode.Paused, light);
            iconsLight = light;
            UpdateIcon();
            if (oldOn != null) { oldOn.Dispose(); oldPaused.Dispose(); }
        }

        void UpdateIcon()
        {
            Icon want = Paused ? iconPaused : iconOn;
            if (tray.Icon != want) tray.Icon = want;
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            targets = null;
            missing = missingDone = false;
            dimmer.Hide();         // not use: otherwise it would stay lit now and then go black without dimming first
            if (!locked) MonitorControl.Restore();     // a monitor disconnected while dimmed may be back
            if (state != State.Black) MonitorControl.CheckAwake(cfg.Monitors);      // or while in standby
            if (state == State.Fading) Wake("monitor configuration changed");
            else if (state == State.Black)
            {
                // Monitors can come back in other positions after standby; put the black back in place.
                Log.Write("Monitors changed, black placed again");
                ShowOverlays();
            }
        }

        void OnSession(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                StartLocked();
                dimmer.Clear();
                Wake("PC locked");
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock) EndLocked();
            else if (e.Reason == SessionSwitchReason.ConsoleDisconnect) MonitorControl.Restore();   // another user on the same PC
        }

        void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            Wake("resume from sleep");
            if (!locked) MonitorControl.Restore();
            Touch();
            dimmer.Clear();
        }

        // ---------------------------------------------------------------- commands

        void ToggleBlack(bool all)
        {
            bool wasBlack = state == State.Black && (coverAll || !all);     // the menu says "Wake", so wake everything
            Wake("command");
            if (wasBlack) return;
            coverAll = all;
            GoBlack(all ? "command, all monitors" : "command");
        }

        void AllOff()
        {
            Wake("command");
            coverAll = true;
            GoBlack("all monitors to standby");
            allOff = offPending = state == State.Black;
            SetPadMode();
        }

        /// <summary>
        /// Pressed again, it wakes them all. Its first key has usually done that already, just before Windows told us about
        /// the combination, and then it must not send them back.
        /// </summary>
        void OnShortcut()
        {
            if (locked || offPending) return;
            if (allOff) Wake("shortcut");
            else if (Native.Now() - offWokenAt > 2000) AllOff();
        }

        void SetShortcut() { Shortcut.Set(Handle, cfg.ShortcutOn ? cfg.Shortcut : Keys.None); }

        void MonitorsOff()
        {
            Native.PostMessage(Handle, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_MONITORPOWER), new IntPtr(2));
        }

        void Pause(int minutes)
        {
            Wake("pause");
            dimmer.Clear();
            pauseMs = minutes == 0 ? -1 : minutes * 60000;
            pauseStart = Native.Now();
            Log.Write("Paused " + (minutes == 0 ? "until resumed" : minutes + " min"));
        }

        void Resume(string reason = null)
        {
            pauseMs = 0;
            Touch();
            Log.Write("Protection resumed" + (reason == null ? "" : " (" + reason + ")"));
        }

        string PauseText()
        {
            if (pauseMs < 0) return "paused until you resume";
            DateTime end = DateTime.Now.AddMilliseconds(pauseMs - Native.Diff(Native.Now(), pauseStart));
            return "paused until " + end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        // How many are black now, not how many are chosen: "All monitors" also blacks out the others.
        string BlackText() { return overlays.Count <= 1 ? "monitor black" : overlays.Count + " monitors black"; }

        string StatusText()
        {
            if (state == State.Black) return BlackText();
            if (Paused) return PauseText();
            if (Targets().Count == 0) return "no protected monitor";
            return "active, goes black after " + LimitMinutes().ToString("0.#") + " min";
        }

        void RefreshMenu()
        {
            Theme.LoadAccent();
            string s = StatusText();
            miStatus.Text = char.ToUpper(s[0]) + s.Substring(1);
            int n = Targets().Count;
            miBlack.Text = state == State.Black ? (overlays.Count <= 1 ? "Wake monitor" : "Wake monitors")
                : n > 1 ? "Black out " + n + " monitors now" : "Black out monitor now";
            miWear.Visible = wear != null;
            miLog.Checked = miOpenLog.Visible = cfg.LogEnabled;
            // The check mark column only takes up space when something is checked.
            ((ContextMenuStrip)miLog.Owner).ShowCheckMargin = cfg.LogEnabled;
            miPause.Visible = !Paused;
            miResume.Visible = Paused;
        }

        void OpenSettings()
        {
            Wake("settings");
            if (settingsForm == null)
            {
                settingsForm = new SettingsForm(cfg);
                settingsForm.FormClosed += delegate { Log.Write("Settings: " + cfg); settingsForm.Dispose(); settingsForm = null; trimPending = true; };
                settingsForm.Changed += delegate { targets = null; SwitchWearMap(); SwitchDarkTitles(); SetShortcut(); Touch(); };
                settingsForm.CapturingShortcut += delegate(bool on) { if (on) Shortcut.Set(Handle, Keys.None); else SetShortcut(); };
                settingsForm.ShowWearMap += ShowWearMap;
                settingsForm.Show();
            }
            settingsForm.Activate();
            Native.SetForegroundWindow(settingsForm.Handle);
        }

        /// <summary>Replaces the previous message, if it is still open.</summary>
        void Tell(string title, string text, int seconds, string action = null, Action onAction = null)
        {
            if (notice != null) notice.Close();
            Notice n = new Notice(title, text, seconds, action, onAction);
            n.FormClosed += delegate { if (notice == n) notice = null; if (missingNotice == n) missingNotice = null; n.Dispose(); trimPending = true; };
            n.IdleMs = IdleMs;
            notice = n;
            n.Show();
        }

        /// <summary>
        /// Without this, nobody would notice that the protection has stopped: with another cable the same monitor can have
        /// another ID, and if two monitors show the same picture Windows reports only one of them.
        /// </summary>
        void CheckMissing(uint now)
        {
            bool none = Targets().Count == 0;
            if (missingNotice != null && (lost.Count == 0 || (missingAll && !none))) missingNotice.Close();
            if (lost.Count == 0 || !displayOn) { missing = missingDone = false; return; }
            if (missingDone) return;
            if (!missing) { missing = true; missingSince = now; }
            if (Native.Diff(now, missingSince) < MissingMs || Native.IsFullscreenOn(Screen.PrimaryScreen.Bounds)) return;
            missingDone = true;

            List<string> connected = MonitorInfo.All().ConvertAll(delegate(MonitorInfo m) { return m.Id; });
            connected.Sort(StringComparer.Ordinal);
            string which = string.Join(",", lost.ToArray()) + ">" + string.Join(",", connected.ToArray());
            // Once for the same monitors: whoever often turns one off already knows. If others are still protected, the missing
            // one may be an old monitor, so that is not repeated after a restart either.
            if (missingTold.Contains(which) || (!none && cfg.ToldMissing.Contains(which))) return;
            missingTold.Add(which);
            if (!cfg.ToldMissing.Contains(which))
            {
                cfg.ToldMissing.Add(which);
                if (cfg.ToldMissing.Count > 20) cfg.ToldMissing.RemoveAt(0);
                cfg.TrySave();
            }
            Log.Write("Protected monitor not found: " + which);
            Tell(!none ? "A protected monitor was not found" : lost.Count > 1 ? "The protected monitors were not found" : "The protected monitor was not found",
                (none ? "" : "The rest are still protected. ")
                + "Click here to choose the monitor to protect. If it is only turned off, you can ignore this.",
                0, "Settings", OpenSettings);
            missingNotice = notice;
            missingAll = none;
        }

        void SwitchWearMap()
        {
            if (cfg.WearMap == (wear != null)) return;
            if (wear == null) wear = new WearMap();
            else { wear.Save(); wear = null; }
            targets = null;
            Log.Write("Wear map " + (cfg.WearMap ? "on" : "off"));
        }

        void SwitchDarkTitles()
        {
            bool on = DarkTitles.Wanted(cfg.DarkTitles);
            if (on == (darkTitles != null)) return;
            if (on) darkTitles = new DarkTitles();
            else { darkTitles.Dispose(); darkTitles = null; DarkTitles.Restore(); }
            Log.Write("Dark title bars " + (on ? "on" : "off"));
        }

        /// <summary>Also works with the option off, for what was collected before.</summary>
        void ShowWearMap()
        {
            WearMap map = wear;
            if (map == null) (map = new WearMap()).SetMonitors(Targets());
            else Targets();
            try { System.Diagnostics.Process.Start(map.WritePage()); }
            catch (Exception e)       // no browser, full disk…
            {
                Log.Write("Wear map: " + e.Message);
                Tell("Could not show the wear map", e.Message, 0);
            }
            trimPending = true;
        }

        void ResetWearMap()
        {
            if (wear == null) return;
            Targets();
            bool ok = wear.StartOver();
            Tell(ok ? "The wear map starts over" : "The wear map was not cleared",
                ok ? "The previous one was kept next to the program, as a file ending in .old.dat." : "Its file is in use or the folder is read-only.",
                ok ? 20 : 0);
        }

        void ToggleLog()
        {
            cfg.LogEnabled = !cfg.LogEnabled;
            cfg.TrySave();
            if (!cfg.LogEnabled) Log.Write("Log off");
            Log.Enabled = cfg.LogEnabled;
            Log.Write("Log on. Settings: " + cfg);
        }

        void OpenLog()
        {
            if (System.IO.File.Exists(Log.FilePath))
                System.Diagnostics.Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
        }

        void Quit()
        {
            if (quitting) return;      // --quit repeats the command while waiting
            quitting = true;
            Wake("exit");
            if (notice != null) notice.Close();
            dimmer.Clear();
            timer.Stop();
            MonitorControl.Restore();        // starts at once, in the background
            if (wear != null) wear.Save();
            MonitorControl.RestoreNow(4000);
            input.Stop();
            if (darkTitles != null) darkTitles.Dispose();
            Shortcut.Set(Handle, Keys.None);
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.SessionSwitch -= OnSession;
            SystemEvents.UserPreferenceChanged -= OnPreference;
            SystemEvents.PowerModeChanged -= OnPower;
            tray.Visible = false;
            tray.Dispose();
            Log.Write("Stopped");
            Application.ExitThread();
        }
    }
}
