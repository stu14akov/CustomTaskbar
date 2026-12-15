using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CustomTaskbar
{
    /// <summary>One line in search results.</summary>
    public class ResultEntry : INotifyPropertyChanged
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Glyph { get; set; }
        private ImageSource _icon;
        public ImageSource Icon { get => _icon; set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); } }
        public Action Run { get; set; }
        public string PinKey { get; set; }   // app entry for context menu (shell:AppsFolder\id)
        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>Our own Windows 11 style Start menu with search.</summary>
    public partial class StartMenu : Window
    {
        private readonly MainWindow _owner;
        private Theme T => _owner.CurrentTheme;
        private IntPtr _hwnd;
        private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(15) };
        private DateTime _animStart;
        private int _finalY, _x, _animOffsetX, _animOffsetY;
        private IntPtr _prevFg;
        private Native.OutsideClickWatcher _outsideWatcher;
        private CancellationTokenSource _searchCts;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> _sharedIcons = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentQueue<(Image img, string parsing, int px, Dispatcher disp)> _iconQueue = new();
        private static int _iconWorkerRunning;
        private NewYearEffect _newYear;
        private bool _suppressDeactivate, _activatingOwnBar, _launching;
        internal bool AllowClose { get; set; }
        public DateTime HiddenAt { get; private set; }

        public StartMenu(MainWindow owner)
        {
            _owner = owner;
            WindowStartupLocation = WindowStartupLocation.Manual;
            InitializeComponent();
            _newYear = new NewYearEffect(EventLayer, compact: false);
            ApplyLocalization();
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                WindowTracker.Ignored.Add(_hwnd);
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
                Native.EnableAdminDrop(_hwnd);
                HwndSource.FromHwnd(_hwnd)?.AddHook(StartWndProc);
            };
            new WindowInteropHelper(this).EnsureHandle();
            Deactivated += (_, _) =>
            {
                if (_suppressDeactivate) return;
                bool toBar = _activatingOwnBar;
                _activatingOwnBar = false;
                if (!toBar)
                {
                    IntPtr fg = GetForegroundWindow();
                    toBar = (fg != IntPtr.Zero && TaskbarHost.Bars.Any(b => b.Hwnd == fg))
                        || (Native.GetCursorPos(out var pt) && TaskbarHost.Bars.Any(b => b.ContainsScreenPoint(pt.X, pt.Y)));
                    if (toBar) TaskbarHost.HoldAllBarsForClick(1500);
                }
                HideMenu(restorePrevious: false, clearPrevious: toBar);
            };
            Closed += (_, _) => _outsideWatcher?.Stop();
            Closing += (_, e) => { if (AllowClose) return; e.Cancel = true; HideMenu(restorePrevious: true); };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (PinPickerView.Visibility == Visibility.Visible && NewPresetBar.Visibility == Visibility.Visible) NewPresetBar.Visibility = Visibility.Collapsed;
                    else if (PinPickerView.Visibility == Visibility.Visible && PinPickerSearchBox.Text.Length > 0) PinPickerSearchBox.Text = "";
                    else if (SearchBox.Text.Length > 0) SearchBox.Text = "";
                    else if (PinPickerView.Visibility == Visibility.Visible) ShowView(HomeView);
                    else if (_category != null) { _category = null; BuildAll(); }
                    else HideMenu(restorePrevious: true);
                    e.Handled = true;
                }
            };
            _anim.Tick += (_, _) => AnimStep();
            LoadUser();
        }

        // ================= look =================

        /// <summary>
        /// "Show accent colour on Start and taskbar" on → Start is acrylic tinted with the taskbar colour
        /// (that's why the Windows one is red here). Off → neutral Windows 11 acrylic.
        /// </summary>
        private void ApplyBackdrop()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            bool dark = !T.LightTheme;
            bool accent = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "ColorPrevalence", 0) is int cp && cp == 1;
            bool transparency = Theme.SystemTransparency();
            var src = HwndSource.FromHwnd(_hwnd);
            if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
            int v = dark ? 1 : 0;
            Native.DwmSetWindowAttribute(_hwnd, 20, ref v, 4);
            Native.ApplyCaptureExclusion(_hwnd, T.ExcludeFromCapture);

            // Follows the taskbar's own background settings (mode, colour, gradient, picture).
            var (acrylicTint, brush, neutral) = Surface.For(T);
            Root.Background = null;
            if (!neutral)
            {
                // let the window be see-through where we draw nothing (transparent / gradient modes)
                var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Native.DwmExtendFrameIntoClientArea(_hwnd, ref m);
                int none = 1;
                Native.DwmSetWindowAttribute(_hwnd, 38, ref none, 4);
                Backdrop.SetAcrylic(_hwnd, transparency ? acrylicTint : null);
                if (brush != null) Root.Background = brush;
                else if (!transparency && acrylicTint is Color c) Root.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            }
            else if (Environment.OSVersion.Version.Build >= 22621 && transparency)
            {
                Backdrop.SetAcrylic(_hwnd, null);
                Backdrop.Win11Popup(_hwnd, dark);
            }
            else
            {
                Backdrop.SetAcrylic(_hwnd, null);
                Background = new SolidColorBrush(dark ? Color.FromRgb(0x24, 0x24, 0x24) : Color.FromRgb(0xF2, 0xF2, 0xF2));
            }
            // Last, because Win11Popup asks for round corners itself. Island / Classic are clipped by us.
            int corner = T.ButtonStyle is "Island" or "Classic" ? 1 /*DONOTROUND*/ : 2 /*ROUND*/;
            Native.DwmSetWindowAttribute(_hwnd, 33, ref corner, 4);
        }

        private void ApplyColors()
        {
            bool light = T.LightTheme;
            var (text, text2, hover, accentColor) = Surface.Colors(T);
            Resources["SText"] = new SolidColorBrush(text);
            Resources["SText2"] = new SolidColorBrush(text2);
            Resources["SHover"] = new SolidColorBrush(hover);
            try { FontFamily = new FontFamily(T.FontFamily + ", Segoe UI"); } catch { }
            Resources["SControl"] = new SolidColorBrush(light ? Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
            Resources["SLine"] = new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            Resources["SFooter"] = new SolidColorBrush(light ? Color.FromArgb(0x0A, 0, 0, 0) : Color.FromArgb(0x26, 0, 0, 0));
            Resources["SAccent"] = new SolidColorBrush(accentColor);
            Resources["SSearch"] = new SolidColorBrush(light ? Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0, 0, 0));
            Resources["SCard"] = new SolidColorBrush(light ? Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
            Resources["SAvatar"] = new SolidColorBrush(light ? Color.FromRgb(0xD6, 0xD6, 0xD6) : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            bool island = T.ButtonStyle == "Island";
            bool classic = T.ButtonStyle == "Classic";
            Resources["TileCorner"] = new CornerRadius(island ? 18 : classic ? 0 : 4);
            Resources["CardCorner"] = new CornerRadius(island ? 22 : classic ? 0 : 8);
            Resources["OuterCorner"] = new CornerRadius(island ? 28 : classic ? 0 : 8);
            Resources["SBorder"] = new SolidColorBrush(Surface.ThemeBorder(T, minAlpha: 0x2A));
            if (island && !light)
            {
                Resources["SSearch"] = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
                Resources["SCard"] = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["SFooter"] = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10));
                Resources["SLine"] = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            }
            if (SearchChrome != null)
                SearchChrome.CornerRadius = new CornerRadius(classic ? 0 : 17);
            Foreground = (Brush)Resources["SText"];
            Placeholder.Foreground = (Brush)Resources["SText2"];
        }

        private void ApplyLocalization()
        {
            Title = Lang.Get("Start_WindowTitle");
            Placeholder.Text = Lang.Get("Start_SearchPlaceholder");
            PinnedLabel.Text = Lang.Get("Start_Pinned");
            RecommendedLabel.Text = Lang.Get("Start_Recommended");
            AllLabel.Text = Lang.Get("Start_All");
            RecentToggleText.Text = _showAllRecent ? Lang.Get("Start_Collapse") : Lang.Get("Start_ShowAll");
            ViewText.Text = Lang.Get("Start_ViewPrefix") + (T.StartView == "Grid" ? Lang.Get("Start_ViewGrid") : T.StartView == "List" ? Lang.Get("Start_ViewList") : Lang.Get("Start_ViewCategory"));
            FooterDocs.ToolTip = Lang.Get("Start_Documents");
            FooterDownloads.ToolTip = Lang.Get("Start_Downloads");
            FooterNetwork.ToolTip = Lang.Get("Start_Network");
            FooterPersonal.ToolTip = Lang.Get("Start_PersonalFolder");
            FooterExplorer.ToolTip = Lang.Get("Start_Explorer");
            FooterSettings.ToolTip = Lang.Get("Start_Settings");
            PowerButton.ToolTip = Lang.Get("Start_Power");
        }

        /// <summary>Settings changed while Start may be open: repaint without reopening.</summary>
        internal void ApplyLive()
        {
            ApplyLocalization();
            ApplyColors();
            _newYear?.SetActive(IsVisible && string.Equals(T.EventEffect, "NewYear", StringComparison.OrdinalIgnoreCase));
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            ApplyBackdrop();
            Native.GetWindowRect(_hwnd, out var r);
            ApplyOuterShape(r.Right - r.Left, r.Bottom - r.Top);
        }

        private void ApplyOuterShape(int widthPx, int heightPx)
        {
            if (_hwnd == IntPtr.Zero || widthPx <= 0 || heightPx <= 0) return;
            double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
            if (scale <= 0) scale = 1;
            if (T.ButtonStyle == "Island")
                Backdrop.RoundRegion(_hwnd, widthPx, heightPx, (int)Math.Round(28 * scale));
            else if (T.ButtonStyle == "Classic")
                Backdrop.RoundRegion(_hwnd, widthPx, heightPx, 0);
            else
                Native.SetWindowRgn(_hwnd, IntPtr.Zero, true);
        }

        // ================= show / hide =================

        internal void Toggle(Native.RECT bar, bool barCentered, bool searchMode = false)
        {
            if (IsVisible) { HideMenu(restorePrevious: true); return; }
            // A click on the Start button right after Start lost focus (by that same click) must not reopen it.
            if ((DateTime.Now - HiddenAt).TotalMilliseconds < 250) return;
            ShowMenu(bar, barCentered, searchMode);
        }

        internal void ShowMenu(Native.RECT bar, bool barCentered, bool searchMode)
        {
            _launching = false;
            _activatingOwnBar = false;
            IntPtr curFg = GetForegroundWindow();
            if (curFg != IntPtr.Zero && curFg != _hwnd)
            {
                GetWindowThreadProcessId(curFg, out uint pid);
                if (pid != (uint)Environment.ProcessId) _prevFg = curFg;
            }
            ApplyLocalization();
            ApplyColors();
            SearchBox.Text = "";
            ShowView(HomeView);
            HomeView.ScrollToTop();
            if (_showAllRecent) { _showAllRecent = false; _recentKey = null; }
            if (_category != null) { _category = null; _allKey = null; }
            Prewarm();
            PowerDot.Visibility = UpdatePending() ? Visibility.Visible : Visibility.Collapsed;
            _newYear?.SetActive(string.Equals(T.EventEffect, "NewYear", StringComparison.OrdinalIgnoreCase));

            // Size and place by the monitor and edge of the bar that opens Start.
            int barW = Math.Max(1, bar.Right - bar.Left);
            int barH = Math.Max(1, bar.Bottom - bar.Top);
            int barCX = bar.Left + barW / 2;
            int barCY = bar.Top + barH / 2;
            var monitor = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(barCX, barCY)).Bounds;
            double scale = Native.DpiScaleAt(barCX, barCY); if (scale <= 0) scale = 1;
            int pad = (int)(8 * scale);
            int gap = (int)(12 * scale);
            bool vertical = barH > barW;
            string edge = vertical
                ? ((barCX - monitor.Left) <= (monitor.Right - barCX) ? "Left" : "Right")
                : ((barCY - monitor.Top) <= (monitor.Bottom - barCY) ? "Top" : "Bottom");

            int w = Math.Min((int)(Width * scale), Math.Max(1, monitor.Width - (int)(16 * scale)));
            int h;
            bool center = T.StartPosition == "Center" || (T.StartPosition == "Auto" && barCentered);
            int minX = monitor.Left + pad, maxX = Math.Max(minX, monitor.Right - w - pad);
            int minY = monitor.Top + pad;

            switch (edge)
            {
                case "Top":
                    h = Math.Min((int)(Height * scale), Math.Max(1, monitor.Bottom - bar.Bottom - (int)(20 * scale)));
                    _x = Math.Clamp(center ? bar.Left + (barW - w) / 2 : bar.Left + gap, minX, maxX);
                    _finalY = Math.Min(Math.Max(minY, monitor.Bottom - h - pad), bar.Bottom + gap);
                    _animOffsetX = 0; _animOffsetY = -(int)(40 * scale);
                    break;
                case "Left":
                    w = Math.Min(w, Math.Max(1, monitor.Right - bar.Right - (int)(20 * scale)));
                    h = Math.Min((int)(Height * scale), Math.Max(1, monitor.Height - pad * 2));
                    maxX = Math.Max(minX, monitor.Right - w - pad);
                    _x = Math.Min(maxX, bar.Right + gap);
                    _finalY = Math.Clamp(center ? bar.Top + (barH - h) / 2 : bar.Top + gap, minY, Math.Max(minY, monitor.Bottom - h - pad));
                    _animOffsetX = -(int)(30 * scale); _animOffsetY = 0;
                    break;
                case "Right":
                    w = Math.Min(w, Math.Max(1, bar.Left - monitor.Left - (int)(20 * scale)));
                    h = Math.Min((int)(Height * scale), Math.Max(1, monitor.Height - pad * 2));
                    maxX = Math.Max(minX, monitor.Right - w - pad);
                    _x = Math.Max(minX, bar.Left - w - gap);
                    _finalY = Math.Clamp(center ? bar.Top + (barH - h) / 2 : bar.Top + gap, minY, Math.Max(minY, monitor.Bottom - h - pad));
                    _animOffsetX = (int)(30 * scale); _animOffsetY = 0;
                    break;
                default: // Bottom
                    h = Math.Min((int)(Height * scale), Math.Max(1, bar.Top - monitor.Top - (int)(20 * scale)));
                    _x = Math.Clamp(center ? bar.Left + (barW - w) / 2 : bar.Left + gap, minX, maxX);
                    _finalY = Math.Max(minY, bar.Top - h - gap);
                    _animOffsetX = 0; _animOffsetY = (int)(40 * scale);
                    break;
            }

            bool anim = T.Animations;
            int startX = anim ? _x + _animOffsetX : _x;
            int startY = anim ? _finalY + _animOffsetY : _finalY;
            Left = startX / scale;
            Top = startY / scale;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, startX, startY, w, h, Native.SWP_NOACTIVATE);

            Show();
            ApplyBackdrop();
            ForceForeground();
            for (int pass = 0; pass < 2; pass++) // second pass: WPF may resize after moving to another DPI
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, startX, startY, w, h, Native.SWP_SHOWWINDOW);
            _outsideWatcher ??= new Native.OutsideClickWatcher(Dispatcher, IsPointInStartOrBar, OnGlobalMouseDownOutside);
            _outsideWatcher.Start();
            ApplyOuterShape(w, h);
            Root.Opacity = anim ? 0 : 1;
            if (anim) { _animStart = DateTime.Now; _anim.Start(); }
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        }

        private string _pinnedKey, _allKey, _recentKey;

        /// <summary>
        /// Builds only what changed since last time (opening Start must be instant):
        /// pins / columns, the "Все" view, the recent-files folder.
        /// </summary>
        /// <summary>Called once right after the bar starts, so the first Start open is instant too.</summary>
        public void Warm() { ApplyLocalization(); ApplyColors(); Prewarm(); }

        public void Prewarm()
        {
            string pk = Lang.Code + "|" + string.Join("|", T.StartPinned ?? Enumerable.Empty<string>()) + T.StartColumns + T.StartRows + T.LightTheme + T.Foreground + T.HoverBackground + T.FontFamily;
            if (pk != _pinnedKey) { BuildPinned(); _pinnedKey = pk; }
            if (ShellApps.IsReady)
            {
                string ak = Lang.Code + "|" + T.StartView + T.StartColumns + T.LightTheme + T.Foreground + T.HoverBackground + T.FontFamily + ShellApps.All().Count;
                if (ak != _allKey) { BuildAll(); _allKey = ak; }
            }
            else
            {
                ShellApps.PreloadAsync(() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Prewarm));
            }
            string rk;
            try { rk = Lang.Code + "|" + Directory.GetLastWriteTime(Environment.GetFolderPath(Environment.SpecialFolder.Recent)).Ticks + "|" + T.StartShowRecommended + _showAllRecent; }
            catch { rk = DateTime.Now.Ticks.ToString(); }
            if (rk != _recentKey) { BuildRecommended(); _recentKey = rk; }
        }

        /// <summary>Slide up + fade in (Windows 11 Start animation).</summary>
        private void AnimStep()
        {
            double t = Math.Min(1, (DateTime.Now - _animStart).TotalMilliseconds / 220);
            double e = 1 - Math.Pow(1 - t, 3);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST,
                _x + (int)Math.Round((1 - e) * _animOffsetX),
                _finalY + (int)Math.Round((1 - e) * _animOffsetY),
                0, 0, 0x1 | Native.SWP_NOACTIVATE);
            Root.Opacity = e;
            if (t >= 1) _anim.Stop();
        }

        internal void EnsureAboveBar()
        {
            if (_hwnd != IntPtr.Zero && IsVisible)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        private bool IsPointInStartOrBar(int x, int y)
        {
            if (!IsVisible) return true;
            if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var sr)
                && x >= sr.Left && x <= sr.Right && y >= sr.Top && y <= sr.Bottom)
                return true;
            foreach (var b in TaskbarHost.Bars)
                if (b.ContainsScreenPoint(x, y)) return true;
            return false;
        }

        private void OnGlobalMouseDownOutside(int x, int y)
        {
            if (!IsVisible || _suppressDeactivate) return;
            // Контекстное меню «Пуск» — отдельное окно нашего процесса: клик по нему не закрывает меню.
            IntPtr hit = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
            if (hit != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hit, out uint pid);
                if (pid == (uint)Environment.ProcessId) return;
            }
            HideMenu(restorePrevious: false);
        }

        public void HideMenu(bool restorePrevious = false, bool clearPrevious = false)
        {
            _outsideWatcher?.Stop();
            if (!IsVisible) return;
            _anim.Stop();
            _newYear?.Pause();
            _searchCts?.Cancel();
            HiddenAt = DateTime.Now;
            IntPtr target = clearPrevious ? IntPtr.Zero : _prevFg;
            _prevFg = IntPtr.Zero;

            if (_hwnd != IntPtr.Zero)
            {
                Native.SetWindowPos(_hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                Backdrop.SetAcrylic(_hwnd, null);
                int none = 1;
                Native.DwmSetWindowAttribute(_hwnd, 38, ref none, 4);
            }
            Hide();
            if (restorePrevious && target != IntPtr.Zero && Native.IsWindow(target))
                Native.RestoreAndFocusForStartClose(target);

            _owner?.OnStartClosedNow();

            if (!restorePrevious && target != IntPtr.Zero)
            {
                // Если при закрытии «Пуск» фокус остался нигде/на скрытом меню — аккуратно возвращаем его предыдущему окну.
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (_launching) return;
                    IntPtr fg = GetForegroundWindow();
                    if (fg == IntPtr.Zero || fg == _hwnd)
                    {
                        if (Native.IsWindow(target) && !Native.IsIconic(target))
                            Native.SetForegroundWindow(target);
                    }
                    _owner?.OnStartClosedNow();
                });
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        /// <summary>Takes keyboard focus even when opened from the bar (which never activates) or the Win key.</summary>
        private void ForceForeground()
        {
            if (Native.SetForegroundWindow(_hwnd) && GetForegroundWindow() == _hwnd)
            {
                Activate();
                return;
            }
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            if (attached)
            {
                try { Native.SetForegroundWindow(_hwnd); }
                finally { AttachThreadInput(me, fgThread, false); }
            }
            if (GetForegroundWindow() != _hwnd)
                Native.FocusWithAltUnlock(_hwnd);
            Activate();
        }

        private void ShowView(FrameworkElement v)
        {
            HomeView.Visibility = v == HomeView ? Visibility.Visible : Visibility.Collapsed;
            SearchView.Visibility = v == SearchView ? Visibility.Visible : Visibility.Collapsed;
            PinPickerView.Visibility = v == PinPickerView ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================= apps & icons =================

        private static ImageSource LoadIconWithFallback(string parsing, int px)
        {
            if (string.IsNullOrWhiteSpace(parsing)) return null;
            ImageSource bmp = ShellApps.GetIcon(parsing, px);
            if (bmp != null) return bmp;

            string resolved = null;
            if (parsing.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(parsing))
            {
                resolved = PinnedImport.ResolveTarget(parsing);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    bmp = ShellApps.GetIcon(resolved, px);
                    if (bmp != null) return bmp;
                }
            }

            foreach (var cand in new[] { parsing, resolved })
            {
                if (string.IsNullOrWhiteSpace(cand)) continue;
                var info = new Native.SHFILEINFO();
                if (Native.SHGetFileInfo(cand, 0, ref info, (uint)Marshal.SizeOf(info), 0x100 /*ICON|LARGE*/) != IntPtr.Zero
                    && info.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        bmp = src;
                    }
                    catch { }
                    Native.DestroyIcon(info.hIcon);
                    if (bmp != null) return bmp;
                }
            }
            return null;
        }

        private static void CacheIcon(string key, ImageSource bmp)
        {
            if (bmp == null) return;
            if (_sharedIcons.Count > 512) _sharedIcons.Clear();
            _sharedIcons[key] = bmp;
        }

        private new ImageSource Icon(string parsing, int size = 32)
        {
            int px = (int)Math.Round(size * Math.Max(1, _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1));
            string key = parsing + "|" + px;
            if (_sharedIcons.TryGetValue(key, out var i)) return i;
            i = LoadIconWithFallback(parsing, px);
            CacheIcon(key, i);
            return i;
        }

        private void SetIconAsync(Image img, string parsing, int size = 32)
        {
            if (img == null || string.IsNullOrEmpty(parsing)) return;
            int px = (int)Math.Round(size * Math.Max(1, _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1));
            string key = parsing + "|" + px;
            if (_sharedIcons.TryGetValue(key, out var cached))
            {
                img.Source = cached;
                if (img.Tag is UIElement fb && cached != null) fb.Visibility = Visibility.Collapsed;
                return;
            }
            _iconQueue.Enqueue((img, parsing, px, Dispatcher));
            if (Interlocked.CompareExchange(ref _iconWorkerRunning, 1, 0) != 0) return;

            var th = new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        while (_iconQueue.TryDequeue(out var job))
                        {
                            string k = job.parsing + "|" + job.px;
                            if (!_sharedIcons.TryGetValue(k, out var bmp))
                            {
                                bmp = LoadIconWithFallback(job.parsing, job.px);
                                CacheIcon(k, bmp);
                            }
                            if (bmp != null)
                            {
                                var targetImg = job.img;
                                var loaded = bmp;
                                job.disp.BeginInvoke(DispatcherPriority.Background, () =>
                                {
                                    targetImg.Source = loaded;
                                    if (targetImg.Tag is UIElement fb) fb.Visibility = Visibility.Collapsed;
                                });
                            }
                        }
                        Interlocked.Exchange(ref _iconWorkerRunning, 0);
                        if (_iconQueue.IsEmpty || Interlocked.CompareExchange(ref _iconWorkerRunning, 1, 0) != 0)
                            break;
                    }
                }
                catch { Interlocked.Exchange(ref _iconWorkerRunning, 0); }
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        private static string AppParsing(string id) => @"shell:AppsFolder\" + id;

        public void Launch(string target, bool admin = false)
        {
            _launching = true;
            _prevFg = IntPtr.Zero;
            TaskbarHost.HoldAllBarsForClick(2200);
            try
            {
                var moveNewWindow = WindowTracker.CaptureWindowScreenMover(_owner?.CurrentScreen);
                Native.LaunchShellTarget(target, asAdmin: admin);
                moveNewWindow();
            }
            catch (Exception ex) { App.Log("start launch: " + ex.Message); }
        }

        private string NameOf(string pin)
        {
            if (pin.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                string id = pin.Substring(pin.IndexOf('\\') + 1);
                var found = ShellApps.All().FirstOrDefault(kv => string.Equals(kv.Value, id, StringComparison.OrdinalIgnoreCase)).Key;
                if (!string.IsNullOrEmpty(found)) return found;
                if (id.Contains("Photos", StringComparison.OrdinalIgnoreCase))
                    return Lang.Code == "ru" ? "Фотографии" : "Photos";
                return id;
            }
            return Path.GetFileNameWithoutExtension(pin);
        }

        private bool _syncingStartPins;

        /// <summary>
        /// Takes the pins of Windows' Start (while the user hasn't changed ours). If Windows can't tell,
        /// the Windows 11 default set is used. PowerShell Export-StartLayout runs strictly off the UI thread.
        /// </summary>
        private void EnsureDefaultPins()
        {
            const int layout = 2;
            if (T.StartLayoutVersion < layout)
            {
                T.StartPinned.Clear();
                T.StartColumns = 8; T.StartRows = 2; T.StartView = "Category";
                T.StartLayoutVersion = layout;
            }
            // Older settings: keep a list the user edited, replace the untouched default one.
            T.StartSyncWithWindows ??= T.StartPinned.Count == 0 || T.StartPinned.SequenceEqual(DefaultPins());
            if (T.StartSyncWithWindows == true && !_syncingStartPins)
            {
                _syncingStartPins = true;
                Task.Run(StartImport.Get).ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _syncingStartPins = false;
                        if (t.IsCompletedSuccessfully && t.Result is { Count: > 0 } windows && T.StartSyncWithWindows == true)
                        {
                            if (!T.StartPinned.SequenceEqual(windows))
                            {
                                T.StartPinned = new List<string>(windows);
                                T.StartRows = Math.Clamp((windows.Count + T.StartColumns - 1) / Math.Max(1, T.StartColumns), T.StartRows, 6);
                                T.Save();
                                _pinnedKey = null;
                                BuildPinned();
                            }
                        }
                    });
                });
            }
            if (T.StartPinned.Count > 0 || (T.StartPresets != null && T.StartPresets.Count > 0) || T.StartSyncWithWindows == false) return;
            T.StartPinned.AddRange(DefaultPins());
            T.Save();
        }

        private List<string> DefaultPins()
        {
            var pins = new List<string>();
            string[][] wanted =
            {
                new[] { "Microsoft Edge" }, new[] { "Outlook (new)", "Outlook", "Outlook (новый)" }, new[] { "Microsoft Store" },
                new[] { "Настройки", "Параметры", "Settings" }, new[] { "Фотографии", "Photos" },
                new[] { "Solitaire & Casual Games", "Microsoft Solitaire Collection" }, new[] { "Paint" },
                new[] { "Калькулятор", "Calculator" }, new[] { "Часы", "Clock" }, new[] { "Блокнот", "Notepad" },
                new[] { "Ножницы", "Snipping Tool" }, new[] { "Проводник", "File Explorer" }
            };
            var apps = ShellApps.All();
            foreach (var names in wanted)
                foreach (var n in names)
                    if (apps.TryGetValue(n, out var id)) { pins.Add(AppParsing(id)); break; }
            return pins;
        }

        internal void RefreshPinnedFromHost()
        {
            _pinnedKey = null;
            BuildPinned();
        }

        private void BuildPinned()
        {
            EnsureDefaultPins();
            TaskbarHost.EnsureStartPresets();
            if (StartPresetText != null)
                StartPresetText.Text = T.ActiveStartPreset ?? "Основной";
            PinnedGrid.Columns = Math.Clamp(T.StartColumns, 3, 10);
            PinnedGrid.Children.Clear();
            foreach (var pin in T.StartPinned)
            {
                var tile = MakeTile(pin, NameOf(pin));
                PinnedGrid.Children.Add(tile);
            }
            BuildPinnedFolders();
        }

        private static List<string> DefaultPinnedFolders() => new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        }.Where(Directory.Exists).ToList();

        private void PinStartFolder(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            if (T.StartPinnedFolders.Count == 0)
                T.StartPinnedFolders.AddRange(DefaultPinnedFolders());
            if (!T.StartPinnedFolders.Contains(dir, StringComparer.OrdinalIgnoreCase))
            {
                T.StartPinnedFolders.Add(dir);
                T.Save();
            }
            BuildPinnedFolders();
        }

        private void PinFolderBrowse_Click(object sender, RoutedEventArgs e)
        {
            _suppressDeactivate = true;
            _outsideWatcher?.Stop();
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Выберите папку для закрепления в Пуске",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                if (dlg.ShowDialog(this) == true && Directory.Exists(dlg.FolderName))
                {
                    PinStartFolder(dlg.FolderName);
                    if (PinPickerView.Visibility == Visibility.Visible)
                        PinPickerStatus.Text = $"Папка закреплена: {Path.GetFileName(dlg.FolderName.TrimEnd('\\'))}";
                }
            }
            finally
            {
                _suppressDeactivate = false;
                if (IsVisible)
                {
                    ForceForeground();
                    _outsideWatcher?.Start();
                }
            }
        }

        private void BuildPinnedFolders()
        {
            if (PinnedFoldersPanel == null) return;
            PinnedFoldersPanel.Children.Clear();
            var folders = T.StartPinnedFolders ?? new();
            if (folders.Count == 0)
                folders = DefaultPinnedFolders();

            var panelCm = new ContextMenu();
            var panelAdd = new MenuItem { Header = "Добавить папку...", Icon = Glyph("") };
            panelAdd.Click += (_, _) => PinFolderBrowse_Click(null, null);
            panelCm.Items.Add(panelAdd);
            var panelReset = new MenuItem { Header = "Восстановить стандартные папки", Icon = Glyph("") };
            panelReset.Click += (_, _) =>
            {
                T.StartPinnedFolders = DefaultPinnedFolders();
                T.Save();
                BuildPinnedFolders();
            };
            panelCm.Items.Add(panelReset);
            PinnedFoldersPanel.ContextMenu = panelCm;

            foreach (var dir in folders)
            {
                if (!Directory.Exists(dir)) continue;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock
                {
                    Text = "",
                    FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                    FontSize = 14,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(new TextBlock { Text = Path.GetFileName(dir.TrimEnd('\\')) is { Length: > 0 } n ? n : dir, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var btn = new Button
                {
                    Content = row,
                    Style = (Style)Resources["Tile"],
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(4, 2, 4, 2),
                    ToolTip = dir
                };
                string path = dir;
                btn.Click += (_, _) => { HideMenu(); Launch(path); };
                AttachFileDrag(btn, path);
                var cm = new ContextMenu();
                var addMore = new MenuItem { Header = "Добавить папку...", Icon = Glyph("") };
                addMore.Click += (_, _) => PinFolderBrowse_Click(null, null);
                cm.Items.Add(addMore);
                var toBar = new MenuItem { Header = "Закрепить как пилюлю на панели", Icon = Glyph("") };
                toBar.Click += (_, _) =>
                {
                    T.TaskbarFolders ??= new();
                    T.ShowFolderPills = true;
                    string fn = Path.GetFileName(path.TrimEnd('\\', '/'));
                    T.TaskbarFolders.Add(new TaskbarFolderGroup
                    {
                        Name = string.IsNullOrWhiteSpace(fn) ? path : fn,
                        Glyph = "\xE8B7",
                        FolderPath = path
                    });
                    T.Save();
                    TaskbarHost.RefreshFolderPills();
                    _owner?.RefreshSettingsUiIfOpen();
                };
                cm.Items.Add(toBar);
                var unpin = new MenuItem { Header = "Убрать папку", Icon = Glyph("") };
                unpin.Click += (_, _) =>
                {
                    if (T.StartPinnedFolders.Count == 0) T.StartPinnedFolders.AddRange(folders);
                    T.StartPinnedFolders.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
                    T.Save();
                    BuildPinnedFolders();
                };
                cm.Items.Add(unpin);
                btn.ContextMenu = cm;
                PinnedFoldersPanel.Children.Add(btn);
            }
        }

        private IntPtr StartWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DROPFILES = 0x0233;
            const int WM_ACTIVATE = 0x0006;
            if (msg == WM_ACTIVATE && (wParam.ToInt32() & 0xFFFF) == 0)
            {
                if (lParam != IntPtr.Zero && TaskbarHost.Bars.Any(b => b.Hwnd == lParam))
                {
                    _activatingOwnBar = true;
                    TaskbarHost.HoldAllBarsForClick(1500);
                }
            }
            else if (msg == WM_DROPFILES && wParam != IntPtr.Zero)
            {
                string[] files = Native.ReadDroppedPaths(wParam);
                if (files.Length > 0) Dispatcher.BeginInvoke(() => AddDroppedPaths(files));
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void AddDroppedPaths(string[] files)
        {
            if (files == null || files.Length == 0) return;
            bool folderChanged = false;
            foreach (var f in files)
            {
                if (Directory.Exists(f))
                {
                    if (!T.StartPinnedFolders.Contains(f, StringComparer.OrdinalIgnoreCase))
                    {
                        T.StartPinnedFolders.Add(f);
                        folderChanged = true;
                    }
                }
                else if (File.Exists(f) && !TaskbarHost.IsPinnedToStart(f))
                {
                    TaskbarHost.ToggleStartPin(f);
                }
            }
            if (folderChanged) { T.Save(); BuildPinnedFolders(); }
        }

        private List<(string name, string target)> _pinCatalogCache;

        private void StartPresetMenu_Click(object sender, RoutedEventArgs e)
        {
            TaskbarHost.EnsureStartPresets();
            var m = new ContextMenu { PlacementTarget = StartPresetBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var ws in T.StartPresets)
            {
                string wsName = ws.Name;
                bool active = string.Equals(wsName, T.ActiveStartPreset, StringComparison.OrdinalIgnoreCase);
                int cnt = active ? T.StartPinned.Count : (ws.Pins?.Count ?? 0);
                var mi = new MenuItem
                {
                    Header = $"{wsName} ({cnt})",
                    IsChecked = active
                };
                mi.Click += (_, _) => TaskbarHost.SwitchStartPreset(wsName);
                m.Items.Add(mi);
            }
            m.Items.Add(new Separator());
            var edit = new MenuItem { Header = "Настроить наборы...", Icon = Glyph("") };
            edit.Click += (_, _) => PinPicker_Click(null, null);
            m.Items.Add(edit);
            m.IsOpen = true;
        }

        private void PinPicker_Click(object sender, RoutedEventArgs e)
        {
            TaskbarHost.EnsureStartPresets();
            PinPickerStatus.Text = "";
            PinPickerSearchBox.Text = "";
            PinPickerSearchHint.Visibility = Visibility.Visible;
            NewPresetBar.Visibility = Visibility.Collapsed;
            BuildPinPickerList();
            ShowView(PinPickerView);
            PinPickerSearchBox.Focus();
        }

        private void PinPickerBack_Click(object sender, RoutedEventArgs e) => ShowView(HomeView);

        private void PinPickerSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            PinPickerSearchHint.Visibility = string.IsNullOrEmpty(PinPickerSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            BuildPinPickerList();
        }

        private void PinPickerDedupe_Click(object sender, RoutedEventArgs e)
        {
            int removed = TaskbarHost.DeduplicateStartPins();
            PinPickerStatus.Text = removed > 0
                ? $"Удалено дубликатов: {removed}"
                : "Дубликаты не найдены";
            BuildPinPickerList();
        }

        private void PinPickerSavePreset_Click(object sender, RoutedEventArgs e)
        {
            TaskbarHost.EnsureStartPresets();
            string cur = T.ActiveStartPreset ?? "Основной";
            TaskbarHost.SaveCurrentToStartPreset(cur);
            PinPickerStatus.Text = $"Сохранено в «{cur}» ({T.StartPinned.Count})";
            BuildPinPickerList();
        }

        private void PinPickerNewPreset_Click(object sender, RoutedEventArgs e)
        {
            NewPresetNameBox.Text = "";
            NewPresetNameHint.Visibility = Visibility.Visible;
            NewPresetBar.Visibility = NewPresetBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (NewPresetBar.Visibility == Visibility.Visible) NewPresetNameBox.Focus();
        }

        private void NewPresetName_TextChanged(object sender, TextChangedEventArgs e) =>
            NewPresetNameHint.Visibility = string.IsNullOrEmpty(NewPresetNameBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        private void NewPresetName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { CreatePresetFromBox(copyCurrent: true); e.Handled = true; }
        }

        private void NewPresetFromCurrent_Click(object sender, RoutedEventArgs e) => CreatePresetFromBox(copyCurrent: true);
        private void NewPresetEmpty_Click(object sender, RoutedEventArgs e) => CreatePresetFromBox(copyCurrent: false);
        private void NewPresetCancel_Click(object sender, RoutedEventArgs e) => NewPresetBar.Visibility = Visibility.Collapsed;

        private void CreatePresetFromBox(bool copyCurrent)
        {
            string name = (NewPresetNameBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                PinPickerStatus.Text = "Введите название набора";
                NewPresetNameBox.Focus();
                return;
            }
            TaskbarHost.CreateStartPreset(name, copyCurrent);
            NewPresetBar.Visibility = Visibility.Collapsed;
            PinPickerStatus.Text = copyCurrent
                ? $"Набор «{name}» сохранён ({T.StartPinned.Count})"
                : $"Создан пустой набор «{name}» — выберите программы ниже";
            BuildPinPickerList();
        }

        private void BuildStartPresetChips()
        {
            TaskbarHost.EnsureStartPresets();
            StartPresetsWrap.Children.Clear();
            foreach (var ws in T.StartPresets)
            {
                string wsName = ws.Name;
                bool active = string.Equals(wsName, T.ActiveStartPreset, StringComparison.OrdinalIgnoreCase);
                int cnt = active ? T.StartPinned.Count : (ws.Pins?.Count ?? 0);

                var tb = new TextBlock
                {
                    Text = (active ? "✓ " : "") + $"{wsName} ({cnt})",
                    FontSize = 12,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = (Brush)Resources[active ? "SAccent" : "SText"]
                };
                var btn = new Button
                {
                    Content = tb,
                    Style = (Style)Resources["Tile"],
                    Background = (Brush)Resources[active ? "SHover" : "SCard"],
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 0, 6, 6),
                    ToolTip = "ЛКМ — переключить набор, ПКМ — сохранить / очистить / удалить"
                };
                btn.Click += (_, _) =>
                {
                    TaskbarHost.SwitchStartPreset(wsName);
                    PinPickerStatus.Text = $"Активен: «{wsName}» ({T.StartPinned.Count})";
                    BuildPinPickerList();
                };

                var cm = new ContextMenu();
                var saveInto = new MenuItem { Header = $"Сохранить текущие в «{wsName}»", Icon = Glyph("") };
                saveInto.Click += (_, _) =>
                {
                    TaskbarHost.SaveCurrentToStartPreset(wsName);
                    PinPickerStatus.Text = $"Сохранено в «{wsName}» ({T.StartPinned.Count})";
                    BuildPinPickerList();
                };
                cm.Items.Add(saveInto);

                var clearItem = new MenuItem { Header = $"Очистить набор «{wsName}»", Icon = Glyph("") };
                clearItem.Click += (_, _) =>
                {
                    if (!active) TaskbarHost.SwitchStartPreset(wsName);
                    TaskbarHost.ClearActiveStartPresetPins();
                    PinPickerStatus.Text = $"Набор «{wsName}» очищен";
                    BuildPinPickerList();
                };
                cm.Items.Add(clearItem);

                var toBar = new MenuItem { Header = "Закрепить как пилюлю на панели", Icon = Glyph("") };
                toBar.Click += (_, _) =>
                {
                    T.TaskbarFolders ??= new();
                    T.ShowFolderPills = true;
                    var pins = (active ? T.StartPinned : ws.Pins)?.ToList() ?? new();
                    T.TaskbarFolders.Add(new TaskbarFolderGroup
                    {
                        Name = wsName,
                        Glyph = "\xE8F1",
                        Items = pins
                    });
                    T.Save();
                    TaskbarHost.RefreshFolderPills();
                    _owner?.RefreshSettingsUiIfOpen();
                    PinPickerStatus.Text = $"Пилюля «{wsName}» добавлена на панель";
                };
                cm.Items.Add(toBar);

                if (T.StartPresets.Count > 1)
                {
                    cm.Items.Add(new Separator());
                    var delItem = new MenuItem { Header = $"Удалить набор «{wsName}»", Icon = Glyph("") };
                    delItem.Click += (_, _) =>
                    {
                        if (TaskbarHost.DeleteStartPreset(wsName))
                        {
                            PinPickerStatus.Text = $"Удалён набор «{wsName}»";
                            BuildPinPickerList();
                        }
                    };
                    cm.Items.Add(delItem);
                }
                btn.ContextMenu = cm;
                StartPresetsWrap.Children.Add(btn);
            }
        }

        private void PinPickerBrowse_Click(object sender, RoutedEventArgs e)
        {
            _suppressDeactivate = true;
            _outsideWatcher?.Stop();
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Выберите программу или ярлык для закрепления в Пуске",
                    Filter = "Программы и ярлыки (*.lnk;*.exe;*.url)|*.lnk;*.exe;*.url|Все файлы (*.*)|*.*",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    DereferenceLinks = false
                };
                if (dlg.ShowDialog(this) == true)
                {
                    string chosen = dlg.FileName;
                    string resolved = chosen.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? PinnedImport.ResolveTarget(chosen)
                        : null;
                    if (!string.IsNullOrEmpty(resolved) && Directory.Exists(resolved))
                    {
                        PinStartFolder(resolved);
                        string fn = Path.GetFileName(resolved.TrimEnd('\\'));
                        PinPickerStatus.Text = $"Папка закреплена: {(string.IsNullOrEmpty(fn) ? resolved : fn)}";
                    }
                    else if (Directory.Exists(chosen))
                    {
                        PinStartFolder(chosen);
                        PinPickerStatus.Text = $"Папка закреплена: {Path.GetFileName(chosen.TrimEnd('\\'))}";
                    }
                    else if (File.Exists(chosen))
                    {
                        string match = TaskbarHost.FindStartPinMatch(chosen, checkTargetExe: true);
                        if (match == null) TaskbarHost.ToggleStartPin(chosen);
                        string name = Path.GetFileNameWithoutExtension(chosen);
                        PinPickerStatus.Text = match != null ? $"Уже закреплено: {name}" : $"Закреплено: {name}";
                    }
                }
            }
            finally
            {
                _suppressDeactivate = false;
                if (IsVisible)
                {
                    ForceForeground();
                    _outsideWatcher?.Start();
                }
                BuildPinPickerList();
            }
        }

        private List<(string name, string target)> GetPinCatalogApps()
        {
            if (_pinCatalogCache != null && ShellApps.IsReady) return _pinCatalogCache;
            var list = new List<(string name, string target)>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var enumOpts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
            foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) })
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", enumOpts))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext is not (".lnk" or ".exe" or ".url")) continue;
                        string name = Path.GetFileNameWithoutExtension(f);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (name.StartsWith("Удалить ", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("ReadMe", StringComparison.OrdinalIgnoreCase)) continue;
                        string k = TaskbarHost.StartPinKey(f);
                        if (seenKeys.Add(k)) list.Add((name, f));
                    }
                }
                catch { }
            }

            foreach (var kv in ShellApps.All())
            {
                string target = AppParsing(kv.Value);
                string k = TaskbarHost.StartPinKey(target);
                if (seenKeys.Add(k)) list.Add((kv.Key, target));
            }

            list.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.CurrentCultureIgnoreCase));
            if (ShellApps.IsReady) _pinCatalogCache = list;
            return list;
        }

        private static List<(string name, string target)> CollectDesktopApps()
        {
            var deskItems = new List<(string name, string target)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext is not (".lnk" or ".exe" or ".url")) continue;
                        if (seen.Add(f))
                        {
                            string name = Path.GetFileNameWithoutExtension(f);
                            deskItems.Add((string.IsNullOrWhiteSpace(name) ? Path.GetFileName(f) : name, f));
                        }
                    }
                }
                catch { }
            }
            deskItems.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.CurrentCultureIgnoreCase));
            return deskItems;
        }

        private void BuildPinPickerList()
        {
            PinPickerList.Children.Clear();
            string q = (PinPickerSearchBox?.Text ?? "").Trim();
            bool Matches((string name, string target) x) =>
                q.Length == 0 ||
                x.name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.target.Contains(q, StringComparison.OrdinalIgnoreCase);

            BuildStartPresetChips();

            int dups = TaskbarHost.CountStartPinDuplicates();
            PinPickerDedupeBtn.Visibility = dups > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (dups > 0) PinPickerDedupeText.Text = $"Убрать дубли ({dups})";

            var winTaskbar = PinnedImport.GetSystemPinned();
            var shownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var barFiltered = winTaskbar
                .Select(p => (name: Path.GetFileNameWithoutExtension(p), target: p))
                .Where(Matches)
                .ToList();
            if (barFiltered.Count > 0)
            {
                AddPinPickerSection($"Нижняя панель задач Windows ({barFiltered.Count})", barFiltered);
                foreach (var it in barFiltered) shownKeys.Add(TaskbarHost.StartPinKey(it.target));
            }

            var deskFiltered = CollectDesktopApps().Where(Matches).ToList();
            if (deskFiltered.Count > 0)
            {
                AddPinPickerSection($"Рабочий стол ({deskFiltered.Count})", deskFiltered);
                foreach (var it in deskFiltered) shownKeys.Add(TaskbarHost.StartPinKey(it.target));
            }

            var catalogFiltered = GetPinCatalogApps()
                .Where(it => Matches(it) && !shownKeys.Contains(TaskbarHost.StartPinKey(it.target)))
                .ToList();
            if (catalogFiltered.Count > 0)
            {
                int total = catalogFiltered.Count;
                var visible = q.Length == 0 && total > 80 ? catalogFiltered.Take(80).ToList() : catalogFiltered;
                string title = q.Length == 0 && total > 80
                    ? $"Все приложения (показано 80 из {total} — используйте поиск)"
                    : $"Все приложения ({total})";
                AddPinPickerSection(title, visible);
            }

            if (barFiltered.Count == 0 && deskFiltered.Count == 0 && catalogFiltered.Count == 0)
            {
                PinPickerList.Children.Add(new TextBlock
                {
                    Text = q.Length > 0
                        ? $"Ничего не найдено по запросу «{q}». Можно выбрать файл вручную через «Выбрать файл...»."
                        : "Ярлыки не найдены. Используйте кнопку «Выбрать файл...».",
                    Foreground = (Brush)Resources["SText2"],
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 12, 0, 0)
                });
            }
        }

        private void AddPinPickerSection(string title, List<(string name, string target)> items)
        {
            PinPickerList.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = (Brush)Resources["SText"],
                Margin = new Thickness(0, 8, 0, 8)
            });
            var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 10) };
            foreach (var it in items)
                grid.Children.Add(MakePinPickerCard(it.target, it.name));
            PinPickerList.Children.Add(grid);
        }

        private Button MakePinPickerCard(string path, string displayName = null)
        {
            string match = TaskbarHost.FindStartPinMatch(path);
            bool pinned = match != null;
            string name = !string.IsNullOrWhiteSpace(displayName) ? displayName : Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(path);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            SetIconAsync(img, path, 24);
            Grid.SetColumn(img, 0);
            row.Children.Add(img);

            var titleTb = new TextBlock
            {
                Text = name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 1);
            row.Children.Add(titleTb);

            var badge = new TextBlock
            {
                Text = pinned ? "✓ В Пуске" : "+ Закрепить",
                FontSize = 11,
                FontWeight = pinned ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)Resources[pinned ? "SAccent" : "SText2"],
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);

            var btn = new Button
            {
                Content = row,
                Style = (Style)Resources["Tile"],
                Background = (Brush)Resources["SCard"],
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(3),
                ToolTip = path
            };
            btn.Click += (_, _) =>
            {
                if (match != null)
                {
                    TaskbarHost.ToggleStartPin(match);
                    PinPickerStatus.Text = $"Откреплено: {name}";
                }
                else
                {
                    TaskbarHost.ToggleStartPin(path);
                    PinPickerStatus.Text = $"Закреплено: {name}";
                }
                BuildPinPickerList();
            };
            return btn;
        }

        private void Pinned_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddDroppedPaths(files);
        }

        private void PinnedFolders_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            bool changed = false;
            foreach (var f in files.Where(Directory.Exists))
            {
                if (!T.StartPinnedFolders.Contains(f, StringComparer.OrdinalIgnoreCase))
                {
                    T.StartPinnedFolders.Add(f);
                    changed = true;
                }
            }
            if (changed) { T.Save(); BuildPinnedFolders(); }
        }

        private Point _dragOrigin;
        private void AttachFileDrag(UIElement el, string path)
        {
            el.PreviewMouseLeftButtonDown += (_, e) => _dragOrigin = e.GetPosition(this);
            el.MouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed) return;
                Point cur = e.GetPosition(this);
                if (Math.Abs(cur.X - _dragOrigin.X) < 6 && Math.Abs(cur.Y - _dragOrigin.Y) < 6) return;
                if (File.Exists(path) || Directory.Exists(path))
                {
                    try { DragDrop.DoDragDrop(el, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link); }
                    catch { }
                }
            };
        }

        private Button MakeTile(string target, string name)
        {
            var iconHost = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 12, 0, 6) };
            var fallback = new TextBlock
            {
                Text = "\xE737",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 20, Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            fallback.SetResourceReference(TextBlock.ForegroundProperty, "SText");
            var img = new Image { Width = 32, Height = 32, Tag = fallback };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconHost.Children.Add(fallback);
            iconHost.Children.Add(img);
            SetIconAsync(img, target, 32);
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            panel.Children.Add(iconHost);
            // up to two lines, like "Solitaire & / Casual Games" in Windows
            panel.Children.Add(new TextBlock
            {
                Text = name, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 32, Margin = new Thickness(2, 0, 2, 6), MaxWidth = 92
            });
            var b = new Button { Content = panel, Style = (Style)Resources["Tile"], Height = 90, ToolTip = name,
                                 VerticalContentAlignment = VerticalAlignment.Top };
            b.Click += (_, _) => { HideMenu(); Launch(target); };
            if (!target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) AttachFileDrag(b, target);
            b.ContextMenu = AppMenu(target, name);
            return b;
        }

        /// <summary>Right-click menu of an app in Start.</summary>
        private ContextMenu AppMenu(string target, string name)
        {
            var m = new ContextMenu();
            m.Opened += (_, _) => PopulateAppMenu(m, target);
            return m;
        }

        private void PopulateAppMenu(ContextMenu m, string target)
        {
            m.Items.Clear();
            bool pinned = TaskbarHost.IsPinnedToStart(target);
            var startPin = new MenuItem { Header = pinned ? Lang.Get("Start_UnpinStart") : Lang.Get("Start_PinStart"), Icon = Glyph(pinned ? "" : "") };
            startPin.Click += (_, _) => TaskbarHost.ToggleStartPin(target);
            m.Items.Add(startPin);
            var bar = new MenuItem { Header = Lang.Get("Start_PinTaskbar"), Icon = Glyph("") };
            bar.Click += (_, _) => _owner.PinEntry(target);
            m.Items.Add(bar);
            if (!target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                var admin = new MenuItem { Header = Lang.Get("Start_RunAdmin"), Icon = Glyph("") };
                admin.Click += (_, _) => { HideMenu(); Launch(target, admin: true); };
                m.Items.Add(admin);
                var loc = new MenuItem { Header = Lang.Get("Start_OpenLocation"), Icon = Glyph("") };
                loc.Click += (_, _) => { HideMenu(); Process.Start("explorer.exe", $"/select,\"{target}\""); };
                m.Items.Add(loc);
            }
        }

        private static TextBlock Glyph(string g) =>
            new() { Text = g, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 16 };

        // ================= recommended (recent files) =================

        private List<(string target, DateTime when)> _cachedRecent = new();
        private long _cachedRecentTicks = -1;
        private int _recentVersion;

        private void BuildRecommended()
        {
            RecommendedGrid.Children.Clear();
            bool show = T.StartShowRecommended;
            RecommendedHeader.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            RecommendedGrid.Visibility = RecommendedHeader.Visibility;
            if (!show) return;

            int wanted = _showAllRecent ? 18 : 6;
            foreach (var (target, when) in _cachedRecent.Take(wanted))
                RecommendedGrid.Children.Add(MakeRecent(target, when));
            RecentToggleText.Text = _showAllRecent ? Lang.Get("Start_Collapse") : Lang.Get("Start_ShowAll");

            long ticks = 0;
            string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            try { ticks = Directory.GetLastWriteTime(recent).Ticks; } catch { }
            if (ticks == _cachedRecentTicks && _cachedRecent.Count >= wanted) return;

            int ver = ++_recentVersion;
            var th = new Thread(() =>
            {
                var list = new List<(string target, DateTime when)>();
                object wsh = null;
                try
                {
                    var type = Type.GetTypeFromProgID("WScript.Shell");
                    if (type != null) wsh = Activator.CreateInstance(type);
                    dynamic shell = wsh;
                    var files = new DirectoryInfo(recent).GetFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(30);
                    foreach (var f in files)
                    {
                        string target = null;
                        try
                        {
                            if (shell != null)
                            {
                                dynamic sc = shell.CreateShortcut(f.FullName);
                                target = sc.TargetPath as string;
                                if (sc != null && Marshal.IsComObject(sc)) Marshal.ReleaseComObject(sc);
                            }
                        }
                        catch { }
                        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target)) continue;
                        list.Add((target, f.LastWriteTime));
                        if (list.Count == 18) break;
                    }
                }
                catch { }
                finally
                {
                    if (wsh != null && Marshal.IsComObject(wsh)) Marshal.ReleaseComObject(wsh);
                }

                Dispatcher.BeginInvoke(() =>
                {
                    if (ver != _recentVersion) return;
                    _cachedRecent = list;
                    _cachedRecentTicks = ticks;
                    RecommendedGrid.Children.Clear();
                    if (!T.StartShowRecommended) return;
                    int limit = _showAllRecent ? 18 : 6;
                    foreach (var (target, when) in _cachedRecent.Take(limit))
                        RecommendedGrid.Children.Add(MakeRecent(target, when));
                    RecentToggleText.Text = _showAllRecent ? Lang.Get("Start_Collapse") : Lang.Get("Start_ShowAll");
                });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        private bool _showAllRecent;

        private void ShowAllRecent_Click(object sender, RoutedEventArgs e)
        {
            _showAllRecent = !_showAllRecent;
            BuildRecommended();
        }

        private Button MakeRecent(string path, DateTime when)
        {
            var img = new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0) };
            SetIconAsync(img, path, 32);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170, FontSize = 12 });
            text.Children.Add(new TextBlock { Text = Ago(when), FontSize = 12, Foreground = (Brush)Resources["SText2"] });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(img); row.Children.Add(text);
            var b = new Button
            {
                Content = row, Style = (Style)Resources["Tile"], Padding = new Thickness(14, 10, 8, 10), ToolTip = path,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            b.Click += (_, _) => { HideMenu(); Launch(path); };
            AttachFileDrag(b, path);
            return b;
        }

        private static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return Lang.Get("Start_JustNow");
            if (d.TotalMinutes < 60) return Lang.Format("Start_MinAgo", (int)d.TotalMinutes);
            if (d.TotalHours < 24) return Lang.Format("Start_HoursAgo", (int)d.TotalHours);
            if (d.TotalDays < 2) return Lang.Format("Start_YesterdayAt", t.ToString("HH:mm"));
            return t.ToString("d MMMM", Lang.Culture);
        }

        // ================= "Все": categories / grid / list =================

        private string _category; // drilled-in category key, or null

        // Windows sorts apps into categories from Store data we can't read; these keyword rules give the same groups.
        private static readonly (string key, string[] words)[] Categories =
        {
            ("Start_CatComm", new[] { "telegram", "discord", "whatsapp", "zoom", "teams", "skype", "viber", "slack", "почта", "mail", "outlook", "толк", "signal", "messenger" }),
            ("Start_CatGames", new[] { "steam", "xbox", "epic", "roblox", "minecraft", "solitaire", "game", "игр", "battle.net", "ubisoft", "ea app", "riot", "gog", "fishstrap", "bloxstrap" }),
            ("Start_CatCreative", new[] { "paint", "photo", "фото", "figma", "blender", "photoshop", "illustrator", "premiere", "obs", "davinci", "krita", "gimp", "clipchamp", "камера", "camera", "capcut", "audacity" }),
            ("Start_CatDev", new[] { "code", "studio", "python", "git", "terminal", "терминал", "node", "unity", "godot", "powershell", "cmd", "командная", "jetbrains", "rider", "pycharm", "sql", "docker", "wsl", "ubuntu", "claude", "chatgpt", "codex", "cursor" }),
            ("Start_CatEnt", new[] { "spotify", "netflix", "music", "музык", "media", "player", "плеер", "video", "видео", "кино", "twitch", "youtube", "vlc", "яндекс" }),
            ("Start_CatProd", new[] { "edge", "chrome", "firefox", "opera", "browser", "браузер", "word", "excel", "powerpoint", "onenote", "office", "notion", "obsidian", "todo", "календар", "calendar", "проводник", "explorer" }),
            ("Start_CatTools", new[] { "калькулятор", "calculator", "блокнот", "notepad", "ножницы", "snipping", "настройки", "параметры", "settings", "диспетчер", "task manager", "часы", "clock", "панель управления", "control", "store", "магазин", "amd", "nvidia", "realtek", "warp", "proxy", "архив", "7-zip", "winrar", "удален", "remote", "безопасность", "security", "справк", "help", "tips", "советы" }),
        };

        private static string CategoryOf(string name)
        {
            string n = name.ToLowerInvariant();
            foreach (var (key, words) in Categories)
                if (words.Any(w => n.Contains(w))) return key;
            return "Start_CatOther";
        }

        private List<(string name, string target)> AllApps() =>
            ShellApps.All().OrderBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(kv => (kv.Key, AppParsing(kv.Value))).ToList();

        private void View_Click(object sender, RoutedEventArgs e)
        {
            var m = new ContextMenu { PlacementTarget = ViewButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (key, label) in new[]
            {
                ("Category", Lang.Get("Start_ViewCategory")),
                ("Grid", Lang.Get("Start_ViewGrid")),
                ("List", Lang.Get("Start_ViewList"))
            })
            {
                var it = new MenuItem { Header = label, Icon = T.StartView == key ? Glyph("") : null };
                it.Click += (_, _) => { T.StartView = key; _category = null; T.Save(); BuildAll(); };
                m.Items.Add(it);
            }
            m.IsOpen = true;
        }

        private void BuildAll()
        {
            AllPanel.Children.Clear();
            ViewText.Text = Lang.Get("Start_ViewPrefix") + (T.StartView == "Grid" ? Lang.Get("Start_ViewGrid") : T.StartView == "List" ? Lang.Get("Start_ViewList") : Lang.Get("Start_ViewCategory"));
            var apps = AllApps();

            if (_category != null)
            {
                var back = new Button { Style = (Style)Resources["LinkBtn"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0, 0, 8) };
                var bp = new StackPanel { Orientation = Orientation.Horizontal };
                bp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                bp.Children.Add(new TextBlock { Text = Lang.Get(_category), FontWeight = FontWeights.SemiBold });
                back.Content = bp;
                back.Click += (_, _) => { _category = null; BuildAll(); };
                AllPanel.Children.Add(back);
                AddGrid(apps.Where(a => CategoryOf(a.name) == _category).ToList());
                return;
            }

            switch (T.StartView)
            {
                case "Grid": AddGrid(apps); break;
                case "List": AddList(apps); break;
                default: AddCategories(apps); break;
            }
        }

        /// <summary>Windows 11 category cards: 4 per row, 2×2 icons and the name.</summary>
        private void AddCategories(List<(string name, string target)> apps)
        {
            var grid = new UniformGrid { Columns = 4 };
            var groups = apps.GroupBy(a => CategoryOf(a.name))
                .OrderBy(g => g.Key == "Start_CatOther" ? 1 : 0).ThenByDescending(g => g.Count());
            foreach (var g in groups)
            {
                var icons = new UniformGrid { Columns = 2, Rows = 2, Width = 112, Height = 112, Margin = new Thickness(0, 16, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };
                var items = g.ToList();
                for (int i = 0; i < Math.Min(4, items.Count); i++)
                {
                    var (name, target) = items[i];
                    // 4th slot shows a mini 2×2 of the rest when there are more apps (like Windows)
                    if (i == 3 && items.Count > 4)
                    {
                        var mini = new UniformGrid { Columns = 2, Rows = 2, Width = 32, Height = 32 };
                        foreach (var (n2, t2) in items.Skip(3).Take(4))
                        {
                            var mi = new Image { Width = 14, Height = 14 };
                            SetIconAsync(mi, t2, 16);
                            mini.Children.Add(mi);
                        }
                        var more = new Button { Content = mini, Style = (Style)Resources["Tile"], Padding = new Thickness(10) };
                        string cat = g.Key;
                        more.Click += (_, _) => { _category = cat; BuildAll(); };
                        icons.Children.Add(more);
                        break;
                    }
                    var catImg = new Image { Width = 32, Height = 32 };
                    SetIconAsync(catImg, target, 32);
                    var b = new Button
                    {
                        Content = catImg,
                        Style = (Style)Resources["Tile"], Padding = new Thickness(10), ToolTip = name
                    };
                    b.Click += (_, _) => { HideMenu(); Launch(target); };
                    b.ContextMenu = AppMenu(target, name);
                    icons.Children.Add(b);
                }
                var label = new TextBlock
                {
                    Text = Lang.Get(g.Key), FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(8, 0, 8, 14), Foreground = (Brush)Resources["SText"]
                };
                var stack = new StackPanel();
                stack.Children.Add(icons);
                stack.Children.Add(label);
                var card = new Border { Style = (Style)Resources["Card"], Child = stack, Cursor = Cursors.Hand };
                string key = g.Key;
                label.MouseLeftButtonUp += (_, _) => { _category = key; BuildAll(); };
                grid.Children.Add(card);
            }
            AllPanel.Children.Add(grid);
        }

        private void AddGrid(List<(string name, string target)> apps)
        {
            var grid = new UniformGrid { Columns = Math.Clamp(T.StartColumns, 3, 10) };
            foreach (var (name, target) in apps) grid.Children.Add(MakeTile(target, name));
            AllPanel.Children.Add(grid);
        }

        private void AddList(List<(string name, string target)> apps)
        {
            string letter = null;
            foreach (var (name, target) in apps)
            {
                string first = name.Length > 0 && char.IsLetter(name[0]) ? char.ToUpper(name[0]).ToString() : "#";
                if (first != letter)
                {
                    letter = first;
                    AllPanel.Children.Add(new TextBlock
                    {
                        Text = letter, Margin = new Thickness(20, 12, 0, 4), FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)Resources["SText"]
                    });
                }
                var img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 14, 0) };
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(img);
                row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var b = new Button { Content = row, Style = (Style)Resources["Tile"], Padding = new Thickness(20, 6, 8, 6), HorizontalContentAlignment = HorizontalAlignment.Left };
                b.Click += (_, _) => { HideMenu(); Launch(target); };
                b.ContextMenu = AppMenu(target, name);
                AllPanel.Children.Add(b);
                SetIconAsync(img, target, 24); // load lazily off UI thread
            }
        }

        // ================= footer =================

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            string tag = (string)((FrameworkElement)sender).Tag;
            HideMenu();
            if (tag == "explorer") Launch("explorer.exe");
            else Launch(tag);
        }

        private static bool UpdatePending()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
                return k != null;
            }
            catch { return false; }
        }

        // ================= search =================

        private static readonly (string key, string target, string glyph)[] SettingsPages =
        {
            ("WinSet_Settings", "ms-settings:", ""),
            ("WinSet_Bluetooth", "ms-settings:bluetooth", ""),
            ("WinSet_Network", "ms-settings:network", ""),
            ("WinSet_Wifi", "ms-settings:network-wifi", ""),
            ("WinSet_Display", "ms-settings:display", ""),
            ("WinSet_Sound", "ms-settings:sound", ""),
            ("WinSet_Notifications", "ms-settings:notifications", ""),
            ("WinSet_Personalization", "ms-settings:personalization", ""),
            ("WinSet_Background", "ms-settings:personalization-background", ""),
            ("WinSet_Colors", "ms-settings:colors", ""),
            ("WinSet_Themes", "ms-settings:themes", ""),
            ("WinSet_Apps", "ms-settings:appsfeatures", ""),
            ("WinSet_Startup", "ms-settings:startupapps", ""),
            ("WinSet_DefaultApps", "ms-settings:defaultapps", ""),
            ("WinSet_Accounts", "ms-settings:yourinfo", ""),
            ("WinSet_DateTime", "ms-settings:dateandtime", ""),
            ("WinSet_Language", "ms-settings:regionlanguage", ""),
            ("WinSet_Privacy", "ms-settings:privacy", ""),
            ("WinSet_Update", "ms-settings:windowsupdate", ""),
            ("WinSet_Power", "ms-settings:powersleep", ""),
            ("WinSet_Storage", "ms-settings:storagesense", ""),
            ("WinSet_Mouse", "ms-settings:mousetouchpad", ""),
            ("WinSet_Keyboard", "ms-settings:keyboard", ""),
            ("WinSet_Gaming", "ms-settings:gaming-gamemode", ""),
            ("WinSet_ControlPanel", "control.exe", ""),
            ("WinSet_TaskManager", "taskmgr.exe", ""),
        };

        private void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = SearchBox.Text.Trim();
            Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchCts?.Cancel();
            if (q.Length == 0) { ShowView(HomeView); return; }
            ShowView(SearchView);

            var results = new List<ResultEntry>();
            string lq = q.ToLowerInvariant();

            // 1. Быстрые команды (>)
            if (q.StartsWith(">"))
            {
                AddLauncherCommands(q.Substring(1).Trim(), results);
                ResultsList.ItemsSource = results;
                if (results.Count > 0) ResultsList.SelectedIndex = 0;
                return;
            }

            // 2. Встроенный калькулятор (= или математическое выражение)
            string mathExpr = q.StartsWith("=") ? q.Substring(1).Trim() : q;
            bool looksLikeMath = q.StartsWith("=") ||
                (mathExpr.Any(char.IsDigit) && mathExpr.IndexOfAny(new[] { '+', '-', '*', '/', '^', '%' }) >= 0);
            double calcVal = 0;
            int mathStatus = looksLikeMath ? TryEvalMathStatus(mathExpr, out calcVal) : 0;
            if (mathStatus == 1)
            {
                string valStr = double.IsInteger(calcVal) && Math.Abs(calcVal) <= 9007199254740992.0
                    ? ((long)calcVal).ToString()
                    : calcVal.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
                results.Add(new ResultEntry
                {
                    Title = $"= {valStr}",
                    Subtitle = "Калькулятор · Нажмите чтобы скопировать",
                    Glyph = "",
                    Run = () => { try { Clipboard.SetText(valStr); } catch { } }
                });
            }
            else if (mathStatus == -1)
            {
                results.Add(new ResultEntry
                {
                    Title = Lang.Get("Calc_DivZero"),
                    Subtitle = mathExpr,
                    Glyph = "",
                    Run = () => { }
                });
            }

            string appSub = Lang.Get("Start_ResApp");
            string setSub = Lang.Get("Start_ResSettings");
            string sysSub = Lang.Get("Start_ResSysSettings");

            // Apps: starts-with first, then contains (also matches word starts: "vs" → "Visual Studio").
            var apps = ShellApps.All()
                .Select(kv => (name: kv.Key, id: kv.Value, score: Score(kv.Key, lq)))
                .Where(a => a.score > 0).OrderByDescending(a => a.score).ThenBy(a => a.name.Length).Take(8);
            foreach (var a in apps)
            {
                string target = AppParsing(a.id);
                results.Add(new ResultEntry { Title = a.name, Subtitle = appSub, Icon = Icon(target), Run = () => Launch(target), PinKey = target });
            }

            // Our own settings + Windows settings pages
            if ("панель задач customtaskbar настройки панели taskbar settings панель завдань".Contains(lq)
                || lq.Contains("панел") || lq.Contains("taskbar"))
            {
                ImageSource barSetIcon = null;
                try { barSetIcon = BitmapFrame.Create(new Uri("pack://application:,,,/settings.ico")); } catch { }
                results.Add(new ResultEntry
                {
                    Title = Lang.Get("Start_ResBarSettings"),
                    Subtitle = setSub,
                    Icon = barSetIcon,
                    Glyph = barSetIcon == null ? "" : null,
                    Run = () => _owner.OpenSettings()
                });
            }
            foreach (var s in SettingsPages.Where(s => Lang.Get(s.key).ToLowerInvariant().Contains(lq)).Take(5))
            {
                string target = s.target;
                results.Add(new ResultEntry { Title = Lang.Get(s.key), Subtitle = sysSub, Glyph = s.glyph, Run = () => Launch(target) });
            }

            if (T.StartSearchWeb)
                results.Add(new ResultEntry
                {
                    Title = Lang.Format("Start_ResWebFmt", q), Subtitle = Lang.Get("Start_ResWebSub"), Glyph = "",
                    Run = () => Launch("https://www.bing.com/search?q=" + Uri.EscapeDataString(q))
                });

            ResultsList.ItemsSource = results;
            if (results.Count > 0) ResultsList.SelectedIndex = 0;

            // Files from the Windows search index, in the background.
            if (T.StartSearchFiles && q.Length >= 2)
            {
                var cts = _searchCts = new CancellationTokenSource();
                Task.Run(() => SearchFiles(q), cts.Token).ContinueWith(t =>
                {
                    if (cts.IsCancellationRequested || !t.IsCompletedSuccessfully || t.Result == null || t.Result.Count == 0) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        int insertAt = results.FindLastIndex(r => r.Subtitle == appSub || r.Subtitle == setSub || r.Subtitle == sysSub) + 1;
                        var files = t.Result.Select(f => new ResultEntry
                        {
                            Title = Path.GetFileName(f), Subtitle = Path.GetDirectoryName(f), Icon = Icon(f),
                            Run = () => Launch(f)
                        }).ToList();
                        results.InsertRange(insertAt, files);
                        int sel = Math.Max(0, ResultsList.SelectedIndex);
                        ResultsList.ItemsSource = null;
                        ResultsList.ItemsSource = results;
                        ResultsList.SelectedIndex = sel;
                    });
                });
            }
        }

        private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit",
            "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "sihost", "explorer"
        };

        private void AddLauncherCommands(string cmd, List<ResultEntry> results)
        {
            string l = cmd.ToLowerInvariant();
            if (l.StartsWith("kill"))
            {
                string target = cmd.Length > 4 ? cmd.Substring(4).Trim() : "";
                int selfPid = Environment.ProcessId;
                var procs = Process.GetProcesses();
                try
                {
                    foreach (var p in procs
                        .Where(p =>
                        {
                            try
                            {
                                if (p.Id == selfPid || p.SessionId == 0) return false;
                                if (ProtectedProcesses.Contains(p.ProcessName)) return false;
                                return string.IsNullOrEmpty(target) || p.ProcessName.Contains(target, StringComparison.OrdinalIgnoreCase);
                            }
                            catch { return false; }
                        })
                        .OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0; } })
                        .Take(8))
                    {
                        string pname = p.ProcessName;
                        int pid = p.Id;
                        results.Add(new ResultEntry
                        {
                            Title = $"kill {pname} (PID {pid})",
                            Subtitle = Lang.Get("Cmd_KillProcess"),
                            Glyph = "",
                            Run = () => { try { using var proc = Process.GetProcessById(pid); proc.Kill(); } catch { } }
                        });
                    }
                }
                finally
                {
                    foreach (var p in procs)
                        try { p.Dispose(); } catch { }
                }
                return;
            }

            var cmds = new (string name, string desc, string glyph, Action run)[]
            {
                ("restart", Lang.Get("Cmd_RestartDesc"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false })),
                ("shutdown", Lang.Get("Cmd_ShutdownDesc"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false })),
                ("sleep", Lang.Get("Cmd_SleepDesc"), "", () => SetSuspendState(false, false, false)),
                ("lock", Lang.Get("Cmd_LockDesc"), "", () => LockWorkStation()),
                ("settings", Lang.Get("Cmd_SettingsDesc"), "", () => _owner.OpenSettings()),
                ("plugins", Lang.Get("Cmd_PluginsDesc"), "", () => Process.Start(new ProcessStartInfo(PluginHost.PluginsFolder) { UseShellExecute = true })),
                (Lang.Get("Cmd_KillSyntax"), Lang.Get("Cmd_KillDesc"), "", () => { })
            };
            foreach (var c in cmds.Where(x => string.IsNullOrEmpty(l) || x.name.Contains(l)))
                results.Add(new ResultEntry { Title = ">" + c.name, Subtitle = c.desc, Glyph = c.glyph, Run = c.run });
        }

        private static int TryEvalMathStatus(string expr, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(expr)) return 0;
            try
            {
                string s = expr.Replace(',', '.').Replace(" ", "");
                int idx = 0;
                double ParseExpr()
                {
                    double v = ParseTerm();
                    while (idx < s.Length && (s[idx] == '+' || s[idx] == '-'))
                    {
                        char op = s[idx++];
                        double r = ParseTerm();
                        v = op == '+' ? v + r : v - r;
                    }
                    return v;
                }
                double ParseTerm()
                {
                    double v = ParsePower();
                    while (idx < s.Length && (s[idx] == '*' || s[idx] == '/' || s[idx] == '%'))
                    {
                        char op = s[idx++];
                        double r = ParsePower();
                        if ((op == '/' || op == '%') && r == 0) throw new DivideByZeroException();
                        v = op == '*' ? v * r : op == '/' ? v / r : v % r;
                    }
                    return v;
                }
                double ParsePower()
                {
                    double v = ParseUnary();
                    if (idx < s.Length && s[idx] == '^') { idx++; v = Math.Pow(v, ParsePower()); }
                    return v;
                }
                double ParseUnary()
                {
                    if (idx < s.Length && s[idx] == '-') { idx++; return -ParseUnary(); }
                    if (idx < s.Length && s[idx] == '+') { idx++; return ParseUnary(); }
                    return ParseAtom();
                }
                double ParseAtom()
                {
                    if (idx < s.Length && s[idx] == '(')
                    {
                        idx++;
                        double v = ParseExpr();
                        if (idx >= s.Length || s[idx] != ')') throw new Exception();
                        idx++;
                        return v;
                    }
                    if (idx < s.Length && char.IsLetter(s[idx]))
                    {
                        int st = idx;
                        while (idx < s.Length && char.IsLetter(s[idx])) idx++;
                        string fn = s.Substring(st, idx - st).ToLowerInvariant();
                        if (fn == "pi") return Math.PI;
                        if (fn == "e") return Math.E;
                        double arg = ParseAtom();
                        return fn switch
                        {
                            "sqrt" => Math.Sqrt(arg),
                            "sin" => Math.Sin(arg),
                            "cos" => Math.Cos(arg),
                            "abs" => Math.Abs(arg),
                            "round" => Math.Round(arg),
                            _ => throw new Exception()
                        };
                    }
                    int start = idx;
                    while (idx < s.Length && (char.IsDigit(s[idx]) || s[idx] == '.')) idx++;
                    if (start == idx) throw new Exception();
                    return double.Parse(s.Substring(start, idx - start), System.Globalization.CultureInfo.InvariantCulture);
                }
                result = ParseExpr();
                return (idx == s.Length && !double.IsNaN(result) && !double.IsInfinity(result)) ? 1 : 0;
            }
            catch (DivideByZeroException) { return -1; }
            catch { return 0; }
        }

        private static int Score(string name, string q)
        {
            string n = name.ToLowerInvariant();
            if (n == q) return 100;
            if (n.StartsWith(q)) return 80;
            if (n.Split(' ', '-', '.').Any(w => w.StartsWith(q))) return 60;
            var initials = new string(n.Split(' ', '-').Where(w => w.Length > 0).Select(w => w[0]).ToArray());
            if (q.Length >= 2 && initials.StartsWith(q)) return 50;
            if (n.Contains(q)) return 30;
            return 0;
        }

        /// <summary>File names from the Windows search index (same index Windows search uses).</summary>
        private static List<string> SearchFiles(string q)
        {
            var list = new List<string>();
            object connObj = null, rsObj = null;
            try
            {
                var progType = Type.GetTypeFromProgID("ADODB.Connection");
                if (progType == null) return list;
                connObj = Activator.CreateInstance(progType);
                dynamic conn = connObj;
                conn.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
                string safe = q.Replace("'", "''").Replace("%", "").Replace("[", "");
                // ItemPathDisplay is localized ("C:\Пользователи\…") and doesn't exist on disk → use ItemUrl.
                string sql = "SELECT TOP 6 System.ItemUrl FROM SystemIndex " +
                             $"WHERE System.ItemNameDisplay LIKE '%{safe}%' AND SCOPE='file:' AND System.FileAttributes <> 16 " +
                             "ORDER BY System.DateModified DESC";
                rsObj = conn.Execute(sql);
                dynamic rs = rsObj;
                while (!(bool)rs.EOF)
                {
                    string url = rs.Fields.Item("System.ItemUrl").Value as string; // "file:C:/Users/…"
                    if (!string.IsNullOrEmpty(url) && url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    {
                        string path = url.Substring(5).Replace('/', '\\');
                        if (File.Exists(path)) list.Add(path);
                    }
                    rs.MoveNext();
                }
            }
            catch (Exception ex) { App.Log("file search: " + ex.Message); }
            finally
            {
                try { if (rsObj != null) { ((dynamic)rsObj).Close(); if (Marshal.IsComObject(rsObj)) Marshal.ReleaseComObject(rsObj); } } catch { }
                try { if (connObj != null) { ((dynamic)connObj).Close(); if (Marshal.IsComObject(connObj)) Marshal.ReleaseComObject(connObj); } } catch { }
            }
            return list;
        }

        private void Search_KeyDown(object sender, KeyEventArgs e)
        {
            if (SearchView.Visibility != Visibility.Visible) return;
            int n = ResultsList.Items.Count;
            if (e.Key == Key.Down && n > 0) { ResultsList.SelectedIndex = (ResultsList.SelectedIndex + 1) % n; ResultsList.ScrollIntoView(ResultsList.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Up && n > 0) { ResultsList.SelectedIndex = (ResultsList.SelectedIndex - 1 + n) % n; ResultsList.ScrollIntoView(ResultsList.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Enter && ResultsList.SelectedItem is ResultEntry r) { HideMenu(); r.Run?.Invoke(); e.Handled = true; }
        }

        private void Results_Click(object sender, MouseButtonEventArgs e)
        {
            var dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not ListBoxItem)
                dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(dep)
                    : LogicalTreeHelper.GetParent(dep);
            if (dep is ListBoxItem lbi && lbi.DataContext is ResultEntry r) { HideMenu(); r.Run?.Invoke(); }
        }

        private void Results_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (ResultsList.ContextMenu is not ContextMenu m) { e.Handled = true; return; }
            var dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not ListBoxItem) dep = VisualTreeHelper.GetParent(dep);
            var entry = (dep as ListBoxItem)?.DataContext as ResultEntry ?? ResultsList.SelectedItem as ResultEntry;
            if (entry == null || string.IsNullOrWhiteSpace(entry.PinKey)) { e.Handled = true; return; }
            if (dep is ListBoxItem lbi) lbi.IsSelected = true;
            PopulateAppMenu(m, entry.PinKey);
        }

        // ================= user & power =================

        [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserNameEx(int format, System.Text.StringBuilder name, ref uint size);

        private void LoadUser()
        {
            string name = Environment.UserName;
            try
            {
                var sb = new System.Text.StringBuilder(256); uint size = 256;
                if (GetUserNameEx(3 /*NameDisplay*/, sb, ref size) && sb.Length > 0) name = sb.ToString();
            }
            catch { }
            UserName.Text = name;
            try
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                string pic = Registry.GetValue($@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}", "Image96", null) as string;
                if (pic != null && File.Exists(pic))
                    UserPicture.Fill = new ImageBrush(new BitmapImage(new Uri(pic))) { Stretch = Stretch.UniformToFill };
            }
            catch { }
        }

        private void User_Click(object sender, RoutedEventArgs e) { HideMenu(); Launch("ms-settings:yourinfo"); }

        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint flags, uint reason);
        [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

        private void Power_Click(object sender, RoutedEventArgs e)
        {
            var m = new ContextMenu { PlacementTarget = PowerButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            void Add(string text, string glyph, Action a)
            {
                var it = new MenuItem { Header = text, Icon = Glyph(glyph) };
                it.Click += (_, _) => { HideMenu(); a(); };
                m.Items.Add(it);
            }
            Add(Lang.Get("Start_PowerLock"), "", () => LockWorkStation());
            Add(Lang.Get("Start_PowerSignOut"), "", () => ExitWindowsEx(0, 0));
            m.Items.Add(new Separator());
            Add(Lang.Get("Start_PowerSleep"), "", () => SetSuspendState(false, false, false));
            Add(Lang.Get("Start_PowerShutdown"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }));
            Add(Lang.Get("Start_PowerRestart"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }));
            if (UpdatePending())
            {
                // like Windows: when an update waits for a restart, offer to install it
                m.Items.Add(new Separator());
                Add(Lang.Get("Start_PowerUpdShutdown"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }));
                Add(Lang.Get("Start_PowerUpdRestart"), "", () => Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }));
            }
            m.IsOpen = true;
        }
    }
}
