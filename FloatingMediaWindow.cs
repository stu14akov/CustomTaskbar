using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CustomTaskbar
{
    internal readonly record struct MediaPalette(
        bool HasAdaptive, Color Bg, Color Border, Color Fg, Color Fg2, Color Hover, Color Active);

    /// <summary>
    /// Кэш декодированных обложек SMTC и расчёт адаптивной палитры для мини-плеера (на панели и плавающего).
    /// </summary>
    internal static class MediaArtHelper
    {
        private static readonly object _cacheLock = new();
        private static readonly LinkedList<(string b64, BitmapSource img)> _cache = new();

        public static ImageSource DecodeCover(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            lock (_cacheLock)
            {
                for (var node = _cache.First; node != null; node = node.Next)
                {
                    if (string.Equals(node.Value.b64, base64, StringComparison.Ordinal))
                    {
                        _cache.Remove(node);
                        _cache.AddFirst(node);
                        return node.Value.img;
                    }
                }
            }

            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();

                lock (_cacheLock)
                {
                    _cache.AddFirst((base64, bmp));
                    while (_cache.Count > 8) _cache.RemoveLast();
                }
                return bmp;
            }
            catch { return null; }
        }

        public static MediaPalette ComputePalette(Theme t, string coverHex)
        {
            if (t == null || !t.MediaAdaptiveColor || string.IsNullOrWhiteSpace(coverHex))
                return default;
            var bg = Surface.ParseColor(coverHex, Colors.Transparent);
            if (bg.A == 0) return default;
            var fg = Surface.ContrastOn(bg);
            return new MediaPalette(
                HasAdaptive: true,
                Bg: bg,
                Border: Color.FromArgb(0x4C, fg.R, fg.G, fg.B),
                Fg: fg,
                Fg2: Color.FromArgb(0xD8, fg.R, fg.G, fg.B),
                Hover: Color.FromArgb(0x28, fg.R, fg.G, fg.B),
                Active: Color.FromArgb(0x44, fg.R, fg.G, fg.B));
        }
    }

    /// <summary>
    /// Открепляемый плавающий мини-плеер (поверх окон, адаптивный цвет под обложку, перетаскивание в любую точку экрана).
    /// Использует ту же оконную модель, что и MainWindow (AllowsTransparency + MA_NOACTIVATE), для идеальных сглаженных углов и скрытия в OBS/Discord.
    /// </summary>
    internal sealed class FloatingMediaWindow : Window
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        private const int VK_LBUTTON = 0x01;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private static readonly IntPtr MA_NOACTIVATE = (IntPtr)3;

        private Theme _theme;
        private IntPtr _hwnd;
        private readonly Border _root = new()
        {
            Margin = new Thickness(8),
            Padding = new Thickness(10, 8, 8, 8),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.38 }
        };
        private readonly Border _coverBox = new()
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock _coverFallback = new()
        {
            Text = "\xE8D6",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock _title = new()
        {
            FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        };
        private readonly TextBlock _artist = new()
        {
            FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis
        };
        private readonly Border _sourceBadge = new()
        {
            Visibility = Visibility.Collapsed, Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(5, 1, 5, 1), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock _sourceText = new() { FontSize = 10, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _playGlyph = new()
        {
            Text = "\xE768", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14
        };
        private readonly Button _prevBtn, _playBtn, _nextBtn, _dockBtn;
        private readonly List<TextBlock> _fgIcons = new();
        private readonly List<Button> _actionButtons = new();

        private readonly DispatcherTimer _dragTimer = new() { Interval = TimeSpan.FromMilliseconds(14) };
        private bool _dragging, _dragMoved;
        private int _dragStartCurX, _dragStartCurY;
        private double _dragStartLeft, _dragStartTop;
        private double _dragScale = 1.0;

        private string _lastCoverHex, _lastThumbB64, _lastBgMode, _lastBarBg, _lastButtonStyle;
        private bool? _lastAdaptive, _lastLight;
        private ImageSource _currentCoverImg;
        private Brush _coverFallbackBg;

        public bool IsDragging => _dragging;
        internal bool AllowClose { get; set; }

        public FloatingMediaWindow(Theme theme)
        {
            _theme = theme;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Width = 340; // включает внешние 8px поля под тень -> ~324px сама карточка
            SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Topmost = _theme?.FloatingMediaTopmost ?? true;

            RenderOptions.SetBitmapScalingMode(_coverBox, BitmapScalingMode.HighQuality);
            _coverBox.Child = _coverFallback;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(_coverBox, 0);
            grid.Children.Add(_coverBox);

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            infoStack.Children.Add(_title);
            var subRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
            subRow.Children.Add(_artist);
            _sourceBadge.Child = _sourceText;
            subRow.Children.Add(_sourceBadge);
            infoStack.Children.Add(subRow);
            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _prevBtn = MakeCtrlBtn("\xE892", "Предыдущий трек", () => TelemetryService.Media.Previous(), 12);
            _playBtn = MakeCtrlBtn(null, "Пуск / Пауза", () => TelemetryService.Media.PlayPause(), 14, _playGlyph);
            _nextBtn = MakeCtrlBtn("\xE893", "Следующий трек", () => TelemetryService.Media.Next(), 12);
            _dockBtn = MakeCtrlBtn("\xE8A7", "Вернуть на панель задач", TaskbarHost.DockMediaToBar, 11);
            _dockBtn.Opacity = 0.85;
            controls.Children.Add(_prevBtn);
            controls.Children.Add(_playBtn);
            controls.Children.Add(_nextBtn);
            controls.Children.Add(_dockBtn);
            Grid.SetColumn(controls, 2);
            grid.Children.Add(controls);

            _root.Child = grid;
            Content = _root;

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                WindowTracker.Ignored.Add(_hwnd);
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
                HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
                Native.ApplyCaptureExclusion(_hwnd, _theme?.ExcludeFromCapture == true);
                ApplySurface(force: true);
            };
            Loaded += (_, _) => Native.ApplyCaptureExclusion(_hwnd, _theme?.ExcludeFromCapture == true);
            new WindowInteropHelper(this).EnsureHandle();

            _dragTimer.Tick += DragTick;
            PreviewMouseLeftButtonDown += OnPreviewLeftDown;
            PreviewMouseLeftButtonUp += OnPreviewLeftUp;
            PreviewMouseWheel += OnMouseWheelSource;
            MouseRightButtonUp += OnRightClick;
            Closing += (_, e) =>
            {
                StopDrag(savePos: false);
                if (AllowClose) return;
                e.Cancel = true;
                Hide();
            };
            Closed += (_, _) => _dragTimer.Stop();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return MA_NOACTIVATE;
            }
            return IntPtr.Zero;
        }

        private Button MakeCtrlBtn(string glyph, string tip, Action onClick, double fontSize, TextBlock customGlyph = null)
        {
            var tb = customGlyph ?? new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = fontSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _fgIcons.Add(tb);

            var btn = new Button
            {
                Style = PopupUi.FlatBtnStyle,
                Width = 28, Height = 30,
                Margin = new Thickness(1, 0, 1, 0),
                ToolTip = tip,
                Content = tb,
                Cursor = Cursors.Hand
            };
            btn.Click += (_, _) => { onClick(); TaskbarHost.SyncFloatingMediaNow(); };
            _actionButtons.Add(btn);
            return btn;
        }

        private static bool IsDescendantOfButton(DependencyObject d)
        {
            while (d != null)
            {
                if (d is Button) return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
        {
            if (IsDescendantOfButton(e.OriginalSource as DependencyObject)) return;
            if (!Native.GetCursorPos(out var pt)) return;
            StartDragAt(pt.X, pt.Y);
        }

        private void OnPreviewLeftUp(object sender, MouseButtonEventArgs e)
        {
            bool wasMoved = _dragMoved;
            StopDrag(savePos: true);
            if (!wasMoved && !IsDescendantOfButton(e.OriginalSource as DependencyObject)
                && TelemetryService.Current.MediaCount > 1)
            {
                TelemetryService.Media.NextSource();
                TaskbarHost.SyncFloatingMediaNow();
            }
        }

        public void BeginDragFromBar(int screenX, int screenY)
        {
            EnsureShown();
            UpdateLayout();
            double scale = CurrentDpiScale();
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 76;
            Left = screenX / scale - w / 2.0;
            Top = screenY / scale - h / 2.0;
            ClampInsideVirtualScreen();
            StartDragAt(screenX, screenY);
            _dragMoved = true;
        }

        private void StartDragAt(int curX, int curY)
        {
            _dragScale = CurrentDpiScale();
            _dragStartCurX = curX;
            _dragStartCurY = curY;
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _dragging = true;
            _dragMoved = false;
            _dragTimer.Start();
        }

        private void DragTick(object sender, EventArgs e)
        {
            if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
            {
                StopDrag(savePos: true);
                return;
            }
            if (!Native.GetCursorPos(out var pt)) return;
            int dx = pt.X - _dragStartCurX, dy = pt.Y - _dragStartCurY;
            if (!_dragMoved && (Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4)) _dragMoved = true;
            if (!_dragMoved) return;

            double scale = _dragScale > 0 ? _dragScale : 1;
            Left = _dragStartLeft + dx / scale;
            Top = _dragStartTop + dy / scale;
            ClampInsideVirtualScreen();
        }

        private void StopDrag(bool savePos)
        {
            if (!_dragging) return;
            _dragging = false;
            _dragTimer.Stop();
            if (savePos && _theme != null)
            {
                _theme.FloatingMediaLeft = Math.Round(Left);
                _theme.FloatingMediaTop = Math.Round(Top);
                TaskbarHost.RequestSave();
            }
        }

        private double CurrentDpiScale()
        {
            double s = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1.0;
            return s > 0 ? s : 1.0;
        }

        private void EnsurePlaced()
        {
            double scale = CurrentDpiScale();
            if (_theme?.FloatingMediaLeft is double fl && _theme.FloatingMediaTop is double ft
                && !double.IsNaN(fl) && !double.IsNaN(ft))
            {
                Left = fl;
                Top = ft;
                ClampInsideVirtualScreen();
                return;
            }

            var scr = (TaskbarHost.Primary?.MonitorBounds) ?? System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            double barH = TaskbarHost.Primary != null ? _theme.Height + _theme.FloatingMargin : 56;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 76;
            Left = (scr.Left + scr.Width / 2.0) / scale - w / 2.0;
            Top = scr.Bottom / scale - barH - h - 8;
            ClampInsideVirtualScreen();
        }

        private void ClampInsideVirtualScreen()
        {
            double scale = CurrentDpiScale();
            var v = System.Windows.Forms.SystemInformation.VirtualScreen;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 76;
            double minX = v.Left / scale, maxX = Math.Max(minX, v.Right / scale - w);
            double minY = v.Top / scale, maxY = Math.Max(minY, v.Bottom / scale - h);
            Left = Math.Clamp(Left, minX, maxX);
            Top = Math.Clamp(Top, minY, maxY);
        }

        private void EnsureShown()
        {
            if (!IsVisible)
            {
                EnsurePlaced();
                Show();
            }
            if (_hwnd != IntPtr.Zero)
                Native.ApplyCaptureExclusion(_hwnd, _theme?.ExcludeFromCapture == true);
        }

        private void ApplyCoverVisual()
        {
            if (_currentCoverImg != null)
            {
                _coverBox.Background = new ImageBrush(_currentCoverImg) { Stretch = Stretch.UniformToFill };
                _coverFallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                _coverBox.Background = _coverFallbackBg;
                _coverFallback.Visibility = Visibility.Visible;
            }
        }

        public void UpdateState(Theme theme, TelemetrySnapshot snap)
        {
            _theme = theme ?? _theme;
            if (snap?.Media is not var (title, artist, playing))
            {
                if (IsVisible && !_dragging) Hide();
                return;
            }

            Topmost = _theme.FloatingMediaTopmost;
            _title.Text = title;
            _artist.Text = string.IsNullOrWhiteSpace(artist) ? (snap.MediaAppLabel ?? "") : artist;
            _artist.Visibility = string.IsNullOrWhiteSpace(_artist.Text) ? Visibility.Collapsed : Visibility.Visible;
            _playGlyph.Text = playing ? "\xE769" : "\xE768";

            _sourceBadge.Visibility = snap.MediaCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (snap.MediaCount > 1) _sourceText.Text = snap.MediaIndexText;

            if (!string.Equals(_lastThumbB64, snap.MediaThumbBase64, StringComparison.Ordinal))
            {
                _lastThumbB64 = snap.MediaThumbBase64;
                _currentCoverImg = MediaArtHelper.DecodeCover(snap.MediaThumbBase64);
                ApplyCoverVisual();
            }

            bool styleDirty = !string.Equals(_lastCoverHex, snap.MediaCoverColor, StringComparison.Ordinal)
                || _lastAdaptive != _theme.MediaAdaptiveColor
                || _lastLight != _theme.LightTheme
                || !string.Equals(_lastBgMode, _theme.BackgroundMode, StringComparison.Ordinal)
                || !string.Equals(_lastBarBg, _theme.Background, StringComparison.Ordinal)
                || !string.Equals(_lastButtonStyle, _theme.ButtonStyle, StringComparison.Ordinal);

            _lastCoverHex = snap.MediaCoverColor;
            _lastAdaptive = _theme.MediaAdaptiveColor;
            _lastLight = _theme.LightTheme;
            _lastBgMode = _theme.BackgroundMode;
            _lastBarBg = _theme.Background;
            _lastButtonStyle = _theme.ButtonStyle;

            EnsureShown();
            if (styleDirty) ApplySurface(force: true);
            else if (_hwnd != IntPtr.Zero) Native.ApplyCaptureExclusion(_hwnd, _theme.ExcludeFromCapture);
        }

        private void ApplySurface(bool force = false)
        {
            if (_theme == null) return;
            var pal = MediaArtHelper.ComputePalette(_theme, _lastCoverHex);
            bool classic = _theme.ButtonStyle == "Classic";
            bool island = _theme.ButtonStyle == "Island";
            double outerR = classic ? 0 : island ? 18 : 12;
            double coverR = classic ? 0 : island ? 10 : 8;
            _root.CornerRadius = new CornerRadius(outerR);
            _coverBox.CornerRadius = new CornerRadius(coverR);
            Resources["PopSmallRadius"] = new CornerRadius(classic ? 0 : 8);

            if (pal.HasAdaptive)
            {
                _root.Background = new SolidColorBrush(Color.FromArgb(0xEB, pal.Bg.R, pal.Bg.G, pal.Bg.B));
                _root.BorderBrush = new SolidColorBrush(pal.Border);

                var fgBrush = new SolidColorBrush(pal.Fg);
                var fg2Brush = new SolidColorBrush(pal.Fg2);
                Resources["PopFg"] = fgBrush;
                Resources["PopHover"] = new SolidColorBrush(pal.Hover);
                _title.Foreground = fgBrush;
                _artist.Foreground = fg2Brush;
                _sourceText.Foreground = fgBrush;
                _sourceBadge.Background = new SolidColorBrush(pal.Hover);
                _coverFallbackBg = new SolidColorBrush(pal.Hover);
                _coverFallback.Foreground = fg2Brush;
                foreach (var ic in _fgIcons) ic.Foreground = fgBrush;
                foreach (var bt in _actionButtons) bt.Foreground = fgBrush;
            }
            else if (force)
            {
                bool dark = !_theme.LightTheme;
                var (_, brush, neutral) = Surface.For(_theme);
                var bar = Surface.ParseColor(_theme.Background, dark ? Color.FromRgb(0x20, 0x20, 0x22) : Color.FromRgb(0xF3, 0xF3, 0xF3));
                var solidBase = neutral
                    ? (dark ? Color.FromArgb(0xEE, 0x22, 0x22, 0x25) : Color.FromArgb(0xF2, 0xF5, 0xF5, 0xF5))
                    : Color.FromArgb(Math.Max(bar.A, (byte)0xE6), bar.R, bar.G, bar.B);
                _root.Background = brush ?? new SolidColorBrush(solidBase);
                _root.BorderBrush = new SolidColorBrush(Surface.ThemeBorder(_theme, minAlpha: 0x36));

                var (fgC, fg2C, hoverC, _) = Surface.Colors(_theme);
                var fgBrush = new SolidColorBrush(fgC);
                var fg2Brush = new SolidColorBrush(fg2C);
                var hoverBrush = new SolidColorBrush(hoverC);
                Resources["PopFg"] = fgBrush;
                Resources["PopHover"] = hoverBrush;
                _title.Foreground = fgBrush;
                _artist.Foreground = fg2Brush;
                _sourceText.Foreground = fgBrush;
                _sourceBadge.Background = hoverBrush;
                _coverFallbackBg = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x18 : (byte)0x66, 0xFF, 0xFF, 0xFF));
                _coverFallback.Foreground = fg2Brush;
                foreach (var ic in _fgIcons) ic.Foreground = fgBrush;
                foreach (var bt in _actionButtons) bt.Foreground = fgBrush;
            }

            ApplyCoverVisual();
            if (_hwnd != IntPtr.Zero) Native.ApplyCaptureExclusion(_hwnd, _theme.ExcludeFromCapture);
        }

        private void OnMouseWheelSource(object sender, MouseWheelEventArgs e)
        {
            if (TelemetryService.Current.MediaCount < 2) return;
            TelemetryService.Media.NextSource(e.Delta < 0 ? 1 : -1);
            TaskbarHost.SyncFloatingMediaNow();
            e.Handled = true;
        }

        private void OnRightClick(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            menu.Opened += (_, _) => Native.ApplyVisualCaptureExclusion(menu, _theme?.ExcludeFromCapture == true);

            var dockMi = new MenuItem { Header = "Вернуть на панель задач" };
            dockMi.Click += (_, _) => TaskbarHost.DockMediaToBar();
            menu.Items.Add(dockMi);

            var topMi = new MenuItem { Header = "Поверх всех окон", IsCheckable = true, IsChecked = _theme.FloatingMediaTopmost };
            topMi.Click += (_, _) =>
            {
                _theme.FloatingMediaTopmost = !_theme.FloatingMediaTopmost;
                Topmost = _theme.FloatingMediaTopmost;
                TaskbarHost.RequestSave();
            };
            menu.Items.Add(topMi);

            var adaptMi = new MenuItem { Header = "Цвет под обложку", IsCheckable = true, IsChecked = _theme.MediaAdaptiveColor };
            adaptMi.Click += (_, _) =>
            {
                _theme.MediaAdaptiveColor = !_theme.MediaAdaptiveColor;
                TaskbarHost.RefreshAll();
                TaskbarHost.RequestSave();
                ApplySurface(force: true);
            };
            menu.Items.Add(adaptMi);

            var list = TelemetryService.Media.GetSources();
            if (list.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var (key, title, app, playing, active) in list)
                {
                    string state = playing ? "▶" : "⏸";
                    var mi = new MenuItem { Header = $"{state} {app}: {title}", IsChecked = active };
                    string k = key;
                    mi.Click += (_, _) => { TelemetryService.Media.SelectSource(k); TaskbarHost.SyncFloatingMediaNow(); };
                    menu.Items.Add(mi);
                }
            }

            menu.PlacementTarget = this;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }
}
