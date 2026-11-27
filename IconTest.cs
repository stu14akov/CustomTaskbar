using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomTaskbar
{
    /// <summary>Diagnostics: "CustomTaskbar.exe --icon-test out.png" renders icon variants side by side.</summary>
    internal static class IconTest
    {
        public static void Run(string outFile)
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] sources =
            {
                Path.Combine(user, @"AppData\Local\Discord\Discord.exe"),
                Path.Combine(user, @"AppData\Roaming\Telegram Desktop\Telegram.exe"),
                @"shell:AppsFolder\Microsoft.WindowsStore_8wekyb3d8bbwe!App",
                @"C:\Windows\explorer.exe",
                @"shell:AppsFolder\Microsoft.Windows.Explorer",
                Path.Combine(PinnedImport.PinnedFolder, "File Explorer.lnk"),
            };
            int[] sizes = { 24, 32, 48 };
            const int cell = 40;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x7A, 0x14, 0x12)), null,
                    new Rect(0, 0, cell * sizes.Length * 2, cell * sources.Length));
                for (int r = 0; r < sources.Length; r++)
                    for (int s = 0; s < sizes.Length; s++)
                        for (int mode = 0; mode < 2; mode++)
                        {
                            var img = ShellApps.GetIcon(sources[r], sizes[s], premultiplied: mode == 0);
                            if (img == null) continue;
                            double x = (s * 2 + mode) * cell + 8, y = r * cell + 8;
                            dc.DrawImage(img, new Rect(x, y, 24, 24));
                        }
            }
            var rtb = new RenderTargetBitmap(cell * sizes.Length * 2, cell * sources.Length, 96, 96, PixelFormats.Pbgra32);
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(outFile);
            enc.Save(f);
        }
    }
}
