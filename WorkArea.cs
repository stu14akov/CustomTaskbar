using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinScreen = System.Windows.Forms.Screen;

namespace CustomTaskbar
{
    /// <summary>
    /// Reserves space for our bar on each monitor (SPI_SETWORKAREA applies to the monitor that
    /// contains the rectangle). No AppBar registration: Explorer's hidden taskbar still holds its
    /// own, so a second one would be stacked above it and leave a double gap.
    /// The primary monitor is given back by Explorer itself (see SystemTaskbar.Restore); for the
    /// other monitors we remember what was reserved before and put it back, also from the
    /// watchdog process, hence the file.
    /// </summary>
    internal static class WorkArea
    {
        private static readonly string StateFile = Path.Combine(Path.GetTempPath(), "CustomTaskbar.workareas");

        public static void Set(WinScreen screen, Native.RECT wanted)
        {
            if (screen == null) return;
            var bounds = screen.Bounds;
            var center = new Native.POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 };
            IntPtr monitor = Native.MonitorFromPoint(center, Native.MONITOR_DEFAULTTONEAREST);
            var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref info)) return;
            var cur = info.rcWork;
            if (cur.Left == wanted.Left && cur.Top == wanted.Top && cur.Right == wanted.Right && cur.Bottom == wanted.Bottom) return;
            if (!screen.Primary) Remember(screen.DeviceName, info.rcMonitor, cur);
            // Флаг 0 обновляет рабочую область мгновенно (~1 мс) без синхронного SPIF_SENDCHANGE
            // (который вешал UI на NtUserSystemParametersInfo) и без асинхронного WM_SETTINGCHANGE
            // (на который скрытый Explorer тут же сбрасывал WorkArea обратно к высоте своей панели).
            Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref wanted, 0);
        }

        /// <summary>Margins (not absolute coordinates), so a changed resolution doesn't matter.</summary>
        private static void Remember(string device, Native.RECT full, Native.RECT work)
        {
            try
            {
                var lines = File.Exists(StateFile) ? File.ReadAllLines(StateFile).ToList() : new List<string>();
                if (lines.Any(l => l.StartsWith(device + "|", StringComparison.OrdinalIgnoreCase))) return;
                lines.Add($"{device}|{work.Left - full.Left}|{work.Top - full.Top}|{full.Right - work.Right}|{full.Bottom - work.Bottom}");
                File.WriteAllLines(StateFile, lines);
            }
            catch (Exception ex) { App.Log("work area save: " + ex.Message); }
        }

        public static void RestoreSecondary()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                var screens = WinScreen.AllScreens;
                foreach (var line in File.ReadAllLines(StateFile))
                {
                    var p = line.Split('|');
                    if (p.Length != 5) continue;
                    var screen = screens.FirstOrDefault(s => string.Equals(s.DeviceName, p[0], StringComparison.OrdinalIgnoreCase));
                    if (screen == null || screen.Primary) continue;
                    var b = screen.Bounds;
                    var area = new Native.RECT
                    {
                        Left = b.Left + int.Parse(p[1]),
                        Top = b.Top + int.Parse(p[2]),
                        Right = b.Right - int.Parse(p[3]),
                        Bottom = b.Bottom - int.Parse(p[4])
                    };
                    Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref area, 0);
                }
                File.Delete(StateFile);
            }
            catch (Exception ex) { App.Log("work area restore: " + ex.Message); }
        }
    }
}
