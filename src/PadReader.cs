using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OLEDilema
{
    /// <summary>
    /// Tells whether a controller's HID report has any button pressed. Some controllers (DualSense) send hundreds of
    /// reports per second even when untouched, so a report arriving does not mean activity.
    /// </summary>
    internal static class PadReader
    {
        const int HIDP_STATUS_SUCCESS = 0x00110000;

        [DllImport("hid.dll")]
        static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint count,
            byte[] preparsed, byte[] report, uint reportLength);
        [DllImport("user32.dll")]
        static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, byte[] data, ref uint size);

        static readonly Dictionary<IntPtr, byte[]> cache = new Dictionary<IntPtr, byte[]>();
        static readonly ushort[] pressed = new ushort[128];

        public static void Forget(IntPtr device) { cache.Remove(device); }

        public static bool ButtonDown(IntPtr device, byte[] report)
        {
            int size = report.Length;
            // DualSense and DualShock 4 over Bluetooth, extended mode: the buttons are not described in the HID descriptor.
            if (size == 78 && report[0] == 0x31) return report[9] != 8 || report[10] != 0 || (report[11] & 7) != 0;
            if (size == 78 && report[0] == 0x11) return report[7] != 8 || report[8] != 0 || (report[9] & 3) != 0;

            byte[] pre;
            if (!cache.TryGetValue(device, out pre))
            {
                uint n = 0;
                GetRawInputDeviceInfo(device, 0x20000005, null, ref n);
                pre = new byte[n];
                if (n > 0) GetRawInputDeviceInfo(device, 0x20000005, pre, ref n);
                cache[device] = pre;
            }
            if (pre.Length == 0) return false;
            uint c = (uint)pressed.Length;
            return HidP_GetUsages(0, 9, 0, pressed, ref c, pre, report, (uint)size) == HIDP_STATUS_SUCCESS && c > 0;
        }
    }

    /// <summary>
    /// Asks the controllers directly whether a button is pressed. With Raw Input, Windows would count every report as input,
    /// so an untouched DualSense would keep the monitors on and the PC awake.
    /// </summary>
    internal sealed class PadPoller : IDisposable
    {
        const int CountMs = 5000, ScanMs = 60000;

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICELIST { public IntPtr Device; public uint Type; }
        static readonly uint ListItem = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));

        [DllImport("user32.dll")]
        static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, StringBuilder name, ref uint size);
        [DllImport("user32.dll")]
        static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, int[] info, ref uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags,
            IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(IntPtr h, IntPtr buffer, int size, IntPtr read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetOverlappedResult(IntPtr h, IntPtr overlapped, out int read, bool wait);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateEvent(IntPtr security, bool manual, bool set, string name);
        [DllImport("kernel32.dll")] static extern bool CancelIoEx(IntPtr h, IntPtr overlapped);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("hid.dll")] static extern bool HidD_SetNumInputBuffers(IntPtr h, uint count);

        /// <summary>A press counts only after the buttons were seen released: some joysticks have switches that stay on.</summary>
        internal sealed class Press
        {
            bool released;

            public bool Next(bool down)
            {
                if (!down) { released = true; return false; }
                bool pressed = released;
                released = false;
                return pressed;
            }
        }

        sealed class Pad
        {
            const int Size = 1024, ErrorIncomplete = 996, ErrorPending = 997;
            readonly IntPtr device, handle, done, overlapped, buffer;
            readonly Press press = new Press();
            byte[] report = new byte[0];
            bool waiting;
            public bool Fresh;                       // a report arrived since the previous question
            public bool Gone;                        // disconnected; if it comes back, the next scan finds it

            public Pad(IntPtr device, IntPtr handle)
            {
                this.device = device;
                this.handle = handle;
                done = CreateEvent(IntPtr.Zero, true, false, null);
                NativeOverlapped o = new NativeOverlapped();
                o.EventHandle = done;
                overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
                Marshal.StructureToPtr(o, overlapped, false);
                buffer = Marshal.AllocHGlobal(Size);
            }

            // Windows keeps the last two reports for us. The one we were waiting for is older, so we may take up to three.
            public bool Button(bool newPress)
            {
                bool any = false;
                Fresh = false;
                for (int i = 0; i < 4; i++)
                {
                    if (!waiting && !ReadFile(handle, buffer, Size, IntPtr.Zero, overlapped)
                        && Marshal.GetLastWin32Error() != ErrorPending) { Gone = true; break; }
                    waiting = true;
                    int length;
                    if (!GetOverlappedResult(handle, overlapped, out length, false))
                    {
                        if (Marshal.GetLastWin32Error() == ErrorIncomplete) break;
                        waiting = false;
                        Gone = true;
                        break;
                    }
                    waiting = false;
                    if (length <= 0) continue;
                    Fresh = true;
                    if (report.Length != length) report = new byte[length];
                    Marshal.Copy(buffer, report, 0, length);
                    bool down = PadReader.ButtonDown(device, report), pressed = press.Next(down);
                    any |= newPress ? pressed : down;
                }
                return any;
            }

            /// <summary>Windows may still write into the buffer, so it is freed only after the read has really ended.</summary>
            public void Close()
            {
                int length;
                if (waiting)
                {
                    CancelIoEx(handle, overlapped);
                    GetOverlappedResult(handle, overlapped, out length, true);
                }
                CloseHandle(handle);
                CloseHandle(done);
                PadReader.Forget(device);
                Marshal.FreeHGlobal(overlapped);
                Marshal.FreeHGlobal(buffer);
            }
        }

        readonly Dictionary<string, Pad> pads = new Dictionary<string, Pad>();
        uint lastCount = Native.Now() - CountMs, lastScan = Native.Now() - ScanMs, devices;

        public int Count { get { return pads.Count; } }

        /// <summary>An untouched controller also sends reports, unless it only reports changes.</summary>
        public bool Fresh { get; private set; }

        /// <summary>Never waits: it takes the reports that already arrived.</summary>
        /// <param name="newPress">Only a button pressed just now; otherwise also one held down.</param>
        public bool Button(bool newPress)
        {
            uint now = Native.Now();
            if (now - lastCount >= CountMs)
            {
                lastCount = now;
                uint count = 0;
                GetRawInputDeviceList(null, ref count, ListItem);
                if (count != devices || now - lastScan >= ScanMs) { devices = count; lastScan = now; Scan(); }
            }
            bool any = false;
            Fresh = false;
            List<string> gone = null;
            foreach (KeyValuePair<string, Pad> p in pads)
            {
                any |= p.Value.Button(newPress);
                Fresh |= p.Value.Fresh;
                if (!p.Value.Gone) continue;
                if (gone == null) gone = new List<string>();
                gone.Add(p.Key);
            }
            if (gone != null) foreach (string name in gone) { pads[name].Close(); pads.Remove(name); devices = 0; }
            return any;
        }

        void Scan()
        {
            uint count = 0;
            GetRawInputDeviceList(null, ref count, ListItem);
            if (count == 0) return;
            RAWINPUTDEVICELIST[] list = new RAWINPUTDEVICELIST[count];
            uint found = GetRawInputDeviceList(list, ref count, ListItem);
            if (found == uint.MaxValue) return;
            for (int i = 0; i < found; i++)
            {
                if (list[i].Type != 2) continue;
                int[] info = new int[8];
                uint n = 32;
                info[0] = 32;
                if (GetRawInputDeviceInfo(list[i].Device, 0x2000000b, info, ref n) == uint.MaxValue) continue;
                if (info[5] != 0x00040001 && info[5] != 0x00050001) continue;         // usage and page: joystick, gamepad
                StringBuilder path = new StringBuilder(512);
                n = (uint)path.Capacity;
                if (GetRawInputDeviceInfo(list[i].Device, 0x20000007, path, ref n) == uint.MaxValue) continue;
                string name = path.ToString();
                if (pads.ContainsKey(name)) continue;
                IntPtr h = CreateFile(name, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                if (h == new IntPtr(-1)) continue;
                HidD_SetNumInputBuffers(h, 2);
                pads.Add(name, new Pad(list[i].Device, h));
            }
        }

        public void Dispose()
        {
            foreach (Pad p in pads.Values) p.Close();
            pads.Clear();
        }
    }
}
