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
        public bool Click;                           // a mouse button pressed
        public bool Tap;                             // Shift, Ctrl or Alt pressed and released alone, so not while typing
        public int MouseMove;
    }

    /// <summary>
    /// Reads the keyboard and mouse through Raw Input (no hooks, so no conflicts with anti-cheat), and asks the controllers.
    /// A mouse sends 1000+ events per second; instead of waking up for each one, we let them queue up and take them
    /// in batches: rarely while just watching, often while the screen is black, so it wakes at once. Which keys are
    /// pressed is not stored, only whether a Shift, Ctrl or Alt is held on its own.
    /// </summary>
    internal class InputReader : NativeWindow
    {
        public const int Slow = 500, Medium = 200, Fast = 80;      // Windows queues up to 10000 messages: enough even at 8000 Hz
        const int Header = 24;                       // RAWINPUTHEADER on 64-bit
        const int RawMouse = 0, RawKeyboard = 1;

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputBuffer(IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);

        readonly Action<InputBatch> onInput;
        readonly AutoResetEvent wakeUp = new AutoResetEvent(false);
        volatile bool stop;
        volatile int period = Slow;
        volatile uint lastRaw;
        volatile bool askPads = true, newPresses;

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

        /// <summary>Only a button pressed just now counts, not one held down: a joystick may have switches that stay on.</summary>
        public bool NewPresses { get { return newPresses; } set { newPresses = value; } }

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
            Listen(2, 6);                            // mouse, keyboard
            PadPoller poller = null;

            const int capacity = 64 * 1024;
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            int alone = 0;                           // Shift, Ctrl or Alt held, with no other key or click since
            while (!stop)
            {
                wakeUp.WaitOne(period);
                InputBatch b = new InputBatch();
                if (askPads)
                {
                    if (poller == null) poller = new PadPoller();
                    bool onlyNew = newPresses;
                    b.PadButton = poller.Button(onlyNew);
                    // Another program may listen to the controller, so its reports explain the input counted by Windows.
                    if (poller.Fresh && !onlyNew) lastRaw = Native.Now();
                }
                else if (poller != null) { poller.Dispose(); poller = null; }
                while (true)
                {
                    uint size = capacity;
                    uint count = GetRawInputBuffer(buffer, ref size, Header);
                    if (count == 0 || count == uint.MaxValue) break;
                    lastRaw = Native.Now();
                    IntPtr p = buffer;
                    for (uint i = 0; i < count; i++)
                    {
                        int type = Marshal.ReadInt32(p), length = Marshal.ReadInt32(p, 4);
                        if (type == RawMouse)
                        {
                            b.MouseMove += Math.Abs(Marshal.ReadInt32(p, Header + 12)) + Math.Abs(Marshal.ReadInt32(p, Header + 16));
                            int buttons = Marshal.ReadInt16(p, Header + 4);
                            if (buttons != 0) { b.MouseButton = true; alone = 0; }
                            if ((buttons & 0x155) != 0) b.Click = true;      // any of the five, going down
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

        void Listen(params ushort[] usages)
        {
            Native.RAWINPUTDEVICE[] d = new Native.RAWINPUTDEVICE[usages.Length];
            for (int i = 0; i < d.Length; i++)
            {
                d[i].UsagePage = 1;
                d[i].Usage = usages[i];
                d[i].Flags = 0x100;                  // RIDEV_INPUTSINK: also when another window has the focus
                d[i].Target = Handle;
            }
            if (!Native.RegisterRawInputDevices(d, (uint)d.Length, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                Log.Write("RegisterRawInputDevices failed: " + Marshal.GetLastWin32Error());
        }
    }
}
