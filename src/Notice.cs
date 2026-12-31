using System;
using System.Drawing;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>
    /// A small message above the clock. Windows hides its own notifications after a few seconds and does not let programs
    /// change that. It never takes the keyboard from the window you work in.
    /// </summary>
    internal class Notice : Form
    {
        const int Edge = 16, TextWidth = 330, CloseSize = 30;
        const int CheckMs = 10000, MaxUseMs = 10 * 60000;
        readonly Font bold = new Font("Segoe UI Semibold", 10f);
        readonly Timer timer = new Timer();
        int usedMs;
        public Func<int> IdleMs = delegate { return 0; };     // not the Windows counter: a controller can keep it growing

        /// <param name="seconds">0 = stays until it is closed, or through ten minutes in which the PC is used: a still message
        /// does not belong on an OLED, but nobody should miss it while away.</param>
        /// <param name="action">Optional button; a click anywhere on the message does the same. The X only closes it.</param>
        public Notice(string title, string text, int seconds, string action = null, Action onAction = null)
        {
            Theme.LoadAccent();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "OLEDilema";
            Font = new Font("Segoe UI", 9.75f);
            BackColor = Theme.Back;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;

            Label head = SettingsForm.MakeLabel(title, bold, Theme.Text, Edge - 3, Edge - 4);
            Label body = SettingsForm.MakeLabel(text, Font, Theme.Muted, Edge - 3, Edge + 20);
            head.MaximumSize = new Size(TextWidth - CloseSize, 0);
            body.MaximumSize = new Size(TextWidth, 0);
            Controls.Add(head);
            Controls.Add(body);
            int bottom = body.Top + body.GetPreferredSize(new Size(TextWidth, 0)).Height, right = Edge + TextWidth;
            Button x = SettingsForm.NewButton("\u2715", right + Edge - CloseSize - 4, 4, CloseSize, false);
            x.Height = CloseSize;
            x.BackColor = Theme.Back;
            x.ForeColor = Theme.Muted;
            x.FlatAppearance.BorderSize = 0;
            x.AccessibleName = "Close";
            x.Click += delegate { Close(); };
            Controls.Add(x);
            if (onAction != null)
            {
                EventHandler go = delegate { Close(); onAction(); };
                Button b = SettingsForm.NewButton(action, right - 90, bottom + 12, 90, true);
                bottom = b.Bottom;
                Controls.Add(b);
                foreach (Control c in new Control[] { this, head, body, b })
                {
                    c.Click += go;
                    c.Cursor = Cursors.Hand;
                }
                x.Cursor = Cursors.Default;
            }
            ClientSize = new Size(right + Edge, bottom + Edge);
            ResumeLayout();

            timer.Interval = seconds == 0 ? CheckMs : seconds * 1000;
            timer.Tick += delegate
            {
                bool done = seconds > 0 || SeenEnough(IdleMs());
                if (done && !Bounds.Contains(Cursor.Position)) Close();
            };
            timer.Start();
        }

        bool SeenEnough(int idleMs)
        {
            if (idleMs < 60000) usedMs += CheckMs;
            return usedMs >= MaxUseMs;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); bold.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
