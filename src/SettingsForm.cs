using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OLEDilema
{
    internal class SettingsForm : Form
    {
        const int Edge = 20, CardWidth = 540, RowHeight = 42;

        const string Hint = "Changes apply immediately", NotSaved = "Could not save in this folder",
            TakenText = "Another program uses this shortcut";

        public event Action Changed, ShowWearMap;
        public event Action<bool> CapturingShortcut;
        bool loading = true;         // while the fields are filled in by code, nothing is saved
        readonly Settings cfg;
        readonly List<MonitorInfo> found = MonitorInfo.All();
        readonly List<Toggle> monitorToggles = new List<Toggle>();
        const double MovieDefault = 60;
        readonly NumberBox idle, full, movie, half, unused, fade, standby;
        readonly ShortcutBox shortcut;
        readonly Button desktop;
        readonly Toggle movieOn, halfOn, others, unusedOn, standbyOn, pad, move, startup, shortcutOn, dim, wear, titles;
        readonly Font small = new Font("Segoe UI", 8.5f);
        readonly Font section = new Font("Segoe UI Semibold", 10f);
        readonly Label hint = MakeLabel(Hint, new Font("Segoe UI", 9f), Theme.Muted, 0, 0);
        // Two tabs, so the window fits a 1080p screen above the taskbar, even at 150%.
        readonly List<Tab> tabs = new List<Tab>();
        readonly List<Panel> pages = new List<Panel>();
        Panel page;
        int y;               // current position in the current page
        Panel card;
        int rowY;            // current position in the current card

        public SettingsForm(Settings s)
        {
            cfg = s;
            Theme.LoadAccent();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "OLEDilema - Settings";
            Font = new Font("Segoe UI", 9.75f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = IconArt.Make(32, IconArt.Mode.App, false);

            NewTab("General");
            Section("Protected monitors");
            // More than four go two on a row, so the window stays as tall with eight monitors as with one.
            int perRow = found.Count > 4 ? 2 : 1;
            for (int i = 0; i < found.Count; i++)
            {
                MonitorInfo m = found[i];
                Toggle t = new Toggle(m.Name, cfg.Monitors.Contains(m.Id));
                monitorToggles.Add(t);
                if (i % perRow == 0) NewRow();
                Cell(m.Name, m.Bounds.Width + " × " + m.Bounds.Height + (m.Primary ? ", primary monitor" : ""), t, null,
                    i % perRow * CardWidth / perRow, CardWidth / perRow);
            }

            Section("General");
            startup = new Toggle("Start with Windows", Startup.Enabled);
            Row("Start with Windows", "Stays near the clock, with no window", startup, null);
            desktop = MakeButton("", 0, 90, false);
            desktop.Height = 28;
            desktop.Click += delegate { CreateShortcut(); };
            Row("Desktop shortcut", "Double-click it to black out the protected monitors", null, desktop);
            shortcutOn = new Toggle("Shortcut: all monitors to standby", cfg.ShortcutOn);
            shortcut = new ShortcutBox("Shortcut for all monitors to standby", cfg.Shortcut);
            Row("Shortcut: all monitors to standby", "Any key or click wakes them all", shortcutOn, shortcut);
            dim = new Toggle("Lower brightness while the PC is locked", cfg.DimWhenLocked);
            Row("Lower brightness while the PC is locked", "Only if standby does not hold; restored on unlock", dim, null);
            titles = new Toggle("Dark title bars for old programs", cfg.DarkTitles);
            Row("Dark title bars for old programs", "Only the title bar, in Windows dark mode", titles, null);
            wear = new Toggle("Keep a wear map", cfg.WearMap);
            Button map = MakeButton("Show", 0, 90, false);
            map.Height = 28;
            map.Click += delegate { if (ShowWearMap != null) ShowWearMap(); };
            Row("Keep a wear map", "Which areas showed the most light; stays on this PC", wear, map);

            NewTab("Behavior");
            Section("When it dims and goes black");
            idle = new NumberBox("When the PC is idle", cfg.IdleMinutes, 0.5m, 240, "min");
            Row("When the PC is idle", "No keys, mouse or controller", null, idle);
            full = new NumberBox("During a movie or game", cfg.FullscreenMinutes, 0.5m, 240, "min");
            Row("During a movie or game", "Full screen, or in a large window with sound", null, full);
            movieOn = new Toggle("Full-screen movie with sound", cfg.MovieMinutes > 0);
            movie = new NumberBox("Minutes, full-screen movie", cfg.MovieMinutes > 0 ? cfg.MovieMinutes : MovieDefault, 0.5m, 240, "min");
            Row("Full-screen movie with sound", "Longer, while it plays; not for games", movieOn, movie);
            halfOn = new Toggle("Dim while you use another monitor", cfg.DimMinutes > 0);
            half = new NumberBox("Minutes before dimming", cfg.DimMinutes > 0 ? cfg.DimMinutes : new Settings().DimMinutes, 0.5m, 240, "min");
            Row("Dim while you use another monitor", "To about 40% of the light, until you use it or rest the mouse on it", halfOn, half);
            others = new Toggle("Dim the other monitors too", cfg.DimOthers);
            Row("Dim the other monitors too", "During a full-screen movie or game on a protected one", others, null);
            unusedOn = new Toggle("When you only use another monitor", cfg.UnusedMinutes > 0);
            unused = new NumberBox("Minutes, other monitor", cfg.UnusedMinutes > 0 ? cfg.UnusedMinutes : new Settings().UnusedMinutes, 0.5m, 240, "min");
            Row("When you only use another monitor", "No click, key or clear mouse movement on it", unusedOn, unused);
            fade = new NumberBox("Warning", cfg.FadeSeconds, 0, 60, "sec");
            Row("Warning before going black", "The screen dims gradually; the mouse or a key on it cancels", null, fade);
            standbyOn = new Toggle("Then enter standby", cfg.Standby);
            standby = new NumberBox("Minutes in black before standby", cfg.StandbyMinutes, 0, 600, "min");
            Row("Then enter standby", "After this long in black; 0 = immediately", standbyOn, standby);

            Section("When it wakes", "Always on a click on it, or a key when you work on it");
            move = new Toggle("On mouse movement over the black screen", cfg.MouseMoveWakes);
            Row("On mouse movement over the black screen", "Not on a small bump, nor on another monitor", move, null);
            pad = new Toggle("On controller buttons", cfg.GamepadIsActivity);
            Row("On controller buttons", "When you play on it; also counts as activity", pad, null);

            movieOn.CheckedChanged += delegate { movie.Enabled = movieOn.Checked; };
            movie.Enabled = movieOn.Checked;
            halfOn.CheckedChanged += delegate { half.Enabled = halfOn.Checked; };
            half.Enabled = halfOn.Checked;
            unusedOn.CheckedChanged += delegate { unused.Enabled = unusedOn.Checked; };
            standbyOn.CheckedChanged += delegate { standby.Enabled = standbyOn.Checked; };
            shortcutOn.CheckedChanged += delegate { shortcut.Enabled = shortcutOn.Checked; };
            shortcut.Enabled = shortcutOn.Checked;
            shortcut.Capturing += delegate(bool on) { if (CapturingShortcut != null) CapturingShortcut(on); };
            shortcut.Refused += delegate(string problem) { Say(problem ?? Hint, problem != null); };
            unused.Enabled = unusedOn.Checked;
            standby.Enabled = standbyOn.Checked;

            int tallest = 0;
            foreach (Panel p in pages) tallest = Math.Max(tallest, p.Height);
            foreach (Panel p in pages) p.Height = tallest;
            tabs[0].Checked = true;
            y = page.Top + tallest + 18;
            Button defaults = MakeButton("Defaults", Edge, 130, false);
            Button close = MakeButton("Close", Edge + CardWidth - 100, 100, true);
            defaults.Click += delegate { Defaults(); };
            close.Click += delegate { Close(); };
            hint.Location = new Point(defaults.Right + 14, y + 8);
            Controls.Add(hint);
            CancelButton = close;        // Esc

            foreach (Toggle t in monitorToggles) t.CheckedChanged += OnMonitorToggled;
            foreach (Toggle t in new[] { movieOn, halfOn, others, unusedOn, standbyOn, move, pad, shortcutOn, dim, wear, titles }) t.CheckedChanged += delegate { Apply(); };
            foreach (NumberBox n in new[] { idle, full, movie, half, unused, fade, standby }) n.ValueChanged += Apply;
            shortcut.ValueChanged += Apply;
            startup.CheckedChanged += delegate { if (!loading) Startup.Enabled = startup.Checked; };
            RefreshSystem();
            if (Shortcut.Taken) Say(TakenText, true);
            loading = false;
            ClientSize = new Size(CardWidth + 2 * Edge, y + 32 + Edge);
            ActiveControl = close;
            ResumeLayout();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitle(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            FitTo(Screen.FromControl(this).WorkingArea);
        }

        void NewTab(string title)
        {
            Panel p = page = new Panel();
            Tab t = new Tab(title, section);
            t.Location = new Point(tabs.Count == 0 ? Edge : tabs[tabs.Count - 1].Right + 6, 8);
            t.CheckedChanged += delegate { p.Visible = t.Checked; };
            p.Visible = false;
            p.SetBounds(0, t.Bottom + 12, CardWidth + 2 * Edge, 0);
            tabs.Add(t);
            pages.Add(p);
            Controls.Add(t);
            Controls.Add(p);
            y = 0;
        }

        /// <summary>Ctrl+Tab changes the tab, like the arrow keys when a tab has the focus.</summary>
        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            if ((key & ~Keys.Shift) != (Keys.Control | Keys.Tab)) return base.ProcessCmdKey(ref m, key);
            Tab next = tabs[tabs[0].Checked ? 1 : 0];
            next.Checked = true;
            next.Focus();
            return true;
        }

        /// <summary>On a small or strongly scaled screen the window does not fit, so it scrolls.</summary>
        void FitTo(Rectangle area)
        {
            if (Height <= area.Height) return;
            AutoScroll = true;
            Theme.DarkScroll(Handle);
            SetBounds(Left, area.Top, Width + SystemInformation.VerticalScrollBarWidth, area.Height);
            if (monitorToggles.Count > 0) ActiveControl = monitorToggles[0];     // the focus on Close would scroll to the end
            AutoScrollPosition = Point.Empty;
        }

        /// <summary>A number typed but not confirmed yet is applied even if the window is closed right away.</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            Apply();
        }

        /// <summary>Startup and the shortcut can also change elsewhere (Task Manager, desktop): read again when the window is activated.</summary>
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            RefreshSystem();
        }

        void RefreshSystem()
        {
            bool before = loading;
            loading = true;
            startup.Checked = Startup.Enabled;
            desktop.Text = DesktopShortcut.Exists ? "Recreate" : "Create";
            loading = before;
        }

        void CreateShortcut()
        {
            bool ok = true;
            try { DesktopShortcut.Create(); }
            catch (Exception ex) { ok = false; Log.Write("Desktop shortcut: " + ex.Message); }
            Say(ok ? "Shortcut is on the desktop" : "Could not create the shortcut", !ok);
            RefreshSystem();
        }

        void OnMonitorToggled(object sender, EventArgs e)
        {
            if (loading) return;
            Toggle changed = (Toggle)sender;
            SetTwins(changed, changed.Checked);
            bool none = !monitorToggles.Exists(delegate(Toggle t) { return t.Checked; });
            if (none) SetTwins(changed, true);
            Say(none ? "Choose at least one monitor" : Hint, none);
            if (!none) Apply();
        }

        void Say(string text, bool error)
        {
            hint.Text = text;
            hint.ForeColor = error ? Theme.Error : Theme.Muted;
        }

        /// <summary>Two monitors of the same model have the same ID, so they are always protected together.</summary>
        void SetTwins(Toggle changed, bool on)
        {
            string id = found[monitorToggles.IndexOf(changed)].Id;
            loading = true;
            for (int i = 0; i < found.Count; i++)
                if (found[i].Id == id) monitorToggles[i].Checked = on;
            loading = false;
        }

        void Section(string title, string note = null)
        {
            Label l = MakeLabel(title, section, Theme.AccentText, Edge, y);
            page.Controls.Add(l);
            if (note != null) page.Controls.Add(MakeLabel(note, small, Theme.Muted, l.Right + 8, y + 2));
            y += 26;
            card = new Panel();
            card.BackColor = Theme.Card;
            card.SetBounds(Edge, y, CardWidth, 0);
            Panel c = card;
            c.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
            };
            page.Controls.Add(card);
            page.Height = y;
            y += 12;
        }

        void Row(string title, string detail, Toggle toggle, Control number)
        {
            NewRow();
            Cell(title, detail, toggle, number, 0, CardWidth);
        }

        void NewRow()
        {
            rowY = card.Height > 0 ? card.Height - 1 : 0;
            if (rowY > 0)
            {
                Panel line = new Panel();
                line.BackColor = Theme.Border;
                line.SetBounds(14, rowY, CardWidth - 28, 1);
                card.Controls.Add(line);
            }
            card.Height = rowY + RowHeight + 1;
            page.Height = card.Bottom;
            y += RowHeight;
        }

        void Cell(string title, string detail, Toggle toggle, Control number, int x, int width)
        {
            const int h = RowHeight;
            Label t = MakeLabel(title, Font, Theme.Text, x + 12, rowY + 2);
            card.Controls.Add(t);
            card.Controls.Add(MakeLabel(detail, small, Theme.Muted, x + 12, rowY + 22));
            int right = x + width - 14;
            if (toggle != null)
            {
                toggle.Location = new Point(right - toggle.Width, rowY + (h - toggle.Height) / 2 + 1);
                card.Controls.Add(toggle);
                t.Click += delegate { toggle.Checked = !toggle.Checked; };
                right -= toggle.Width + 12;
            }
            if (number != null)
            {
                number.Location = new Point(right - number.Width, rowY + (h - number.Height) / 2 + 1);
                card.Controls.Add(number);
            }
        }

        internal static Label MakeLabel(string text, Font font, Color color, int x, int top)
        {
            Label l = new Label();
            l.Text = text; l.Font = font; l.ForeColor = color; l.AutoSize = true; l.Location = new Point(x, top);
            return l;
        }

        Button MakeButton(string text, int x, int width, bool primary)
        {
            Button b = NewButton(text, x, y, width, primary);
            Controls.Add(b);
            return b;
        }

        internal static Button NewButton(string text, int x, int top, int width, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = primary ? Theme.Accent : Theme.Input;
            b.ForeColor = primary ? Theme.OnAccent : Theme.Text;
            b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
            b.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(Theme.Accent, 0.2f) : Theme.Hover;
            b.FlatAppearance.MouseDownBackColor = b.BackColor;
            b.SetBounds(x, top, width, 32);
            return b;
        }

        /// <summary>The chosen monitors and start with Windows stay unchanged.</summary>
        void Defaults()
        {
            loading = true;
            Settings d = new Settings();
            idle.Value = (decimal)d.IdleMinutes;
            full.Value = (decimal)d.FullscreenMinutes;
            movie.Value = (decimal)MovieDefault;
            movieOn.Checked = d.MovieMinutes > 0;
            half.Value = (decimal)d.DimMinutes;
            halfOn.Checked = d.DimMinutes > 0;
            unused.Value = (decimal)d.UnusedMinutes;
            unusedOn.Checked = d.UnusedMinutes > 0;
            fade.Value = d.FadeSeconds;
            standbyOn.Checked = d.Standby;
            standby.Value = (decimal)d.StandbyMinutes;
            move.Checked = d.MouseMoveWakes;
            pad.Checked = d.GamepadIsActivity;
            shortcutOn.Checked = d.ShortcutOn;
            shortcut.Value = d.Shortcut;
            others.Checked = d.DimOthers;
            dim.Checked = d.DimWhenLocked;
            wear.Checked = d.WearMap;
            titles.Checked = d.DarkTitles;
            loading = false;
            Apply();
        }

        void Apply()
        {
            if (loading) return;
            loading = true;              // reading a field can confirm it, which would call us again
            List<string> ids = new List<string>();
            for (int i = 0; i < found.Count; i++)
                if (monitorToggles[i].Checked && !ids.Contains(found[i].Id)) ids.Add(found[i].Id);
            // Keeps monitors chosen earlier that are disconnected now.
            foreach (string id in cfg.Monitors)
                if (!ids.Contains(id) && !found.Exists(delegate(MonitorInfo m) { return m.Id == id; })) ids.Add(id);
            cfg.Monitors = ids;
            cfg.IdleMinutes = (double)idle.Value;
            cfg.FullscreenMinutes = (double)full.Value;
            cfg.MovieMinutes = movieOn.Checked ? (double)movie.Value : 0;
            cfg.DimMinutes = halfOn.Checked ? (double)half.Value : 0;
            cfg.UnusedMinutes = unusedOn.Checked ? (double)unused.Value : 0;
            cfg.FadeSeconds = (int)fade.Value;
            cfg.Standby = standbyOn.Checked;
            cfg.StandbyMinutes = (double)standby.Value;
            cfg.GamepadIsActivity = pad.Checked;
            cfg.ShortcutOn = shortcutOn.Checked;
            cfg.Shortcut = shortcut.Value;
            cfg.MouseMoveWakes = move.Checked;
            cfg.DimOthers = others.Checked;
            cfg.DimWhenLocked = dim.Checked;
            cfg.WearMap = wear.Checked;
            cfg.DarkTitles = titles.Checked;
            bool saved = cfg.TrySave();
            loading = false;
            if (Changed != null) Changed();
            if (!saved) Say(NotSaved, true);
            else if (Shortcut.Taken) Say(TakenText, true);
            else if (hint.Text == NotSaved || hint.Text == TakenText) Say(Hint, false);
        }
    }
}
