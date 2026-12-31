using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OLEDilema
{
    /// <summary>Dark colors and controls, after the dark theme of Visual Studio 2022.</summary>
    internal static class Theme
    {
        public static readonly Color Back = Color.FromArgb(31, 31, 31);
        public static readonly Color Card = Color.FromArgb(43, 43, 43);
        public static readonly Color Menu = Color.FromArgb(46, 46, 46);
        public static readonly Color Input = Color.FromArgb(56, 56, 56);
        public static readonly Color Hover = Color.FromArgb(66, 66, 66);
        public static readonly Color Border = Color.FromArgb(66, 66, 66);
        public static readonly Color Text = Color.FromArgb(250, 250, 250);
        public static readonly Color Muted = Color.FromArgb(173, 173, 173);
        public static readonly Color Disabled = Color.FromArgb(110, 110, 110);
        public static readonly Color Error = Color.FromArgb(255, 153, 164);

        // The accent color chosen in Windows (Settings > Personalization > Colors), read each time the window opens.
        public static Color Accent { get; private set; }
        public static Color AccentText { get; private set; }    // light shade, for titles
        public static Color OnAccent { get; private set; }      // text on the accent: white or black

        static Theme() { LoadAccent(); }

        /// <summary>The taskbar theme, which Windows keeps separate from the application theme.</summary>
        public static bool TaskbarIsLight()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                return v is int && (int)v == 1;
            }
        }

        public static void LoadAccent()
        {
            // The Visual Studio purple, if Windows has no palette: light -> dark, the accent is the fourth.
            Color[] c = { Color.FromArgb(214, 206, 255), Color.FromArgb(180, 168, 255), Color.FromArgb(145, 128, 255), Color.FromArgb(113, 96, 232) };
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
            {
                byte[] p = k == null ? null : k.GetValue("AccentPalette") as byte[];
                if (p != null && p.Length >= 16)
                    for (int i = 0; i < 4; i++) c[i] = Color.FromArgb(p[i * 4], p[i * 4 + 1], p[i * 4 + 2]);
            }
            // A very dark accent would not show on the background: move up to lighter shades of the same color.
            Accent = Contrast(c[3], Card) >= 2 ? c[3] : Contrast(c[2], Card) >= 2 ? c[2] : c[1];
            AccentText = Contrast(c[1], Back) >= 4.5 ? c[1] : c[0];
            OnAccent = Contrast(Color.White, Accent) >= 3 ? Color.White : Color.Black;
        }

        static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        static double Luminance(Color c)
        {
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        static double Linear(int v)
        {
            double d = v / 255.0;
            return d <= 0.03928 ? d / 12.92 : Math.Pow((d + 0.055) / 1.055, 2.4);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

        static void Dwm(IntPtr h, int attribute, int value)
        {
            // Older Windows versions just return an error code; the standard look stays.
            DwmSetWindowAttribute(h, attribute, ref value, 4);
        }

        public static void DarkTitle(IntPtr h)
        {
            Dwm(h, 20, 1);                                  // dark title bar
            Dwm(h, 35, ColorTranslator.ToWin32(Back));      // same color as the window
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string app, string ids);

        public static void DarkScroll(IntPtr h) { SetWindowTheme(h, "DarkMode_Explorer", null); }

        public static void StyleMenu(ToolStripDropDown menu)
        {
            menu.Renderer = new MenuRenderer();
            menu.Font = new Font("Segoe UI", 9.5f);
            menu.Opened += delegate { Dwm(menu.Handle, 33, 3); };   // rounded corners in Windows 11
        }

        class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Menu; } }
            public override Color MenuBorder { get { return Border; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color ImageMarginGradientBegin { get { return Menu; } }
            public override Color ImageMarginGradientMiddle { get { return Menu; } }
            public override Color ImageMarginGradientEnd { get { return Menu; } }
            public override Color SeparatorDark { get { return Border; } }
            public override Color SeparatorLight { get { return Border; } }
        }

        class MenuRenderer : ToolStripProfessionalRenderer
        {
            public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                Rectangle r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = IconArt.Round(r.X, r.Y, r.Width, r.Height, 4))
                using (SolidBrush b = new SolidBrush(Hover)) e.Graphics.FillPath(b, p);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                bool shortcut = e.Item is ToolStripMenuItem && e.Text == ((ToolStripMenuItem)e.Item).ShortcutKeyDisplayString;
                e.TextColor = !e.Item.Enabled ? AccentText : shortcut ? Muted : Theme.Text;
                // TextRenderer directly: the base version draws disabled items in system grey.
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.TextColor, e.TextFormat);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                float s = r.Height / 16f, x = r.X + (r.Width - 16 * s) / 2, y = r.Y;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(AccentText, 1.8f * s))
                    e.Graphics.DrawLines(pen, new[] { new PointF(x + 3 * s, y + 8.5f * s), new PointF(x + 6.5f * s, y + 12 * s), new PointF(x + 13 * s, y + 4.5f * s) });
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (Pen pen = new Pen(Border)) e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Muted;
                base.OnRenderArrow(e);
            }
        }
    }

    /// <summary>On/off switch; still an ordinary CheckBox for the keyboard and screen readers.</summary>
    internal class Toggle : CheckBox
    {
        public Toggle(string name, bool on)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AccessibleName = name;
            Checked = on;
            AutoSize = false;
            Size = new Size(40, 22);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Height - 3, w = Width - 3;
            using (GraphicsPath p = IconArt.Round(1, 1, w, h, h / 2))
            using (SolidBrush b = new SolidBrush(Checked ? Theme.Accent : Theme.Input))
            using (Pen pen = new Pen(Focused && ShowFocusCues ? Theme.Text : Checked ? Theme.Accent : Theme.Disabled))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            float d = h - 7, x = Checked ? 1 + w - d - 3.5f : 4.5f;
            using (SolidBrush b = new SolidBrush(Checked ? Theme.OnAccent : Theme.Muted)) g.FillEllipse(b, x, 4.5f, d, d);
        }
    }

    /// <summary>The name of a page, underlined while that page is shown. As radio buttons, the arrow keys already work.</summary>
    internal class Tab : RadioButton
    {
        public Tab(string title, Font font)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = title;
            Font = font;
            AccessibleRole = AccessibleRole.PageTab;
            AutoSize = false;
            Size = new Size(TextRenderer.MeasureText(title, font).Width + 20, 34);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor);
            bool hot = ClientRectangle.Contains(PointToClient(Cursor.Position));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Checked || hot ? Theme.Text : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            int line = Math.Max(2, Height / 12);
            if (Checked) using (SolidBrush b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, 0, Height - line, Width, line);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, Theme.Text, Theme.Back);
        }
    }

    /// <summary>Dark numeric field with a unit ("5 min") and arrows.</summary>
    internal class NumberBox : Control
    {
        public event Action ValueChanged;
        readonly TextBox box = new TextBox();
        readonly decimal min, max;
        readonly string unit;
        decimal value;
        int hot;            // 1 = up, -1 = down

        public NumberBox(string name, double initial, decimal min, decimal max, string unit)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            this.min = min; this.max = max; this.unit = unit;
            Size = new Size(104, 28);
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Theme.Input;
            box.ForeColor = Theme.Text;
            box.TextAlign = HorizontalAlignment.Right;
            box.AccessibleName = name;
            box.MaxLength = 5;
            Controls.Add(box);
            box.Leave += delegate { Commit(); };
            box.GotFocus += delegate { Invalidate(); box.SelectAll(); };
            box.LostFocus += delegate { Invalidate(); };
            box.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                // Otherwise the wheel scrolls the window, and must not change the numbers it passes over.
                if (!box.Focused || !ClientRectangle.Contains(PointToClient(Cursor.Position))) return;
                Step(Math.Sign(e.Delta));
                ((HandledMouseEventArgs)e).Handled = true;
            };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    Commit();
                    box.SelectAll();
                    e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;
                Step(e.KeyCode == Keys.Up ? 1 : -1);
                e.Handled = true;
            };
            Value = (decimal)initial;
        }

        public decimal Value
        {
            get { Commit(); return value; }
            set
            {
                decimal old = this.value;
                this.value = Math.Max(min, Math.Min(max, value));
                box.Text = this.value.ToString("0.#", CultureInfo.CurrentCulture);
                if (this.value != old && ValueChanged != null) ValueChanged();
            }
        }

        void Commit()
        {
            decimal v;
            string t = box.Text.Trim().Replace(',', '.');
            Value = decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)
                ? Math.Round(v, 1) : value;
        }

        void Step(int by) { Value = Value + by; }

        int ArrowWidth { get { return Height * 3 / 4; } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int unitWidth = TextRenderer.MeasureText(unit ?? "", Font).Width;
            box.SetBounds(6, (Height - box.PreferredHeight) / 2 + 1, Math.Max(10, Width - ArrowWidth - unitWidth - 8), box.PreferredHeight);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            box.Visible = Enabled;       // a disabled TextBox would get a light background; we draw the text ourselves
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = IconArt.Round(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 4))
            using (SolidBrush b = new SolidBrush(Enabled ? Theme.Input : Theme.Card))
            using (Pen pen = new Pen(box.Focused ? Theme.Accent : Theme.Border)) { g.FillPath(b, p); g.DrawPath(pen, p); }
            const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding;
            Color c = Enabled ? Theme.Muted : Theme.Disabled;
            TextRenderer.DrawText(g, unit, Font, new Rectangle(box.Right + 3, 0, Width, Height), c, f);
            if (!Enabled)
                TextRenderer.DrawText(g, box.Text, Font, new Rectangle(box.Left, 0, box.Width, Height), c,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
            Chevron(g, 1);
            Chevron(g, -1);
        }

        void Chevron(Graphics g, int dir)
        {
            float cx = Width - ArrowWidth / 2f - 1, cy = Height / 2f - dir * Height * 0.2f, s = Height * 0.11f;
            using (Pen pen = new Pen(!Enabled ? Theme.Disabled : hot == dir ? Theme.Text : Theme.Muted, Height / 19f))
                g.DrawLines(pen, new[] { new PointF(cx - 1.3f * s, cy + dir * s / 1.6f), new PointF(cx, cy - dir * s / 1.6f), new PointF(cx + 1.3f * s, cy + dir * s / 1.6f) });
        }

        int Hit(MouseEventArgs e) { return e.X < Width - ArrowWidth ? 0 : e.Y < Height / 2 ? 1 : -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Hit(e) != hot) { hot = Hit(e); Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = 0; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            box.Focus();
            if (Hit(e) != 0) Step(Hit(e));
        }
    }
}
