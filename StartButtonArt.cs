using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomTaskbar
{
    internal sealed class DecodedStartMedia
    {
        public string CacheKey { get; init; }
        public List<BitmapSource> Frames { get; init; } = new();
        public List<int> DelaysMs { get; init; } = new();
        public bool IsAnimated => Frames.Count > 1;
    }

    /// <summary>
    /// Загрузка и кэширование пользовательской картинки или анимированного GIF для кнопки «Пуск».
    /// Поддерживает полную прозрачность и точные задержки кадров без утечек GDI-дескрипторов.
    /// </summary>
    internal static class StartButtonArt
    {
        private static readonly object _lock = new();
        private static string _cachedKey;
        private static DecodedStartMedia _cachedMedia;

        public static DecodedStartMedia Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            string key;
            try { key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}"; }
            catch { return null; }

            lock (_lock)
            {
                if (string.Equals(_cachedKey, key, StringComparison.Ordinal) && _cachedMedia != null)
                    return _cachedMedia;
            }

            DecodedStartMedia decoded = DecodeCore(path, key);
            if (decoded == null || decoded.Frames.Count == 0) return null;

            lock (_lock)
            {
                _cachedKey = key;
                _cachedMedia = decoded;
            }
            return decoded;
        }

        private static DecodedStartMedia DecodeCore(string path, string key)
        {
            try
            {
                using var img = Image.FromFile(path);
                int count = 1;
                bool animated = false;
                try
                {
                    count = img.GetFrameCount(FrameDimension.Time);
                    animated = count > 1;
                }
                catch { count = 1; }

                int maxFrames = Math.Min(count, 180);
                int[] delays = animated ? ReadFrameDelays(img, count) : new[] { 0 };

                const int maxSide = 320;
                int srcW = Math.Max(1, img.Width), srcH = Math.Max(1, img.Height);
                double k = Math.Min(1.0, (double)maxSide / Math.Max(srcW, srcH));
                int dstW = Math.Max(1, (int)Math.Round(srcW * k));
                int dstH = Math.Max(1, (int)Math.Round(srcH * k));

                var frames = new List<BitmapSource>(maxFrames);
                var frameDelays = new List<int>(maxFrames);

                for (int i = 0; i < maxFrames; i++)
                {
                    if (animated) img.SelectActiveFrame(FrameDimension.Time, i);
                    using var bmp = new Bitmap(dstW, dstH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.Clear(System.Drawing.Color.Transparent);
                        g.DrawImage(img, 0, 0, dstW, dstH);
                    }

                    var rect = new Rectangle(0, 0, dstW, dstH);
                    var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    try
                    {
                        var bs = BitmapSource.Create(dstW, dstH, 96, 96, PixelFormats.Pbgra32, null,
                            data.Scan0, data.Stride * dstH, data.Stride);
                        bs.Freeze();
                        frames.Add(bs);
                    }
                    finally
                    {
                        bmp.UnlockBits(data);
                    }
                    frameDelays.Add(i < delays.Length ? delays[i] : 100);
                }

                return new DecodedStartMedia { CacheKey = key, Frames = frames, DelaysMs = frameDelays };
            }
            catch
            {
                // Резервная загрузка через WPF (например, для WebP)
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelHeight = 256;
                    bi.UriSource = new Uri(path, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();
                    return new DecodedStartMedia
                    {
                        CacheKey = key,
                        Frames = new List<BitmapSource> { bi },
                        DelaysMs = new List<int> { 0 }
                    };
                }
                catch { return null; }
            }
        }

        private static int[] ReadFrameDelays(Image img, int frameCount)
        {
            var res = new int[frameCount];
            for (int i = 0; i < frameCount; i++) res[i] = 100;
            try
            {
                var prop = img.GetPropertyItem(0x5100 /* PropertyTagFrameDelay */);
                if (prop?.Value == null) return res;
                for (int i = 0; i < frameCount && (i * 4 + 3) < prop.Value.Length; i++)
                {
                    int cs = BitConverter.ToInt32(prop.Value, i * 4);
                    res[i] = cs <= 1 ? 100 : Math.Max(20, cs * 10);
                }
            }
            catch { }
            return res;
        }
    }
}
