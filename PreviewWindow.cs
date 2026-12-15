using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;

namespace CustomTaskbar
{
    /// <summary>Кэш последних снимков окон (через PrintWindow), чтобы превью работало для свёрнутых, cloaked и нестандартных окон.</summary>
    internal static class WindowPreviewCache
    {
        private class Entry
        {
            public BitmapSource Image;
            public int Width, Height;
            public DateTime CapturedAt;
        }

        private static readonly Dictionary<IntPtr, Entry> _cache = new();
        private static readonly uint _selfPid = (uint)Environment.ProcessId;
        private static int _workerBusy;
        private static IntPtr _pendingHwnd;

        private static readonly string[] BlockedClasses =
        {
            "UnrealWindow", "LaunchUnrealUWindowsClient", "UnityWndClass", "SDL_app",
            "GLFW30", "Valve001", "RiotWindowClass", "grcWindow", "Frostbite",
            "CryENGINE", "Direct3DWindowClass", "Respawn001", "EasyAntiCheat", "EOS"
        };

        private static bool IsSafeForPrintWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h) || !Native.IsWindowVisible(h)
                || Native.IsIconic(h) || Native.IsCloaked(h) || Native.IsHungAppWindow(h))
                return false;

            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0 || pid == _selfPid) return false;

            long style = Native.GetWindowLongPtr(h, Native.GWL_STYLE).ToInt64();
            if ((style & (Native.WS_CAPTION | Native.WS_THICKFRAME)) == 0)
                return false;

            if (!Native.GetWindowRect(h, out var r)) return false;
            var mon = System.Windows.Forms.Screen.FromHandle(h).Bounds;
            if ((r.Right - r.Left) >= mon.Width && (r.Bottom - r.Top) >= mon.Height)
                return false;

            var sb = new StringBuilder(128);
            if (Native.GetClassName(h, sb, sb.Capacity) <= 0) return false;
            string cls = sb.ToString();
            if (string.IsNullOrWhiteSpace(cls)) return false;

            foreach (var blocked in BlockedClasses)
            {
                if (cls.Contains(blocked, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        public static bool TryGet(IntPtr h, out BitmapSource img, out int w, out int hgt)
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(h, out var e) && e.Image != null)
                {
                    img = e.Image; w = e.Width; hgt = e.Height;
                    return true;
                }
            }
            img = null; w = 0; hgt = 0;
            return false;
        }

        /// <summary>
        /// Асинхронно ставит снимок окна в очередь на фоновый поток.
        /// Никогда не блокирует UI-поток вызовом PrintWindow (который может зависнуть на занятых окнах или своём процессе).
        /// </summary>
        public static void QueueCapture(IntPtr h, int minAgeMs = 8000)
        {
            if (!IsSafeForPrintWindow(h))
                return;

            lock (_cache)
            {
                if (_cache.TryGetValue(h, out var existing) && (DateTime.Now - existing.CapturedAt).TotalMilliseconds < minAgeMs)
                    return;
            }

            System.Threading.Volatile.Write(ref _pendingHwnd, h);
            if (System.Threading.Interlocked.CompareExchange(ref _workerBusy, 1, 0) != 0)
                return;

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        IntPtr next = System.Threading.Interlocked.Exchange(ref _pendingHwnd, IntPtr.Zero);
                        if (next == IntPtr.Zero) break;
                        if (IsSafeForPrintWindow(next))
                        {
                            CaptureLive(next);
                        }
                    }
                }
                finally
                {
                    System.Threading.Volatile.Write(ref _workerBusy, 0);
                    if (System.Threading.Volatile.Read(ref _pendingHwnd) != IntPtr.Zero &&
                        System.Threading.Interlocked.CompareExchange(ref _workerBusy, 1, 0) == 0)
                    {
                        // Если окно пришло ровно на границе выхода — подхватываем разово.
                        IntPtr last = System.Threading.Interlocked.Exchange(ref _pendingHwnd, IntPtr.Zero);
                        try { if (last != IntPtr.Zero && IsSafeForPrintWindow(last)) CaptureLive(last); }
                        finally { System.Threading.Volatile.Write(ref _workerBusy, 0); }
                    }
                }
            });
        }

        public static BitmapSource CaptureLive(IntPtr h)
        {
            if (!IsSafeForPrintWindow(h))
                return null;
            if (!Native.GetWindowRect(h, out var r)) return null;
            int w = r.Right - r.Left, hgt = r.Bottom - r.Top;
            if (w <= 16 || hgt <= 16 || w > 4096 || hgt > 4096) return null;

            try
            {
                using var bmp = new Bitmap(w, hgt, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                bool ok;
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        ok = Native.PrintWindow(h, hdc, Native.PW_RENDERFULLCONTENT);
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
                if (!ok) return null;

                if (!HasVisibleContent(bmp)) return null;

                // Сжимаем сохранённый снимок до разумного размера, чтобы не тратить лишнюю память.
                const int maxCapW = 520;
                Bitmap target = bmp;
                Bitmap scaled = null;
                if (w > maxCapW)
                {
                    int nw = maxCapW;
                    int nh = Math.Max(1, (int)Math.Round(hgt * (maxCapW / (double)w)));
                    scaled = new Bitmap(nw, nh, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    using (var sg = Graphics.FromImage(scaled))
                    {
                        sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        sg.DrawImage(bmp, 0, 0, nw, nh);
                    }
                    target = scaled;
                }

                try
                {
                    BitmapSource src = ToBitmapSource(target);
                    if (src == null) return null;
                    lock (_cache)
                    {
                        Cleanup();
                        _cache[h] = new Entry { Image = src, Width = w, Height = hgt, CapturedAt = DateTime.Now };
                    }
                    return src;
                }
                finally { scaled?.Dispose(); }
            }
            catch { return null; }
        }

        private static bool HasVisibleContent(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                int stride = data.Stride;
                int stepX = Math.Max(1, bmp.Width / 20);
                int stepY = Math.Max(1, bmp.Height / 20);
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    IntPtr row = data.Scan0 + y * stride;
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        int rgb = Marshal.ReadInt32(row, x * 4) & 0x00FFFFFF;
                        if (rgb != 0) return true;
                    }
                }
                return false;
            }
            finally { bmp.UnlockBits(data); }
        }

        private static BitmapSource ToBitmapSource(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                var src = BitmapSource.Create(
                    bmp.Width, bmp.Height, 96, 96,
                    PixelFormats.Bgr32, null,
                    data.Scan0, data.Stride * bmp.Height, data.Stride);
                src.Freeze();
                return src;
            }
            finally { bmp.UnlockBits(data); }
        }

        private static void Cleanup()
        {
            if (_cache.Count < 15) return;
            foreach (var k in _cache.Keys.Where(h => !Native.IsWindow(h)).ToList())
                _cache.Remove(k);
            if (_cache.Count > 40)
            {
                foreach (var k in _cache.OrderBy(kv => kv.Value.CapturedAt).Take(_cache.Count - 25).Select(kv => kv.Key).ToList())
                    _cache.Remove(k);
            }
        }
    }

    /// <summary>Windows 11 style live previews of all windows of an app; hovering one "peeks" it full screen.</summary>
    public class PreviewWindow : Window
    {
        // Sizes measured from the Windows 11 preview (single window ≈ 258 px wide, thumbnail ≈ 240 px).
        private const double ThumbH = 136, MinW = 140, MaxW = 244, HeaderH = 30, CardPad = 5, Outer = 4;

        private IntPtr _hwnd;
        private readonly Grid _root = new();
        private readonly Border _outerBorder = new() { BorderThickness = new Thickness(1) };
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(Outer) };
        private readonly List<(IntPtr thumb, FrameworkElement body, Native.SIZE size)> _thumbs = new();
        private readonly DispatcherTimer _peekTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
        private DateTime _animStart;
        private int _finalX, _finalY, _animDirX, _animDirY;
        private IntPtr _peekTarget;
        private bool _peeking, _dark = true;
        private double _lastScale = 1, _cardRadius = 6;
        private byte _lastThumbOpacity = 255;
        private Theme _theme = new();
        private Brush _fg = Brushes.White;
        private Brush _hover = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
        private Brush _activeBg = new SolidColorBrush(Color.FromArgb(0x20, 0x60, 0xCD, 0xFF));
        private Brush _cardBorderBrush = new SolidColorBrush(Color.FromArgb(0x78, 0x60, 0xCD, 0xFF));

        public bool PeekEnabled { get; set; } = true;
        /// <summary>Window kept visible during the peek (our bar; this preview is owned by it).</summary>
        public IntPtr PeekExclude { get; set; }
        public PeekOverlay Overlay { get; set; }
        public bool Animations { get; set; } = true;
        public string PreviewStyle { get; set; } = "Default";
        public Brush AccentBrush { get; set; } = Brushes.DodgerBlue;
        public TaskItem Item { get; private set; }
        public event Action<IntPtr> WindowClicked;
        public event Action<IntPtr> WindowCloseClicked;

        public PreviewWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 12;
            _outerBorder.Child = _row;
            _root.Children.Add(_outerBorder);
            Content = _root;

            _peekTimer.Tick += (_, _) => { _peekTimer.Stop(); StartPeek(_peekTarget); };
            _animTimer.Tick += (_, _) => AnimateStep();
            _row.SizeChanged += (_, _) =>
            {
                if (IsVisible && _thumbs.Count > 0)
                    UpdateThumbs(_lastScale, _lastThumbOpacity);
            };

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
            };
            new WindowInteropHelper(this).EnsureHandle();
            Closed += (_, _) => { _peekTimer.Stop(); _animTimer.Stop(); EndPeek(); ReleaseThumbs(); };
        }

        private void ApplyBackdrop()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            Surface.ApplyPopupSurface(this, _hwnd, _outerBorder, _theme, ensureReadable: false);
        }

        public void ApplyTheme(Theme t, Brush accentBrush, Brush fgBrush)
        {
            _theme = t ?? new Theme();
            _dark = !_theme.LightTheme;
            _fg = fgBrush ?? new SolidColorBrush(_dark ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A));
            var (cardBorder, activeBorder, hoverBg, activeBg) = Surface.CardStyles(_theme);
            _cardBorderBrush = new SolidColorBrush(cardBorder);
            _hover = new SolidColorBrush(hoverBg);
            _activeBg = new SolidColorBrush(activeBg);
            AccentBrush = accentBrush ?? new SolidColorBrush(activeBorder);
            _cardRadius = _theme.ButtonStyle switch { "Classic" => 0, "Island" => 10, _ => 6 };
            ApplyBackdrop();
        }

        public void ApplyColors(bool dark, Brush fg)
        {
            _fg = fg;
            _dark = dark;
            _hover = new SolidColorBrush(dark ? Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0C, 0, 0, 0));
            if (_hwnd != IntPtr.Zero) ApplyBackdrop();
        }

        private FrameworkElement BuildCard(IntPtr h, string fallbackTitle, ImageSource icon, double bodyW, bool hasLiveThumb, BitmapSource fallbackImage, bool minimized)
        {
            string winTitle = Native.GetTitle(h);
            if (string.IsNullOrWhiteSpace(winTitle)) winTitle = fallbackTitle ?? "";

            var appIcon = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(2, 0, 8, 0) };
            RenderOptions.SetBitmapScalingMode(appIcon, BitmapScalingMode.HighQuality);
            var title = new TextBlock
            {
                Text = winTitle, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = winTitle
            };

            // Close button: appears on hover, turns red (like Windows).
            var x = new TextBlock
            {
                Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 10,
                Foreground = _fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var close = new Border
            {
                Width = 28, Height = 26, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
                Child = x, Visibility = Visibility.Hidden, ToolTip = Lang.Get("Preview_Close")
            };
            close.MouseEnter += (_, _) => { close.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)); x.Foreground = Brushes.White; };
            close.MouseLeave += (_, _) => { close.Background = Brushes.Transparent; x.Foreground = _fg; };
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; WindowCloseClicked?.Invoke(h); };

            var header = new DockPanel { Height = HeaderH };
            DockPanel.SetDock(close, Dock.Right);
            DockPanel.SetDock(appIcon, Dock.Left);
            header.Children.Add(close);
            header.Children.Add(appIcon);
            header.Children.Add(title);

            var body = new Grid { Width = bodyW, Height = EffectiveThumbH(), Margin = new Thickness(0, 2, 0, 0), ClipToBounds = true };
            if (!hasLiveThumb)
            {
                if (fallbackImage != null)
                {
                    var img = new Image
                    {
                        Source = fallbackImage, Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    body.Children.Add(img);
                    if (minimized)
                    {
                        body.Children.Add(new Border
                        {
                            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x18, 0x18, 0x18)),
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 2, 6, 2),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(4),
                            Child = new TextBlock { Text = Lang.Get("Preview_Minimized"), FontSize = 10, Foreground = Brushes.White }
                        });
                    }
                }
                else
                {
                    // Стильная карточка-заглушка, если окно было свёрнуто заранее или недоступно для захвата.
                    var placeholderBg = new Border
                    {
                        CornerRadius = new CornerRadius(Math.Max(0, _cardRadius - 2)),
                        Background = _hover
                    };
                    var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var bigIcon = new Image { Source = icon, Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(bigIcon, BitmapScalingMode.HighQuality);
                    stack.Children.Add(bigIcon);
                    if (minimized)
                    {
                        stack.Children.Add(new TextBlock
                        {
                            Text = Lang.Get("Preview_Minimized"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0),
                            Foreground = _fg, Opacity = 0.72, HorizontalAlignment = HorizontalAlignment.Center
                        });
                    }
                    placeholderBg.Child = stack;
                    body.Children.Add(placeholderBg);
                }
            }

            var panel = new DockPanel { Width = bodyW }; // title gets trimmed, card = thumbnail width
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            var toolbar = BuildToolbar(h);
            if (toolbar != null) { DockPanel.SetDock(toolbar, Dock.Bottom); panel.Children.Add(toolbar); }
            panel.Children.Add(body);

            bool isFg = h == Native.GetForegroundWindow();
            Brush baseBorder = isFg ? AccentBrush : _cardBorderBrush;
            Brush baseBg = isFg ? _activeBg : Brushes.Transparent;
            var card = new Border
            {
                Child = panel, Padding = new Thickness(CardPad), CornerRadius = new CornerRadius(_cardRadius),
                Background = baseBg, Margin = new Thickness(1), Tag = body,
                BorderBrush = baseBorder,
                BorderThickness = new Thickness(isFg ? 1.5 : 1)
            };
            card.MouseEnter += (_, _) =>
            {
                card.Background = _hover;
                card.BorderBrush = AccentBrush;
                close.Visibility = Visibility.Visible;
            };
            card.MouseLeave += (_, _) =>
            {
                card.Background = baseBg;
                card.BorderBrush = baseBorder;
                close.Visibility = Visibility.Hidden;
            };
            // "Show window full screen" only while resting on the picture itself — not on the edge,
            // the title or the app's buttons (like Windows).
            body.Background = Brushes.Transparent;
            body.MouseEnter += (_, _) => { if (PeekEnabled) { _peekTarget = h; _peekTimer.Stop(); _peekTimer.Start(); } };
            body.MouseLeave += (_, _) => { _peekTimer.Stop(); EndPeek(); };
            card.MouseUp += (_, e) =>
            {
                if (e.Handled) return;
                if (e.ChangedButton == MouseButton.Left) WindowClicked?.Invoke(h);
                else if (e.ChangedButton == MouseButton.Middle) WindowCloseClicked?.Invoke(h);
            };
            return card;
        }

        public event Action<IntPtr, ThumbButton> ThumbClicked;

        /// <summary>The app's own buttons under its preview (Discord mic/camera, players...), Windows 11 style.</summary>
        private FrameworkElement BuildToolbar(IntPtr h)
        {
            var buttons = ThumbButtons.For(h);
            if (buttons.Count == 0) return null;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var normal = new SolidColorBrush(_dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0, 0, 0));
            var hover = new SolidColorBrush(_dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0));
            foreach (var b in buttons)
            {
                var img = new Image { Source = b.Icon, Width = 16, Height = 16 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var bg = b.NoBackground ? Brushes.Transparent : normal;
                var cell = new Border
                {
                    Width = 40, Height = 32, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(4),
                    Background = bg, Child = img, ToolTip = string.IsNullOrEmpty(b.Tip) ? null : b.Tip,
                    Opacity = b.Disabled ? 0.4 : 1
                };
                if (!b.Disabled && !b.NonInteractive)
                {
                    cell.MouseEnter += (_, _) => cell.Background = hover;
                    cell.MouseLeave += (_, _) => cell.Background = bg;
                    cell.MouseLeftButtonDown += (_, e) => { e.Handled = true; cell.Opacity = 0.7; };
                    cell.MouseLeftButtonUp += (_, e) => { e.Handled = true; cell.Opacity = 1; ThumbClicked?.Invoke(h, b); };
                    cell.MouseUp += (_, e) => e.Handled = true; // don't activate the window under it
                }
                row.Children.Add(cell);
            }
            return row;
        }

        private static bool TryRegisterLiveThumb(IntPtr destHwnd, IntPtr srcHwnd, out IntPtr thumb, out Native.SIZE size)
        {
            thumb = IntPtr.Zero;
            size = new Native.SIZE();
            if (destHwnd == IntPtr.Zero || srcHwnd == IntPtr.Zero || !Native.IsWindow(srcHwnd)
                || Native.IsIconic(srcHwnd) || Native.IsCloaked(srcHwnd))
                return false;

            if (Native.DwmRegisterThumbnail(destHwnd, srcHwnd, out thumb) == 0 && thumb != IntPtr.Zero)
            {
                if (Native.DwmQueryThumbnailSourceSize(thumb, out size) == 0 && size.cx > 0 && size.cy > 0)
                    return true;
                Native.DwmUnregisterThumbnail(thumb);
                thumb = IntPtr.Zero;
            }

            // Для некоторых UWP-окон (ApplicationFrameWindow) DWM-миниатюра может жить на дочернем CoreWindow.
            IntPtr core = Native.FindWindowEx(srcHwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core != IntPtr.Zero && Native.DwmRegisterThumbnail(destHwnd, core, out thumb) == 0 && thumb != IntPtr.Zero)
            {
                if (Native.DwmQueryThumbnailSourceSize(thumb, out size) == 0 && size.cx > 0 && size.cy > 0)
                    return true;
                Native.DwmUnregisterThumbnail(thumb);
                thumb = IntPtr.Zero;
            }
            return false;
        }

        private double EffectiveThumbH() => PreviewStyle switch
        {
            "Compact" => 104,
            "Large" => 176,
            "Minimal" => 84,
            _ => ThumbH
        };

        private (double minW, double maxW) EffectiveWidthRange() => PreviewStyle switch
        {
            "Compact" => (116, 196),
            "Large" => (180, 310),
            "Minimal" => (110, 170),
            _ => (MinW, MaxW)
        };

        /// <summary>Shows previews anchored along the given screen edge of the bar.</summary>
        public void ShowFor(TaskItem item, int anchorCross, int anchorEdge, IReadOnlyList<IntPtr> windowsOverride = null, string barEdge = "Bottom")
        {
            var validWindows = (windowsOverride ?? item.Windows).Where(Native.IsWindow).ToList();
            if (validWindows.Count == 0) { HidePreview(); return; }

            bool wasVisible = IsVisible;
            EndPeek();
            ReleaseThumbs();
            Item = item;
            _row.Children.Clear();

            bool vertical = barEdge == "Left" || barEdge == "Right";
            int ptX = vertical ? anchorEdge : anchorCross;
            int ptY = vertical ? anchorCross : (barEdge == "Top" ? anchorEdge + 1 : anchorEdge - 1);
            var monitor = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(ptX, ptY)).Bounds;
            double scale = Native.DpiScaleAt(ptX, ptY);
            if (scale <= 0) scale = 1;
            _lastScale = scale;

            // Перемещаем окно на нужный монитор до Show(), чтобы сразу использовался верный DPI и не было скачка.
            if (!wasVisible)
            {
                Left = (ptX / scale) - 120;
                Top = (ptY / scale) - 100;
            }

            // Сначала регистрируем миниатюры / снимки, чтобы знать ширину каждой карточки.
            var bodies = new List<(IntPtr h, IntPtr thumb, Native.SIZE size, BitmapSource fallback, bool minimized, double w)>();
            foreach (var h in validWindows)
            {
                bool minimized = Native.IsIconic(h);
                bool cloaked = Native.IsCloaked(h);
                IntPtr thumb = IntPtr.Zero;
                var size = new Native.SIZE();
                BitmapSource fallback = null;

                if (TryRegisterLiveThumb(_hwnd, h, out thumb, out size))
                {
                    // Параллельно запоминаем свежий снимок в фоне для случая, если окно позже свернут.
                    WindowPreviewCache.QueueCapture(h, 5000);
                }
                else
                {
                    if (WindowPreviewCache.TryGet(h, out var cachedImg, out int cw, out int ch))
                    {
                        fallback = cachedImg;
                        size = new Native.SIZE { cx = cw, cy = ch };
                    }
                    if (!minimized)
                        WindowPreviewCache.QueueCapture(h, 4000);
                }

                var (minW, maxW) = EffectiveWidthRange();
                double th = EffectiveThumbH();
                double bw = size.cx > 0 && size.cy > 0 ? Math.Clamp(th * size.cx / size.cy, minW, maxW) : (minW + maxW) / 2;
                bodies.Add((h, thumb, size, fallback, minimized || cloaked, bw));
            }

            foreach (var b in bodies)
            {
                var card = BuildCard(b.h, item.AppName, item.Icon, b.w, b.thumb != IntPtr.Zero, b.fallback, b.minimized);
                _row.Children.Add(card);
                if (b.thumb != IntPtr.Zero) _thumbs.Add((b.thumb, (FrameworkElement)((Border)card).Tag, b.size));
            }

            SizeToContent = SizeToContent.WidthAndHeight;
            if (!IsVisible) Show();
            ApplyBackdrop();

            if (Math.Abs(Native.GetDpiForWindow(_hwnd) / 96.0 - scale) > 0.01)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, ptX, ptY, 0, 0, 0x1 /*NOSIZE*/ | Native.SWP_NOACTIVATE);
            UpdateLayout();

            int w = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
            int hgt = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
            int gap = (int)(8 * scale);
            int minX = monitor.Left + gap;
            int maxX = Math.Max(minX, monitor.Right - w - gap);
            int minY = monitor.Top + (int)(4 * scale);
            int maxY = Math.Max(minY, monitor.Bottom - hgt - (int)(4 * scale));

            switch (barEdge)
            {
                case "Top":
                    _finalX = Math.Clamp(anchorCross - w / 2, minX, maxX);
                    _finalY = Math.Min(maxY, anchorEdge + gap);
                    _animDirX = 0; _animDirY = -1;
                    break;
                case "Left":
                    _finalX = Math.Min(maxX, anchorEdge + gap);
                    _finalY = Math.Clamp(anchorCross - hgt / 2, minY, maxY);
                    _animDirX = -1; _animDirY = 0;
                    break;
                case "Right":
                    _finalX = Math.Max(minX, anchorEdge - w - gap);
                    _finalY = Math.Clamp(anchorCross - hgt / 2, minY, maxY);
                    _animDirX = 1; _animDirY = 0;
                    break;
                default:
                    _finalX = Math.Clamp(anchorCross - w / 2, minX, maxX);
                    _finalY = Math.Max(minY, anchorEdge - hgt - gap);
                    _animDirX = 0; _animDirY = 1;
                    break;
            }

            bool animate = Animations && !wasVisible;
            int startX = animate ? _finalX + (int)(10 * scale) * _animDirX : _finalX;
            int startY = animate ? _finalY + (int)(10 * scale) * _animDirY : _finalY;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, startX, startY, w, hgt, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Surface.ApplyOuterClip(_hwnd, _theme, w, hgt);
            byte initAlpha = animate ? (byte)0 : (byte)255;
            _lastThumbOpacity = initAlpha;
            UpdateThumbs(scale, initAlpha);
            _root.Opacity = animate ? 0 : 1;
            if (animate) { _animStart = DateTime.Now; _animTimer.Start(); }

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (IsVisible && _thumbs.Count > 0) UpdateThumbs(_lastScale, _lastThumbOpacity);
            });
        }

        /// <summary>Slide up + fade in (window, content and DWM thumbnails together).</summary>
        private void AnimateStep()
        {
            double t = Math.Min(1, (DateTime.Now - _animStart).TotalMilliseconds / 160);
            double e = 1 - Math.Pow(1 - t, 3); // ease-out cubic
            double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
            if (scale <= 0) scale = _lastScale;
            _lastScale = scale;
            int dx = (int)Math.Round((1 - e) * 10 * scale * _animDirX);
            int dy = (int)Math.Round((1 - e) * 10 * scale * _animDirY);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _finalX + dx, _finalY + dy, 0, 0, 0x1 /*NOSIZE*/ | Native.SWP_NOACTIVATE);
            _root.Opacity = e;
            _lastThumbOpacity = (byte)(255 * e);
            UpdateThumbs(scale, _lastThumbOpacity);
            if (t >= 1) _animTimer.Stop();
        }

        private void UpdateThumbs(double scale, byte opacity)
        {
            double wpfDpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double s = wpfDpi > 0 ? wpfDpi : scale;
            if (s <= 0) s = 1;
            foreach (var (thumb, body, size) in _thumbs)
            {
                if (size.cx <= 0 || size.cy <= 0) continue;
                Point origin;
                try { origin = body.TranslatePoint(new Point(0, 0), this); }
                catch { continue; }
                double bw = body.ActualWidth > 0 ? body.ActualWidth : body.Width;
                double bh = body.ActualHeight > 0 ? body.ActualHeight : body.Height;
                double areaW = bw * s, areaH = bh * s;
                if (areaW <= 0 || areaH <= 0) continue;
                double k = Math.Min(areaW / size.cx, areaH / size.cy);
                int tw = Math.Max(1, (int)(size.cx * k)), th = Math.Max(1, (int)(size.cy * k));
                int left = (int)Math.Round(origin.X * s + (areaW - tw) / 2);
                int top = (int)Math.Round(origin.Y * s + (areaH - th) / 2);
                var p = new Native.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x1 | 0x4 | 0x8 | 0x10,
                    rcDestination = new Native.RECT { Left = left, Top = top, Right = left + tw, Bottom = top + th },
                    opacity = opacity,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                Native.DwmUpdateThumbnailProperties(thumb, ref p);
            }
        }

        private void ReleaseThumbs()
        {
            foreach (var t in _thumbs) Native.DwmUnregisterThumbnail(t.thumb);
            _thumbs.Clear();
        }

        private void StartPeek(IntPtr target)
        {
            if (target == IntPtr.Zero || Native.IsIconic(target) || Native.IsCloaked(target)) return;
            if (Overlay == null) return;
            Overlay.ShowPeek(target, PeekExclude, _hwnd); // bar, then this preview, stay above the peek
            _peeking = true;
        }

        public void EndPeek()
        {
            _peekTimer.Stop();
            if (!_peeking) return;
            Overlay?.HidePeek();
            _peeking = false;
        }

        public void HidePreview()
        {
            _animTimer.Stop();
            EndPeek();
            ReleaseThumbs();
            Item = null;
            if (_hwnd != IntPtr.Zero)
            {
                Backdrop.SetAcrylic(_hwnd, null);
                int none = 1;
                Native.DwmSetWindowAttribute(_hwnd, 38, ref none, 4);
            }
            if (IsVisible) Hide();
        }
    }
}
