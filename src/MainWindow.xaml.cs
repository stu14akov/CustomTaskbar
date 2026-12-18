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
        private IntPtr _fgBeforeClick;
        private DateTime _fgBeforeClickAt, _holdFullscreenBarUntil;
        private static bool _shownElevatedHint;
        private static Window _elevatedToast;
        internal bool IsPrimary { get; private set; }
        internal IntPtr Hwnd => _hwnd;
        internal bool IsFullscreenHidden => _fullscreenHidden;
        private DispatcherTimer _holdTimer;
        internal bool QuietClose { get; set; }
        private CalendarWeatherWindow _calendarPopup;
        private QuickTogglesWindow _quickPopup;
        private FolderPopoverWindow _folderPopup;
        private System.Collections.Generic.List<(ITaskbarPlugin plugin, FrameworkElement ui)> _plugins = new();
        private PluginContext _pluginCtx;
        private string _lastPomodoroText, _lastWeatherShort, _lastWorkspaceText, _lastEventKey, _lastDevicesKey;
        private Action _eventsChangedHandler;
        private int _lastNotifCount = -1;
        internal string DeviceName => _device;
        internal System.Drawing.Rectangle MonitorBounds => _screen?.Bounds ?? System.Drawing.Rectangle.Empty;
        private Native.RECT _barRect;      // our bar, screen px
        private Native.RECT _workArea;     // work area we set, screen px
        private double _scale = 1;

        private readonly DispatcherTimer _fastTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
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
        private string _lastMediaThumbB64, _lastMediaCoverColor;
        private bool? _lastMediaAdaptive;
        private bool _mediaPointerDown;
        private Native.POINT _mediaDragOrigin;
        private DateTime _suppressMediaClickUntil;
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
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && OverflowPopup.IsOpen) { OverflowPopup.IsOpen = false; e.Handled = true; }
            };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); try { _theme.Save(); } catch { } };
            _workAreaTimer.Tick += (_, _) => { _workAreaTimer.Stop(); EnsureWorkArea(); };
        }

        internal void UseTheme(Theme theme) => _theme = theme;

        internal void RequestSave() { _saveTimer.Stop(); _saveTimer.Start(); }

        /// <summary>A bar goes away (monitor unplugged or exit): stop everything that still points at it.</summary>
        private void OnBarClosed()
        {
            _closed = true;
            foreach (var timer in new[] { _fastTimer, _slowTimer, _widgetTimer, _autoHideTimer, _desktopPeekTimer, _hoverTimer, _hideTimer, _switchTimer, _workAreaTimer, _holdTimer })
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
            PauseStartGif();
            if (_eventsChangedHandler != null)
            {
                WeatherCalendarService.EventsUpdated -= _eventsChangedHandler;
                _eventsChangedHandler = null;
            }
            if (_settings != null && _settings.BelongsTo(this)) { CloseQuietly(_settings); _settings = null; }
            _start?.HideMenu(); // hide first: closing a visible Start would try to hide itself while closing
            _folderPopup?.Hide();
            if (_start != null) _start.AllowClose = true;
            CloseQuietly(_start);
            CloseQuietly(_preview);
            CloseQuietly(_peek);
            if (_calendarPopup != null) _calendarPopup.AllowClose = true;
            CloseQuietly(_calendarPopup);
            if (_quickPopup != null) _quickPopup.AllowClose = true;
            CloseQuietly(_quickPopup);
            CloseQuietly(_folderPopup);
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
            _autoPos = double.NaN; // the screen may have moved or changed size
            if (_hwnd == IntPtr.Zero) return;
            UpdateIconSize();
            if (!_usingSystem) PositionBar();
        }

        private static void Log(Exception ex) => App.Log(ex.ToString());

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));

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

            if (BarMenu != null) BarMenu.Opened += (_, _) => Native.ApplyVisualCaptureExclusion(BarMenu, _theme.ExcludeFromCapture);
            Loaded += (_, _) => Native.ApplyCaptureExclusion(_hwnd, _theme.ExcludeFromCapture);
            ApplyTheme();
            // A monitor plugged in while the Windows taskbar is shown: the window is created but stays hidden.
            if (TaskbarHost.UsingSystem) _usingSystem = true;
            else SwitchToOurs(fromInit: true);

            _fastTimer.Tick += (_, _) => { if (IsPrimary) _tracker.Refresh(); UpdateClock(); UpdateLanguage(); if (!_usingSystem) UpdateFullscreen(); };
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
            _eventsChangedHandler = () => Dispatcher.BeginInvoke(() => { _lastEventKey = null; UpdateWidgets(); });
            WeatherCalendarService.EventsUpdated += _eventsChangedHandler;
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

        internal string EffectiveEdge()
        {
            string raw = MonCfg()?.Position;
            if (string.IsNullOrWhiteSpace(raw)) raw = _theme?.Position;
            return raw switch
            {
                "Top" or "top" => "Top",
                "Left" or "left" => "Left",
                "Right" or "right" => "Right",
                _ => "Bottom"
            };
        }

        internal bool IsVerticalEdge()
        {
            string e = EffectiveEdge();
            return e == "Left" || e == "Right";
        }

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
            string edge = EffectiveEdge();
            bool vertical = edge == "Left" || edge == "Right";
            _autoPos = double.NaN;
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
            Resources["BarOrientation"] = vertical ? Orientation.Vertical : Orientation.Horizontal;
            Resources["BtnMinW"] = vertical ? 0.0 : t.ButtonWidth;
            Resources["BtnMinH"] = vertical ? t.ButtonWidth : 0.0;
            Resources["TrayIconH"] = vertical ? 30.0 : 40.0;
            Resources["ButtonPadding"] = vertical ? new Thickness(2, 6, 2, 6) : new Thickness(8, 0, 8, 0);
            Resources["TitleMaxWidth"] = t.TitleMaxWidth;
            Resources["TitleVisibility"] = (t.ShowTitles && !vertical) ? Visibility.Visible : Visibility.Collapsed;
            Resources["RunningTips"] = !t.Previews;
            bool island = t.ButtonStyle == "Island";
            bool classic = t.ButtonStyle == "Classic";
            double pill = Math.Max(10, Math.Min(22, effHeight / 2.0 - 4));
            Resources["ButtonCorner"] = new CornerRadius(classic ? 0 : island ? pill : 4);
            Resources["TrayCorner"] = new CornerRadius(classic ? 0 : island ? 14 : 4);
            Resources["ButtonInset"] = classic
                ? new Thickness(0)
                : vertical
                    ? (island ? new Thickness(4, 2, 4, 2) : new Thickness(4, 0, 4, 0))
                    : (island ? new Thickness(3, 6, 3, 6) : new Thickness(0, 4, 0, 4));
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

            double safeFontSize = double.IsFinite(t.FontSize) && t.FontSize > 0 ? Math.Clamp(t.FontSize, 6, 48) : 12;
            FontSize = safeFontSize;
            try { FontFamily = new FontFamily(t.FontFamily); } catch { }

            WidgetsButton.Visibility = Vis(effWidgets);
            SearchButton.Visibility = Vis(t.ShowSearch);
            TaskViewButton.Visibility = Vis(t.ShowTaskView);
            LangButton.Visibility = Vis(t.ShowLanguage);
            PinnedTray.Visibility = Vis(effTray);
            ChevronButton.Visibility = Vis(effTray && _overflowTray.Count > 0);
            ToggleButton.Visibility = Vis(t.ShowToggleButton);
            ClockButton.Visibility = Vis(t.ShowClock || t.ShowBell);
            ClockText.Visibility = Vis(t.ShowClock);
            DateText.Visibility = Vis(t.ShowClock && t.ShowDate);
            BellBox.Visibility = Vis(t.ShowBell || t.ShowNotificationCount);
            BellBox.Margin = new Thickness(t.ShowClock ? 10 : 0, 0, 0, 0);
            ShowDesktopBox.Visibility = Vis(t.ShowDesktopButton);
            MediaWidgetBox.Visibility = Visibility.Collapsed;
            _lastMediaVisible = null;
            _lastMediaTitle = null;
            _lastMediaArtist = null;
            _lastMediaGlyph = null;
            _lastMediaArtistVisible = null;
            _lastMediaThumbB64 = null;
            _lastMediaCoverColor = null;
            _lastMediaAdaptive = null;
            MediaWidgetBox.Resources.Clear();
            MediaWidgetBox.Background = Brushes.Transparent;
            MediaWidgetBox.BorderBrush = Brushes.Transparent;
            double coverPx = Math.Clamp(effHeight - 16, 20, 32);
            MediaCoverBox.Width = coverPx;
            MediaCoverBox.Height = coverPx;
            MediaCoverBox.CornerRadius = new CornerRadius(t.ButtonStyle == "Classic" ? 0 : t.ButtonStyle == "Island" ? 8 : 6);
            RenderOptions.SetBitmapScalingMode(MediaCoverBox, BitmapScalingMode.HighQuality);
            MediaWidgetBox.CornerRadius = new CornerRadius(t.ButtonStyle == "Classic" ? 0 : t.ButtonStyle == "Island" ? 14 : 8);
            StatsWidgetBox.Visibility = Vis(t.WidgetStats);
            NetWidgetBox.Visibility = Vis(t.WidgetNetSpeed);
            WeatherWidgetBox.Visibility = Vis(t.WidgetWeather);
            PomodoroWidgetBox.Visibility = Vis(t.WidgetPomodoro);
            WorkspaceWidgetBox.Visibility = Vis(t.WidgetWorkspace);
            EventWidgetBox.Visibility = Vis(t.WidgetNextEvent);
            _lastEventKey = null;
            if (!t.WidgetDevices) DevicesWidgetBox.Visibility = Visibility.Collapsed;
            _lastDevicesKey = null;

            ApplyEdgeOrientation(edge, vertical, t);
            ApplyZoneLayout();
            ApplyBackground();
            ApplyStartVisual();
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
            _folderPopup?.ApplyLiveTheme(t);
            RebuildFolderPills();
            _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(t.PreviewDelay, 0, 3000) + 1);
            UpdateWinKeyHook();
            ApplyAutoStart(t.AutoStart, t.AlwaysRunAsAdmin);
            ApplyLocalization();
            UpdateEventEffect();
            if (_hwnd != IntPtr.Zero) Native.ApplyCaptureExclusion(_hwnd, t.ExcludeFromCapture);
            if (OverflowPopup.IsOpen) Native.ApplyVisualCaptureExclusion(OverflowBorder, t.ExcludeFromCapture);
        }

        private void ApplyZoneLayout()
        {
            _theme.ZoneLeft ??= new() { "Apps", "Folders" };
            _theme.ZoneCenter ??= new() { "Media", "Stats", "Net", "Weather", "Pomodoro", "Workspace", "Event", "Devices", "Plugins" };
            _theme.ZoneRight ??= new() { "Tray", "Quick", "Clock" };
            bool hasFoldersMod = _theme.ZoneLeft.Contains("Folders", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneCenter.Contains("Folders", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneRight.Contains("Folders", StringComparer.OrdinalIgnoreCase);
            if (!hasFoldersMod)
            {
                int appsIdx = _theme.ZoneLeft.FindIndex(x => string.Equals(x, "Apps", StringComparison.OrdinalIgnoreCase));
                if (appsIdx >= 0) _theme.ZoneLeft.Insert(appsIdx + 1, "Folders");
                else _theme.ZoneLeft.Add("Folders");
            }
            bool hasEventMod = _theme.ZoneLeft.Contains("Event", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneCenter.Contains("Event", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneRight.Contains("Event", StringComparer.OrdinalIgnoreCase);
            if (!hasEventMod)
            {
                int plugIdx = _theme.ZoneCenter.FindIndex(x => string.Equals(x, "Plugins", StringComparison.OrdinalIgnoreCase));
                if (plugIdx >= 0) _theme.ZoneCenter.Insert(plugIdx, "Event");
                else _theme.ZoneCenter.Add("Event");
            }
            bool hasDevicesMod = _theme.ZoneLeft.Contains("Devices", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneCenter.Contains("Devices", StringComparer.OrdinalIgnoreCase)
                || _theme.ZoneRight.Contains("Devices", StringComparer.OrdinalIgnoreCase);
            if (!hasDevicesMod)
            {
                int plugIdx = _theme.ZoneCenter.FindIndex(x => string.Equals(x, "Plugins", StringComparison.OrdinalIgnoreCase));
                if (plugIdx >= 0) _theme.ZoneCenter.Insert(plugIdx, "Devices");
                else _theme.ZoneCenter.Add("Devices");
            }

            var map = new System.Collections.Generic.Dictionary<string, UIElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["Apps"] = MainGroup,
                ["Folders"] = FoldersBox,
                ["Media"] = MediaWidgetBox,
                ["Stats"] = StatsWidgetBox,
                ["Net"] = NetWidgetBox,
                ["Weather"] = WeatherWidgetBox,
                ["Pomodoro"] = PomodoroWidgetBox,
                ["Workspace"] = WorkspaceWidgetBox,
                ["Event"] = EventWidgetBox,
                ["Devices"] = DevicesWidgetBox,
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

            bool vertical = IsVerticalEdge();
            bool onlyAppsAndFolders = ZoneLeftPanel.Children.Contains(MainGroup)
                && ZoneLeftPanel.Children.Cast<UIElement>().All(el =>
                    el == MainGroup || el == FoldersBox || el.Visibility != Visibility.Visible);
            bool centerHasVisible = ZoneCenterPanel.Children.Cast<UIElement>().Any(el => el.Visibility == Visibility.Visible);
            bool centerApps = string.Equals(_theme.Alignment, "center", StringComparison.OrdinalIgnoreCase) && onlyAppsAndFolders;
            if (vertical)
            {
                Grid.SetColumnSpan(ZoneLeftPanel, 1);
                Grid.SetColumn(ZoneLeftPanel, 0);
                Grid.SetRow(ZoneLeftPanel, 0);
                if (centerApps && !centerHasVisible)
                {
                    ZoneLeftPanel.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetRowSpan(ZoneLeftPanel, 3);
                    Panel.SetZIndex(ZoneLeftPanel, -1);
                }
                else
                {
                    ZoneLeftPanel.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetRowSpan(ZoneLeftPanel, 1);
                    Panel.SetZIndex(ZoneLeftPanel, 0);
                }
            }
            else if (centerApps)
            {
                Grid.SetRowSpan(ZoneLeftPanel, 1);
                Grid.SetRow(ZoneLeftPanel, 0);
                Grid.SetColumn(ZoneLeftPanel, 0);
                ZoneLeftPanel.VerticalAlignment = VerticalAlignment.Stretch;
                ZoneLeftPanel.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumnSpan(ZoneLeftPanel, 3);
                Panel.SetZIndex(ZoneLeftPanel, -1);

                // Если в центре включены виджеты (погода и т.д.), переносим их влево (как в Windows 11),
                // чтобы они не пересекались с центрированными иконками и пилюлями.
                Grid.SetColumn(ZoneCenterPanel, 0);
                Grid.SetRow(ZoneCenterPanel, 0);
                ZoneCenterPanel.HorizontalAlignment = HorizontalAlignment.Left;
                ZoneCenterPanel.Margin = new Thickness(8, 0, 0, 0);
            }
            else
            {
                Grid.SetRowSpan(ZoneLeftPanel, 1);
                Grid.SetRow(ZoneLeftPanel, 0);
                Grid.SetColumn(ZoneLeftPanel, 0);
                ZoneLeftPanel.VerticalAlignment = VerticalAlignment.Stretch;
                ZoneLeftPanel.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetColumnSpan(ZoneLeftPanel, 1);
                Panel.SetZIndex(ZoneLeftPanel, 0);

                Grid.SetColumn(ZoneCenterPanel, 1);
                Grid.SetRow(ZoneCenterPanel, 0);
                ZoneCenterPanel.HorizontalAlignment = HorizontalAlignment.Center;
                ZoneCenterPanel.Margin = new Thickness(0);
            }
        }

        private void ApplyEdgeOrientation(string edge, bool vertical, Theme t)
        {
            if (vertical)
            {
                Col0.Width = new GridLength(1, GridUnitType.Star);
                Col1.Width = new GridLength(0);
                Col2.Width = new GridLength(0);
                Col3.Width = new GridLength(0);
                Row0.Height = new GridLength(1, GridUnitType.Star);
                Row1.Height = GridLength.Auto;
                Row2.Height = new GridLength(1, GridUnitType.Star);
                Row3.Height = GridLength.Auto;

                ZoneLeftPanel.Orientation = Orientation.Vertical;
                ZoneLeftPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                ZoneLeftPanel.Margin = new Thickness(0, 6, 0, 0);

                Grid.SetColumn(ZoneCenterPanel, 0);
                Grid.SetRow(ZoneCenterPanel, 1);
                ZoneCenterPanel.Orientation = Orientation.Vertical;
                ZoneCenterPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                ZoneCenterPanel.VerticalAlignment = VerticalAlignment.Center;

                Grid.SetColumn(ZoneRightPanel, 0);
                Grid.SetRow(ZoneRightPanel, 2);
                ZoneRightPanel.Orientation = Orientation.Vertical;
                ZoneRightPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                ZoneRightPanel.VerticalAlignment = VerticalAlignment.Bottom;
                ZoneRightPanel.Margin = new Thickness(0, 0, 0, 4);

                Grid.SetColumn(CornerHit, 0);
                Grid.SetRow(CornerHit, 0);
                CornerHit.Width = double.NaN;
                CornerHit.Height = 6;
                CornerHit.HorizontalAlignment = HorizontalAlignment.Stretch;
                CornerHit.VerticalAlignment = VerticalAlignment.Top;

                Grid.SetColumn(ShowDesktopBox, 0);
                Grid.SetRow(ShowDesktopBox, 3);
                ShowDesktopBox.Width = double.NaN;
                ShowDesktopBox.Height = 10;
                ShowDesktopLine.Width = double.NaN;
                ShowDesktopLine.Height = 1;
                ShowDesktopLine.HorizontalAlignment = HorizontalAlignment.Stretch;
                ShowDesktopLine.VerticalAlignment = VerticalAlignment.Top;
                ShowDesktopLine.Margin = new Thickness(12, 0, 12, 0);

                MainGroup.Orientation = Orientation.Vertical;
                FoldersBox.Orientation = Orientation.Vertical;
                FoldersBox.HorizontalAlignment = HorizontalAlignment.Center;
                FoldersBox.Margin = new Thickness(0, 4, 0, 2);
                PluginsHost.Orientation = Orientation.Vertical;
                PluginsHost.HorizontalAlignment = HorizontalAlignment.Center;
                TrayBox.Orientation = Orientation.Vertical;
                QuickIconsPanel.Orientation = Orientation.Vertical;
                NetGlyph.HorizontalAlignment = HorizontalAlignment.Center;
                VolumeGlyph.HorizontalAlignment = HorizontalAlignment.Center;
                VolumeGlyph.Margin = new Thickness(0, 6, 0, 0);
                BatteryGlyph.HorizontalAlignment = HorizontalAlignment.Center;
                BatteryGlyph.Margin = new Thickness(0, 6, 0, 0);
                QuickButton.Padding = new Thickness(0, 8, 0, 8);

                QuickButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                ClockOuterPanel.Orientation = Orientation.Vertical;
                ClockText.HorizontalAlignment = HorizontalAlignment.Center;
                ClockText.TextAlignment = TextAlignment.Center;
                ClockText.FontSize = 10.5;
                ClockText.LineHeight = double.NaN;
                DateText.HorizontalAlignment = HorizontalAlignment.Center;
                DateText.TextAlignment = TextAlignment.Center;
                DateText.FontSize = 9.5;
                DateText.Opacity = 0.75;
                BellBox.Margin = new Thickness(0, t.ShowClock ? 4 : 0, 0, 0);
                ClockButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                ClockButton.Margin = new Thickness(0);
                ClockButton.Padding = new Thickness(2, 6, 2, 6);

                MediaInnerPanel.Orientation = Orientation.Vertical;
                MediaWidgetBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                MediaWidgetBox.Margin = new Thickness(4, 4, 4, 4);
                MediaWidgetBox.Padding = new Thickness(0, 5, 0, 5);
                bool classic = t.ButtonStyle == "Classic";
                MediaWidgetBox.Resources["ButtonInset"] = classic ? new Thickness(0) : new Thickness(3, 1, 3, 1);
                MediaCoverBox.HorizontalAlignment = HorizontalAlignment.Center;
                MediaCoverBox.Margin = new Thickness(0, 1, 0, 4);
                MediaCoverBox.Cursor = Cursors.Hand;
                MediaInfoBtn.Visibility = Visibility.Collapsed;
                foreach (var mb in new[] { MediaPrevBtn, MediaPlayBtn, MediaNextBtn })
                {
                    mb.HorizontalAlignment = HorizontalAlignment.Stretch;
                    mb.Padding = new Thickness(0, 4, 0, 4);
                    mb.Height = 26;
                    mb.Margin = new Thickness(0, 1, 0, 1);
                }

                foreach (var wBtn in new[] { StatsWidgetBox, NetWidgetBox, WeatherWidgetBox, PomodoroWidgetBox, WorkspaceWidgetBox, EventWidgetBox, DevicesWidgetBox })
                {
                    wBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    wBtn.Padding = new Thickness(0, 5, 0, 5);
                }
                foreach (var tb in new[] { CpuText, RamText, NetDownText, NetUpText })
                {
                    tb.HorizontalAlignment = HorizontalAlignment.Center;
                    tb.TextAlignment = TextAlignment.Center;
                    tb.FontSize = 9.5;
                }
                WeatherShortText.HorizontalAlignment = HorizontalAlignment.Center;
                WeatherShortText.TextAlignment = TextAlignment.Center;
                WeatherShortText.FontSize = 10.5;
                PomodoroText.HorizontalAlignment = HorizontalAlignment.Center;
                PomodoroText.TextAlignment = TextAlignment.Center;
                PomodoroText.FontSize = 10;
                WorkspaceText.HorizontalAlignment = HorizontalAlignment.Center;
                WorkspaceText.TextAlignment = TextAlignment.Center;
                WorkspaceText.FontSize = 10;

                EventInnerPanel.Orientation = Orientation.Vertical;
                EventTitleText.Visibility = Visibility.Collapsed;
                EventTimeText.HorizontalAlignment = HorizontalAlignment.Center;
                EventTimeText.TextAlignment = TextAlignment.Center;
                EventTimeText.FontSize = 9.5;
                DevicesInnerPanel.Orientation = Orientation.Vertical;
            }
            else
            {
                Col0.Width = new GridLength(1, GridUnitType.Star);
                Col1.Width = GridLength.Auto;
                Col2.Width = new GridLength(1, GridUnitType.Star);
                Col3.Width = GridLength.Auto;
                Row0.Height = new GridLength(1, GridUnitType.Star);
                Row1.Height = new GridLength(0);
                Row2.Height = new GridLength(0);
                Row3.Height = new GridLength(0);

                ZoneLeftPanel.Orientation = Orientation.Horizontal;
                ZoneLeftPanel.Margin = new Thickness(6, 0, 0, 0);

                Grid.SetColumn(ZoneCenterPanel, 1);
                Grid.SetRow(ZoneCenterPanel, 0);
                ZoneCenterPanel.Orientation = Orientation.Horizontal;
                ZoneCenterPanel.HorizontalAlignment = HorizontalAlignment.Center;
                ZoneCenterPanel.VerticalAlignment = VerticalAlignment.Stretch;

                Grid.SetColumn(ZoneRightPanel, 2);
                Grid.SetRow(ZoneRightPanel, 0);
                ZoneRightPanel.Orientation = Orientation.Horizontal;
                ZoneRightPanel.HorizontalAlignment = HorizontalAlignment.Right;
                ZoneRightPanel.VerticalAlignment = VerticalAlignment.Stretch;
                ZoneRightPanel.Margin = new Thickness(0, 0, 4, 0);

                Grid.SetColumn(CornerHit, 0);
                Grid.SetRow(CornerHit, 0);
                CornerHit.Width = 6;
                CornerHit.Height = double.NaN;
                CornerHit.HorizontalAlignment = HorizontalAlignment.Left;
                CornerHit.VerticalAlignment = VerticalAlignment.Stretch;

                Grid.SetColumn(ShowDesktopBox, 3);
                Grid.SetRow(ShowDesktopBox, 0);
                ShowDesktopBox.Width = 10;
                ShowDesktopBox.Height = double.NaN;
                ShowDesktopLine.Width = 1;
                ShowDesktopLine.Height = double.NaN;
                ShowDesktopLine.HorizontalAlignment = HorizontalAlignment.Left;
                ShowDesktopLine.VerticalAlignment = VerticalAlignment.Stretch;
                ShowDesktopLine.Margin = new Thickness(0, 14, 0, 14);

                MainGroup.Orientation = Orientation.Horizontal;
                FoldersBox.Orientation = Orientation.Horizontal;
                FoldersBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                FoldersBox.Margin = new Thickness(4, 0, 2, 0);
                PluginsHost.Orientation = Orientation.Horizontal;
                PluginsHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                TrayBox.Orientation = Orientation.Horizontal;
                QuickIconsPanel.Orientation = Orientation.Horizontal;
                VolumeGlyph.Margin = new Thickness(10, 0, 0, 0);
                BatteryGlyph.Margin = new Thickness(10, 0, 0, 0);
                QuickButton.HorizontalAlignment = HorizontalAlignment.Left;
                QuickButton.Padding = new Thickness(10, 0, 10, 0);

                double safeFontSize = double.IsFinite(t.FontSize) && t.FontSize > 0 ? Math.Clamp(t.FontSize, 6, 48) : 12;
                ClockOuterPanel.Orientation = Orientation.Horizontal;
                ClockText.HorizontalAlignment = HorizontalAlignment.Right;
                ClockText.TextAlignment = TextAlignment.Right;
                ClockText.FontSize = safeFontSize;
                ClockText.LineHeight = double.NaN;
                DateText.HorizontalAlignment = HorizontalAlignment.Right;
                DateText.TextAlignment = TextAlignment.Right;
                DateText.FontSize = safeFontSize;
                DateText.Opacity = 1.0;
                BellBox.Margin = new Thickness(t.ShowClock ? 10 : 0, 0, 0, 0);
                ClockButton.HorizontalAlignment = HorizontalAlignment.Left;
                ClockButton.Margin = new Thickness(0, 0, 2, 0);
                ClockButton.Padding = new Thickness(8, 0, 8, 0);

                MediaInnerPanel.Orientation = Orientation.Horizontal;
                MediaWidgetBox.HorizontalAlignment = HorizontalAlignment.Left;
                MediaWidgetBox.Margin = new Thickness(4, 4, 6, 4);
                MediaWidgetBox.Padding = new Thickness(4, 0, 4, 0);
                MediaWidgetBox.Resources.Remove("ButtonInset");
                MediaCoverBox.HorizontalAlignment = HorizontalAlignment.Left;
                MediaCoverBox.Margin = new Thickness(2, 0, 4, 0);
                MediaCoverBox.Cursor = Cursors.Arrow;
                MediaInfoBtn.Visibility = Visibility.Visible;
                foreach (var mb in new[] { MediaPrevBtn, MediaPlayBtn, MediaNextBtn })
                {
                    mb.HorizontalAlignment = HorizontalAlignment.Left;
                    mb.Padding = new Thickness(6, 0, 6, 0);
                    mb.Height = double.NaN;
                    mb.Margin = new Thickness(0);
                }

                StatsWidgetBox.Padding = new Thickness(8, 0, 8, 0);
                NetWidgetBox.Padding = new Thickness(8, 0, 8, 0);
                WeatherWidgetBox.Padding = new Thickness(8, 0, 8, 0);
                PomodoroWidgetBox.Padding = new Thickness(8, 0, 8, 0);
                WorkspaceWidgetBox.Padding = new Thickness(8, 0, 8, 0);
                EventWidgetBox.Padding = new Thickness(6, 0, 6, 0);
                DevicesWidgetBox.Padding = new Thickness(6, 0, 6, 0);
                foreach (var wBtn in new[] { StatsWidgetBox, NetWidgetBox, WeatherWidgetBox, PomodoroWidgetBox, WorkspaceWidgetBox, EventWidgetBox, DevicesWidgetBox })
                    wBtn.HorizontalAlignment = HorizontalAlignment.Left;
                foreach (var tb in new[] { CpuText, RamText, NetDownText, NetUpText })
                {
                    tb.HorizontalAlignment = HorizontalAlignment.Left;
                    tb.TextAlignment = TextAlignment.Left;
                    tb.FontSize = 11;
                }
                WeatherShortText.HorizontalAlignment = HorizontalAlignment.Left;
                WeatherShortText.TextAlignment = TextAlignment.Left;
                WeatherShortText.FontSize = 12;
                PomodoroText.HorizontalAlignment = HorizontalAlignment.Left;
                PomodoroText.TextAlignment = TextAlignment.Left;
                PomodoroText.FontSize = 12;
                WorkspaceText.HorizontalAlignment = HorizontalAlignment.Left;
                WorkspaceText.TextAlignment = TextAlignment.Left;
                WorkspaceText.FontSize = 12;

                EventInnerPanel.Orientation = Orientation.Horizontal;
                EventTitleText.Visibility = Visibility.Visible;
                EventTimeText.HorizontalAlignment = HorizontalAlignment.Left;
                EventTimeText.TextAlignment = TextAlignment.Left;
                EventTimeText.FontSize = 10;
                DevicesInnerPanel.Orientation = Orientation.Horizontal;
            }

            _lastClockText = _lastDateText = _lastCpuText = _lastRamText = _lastNetDownText = _lastNetUpText = _lastWeatherShort = _lastPomodoroText = _lastWorkspaceText = _lastEventKey = _lastDevicesKey = null;

            if (ChevronRotate != null)
            {
                ChevronRotate.Angle = edge switch
                {
                    "Top" => 180,
                    "Left" => 90,
                    "Right" => -90,
                    _ => 0
                };
            }
        }

        private void ApplyLocalization()
        {
            MenuTaskManager.Header = Lang.Get("Bar_TaskManager");
            MenuSettings.Header = Lang.Get("Bar_Settings");
            MenuNewFolderPill.Header = Lang.Get("Bar_NewFolderPill");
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
            var mcBg = MonCfg();
            var radius = new CornerRadius(mcBg?.CornerRadius ?? t.CornerRadius);
            foreach (var b in new[] { BgLayer, ImageLayer, DimLayer }) b.CornerRadius = radius;

            bool floating = (mcBg?.FloatingMargin ?? (int)t.FloatingMargin) > 0 || (mcBg?.CornerRadius ?? (int)t.CornerRadius) > 0;
            TopLine.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
            TopLine.Background = new SolidColorBrush(C(t.BorderColor));
            switch (EffectiveEdge())
            {
                case "Top":
                    TopLine.HorizontalAlignment = HorizontalAlignment.Stretch;
                    TopLine.VerticalAlignment = VerticalAlignment.Bottom;
                    TopLine.Width = double.NaN;
                    TopLine.Height = 1;
                    break;
                case "Left":
                    TopLine.HorizontalAlignment = HorizontalAlignment.Right;
                    TopLine.VerticalAlignment = VerticalAlignment.Stretch;
                    TopLine.Width = 1;
                    TopLine.Height = double.NaN;
                    break;
                case "Right":
                    TopLine.HorizontalAlignment = HorizontalAlignment.Left;
                    TopLine.VerticalAlignment = VerticalAlignment.Stretch;
                    TopLine.Width = 1;
                    TopLine.Height = double.NaN;
                    break;
                default:
                    TopLine.HorizontalAlignment = HorizontalAlignment.Stretch;
                    TopLine.VerticalAlignment = VerticalAlignment.Top;
                    TopLine.Width = double.NaN;
                    TopLine.Height = 1;
                    break;
            }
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
            double effH = MonCfg()?.Height ?? t.Height;
            string key = $"{t.BackgroundImage}|{t.ImageStretch}|{t.ImageOpacity}|{effH}";
            if (key == _imageKey) return _imageBrush;
            _imageKey = key;
            _imageBrush = LoadImageBrushCore(t, effH);
            return _imageBrush;
        }

        private Brush LoadImageBrushCore(Theme t, double effH)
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
                        double h = effH, w = img.PixelHeight > 0 ? img.PixelWidth * h / img.PixelHeight : h;
                        brush.Viewport = new Rect(0, 0, w, h);
                        break;
                    default: brush.Stretch = Stretch.UniformToFill; break;
                }
                return brush;
            }
            catch (Exception ex) { Log(ex); return null; }
        }

        private (int, int, int) _lastShape;
        private static (bool on, bool adminTask)? _autoStartApplied;
        private static readonly object _autoStartLock = new();

        private static void ApplyAutoStart(bool on, bool alwaysAdmin)
        {
            bool wantAdminTask = on && alwaysAdmin && Native.IsSelfElevated();
            var desired = (on, wantAdminTask);
            if (_autoStartApplied == desired) return;
            _autoStartApplied = desired;

            System.Threading.Tasks.Task.Run(() =>
            {
                lock (_autoStartLock)
                {
                    string exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe)) return;
                    bool taskOk = false;

                    if (wantAdminTask)
                    {
                        taskOk = TryRegisterAdminStartupTask(App.AppId, exe);
                        if (taskOk) DeleteRunRegistryValue(App.AppId);
                    }
                    else
                    {
                        TryDeleteStartupTask(App.AppId);
                    }

                    if (on && (!wantAdminTask || !taskOk))
                    {
                        try
                        {
                            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                            run?.SetValue(App.AppId, $"\"{exe}\"");
                        }
                        catch { }
                    }
                    else if (!on)
                    {
                        DeleteRunRegistryValue(App.AppId);
                    }
                }
            });
        }

        private static void DeleteRunRegistryValue(string name)
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (run == null) return;
                if (run.GetValue(name) != null) run.DeleteValue(name, false);
                if (run.GetValue("CustomTaskbartest") != null) run.DeleteValue("CustomTaskbartest", false);
                foreach (var valName in run.GetValueNames())
                {
                    if (run.GetValue(valName) is string val &&
                        val.IndexOf("CustomTaskbar.exe", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        run.DeleteValue(valName, false);
                    }
                }
            }
            catch { }
        }

        private static bool TryRegisterAdminStartupTask(string taskName, string exePath)
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), $"{taskName}_task.xml");
            try
            {
                string user = System.Security.SecurityElement.Escape(System.Security.Principal.WindowsIdentity.GetCurrent().Name);
                string cmd = System.Security.SecurityElement.Escape(exePath);
                string workDir = System.Security.SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? "");
                string xml =
$@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{cmd}</Command>
      <WorkingDirectory>{workDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
                File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Create /F /TN \"{taskName}\" /XML \"{xmlPath}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true
                });
                if (p == null || !p.WaitForExit(4000)) return false;
                if (p.ExitCode != 0)
                {
                    string err = p.StandardError.ReadToEnd();
                    App.Log($"schtasks /Create failed ({p.ExitCode}): {err}");
                    return false;
                }
                App.Log($"schtasks /Create OK: {taskName} -> {exePath}");
                return true;
            }
            catch { return false; }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        private static void TryDeleteStartupTask(string taskName)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{taskName}\" /F")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                p?.WaitForExit(3000);
            }
            catch { }
        }

        // ================= Clock, language, status icons =================

        private void UpdateClock()
        {
            var now = DateTime.Now;
            var dtf = CultureInfo.CurrentCulture.DateTimeFormat;
            bool vertical = IsVerticalEdge();
            string clockStr;
            if (vertical)
            {
                clockStr = _theme.ShowSeconds
                    ? now.ToString("HH:mm:ss")
                    : now.ToString("HH:mm");
            }
            else
            {
                try
                {
                    string fmt = _theme.ShowSeconds ? dtf.LongTimePattern : _theme.ClockFormat;
                    clockStr = now.ToString(fmt);
                }
                catch (FormatException) { clockStr = now.ToString("HH:mm"); }
            }

            if (clockStr != _lastClockText)
            {
                _lastClockText = clockStr;
                ClockText.Text = clockStr;
            }
            string dateStr;
            try { dateStr = vertical ? now.ToString("dd.MM") : now.ToString(string.IsNullOrWhiteSpace(_theme.DateFormat) ? "dd.MM.yyyy" : _theme.DateFormat); }
            catch (FormatException) { dateStr = now.ToString("dd.MM.yyyy"); }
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
            bool effTray = MonCfg()?.ShowTray ?? _theme.ShowTray;
            bool upd = snap.UpdatePending && effTray;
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

        private static string CompactNetSpeed(double bytesPerSec)
        {
            if (bytesPerSec < 1024) return $"{Math.Round(bytesPerSec):0}" + (Lang.Code == "en" ? "B" : "Б");
            double kb = bytesPerSec / 1024.0;
            if (kb < 1024) return (kb >= 100 ? $"{kb:0}" : $"{kb:0.#}") + (Lang.Code == "en" ? "K" : "К");
            double mb = kb / 1024.0;
            if (mb < 1024) return (mb >= 10 ? $"{mb:0}" : $"{mb:0.#}") + (Lang.Code == "en" ? "M" : "М");
            double gb = mb / 1024.0;
            return $"{gb:0.#}" + (Lang.Code == "en" ? "G" : "Г");
        }

        private void UpdateWidgets()
        {
            var snap = TelemetryService.Current;
            bool vertical = IsVerticalEdge();
            if (_theme.WidgetStats)
            {
                string fullCpu = Lang.Format("Widget_Cpu", snap.Cpu);
                string fullRam = Lang.Format("Widget_Ram", snap.Ram);
                string cpu = vertical ? (snap.Cpu >= 100 ? Lang.Format("Widget_CpuCompact", snap.Cpu) : fullCpu.Replace("  ", " ")) : fullCpu;
                string ram = vertical ? (snap.Ram >= 100 ? Lang.Format("Widget_RamCompact", snap.Ram) : fullRam.Replace("  ", " ")) : fullRam;
                if (_lastCpuText != cpu) { _lastCpuText = cpu; CpuText.Text = cpu; }
                if (_lastRamText != ram) { _lastRamText = ram; RamText.Text = ram; }
                StatsWidgetBox.ToolTip = vertical ? $"{fullCpu}\n{fullRam}" : null;
            }
            if (_theme.WidgetNetSpeed)
            {
                string fullDn = "↓ " + SystemStats.Speed(snap.NetDown);
                string fullUp = "↑ " + SystemStats.Speed(snap.NetUp);
                string dn = vertical ? "↓" + CompactNetSpeed(snap.NetDown) : fullDn;
                string up = vertical ? "↑" + CompactNetSpeed(snap.NetUp) : fullUp;
                if (_lastNetDownText != dn) { _lastNetDownText = dn; NetDownText.Text = dn; }
                if (_lastNetUpText != up) { _lastNetUpText = up; NetUpText.Text = up; }
                NetWidgetBox.ToolTip = vertical ? $"{fullDn}\n{fullUp}" : null;
            }
            if (_theme.WidgetMedia)
            {
                var m = snap.Media;
                bool showOnBar = m != null && !_theme.MediaDetached;
                if (_lastMediaVisible != showOnBar) { _lastMediaVisible = showOnBar; MediaWidgetBox.Visibility = Vis(showOnBar); }
                if (showOnBar && m is var (title, artist, playing))
                {
                    if (_lastMediaTitle != title) { _lastMediaTitle = title; MediaTitle.Text = title; }
                    if (_lastMediaArtist != artist) { _lastMediaArtist = artist; MediaArtist.Text = artist; }
                    bool aVis = !string.IsNullOrWhiteSpace(artist);
                    if (_lastMediaArtistVisible != aVis) { _lastMediaArtistVisible = aVis; MediaArtist.Visibility = Vis(aVis); }
                    string mGlyph = playing ? "" : "";
                    if (_lastMediaGlyph != mGlyph) { _lastMediaGlyph = mGlyph; MediaPlayGlyph.Text = mGlyph; }
                    MediaSourceBadge.Visibility = snap.MediaCount > 1 ? Visibility.Visible : Visibility.Collapsed;
                    if (snap.MediaCount > 1 && MediaSourceText.Text != snap.MediaIndexText)
                        MediaSourceText.Text = snap.MediaIndexText;

                    if (!string.Equals(_lastMediaThumbB64, snap.MediaThumbBase64, StringComparison.Ordinal))
                    {
                        _lastMediaThumbB64 = snap.MediaThumbBase64;
                        var img = MediaArtHelper.DecodeCover(snap.MediaThumbBase64);
                        MediaCoverBox.Background = img != null ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : null;
                        MediaCoverBox.Visibility = Vis(img != null);
                    }

                    if (!string.Equals(_lastMediaCoverColor, snap.MediaCoverColor, StringComparison.Ordinal)
                        || _lastMediaAdaptive != _theme.MediaAdaptiveColor)
                    {
                        _lastMediaCoverColor = snap.MediaCoverColor;
                        _lastMediaAdaptive = _theme.MediaAdaptiveColor;
                        ApplyMediaAdaptiveStyle(snap.MediaCoverColor);
                    }

                    string appPrefix = !string.IsNullOrWhiteSpace(snap.MediaAppLabel) ? snap.MediaAppLabel + ": " : "";
                    string tipLine = string.IsNullOrWhiteSpace(artist) || string.Equals(artist, snap.MediaAppLabel, StringComparison.OrdinalIgnoreCase)
                        ? $"{appPrefix}{title}"
                        : $"{appPrefix}{title} — {artist}";
                    string fullTip = snap.MediaCount > 1
                        ? $"{tipLine}\nЛКМ: переключить источник ({snap.MediaIndexText}), ПКМ: меню, перетащите для открепления"
                        : $"{tipLine}\nПКМ: меню, перетащите для открепления";
                    if (!Equals(MediaInfoBtn.ToolTip, fullTip)) MediaInfoBtn.ToolTip = fullTip;
                    if (!Equals(MediaWidgetBox.ToolTip, fullTip)) MediaWidgetBox.ToolTip = fullTip;
                }
            }
            else if (_lastMediaVisible != false)
            {
                _lastMediaVisible = false;
                MediaWidgetBox.Visibility = Visibility.Collapsed;
            }
            if (IsPrimary) TaskbarHost.SyncFloatingMedia(snap);

            if (_theme.WidgetWeather)
            {
                string wsRaw = string.IsNullOrEmpty(snap.WeatherShort) ? "☀ ..." : snap.WeatherShort;
                string ws = wsRaw;
                if (vertical)
                {
                    int sp = wsRaw.IndexOf(' ');
                    if (sp > 0) ws = wsRaw[..sp] + "\n" + wsRaw[(sp + 1)..].TrimStart();
                }
                if (_lastWeatherShort != ws) { _lastWeatherShort = ws; WeatherShortText.Text = ws; }
            }
            if (_theme.WidgetPomodoro)
            {
                string ptRaw = PomodoroService.DisplayText();
                string pt = ptRaw;
                if (vertical)
                {
                    int sp = ptRaw.IndexOf(' ');
                    if (sp > 0) pt = ptRaw[..sp] + "\n" + ptRaw[(sp + 1)..].TrimStart();
                }
                if (_lastPomodoroText != pt) { _lastPomodoroText = pt; PomodoroText.Text = pt; }
            }
            if (_theme.WidgetWorkspace)
            {
                string name = _theme.ActiveWorkspace ?? "Default";
                string wt = vertical ? ("📁\n" + (name.Length > 5 ? name[..5] : name)) : ("📁 " + name);
                if (_lastWorkspaceText != wt) { _lastWorkspaceText = wt; WorkspaceText.Text = wt; }
                WorkspaceWidgetBox.ToolTip = name;
            }
            if (_theme.WidgetNextEvent)
            {
                var ev = WeatherCalendarService.GetNextEventSummary();
                string key = $"{ev.dayTag}|{ev.title}|{ev.timeLabel}";
                if (_lastEventKey != key)
                {
                    _lastEventKey = key;
                    EventDayText.Text = ev.dayTag;
                    EventTitleText.Text = ev.title;
                    EventTimeText.Text = ev.timeLabel;
                    EventTitleText.Opacity = ev.hasEvent ? 1.0 : 0.72;
                    EventWidgetBox.ToolTip = ev.tooltip;
                }
            }
            if (_theme.WidgetDevices)
            {
                var devs = DeviceBatteryService.GetSnapshot();
                if (devs.Count == 0)
                {
                    if (_lastDevicesKey != "")
                    {
                        _lastDevicesKey = "";
                        DevicesWidgetBox.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    if (DevicesWidgetBox.Visibility != Visibility.Visible)
                        DevicesWidgetBox.Visibility = Visibility.Visible;

                    string devKey = (vertical ? "V|" : "H|")
                        + string.Join(";", devs.Select(d => $"{d.Id}:{d.Percent}:{d.IsCharging}"));
                    if (_lastDevicesKey != devKey)
                    {
                        _lastDevicesKey = devKey;
                        DevicesInnerPanel.Children.Clear();
                        var iconFont = (FontFamily)Application.Current.Resources["IconFont"];
                        int count = Math.Min(devs.Count, 4);
                        for (int i = 0; i < count; i++)
                        {
                            var d = devs[i];
                            string glyph = d.Kind switch
                            {
                                "Keyboard" => "\uE765",
                                "Mouse" => "\uE962",
                                "Headset" => "\uE7F6",
                                "Gamepad" => "\uE7FC",
                                _ => "\uE702"
                            };

                            Brush fgBrush = null;
                            if (d.IsCharging) fgBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F));
                            else if (d.Percent <= 15) fgBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                            else if (d.Percent <= 25) fgBrush = new SolidColorBrush(Color.FromRgb(0xF7, 0xB7, 0x31));

                            var ic = new TextBlock
                            {
                                FontFamily = iconFont,
                                Text = glyph,
                                FontSize = vertical ? 10 : 12,
                                VerticalAlignment = VerticalAlignment.Center,
                                Margin = new Thickness(0, 0, vertical ? 2 : 4, 0)
                            };
                            var txt = new TextBlock
                            {
                                Text = d.IsCharging ? $"{d.Percent}%⚡" : $"{d.Percent}%",
                                FontSize = vertical ? 9.5 : 11.5,
                                FontWeight = FontWeights.SemiBold,
                                VerticalAlignment = VerticalAlignment.Center
                            };
                            if (fgBrush != null)
                            {
                                ic.Foreground = fgBrush;
                                txt.Foreground = fgBrush;
                            }
                            else
                            {
                                ic.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                                txt.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                            }

                            var row = new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                VerticalAlignment = VerticalAlignment.Center,
                                HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                                Margin = vertical ? new Thickness(0, i > 0 ? 3 : 0, 0, 0) : new Thickness(i > 0 ? 8 : 0, 0, 0, 0)
                            };
                            row.Children.Add(ic);
                            row.Children.Add(txt);
                            DevicesInnerPanel.Children.Add(row);
                        }

                        var tipLines = devs.Select(d =>
                            $"{d.Name} ({d.Transport}): {d.Percent}%" + (d.IsCharging ? $" ({Lang.Get("Dev_Charging")})" : "")
                        ).ToList();
                        tipLines.Add(Lang.Get("Dev_TooltipHint"));
                        DevicesWidgetBox.ToolTip = string.Join("\n", tipLines);
                    }
                }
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

        private void ApplyMediaAdaptiveStyle(string coverHex)
        {
            var pal = MediaArtHelper.ComputePalette(_theme, coverHex);
            if (pal.HasAdaptive)
            {
                MediaWidgetBox.Background = new SolidColorBrush(pal.Bg);
                MediaWidgetBox.BorderBrush = new SolidColorBrush(pal.Border);
                MediaWidgetBox.Resources["Fg"] = new SolidColorBrush(pal.Fg);
                MediaWidgetBox.Resources["Fg2"] = new SolidColorBrush(pal.Fg2);
                MediaWidgetBox.Resources["HoverBrush"] = new SolidColorBrush(pal.Hover);
                MediaWidgetBox.Resources["ActiveBrush"] = new SolidColorBrush(pal.Active);
                MediaWidgetBox.Resources["ButtonInset"] = new Thickness(1, 3, 1, 3);
            }
            else
            {
                MediaWidgetBox.Resources.Clear();
                MediaWidgetBox.Background = Brushes.Transparent;
                MediaWidgetBox.BorderBrush = Brushes.Transparent;
            }
        }

        private bool MediaClickSuppressed => DateTime.UtcNow < _suppressMediaClickUntil;

        private void MediaPrev_Click(object sender, RoutedEventArgs e) { if (!MediaClickSuppressed) TelemetryService.Media.Previous(); }
        private void MediaPlay_Click(object sender, RoutedEventArgs e) { if (!MediaClickSuppressed) { TelemetryService.Media.PlayPause(); UpdateWidgets(); } }
        private void MediaNext_Click(object sender, RoutedEventArgs e) { if (!MediaClickSuppressed) TelemetryService.Media.Next(); }
        private void MediaSource_Click(object sender, RoutedEventArgs e) { if (!MediaClickSuppressed) { TelemetryService.Media.NextSource(); UpdateWidgets(); } }

        private void MediaWidget_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (Native.GetCursorPos(out var pt))
            {
                _mediaDragOrigin = pt;
                _mediaPointerDown = true;
            }
        }

        private void MediaWidget_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_mediaPointerDown || e.LeftButton != MouseButtonState.Pressed) return;
            if (!Native.GetCursorPos(out var cur)) return;
            if (Math.Abs(cur.X - _mediaDragOrigin.X) < 24 && Math.Abs(cur.Y - _mediaDragOrigin.Y) < 24) return;

            _mediaPointerDown = false;
            _suppressMediaClickUntil = DateTime.UtcNow.AddMilliseconds(450);
            (Mouse.Captured as UIElement)?.ReleaseMouseCapture();
            e.Handled = true;
            TaskbarHost.DetachMediaAtCursor(cur.X, cur.Y);
        }

        private void MediaWidget_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _mediaPointerDown = false;
            if (e.ChangedButton == MouseButton.Left && IsVerticalEdge() && MediaCoverBox.IsMouseOver && !MediaClickSuppressed)
            {
                e.Handled = true;
                TelemetryService.Media.NextSource();
                UpdateWidgets();
            }
        }

        private void MediaWidget_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (TelemetryService.Current.MediaCount < 2) return;
            TelemetryService.Media.NextSource(e.Delta < 0 ? 1 : -1);
            UpdateWidgets();
            e.Handled = true;
        }

        private void MediaWidget_RightClick(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            menu.Opened += (_, _) => Native.ApplyVisualCaptureExclusion(menu, _theme.ExcludeFromCapture);

            var detachMi = new MenuItem { Header = "Открепить плеер на экран" };
            detachMi.Click += (_, _) => TaskbarHost.DetachMediaAtCenter();
            menu.Items.Add(detachMi);

            var adaptMi = new MenuItem { Header = "Цвет под обложку", IsCheckable = true, IsChecked = _theme.MediaAdaptiveColor };
            adaptMi.Click += (_, _) =>
            {
                _theme.MediaAdaptiveColor = !_theme.MediaAdaptiveColor;
                ApplySettings();
                RefreshSettingsUiIfOpen();
            };
            menu.Items.Add(adaptMi);

            var list = TelemetryService.Media.GetSources();
            if (list.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var (key, title, app, playing, active) in list)
                {
                    string state = playing ? "▶" : "⏸";
                    var mi = new MenuItem
                    {
                        Header = $"{state} {app}: {title}",
                        IsChecked = active,
                        Icon = active
                            ? new TextBlock { Text = "✓", FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center }
                            : null
                    };
                    string k = key;
                    mi.Click += (_, _) => { TelemetryService.Media.SelectSource(k); UpdateWidgets(); };
                    menu.Items.Add(mi);
                }
            }
            menu.PlacementTarget = MediaWidgetBox;
            menu.IsOpen = true;
            e.Handled = true;
        }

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
            string edge = EffectiveEdge();
            bool vertical = edge == "Left" || edge == "Right";
            int effH = mc?.Height ?? (int)_theme.Height;
            int effM = mc?.FloatingMargin ?? (int)_theme.FloatingMargin;
            int effR = mc?.CornerRadius ?? (int)_theme.CornerRadius;
            bool effAutoHide = mc?.AutoHide ?? _theme.AutoHide;

            int thick = (int)Math.Round(effH * _scale);
            int m = (int)Math.Round(effM * _scale);

            switch (edge)
            {
                case "Top":
                    _barRect = new Native.RECT { Left = bounds.Left + m, Top = bounds.Top + m, Right = bounds.Right - m, Bottom = bounds.Top + m + thick };
                    _workArea = new Native.RECT { Left = bounds.Left, Top = effAutoHide ? bounds.Top : bounds.Top + thick + m * 2, Right = bounds.Right, Bottom = bounds.Bottom };
                    break;
                case "Left":
                    _barRect = new Native.RECT { Left = bounds.Left + m, Top = bounds.Top + m, Right = bounds.Left + m + thick, Bottom = bounds.Bottom - m };
                    _workArea = new Native.RECT { Left = effAutoHide ? bounds.Left : bounds.Left + thick + m * 2, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
                    break;
                case "Right":
                    _barRect = new Native.RECT { Left = bounds.Right - m - thick, Top = bounds.Top + m, Right = bounds.Right - m, Bottom = bounds.Bottom - m };
                    _workArea = new Native.RECT { Left = bounds.Left, Top = bounds.Top, Right = effAutoHide ? bounds.Right : bounds.Right - thick - m * 2, Bottom = bounds.Bottom };
                    break;
                default: // Bottom
                    _barRect = new Native.RECT { Left = bounds.Left + m, Top = bounds.Bottom - m - thick, Right = bounds.Right - m, Bottom = bounds.Bottom - m };
                    _workArea = new Native.RECT { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = effAutoHide ? bounds.Bottom : bounds.Bottom - thick - m * 2 };
                    break;
            }

            int barW = Math.Max(1, _barRect.Right - _barRect.Left);
            int barH = Math.Max(1, _barRect.Bottom - _barRect.Top);
            int strip = Math.Max(2, (int)Math.Round(2 * _scale));
            int winX = _barRect.Left;
            int winY = _barRect.Top;
            if (effAutoHide && !_autoShown)
            {
                switch (edge)
                {
                    case "Top": winY = bounds.Top + strip - barH; break;
                    case "Left": winX = bounds.Left + strip - barW; break;
                    case "Right": winX = bounds.Right - strip; break;
                    default: winY = bounds.Bottom - strip; break;
                }
            }

            uint flags = Native.SWP_NOACTIVATE | (_fullscreenHidden ? 0 : Native.SWP_SHOWWINDOW);
            // Twice: moving to a monitor with another DPI makes WPF resize the window after the first call.
            for (int pass = 0; pass < 2; pass++)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, winX, winY, barW, barH, flags);

            int radius = (int)Math.Round(effR * _scale);
            var shape = (barW, barH, radius);
            if (shape != _lastShape) { Backdrop.RoundRegion(_hwnd, barW, barH, radius); _lastShape = shape; }
            if (debounceWorkArea) { _workAreaTimer.Stop(); _workAreaTimer.Start(); }
            else { _workAreaTimer.Stop(); EnsureWorkArea(); }

            if (effAutoHide)
            {
                if (!_autoHideTimer.IsEnabled) _autoPos = vertical ? _barRect.Left : _barRect.Top;
                _autoHideTimer.Start();
            }
            else
            {
                _autoHideTimer.Stop();
                _autoShown = true;
                _autoPos = double.NaN;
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
                bool blockedByForeign = false;
                uint selfPid = (uint)Environment.ProcessId;
                IntPtr cur = _hwnd;
                for (int step = 0; step < 32; step++)
                {
                    IntPtr prev = Native.GetWindow(cur, GW_HWNDPREV);
                    if (prev == IntPtr.Zero) break;
                    cur = prev;
                    Native.GetWindowThreadProcessId(prev, out uint pid);
                    if (pid == selfPid || !Native.IsWindowVisible(prev) || Native.IsIconic(prev) || Native.IsCloaked(prev))
                        continue;
                    if ((Native.GetWindowLongPtr(prev, Native.GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) == 0)
                        break;
                    if (Native.IsPopupMenuClass(prev)) continue;
                    if (Native.GetWindowRect(prev, out var pr)
                        && (pr.Right - pr.Left) >= _screen.Bounds.Width * 0.75
                        && (pr.Bottom - pr.Top) >= _screen.Bounds.Height * 0.75
                        && pr.Right > _barRect.Left && pr.Left < _barRect.Right
                        && pr.Bottom > _barRect.Top && pr.Top < _barRect.Bottom)
                    {
                        blockedByForeign = true;
                        break;
                    }
                }
                if (!blockedByForeign) return;
            }
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x1 | 0x2 | Native.SWP_NOACTIVATE);
        }

        // ---- auto-hide: slides off-edge leaving a 2px strip, comes back when the mouse touches the edge ----

        private bool _autoShown = true;
        private double _autoPos = double.NaN;

        private void AutoHideStep()
        {
            bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
            if (!effAutoHide || _usingSystem || _fullscreenHidden) return;
            Native.GetCursorPos(out var p);
            var bounds = _screen.Bounds;
            string edge = EffectiveEdge();
            bool vertical = edge == "Left" || edge == "Right";
            int barW = Math.Max(1, _barRect.Right - _barRect.Left);
            int barH = Math.Max(1, _barRect.Bottom - _barRect.Top);

            bool onThis = p.X >= bounds.Left && p.X < bounds.Right && p.Y >= bounds.Top && p.Y < bounds.Bottom;
            bool overBar = onThis && edge switch
            {
                "Top" => p.Y <= _barRect.Bottom + 4 && p.X >= _barRect.Left && p.X <= _barRect.Right,
                "Left" => p.X <= _barRect.Right + 4 && p.Y >= _barRect.Top && p.Y <= _barRect.Bottom,
                "Right" => p.X >= _barRect.Left - 4 && p.Y >= _barRect.Top && p.Y <= _barRect.Bottom,
                _ => p.Y >= _barRect.Top - 4 && p.X >= _barRect.Left && p.X <= _barRect.Right
            };
            bool hasPopupAbove = (_preview?.IsVisible ?? false) || (_start?.IsVisible ?? false)
                || (_quickPopup?.IsVisible ?? false) || (_calendarPopup?.IsVisible ?? false) || (_folderPopup?.IsVisible ?? false);
            bool busy = OverflowPopup.IsOpen || (BarMenu?.IsOpen ?? false) || hasPopupAbove;
            int trigger = Math.Max(2, (int)Math.Ceiling(2 * _scale));
            bool touchEdge = onThis && edge switch
            {
                "Top" => p.Y < bounds.Top + trigger,
                "Left" => p.X < bounds.Left + trigger,
                "Right" => p.X >= bounds.Right - trigger,
                _ => p.Y >= bounds.Bottom - trigger
            };

            bool wasShown = _autoShown;
            bool want = touchEdge || (_autoShown && overBar) || busy;
            _autoShown = want;

            int strip = Math.Max(2, (int)Math.Round(2 * _scale));
            int shownCoord = vertical ? _barRect.Left : _barRect.Top;
            int hiddenCoord = edge switch
            {
                "Top" => bounds.Top + strip - barH,
                "Left" => bounds.Left + strip - barW,
                "Right" => bounds.Right - strip,
                _ => bounds.Bottom - strip
            };
            if (double.IsNaN(_autoPos)) _autoPos = wasShown ? shownCoord : hiddenCoord;
            const uint SWP_NOZORDER = 0x4;
            IntPtr zInsert = hasPopupAbove ? IntPtr.Zero : Native.HWND_TOPMOST;
            uint zFlag = hasPopupAbove ? SWP_NOZORDER : 0;
            if (!wasShown && want)
            {
                int sx = vertical ? (int)_autoPos : _barRect.Left;
                int sy = vertical ? _barRect.Top : (int)_autoPos;
                Native.SetWindowPos(_hwnd, zInsert, sx, sy, 0, 0, 0x1 | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | zFlag);
            }
            double target = want ? shownCoord : hiddenCoord;
            if (Math.Abs(_autoPos - target) < 1) return;
            _autoPos += (target - _autoPos) * (_theme.Animations ? 0.35 : 1);
            if (Math.Abs(_autoPos - target) < 1) _autoPos = target;
            int nx = vertical ? (int)_autoPos : _barRect.Left;
            int ny = vertical ? _barRect.Top : (int)_autoPos;
            Native.SetWindowPos(_hwnd, zInsert, nx, ny, 0, 0, 0x1 | Native.SWP_NOACTIVATE | zFlag);
        }

        // ---- full-screen apps (video, games): get out of the way like Windows does ----

        private System.Collections.Specialized.NotifyCollectionChangedEventHandler _fullscreenChanged;
        private IntPtr _detectedFullscreenHwnd;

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

        private bool WindowCoversThisMonitor(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.GetWindowRect(h, out var r)) return false;
            var b = _screen.Bounds;
            return r.Left <= b.Left + 2 && r.Top <= b.Top + 2 && r.Right >= b.Right - 2 && r.Bottom >= b.Bottom - 2;
        }

        /// <summary>Only a true full-screen app (game, video) on THIS monitor hides this bar; maximized windows keep working with auto-hide.</summary>
        private bool HasFullscreenApp()
        {
            IntPtr fg = Native.GetForegroundWindow();
            bool fgOnThisMonitor = fg != IntPtr.Zero && string.Equals(Native.MonitorDeviceForWindow(fg), _device, StringComparison.OrdinalIgnoreCase);

            if (fgOnThisMonitor && IsTrueFullscreenApp(fg) && WindowCoversThisMonitor(fg))
            {
                _detectedFullscreenHwnd = fg;
                return true;
            }

            if (fgOnThisMonitor && fg != _hwnd && !WindowTracker.Ignored.Contains(fg)
                && !IsTrueFullscreenApp(fg) && !Native.IsDesktopShellWindow(fg))
            {
                _detectedFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            if (_detectedFullscreenHwnd != IntPtr.Zero)
            {
                if (IsTrueFullscreenApp(_detectedFullscreenHwnd) && WindowCoversThisMonitor(_detectedFullscreenHwnd))
                    return true;
                _detectedFullscreenHwnd = IntPtr.Zero;
            }

            var apps = ShellHost.Manager?.FullScreenHelper?.FullScreenApps?.ToList();
            if (apps == null) return false;
            return apps.Any(a =>
                (a.screen == null || a.screen.IsVirtualScreen ||
                 string.Equals(a.screen.DeviceName, _device, StringComparison.OrdinalIgnoreCase))
                && IsTrueFullscreenApp(a.hWnd) && WindowCoversThisMonitor(a.hWnd));
        }

        private bool IsTrueFullscreenApp(IntPtr h)
        {
            if (h == IntPtr.Zero || h == _hwnd || WindowTracker.Ignored.Contains(h)) return false;
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return false;
            if (Native.IsDesktopShellWindow(h)) return false;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            var clsBuf = new System.Text.StringBuilder(64);
            if (Native.GetClassName(h, clsBuf, clsBuf.Capacity) > 0)
            {
                string cls = clsBuf.ToString();
                if (cls == "Windows.UI.Core.CoreWindow" || cls == "ApplicationFrameInputSinkWindow") return false;
            }
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            const long WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;
            if ((ex & (Native.WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE)) != 0) return false;
            if ((ex & WS_EX_LAYERED) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return false;
            long style = Native.GetWindowLongPtr(h, Native.GWL_STYLE).ToInt64();
            const long WS_POPUP = 0x80000000;
            bool hasFrame = (style & (Native.WS_CAPTION | Native.WS_THICKFRAME)) != 0;
            if (hasFrame && (style & WS_POPUP) == 0) return false;
            return true;
        }

        internal bool ContainsScreenPoint(int x, int y) =>
            _hwnd != IntPtr.Zero && !_fullscreenHidden && Native.IsWindowVisible(_hwnd)
            && Native.GetWindowRect(_hwnd, out var r)
            && x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

        internal void HoldBarForClick(int ms = 1200)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            if (until > _holdFullscreenBarUntil) _holdFullscreenBarUntil = until;
            if (_holdTimer == null)
            {
                _holdTimer = new DispatcherTimer();
                _holdTimer.Tick += (_, _) =>
                {
                    if (_closed) { _holdTimer.Stop(); return; }
                    var rem = _holdFullscreenBarUntil - DateTime.UtcNow;
                    if (rem.TotalMilliseconds > 15) { _holdTimer.Interval = rem; return; }
                    _holdTimer.Stop();
                    UpdateFullscreen();
                };
            }
            _holdTimer.Stop();
            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, (_holdFullscreenBarUntil - DateTime.UtcNow).TotalMilliseconds + 20));
            _holdTimer.Start();
        }

        internal void OnStartClosedNow()
        {
            foreach (var b in TaskbarHost.Bars) b.UpdateFullscreen();
        }

        internal void OnStartClosed() => Dispatcher.BeginInvoke(OnStartClosedNow);

        private void UpdateFullscreen()
        {
            if (_closed || _usingSystem || _hwnd == IntPtr.Zero) return;
            bool popupOpen = (_start?.IsVisible ?? false) || (_quickPopup?.IsVisible ?? false)
                || (_calendarPopup?.IsVisible ?? false) || (_folderPopup?.IsVisible ?? false) || OverflowPopup.IsOpen
                || (BarMenu?.IsOpen ?? false) || (_preview?.IsVisible ?? false)
                || DateTime.UtcNow < _holdFullscreenBarUntil;
            bool any = _theme.HideOnFullscreen && !popupOpen && HasFullscreenApp();
            if (!any && !_theme.HideOnFullscreen) KeepOnTop();
            if (any == _fullscreenHidden) return;
            _fullscreenHidden = any;
            if (any)
            {
                OverflowPopup.IsOpen = false;
                HidePreview();
                _newYear?.Pause();
                PauseStartGif();
                Native.ShowWindow(_hwnd, Native.SW_HIDE);
            }
            else
            {
                bool autoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
                if (autoHide && popupOpen) _autoShown = true;
                else if (autoHide) { _autoShown = false; _autoPos = double.NaN; }
                Native.ShowWindow(_hwnd, Native.SW_SHOWNA);
                if (autoHide) PositionBar();
                KeepOnTop();
                UpdateEventEffect();
                ResumeStartGifIfNeeded();
            }
            TaskbarHost.UpdateGameMode();
        }

        internal void SetGameModeThrottle(bool throttle)
        {
            var wanted = TimeSpan.FromMilliseconds(throttle ? 1000 : 300);
            if (_fastTimer.Interval != wanted) _fastTimer.Interval = wanted;
        }

        private static bool IsScreenPointInElement(FrameworkElement el, int x, int y)
        {
            if (el == null || !el.IsVisible || el.ActualWidth <= 0 || el.ActualHeight <= 0) return false;
            try
            {
                var tl = el.PointToScreen(new Point(0, 0));
                var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
                return x >= tl.X && x <= br.X && y >= tl.Y && y <= br.Y;
            }
            catch { return false; }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x0021, WM_DISPLAYCHANGE = 0x7E, WM_DPICHANGED = 0x2E0, WM_HOTKEY = 0x312, WM_SETTINGCHANGE = 0x1A;

            if (msg == WM_MOUSEACTIVATE)
            {
                if (_start?.IsVisible == true || !_fullscreenHidden)
                    HoldBarForClick(1500);
                // Активируем панель только при клике по иконкам приложений (чтобы не ломать фокус треевым меню вроде «Извлечь USB»).
                bool onTaskList = Native.GetCursorPos(out var pt) && IsScreenPointInElement(TaskList, pt.X, pt.Y);
                if (!onTaskList)
                {
                    handled = true;
                    return (IntPtr)3; // MA_NOACTIVATE
                }
                IntPtr curFg = Native.GetForegroundWindow();
                IntPtr startHwnd = _start != null ? new WindowInteropHelper(_start).Handle : IntPtr.Zero;
                if (curFg != IntPtr.Zero && curFg != _hwnd && curFg != startHwnd && !WindowTracker.Ignored.Contains(curFg))
                {
                    _fgBeforeClick = curFg;
                    _fgBeforeClickAt = DateTime.UtcNow;
                }
                else if (curFg == startHwnd && _start?.IsVisible == true)
                {
                    _fgBeforeClick = IntPtr.Zero;
                }
            }
            else if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId) { Dispatcher.BeginInvoke(Toggle); handled = true; }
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
                Dispatcher.BeginInvoke(() =>
                {
                    SystemTaskbar.Hide();
                    PositionBar();
                    if (this == TaskbarHost.Primary)
                        ShellHost.OnExplorerRestarted();
                });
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
            OverflowPopup.IsOpen = false;
            HidePreview();
            _newYear?.Pause();
            PauseStartGif();
            _autoHideTimer.Stop();
            _start?.HideMenu();
            _folderPopup?.Hide();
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
                    ShellHost.RefreshTrayHost();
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
            finally { _toggling = false; TaskbarHost.SyncFloatingMediaNow(); }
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
            _folderPopup?.Hide();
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
            _folderPopup?.Hide();
            _calendarPopup.ShowAt(PopupBarAnchor(), ElementScreenRect(sender) ?? ElementScreenRect(ClockButton), _theme);
        }

        // ================= Папки-пилюли на панели =================

        internal void RebuildFolderPills()
        {
            if (FoldersBox == null) return;
            FoldersBox.Children.Clear();
            var list = _theme?.TaskbarFolders;
            if (_theme == null || !_theme.ShowFolderPills || list == null || list.Count == 0)
            {
                FoldersBox.Visibility = Visibility.Collapsed;
                return;
            }

            FoldersBox.Visibility = Visibility.Visible;
            bool vertical = IsVerticalEdge();
            bool classic = _theme.ButtonStyle == "Classic";
            bool island = _theme.ButtonStyle == "Island";
            double barThick = MonCfg()?.Height ?? _theme.Height;
            double h = Math.Clamp(barThick - 10, 26, 40);
            double rad = classic ? 0 : island ? h / 2.0 : 8;
            byte pillShade = (byte)(_theme.LightTheme ? 0 : 0xFF);
            Brush restBg = new SolidColorBrush(Color.FromArgb(island ? (byte)0x22 : (byte)0x14, pillShade, pillShade, pillShade));
            Brush openBg = TryFindResource("ActiveBrush") as Brush ?? restBg;
            Brush restBorder = new SolidColorBrush(Color.FromArgb(0x28, pillShade, pillShade, pillShade));
            Brush openBorder = TryFindResource("AccentBrush") as Brush ?? restBorder;

            for (int i = 0; i < list.Count; i++)
            {
                var grp = list[i];
                int idx = i;
                bool isOpen = _folderPopup?.IsVisible == true && _folderPopup.CurrentGroup == grp;

                var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                content.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(grp.Glyph) ? "\xE8B7" : grp.Glyph,
                    FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                    FontSize = 14,
                    Foreground = (Brush)Resources["Fg"],
                    Margin = new Thickness(0, 0, vertical ? 0 : 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (!vertical)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = grp.Name ?? "Папка",
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)Resources["Fg"],
                        MaxWidth = 128,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                var pillShell = new Border
                {
                    CornerRadius = new CornerRadius(rad),
                    Background = isOpen ? openBg : restBg,
                    BorderBrush = isOpen ? openBorder : restBorder,
                    BorderThickness = new Thickness(1),
                    Padding = vertical ? new Thickness(0) : new Thickness(10, 0, 10, 0),
                    Width = vertical ? h : double.NaN,
                    Height = h,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = content
                };

                var btn = new Button
                {
                    Style = (Style)Resources["BarButton"],
                    Padding = new Thickness(0),
                    Margin = vertical ? new Thickness(0, 3, 0, 3) : new Thickness(3, 0, 3, 0),
                    Tag = grp,
                    AllowDrop = true,
                    ToolTip = string.IsNullOrEmpty(grp.FolderPath)
                        ? $"{grp.Name} ({grp.Items?.Count ?? 0}) · ПКМ: настроить / перетащите файлы"
                        : $"{grp.Name} · {grp.FolderPath}",
                    Content = pillShell
                };
                btn.Click += (s, _) => ToggleFolderPill(grp, btn);
                btn.Drop += (_, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                    {
                        grp.Items ??= new();
                        bool added = false;
                        foreach (var f in files)
                            if (!string.IsNullOrWhiteSpace(f) && !grp.Items.Contains(f, StringComparer.OrdinalIgnoreCase))
                            { grp.Items.Add(f); added = true; }
                        if (added)
                        {
                            _theme.Save();
                            TaskbarHost.RefreshFolderPills();
                            RefreshSettingsUiIfOpen();
                        }
                    }
                };
                btn.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ShowFolderPillContextMenu(grp, idx, btn);
                };
                FoldersBox.Children.Add(btn);
            }
        }

        internal void NotifyFolderPopupVisibilityChanged()
        {
            if (FoldersBox == null) return;
            bool classic = _theme.ButtonStyle == "Classic";
            bool island = _theme.ButtonStyle == "Island";
            double h = Math.Clamp((MonCfg()?.Height ?? _theme.Height) - 10, 26, 40);
            byte pillShade = (byte)(_theme.LightTheme ? 0 : 0xFF);
            Brush restBg = new SolidColorBrush(Color.FromArgb(island ? (byte)0x22 : (byte)0x14, pillShade, pillShade, pillShade));
            Brush openBg = TryFindResource("ActiveBrush") as Brush ?? restBg;
            Brush restBorder = new SolidColorBrush(Color.FromArgb(0x28, pillShade, pillShade, pillShade));
            Brush openBorder = TryFindResource("AccentBrush") as Brush ?? restBorder;

            foreach (var child in FoldersBox.Children)
            {
                if (child is Button b && b.Tag is TaskbarFolderGroup grp && b.Content is Border shell)
                {
                    bool isOpen = _folderPopup?.IsVisible == true && _folderPopup.CurrentGroup == grp;
                    shell.Background = isOpen ? openBg : restBg;
                    shell.BorderBrush = isOpen ? openBorder : restBorder;
                }
            }
            UpdateFullscreen();
        }

        private void ToggleFolderPill(TaskbarFolderGroup grp, Button anchorBtn, string initialView = "List")
        {
            _folderPopup ??= new FolderPopoverWindow(this, _theme);
            if (initialView == "List" && (_folderPopup.IsVisible && _folderPopup.CurrentGroup == grp
                || ((DateTime.Now - _folderPopup.HiddenAt).TotalMilliseconds < 250 && _folderPopup.CurrentGroup == grp)))
            {
                _folderPopup.Hide();
                NotifyFolderPopupVisibilityChanged();
                return;
            }
            _quickPopup?.Hide();
            _calendarPopup?.Hide();
            _start?.HideMenu();
            _folderPopup.ShowGroup(_theme, grp, PopupBarAnchor(), ElementScreenRect(anchorBtn), initialView);
        }

        private void ShowFolderPillContextMenu(TaskbarFolderGroup grp, int idx, Button anchorBtn)
        {
            var m = new ContextMenu();
            m.Opened += (_, _) => Native.ApplyVisualCaptureExclusion(m, _theme.ExcludeFromCapture);

            void Add(string header, Action act)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) => act();
                m.Items.Add(mi);
            }

            Add("Открыть", () => ToggleFolderPill(grp, anchorBtn, "List"));
            Add("Добавить программу / файл...", () => ToggleFolderPill(grp, anchorBtn, "Add"));
            Add("Настроить (имя / иконка)...", () => ToggleFolderPill(grp, anchorBtn, "Edit"));
            if (!string.IsNullOrWhiteSpace(grp.FolderPath) && System.IO.Directory.Exists(grp.FolderPath))
                Add("Открыть в Проводнике", () => { try { Process.Start("explorer.exe", $"\"{grp.FolderPath}\""); } catch { } });

            m.Items.Add(new Separator());
            if (idx > 0)
                Add("Переместить влево", () =>
                {
                    (_theme.TaskbarFolders[idx - 1], _theme.TaskbarFolders[idx]) = (_theme.TaskbarFolders[idx], _theme.TaskbarFolders[idx - 1]);
                    _theme.Save();
                    TaskbarHost.RefreshFolderPills();
                    RefreshSettingsUiIfOpen();
                });
            if (idx < _theme.TaskbarFolders.Count - 1)
                Add("Переместить вправо", () =>
                {
                    (_theme.TaskbarFolders[idx + 1], _theme.TaskbarFolders[idx]) = (_theme.TaskbarFolders[idx], _theme.TaskbarFolders[idx + 1]);
                    _theme.Save();
                    TaskbarHost.RefreshFolderPills();
                    RefreshSettingsUiIfOpen();
                });
            Add("Создать новую папку-пилюлю...", () => NewFolderPill_Click(null, null));
            m.Items.Add(new Separator());
            Add("Удалить с панели", () =>
            {
                if (_folderPopup?.IsVisible == true && _folderPopup.CurrentGroup == grp) _folderPopup.Hide();
                _theme.TaskbarFolders.Remove(grp);
                _theme.Save();
                TaskbarHost.RefreshFolderPills();
                RefreshSettingsUiIfOpen();
            });

            m.PlacementTarget = anchorBtn;
            m.IsOpen = true;
        }

        private void NewFolderPill_Click(object sender, RoutedEventArgs e)
        {
            _theme.TaskbarFolders ??= new();
            _theme.ShowFolderPills = true;
            var created = new TaskbarFolderGroup
            {
                Name = $"Папка {_theme.TaskbarFolders.Count + 1}",
                Glyph = "\xE8B7"
            };
            _theme.TaskbarFolders.Add(created);
            _theme.Save();
            TaskbarHost.RefreshFolderPills();
            RefreshSettingsUiIfOpen();
            UpdateLayout();
            var btn = FoldersBox.Children.OfType<Button>().FirstOrDefault(b => b.Tag == created);
            if (btn != null) ToggleFolderPill(created, btn, "Edit");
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

        private void Devices_Click(object s, RoutedEventArgs e) => Native.LaunchShellTarget("ms-settings:bluetooth");

        private void Devices_RightClick(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            DeviceBatteryService.RefreshNow();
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
                if (item.Master.IsRunning) ActivateTargetWindow(item.Master.Hwnd, item.Master.AppName, IntPtr.Zero);
                else WindowTracker.Launch(item.Master);
                return;
            }
            IntPtr fg = Native.GetForegroundWindow();
            int curIdx = item.Windows.IndexOf(fg);
            if (curIdx >= 0 && item.Windows.Count > 1)
                ActivateTargetWindow(item.Windows[(curIdx + 1) % item.Windows.Count], item.Title ?? item.AppName, IntPtr.Zero);
            else
                ActivateTargetWindow(item.Hwnd, item.Title ?? item.AppName, fg);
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
            _preview.WindowClicked += h =>
            {
                string name = _preview.Item?.Title ?? _preview.Item?.AppName ?? "";
                HidePreview();
                _holdFullscreenBarUntil = DateTime.UtcNow.AddMilliseconds(450);
                HoldBarForClick(450);
                ActivateTargetWindow(h, name, IntPtr.Zero);
                UpdateFullscreen();
            };
            _preview.WindowCloseClicked += h =>
            {
                WindowTracker.CloseWindow(h);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
                {
                    try
                    {
                        await System.Threading.Tasks.Task.Delay(150);
                        if (_closed) return;
                        _tracker.Refresh();
                        if (_preview.Item is { IsRunning: true } && _hoverButton != null) ShowPreviewFor(_hoverButton, force: true);
                        else HidePreview();
                    }
                    catch (Exception ex) { Log(ex); }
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
                    string edge = EffectiveEdge();
                    bool bridge = edge switch
                    {
                        "Top" => p.X >= pr.Left - 4 && p.X <= pr.Right + 4 && p.Y >= br.Bottom - 4 && p.Y <= pr.Top + 2,
                        "Left" => p.Y >= pr.Top - 4 && p.Y <= pr.Bottom + 4 && p.X >= br.Right - 4 && p.X <= pr.Left + 2,
                        "Right" => p.Y >= pr.Top - 4 && p.Y <= pr.Bottom + 4 && p.X >= pr.Right - 2 && p.X <= br.Left + 4,
                        _ => p.X >= pr.Left - 4 && p.X <= pr.Right + 4 && p.Y >= pr.Bottom - 2 && p.Y <= br.Top + 4
                    };
                    if (bridge) return true;
                }
            }
            return false;
        }

        private void ShowPreviewFor(FrameworkElement btn, bool force = false)
        {
            if (!_theme.Previews || _dragging) return;
            if (btn?.DataContext is not TaskItem item || !item.IsRunning) return;
            if (!force && !btn.IsMouseOver) return;
            var center = btn.PointToScreen(new Point(btn.ActualWidth / 2, btn.ActualHeight / 2));
            Native.GetWindowRect(_hwnd, out var r);
            bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
            string edge = EffectiveEdge();
            int anchorEdge = edge switch
            {
                "Top" => effAutoHide ? Math.Max(r.Bottom, _barRect.Bottom) : r.Bottom,
                "Left" => effAutoHide ? Math.Max(r.Right, _barRect.Right) : r.Right,
                "Right" => effAutoHide ? Math.Min(r.Left, _barRect.Left) : r.Left,
                _ => effAutoHide ? Math.Min(r.Top, _barRect.Top) : r.Top
            };
            int anchorCross = (edge == "Left" || edge == "Right") ? (int)center.Y : (int)center.X;
            _preview.ShowFor(item, anchorCross, anchorEdge, item.Windows, edge);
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
            ActivateTaskItem(item, (FrameworkElement)sender);
        }

        private void ActivateTaskItem(TaskItem item, FrameworkElement anchor)
        {
            var mods = Keyboard.Modifiers;
            IntPtr effectiveFg = (Native.GetForegroundWindow() == _hwnd && (DateTime.UtcNow - _fgBeforeClickAt).TotalMilliseconds < 2000 && _fgBeforeClick != IntPtr.Zero)
                ? _fgBeforeClick
                : Native.GetForegroundWindow();
            _fgBeforeClick = IntPtr.Zero;

            if (mods.HasFlag(ModifierKeys.Shift))
            {
                HidePreview();
                HoldBarForClick(2200);
                WindowTracker.Launch(item.Master, asAdmin: mods.HasFlag(ModifierKeys.Control));
                UpdateFullscreen();
                return;
            }
            if (!item.IsRunning)
            {
                HidePreview();
                if (item.Master.IsRunning)
                {
                    _holdFullscreenBarUntil = DateTime.UtcNow.AddMilliseconds(450);
                    HoldBarForClick(450);
                    ActivateTargetWindow(item.Master.Hwnd, item.Master.AppName, effectiveFg);
                    _tracker.Refresh();
                }
                else
                {
                    HoldBarForClick(2200);
                    WindowTracker.Launch(item.Master);
                }
                UpdateFullscreen();
                return;
            }
            if (item.Windows.Count == 1 || !_theme.Previews)
            {
                HidePreview();
                _holdFullscreenBarUntil = DateTime.UtcNow.AddMilliseconds(450);
                HoldBarForClick(450);
                // Several windows without previews: cycle through them.
                int i = item.Windows.IndexOf(effectiveFg);
                IntPtr target = i >= 0 && item.Windows.Count > 1 ? item.Windows[(i + 1) % item.Windows.Count] : item.Hwnd;
                ActivateTargetWindow(i >= 0 && item.Windows.Count > 1 ? target : (i >= 0 ? effectiveFg : target),
                    item.Title ?? item.AppName, effectiveFg, wasActive: item.IsActive);
                _tracker.Refresh();
                UpdateFullscreen();
                return;
            }
            // Several windows: show them all to pick from (like Windows).
            _hoverButton = anchor;
            ShowPreviewFor(_hoverButton, force: true);
        }

        private void ActivateTargetWindow(IntPtr h, string appName, IntPtr fgBeforeClick, bool wasActive = false)
        {
            var outcome = WindowTracker.ActivateWindow(h, fgBeforeClick, _hwnd, wasActive);
            if (outcome == Native.ActivateOutcome.ElevatedBlocked && !_shownElevatedHint)
            {
                _shownElevatedHint = true;
                ShowElevatedToast(appName);
            }
        }

        private void ShowElevatedToast(string appName)
        {
            try
            {
                _elevatedToast?.Close();
                var (fg, fg2, hover, accent) = Surface.Colors(_theme);
                var borderColor = Surface.ThemeBorder(_theme, minAlpha: 0x45);
                var (_, bgBrush, _) = Surface.For(_theme);
                bool dark = !_theme.LightTheme;
                Color fallbackBg = dark ? Color.FromArgb(0xEE, 0x20, 0x20, 0x24) : Color.FromArgb(0xF5, 0xF5, 0xF5, 0xF7);

                var win = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ShowActivated = false,
                    Width = 340,
                    SizeToContent = SizeToContent.Height
                };
                _elevatedToast = win;

                var root = new Border
                {
                    CornerRadius = new CornerRadius(_theme.ButtonStyle == "Classic" ? 0 : 12),
                    Background = bgBrush ?? new SolidColorBrush(fallbackBg),
                    BorderBrush = new SolidColorBrush(borderColor),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(14, 12, 14, 12)
                };
                var sp = new StackPanel();
                string title = string.IsNullOrWhiteSpace(appName) ? "Окно запущено от администратора" : $"«{appName}» запущено от администратора";
                sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = new SolidColorBrush(fg), TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(new TextBlock
                {
                    Text = "Windows блокирует управление окнами администратора из обычной панели (UIPI). Перезапустите панель от администратора, чтобы сворачивать и раскрывать его.",
                    FontSize = 11.5, Foreground = new SolidColorBrush(fg2), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10)
                });
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var restart = new Button
                {
                    Content = "От администратора",
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(accent),
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                restart.Click += (_, _) => { win.Close(); App.RestartAsAdmin(); };
                var close = new Button
                {
                    Content = "Скрыть",
                    Padding = new Thickness(10, 5, 10, 5),
                    Background = new SolidColorBrush(hover),
                    Foreground = new SolidColorBrush(fg),
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                close.Click += (_, _) => win.Close();
                btns.Children.Add(restart);
                btns.Children.Add(close);
                sp.Children.Add(btns);
                root.Child = sp;
                win.Content = root;

                double s = _scale > 0 ? _scale : 1;
                var b = _screen.WorkingArea;
                win.Loaded += (_, _) =>
                {
                    win.Left = b.Right / s - win.ActualWidth - 12;
                    win.Top = b.Bottom / s - win.ActualHeight - 12;
                };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                timer.Tick += (_, _) => { timer.Stop(); CloseQuietly(win); };
                win.Closed += (_, _) => { timer.Stop(); if (_elevatedToast == win) _elevatedToast = null; };
                timer.Start();
                win.Show();
            }
            catch { }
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
                Native.BringToFront(target);
                e.Handled = true;
                return;
            }
            var running = _barItems.Where(i => i.IsRunning).ToList();
            if (running.Count == 0) return;
            int cur = running.FindIndex(i => i.IsActive);
            int next = (cur + (e.Delta < 0 ? 1 : -1) + running.Count) % running.Count;
            Native.BringToFront(running[next].Hwnd);
            e.Handled = true;
        }

        private void TaskList_DockMove(object sender, MouseEventArgs e)
        {
            if (!_theme.DockMagnification) return;
            Point pos = e.GetPosition(TaskList);
            double maxScale = Math.Clamp(_theme.DockScale, 1.1, 1.9);
            double radius = Math.Max(70, _theme.ButtonWidth * 2.2);
            string edge = EffectiveEdge();
            bool vertical = edge == "Left" || edge == "Right";
            Point origin = edge switch
            {
                "Top" => new Point(0.5, 0.1),
                "Left" => new Point(0.1, 0.5),
                "Right" => new Point(0.9, 0.5),
                _ => new Point(0.5, 0.9)
            };

            for (int i = 0; i < TaskList.Items.Count; i++)
            {
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
                var btn = VisualTreeHelper.GetChildrenCount(cp) > 0 ? VisualTreeHelper.GetChild(cp, 0) as FrameworkElement : cp;
                if (btn == null) continue;
                Point p = btn.TranslatePoint(new Point(btn.ActualWidth / 2, btn.ActualHeight / 2), TaskList);
                double dist = vertical ? Math.Abs(pos.Y - p.Y) : Math.Abs(pos.X - p.X);
                double factor = dist >= radius ? 0 : Math.Cos((dist / radius) * (Math.PI / 2));
                double s = 1.0 + (maxScale - 1.0) * factor * factor;
                btn.RenderTransformOrigin = origin;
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
        private bool _dragging, _dragMoved, _suppressClick;

        private void Task_PreviewDown(object sender, MouseButtonEventArgs e)
        {
            IntPtr curFg = Native.GetForegroundWindow();
            IntPtr startHwnd = _start != null ? new WindowInteropHelper(_start).Handle : IntPtr.Zero;
            if (curFg != IntPtr.Zero && curFg != _hwnd && curFg != startHwnd && !WindowTracker.Ignored.Contains(curFg))
            {
                _fgBeforeClick = curFg;
                _fgBeforeClickAt = DateTime.UtcNow;
            }
            _downItem = ((FrameworkElement)sender).DataContext as TaskItem;
            _downPos = e.GetPosition(this);
            _dragging = false;
            _dragMoved = false;
        }

        private void Task_PreviewMove(object sender, MouseEventArgs e)
        {
            if (!_theme.DragReorder || _downItem == null || _dragging || e.LeftButton != MouseButtonState.Pressed) return;
            double delta = IsVerticalEdge() ? Math.Abs(e.GetPosition(this).Y - _downPos.Y) : Math.Abs(e.GetPosition(this).X - _downPos.X);
            if (delta < 14) return;
            _dragging = true;
            _dragMoved = false;
            HidePreview();
            TaskList.CaptureMouse();
            TaskList.MouseMove += DragMove;
            TaskList.LostMouseCapture += DragEnd;
            TaskList.PreviewMouseLeftButtonUp += DragUp;
        }

        private void DragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _downItem == null) return;
            bool vertical = IsVerticalEdge();
            double coord = vertical ? e.GetPosition(TaskList).Y : e.GetPosition(TaskList).X;
            int cur = _barItems.IndexOf(_downItem);
            int target = _barItems.Count - 1;
            for (int i = 0; i < _barItems.Count; i++)
            {
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
                var pt = c.TranslatePoint(new Point(0, 0), TaskList);
                double mid = vertical ? pt.Y + c.ActualHeight / 2 : pt.X + c.ActualWidth / 2;
                if (coord < mid) { target = i > cur ? i - 1 : i; break; }
            }
            if (cur >= 0 && target != cur && target >= 0 && target < _barItems.Count)
            {
                int mTarget = _tracker.Items.IndexOf(_barItems[target].Master);
                if (mTarget >= 0)
                {
                    _dragMoved = true;
                    _theme.Order = _tracker.Move(_downItem.Master, mTarget);
                    SyncBarItems();
                }
            }
        }

        private void DragUp(object sender, MouseButtonEventArgs e)
        {
            var clicked = !_dragMoved ? _downItem : null;
            var pos = e.GetPosition(TaskList);
            e.Handled = true;
            TaskList.ReleaseMouseCapture();
            if (clicked != null && pos.X >= -8 && pos.X <= TaskList.ActualWidth + 8 && pos.Y >= -16 && pos.Y <= TaskList.ActualHeight + 16)
            {
                var container = TaskList.ItemContainerGenerator.ContainerFromItem(clicked) as FrameworkElement;
                var anchor = container != null && VisualTreeHelper.GetChildrenCount(container) > 0
                    ? VisualTreeHelper.GetChild(container, 0) as FrameworkElement ?? container
                    : container;
                if (anchor != null) ActivateTaskItem(clicked, anchor);
            }
        }

        private void DragEnd(object sender, MouseEventArgs e)
        {
            TaskList.MouseMove -= DragMove;
            TaskList.LostMouseCapture -= DragEnd;
            TaskList.PreviewMouseLeftButtonUp -= DragUp;
            if (_dragMoved)
            {
                _suppressClick = true;
                _theme.SyncOrderWithWindows = false; // the user arranged it: don't overwrite with Windows' order
                _saveTimer.Stop(); _saveTimer.Start();
            }
            _dragging = false;
            _dragMoved = false;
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

            string startTarget = master.LaunchTarget ?? WindowTracker.PinEntryFor(master);
            if (!string.IsNullOrWhiteSpace(startTarget))
            {
                bool inStart = TaskbarHost.IsPinnedToStart(startTarget);
                var startPin = new MenuItem
                {
                    Header = inStart ? Lang.Get("Start_UnpinStart") : Lang.Get("Start_PinStart"),
                    Icon = MenuGlyph(inStart ? "" : "")
                };
                startPin.Click += (_, _) => TaskbarHost.ToggleStartPin(startTarget);
                menu.Items.Add(startPin);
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

        internal void RefreshSettingsUiIfOpen() => _settings?.Reload();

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
                try
                {
                    await System.Threading.Tasks.Task.Delay(800);
                    if (_closed) return;
                    var t = Theme.ImportFromSystem();
                    t.KeepPersonal(_theme);
                    ReplaceTheme(t);
                    _theme.Save();
                    if (wasOurs)
                    {
                        TaskbarHost.UsingSystem = false;
                        foreach (var b in TaskbarHost.Bars.ToList()) b.SwitchToOurs();
                        ShellHost.RefreshTrayHost();
                    }
                    _settings?.Reload();
                }
                catch (Exception ex) { Log(ex); }
            });
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            TaskbarHost.BeginShutdown();
            Application.Current.Shutdown();
        }
    }
}
