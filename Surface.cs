using System;
using System.IO;
using System.Windows;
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
            var accent = C(t.UseSystemAccent ? Theme.SystemAccent() : t.Accent, System.Windows.Media.Colors.DodgerBlue);
            return (fg, Color.FromArgb(0xB8, fg.R, fg.G, fg.B), hover, accent);
        }
    }
}
