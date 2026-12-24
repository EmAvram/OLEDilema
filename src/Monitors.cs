using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OLEDilema
{
    internal class MonitorInfo
    {
        public string Id;          // manufacturer + model from the EDID, e.g. DELA2DE
        public string Name;
        public Rectangle Bounds;
        public bool Primary;

        public bool LooksOled
        {
            get { return Regex.IsMatch(Name, @"OLED|^AW342[3-9]DW", RegexOptions.IgnoreCase); }
        }

        public static List<MonitorInfo> All()
        {
            List<MonitorInfo> list = new List<MonitorInfo>();
            foreach (Screen s in Screen.AllScreens)
            {
                Native.DISPLAY_DEVICE dd = new Native.DISPLAY_DEVICE();
                dd.cb = Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                string id = "?", instance = "";
                // DeviceID: \\?\DISPLAY#DELA2DE#5&17f...&UID4357#{guid}
                if (Native.EnumDisplayDevices(s.DeviceName, 0, ref dd, 1))
                {
                    string[] parts = dd.DeviceID.Split('#');
                    if (parts.Length > 2) { id = parts[1]; instance = parts[2]; }
                }
                MonitorInfo m = new MonitorInfo();
                m.Id = id;
                m.Name = FriendlyName(id, instance);
                m.Bounds = s.Bounds;
                m.Primary = s.Primary;
                list.Add(m);
            }
            return list;
        }

        /// <summary>
        /// The name from the EDID, read from the registry. WMI gives the same but loads dozens of DLLs.
        /// </summary>
        static string FriendlyName(string id, string instance)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + id + "\\" + instance + @"\Device Parameters"))
            {
                byte[] edid = k == null ? null : k.GetValue("EDID") as byte[];
                // Four blocks of 18 bytes; the one of type 0xFC holds the name, ending in \n.
                for (int i = 54; edid != null && i <= 108 && i + 18 <= edid.Length; i += 18)
                    if (edid[i] == 0 && edid[i + 1] == 0 && edid[i + 3] == 0xFC)
                        return Encoding.ASCII.GetString(edid, i + 5, 13).Split('\n')[0].Trim();
            }
            return id;
        }
    }
}
