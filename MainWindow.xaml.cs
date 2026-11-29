using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CustomTaskbar
{
    public partial class MainWindow : Window
    {
        private const int HotkeyId = 1;

        private IntPtr _hwnd;
        private uint _taskbarCreatedMsg;
        private bool _hotkey, _closed;
        private Theme _theme;
        private readonly string _device;
        private System.Windows.Forms.Screen _screen;
        private WindowTracker _tracker;
        private readonly System.Collections.ObjectModel.ObservableCollection<TaskItem> _barItems = new();
        private readonly System.Collections.Generic.Dictionary<TaskItem, TaskItem> _barItemCache = new();
        private Action _trackerRefreshed;
        private NewYearEffect _newYear;
        private PreviewWindow _preview;
        private PeekOverlay _peek;
        private static SettingsWindow _settings; // one for the whole app
        private bool _usingSystem, _fullscreenHidden;
        internal bool IsPrimary { get; private set; }
        internal bool IsFullscreenHidden => _fullscreenHidden;
        internal bool QuietClose { get; set; }
        private CalendarWeatherWindow _calendarPopup;
        private QuickTogglesWindow _quickPopup;
        private System.Collections.Generic.List<(ITaskbarPlugin plugin, FrameworkElement ui)> _plugins = new();
        private PluginContext _pluginCtx;
        private string _lastPomodoroText, _lastWeatherShort, _lastWorkspaceText;
        private int _lastNotifCount = -1;
        internal string DeviceName => _device;
        internal System.Drawing.Rectangle MonitorBounds => _screen?.Bounds ?? System.Drawing.Rectangle.Empty;
        private Native.RECT _barRect;      // our bar, screen px
        private Native.RECT _workArea;     // work area we set, screen px
        private double _scale = 1;

        private readonly DispatcherTimer _fastTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly DispatcherTimer _autoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
        private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly DispatcherTimer _desktopPeekTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DispatcherTimer _workAreaTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private FrameworkElement _hoverButton;
        private string _lastClockText, _lastDateText, _lastClockTip;
        private int _lastLangId = -1;
        private string _lastNetGlyph, _lastNetTip, _lastVolGlyph, _lastVolTip, _lastBatText, _lastBatTip;
        private string _lastCpuText, _lastRamText, _lastNetDownText, _lastNetUpText;
        private string _lastMediaTitle, _lastMediaArtist, _lastMediaGlyph;
        private bool? _lastUpdatePending, _lastHasBattery, _lastMediaVisible, _lastMediaArtistVisible;

        public MainWindow() : this(System.Windows.Forms.Screen.PrimaryScreen, null) { }

        public MainWindow(System.Windows.Forms.Screen screen, Theme theme)
        {
            _screen = screen ?? System.Windows.Forms.Screen.PrimaryScreen;
            _device = _screen.DeviceName;
            IsPrimary = _screen.Primary;
            _theme = theme ?? TaskbarHost.Theme ?? Theme.Load();
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
            Closed += (_, _) => OnBarClosed();
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); try { _theme.Save(); } catch { } };
            _workAreaTimer.Tick += (_, _) => { _workAreaTimer.Stop(); EnsureWorkArea(); };
        }

        internal void UseTheme(Theme theme) => _theme = theme;

        internal void RequestSave() { _saveTimer.Stop(); _saveTimer.Start(); }

        /// <summary>A bar goes away (monitor unplugged or exit): stop everything that still points at it.</summary>
        private void OnBarClosed()
        {
            _closed = true;
            foreach (var timer in new[] { _fastTimer, _slowTimer, _widgetTimer, _autoHideTimer, _desktopPeekTimer, _hoverTimer, _hideTimer, _switchTimer, _workAreaTimer })
                timer?.Stop();
            if (_saveTimer.IsEnabled)
            {
                _saveTimer.Stop();
                try { _theme.Save(); } catch (Exception ex) { Log(ex); }
            }
            DetachFullscreen();
            DetachTray();
            DetachPreview();
            if (_tracker != null && _trackerRefreshed != null) _tracker.Refreshed -= _trackerRefreshed;
            _newYear?.SetActive(false);
            if (_settings != null && _settings.BelongsTo(this)) { CloseQuietly(_settings); _settings = null; }
            _start?.HideMenu(); // hide first: closing a visible Start would try to hide itself while closing
            CloseQuietly(_start);
            CloseQuietly(_preview);
            CloseQuietly(_peek);
            CloseQuietly(_calendarPopup);
            CloseQuietly(_quickPopup);
            ReleaseHotkey();
            WindowTracker.Ignored.Remove(_hwnd);
            TaskbarHost.NotifyClosed(this);
        }

        private static void CloseQuietly(Window w)
        {
            try { w?.Close(); } catch (InvalidOperationException) { /* already closing */ }
        }

        internal void BindScreen(System.Windows.Forms.Screen screen)
        {
            if (screen == null) return;
            _screen = screen;
            IsPrimary = screen.Primary;
            if (IsPrimary) EnsureHotkey(); else ReleaseHotkey();
            _autoY = -1; // the screen may have moved or changed size
            if (_hwnd == IntPtr.Zero) return;
            UpdateIconSize();
            if (!_usingSystem) PositionBar();
        }

        private static void Log(Exception ex) => App.Log(ex.ToString());

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));

            HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
            WindowTracker.Ignored.Add(_hwnd);
            _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
            if (IsPrimary) EnsureHotkey();

            bool ownsTracker = TaskbarHost.Tracker == null;
            if (ownsTracker)
            {
                // The Windows taskbar is still visible here: copy its current order (and pins).
                if (IsPrimary && _theme.SyncOrderWithWindows) SyncFromWindows();
                ShellHost.Start();
                WindowTracker.IconPx = IconPixels();
                _tracker = new WindowTracker(_hwnd);
                TaskbarHost.Tracker = _tracker;
                _tracker.OrderChanged += () => TaskbarHost.RequestSave();
                _tracker.SetPinned(_theme.Pinned, _theme.Unpinned);
                _tracker.SetOrder(_theme.Order);
            }
            else _tracker = TaskbarHost.Tracker;

            _newYear = new NewYearEffect(EventLayer, compact: true);
            _trackerRefreshed = SyncBarItems;
            _tracker.Refreshed += _trackerRefreshed;
            TaskList.ItemsSource = _barItems;
            SyncBarItems();
            TaskList.PreviewMouseWheel += TaskList_Wheel;
            InitTray();
            InitPreview();
            InitFullscreen();
            InitStart();
            TelemetryService.UpdateConfig(_theme);

            ApplyTheme();
            // A monitor plugged in while the Windows taskbar is shown: the window is created but stays hidden.
            if (TaskbarHost.UsingSystem) _usingSystem = true;
            else SwitchToOurs(fromInit: true);

            _fastTimer.Tick += (_, _) => { if (IsPrimary) _tracker.Refresh(); UpdateClock(); UpdateLanguage(); };
            _slowTimer.Tick += (_, _) =>
            {
                if (_usingSystem) return;
                if (IsPrimary) SystemTaskbar.EnsureHidden();
                UpdateFullscreen();
                if (!_fullscreenHidden) KeepOnTop();
                EnsureWorkArea();
                UpdateStatusIcons();
                RefreshTray();
            };
            _widgetTimer.Tick += (_, _) =>
            {
                if (IsPrimary) PomodoroService.Step();
                UpdateWidgets();
                TickPlugins();
            };
            LoadPluginsUi();
            _autoHideTimer.Tick += (_, _) => AutoHideStep();
            _desktopPeekTimer.Tick += (_, _) => { _desktopPeekTimer.Stop(); PeekDesktop(true); };
            UpdateClock(); UpdateLanguage(); UpdateStatusIcons(); UpdateWidgets();
            _fastTimer.Start();
            _slowTimer.Start();
            _widgetTimer.Start();
        }

        // ================= Theme / settings =================

        private static Color C(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch { return Colors.Black; }
        }

        /// <summary>Called by the settings window after every change. Refreshes every monitor.</summary>
        public void ApplySettings(bool pinnedChanged = false)
        {
            if (TaskbarHost.Bars.Count == 0) { ApplySettingsCore(pinnedChanged); return; }
            TaskbarHost.RefreshAll(pinnedChanged);
            TaskbarHost.RequestSave();
        }

        /// <summary>Apply the shared theme on this bar only.</summary>
        internal void ApplySettingsCore(bool pinnedChanged)
        {
            if (_tracker == null) return;
            if (pinnedChanged)
            {
                _tracker.SetPinned(_theme.Pinned, _theme.Unpinned);
                _tracker.SetOrder(_theme.Order);
            }
            SyncBarItems();
            ApplyTheme();
            if (!_usingSystem && _hwnd != IntPtr.Zero) PositionBar(debounceWorkArea: true);
            RefreshTray();
            UpdateClock();
            UpdateWidgets();
            UpdateFullscreen();
            _start?.ApplyLive();
            if (IsPrimary) { _saveTimer.Stop(); _saveTimer.Start(); }
        }

        private MonitorConfig MonCfg() =>
            _theme?.MonitorConfigs != null && _device != null && _theme.MonitorConfigs.TryGetValue(_device, out var mc) ? mc : null;

        private void SyncBarItems()
        {
            if (_closed || _tracker == null) return;
            string mode = MonCfg()?.AppsMode;
            if (string.IsNullOrEmpty(mode)) mode = _theme.MultiMonitorAppsMode;
            _tracker.SyncMonitorItems(_barItems, _barItemCache, _device, IsPrimary, mode);
        }

        public Theme CurrentTheme => _theme;

        public void ReplaceTheme(Theme t)
        {
            TaskbarHost.SetTheme(t);
            if (TaskbarHost.Bars.Count == 0) { _theme = t; ApplySettingsCore(true); return; }
            TaskbarHost.RefreshAll(pinnedChanged: true);
        }

        private void ApplyTheme()
        {
            var t = _theme;
            var mc = MonCfg();
            double effHeight = mc?.Height ?? t.Height;
            bool effTray = mc?.ShowTray ?? t.ShowTray;
            bool effWidgets = mc?.ShowWidgets ?? t.ShowWidgets;

            var fg = C(t.Foreground);
            string accent = t.UseSystemAccent ? Theme.SystemIndicator(t.LightTheme) : t.Accent;
            var accentBrush = new SolidColorBrush(C(accent));
            Resources["Fg"] = new SolidColorBrush(fg);
            Resources["Fg2"] = new SolidColorBrush(Color.FromArgb(0xB3, fg.R, fg.G, fg.B));
            Resources["AccentBrush"] = accentBrush;
            Resources["HoverBrush"] = new SolidColorBrush(C(t.HoverBackground));
            Resources["ActiveBrush"] = new SolidColorBrush(C(t.ActiveBackground));
            Resources["IconSize"] = t.IconSize;
            Resources["ButtonWidth"] = t.ButtonWidth;
            Resources["TitleMaxWidth"] = t.TitleMaxWidth;
            Resources["TitleVisibility"] = t.ShowTitles ? Visibility.Visible : Visibility.Collapsed;
            Resources["RunningTips"] = !t.Previews;
            bool island = t.ButtonStyle == "Island";
            bool classic = t.ButtonStyle == "Classic";
            double pill = Math.Max(10, Math.Min(22, effHeight / 2.0 - 4));
            Resources["ButtonCorner"] = new CornerRadius(classic ? 0 : island ? pill : 4);
            Resources["TrayCorner"] = new CornerRadius(classic ? 0 : island ? 14 : 4);
            Resources["ButtonInset"] = classic ? new Thickness(0) : island ? new Thickness(3, 6, 3, 6) : new Thickness(0, 4, 0, 4);
            byte pillShade = (byte)(t.LightTheme ? 0 : 0xFF);
            Brush pillBg = island ? new SolidColorBrush(Color.FromArgb(0x18, pillShade, pillShade, pillShade)) : Brushes.Transparent;
            QuickButton.Background = pillBg;
            ClockButton.Background = pillBg;
            if (OverflowBorder != null)
                OverflowBorder.CornerRadius = new CornerRadius(island ? 22 : classic ? 2 : 8);

            // Menus and tooltips (Application-wide so popups and context menus follow the user's theme).
            var app = Application.Current.Resources;
            bool light = t.LightTheme;
            bool customBg = !string.Equals(t.BackgroundMode, "Auto", StringComparison.OrdinalIgnoreCase);
            var barBg = C(t.Background);
            var menuBgColor = customBg
                ? Color.FromRgb(barBg.R, barBg.G, barBg.B)
                : (light ? Color.FromRgb(0xF9, 0xF9, 0xF9) : Color.FromRgb(0x2C, 0x2C, 0x2C));
            app["MenuBg"] = new SolidColorBrush(menuBgColor);
            app["MenuFg"] = new SolidColorBrush(fg);
            app["MenuFg2"] = new SolidColorBrush(Color.FromArgb(0xB8, fg.R, fg.G, fg.B));
            app["MenuHover"] = new SolidColorBrush(C(t.HoverBackground));
            app["MenuBorder"] = new SolidColorBrush(Surface.ThemeBorder(t, minAlpha: 0x44));
            app["MenuLine"] = new SolidColorBrush(Color.FromArgb(0x1F, fg.R, fg.G, fg.B));

            FontSize = t.FontSize;
            try { FontFamily = new FontFamily(t.FontFamily); } catch { }

            WidgetsButton.Visibility = Vis(effWidgets);
            SearchButton.Visibility = Vis(t.ShowSearch);
            TaskViewButton.Visibility = Vis(t.ShowTaskView);
            LangButton.Visibility = Vis(t.ShowLanguage);
            PinnedTray.Visibility = Vis(effTray);
            ToggleButton.Visibility = Vis(t.ShowToggleButton);
            ClockButton.Visibility = Vis(t.ShowClock || t.ShowBell);
            ClockText.Visibility = Vis(t.ShowClock);
            DateText.Visibility = Vis(t.ShowClock && t.ShowDate);
            BellBox.Visibility = Vis(t.ShowBell || t.ShowNotificationCount);
            BellBox.Margin = new Thickness(t.ShowClock ? 10 : 0, 0, 0, 0);
            ShowDesktopBox.Visibility = Vis(t.ShowDesktopButton);
            MediaWidgetBox.Visibility = Visibility.Collapsed;
            StatsWidgetBox.Visibility = Vis(t.WidgetStats);
            NetWidgetBox.Visibility = Vis(t.WidgetNetSpeed);
            WeatherWidgetBox.Visibility = Vis(t.WidgetWeather);
            PomodoroWidgetBox.Visibility = Vis(t.WidgetPomodoro);
            WorkspaceWidgetBox.Visibility = Vis(t.WidgetWorkspace);

            ApplyZoneLayout();
            ApplyBackground();
            UpdateIconSize();
            if (_preview != null)
            {
                _preview.PeekEnabled = t.PeekOnPreview;
                _preview.Animations = t.Animations;
                _preview.PreviewStyle = t.PreviewStyle ?? "Default";
                if (_peek != null) _peek.Animations = t.Animations;
                _preview.ApplyTheme(t, accentBrush, new SolidColorBrush(fg));
            }
            _quickPopup?.ApplyLiveTheme(t);
            _calendarPopup?.ApplyLiveTheme(t);
            _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(t.PreviewDelay, 0, 3000) + 1);
            UpdateWinKeyHook();
            ApplyAutoStart(t.AutoStart);
            ApplyLocalization();
            UpdateEventEffect();
        }

        private void ApplyZoneLayout()
        {
            var map = new System.Collections.Generic.Dictionary<string, UIElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["Apps"] = MainGroup,
                ["Media"] = MediaWidgetBox,
                ["Stats"] = StatsWidgetBox,
                ["Net"] = NetWidgetBox,
                ["Weather"] = WeatherWidgetBox,
                ["Pomodoro"] = PomodoroWidgetBox,
                ["Workspace"] = WorkspaceWidgetBox,
                ["Plugins"] = PluginsHost,
                ["Tray"] = TrayBox,
                ["Quick"] = QuickButton,
                ["Clock"] = ClockButton
            };

            foreach (var p in new[] { ZoneLeftPanel, ZoneCenterPanel, ZoneRightPanel })
                p.Children.Clear();

            var placed = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void PlaceList(System.Collections.Generic.List<string> ids, Panel target)
            {
                if (ids == null) return;
                foreach (var id in ids)
                {
                    if (placed.Contains(id) || !map.TryGetValue(id, out var el)) continue;
                    placed.Add(id);
                    target.Children.Add(el);
                }
            }

            PlaceList(_theme.ZoneLeft, ZoneLeftPanel);
            PlaceList(_theme.ZoneCenter, ZoneCenterPanel);
            PlaceList(_theme.ZoneRight, ZoneRightPanel);
            foreach (var kv in map)
                if (!placed.Contains(kv.Key)) ZoneCenterPanel.Children.Add(kv.Value);

            bool centerApps = string.Equals(_theme.Alignment, "center", StringComparison.OrdinalIgnoreCase) &&
                              ZoneLeftPanel.Children.Contains(MainGroup) && ZoneLeftPanel.Children.Count == 1;
            if (centerApps)
            {
                ZoneLeftPanel.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumnSpan(ZoneLeftPanel, 3);
                Panel.SetZIndex(ZoneLeftPanel, -1);
            }
            else
            {
                ZoneLeftPanel.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetColumnSpan(ZoneLeftPanel, 1);
                Panel.SetZIndex(ZoneLeftPanel, 0);
            }
        }

        private void ApplyLocalization()
        {
            MenuTaskManager.Header = Lang.Get("Bar_TaskManager");
            MenuSettings.Header = Lang.Get("Bar_Settings");
            MenuWinBar.Header = Lang.Get("Bar_WinBar");
            MenuExit.Header = Lang.Get("Bar_Exit");
            WidgetsButton.ToolTip = Lang.Get("Bar_Widgets");
            StartButton.ToolTip = Lang.Get("Bar_Start");
            SearchButton.ToolTip = Lang.Get("Bar_Search");
            TaskViewButton.ToolTip = Lang.Get("Bar_TaskView");
            MediaPrevBtn.ToolTip = Lang.Get("Bar_PrevTrack");
            MediaNextBtn.ToolTip = Lang.Get("Bar_NextTrack");
            ChevronButton.ToolTip = Lang.Get("Bar_ShowHidden");
            UpdateButton.ToolTip = Lang.Get("Bar_UpdatePending");
            ToggleButton.ToolTip = Lang.Get("Bar_ToggleTip");
            if (_trayIcon != null) _trayIcon.Text = Lang.Get("Bar_TrayRestore");
            _lastClockTip = null;
            _lastLangId = -1;
            _lastNetTip = _lastVolTip = _lastBatTip = _lastCpuText = _lastRamText = null;
        }

        private void UpdateEventEffect() =>
            _newYear?.SetActive(!_usingSystem && !_fullscreenHidden &&
                                string.Equals(_theme.EventEffect, "NewYear", StringComparison.OrdinalIgnoreCase));

        private static Visibility Vis(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

        private int IconPixels()
        {
            double scale = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1;
            return (int)Math.Round(_theme.IconSize * (scale > 0 ? scale : 1));
        }

        /// <summary>Re-load icons when the icon size changed (exact-size icons look like Windows').</summary>
        private void UpdateIconSize()
        {
            // One shared icon bitmap; the primary monitor picks the raster size.
            if (!IsPrimary) return;
            int px = IconPixels();
            if (px == WindowTracker.IconPx || _tracker == null) return;
            WindowTracker.IconPx = px;
            _tracker.ClearIconCache();
            _tracker.SetPinned(_theme.Pinned, _theme.Unpinned);
            _tracker.SetOrder(_theme.Order);
        }

        private void ApplyBackground()
        {
            var t = _theme;
            var c = C(t.Background);
            var radius = new CornerRadius(t.CornerRadius);
            foreach (var b in new[] { BgLayer, ImageLayer, DimLayer }) b.CornerRadius = radius;

            bool floating = t.FloatingMargin > 0 || t.CornerRadius > 0;
            TopLine.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
            TopLine.Background = new SolidColorBrush(C(t.BorderColor));
            BgLayer.BorderBrush = new SolidColorBrush(C(t.BorderColor));
            BgLayer.BorderThickness = floating ? new Thickness(1) : new Thickness(0);
            ImageLayer.Background = null;
            DimLayer.Opacity = 0;

            var hit = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // keeps the bar clickable where it's transparent
            Color? acrylic = null;
            switch (t.BackgroundMode)
            {
                case "Solid":
                    BgLayer.Background = new SolidColorBrush(c.A == 0 ? Color.FromArgb(1, c.R, c.G, c.B) : c);
                    break;
                case "Acrylic":
                    BgLayer.Background = hit; acrylic = c;
                    break;
                case "Transparent":
                    BgLayer.Background = hit;
                    break;
                case "Gradient":
                    var c2 = C(t.Background2);
                    BgLayer.Background = new LinearGradientBrush(c, c2, t.GradientAngle);
                    if (c.A < 255 || c2.A < 255) acrylic = Color.FromArgb(1, 0, 0, 0); // blur behind see-through gradients
                    break;
                case "Image":
                    BgLayer.Background = new SolidColorBrush(c);
                    ImageLayer.Background = LoadImageBrush(t);
                    DimLayer.Opacity = Math.Clamp(t.ImageDim, 0, 1);
                    break;
                default: // Auto = like Windows: acrylic when transparency effects are on
                    if (Theme.SystemTransparency()) { BgLayer.Background = hit; acrylic = c; }
                    else BgLayer.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                    break;
            }
            if (_hwnd != IntPtr.Zero) Backdrop.SetAcrylic(_hwnd, acrylic);
        }

        private string _imageKey;
        private Brush _imageBrush;

        private Brush LoadImageBrush(Theme t)
        {
            // Don't re-read the file on every settings change (slider drags).
            string key = $"{t.BackgroundImage}|{t.ImageStretch}|{t.ImageOpacity}|{t.Height}";
            if (key == _imageKey) return _imageBrush;
            _imageKey = key;
            _imageBrush = LoadImageBrushCore(t);
            return _imageBrush;
        }

        private Brush LoadImageBrushCore(Theme t)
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
                var brush = new ImageBrush(img) { Opacity = Math.Clamp(t.ImageOpacity, 0, 1) };
                switch (t.ImageStretch)
                {
                    case "Fill": brush.Stretch = Stretch.Fill; break;
                    case "Uniform": brush.Stretch = Stretch.Uniform; break;
                    case "Tile":
                        brush.Stretch = Stretch.Uniform;
                        brush.TileMode = TileMode.Tile;
                        brush.ViewportUnits = BrushMappingMode.Absolute;
                        double h = t.Height, w = img.PixelHeight > 0 ? img.PixelWidth * h / img.PixelHeight : h;
                        brush.Viewport = new Rect(0, 0, w, h);
                        break;
                    default: brush.Stretch = Stretch.UniformToFill; break;
                }
                return brush;
            }
            catch (Exception ex) { Log(ex); return null; }
        }

        private (int, int, int) _lastShape;
        private static bool? _autoStartApplied;

        private static void ApplyAutoStart(bool on)
        {
            if (_autoStartApplied == on) return;
            _autoStartApplied = on;
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (run == null) return;
                if (on) run.SetValue("CustomTaskbar", $"\"{Environment.ProcessPath}\"");
                else if (run.GetValue("CustomTaskbar") != null) run.DeleteValue("CustomTaskbar");
            }
            catch { }
        }

        // ================= Clock, language, status icons =================

        private void UpdateClock()
        {
            var now = DateTime.Now;
            var dtf = CultureInfo.CurrentCulture.DateTimeFormat;
            string clockStr;
            try
            {
                string fmt = _theme.ShowSeconds ? dtf.LongTimePattern : _theme.ClockFormat;
                clockStr = now.ToString(fmt);
            }
            catch (FormatException) { clockStr = now.ToString("HH:mm"); }

            if (clockStr != _lastClockText)
            {
                _lastClockText = clockStr;
                ClockText.Text = clockStr;
            }
            string dateStr = now.ToString(_theme.DateFormat);
            if (dateStr != _lastDateText)
            {
                _lastDateText = dateStr;
                DateText.Text = dateStr;
                string tip = now.ToString("dddd, ", Lang.Culture) + now.ToString("D", Lang.Culture);
                if (tip != _lastClockTip) { _lastClockTip = tip; ClockButton.ToolTip = tip; }
            }
        }

        private void UpdateLanguage()
        {
            try
            {
                uint tid = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
                int langId = (int)(Native.GetKeyboardLayout(tid).ToInt64() & 0xFFFF);
                if (langId == 0 || langId == _lastLangId) return;
                _lastLangId = langId;
                var ci = new CultureInfo(langId);
                LangText.Text = ci.TwoLetterISOLanguageName switch
                {
                    "ru" => "РУС",
                    "en" => "ENG",
                    "uk" => "УКР",
                    _ => ci.ThreeLetterISOLanguageName.ToUpperInvariant()
                };
                LangButton.ToolTip = ci.NativeName;
            }
            catch { }
        }

        private void UpdateStatusIcons()
        {
            var snap = TelemetryService.Current;
            bool upd = snap.UpdatePending && _theme.ShowTray;
            if (_lastUpdatePending != upd)
            {
                _lastUpdatePending = upd;
                UpdateButton.Visibility = Vis(upd);
            }

            string netGlyph = snap.NetIsWifi ? "" : snap.NetUpConnected ? "" : "";
            if (_lastNetGlyph != netGlyph) { _lastNetGlyph = netGlyph; NetGlyph.Text = netGlyph; }
            string netTip = !snap.NetUpConnected ? Lang.Get("Status_NoNet")
                : Lang.Format("Status_NetOk", snap.NetAdapterName);
            if (_lastNetTip != netTip) { _lastNetTip = netTip; NetGlyph.ToolTip = netTip; }

            ApplyVolumeGlyph(snap.AudioState);

            // Battery (laptops only)
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            bool hasBattery = !ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                              && ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown;
            if (_lastHasBattery != hasBattery)
            {
                _lastHasBattery = hasBattery;
                BatteryGlyph.Visibility = Vis(hasBattery);
            }
            if (hasBattery)
            {
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                int idx = Math.Clamp((int)Math.Round(pct / 10.0), 0, 10);
                string bGlyph = ((char)((charging ? 0xEBAB : 0xEBA0) + idx)).ToString();
                if (_lastBatText != bGlyph) { _lastBatText = bGlyph; BatteryGlyph.Text = bGlyph; }
                string bTip = Lang.Format("Status_Battery", pct) + (charging ? Lang.Get("Status_Charging") : "");
                if (_lastBatTip != bTip) { _lastBatTip = bTip; BatteryGlyph.ToolTip = bTip; }
            }
        }

        private void ApplyVolumeGlyph((int volume, bool muted)? vol)
        {
            if (vol is (int v, bool muted))
            {
                string g = muted ? "" : v == 0 ? "" : v < 34 ? "" : v < 67 ? "" : "";
                if (_lastVolGlyph != g) { _lastVolGlyph = g; VolumeGlyph.Text = g; }
                string tip = muted ? Lang.Get("Status_Muted") : Lang.Format("Status_Volume", v);
                if (_lastVolTip != tip) { _lastVolTip = tip; VolumeGlyph.ToolTip = tip; }
            }
        }

        private void Update_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); } catch { }
        }

        private void Volume_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (!_theme.WheelVolume) return;
            Audio.Change(e.Delta > 0 ? 2 : -2);
            ApplyVolumeGlyph(Audio.Get());
            e.Handled = true;
        }

        // ================= Widgets =================

        private void UpdateWidgets()
        {
            var snap = TelemetryService.Current;
            if (_theme.WidgetStats)
            {
                string cpu = Lang.Format("Widget_Cpu", snap.Cpu);
                if (_lastCpuText != cpu) { _lastCpuText = cpu; CpuText.Text = cpu; }
                string ram = Lang.Format("Widget_Ram", snap.Ram);
                if (_lastRamText != ram) { _lastRamText = ram; RamText.Text = ram; }
            }
            if (_theme.WidgetNetSpeed)
            {
                string dn = "↓ " + SystemStats.Speed(snap.NetDown);
                if (_lastNetDownText != dn) { _lastNetDownText = dn; NetDownText.Text = dn; }
                string up = "↑ " + SystemStats.Speed(snap.NetUp);
                if (_lastNetUpText != up) { _lastNetUpText = up; NetUpText.Text = up; }
            }
            if (_theme.WidgetMedia)
            {
                var m = snap.Media;
                bool vis = m != null;
                if (_lastMediaVisible != vis) { _lastMediaVisible = vis; MediaWidgetBox.Visibility = Vis(vis); }
                if (m is var (title, artist, playing))
                {
                    if (_lastMediaTitle != title) { _lastMediaTitle = title; MediaTitle.Text = title; }
                    if (_lastMediaArtist != artist) { _lastMediaArtist = artist; MediaArtist.Text = artist; }
                    bool aVis = !string.IsNullOrWhiteSpace(artist);
                    if (_lastMediaArtistVisible != aVis) { _lastMediaArtistVisible = aVis; MediaArtist.Visibility = Vis(aVis); }
                    string mGlyph = playing ? "" : "";
                    if (_lastMediaGlyph != mGlyph) { _lastMediaGlyph = mGlyph; MediaPlayGlyph.Text = mGlyph; }
                }
            }
            else if (_lastMediaVisible != false)
            {
                _lastMediaVisible = false;
                MediaWidgetBox.Visibility = Visibility.Collapsed;
            }

            if (_theme.WidgetWeather)
            {
                string ws = string.IsNullOrEmpty(snap.WeatherShort) ? "☀ ..." : snap.WeatherShort;
                if (_lastWeatherShort != ws) { _lastWeatherShort = ws; WeatherShortText.Text = ws; }
            }
            if (_theme.WidgetPomodoro)
            {
                string pt = PomodoroService.DisplayText();
                if (_lastPomodoroText != pt) { _lastPomodoroText = pt; PomodoroText.Text = pt; }
            }
            if (_theme.WidgetWorkspace)
            {
                string wt = "📁 " + (_theme.ActiveWorkspace ?? "Default");
                if (_lastWorkspaceText != wt) { _lastWorkspaceText = wt; WorkspaceText.Text = wt; }
            }
            if (_theme.ShowNotificationCount)
            {
                int cnt = snap.DndActive ? 0 : snap.UnreadNotifications;
                if (_lastNotifCount != cnt)
                {
                    _lastNotifCount = cnt;
                    NotifBadge.Visibility = cnt > 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (cnt > 0) NotifCountText.Text = cnt > 99 ? "99+" : cnt.ToString();
                }
            }
            else if (_lastNotifCount != 0)
            {
                _lastNotifCount = 0;
                NotifBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void MediaPrev_Click(object sender, RoutedEventArgs e) => TelemetryService.Media.Previous();
        private void MediaPlay_Click(object sender, RoutedEventArgs e) { TelemetryService.Media.PlayPause(); UpdateWidgets(); }
        private void MediaNext_Click(object sender, RoutedEventArgs e) => TelemetryService.Media.Next();

        // ================= Placement =================

        private void RefreshScreen()
        {
            var match = System.Windows.Forms.Screen.AllScreens
                .FirstOrDefault(s => string.Equals(s.DeviceName, _device, StringComparison.OrdinalIgnoreCase));
            if (match != null) _screen = match;
        }

        private void PositionBar() => PositionBar(debounceWorkArea: false);

        private void PositionBar(bool debounceWorkArea)
        {
            if (_hwnd == IntPtr.Zero || _closed) return;
            RefreshScreen();
            var bounds = _screen.Bounds;
            var mc = MonCfg();
            // DPI of the target monitor, not of wherever the window currently is.
            _scale = Native.DpiScaleAt(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            if (_scale <= 0) _scale = 1;
            int effH = mc?.Height ?? (int)_theme.Height;
            int effM = mc?.FloatingMargin ?? (int)_theme.FloatingMargin;
            int effR = mc?.CornerRadius ?? (int)_theme.CornerRadius;
            bool effAutoHide = mc?.AutoHide ?? _theme.AutoHide;

            int h = (int)Math.Round(effH * _scale);
            int m = (int)Math.Round(effM * _scale);

            _barRect = new Native.RECT
            {
                Left = bounds.Left + m,
                Top = bounds.Bottom - m - h,
                Right = bounds.Right - m,
                Bottom = bounds.Bottom - m
            };
            // Auto-hide: windows use the whole screen (like Windows' auto-hide taskbar).
            _workArea = new Native.RECT
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Right = bounds.Right,
                Bottom = effAutoHide ? bounds.Bottom : bounds.Bottom - h - m * 2
            };

            int top = effAutoHide && !_autoShown ? bounds.Bottom - (int)(2 * _scale) : _barRect.Top;
            uint flags = Native.SWP_NOACTIVATE | (_fullscreenHidden ? 0 : Native.SWP_SHOWWINDOW);
            // Twice: moving to a monitor with another DPI makes WPF resize the window after the first call.
            for (int pass = 0; pass < 2; pass++)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _barRect.Left, top, _barRect.Right - _barRect.Left, h, flags);

            int radius = (int)Math.Round(effR * _scale);
            var shape = (_barRect.Right - _barRect.Left, h, radius);
            if (shape != _lastShape) { Backdrop.RoundRegion(_hwnd, shape.Item1, h, radius); _lastShape = shape; }
            if (debounceWorkArea) { _workAreaTimer.Stop(); _workAreaTimer.Start(); }
            else { _workAreaTimer.Stop(); EnsureWorkArea(); }

            if (effAutoHide)
            {
                if (!_autoHideTimer.IsEnabled) _autoY = _barRect.Top;
                _autoHideTimer.Start();
            }
            else
            {
                _autoHideTimer.Stop();
                _autoShown = true;
                _autoY = -1;
            }
        }

        private void EnsureHotkey()
        {
            if (!IsPrimary || _hwnd == IntPtr.Zero || _hotkey) return;
            // Ctrl+Alt+T is often taken by other apps; Ctrl+Alt+B ("bar") is the switch.
            _hotkey = Native.RegisterHotKey(_hwnd, HotkeyId, 0x1 | 0x2 | 0x4000, 0x42 /*Ctrl+Alt+B*/);
            if (!_hotkey) App.Log("Ctrl+Alt+B is already used by another program");
        }

        internal void ReleaseHotkey()
        {
            if (!_hotkey || _hwnd == IntPtr.Zero) { _hotkey = false; return; }
            Native.UnregisterHotKey(_hwnd, HotkeyId);
            _hotkey = false;
        }

        /// <summary>Maximized windows end exactly at the top of our bar, on every monitor.</summary>
        private void EnsureWorkArea()
        {
            if (_usingSystem || _closed || _hwnd == IntPtr.Zero) return;
            WorkArea.Set(_screen, _workArea);
        }

        private void KeepOnTop()
        {
            if (_hwnd == IntPtr.Zero || _closed) return;
            if ((_start?.IsVisible ?? false) || (_preview?.IsVisible ?? false) || OverflowPopup.IsOpen
                || (BarMenu?.IsOpen ?? false) || (_quickPopup?.IsVisible ?? false) || (_calendarPopup?.IsVisible ?? false))
                return;

            const long WS_EX_TOPMOST = 0x8;
            const uint GW_HWNDPREV = 3;
            bool isTopmost = (Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;
            if (isTopmost)
            {
                IntPtr prev = Native.GetWindow(_hwnd, GW_HWNDPREV);
                if (prev == IntPtr.Zero || (Native.GetWindowLongPtr(prev, Native.GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0)
                    return; // уже в topmost-слое, не дёргаем DWM каждые 2 секунды
            }
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x1 | 0x2 | Native.SWP_NOACTIVATE);
        }

        // ---- auto-hide: slides down leaving a 2px strip, comes back when the mouse touches the edge ----

        private bool _autoShown = true;
        private double _autoY = -1;

        private void AutoHideStep()
        {
            bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
            if (!effAutoHide || _usingSystem || _fullscreenHidden) return;
            Native.GetCursorPos(out var p);
            var bounds = _screen.Bounds;
            bool onThis = p.X >= bounds.Left && p.X < bounds.Right && p.Y >= bounds.Top && p.Y < bounds.Bottom;
            bool overBar = onThis && p.Y >= _barRect.Top - 4 && p.X >= _barRect.Left && p.X <= _barRect.Right;
            bool hasPopupAbove = (_preview?.IsVisible ?? false) || (_start?.IsVisible ?? false)
                || (_quickPopup?.IsVisible ?? false) || (_calendarPopup?.IsVisible ?? false);
            bool busy = OverflowPopup.IsOpen || (BarMenu?.IsOpen ?? false) || hasPopupAbove;
            int triggerH = Math.Max(2, (int)Math.Ceiling(2 * _scale));
            bool wasShown = _autoShown;
            bool want = (onThis && p.Y >= bounds.Bottom - triggerH) || (_autoShown && overBar) || busy;
            _autoShown = want;

            int shownY = _barRect.Top, hiddenY = bounds.Bottom - Math.Max(2, (int)Math.Round(2 * _scale));
            if (_autoY < 0) _autoY = wasShown ? shownY : hiddenY;
            const uint SWP_NOZORDER = 0x4;
            IntPtr zInsert = hasPopupAbove ? IntPtr.Zero : Native.HWND_TOPMOST;
            uint zFlag = hasPopupAbove ? SWP_NOZORDER : 0;
            if (!wasShown && want)
                Native.SetWindowPos(_hwnd, zInsert, _barRect.Left, (int)_autoY, 0, 0, 0x1 | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | zFlag);
            double target = want ? shownY : hiddenY;
            if (Math.Abs(_autoY - target) < 1) return;
            _autoY += (target - _autoY) * (_theme.Animations ? 0.35 : 1);
            if (Math.Abs(_autoY - target) < 1) _autoY = target;
            Native.SetWindowPos(_hwnd, zInsert, _barRect.Left, (int)_autoY, 0, 0, 0x1 | Native.SWP_NOACTIVATE | zFlag);
        }

        // ---- full-screen apps (video, games): get out of the way like Windows does ----

        private System.Collections.Specialized.NotifyCollectionChangedEventHandler _fullscreenChanged;

        private void InitFullscreen()
        {
            var fs = ShellHost.Manager?.FullScreenHelper;
            if (fs == null) return;
            _fullscreenChanged = (_, _) => Dispatcher.BeginInvoke(UpdateFullscreen);
            fs.FullScreenApps.CollectionChanged += _fullscreenChanged;
        }

        private void DetachFullscreen()
        {
            var fs = ShellHost.Manager?.FullScreenHelper;
            if (fs != null && _fullscreenChanged != null) fs.FullScreenApps.CollectionChanged -= _fullscreenChanged;
        }

        /// <summary>Only a true full-screen app (game, video) on THIS monitor hides this bar; maximized windows keep working with auto-hide.</summary>
        private bool HasFullscreenApp()
        {
            var apps = ShellHost.Manager?.FullScreenHelper?.FullScreenApps?.ToList();
            if (apps == null) return false;
            return apps.Any(a =>
                (a.screen == null || a.screen.IsVirtualScreen ||
                 string.Equals(a.screen.DeviceName, _device, StringComparison.OrdinalIgnoreCase))
                && IsTrueFullscreenApp(a.hWnd));
        }

        private bool IsTrueFullscreenApp(IntPtr h)
        {
            if (h == IntPtr.Zero || h == _hwnd || WindowTracker.Ignored.Contains(h)) return false;
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return false;
            // При AutoHide рабочая область = полный экран, поэтому обычное развёрнутое окно
            // занимает весь экран и попадает в FullScreenApps. Отличаем по IsZoomed + рамке окна.
            long style = Native.GetWindowLongPtr(h, Native.GWL_STYLE).ToInt64();
            bool hasFrame = (style & (Native.WS_CAPTION | Native.WS_THICKFRAME)) != 0;
            if (Native.IsZoomed(h) && hasFrame) return false;
            return true;
        }

        private void UpdateFullscreen()
        {
            if (_closed || _usingSystem || _hwnd == IntPtr.Zero) return;
            bool any = _theme.HideOnFullscreen && HasFullscreenApp();
            if (any == _fullscreenHidden) return;
            _fullscreenHidden = any;
            if (any)
            {
                HidePreview();
                _newYear?.Pause();
                Native.ShowWindow(_hwnd, Native.SW_HIDE);
            }
            else
            {
                Native.ShowWindow(_hwnd, Native.SW_SHOWNA);
                if (MonCfg()?.AutoHide ?? _theme.AutoHide) { _autoShown = false; _autoY = -1; PositionBar(); }
                KeepOnTop();
                UpdateEventEffect();
            }
            TaskbarHost.UpdateGameMode();
        }

        internal void SetGameModeThrottle(bool throttle)
        {
            var wanted = TimeSpan.FromMilliseconds(throttle ? 1000 : 300);
            if (_fastTimer.Interval != wanted) _fastTimer.Interval = wanted;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DISPLAYCHANGE = 0x7E, WM_DPICHANGED = 0x2E0, WM_HOTKEY = 0x312, WM_SETTINGCHANGE = 0x1A;

            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId) { Dispatcher.BeginInvoke(Toggle); handled = true; }
            else if (msg == WM_DISPLAYCHANGE)
                Dispatcher.BeginInvoke(TaskbarHost.ScheduleSync);
            else if (msg == WM_DPICHANGED && !_usingSystem)
                Dispatcher.BeginInvoke(PositionBar);
            else if (msg == WM_SETTINGCHANGE && _theme.UseSystemAccent)
            {
                string param = lParam != IntPtr.Zero ? System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) : null;
                if (string.Equals(param, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(param, "WindowsThemeElement", StringComparison.OrdinalIgnoreCase) ||
                    (param == null && wParam == IntPtr.Zero))
                    Dispatcher.BeginInvoke(ApplyTheme); // accent / transparency changed in Windows settings
            }
            else if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg && !_usingSystem)
                Dispatcher.BeginInvoke(() => { SystemTaskbar.Hide(); PositionBar(); });
            return IntPtr.Zero;
        }

        // ================= Toggle ours / Windows =================

        private static System.Windows.Forms.NotifyIcon _trayIcon; // one for all bars, survives monitor changes
        private bool _toggling;

        private void SwitchToOurs() => SwitchToOurs(fromInit: false);

        private void SwitchToOurs(bool fromInit)
        {
            _usingSystem = false;
            _fullscreenHidden = false; // Show() below makes the bar visible; re-checked at the end
            SystemTaskbar.Hide();
            if (!fromInit) Show();
            PositionBar(debounceWorkArea: fromInit);
            Backdrop.SetAcrylic(_hwnd, null);
            ApplyBackground();
            UpdateWinKeyHook();
            UpdateFullscreen();
            UpdateEventEffect();
        }

        private void EnterSystemMode()
        {
            _usingSystem = true;
            HidePreview();
            _newYear?.Pause();
            _autoHideTimer.Stop();
            _start?.HideMenu();
            Hide();
            UpdateWinKeyHook();
        }

        internal void Toggle()
        {
            var leader = TaskbarHost.Primary ?? this;
            if (leader != this) { leader.Toggle(); return; }
            if (_toggling) return;
            _toggling = true;
            try
            {
                if (!TaskbarHost.UsingSystem)
                {
                    TaskbarHost.UsingSystem = true;
                    foreach (var b in TaskbarHost.Bars.ToList()) b.EnterSystemMode();
                    SystemTaskbar.Restore();
                    ShowTrayIcon(true);
                }
                else
                {
                    ShowTrayIcon(false);
                    if (_theme.SyncOrderWithWindows)
                    {
                        SyncFromWindows();
                        _tracker.SetPinned(_theme.Pinned, _theme.Unpinned);
                        _tracker.SetOrder(_theme.Order);
                    }
                    TaskbarHost.UsingSystem = false;
                    foreach (var b in TaskbarHost.Bars.ToList()) b.SwitchToOurs();
                }
            }
            catch (Exception ex)
            {
                Log(ex);
                if (TaskbarHost.UsingSystem)
                {
                    try
                    {
                        ShowTrayIcon(false);
                        TaskbarHost.UsingSystem = false;
                        foreach (var b in TaskbarHost.Bars.ToList()) b.SwitchToOurs();
                    }
                    catch (Exception ex2) { Log(ex2); }
                }
            }
            finally { _toggling = false; }
        }

        private static System.Drawing.Icon LoadAppTrayIcon()
        {
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
                if (res?.Stream != null) return new System.Drawing.Icon(res.Stream, 16, 16);
            }
            catch { }
            try
            {
                if (!string.IsNullOrEmpty(Environment.ProcessPath))
                    return System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }

        /// <summary>While the Windows taskbar is shown, a tray icon brings ours back.</summary>
        private static void ShowTrayIcon(bool show)
        {
            if (_trayIcon == null)
            {
                if (!show) return;
                _trayIcon = new System.Windows.Forms.NotifyIcon
                {
                    Icon = LoadAppTrayIcon(),
                    Text = Lang.Get("Bar_TrayRestore")
                };
                _trayIcon.MouseClick += (_, _) => Application.Current.Dispatcher.BeginInvoke(() => TaskbarHost.Primary?.Toggle());
            }
            _trayIcon.Visible = show;
        }

        internal static void DisposeTrayIcon()
        {
            _trayIcon?.Dispose();
            _trayIcon = null;
        }

        private void Toggle_Click(object sender, RoutedEventArgs e) => Toggle();

        /// <summary>
        /// Reads the order of buttons (and the pinned list) from the visible Windows taskbar.
        /// Pins added in our bar are kept. UI Automation runs off the UI thread with a timeout.
        /// </summary>
        private void SyncFromWindows()
        {
            try
            {
                var task = System.Threading.Tasks.Task.Run(TaskbarOrder.Capture);
                if (!task.Wait(1500) || task.Result.Count == 0) return;
                _theme.Order = task.Result;
                var ours = _theme.Pinned.Where(p => !PinnedImport.IsWindowsPin(p)).ToList();
                _theme.Pinned = PinnedImport.GetSystemPinned().Concat(ours).Distinct().ToList();
                _theme.Save();
            }
            catch (Exception ex) { Log(ex); }
        }

        // ================= System buttons =================

        private void Corner_Click(object sender, MouseButtonEventArgs e) => Start_Click(sender, e);
        private void Widgets_Click(object sender, RoutedEventArgs e) => Native.WinKey(0x57);      // Win+W
        private void TaskView_Click(object sender, RoutedEventArgs e) => Native.WinKey(0x09);     // Win+Tab
        private void Language_Click(object sender, RoutedEventArgs e) => Native.WinKey(0x20);     // Win+Space
        private Rect? ElementScreenRect(object sender)
        {
            if (sender is not FrameworkElement fe || fe.ActualWidth <= 0 || fe.ActualHeight <= 0) return null;
            try
            {
                var tl = fe.PointToScreen(new Point(0, 0));
                var br = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
                return new Rect(tl, br);
            }
            catch { return null; }
        }

        private Native.RECT PopupBarAnchor()
        {
            Native.GetWindowRect(_hwnd, out var r);
            bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
            if (effAutoHide && _barRect.Bottom > _barRect.Top)
            {
                _autoShown = true;
                return _barRect;
            }
            return r;
        }

        private void QuickSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!_theme.CustomQuickSettings || Keyboard.Modifiers != ModifierKeys.None)
            {
                Native.WinKey(0x41); // Win+A
                return;
            }
            _quickPopup ??= new QuickTogglesWindow(this, _theme);
            if (_quickPopup.IsVisible || (DateTime.Now - _quickPopup.HiddenAt).TotalMilliseconds < 250)
            {
                _quickPopup.Hide();
                return;
            }
            _calendarPopup?.Hide();
            _quickPopup.ShowAt(PopupBarAnchor(), ElementScreenRect(sender) ?? ElementScreenRect(QuickButton), _theme);
        }

        private void Clock_Click(object sender, RoutedEventArgs e)
        {
            if (!_theme.CustomClockFlyout || Keyboard.Modifiers != ModifierKeys.None)
            {
                Native.WinKey(0x4E); // Win+N
                return;
            }
            _calendarPopup ??= new CalendarWeatherWindow(this, _theme);
            if (_calendarPopup.IsVisible || (DateTime.Now - _calendarPopup.HiddenAt).TotalMilliseconds < 250)
            {
                _calendarPopup.Hide();
                return;
            }
            _quickPopup?.Hide();
            _calendarPopup.ShowAt(PopupBarAnchor(), ElementScreenRect(sender) ?? ElementScreenRect(ClockButton), _theme);
        }

        private void Pomodoro_Click(object sender, RoutedEventArgs e)
        {
            PomodoroService.Toggle();
            UpdateWidgets();
        }

        private void Pomodoro_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var m = new ContextMenu();
            void Add(string header, Action act)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) => { act(); UpdateWidgets(); };
                m.Items.Add(mi);
            }
            Add("▶ Старт / Пауза", () => PomodoroService.Toggle());
            Add("⏭ Следующий этап", () => PomodoroService.SkipPhase());
            Add("↺ Сбросить", () => PomodoroService.Reset());
            m.Items.Add(new Separator());
            Add("⏱ 25 мин / 5 мин", () => PomodoroService.SetPreset(25, 5));
            Add("⏱ 50 мин / 10 мин", () => PomodoroService.SetPreset(50, 10));
            m.PlacementTarget = PomodoroWidgetBox;
            m.IsOpen = true;
        }

        private void Workspace_Click(object sender, RoutedEventArgs e)
        {
            EnsureDefaultWorkspaces();
            var m = new ContextMenu();
            foreach (var ws in _theme.Workspaces)
            {
                string name = ws.Name;
                var mi = new MenuItem
                {
                    Header = (string.Equals(name, _theme.ActiveWorkspace, StringComparison.OrdinalIgnoreCase) ? "✓ " : "   ") + name
                };
                mi.Click += (_, _) => SwitchWorkspace(name);
                m.Items.Add(mi);
            }
            m.PlacementTarget = WorkspaceWidgetBox;
            m.IsOpen = true;
        }

        private void EnsureDefaultWorkspaces()
        {
            _theme.Workspaces ??= new();
            if (_theme.Workspaces.Count == 0)
            {
                _theme.Workspaces.Add(new WorkspaceProfile { Name = "Default", Pinned = new(_theme.Pinned ?? new()) });
                _theme.Workspaces.Add(new WorkspaceProfile { Name = "Работа", Pinned = new(_theme.Pinned ?? new()) });
                _theme.Workspaces.Add(new WorkspaceProfile { Name = "Игры", Pinned = new() });
                _theme.Workspaces.Add(new WorkspaceProfile { Name = "Монтаж", Pinned = new(_theme.Pinned ?? new()) });
            }
        }

        private void SwitchWorkspace(string targetName)
        {
            EnsureDefaultWorkspaces();
            var cur = _theme.Workspaces.FirstOrDefault(w => string.Equals(w.Name, _theme.ActiveWorkspace, StringComparison.OrdinalIgnoreCase));
            if (cur != null) cur.Pinned = new(_theme.Pinned ?? new());

            var next = _theme.Workspaces.FirstOrDefault(w => string.Equals(w.Name, targetName, StringComparison.OrdinalIgnoreCase));
            if (next == null) return;
            _theme.ActiveWorkspace = next.Name;
            _theme.Pinned = new(next.Pinned ?? new());
            ApplySettings(pinnedChanged: true);
        }

        internal void LoadPluginsUi()
        {
            if (PluginsHost == null) return;
            PluginsHost.Children.Clear();
            _pluginCtx = new PluginContext
            {
                BarWindow = this,
                Log = App.Log,
                CpuPercent = () => TelemetryService.Current.Cpu,
                RamPercent = () => TelemetryService.Current.Ram
            };
            _plugins = PluginHost.CreateInstances(_pluginCtx);
            foreach (var (_, ui) in _plugins)
                PluginsHost.Children.Add(ui);
        }

        private void TickPlugins()
        {
            if (_plugins == null || _plugins.Count == 0 || _pluginCtx == null) return;
            foreach (var (p, _) in _plugins)
                try { p.OnTick(_pluginCtx); } catch { }
        }

        internal void ActivateSlot(int index)
        {
            if (index < 0 || index >= _barItems.Count) return;
            var item = _barItems[index];
            if (!item.IsRunning)
            {
                if (item.Master.IsRunning) WindowTracker.ActivateWindow(item.Master.Hwnd);
                else WindowTracker.Launch(item.Master);
                return;
            }
            IntPtr fg = Native.GetForegroundWindow();
            int curIdx = item.Windows.IndexOf(fg);
            if (curIdx >= 0 && item.Windows.Count > 1)
                WindowTracker.ActivateWindow(item.Windows[(curIdx + 1) % item.Windows.Count]);
            else
                WindowTracker.ActivateWindow(item.Hwnd);
        }
        private void TaskManager_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
        }

        private void ShowDesktop_Click(object sender, MouseButtonEventArgs e)
        {
            _desktopPeekTimer.Stop(); PeekDesktop(false);
            Native.WinKey(0x44); // Win+D
        }

        private bool _desktopPeek;
        private void ShowDesktop_Enter(object sender, MouseEventArgs e) { if (_theme.PeekDesktopOnHover) _desktopPeekTimer.Start(); }
        private void ShowDesktop_Leave(object sender, MouseEventArgs e) { _desktopPeekTimer.Stop(); PeekDesktop(false); }

        private void PeekDesktop(bool on)
        {
            if (on == _desktopPeek || _peek == null) return;
            if (on) _peek.ShowPeek(IntPtr.Zero, _hwnd); else _peek.HidePeek();
            _desktopPeek = on;
        }

        // ================= App buttons & previews =================

        private Action<IntPtr> _thumbsChanged;

        private void DetachPreview()
        {
            if (_thumbsChanged != null) ThumbButtons.Changed -= _thumbsChanged;
        }

        private void InitPreview()
        {
            _preview = new PreviewWindow();
            // Owned by the bar: "show window" peek keeps the bar and its preview visible, like Windows.
            new WindowInteropHelper(_preview).Owner = _hwnd;
            _preview.PeekExclude = _hwnd;
            _peek = new PeekOverlay();
            _preview.Overlay = _peek;
            _preview.WindowClicked += h => { HidePreview(); WindowTracker.ActivateWindow(h); };
            _preview.WindowCloseClicked += h =>
            {
                WindowTracker.CloseWindow(h);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
                {
                    await System.Threading.Tasks.Task.Delay(150);
                    _tracker.Refresh();
                    if (_preview.Item is { IsRunning: true } && _hoverButton != null) ShowPreviewFor(_hoverButton, force: true);
                    else HidePreview();
                });
            };
            _preview.ThumbClicked += (h, b) =>
            {
                ThumbButtons.Click(h, b);
                if (b.DismissOnClick) HidePreview();
            };
            // An app changed its buttons (e.g. Discord mic muted) while its preview is open: redraw it.
            _thumbsChanged = h => Dispatcher.BeginInvoke(() =>
            {
                if (!_closed && _preview.IsVisible && _preview.Item != null && _preview.Item.Windows.Contains(h) && _hoverButton != null)
                    ShowPreviewFor(_hoverButton, force: true);
            });
            ThumbButtons.Changed += _thumbsChanged;
            _preview.MouseEnter += (_, _) => _hideTimer.Stop();
            _preview.MouseLeave += (_, _) => _hideTimer.Start();
            _hoverTimer.Tick += (_, _) => { _hoverTimer.Stop(); ShowPreviewFor(_hoverButton); };
            _hideTimer.Tick += (_, _) => CheckHidePreview();
        }

        private void CheckHidePreview()
        {
            if (_preview == null || !_preview.IsVisible) { _hideTimer.Stop(); return; }
            if (IsCursorOverPreviewOrBridge()) return;
            HidePreview();
        }

        private bool IsCursorOverPreviewOrBridge()
        {
            if (!Native.GetCursorPos(out var p)) return false;
            if (_hoverButton != null && _hoverButton.IsMouseOver) return true;
            if (_preview.IsMouseOver) return true;
            var hwndPreview = new WindowInteropHelper(_preview).Handle;
            if (hwndPreview != IntPtr.Zero && Native.GetWindowRect(hwndPreview, out var pr))
            {
                if (p.X >= pr.Left && p.X <= pr.Right && p.Y >= pr.Top && p.Y <= pr.Bottom)
                    return true;
                if (_hoverButton != null && Native.GetWindowRect(_hwnd, out var br))
                {
                    if (p.X >= pr.Left - 4 && p.X <= pr.Right + 4 && p.Y >= pr.Bottom - 2 && p.Y <= br.Top + 4)
                        return true;
                }
            }
            return false;
        }

        private void ShowPreviewFor(FrameworkElement btn, bool force = false)
        {
            if (!_theme.Previews || _dragging) return;
            if (btn?.DataContext is not TaskItem item || !item.IsRunning) return;
            if (!force && !btn.IsMouseOver) return;
            var p = btn.PointToScreen(new Point(btn.ActualWidth / 2, 0));
            Native.GetWindowRect(_hwnd, out var r);
            bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
            int anchorTop = effAutoHide ? Math.Min(r.Top, _barRect.Top) : r.Top;
            _preview.ShowFor(item, (int)p.X, anchorTop, item.Windows);
        }

        private void HidePreview()
        {
            _hoverTimer.Stop();
            _hideTimer.Stop();
            _preview?.HidePreview();
        }

        // While a preview is open, moving to another icon switches only after resting on it briefly
        // (sweeping the mouse across icons doesn't flash previews) — Windows behaviour.
        private DispatcherTimer _switchTimer;

        private void Task_MouseEnter(object sender, MouseEventArgs e)
        {
            _hideTimer.Stop();
            _hoverButton = (FrameworkElement)sender;
            if (_switchTimer == null)
            {
                _switchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
                _switchTimer.Tick += (_, _) => { _switchTimer.Stop(); ShowPreviewFor(_hoverButton); };
            }
            _switchTimer.Stop();
            _hoverTimer.Stop();
            if (_preview.IsVisible) _switchTimer.Start();
            else _hoverTimer.Start();
        }

        private void Task_MouseLeave(object sender, MouseEventArgs e)
        {
            _hoverTimer.Stop();
            _switchTimer?.Stop();
            if (_preview.IsVisible) _hideTimer.Start();
        }

        /// <summary>New buttons pop in (scale + fade), like Windows 11.</summary>
        private void TaskButton_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_theme.Animations || sender is not Button b) return;
            var st = new ScaleTransform(0.6, 0.6);
            b.RenderTransformOrigin = new Point(0.5, 0.5);
            b.RenderTransform = st;
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
            var d = TimeSpan.FromMilliseconds(260);
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, 1, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1, d) { EasingFunction = ease });
            b.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }

        private void Task_Click(object sender, RoutedEventArgs e)
        {
            if (_suppressClick) { _suppressClick = false; return; }
            if (((FrameworkElement)sender).DataContext is not TaskItem item) return;
            var mods = Keyboard.Modifiers;
            if (mods.HasFlag(ModifierKeys.Shift))
            {
                HidePreview();
                WindowTracker.Launch(item.Master, asAdmin: mods.HasFlag(ModifierKeys.Control));
                return;
            }
            if (!item.IsRunning)
            {
                HidePreview();
                if (item.Master.IsRunning)
                {
                    WindowTracker.ActivateWindow(item.Master.Hwnd);
                    _tracker.Refresh();
                }
                else
                {
                    WindowTracker.Launch(item.Master);
                }
                return;
            }
            if (item.Windows.Count == 1 || !_theme.Previews)
            {
                HidePreview();
                // Several windows without previews: cycle through them.
                IntPtr fg = Native.GetForegroundWindow();
                int i = item.Windows.IndexOf(fg);
                IntPtr target = i >= 0 && item.Windows.Count > 1 ? item.Windows[(i + 1) % item.Windows.Count] : item.Hwnd;
                WindowTracker.ActivateWindow(i >= 0 && item.Windows.Count > 1 ? target : (i >= 0 ? fg : target));
                _tracker.Refresh();
                return;
            }
            // Several windows: show them all to pick from (like Windows).
            _hoverButton = (FrameworkElement)sender;
            ShowPreviewFor(_hoverButton, force: true);
        }

        private void Task_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || ((FrameworkElement)sender).DataContext is not TaskItem item) return;
            if (_theme.MiddleClick == "Close")
                foreach (var h in item.Windows.ToList()) WindowTracker.CloseWindow(h);
            else
                WindowTracker.Launch(item.Master);
            e.Handled = true;
        }

        private void TaskList_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (!_theme.WheelSwitchWindows) return;
            if (_hoverButton?.DataContext is TaskItem hovered && hovered.IsRunning && hovered.Windows.Count > 1)
            {
                IntPtr fg = Native.GetForegroundWindow();
                int idx = hovered.Windows.IndexOf(fg);
                int nextWin = (idx < 0 ? 0 : idx + (e.Delta < 0 ? 1 : -1) + hovered.Windows.Count) % hovered.Windows.Count;
                IntPtr target = hovered.Windows[nextWin];
                if (Native.IsIconic(target)) Native.ShowWindow(target, Native.SW_RESTORE);
                Native.SetForegroundWindow(target);
                e.Handled = true;
                return;
            }
            var running = _barItems.Where(i => i.IsRunning).ToList();
            if (running.Count == 0) return;
            int cur = running.FindIndex(i => i.IsActive);
            int next = (cur + (e.Delta < 0 ? 1 : -1) + running.Count) % running.Count;
            Native.SetForegroundWindow(running[next].Hwnd);
            if (Native.IsIconic(running[next].Hwnd)) Native.ShowWindow(running[next].Hwnd, Native.SW_RESTORE);
            e.Handled = true;
        }

        private void TaskList_DockMove(object sender, MouseEventArgs e)
        {
            if (!_theme.DockMagnification) return;
            Point pos = e.GetPosition(TaskList);
            double maxScale = Math.Clamp(_theme.DockScale, 1.1, 1.9);
            double radius = Math.Max(70, _theme.ButtonWidth * 2.2);

            for (int i = 0; i < TaskList.Items.Count; i++)
            {
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
                var btn = VisualTreeHelper.GetChildrenCount(cp) > 0 ? VisualTreeHelper.GetChild(cp, 0) as FrameworkElement : cp;
                if (btn == null) continue;
                Point p = btn.TranslatePoint(new Point(btn.ActualWidth / 2, btn.ActualHeight / 2), TaskList);
                double dist = Math.Abs(pos.X - p.X);
                double factor = dist >= radius ? 0 : Math.Cos((dist / radius) * (Math.PI / 2));
                double s = 1.0 + (maxScale - 1.0) * factor * factor;
                btn.RenderTransformOrigin = new Point(0.5, 0.9);
                if (btn.RenderTransform is ScaleTransform st) { st.ScaleX = s; st.ScaleY = s; }
                else btn.RenderTransform = new ScaleTransform(s, s);
                Panel.SetZIndex(cp, factor > 0.5 ? 2 : 0);
            }
        }

        private void TaskList_DockLeave(object sender, MouseEventArgs e)
        {
            for (int i = 0; i < TaskList.Items.Count; i++)
            {
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
                var btn = VisualTreeHelper.GetChildrenCount(cp) > 0 ? VisualTreeHelper.GetChild(cp, 0) as FrameworkElement : cp;
                if (btn?.RenderTransform is ScaleTransform st) { st.ScaleX = 1; st.ScaleY = 1; }
                Panel.SetZIndex(cp, 0);
            }
        }

        // ---- drag to reorder ----

        private TaskItem _downItem;
        private Point _downPos;
        private bool _dragging, _suppressClick;

        private void Task_PreviewDown(object sender, MouseButtonEventArgs e)
        {
            _downItem = ((FrameworkElement)sender).DataContext as TaskItem;
            _downPos = e.GetPosition(this);
            _dragging = false;
        }

        private void Task_PreviewMove(object sender, MouseEventArgs e)
        {
            if (!_theme.DragReorder || _downItem == null || _dragging || e.LeftButton != MouseButtonState.Pressed) return;
            if (Math.Abs(e.GetPosition(this).X - _downPos.X) < 8) return;
            _dragging = true;
            HidePreview();
            TaskList.CaptureMouse();
            TaskList.MouseMove += DragMove;
            TaskList.LostMouseCapture += DragEnd;
            TaskList.PreviewMouseLeftButtonUp += DragUp;
        }

        private void DragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _downItem == null) return;
            double x = e.GetPosition(TaskList).X;
            int cur = _barItems.IndexOf(_downItem);
            int target = _barItems.Count - 1;
            for (int i = 0; i < _barItems.Count; i++)
            {
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
                double left = c.TranslatePoint(new Point(0, 0), TaskList).X;
                if (x < left + c.ActualWidth / 2) { target = i > cur ? i - 1 : i; break; }
            }
            if (cur >= 0 && target != cur && target >= 0 && target < _barItems.Count)
            {
                int mTarget = _tracker.Items.IndexOf(_barItems[target].Master);
                if (mTarget >= 0)
                {
                    _theme.Order = _tracker.Move(_downItem.Master, mTarget);
                    SyncBarItems();
                }
            }
        }

        private void DragUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TaskList.ReleaseMouseCapture();
        }

        private void DragEnd(object sender, MouseEventArgs e)
        {
            TaskList.MouseMove -= DragMove;
            TaskList.LostMouseCapture -= DragEnd;
            TaskList.PreviewMouseLeftButtonUp -= DragUp;
            if (_dragging)
            {
                _suppressClick = true;
                _theme.SyncOrderWithWindows = false; // the user arranged it: don't overwrite with Windows' order
                _saveTimer.Stop(); _saveTimer.Start();
            }
            _dragging = false;
            _downItem = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _suppressClick = false);
        }

        private void Task_PreviewUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) _downItem = null;
        }

        // ---- right-click menu of an app (Windows 11 jump-list style) ----

        private static TextBlock MenuGlyph(string g) =>
            new() { Text = g, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 16 };

        private void Task_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            HidePreview();
            var btn = (FrameworkElement)sender;
            if (btn.DataContext is not TaskItem item || btn.ContextMenu == null) return;
            var master = item.Master;
            var menu = btn.ContextMenu;
            menu.Items.Clear();

            var open = new MenuItem { Header = master.AppName, Icon = new Image { Source = master.Icon, Width = 16, Height = 16 } };
            open.Click += (_, _) => WindowTracker.Launch(master);
            menu.Items.Add(open);

            if (master.LaunchTarget != null && !master.LaunchTarget.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                var admin = new MenuItem { Header = Lang.Get("Task_RunAdmin"), Icon = MenuGlyph("") };
                admin.Click += (_, _) => WindowTracker.Launch(master, asAdmin: true);
                menu.Items.Add(admin);
            }
            menu.Items.Add(new Separator());

            if (master.IsPinned)
            {
                var unpin = new MenuItem { Header = Lang.Get("Task_Unpin"), Icon = MenuGlyph("") };
                unpin.Click += (_, _) => Unpin(master);
                menu.Items.Add(unpin);
            }
            else if (WindowTracker.PinEntryFor(master) != null)
            {
                var pin = new MenuItem { Header = Lang.Get("Task_Pin"), Icon = MenuGlyph("") };
                pin.Click += (_, _) => Pin(master);
                menu.Items.Add(pin);
            }

            if (item.IsRunning)
            {
                if (_theme.ShowEndTask)
                {
                    var endTask = new MenuItem { Header = Lang.Get("Task_EndTask"), Icon = MenuGlyph("\uF140") };
                    endTask.Click += (_, _) =>
                    {
                        var wins = item.Windows.ToList();
                        WindowTracker.EndTask(wins, () => Dispatcher.BeginInvoke(() => _tracker?.Refresh()));
                    };
                    menu.Items.Add(endTask);
                }
                var close = new MenuItem
                {
                    Header = item.Windows.Count > 1 ? Lang.Format("Task_CloseAll", item.Windows.Count) : Lang.Get("Task_CloseOne"),
                    Icon = MenuGlyph("")
                };
                close.Click += (_, _) => { foreach (var h in item.Windows.ToList()) WindowTracker.CloseWindow(h); };
                menu.Items.Add(close);
            }
        }

        private void Pin(TaskItem item)
        {
            item = item.Master;
            string entry = WindowTracker.PinEntryFor(item);
            if (entry == null) return;
            if (!_theme.Pinned.Contains(entry)) _theme.Pinned.Add(entry);
            _theme.Unpinned.RemoveAll(u => TaskbarOrder.Matches(u, item.NameCandidates));
            _theme.Order = _tracker.Items.Select(i => i.AppName).ToList(); // keep its place
            ApplySettings(pinnedChanged: true);
        }

        private void Unpin(TaskItem item)
        {
            item = item.Master;
            _theme.Pinned.Remove(item.PinnedLnk);
            if (item.FromWindowsOrder || PinnedImport.IsWindowsPin(item.PinnedLnk))
                if (!_theme.Unpinned.Contains(item.AppName)) _theme.Unpinned.Add(item.AppName);
            ApplySettings(pinnedChanged: true);
        }

        // ================= Menu =================

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (_settings == null || !_settings.IsLoaded)
            {
                _settings = new SettingsWindow(TaskbarHost.Primary ?? this);
                _settings.Show();
            }
            if (_settings.WindowState == WindowState.Minimized)
                _settings.WindowState = WindowState.Normal;
            _settings.Activate();
        }

        public void ReimportFromWindows()
        {
            // Settings must be read while the Windows taskbar is visible.
            bool wasOurs = !TaskbarHost.UsingSystem;
            if (wasOurs)
            {
                TaskbarHost.UsingSystem = true;
                foreach (var b in TaskbarHost.Bars.ToList()) b.EnterSystemMode();
                SystemTaskbar.Restore();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                await System.Threading.Tasks.Task.Delay(800);
                var t = Theme.ImportFromSystem();
                t.KeepPersonal(_theme);
                ReplaceTheme(t);
                _theme.Save();
                if (wasOurs)
                {
                    TaskbarHost.UsingSystem = false;
                    foreach (var b in TaskbarHost.Bars.ToList()) b.SwitchToOurs();
                }
                _settings?.Reload();
            });
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            TaskbarHost.BeginShutdown();
            Application.Current.Shutdown();
        }
    }
}
