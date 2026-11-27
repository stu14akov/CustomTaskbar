using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace CustomTaskbar
{
    /// <summary>Hides the Windows taskbar while the app runs and always puts it back.</summary>
    internal static class SystemTaskbar
    {
        // Older builds switched the taskbar to auto-hide and stored the original state here.
        private static readonly string StateFile = Path.Combine(Path.GetTempPath(), "CustomTaskbar.state");
        private static bool _hidden;

        /// <summary>
        /// Explorer's own taskbar. Our tray service also creates a "Shell_TrayWnd"
        /// (that's how apps' tray icons reach us), so skip windows of our process.
        /// </summary>
        public static IntPtr ExplorerTray()
        {
            uint self = (uint)Environment.ProcessId;
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != self) return h;
            }
            return IntPtr.Zero;
        }

        private static IEnumerable<IntPtr> Bars()
        {
            IntPtr main = ExplorerTray();
            if (main != IntPtr.Zero) yield return main;
            IntPtr sec = IntPtr.Zero;
            while ((sec = Native.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                yield return sec;
        }

        /// <summary>Height of the Windows taskbar in DIPs (as Windows draws it), or 0.</summary>
        public static double HeightDip()
        {
            IntPtr tray = ExplorerTray();
            if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var r)) return 0;
            double scale = Native.GetDpiForWindow(tray) / 96.0;
            if (scale <= 0) scale = 1;
            return Math.Round((r.Bottom - r.Top) / scale);
        }

        public static void Hide()
        {
            RestoreLegacyAutoHide();
            foreach (var bar in Bars())
                if (Native.IsWindowVisible(bar))
                    Native.ShowWindow(bar, Native.SW_HIDE);
            _hidden = true;
        }

        /// <summary>Re-applies hiding (Explorer sometimes shows the taskbar again).</summary>
        public static void EnsureHidden()
        {
            if (_hidden) Hide();
        }

        public static void Restore()
        {
            RestoreLegacyAutoHide();
            WorkArea.RestoreSecondary();
            // Show it AND put it back on top: after being hidden it can end up under app windows
            // ("visible", but covered — looked like the taskbar vanished).
            foreach (var bar in Bars())
            {
                Native.ShowWindow(bar, Native.SW_SHOWNA);
                Native.SetWindowPos(bar, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    0x1 /*NOSIZE*/ | 0x2 /*NOMOVE*/ | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            }
            _hidden = false;

            // Don't set the work area ourselves (that confused Explorer: its taskbar then stayed
            // above full-screen video). Re-applying Explorer's own state makes it recalculate
            // its position, the work area and full-screen handling the normal way.
            IntPtr tray = ExplorerTray();
            if (tray != IntPtr.Zero)
            {
                var d = new Native.APPBARDATA { cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(), hWnd = tray };
                int state = (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
                d.lParam = (IntPtr)state;
                Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
            }
        }

        private static void RestoreLegacyAutoHide()
        {
            if (!File.Exists(StateFile)) return;
            try
            {
                if (int.TryParse(File.ReadAllText(StateFile), out int state))
                {
                    var d = new Native.APPBARDATA
                    {
                        cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(),
                        hWnd = ExplorerTray(),
                        lParam = (IntPtr)state
                    };
                    Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
                }
                File.Delete(StateFile);
            }
            catch { }
        }
    }
}

