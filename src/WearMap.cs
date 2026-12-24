using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OLEDilema
{
    /// <summary>
    /// Optional: adds up how much light each area of a protected monitor has shown, to see which ones are used most.
    /// While the option is off, no instance exists. Pictures are never kept, only the totals of a coarse grid.
    /// It is an extra, so its errors go to the log and never reach the protection.
    /// </summary>
    internal class WearMap
    {
        const int CellPixels = 20, StripRows = 18;
        const double SampleMinutes = 1, FullscreenMinutes = 5, SaveMinutes = 30;
        const int Magic = 0x3157474F;        // "OGW1"
        const int HeaderBytes = 20;

        class Grid
        {
            public string Key, Name;
            public Rectangle Area;
            public bool Present;
            // Time lit since the last sample, used only by the UI thread.
            public double Lit, Due = SampleMinutes;
            // Guarded by "gate". Null until the saved totals were read.
            public double[] Light;
            public int W, H;
            public double Minutes, Unsaved;

            public string FilePath { get { return Path.Combine(Settings.DataDir, "wear-" + Key + ".dat"); } }
        }

        class Job
        {
            public Grid Grid;
            public Rectangle Area;
            public double Minutes;
        }

        readonly object gate = new object();
        readonly List<Grid> grids = new List<Grid>();
        readonly float[] linear = new float[256];      // pixel value -> light
        volatile bool busy;
        int[] pixels = new int[0];       // reused by every sample, or .NET would keep piling up old ones; may be larger than needed
        uint lastTick = Native.Now();

        public WearMap()
        {
            for (int i = 0; i < 256; i++) linear[i] = (float)Math.Pow(i / 255.0, 2.2);
        }

        /// <summary>Only letters and digits. Not Regex: it would take more memory than the whole map.</summary>
        static string FileName(string id)
        {
            char[] c = id.ToCharArray();
            for (int i = 0; i < c.Length; i++)
                if (!((c[i] >= 'A' && c[i] <= 'Z') || (c[i] >= 'a' && c[i] <= 'z') || (c[i] >= '0' && c[i] <= '9'))) c[i] = '_';
            return new string(c);
        }

        /// <summary>Totals of a monitor that disappeared (standby, unplugged) are kept, it usually comes back.</summary>
        public void SetMonitors(List<MonitorInfo> monitors)
        {
            foreach (Grid g in grids) g.Present = false;
            foreach (MonitorInfo m in monitors)
            {
                string key = FileName(m.Id);
                if (m.Bounds.Height > m.Bounds.Width) key += "-portrait";
                // Monitors of the same model have the same ID.
                string unique = key;
                for (int n = 2; grids.Exists(delegate(Grid x) { return x.Present && x.Key == unique; }); n++) unique = key + "-" + n;
                Grid g = grids.Find(delegate(Grid x) { return x.Key == unique; });
                if (g == null) grids.Add(g = new Grid { Key = unique });
                g.Name = m.Name;
                g.Area = m.Bounds;
                g.Present = true;
            }
        }

        /// <summary>Called only while the protected monitors are lit, so a long gap was black, standby or sleep.</summary>
        public void Tick(uint now)
        {
            int ms = Native.Diff(now, lastTick);
            lastTick = now;
            if (ms <= 0 || ms > 10000) return;
            List<Job> jobs = null;
            foreach (Grid g in grids)
            {
                if (!g.Present) continue;
                g.Lit += ms / 60000.0;
                if (busy || g.Lit < g.Due) continue;
                // A game must not feel it. What stays still in a game (bars, maps) adds up the same with fewer samples.
                if (g.Lit < FullscreenMinutes && Native.IsFullscreenOn(g.Area)) { g.Due = g.Lit + SampleMinutes; continue; }
                if (jobs == null) jobs = new List<Job>();
                jobs.Add(new Job { Grid = g, Area = g.Area, Minutes = g.Lit });
                g.Lit = 0;
                g.Due = SampleMinutes;
            }
            if (jobs == null) return;
            busy = true;
            ThreadPool.QueueUserWorkItem(Work, jobs);
        }

        void Work(object jobs)
        {
            try { foreach (Job j in (List<Job>)jobs) Sample(j); }
            catch (Exception e) { Log.Write("Wear map: " + e.Message); }
            finally { busy = false; }
        }

        void Sample(Job j)
        {
            Grid g = j.Grid;
            int w, h;
            lock (gate)
            {
                if (!Load(g, j.Area)) return;
                w = g.W;
                h = g.H;
            }
            if (!Capture(j.Area, w, h)) return;
            int cells = w * h;
            lock (gate)
            {
                if (g.Light == null || g.Light.Length != cells) return;      // started over meanwhile
                for (int i = 0; i < cells; i++)
                {
                    int p = pixels[i];
                    // Blue counts a little more: blue pixels age fastest.
                    double light = 0.3 * linear[(p >> 16) & 255] + 0.3 * linear[(p >> 8) & 255] + 0.4 * linear[p & 255];
                    g.Light[i] += light * j.Minutes;
                }
                g.Minutes += j.Minutes;
                g.Unsaved += j.Minutes;
                if (g.Unsaved >= SaveMinutes) Save(g);
            }
        }

        // ---------------------------------------------------------------- screen

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(IntPtr dc, int[] info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")]
        static extern bool StretchBlt(IntPtr dc, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, uint op);

        /// <summary>The screen area averaged down to w x h pixels by Windows; false if it cannot be read now.</summary>
        bool Capture(Rectangle area, int w, int h)
        {
            IntPtr screen = IntPtr.Zero, memory = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero, bits;
            try
            {
                screen = GetDC(IntPtr.Zero);
                if (screen == IntPtr.Zero) return false;
                memory = CreateCompatibleDC(screen);
                if (memory == IntPtr.Zero) return false;
                int[] info = { 40, w, -h, (32 << 16) | 1, 0, 0, 0, 0, 0, 0, 0 };      // BITMAPINFOHEADER, top row first
                bitmap = CreateDIBSection(screen, info, 0, out bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero) return false;
                old = SelectObject(memory, bitmap);
                SetStretchBltMode(memory, 4);      // HALFTONE = average, not every 20th pixel
                // In strips, because Windows makes a temporary copy of the area at full size.
                for (int row = 0; row < h; row += StripRows)
                {
                    int rows = Math.Min(StripRows, h - row);
                    int top = area.Height * row / h, bottom = area.Height * (row + rows) / h;
                    if (!StretchBlt(memory, 0, row, w, rows, screen, area.X, area.Y + top, area.Width, bottom - top, 0xCC0020))
                        return false;
                }
                GdiFlush();
                if (pixels.Length < w * h) pixels = new int[w * h];
                Marshal.Copy(bits, pixels, 0, w * h);
                return true;
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memory, old);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memory != IntPtr.Zero) DeleteDC(memory);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ---------------------------------------------------------------- file

        /// <summary>False if the file exists but cannot be read now: starting from zero would overwrite it later.</summary>
        static bool Load(Grid g, Rectangle area)
        {
            if (g.Light != null) return true;
            string file = g.FilePath;
            try
            {
                if (File.Exists(file))
                {
                    if (Parse(g, File.ReadAllBytes(file))) return true;
                    Log.Write("Wear map: damaged file set aside: " + file);
                    SetAside(file, ".damaged");
                }
            }
            catch (IOException e) { Log.Write("Wear map: " + e.Message); return false; }
            catch (UnauthorizedAccessException e) { Log.Write("Wear map: " + e.Message); return false; }
            // The grid size stays the same even if the resolution changes later; the picture is fitted into it.
            int cell = Math.Max(CellPixels, Math.Max(area.Width, area.Height) / 256);
            g.W = Math.Max(1, area.Width / cell);
            g.H = Math.Max(1, area.Height / cell);
            g.Minutes = g.Unsaved = 0;
            g.Light = new double[g.W * g.H];
            return true;
        }

        static bool Parse(Grid g, byte[] b)
        {
            if (b.Length < HeaderBytes || BitConverter.ToInt32(b, 0) != Magic) return false;
            int w = BitConverter.ToInt32(b, 4), h = BitConverter.ToInt32(b, 8);
            double minutes = BitConverter.ToDouble(b, 12);
            if (w < 1 || h < 1 || w > 256 || h > 256 || b.Length != HeaderBytes + w * h * 8) return false;
            if (!(minutes >= 0 && minutes < 1e9)) return false;
            double[] light = new double[w * h];
            Buffer.BlockCopy(b, HeaderBytes, light, 0, w * h * 8);
            // No area can have shown more than full white all the time. NaN fails too.
            foreach (double v in light) if (!(v >= 0 && v <= minutes * 1.001)) return false;
            g.W = w;
            g.H = h;
            g.Minutes = minutes;
            g.Unsaved = 0;
            g.Light = light;
            return true;
        }

        static bool Save(Grid g)
        {
            if (g.Light == null || g.Unsaved == 0) return true;
            byte[] b = new byte[HeaderBytes + g.Light.Length * 8];
            BitConverter.GetBytes(Magic).CopyTo(b, 0);
            BitConverter.GetBytes(g.W).CopyTo(b, 4);
            BitConverter.GetBytes(g.H).CopyTo(b, 8);
            BitConverter.GetBytes(g.Minutes).CopyTo(b, 12);
            Buffer.BlockCopy(g.Light, 0, b, HeaderBytes, g.Light.Length * 8);
            try
            {
                Settings.WriteFile(g.FilePath, b);
                g.Unsaved = 0;
                return true;
            }
            catch (IOException e) { Log.Write("Wear map not saved: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Wear map not saved: " + e.Message); }
            return false;        // tried again at the next sample
        }

        static void SetAside(string file, string ending)
        {
            string to = Path.ChangeExtension(file, null) + ending + ".dat";
            if (File.Exists(to)) File.Delete(to);
            File.Move(file, to);
        }

        /// <summary>Gives up after two seconds, so a stuck disk cannot hold up the exit.</summary>
        public void Save()
        {
            if (!Monitor.TryEnter(gate, 2000)) return;
            try { foreach (Grid g in grids) Save(g); }
            finally { Monitor.Exit(gate); }
        }

        /// <summary>The previous map stays next to it, as wear-….old.dat. False if that was not possible; then nothing changes.</summary>
        public bool StartOver()
        {
            lock (gate)
            {
                bool ok = true;
                foreach (Grid g in grids)
                {
                    if (!g.Present) continue;
                    if (!Save(g)) { ok = false; continue; }
                    try
                    {
                        if (File.Exists(g.FilePath)) SetAside(g.FilePath, ".old");
                        g.Light = null;
                        g.Minutes = g.Unsaved = 0;
                    }
                    catch (IOException e) { ok = false; Log.Write("Wear map: " + e.Message); }
                    catch (UnauthorizedAccessException e) { ok = false; Log.Write("Wear map: " + e.Message); }
                }
                return ok;
            }
        }

        // ---------------------------------------------------------------- page

        /// <summary>Writes the maps as a web page in the temporary folder, so that the browser does the drawing.</summary>
        public string WritePage()
        {
            StringBuilder s = new StringBuilder(PageStart);
            int shown = 0;
            lock (gate)
                foreach (Grid g in grids)
                    if (g.Present) { AddMap(s, g); shown++; }
            if (shown == 0) s.Append("<p>No protected monitor is connected.</p>");
            s.Append(PageEnd);
            string file = Path.Combine(Path.GetTempPath(), "OLEDilema-wear-map.html");
            File.WriteAllText(file, s.ToString(), new UTF8Encoding(false));
            return file;
        }

        static void AddMap(StringBuilder s, Grid g)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            string name = WebUtility.HtmlEncode(g.Name);
            s.Append("<h2>").Append(name).Append("</h2>");
            if (!Load(g, g.Area))
            {
                s.Append("<p>The saved map is in use by another program. Try again in a moment.</p>");
                return;
            }
            double max = 0, sum = 0;
            foreach (double v in g.Light) { max = Math.Max(max, v); sum += v; }
            if (max <= 0) { s.Append("<p>Nothing collected yet. Keep the option on and come back later.</p>"); return; }
            byte[] shade = new byte[g.Light.Length];
            for (int i = 0; i < shade.Length; i++) shade[i] = (byte)Math.Round(255 * g.Light[i] / max);
            double hours = g.Minutes / 60;
            string time = hours < 1 ? g.Minutes.ToString("0", ci) + " minutes" : hours.ToString(hours < 10 ? "0.0" : "0", ci) + " hours";
            s.Append("<p>").Append(time).Append(" of use so far. The most used area showed ").Append((max * shade.Length / sum).ToString("0.0", ci))
                .Append(" times the average light.</p>");
            string ratio = (g.W / (double)g.H).ToString("0.###", ci);
            s.Append("<canvas role=img aria-label=\"Map of use, ").Append(name).Append("\" width=").Append(g.W).Append(" height=").Append(g.H)
                .Append(" style=\"aspect-ratio:").Append(ratio).Append(";width:min(100%,calc(70vh*").Append(ratio).Append("))\" data-m=\"")
                .Append(Convert.ToBase64String(shade)).Append("\"></canvas>");
        }

        const string PageStart = @"<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content=""width=device-width"">
<title>OLEDilema - Wear map</title><style>
body{background:#1f1f1f;color:#fafafa;font:15px/1.5 'Segoe UI',sans-serif;margin:24px auto;padding:0 24px;max-width:1400px}
h1{font-size:22px;font-weight:600;margin:0}h2{font-size:17px;font-weight:600;margin:28px 0 0}p{margin:2px 0 10px;color:#adadad}
canvas{display:block;image-rendering:pixelated;border:1px solid #424242}
#l{display:flex;gap:10px;align-items:center;color:#adadad;margin:14px 0;white-space:nowrap}
#l i{flex:0 1 220px;height:12px;background:linear-gradient(90deg,#141c2b,#0e3d7e,#1b64be,#519ced,#cce3fd)}
#t{position:fixed;display:none;pointer-events:none;background:#2e2e2e;border:1px solid #555;padding:3px 9px;font-size:13px}
</style><h1>Wear map</h1><p>How much light each area has shown, compared with the most used one. It is an estimate made
from the picture on the screen, not a measurement of the panel, and it knows nothing about the time before it was turned on.</p>
<div id=l>Least light<i></i>Most light</div>";

        const string PageEnd = @"<div id=t></div><script>
var C=[[20,28,43],[14,61,126],[27,100,190],[81,156,237],[204,227,253]],t=document.getElementById('t');
document.querySelectorAll('canvas').forEach(function(c){
var d=atob(c.dataset.m),x=c.getContext('2d'),m=x.createImageData(c.width,c.height);
for(var i=0;i<d.length;i++){var v=d.charCodeAt(i)/255*4,a=Math.min(3,Math.floor(v));
for(var j=0;j<3;j++)m.data[i*4+j]=C[a][j]+(C[a+1][j]-C[a][j])*(v-a);m.data[i*4+3]=255}
x.putImageData(m,0,0);
c.onpointermove=function(e){var X=Math.floor(e.offsetX/c.clientWidth*c.width),Y=Math.floor(e.offsetY/c.clientHeight*c.height);
if(X<0||Y<0||X>=c.width||Y>=c.height)return;
t.textContent=Math.round(d.charCodeAt(Y*c.width+X)/2.55)+'% of the most used area';
t.style.display='block';t.style.left=Math.min(e.clientX+14,innerWidth-t.offsetWidth-8)+'px';t.style.top=e.clientY+18+'px'};
c.onpointerleave=function(){t.style.display='none'}});
</script></html>";
    }
}
