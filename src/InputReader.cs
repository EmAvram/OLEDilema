using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OLEDilema
{
    /// <summary>What happened since the previous read.</summary>
    internal struct InputBatch
    {
        public bool Key, MouseButton, PadButton;     // MouseButton includes the wheel
        public bool Tap;                             // Shift, Ctrl or Alt pressed and released alone, so not while typing
        public int MouseMove;
    }

    /// <summary>
    /// Reads the keyboard, mouse and controllers through Raw Input (no hooks, so no conflicts with anti-cheat).
    /// A mouse sends 1000+ events per second; instead of waking up for each one, we let them queue up and take them
    /// in batches: rarely while just watching, often while the screen is black, so it wakes at once. Which keys are
    /// pressed is not stored, only whether a Shift, Ctrl or Alt is held on its own.
    /// </summary>
    internal class InputReader : NativeWindow
    {
        public const int Slow = 500, Medium = 200, Fast = 80;      // Windows queues up to 10000 messages: enough even at 8000 Hz
        const int Header = 24;                       // RAWINPUTHEADER on 64-bit
        const int RawMouse = 0, RawKeyboard = 1;     // anything else is a controller (HID)

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputBuffer(IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);

        readonly Action<InputBatch> onInput;
        readonly byte[] hid = new byte[1024];
        readonly AutoResetEvent wakeUp = new AutoResetEvent(false);
        volatile bool stop;
        volatile int period = Slow;
        volatile uint lastRaw;
        volatile bool wantPads = true, askPads;

        /// <summary>The last event received, including the "noise" of an untouched controller.</summary>
        public uint LastRaw { get { return lastRaw; } }

        /// <param name="onInput">Called on the reader thread, only when there is real activity.</param>
        public InputReader(Action<InputBatch> onInput)
        {
            this.onInput = onInput;
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Name = "InputReader";
            t.Start();
        }

        public int Period
        {
            get { return period; }
            set { if (period != value) { period = value; wakeUp.Set(); } }
        }

        /// <summary>
        /// Off while the monitors must stay in standby: Windows counts every report of a controller we listen to as input,
        /// and an untouched DualSense sends ~250 per second, which would light the monitors at once.
        /// </summary>
        public bool Pads
        {
            get { return wantPads; }
            set { if (wantPads != value) { wantPads = value; wakeUp.Set(); } }
        }

        /// <summary>Meanwhile, ask the controllers directly whether a button was pressed.</summary>
        public bool AskPads
        {
            get { return askPads; }
            set { if (askPads != value) { askPads = value; wakeUp.Set(); } }
        }

        public void Stop() { stop = true; wakeUp.Set(); }

        void Run()
        {
            CreateParams cp = new CreateParams();
            cp.Parent = new IntPtr(-3);              // HWND_MESSAGE
            CreateHandle(cp);
            Listen(true, 2, 6);                      // mouse, keyboard
            bool padsOn = false;
            PadPoller poller = null;

            const int capacity = 64 * 1024;
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            int alone = 0;                           // Shift, Ctrl or Alt held, with no other key or click since
            while (!stop)
            {
                if (padsOn != wantPads) { padsOn = !padsOn; Listen(padsOn, 4, 5); }     // joystick, gamepad
                wakeUp.WaitOne(period);
                InputBatch b = new InputBatch();
                if (askPads)
                {
                    if (poller == null) poller = new PadPoller();
                    b.PadButton = poller.Pressed();
                }
                else if (poller != null) { poller.Dispose(); poller = null; }
                while (true)
                {
                    uint size = capacity;
                    uint count = GetRawInputBuffer(buffer, ref size, Header);
                    if (count == 0 || count == uint.MaxValue) break;
                    lastRaw = Native.Now();
                    IntPtr p = buffer;
                    int pads = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        int type = Marshal.ReadInt32(p), length = Marshal.ReadInt32(p, 4);
                        if (type == RawMouse)
                        {
                            b.MouseMove += Math.Abs(Marshal.ReadInt32(p, Header + 12)) + Math.Abs(Marshal.ReadInt32(p, Header + 16));
                            if (Marshal.ReadInt16(p, Header + 4) != 0) { b.MouseButton = true; alone = 0; }
                        }
                        else if (type == RawKeyboard)
                        {
                            bool up = (Marshal.ReadInt16(p, Header + 2) & 1) != 0;
                            int key = Marshal.ReadInt16(p, Header + 6);
                            if (up)
                            {
                                if (alone > 0 && key == alone) b.Tap = true;
                                alone = 0;
                            }
                            else if (key != 255)
                            {
                                b.Key = true;
                                bool modifier = key >= 0x10 && key <= 0x12;
                                alone = modifier && (alone == 0 || alone == key) ? key : -1;     // -1: typing, or a key combination
                            }
                        }
                        // A controller sends ~250 reports per second; one in 8 is enough to catch a press.
                        else if (!b.PadButton && pads++ % 8 == 0 && length <= hid.Length)
                        {
                            Marshal.Copy(p, hid, 0, length);
                            b.PadButton = PadReader.ButtonDown(Marshal.ReadIntPtr(p, 8), hid, Header);
                        }
                        p = new IntPtr((p.ToInt64() + length + 7) & ~7L);
                    }
                }
                // The window's other messages, without WM_INPUT: those are only read through GetRawInputBuffer.
                MSG m;
                while (PeekMessage(out m, IntPtr.Zero, 0, Native.WM_INPUT - 1, 1)) DispatchMessage(ref m);
                while (PeekMessage(out m, IntPtr.Zero, Native.WM_INPUT + 1, 0xFFFF, 1)) DispatchMessage(ref m);

                if (!stop && (b.Key || b.Tap || b.MouseButton || b.PadButton || b.MouseMove > 0)) onInput(b);
            }
            if (poller != null) poller.Dispose();
            DestroyHandle();
            Marshal.FreeHGlobal(buffer);
        }

        void Listen(bool on, params ushort[] usages)
        {
            Native.RAWINPUTDEVICE[] d = new Native.RAWINPUTDEVICE[usages.Length];
            for (int i = 0; i < d.Length; i++)
            {
                d[i].UsagePage = 1;
                d[i].Usage = usages[i];
                d[i].Flags = on ? 0x100u : 1u;       // RIDEV_INPUTSINK: also when another window has the focus; or RIDEV_REMOVE
                d[i].Target = on ? Handle : IntPtr.Zero;
            }
            if (!Native.RegisterRawInputDevices(d, (uint)d.Length, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                Log.Write("RegisterRawInputDevices failed: " + Marshal.GetLastWin32Error());
        }
    }
}
