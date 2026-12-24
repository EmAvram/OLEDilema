using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>The key combination that sends all monitors to standby. Windows tells us when it is pressed, so waiting costs nothing.</summary>
    internal static class Shortcut
    {
        public const int WM_HOTKEY = 0x312;
        public const Keys Default = Keys.Control | Keys.Alt | Keys.Shift | Keys.End;
        const int Id = 1;

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        /// <summary>The combination is on, but Windows refused it: another program already uses it.</summary>
        public static bool Taken { get; private set; }

        /// <summary>Replaces the previous combination; Keys.None = off.</summary>
        public static void Set(IntPtr window, Keys keys)
        {
            UnregisterHotKey(window, Id);
            Taken = false;
            if (keys == Keys.None) return;
            uint modifiers = 0x4000;                                  // MOD_NOREPEAT
            if ((keys & Keys.Alt) != 0) modifiers |= 1;
            if ((keys & Keys.Control) != 0) modifiers |= 2;
            if ((keys & Keys.Shift) != 0) modifiers |= 4;
            Taken = !RegisterHotKey(window, Id, modifiers, (uint)(keys & Keys.KeyCode));
            if (Taken) Log.Write("Shortcut " + ToText(keys) + " is used by another program");
        }

        /// <summary>Null if the combination can be used, otherwise what to change. It is taken away from all other programs.</summary>
        public static string Problem(Keys keys)
        {
            Keys key = keys & Keys.KeyCode;
            bool character = (key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9);
            if (!character && !(key >= Keys.F1 && key <= Keys.F24) && !(key >= Keys.PageUp && key <= Keys.Down)
                && key != Keys.Insert)
                return "Use a letter, digit, F key, arrow, End, Home…";
            bool ctrl = (keys & Keys.Control) != 0, alt = (keys & Keys.Alt) != 0, shift = (keys & Keys.Shift) != 0;
            if ((ctrl ? 1 : 0) + (alt ? 1 : 0) + (shift ? 1 : 0) < 2) return "Hold at least two of Ctrl, Alt and Shift";
            // Right Alt = Ctrl+Alt: on many keyboards it types letters such as ș or ț.
            return character && !shift ? "Add Shift: Ctrl+Alt+letter types text" : null;
        }

        public static string ToText(Keys keys)
        {
            Keys key = keys & Keys.KeyCode;
            string name = key == Keys.PageDown ? "PageDown" : key >= Keys.D0 && key <= Keys.D9 ? ((char)key).ToString() : key.ToString();
            return Modifiers(keys) + name;
        }

        public static string Modifiers(Keys keys)
        {
            return ((keys & Keys.Control) != 0 ? "Ctrl+" : "") + ((keys & Keys.Alt) != 0 ? "Alt+" : "")
                + ((keys & Keys.Shift) != 0 ? "Shift+" : "");
        }

        /// <summary>The reverse of ToText; the default if the text is not a combination we allow.</summary>
        public static Keys Parse(string text)
        {
            Keys keys = Keys.None;
            foreach (string part in text.Split('+'))
            {
                string p = part.Trim();
                Keys one;
                if (p == "Ctrl") one = Keys.Control;
                else if (p.Length == 1 && char.IsDigit(p[0])) one = (Keys)p[0];
                else if (p.Length == 0 || char.IsDigit(p[0]) || p.IndexOf(',') >= 0 || !Enum.TryParse(p, true, out one)) return Default;
                keys |= one;
            }
            return Problem(keys) == null ? keys : Default;
        }
    }

    /// <summary>Shows the combination; after a click, or Enter, takes the next one pressed.</summary>
    internal class ShortcutBox : Control
    {
        public event Action ValueChanged;
        public event Action<bool> Capturing;     // while true the current combination must be off, or pressing it would act
        public event Action<string> Refused;
        Keys value;
        string held;                             // null = not waiting for keys

        public ShortcutBox(string name, Keys initial)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AccessibleName = name;
            Size = new Size(152, 28);
            TabStop = true;
            Cursor = Cursors.Hand;
            value = initial;
        }

        public Keys Value
        {
            get { return value; }
            set
            {
                SetCapturing(false);
                if (value == this.value) return;
                this.value = value;
                Invalidate();
                if (ValueChanged != null) ValueChanged();
            }
        }

        void SetCapturing(bool on)
        {
            if (on == (held != null)) return;
            held = on ? "" : null;
            Invalidate();
            if (Capturing != null) Capturing(on);
        }

        // Here, before the window uses Esc to close and Alt for its menu.
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            Keys key = keys & Keys.KeyCode;
            if (held == null)
            {
                if (keys != Keys.Enter && keys != Keys.Space) return base.ProcessCmdKey(ref msg, keys);
                SetCapturing(true);
                return true;
            }
            if (key == Keys.Tab) return base.ProcessCmdKey(ref msg, keys);
            if (keys == Keys.Escape) { SetCapturing(false); return true; }
            held = Shortcut.Modifiers(keys);
            Invalidate();
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu) return true;
            string problem = Shortcut.Problem(keys);
            if (Refused != null) Refused(problem);
            if (problem == null) Value = keys;
            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            e.Handled = true;                    // Alt released would open the window's menu
            if (held != null) { held = Shortcut.Modifiers(ModifierKeys); Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            SetCapturing(true);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); SetCapturing(false); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = IconArt.Round(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 4))
            using (SolidBrush b = new SolidBrush(Enabled ? Theme.Input : Theme.Card))
            using (Pen pen = new Pen(Focused ? Theme.Accent : Theme.Border)) { g.FillPath(b, p); g.DrawPath(pen, p); }
            string text = held == null ? Shortcut.ToText(value) : held.Length > 0 ? held + "…" : "Press the keys…";
            TextRenderer.DrawText(g, text, Font, ClientRectangle, !Enabled ? Theme.Disabled : held != null ? Theme.Muted : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}
