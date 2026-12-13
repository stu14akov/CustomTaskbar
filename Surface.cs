using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CustomTaskbar
{
    /// <summary>
    /// Background of our flyouts (Start, search, hidden tray icons) derived from the taskbar settings,
    /// so customising the bar customises them too.
    /// </summary>
    internal static class Surface
    {
        public static bool AccentOnStartAndTaskbar() =>
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "ColorPrevalence", 0) is int cp && cp == 1;

        private static Color C(string hex, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return fallback; }
        }

        /// <summary>
        /// acrylic: tint for blur-behind (null = none); brush: drawn on top (null = none);
        /// neutral: use the plain Windows 11 grey acrylic (Auto mode without accent colour).
        /// </summary>
        public static (Color? acrylic, Brush brush, bool neutral) For(Theme t)
        {
            var bar = C(t.Background, Color.FromRgb(0x20, 0x20, 0x20));
            bool transparency = Theme.SystemTransparency();
            switch (t.BackgroundMode)
            {
                case "Solid":
                    // "Цвет" = solid: fully opaque, whatever transparency the bar colour has
                    return (null, new SolidColorBrush(Color.FromRgb(bar.R, bar.G, bar.B)), false);
                case "Acrylic":
                    return (Color.FromArgb(Math.Max(bar.A, (byte)0x99), bar.R, bar.G, bar.B), null, false);
                case "Transparent":
                {
                    // "glass": see-through but blurred behind, with a light tint of the bar colour,
                    // so menus stay readable (pure see-through mixes with desktop icons)
                    byte a = (byte)Math.Clamp(t.FlyoutOpacity * 255, 1, 230);
                    var tint = Color.FromArgb(a, bar.R, bar.G, bar.B);
                    if (t.FlyoutBlur && transparency) return (tint, null, false);
                    return (null, new SolidColorBrush(tint), false);
                }
                case "Gradient":
                {
                    var c2 = C(t.Background2, bar);
                    var g = new LinearGradientBrush(
                        Color.FromArgb(Math.Max(bar.A, (byte)0xCC), bar.R, bar.G, bar.B),
                        Color.FromArgb(Math.Max(c2.A, (byte)0xCC), c2.R, c2.G, c2.B), t.GradientAngle + 90);
                    return (Color.FromArgb(1, 0, 0, 0), g, false);
                }
                case "Image":
                {
                    var brush = ImageBrush(t);
                    if (brush == null) return (null, new SolidColorBrush(Color.FromRgb(bar.R, bar.G, bar.B)), false);
                    // dim layer so text stays readable
                    var group = new DrawingBrush(new DrawingGroup
                    {
                        Children =
                        {
                            new GeometryDrawing(new SolidColorBrush(Color.FromRgb(bar.R, bar.G, bar.B)), null, new RectangleGeometry(new Rect(0, 0, 1, 1))),
                            new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(0, 0, 1, 1))),
                            new GeometryDrawing(new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(t.ImageDim + 0.2, 0, 0.9) * 255), 0, 0, 0)), null, new RectangleGeometry(new Rect(0, 0, 1, 1)))
                        }
                    }) { Stretch = Stretch.Fill };
                    return (null, group, false);
                }
                default: // Auto: exactly like Windows
                    if (!AccentOnStartAndTaskbar()) return (null, null, true);
                    return transparency
                        ? (Color.FromArgb(0xD9, bar.R, bar.G, bar.B), null, false)
                        : (null, new SolidColorBrush(Color.FromRgb(bar.R, bar.G, bar.B)), false);
            }
        }

        private static Brush ImageBrush(Theme t)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(t.BackgroundImage) || !File.Exists(t.BackgroundImage)) return null;
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.UriSource = new Uri(t.BackgroundImage);
                img.EndInit();
                img.Freeze();
                return new ImageBrush(img) { Stretch = Stretch.UniformToFill, Opacity = Math.Clamp(t.ImageOpacity, 0, 1) };
            }
            catch { return null; }
        }

        /// <summary>Text / hover / accent colours from the taskbar settings.</summary>
        public static (Color text, Color text2, Color hover, Color accent) Colors(Theme t)
        {
            var fg = C(t.Foreground, System.Windows.Media.Colors.White);
            var hover = C(t.HoverBackground, Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            var accent = C(t.UseSystemAccent ? Theme.SystemIndicator(t.LightTheme) : t.Accent, System.Windows.Media.Colors.DodgerBlue);
            return (fg, Color.FromArgb(0xB8, fg.R, fg.G, fg.B), hover, accent);
        }

        public static Color ParseColor(string hex, Color fallback) => C(hex, fallback);

        public static Color ContrastOn(Color bg)
        {
            double luma = 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B;
            return luma > 165 ? Color.FromRgb(0x12, 0x12, 0x12) : System.Windows.Media.Colors.White;
        }

        public static Color ThemeBorder(Theme t, byte minAlpha = 0)
        {
            var fg = C(t.Foreground, System.Windows.Media.Colors.White);
            var fallback = Color.FromArgb(0x28, fg.R, fg.G, fg.B);
            var bc = C(t.BorderColor, fallback);
            if (bc.A == 0) bc = fallback;
            return bc.A < minAlpha ? Color.FromArgb(minAlpha, bc.R, bc.G, bc.B) : bc;
        }

        /// <summary>Цвета обводок и состояний для карточек окон в предпросмотре и попапах по активной теме.</summary>
        public static (Color cardBorder, Color activeBorder, Color hoverBg, Color activeBg) CardStyles(Theme t)
        {
            var (fg, _, hover, accent) = Colors(t);
            var activeBg = C(t.ActiveBackground, Color.FromArgb(0x22, accent.R, accent.G, accent.B));
            var rawBorder = C(t.BorderColor, Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            bool isNeutralDefaultBorder = rawBorder.A < 0x38 && Math.Abs(rawBorder.R - rawBorder.G) < 8 && Math.Abs(rawBorder.G - rawBorder.B) < 8;
            Color cardBorder = isNeutralDefaultBorder
                ? Color.FromArgb(0x78, accent.R, accent.G, accent.B)
                : Color.FromArgb(Math.Max(rawBorder.A, (byte)0x8C), rawBorder.R, rawBorder.G, rawBorder.B);
            Color activeBorder = Color.FromArgb(0xFF, accent.R, accent.G, accent.B);
            return (cardBorder, activeBorder, hover, activeBg);
        }

        public static double PopupRadius(Theme t) => t.ButtonStyle switch
        {
            "Classic" => 0,
            "Island" => Math.Clamp(t.CornerRadius > 0 ? t.CornerRadius : 16, 10, 22),
            _ => t.CornerRadius > 4 ? Math.Clamp(t.CornerRadius, 8, 18) : 10
        };

        /// <summary>Применяет к всплывающему окну панели фон, блюр/акрил, рамку и углы в точности из активной темы.</summary>
        public static Color ApplyPopupSurface(Window win, IntPtr hwnd, Border hostBorder, Theme t, bool ensureReadable = true)
        {
            bool dark = !t.LightTheme;
            bool transparency = Theme.SystemTransparency();
            var bar = C(t.Background, dark ? Color.FromRgb(0x1E, 0x1E, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3));
            var (acrylicTint, brush, neutral) = For(t);

            Color solidBase = bar.A < 0xD0 ? Color.FromArgb(0xEC, bar.R, bar.G, bar.B) : bar;
            if (neutral)
                solidBase = dark ? Color.FromArgb(0xEB, 0x22, 0x22, 0x25) : Color.FromArgb(0xF0, 0xF5, 0xF5, 0xF5);

            if (hostBorder != null)
            {
                double rad = PopupRadius(t);
                hostBorder.CornerRadius = new CornerRadius(rad);
                hostBorder.BorderThickness = new Thickness(1);
                hostBorder.BorderBrush = new SolidColorBrush(ThemeBorder(t, minAlpha: 0x36));
            }
            try { if (!string.IsNullOrWhiteSpace(t.FontFamily)) win.FontFamily = new FontFamily(t.FontFamily + ", Segoe UI Variable Text, Segoe UI"); } catch { }

            if (hwnd != IntPtr.Zero)
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
                win.Background = Brushes.Transparent;
                int v = dark ? 1 : 0;
                Native.DwmSetWindowAttribute(hwnd, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref v, 4);
                Native.ApplyCaptureExclusion(hwnd, t.ExcludeFromCapture);

                if (!neutral)
                {
                    var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
                    int none = 1;
                    Native.DwmSetWindowAttribute(hwnd, 38, ref none, 4);

                    Color? effectiveTint = acrylicTint;
                    if (ensureReadable && effectiveTint is Color et && brush == null && et.A < 0xB8)
                        effectiveTint = Color.FromArgb(0xCC, et.R, et.G, et.B);

                    Backdrop.SetAcrylic(hwnd, transparency ? effectiveTint : null);
                    if (hostBorder != null)
                    {
                        if (brush != null) hostBorder.Background = brush;
                        else if (!transparency && effectiveTint is Color ec) hostBorder.Background = new SolidColorBrush(Color.FromRgb(ec.R, ec.G, ec.B));
                        else if (ensureReadable) hostBorder.Background = new SolidColorBrush(Color.FromArgb(0x38, bar.R, bar.G, bar.B));
                        else hostBorder.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                    }
                }
                else if (Environment.OSVersion.Version.Build >= 22621 && transparency)
                {
                    Backdrop.SetAcrylic(hwnd, null);
                    Backdrop.Win11Popup(hwnd, dark);
                    if (hostBorder != null) hostBorder.Background = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x40 : (byte)0x55, solidBase.R, solidBase.G, solidBase.B));
                }
                else
                {
                    Backdrop.SetAcrylic(hwnd, null);
                    if (hostBorder != null) hostBorder.Background = new SolidColorBrush(Color.FromRgb(solidBase.R, solidBase.G, solidBase.B));
                }

                int corner = t.ButtonStyle is "Island" or "Classic" ? 1 /*DONOTROUND*/ : 2 /*ROUND*/;
                Native.DwmSetWindowAttribute(hwnd, 33, ref corner, 4);
            }
            else if (hostBorder != null)
            {
                hostBorder.Background = brush ?? new SolidColorBrush(solidBase);
            }
            return solidBase;
        }

        public static void ApplyOuterClip(IntPtr hwnd, Theme t, int widthPx, int heightPx)
        {
            if (hwnd == IntPtr.Zero || widthPx <= 0 || heightPx <= 0) return;
            double scale = Native.GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0) scale = 1;
            if (t.ButtonStyle == "Island")
                Backdrop.RoundRegion(hwnd, widthPx, heightPx, (int)Math.Round(PopupRadius(t) * scale));
            else if (t.ButtonStyle == "Classic")
                Backdrop.RoundRegion(hwnd, widthPx, heightPx, 0);
            else
                Native.SetWindowRgn(hwnd, IntPtr.Zero, true);
        }
    }
}
