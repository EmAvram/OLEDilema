using System;
using System.Drawing;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>
    /// A black window over one monitor. It never takes the focus, so the game or movie below is not minimized.
    /// On an OLED, black = pixels physically off.
    /// </summary>
    internal class Overlay : Form
    {
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

        public event Action Clicked;
        bool solid;
        Rectangle area;      // kept separately: Windows may resize the window when scaling changes

        public Rectangle Area { get { return area; } }

        public Overlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Text = "OLEDilema";
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE
                    | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        /// <param name="black">Fully black from its first moment; otherwise invisible until SetAlpha.</param>
        public void ShowOn(Rectangle bounds, bool black = false)
        {
            area = bounds;
            SetAlpha(black ? 1 : 0);
            Bounds = bounds;
            if (!Visible) Show();
            Place();
            if (!black) return;
            MakeSolid();
            Update();
        }

        // A timer may still tick after Windows destroyed the window (at shutdown), hence the IsDisposed checks.
        public void Place()
        {
            if (IsDisposed) return;
            Native.SetWindowPos(Handle, HWND_TOPMOST, area.X, area.Y, area.Width, area.Height, SWP_NOACTIVATE);
        }

        public void SetAlpha(double a)
        {
            if (IsDisposed) return;
            Native.SetLayeredWindowAttributes(Handle, 0, (byte)Math.Max(0, Math.Min(255, a * 255)), 2);
        }

        /// <summary>Fully black: from now on clicks stay in the black window and do not reach applications.</summary>
        public void MakeSolid()
        {
            if (IsDisposed) return;
            solid = true;
            SetAlpha(1);
            Native.SetWindowLong(Handle, -20, Native.GetWindowLong(Handle, -20) & ~Native.WS_EX_TRANSPARENT);
            Native.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_CLOSE) return;      // another program must not remove the black; we use Dispose
            if (m.Msg == Native.WM_SETCURSOR && solid)
            {
                Native.SetCursor(IntPtr.Zero);
                m.Result = new IntPtr(1);
                return;
            }
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(3); // MA_NOACTIVATE
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (solid && Clicked != null) Clicked();
        }
    }
}
