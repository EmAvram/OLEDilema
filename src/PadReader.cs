using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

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

        public static bool ButtonDown(IntPtr device, byte[] raw, int header)
        {
            int size = BitConverter.ToInt32(raw, header);
            int count = BitConverter.ToInt32(raw, header + 4);
            if (size <= 0 || count <= 0 || header + 8 + size > raw.Length) return false;
            byte[] report = new byte[size];
            Buffer.BlockCopy(raw, header + 8, report, 0, size);

            // DualSense over Bluetooth, extended mode: the buttons are not described in the HID descriptor.
            if (size == 78 && report[0] == 0x31)
                return report[9] != 8 || report[10] != 0 || (report[11] & 7) != 0;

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
            ushort[] pressed = new ushort[128];
            uint c = (uint)pressed.Length;
            return HidP_GetUsages(0, 9, 0, pressed, ref c, pre, report, (uint)size) == HIDP_STATUS_SUCCESS && c > 0;
        }
    }
}
