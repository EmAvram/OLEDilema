using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>
    /// Dims each protected monitor you are not using while you work on another one: a gentle step before going black.
    /// Optionally also the other monitors, only for comfort, while a movie or a game fills a protected one.
    /// It is only a see-through dark window. The monitor's own brightness is never read or changed here, so there is nothing
    /// to restore and it cannot mix with the lower brightness on the lock screen (see MonitorControl).
    /// </summary>
    internal class UnusedDimmer
    {
        const int FadeMs = 1500;
        const int ReturnMs = 300;        // back to full light: gentle, but never in your way
        const int RestMs = 350;          // the mouse must stay this long: it often just crosses the middle monitor
        const double Shade = 0.33;       // lets through about 42% of the light, because brightness is not linear

        class Item
        {
            public Rectangle Bounds;
            public bool Other;           // not protected
            public uint LastUse, DimStart;
            public Overlay Cover;        // null = not dimmed
        }

        /// <summary>The dimming of a monitor that is in use again, for the moment until it is gone.</summary>
        class Leaving
        {
            public Overlay Cover;
            public double From;
            public uint Start;
        }

        readonly List<Item> items = new List<Item>();
        readonly List<Leaving> leaving = new List<Leaving>();
        readonly Timer fade = new Timer(), rest = new Timer();
        Item under;                      // the monitor where the mouse may be resting

        readonly VideoWatch video;

        public UnusedDimmer(VideoWatch videoWatch)
        {
            video = videoWatch;
            // Both timers run only for a moment, never while just watching
            fade.Tick += delegate { FadeStep(); };
            rest.Interval = RestMs;
            rest.Tick += delegate { MouseRested(); };
        }

        /// <summary>
        /// Is a protected monitor dimmed? The mouse is then read more often. For the others half a second is good enough,
        /// so that a game does not pay for it.
        /// </summary>
        public bool Active { get { return items.Exists(delegate(Item i) { return i.Cover != null && !i.Other; }); } }

        /// <summary>A movie or a game fills a protected monitor now, and the option for the others is on.</summary>
        public bool DimOthers;

        /// <summary>The protected monitors, again after every change.</summary>
        public void SetMonitors(List<Rectangle> monitors)
        {
            Clear();
            items.Clear();
            foreach (Rectangle b in monitors) Add(b, false);
        }

        /// <summary>The unprotected ones; called after SetMonitors, only if the option is on.</summary>
        public void AddOthers(IEnumerable<Rectangle> monitors)
        {
            foreach (Rectangle b in monitors) Add(b, true);
        }

        void Add(Rectangle bounds, bool other)
        {
            Item i = new Item();
            i.Bounds = bounds;
            i.Other = other;
            i.LastUse = Native.Now();
            items.Add(i);
        }

        /// <summary>Removes the dimming everywhere, at once, and starts counting again.</summary>
        public void Clear()
        {
            uint now = Native.Now();
            foreach (Item i in items) Use(i, now);
            DropLeaving();
            fade.Stop();
            under = null;
            rest.Stop();
        }

        /// <param name="minutes">0 = the protected ones are not dimmed.</param>
        /// <param name="videoMinutes">Instead of "minutes" while a video or a game plays on it in a window.</param>
        /// <param name="focus">
        /// The monitor of the active window: it counts as used even if you only read there. Empty if there is none, and then
        /// only clicks and clear mouse movement count; a mouse left still on a monitor does not keep it lit.
        /// </param>
        public void Tick(uint now, double minutes, double videoMinutes, Rectangle focus)
        {
            bool alone = Screen.AllScreens.Length < 2;
            foreach (Item i in items)
            {
                bool inUse = alone || i.Bounds.IntersectsWith(focus);
                if (i.Other) { TickOther(i, now, minutes > 0 ? minutes : 1, inUse); continue; }
                if (minutes <= 0) { Undim(i); continue; }
                if (!inUse && i.Cover == null && Native.Diff(now, i.LastUse) < minutes * 60000) continue;
                // A movie or a game on it is being watched, even if you work elsewhere meanwhile.
                if (inUse) Use(i, now);
                else if (Native.IsFullscreenOn(i.Bounds)) UseAtOnce(i, now);
                // In a window, the rest of the picture stands still, so it only dims later. The time already passed counts.
                else if (Native.Diff(now, i.LastUse) < videoMinutes * 60000 && video.PlayingOn(i.Bounds)) Undim(i);
                else if (i.Cover == null) Dim(i, now);
                else i.Cover.Place();
            }
        }

        void TickOther(Item i, uint now, double minutes, bool inUse)
        {
            if (!DimOthers || inUse) Use(i, now);
            else if (Native.IsFullscreenOn(i.Bounds)) UseAtOnce(i, now);
            else if (i.Cover != null) i.Cover.Place();
            // A video in a window there is being watched too. The sound may belong to the movie on the protected monitor, played
            // by the same browser, so the picture must also move. Asked early, because that takes a minute to find out.
            // Not asked again once dimmed: starting a video takes a click, and the dimming itself would look like movement.
            else if (!video.MovieOn(i.Bounds) && Native.Diff(now, i.LastUse) >= minutes * 60000) Dim(i, now);
        }

        /// <summary>A click, scroll or key belongs to this area.</summary>
        public void Used(Rectangle area)
        {
            uint now = Native.Now();
            foreach (Item i in items) if (i.Bounds.IntersectsWith(area)) Use(i, now);
        }

        /// <summary>The mouse moved clearly, not just a bump, and is here now.</summary>
        public void MouseAt(Point p)
        {
            Item at = items.Find(delegate(Item i) { return i.Bounds.Contains(p); });
            if (at == under) return;
            under = at;
            rest.Stop();
            if (at == null) return;
            // While it is lit and was just used there is nothing to do.
            if (at.Cover == null && Native.Diff(Native.Now(), at.LastUse) < 10000) under = null;
            else rest.Start();
        }

        void MouseRested()
        {
            rest.Stop();
            Native.POINT p;
            if (under != null && Native.GetCursorPos(out p) && under.Bounds.Contains(p.X, p.Y)) Use(under, Native.Now());
            under = null;
        }

        void Use(Item i, uint now)
        {
            i.LastUse = now;
            Undim(i);
        }

        /// <summary>For a full-screen window: nothing may stay above a game or a movie, not even for a moment.</summary>
        void UseAtOnce(Item i, uint now)
        {
            if (i.Cover == null) { i.LastUse = now; return; }
            Use(i, now);
            DropLeaving();
        }

        void DropLeaving()
        {
            foreach (Leaving l in leaving) l.Cover.Dispose();
            leaving.Clear();
        }

        void Undim(Item i)
        {
            if (i.Cover == null) return;
            Leaving l = new Leaving();
            l.Cover = i.Cover;
            l.Start = Native.Now();
            l.From = Level(i, l.Start);
            leaving.Add(l);
            i.Cover = null;
            fade.Interval = 15;
            fade.Start();
            Log.Write("Dimming removed");
        }

        void Dim(Item i, uint now)
        {
            i.Cover = new Overlay();
            i.Cover.ShowOn(i.Bounds);
            i.DimStart = now;
            fade.Interval = 40;
            fade.Start();
            Log.Write(i.Other ? "Another monitor dimmed, for the movie or game" : "Dimmed: not used");
        }

        /// <summary>How dark the dimming is now.</summary>
        static double Level(Item i, uint now)
        {
            return Shade * Math.Max(0, Math.Min(1, Native.Diff(now, i.DimStart) / (double)FadeMs));
        }

        void FadeStep()
        {
            uint now = Native.Now();
            bool done = true;
            foreach (Item i in items)
            {
                if (i.Cover == null) continue;
                i.Cover.SetAlpha(Level(i, now));
                if (Native.Diff(now, i.DimStart) < FadeMs) done = false;
            }
            for (int n = leaving.Count - 1; n >= 0; n--)
            {
                Leaving l = leaving[n];
                double left = 1 - Native.Diff(now, l.Start) / (double)ReturnMs;
                if (left > 0) { l.Cover.SetAlpha(l.From * left); done = false; continue; }
                leaving.RemoveAt(n);
                l.Cover.Dispose();
            }
            if (done) fade.Stop();
        }
    }
}
