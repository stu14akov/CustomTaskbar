using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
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
        private static readonly Dictionary<string, Native.RECT> _lastApplied = new(StringComparer.OrdinalIgnoreCase);

        public static void Set(WinScreen screen, Native.RECT wanted)
        {
            if (screen == null) return;
            var bounds = screen.Bounds;
            var center = new Native.POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 };
            IntPtr monitor = Native.MonitorFromPoint(center, Native.MONITOR_DEFAULTTONEAREST);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref info)) return;
            var cur = info.rcWork;
            if (cur.Left == wanted.Left && cur.Top == wanted.Top && cur.Right == wanted.Right && cur.Bottom == wanted.Bottom) return;
            if (!screen.Primary) Remember(screen.DeviceName, info.rcMonitor, cur);

            bool adjustMaximized = false;
            lock (_lastApplied)
            {
                if (_lastApplied.TryGetValue(screen.DeviceName, out var prev))
                {
                    adjustMaximized = prev.Left != wanted.Left || prev.Top != wanted.Top
                        || prev.Right != wanted.Right || prev.Bottom != wanted.Bottom;
                }
                _lastApplied[screen.DeviceName] = wanted;
            }

            // Флаг 0 обновляет рабочую область мгновенно (~1 мс) без SPIF_SENDCHANGE,
            // чтобы не вешать UI/старт, не провоцировать сброс со стороны Explorer и не вызывать мерцания DWM.
            Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref wanted, 0);

            // Если пользователь сменил край/высоту панели — мягко подгоняем уже развёрнутые окна без SPIF_SENDCHANGE.
            if (adjustMaximized)
            {
                var monBounds = bounds;
                var wCopy = wanted;
                _ = Task.Run(() => AdjustMaximizedWindows(monBounds, wCopy));
            }
        }

        private static void AdjustMaximizedWindows(System.Drawing.Rectangle monBounds, Native.RECT wanted)
        {
            try
            {
                var clsSb = new StringBuilder(128);
                int w = wanted.Right - wanted.Left;
                int h = wanted.Bottom - wanted.Top;
                if (w <= 0 || h <= 0) return;

                Native.EnumWindows((hwnd, _) =>
                {
                    if (WindowTracker.Ignored.Contains(hwnd)) return true;
                    if (!Native.IsWindowVisible(hwnd) || !Native.IsZoomed(hwnd) || Native.IsIconic(hwnd) || Native.IsCloaked(hwnd))
                        return true;
                    clsSb.Clear();
                    Native.GetClassName(hwnd, clsSb, clsSb.Capacity);
                    string cls = clsSb.ToString();
                    if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW")
                        return true;
                    if (!Native.GetWindowRect(hwnd, out var wr)) return true;
                    int cx = wr.Left + (wr.Right - wr.Left) / 2;
                    int cy = wr.Top + (wr.Bottom - wr.Top) / 2;
                    if (!monBounds.Contains(cx, cy)) return true;

                    int bx = 0, by = 0, br = 0, bb = 0;
                    if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT er, Marshal.SizeOf<Native.RECT>()) == 0)
                    {
                        bx = Math.Clamp(er.Left - wr.Left, 0, 16);
                        by = Math.Clamp(er.Top - wr.Top, 0, 16);
                        br = Math.Clamp(wr.Right - er.Right, 0, 16);
                        bb = Math.Clamp(wr.Bottom - er.Bottom, 0, 16);
                    }
                    Native.SetWindowPos(hwnd, IntPtr.Zero, wanted.Left - bx, wanted.Top - by,
                        w + bx + br, h + by + bb,
                        Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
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
                var remaining = new List<string>();
                foreach (var line in File.ReadAllLines(StateFile))
                {
                    var p = line.Split('|');
                    if (p.Length != 5) continue;
                    if (!int.TryParse(p[1], out int ml) || !int.TryParse(p[2], out int mt)
                        || !int.TryParse(p[3], out int mr) || !int.TryParse(p[4], out int mb))
                        continue;
                    var screen = screens.FirstOrDefault(s => string.Equals(s.DeviceName, p[0], StringComparison.OrdinalIgnoreCase));
                    if (screen == null) { remaining.Add(line); continue; }
                    if (screen.Primary) continue;
                    var b = screen.Bounds;
                    var area = new Native.RECT
                    {
                        Left = b.Left + ml,
                        Top = b.Top + mt,
                        Right = b.Right - mr,
                        Bottom = b.Bottom - mb
                    };
                    Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref area, Native.SPIF_SENDCHANGE);
                }
                if (remaining.Count == 0) File.Delete(StateFile);
                else File.WriteAllLines(StateFile, remaining);
            }
            catch (Exception ex) { App.Log("work area restore: " + ex.Message); }
        }
    }
}
