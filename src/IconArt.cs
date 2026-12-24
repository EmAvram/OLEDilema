using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace OLEDilema
{
    /// <summary>The icon (a screen with a crescent moon), drawn in code on a 32x32 grid, at any size.</summary>
    internal static class IconArt
    {
        /// <summary>App = the purple application icon (file, desktop, window); the other two sit near the clock.</summary>
        public enum Mode { Active, Paused, App }

        /// <summary>
        /// Light grey on black or the reverse: it stays lit in one place all day, so not pure white (burn-in).
        /// "light" = light taskbar. Bars instead of the moon while paused.
        /// </summary>
        public static Bitmap Draw(int size, Mode mode, bool light)
        {
            if (mode == Mode.App) return DrawApp(size);
            Color ink = light ? Color.FromArgb(64, 64, 64) : Color.FromArgb(184, 184, 184);
            Color back = light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(18, 18, 22);
            Color frame = mode == Mode.Active ? ink : light ? Color.FromArgb(150, 150, 150) : Color.FromArgb(110, 110, 110);
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (SolidBrush bBack = new SolidBrush(back))
            using (SolidBrush bInk = new SolidBrush(ink))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(size / 32f, size / 32f);
                // Fills the whole area; the frame is a whole number of pixels, 2 at the size used near the clock.
                float stroke = Math.Max(2, (int)Math.Round(size * 3 / 32.0)) * 32f / size;
                using (Pen pen = new Pen(frame, stroke))
                using (GraphicsPath p = Round(stroke / 2, stroke / 2, 32 - stroke, 32 - stroke, 6)) { g.FillPath(bBack, p); g.DrawPath(pen, p); }
                if (mode != Mode.Paused)
                {
                    using (GraphicsPath p = Crescent(16.4f, 16.2f, 9.6f)) g.FillPath(bInk, p);
                }
                else
                {
                    g.FillRectangle(bInk, 10, 9, 4, 14);
                    g.FillRectangle(bInk, 18, 9, 4, 14);
                }
            }
            return bmp;
        }

        /// <summary>The application icon: a purple bezel around a dark indigo screen, both with a soft gradient.</summary>
        static Bitmap DrawApp(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            // The bezel is a whole number of pixels, so it stays sharp at small sizes.
            float bezel = Math.Max(2, (int)Math.Round(size * 3.4 / 32)) * 32f / size;
            using (Graphics g = Graphics.FromImage(bmp))
            using (GraphicsPath body = Round(0, 0, 32, 32, 7))
            using (GraphicsPath screen = Round(bezel, bezel, 32 - 2 * bezel, 32 - 2 * bezel, 4))
            using (GraphicsPath moon = Crescent(16.4f, 16.2f, 8.7f))
            using (Brush bBody = Diagonal(Color.FromArgb(138, 115, 232), Color.FromArgb(76, 58, 180)))
            using (Brush bScreen = Diagonal(Color.FromArgb(48, 39, 107), Color.FromArgb(24, 19, 58)))
            using (Brush bMoon = new SolidBrush(Color.FromArgb(217, 209, 250)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(size / 32f, size / 32f);
                g.FillPath(bBody, body);
                g.FillPath(bScreen, screen);
                g.FillPath(bMoon, moon);
            }
            return bmp;
        }

        /// <summary>From the top left to the bottom right; drawn slightly past the edges so that no edge pixel wraps around.</summary>
        static Brush Diagonal(Color from, Color to)
        {
            return new LinearGradientBrush(new PointF(-1, -1), new PointF(33, 33), from, to);
        }

        public static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Crescent: a circle with another circle, shifted to the upper right, cut out of it.</summary>
        static GraphicsPath Crescent(float cx, float cy, float r)
        {
            double d = r * 0.52, r2 = r * 0.82, theta = -40;
            double a = (r * r - r2 * r2 + d * d) / (2 * d);
            double alpha = Math.Acos(a / r) * 180 / Math.PI, beta = Math.Acos((a - d) / r2) * 180 / Math.PI;
            float ix = (float)(cx + d * Math.Cos(theta * Math.PI / 180)), iy = (float)(cy + d * Math.Sin(theta * Math.PI / 180));
            GraphicsPath p = new GraphicsPath();
            p.AddArc(cx - r, cy - r, 2 * r, 2 * r, (float)(theta + alpha), (float)(360 - 2 * alpha));
            p.AddArc(ix - (float)r2, iy - (float)r2, (float)(2 * r2), (float)(2 * r2), (float)(theta - beta), (float)-(360 - 2 * beta));
            p.CloseFigure();
            return p;
        }

        public static Icon Make(int size, Mode mode, bool light)
        {
            using (Bitmap b = Draw(size, mode, light))
            {
                IntPtr h = b.GetHicon();
                try { using (Icon i = Icon.FromHandle(h)) return (Icon)i.Clone(); }
                finally { Native.DestroyIcon(h); }
            }
        }

        /// <summary>Writes an .ico (with PNGs) for the exe; only used by build.ps1.</summary>
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 48, 256 };
            byte[][] png = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                using (Bitmap b = Draw(sizes[i], Mode.App, false))
                using (MemoryStream ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); png[i] = ms.ToArray(); }
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256));
                    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)32);
                    w.Write(png[i].Length); w.Write(offset);
                    offset += png[i].Length;
                }
                foreach (byte[] p in png) w.Write(p);
            }
        }
    }
}
