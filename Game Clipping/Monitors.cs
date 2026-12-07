using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Game_Clipping
{
    // The monitors plugged in right now, for the "Which monitor" setting
    public static class Monitors
    {
        public record Info(string DeviceName, string Label, IntPtr Handle);

        public static List<Info> List()
        {
            var list = new List<Info>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfoW(hMon, ref mi))
                {
                    // "\\.\DISPLAY2" -> "2", the same number Windows shows in Display settings
                    string number = mi.szDevice.Replace(@"\\.\DISPLAY", "");
                    int w = mi.rcMonitor.Right - mi.rcMonitor.Left, h = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                    bool main = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                    list.Add(new Info(mi.szDevice, $"Monitor {number} ({w} × {h}){(main ? ", main" : "")}", hMon));
                }
                return true;
            }, IntPtr.Zero);
            list.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.Ordinal));
            return list;
        }

        // The handle for a saved monitor, or IntPtr.Zero if it's unplugged (then the game's monitor is used)
        public static IntPtr Find(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName)) return IntPtr.Zero;
            foreach (var m in List())
                if (m.DeviceName == deviceName) return m.Handle;
            return IntPtr.Zero;
        }

        private const uint MONITORINFOF_PRIMARY = 1;
        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX info);
    }
}
