using System;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace CustomTaskbar
{
    /// <summary>Acrylic blur behind windows, Win11 rounded corners and dark mode.</summary>
    internal static class Backdrop
    {
        private const int ACCENT_DISABLED = 0, ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        /// <summary>Acrylic blur behind a (layered) window, tinted with <paramref name="tint"/>.</summary>
        public static void SetAcrylic(IntPtr hwnd, Color? tint)
        {
            var accent = new Native.AccentPolicy { AccentState = ACCENT_DISABLED };
            if (tint is Color c)
            {
                byte a = Math.Max((byte)1, c.A); // fully transparent tint breaks acrylic
                accent.AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND;
                accent.AccentFlags = 2;
                accent.GradientColor = (a << 24) | (c.B << 16) | (c.G << 8) | c.R; // ABGR
            }
            int size = Marshal.SizeOf(accent);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, p, false);
                var data = new Native.WindowCompositionAttributeData { Attribute = 19 /*WCA_ACCENT_POLICY*/, Data = p, SizeOfData = size };
                Native.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>Windows 11 popup look for a normal (non-layered) window: dark mode, round corners, acrylic.</summary>
        public static void Win11Popup(IntPtr hwnd, bool dark)
        {
            int v = dark ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref v, 4);
            int corner = 2; // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(hwnd, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref corner, 4);
            var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
            int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (acrylic)
            Native.DwmSetWindowAttribute(hwnd, 38 /*DWMWA_SYSTEMBACKDROP_TYPE*/, ref backdrop, 4);
        }

        /// <summary>Clips the window to a rounded rectangle (px), or removes the clip when radius is 0.</summary>
        public static void RoundRegion(IntPtr hwnd, int width, int height, int radiusPx)
        {
            IntPtr rgn = radiusPx > 0
                ? Native.CreateRoundRectRgn(0, 0, width + 1, height + 1, radiusPx * 2, radiusPx * 2)
                : IntPtr.Zero;
            Native.SetWindowRgn(hwnd, rgn, true); // the system owns the region afterwards
        }
    }
}
