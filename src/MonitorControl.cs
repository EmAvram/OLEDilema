using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OLEDGuard
{
    /// <summary>
    /// Commands sent to the protected monitors: standby after a while in black, and lower brightness while the PC is locked.
    ///
    /// Standby: Windows does not know about it, so windows stay where they are, but only we can end it. That is why waking
    /// is repeated until the monitor confirms it, and why we check at startup whether one was left asleep.
    ///
    /// Brightness: the original value is written to settings.ini before anything changes and removed only after the
    /// monitor confirms it is back. While it is there, restoring is retried: on unlock, exit, shutdown, startup and
    /// monitor changes.
    /// </summary>
    internal static class MonitorControl
    {
        static readonly object gate = new object();
        static bool wantDim, running;
        static bool wantStandby;                // standby requested
        static bool mayBeAsleep;               // we sent standby and the wake-up is not confirmed yet
        static bool standbySent;                // in this session; at startup we only check
        static int standbySentAt;
        static List<string> standbyIds = new List<string>();
        const byte PowerCode = 0xD6;        // "Power mode" in the MCCS standard
        const byte BrightnessCode = 0x10;
        const uint On = 1, StandbyMode = 4;
        static int requestVersion;
        static List<string> dimIds = new List<string>();
        static Settings cfg;

        /// <summary>At startup: repairs what a forced close left behind, that is standby or lowered brightness.</summary>
        public static void Init(Settings settings)
        {
            cfg = settings;
            CheckAwake(cfg.Monitors);
        }

        /// <summary>Wakes monitors we left in standby, without touching the ones that are on.</summary>
        public static void CheckAwake(List<string> ids)
        {
            lock (gate)
            {
                if (wantStandby) return;
                if (!mayBeAsleep) standbyIds = new List<string>(ids);
                mayBeAsleep = true;
                Start();
            }
        }

        public static void Standby(List<string> ids)
        {
            lock (gate) { wantStandby = true; standbyIds = ids; Start(); }
        }

        public static void WakeUp()
        {
            lock (gate)
            {
                wantStandby = false;
                if (mayBeAsleep) Start();
            }
        }

        public static void Dim(List<string> ids)
        {
            lock (gate) { wantDim = true; dimIds = ids; Start(); }
        }

        public static void Restore()
        {
            lock (gate)
            {
                wantDim = false;
                if (running || cfg.AnyDimmed) Start();
            }
        }

        /// <summary>On exit: wakes the monitors and waits for them to come back, but not forever.</summary>
        public static void RestoreNow(int ms)
        {
            WakeUp();
            Restore();
            Stopwatch w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < ms)
            {
                lock (gate) if (!running) return;
                Thread.Sleep(20);
            }
        }

        static void Start()
        {
            requestVersion++;
            Monitor.PulseAll(gate);
            if (running) return;
            running = true;
            ThreadPool.QueueUserWorkItem(Work);
        }

        // DDC takes tens of ms and sometimes fails, so everything runs on a single background thread.
        static void Work(object unused)
        {
            int seen = -1, tries = 0;
            while (true)
            {
                bool dim, off, wake, done = false;
                List<string> ids;
                lock (gate)
                {
                    if (requestVersion != seen) { seen = requestVersion; tries = 0; }
                    dim = wantDim;
                    off = wantStandby;
                    wake = !off && mayBeAsleep;
                    ids = dimIds;
                }
                try
                {
                    if (off) done = StandbyAll();
                    else done = (!wake || WakeAll()) && (dim ? DimAll(ids) : RestoreAll());
                }
                catch (Exception e) { Log.Write("Monitor command: " + e.Message); }
                lock (gate)
                {
                    if (requestVersion != seen) continue;
                    // Waking after a standby we requested must not give up early: we insist for about 10 minutes.
                    if (done || ++tries >= (wake && standbySent ? 300 : 20)) { running = false; return; }
                    Monitor.Wait(gate, wake && tries < 20 ? 300 : 1500);
                }
            }
        }

        // ---------------------------------------------------------------- standby and waking

        static bool StandbyAll()
        {
            bool all = true;
            foreach (MonitorInfo m in Unique())
            {
                if (!standbyIds.Contains(m.Id)) continue;
                using (Ddc d = new Ddc(m))
                {
                    uint now;
                    // No answer, no command: a monitor we cannot query might never wake up again.
                    if (!d.Get(PowerCode, out now)) { all = false; continue; }
                    if (now == StandbyMode) lock (gate) mayBeAsleep = true;
                    if (now != On) continue;
                    lock (gate)
                    {
                        if (!wantStandby) return true;
                        mayBeAsleep = standbySent = true;
                        standbySentAt = Environment.TickCount;
                    }
                    d.Set(PowerCode, StandbyMode);
                    lock (gate) if (wantStandby) Monitor.Wait(gate, 1200);       // it does not answer while entering standby
                    if (!d.Get(PowerCode, out now) || now != StandbyMode) all = false;
                    else Log.Write("Standby: " + m.Id);
                }
            }
            return all;
        }

        static bool WakeAll()
        {
            bool all = true;
            List<MonitorInfo> present = Unique();
            // After sleep, a monitor we put in standby can take a few seconds to reappear in Windows.
            if (standbySent && !standbyIds.TrueForAll(delegate(string id) { return present.Exists(delegate(MonitorInfo m) { return m.Id == id; }); }))
                all = false;
            foreach (MonitorInfo m in present)
            {
                if (!standbyIds.Contains(m.Id)) continue;
                using (Ddc d = new Ddc(m))
                {
                    uint now;
                    if (standbySent) d.Set(PowerCode, On);
                    else if (d.Get(PowerCode, out now) && now == StandbyMode)
                    {
                        Log.Write(m.Id + " was still in standby");
                        d.Set(PowerCode, On);
                    }
                    Thread.Sleep(200);
                    if (!d.Get(PowerCode, out now) || now == StandbyMode) all = false;
                }
            }
            lock (gate)
            {
                // Right after the standby command the monitor may still answer "on" and only then fall asleep.
                if (!all || wantStandby || (standbySent && unchecked((uint)(Environment.TickCount - standbySentAt)) < 2500)) return false;
                if (standbySent) Log.Write("Woken from standby");
                mayBeAsleep = standbySent = false;
                return true;
            }
        }

        // ---------------------------------------------------------------- dimming and restoring

        static bool DimAll(List<string> ids)
        {
            bool all = true;
            foreach (MonitorInfo m in Unique())
            {
                if (!ids.Contains(m.Id)) continue;
                // In HDR the monitor usually locks its own brightness, so we lower it from Windows instead.
                bool done = false;
                using (Hdr h = new Hdr(m)) if (h.Enabled) done = DimOne(h);
                if (!done) using (Ddc d = new Ddc(m)) done = DimOne(d);
                all &= done;
            }
            return all;
        }

        static bool DimOne(Control c)
        {
            uint now, after;
            uint[] saved = cfg.GetDimmed(c.Key);
            if (!c.Read(out now)) return false;
            // The saved value is the good one and is never overwritten with the lowered one. If the monitor is still at it,
            // the previous command did not take (it can be ignored right after standby), so we repeat it.
            if (saved != null ? now != saved[0] : now <= c.Lowest) return true;
            lock (gate) if (!wantDim) return true;
            if (saved == null) cfg.SetDimmed(c.Key, new[] { now, c.Lowest });   // if it cannot be saved, we do not dim
            c.Write(c.Lowest, false);
            if (!c.Read(out after) || after == now) return false;
            if (after != c.Lowest) cfg.SetDimmed(c.Key, new[] { now, after });
            Log.Write("Brightness lowered on " + c.Key + ": " + now + " -> " + after);
            return true;
        }

        static bool RestoreAll()
        {
            bool all = true;
            foreach (MonitorInfo m in Unique())
            {
                using (Hdr h = new Hdr(m)) all &= RestoreOne(h);
                using (Ddc d = new Ddc(m)) all &= RestoreOne(d);
            }
            return all;          // a disconnected monitor stays saved and is restored when it returns
        }

        static bool RestoreOne(Control c)
        {
            uint now;
            uint[] saved = cfg.GetDimmed(c.Key);
            if (saved == null) return true;
            if (!c.Read(out now)) return false;
            // A value other than the one we set: you changed it in the meantime, so it stays yours.
            if (now == saved[1])
            {
                c.Write(saved[0], true);
                if (!c.Read(out now) || now != saved[0]) return false;
                Log.Write("Brightness restored on " + c.Key + ": " + now);
            }
            cfg.SetDimmed(c.Key, null);
            return true;
        }

        /// <summary>Two monitors of the same model cannot be told apart by ID, so we leave those alone.</summary>
        static List<MonitorInfo> Unique()
        {
            List<MonitorInfo> all = MonitorInfo.All();
            return all.FindAll(delegate(MonitorInfo m)
            {
                return all.FindAll(delegate(MonitorInfo o) { return o.Id == m.Id; }).Count == 1;
            });
        }

        // ---------------------------------------------------------------- monitor access

        abstract class Control : IDisposable
        {
            public string Key;         // the name used in settings.ini
            public uint Lowest;        // the minimum; the picture stays visible
            public abstract bool Read(out uint value);
            public abstract void Write(uint value, bool keep);
            public virtual void Dispose() { }
        }

        /// <summary>
        /// "SDR content brightness" from the Windows HDR settings, in thousandths of 80 nits. Reading is documented; writing
        /// is not, but it is what the slider in Settings uses, and the result is checked by reading it back every time.
        /// </summary>
        class Hdr : Control
        {
            [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(int flags, out int paths, out int modes);
            [DllImport("user32.dll")]
            static extern int QueryDisplayConfig(int flags, ref int paths, [Out] byte[] p, ref int modes, [Out] byte[] m, IntPtr topology);
            [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
            [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] packet);

            const int PathSize = 72, ModeSize = 64, TargetOffset = 20;
            readonly byte[] target;        // adapter and output, 12 bytes
            public readonly bool Enabled;

            public Hdr(MonitorInfo m)
            {
                Key = m.Id + "+HDR";
                Lowest = 1000;             // 80 nits, the low end of the slider
                int paths, modes;
                if (GetDisplayConfigBufferSizes(2, out paths, out modes) != 0) return;
                byte[] p = new byte[paths * PathSize], x = new byte[modes * ModeSize];
                if (QueryDisplayConfig(2, ref paths, p, ref modes, x, IntPtr.Zero) != 0) return;
                for (int i = 0; i < paths; i++)
                {
                    byte[] t = new byte[12];
                    Array.Copy(p, i * PathSize + TargetOffset, t, 0, 12);
                    byte[] name = Packet(2, 420, t);
                    if (DisplayConfigGetDeviceInfo(name) != 0) continue;
                    if (!Encoding.Unicode.GetString(name, 164, 256).Contains("#" + m.Id + "#")) continue;
                    target = t;
                    byte[] color = Packet(9, 32, t);
                    Enabled = DisplayConfigGetDeviceInfo(color) == 0 && (color[20] & 2) != 0;
                    return;
                }
            }

            static byte[] Packet(int type, int size, byte[] target)
            {
                byte[] b = new byte[size];
                BitConverter.GetBytes(type).CopyTo(b, 0);
                BitConverter.GetBytes(size).CopyTo(b, 4);
                target.CopyTo(b, 8);
                return b;
            }

            public override bool Read(out uint value)
            {
                value = 0;
                if (target == null) return false;
                byte[] b = Packet(11, 24, target);
                if (DisplayConfigGetDeviceInfo(b) != 0) return false;
                value = BitConverter.ToUInt32(b, 20);
                return value > 0;
            }

            public override void Write(uint value, bool keep)
            {
                byte[] b = Packet(unchecked((int)0xFFFFFFEE), 28, target);
                BitConverter.GetBytes(value).CopyTo(b, 20);
                b[24] = (byte)(keep ? 1 : 0);      // 0 = as while dragging the slider, not confirmed yet
                DisplayConfigSetDeviceInfo(b);
                Thread.Sleep(100);
            }
        }

        /// <summary>The monitor's own brightness, over the cable (DDC/CI).</summary>
        class Ddc : Control
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
            struct Physical
            {
                public IntPtr Handle;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
            }
            [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Native.POINT p, int flags);
            [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h, out uint n);
            [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr h, uint n, [Out] Physical[] a);
            [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr h);
            [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
            [DllImport("dxva2.dll")]
            static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint now, out uint max);

            readonly IntPtr handle = IntPtr.Zero;

            public bool Get(byte code, out uint value)
            {
                uint max;
                value = 0;
                return handle != IntPtr.Zero && GetVCPFeatureAndVCPFeatureReply(handle, code, IntPtr.Zero, out value, out max);
            }

            public void Set(byte code, uint value)
            {
                if (handle != IntPtr.Zero) SetVCPFeature(handle, code, value);
            }

            public Ddc(MonitorInfo m)
            {
                Key = m.Id;
                Rectangle bounds = m.Bounds;
                Native.POINT p = new Native.POINT();
                p.X = bounds.X + bounds.Width / 2;
                p.Y = bounds.Y + bounds.Height / 2;
                IntPtr h = MonitorFromPoint(p, 0);
                uint n;
                if (h == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(h, out n) || n == 0) return;
                Physical[] a = new Physical[n];
                if (!GetPhysicalMonitorsFromHMONITOR(h, n, a)) return;
                if (n == 1) handle = a[0].Handle;
                else foreach (Physical x in a) DestroyPhysicalMonitor(x.Handle);    // duplicated picture: we cannot tell which one it is
            }

            /// <summary>Two equal reads; right after power-on the monitor may answer nonsense.</summary>
            public override bool Read(out uint value)
            {
                uint again, max;
                value = 0;
                if (handle == IntPtr.Zero || !GetVCPFeatureAndVCPFeatureReply(handle, BrightnessCode, IntPtr.Zero, out value, out max)) return false;
                Thread.Sleep(60);
                return GetVCPFeatureAndVCPFeatureReply(handle, BrightnessCode, IntPtr.Zero, out again, out max)
                    && again == value && max > 0 && value <= max;
            }

            public override void Write(uint value, bool keep)
            {
                SetVCPFeature(handle, BrightnessCode, value);
                Thread.Sleep(200);
            }

            public override void Dispose() { if (handle != IntPtr.Zero) DestroyPhysicalMonitor(handle); }
        }
    }
}
