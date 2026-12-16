using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace CustomTaskbar
{
    public class WorkspaceProfile
    {
        public string Name { get; set; } = "Default";
        public List<string> Pinned { get; set; } = new();
    }

    public class StartPinPreset
    {
        public string Name { get; set; } = "Основной";
        public List<string> Pins { get; set; } = new();
    }

    public class TaskbarFolderGroup
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Папка";
        public string Glyph { get; set; } = "\xE8B7";
        public string FolderPath { get; set; } = "";
        public List<string> Items { get; set; } = new();
    }

    public class MonitorConfig
    {
        public int? Height { get; set; }
        public int? FloatingMargin { get; set; }
        public int? CornerRadius { get; set; }
        public bool? AutoHide { get; set; }
        public string Position { get; set; }
        public bool? ShowTray { get; set; }
        public bool? ShowWidgets { get; set; }
        public string AppsMode { get; set; }
    }

    /// <summary>All settings (saved to %APPDATA%\CustomTaskbar\theme.json).</summary>
    public class Theme
    {
        // ---------- Appearance ----------
        /// <summary>Auto (like Windows), Solid, Acrylic, Transparent, Gradient, Image.</summary>
        public string BackgroundMode { get; set; } = "Auto";
        public string Background { get; set; } = "#E61C1C1C";
        public string Background2 { get; set; } = "#FF3A1C71";
        public double GradientAngle { get; set; } = 0;
        public string BackgroundImage { get; set; } = "";
        public double ImageOpacity { get; set; } = 1.0;
        /// <summary>UniformToFill, Fill, Uniform, Tile.</summary>
        public string ImageStretch { get; set; } = "UniformToFill";
        /// <summary>Darkens the image so icons stay readable (0..1).</summary>
        public double ImageDim { get; set; } = 0.25;

        public double Height { get; set; } = 48;
        /// <summary>Screen edge: Bottom, Top, Left, Right.</summary>
        public string Position { get; set; } = "Bottom";
        public double FloatingMargin { get; set; } = 0;
        public double CornerRadius { get; set; } = 0;
        public string BorderColor { get; set; } = "#22FFFFFF";
        public bool UseSystemAccent { get; set; } = true;
        public string Accent { get; set; } = "#FF60CDFF";
        public string Foreground { get; set; } = "#FFFFFFFF";
        public string HoverBackground { get; set; } = "#14FFFFFF";
        public string ActiveBackground { get; set; } = "#1FFFFFFF";
        public bool LightTheme { get; set; } = false;
        public double IconSize { get; set; } = 24;
        public double ButtonWidth { get; set; } = 44;
        public bool ShowTitles { get; set; } = false;
        public double TitleMaxWidth { get; set; } = 140;
        public string Alignment { get; set; } = "Center";
        /// <summary>Modern (Windows 11 buttons), Classic (square + accent line), Island (pills).</summary>
        public string ButtonStyle { get; set; } = "Modern";
        public string FontFamily { get; set; } = "Segoe UI";
        public double FontSize { get; set; } = 12;
        public bool Animations { get; set; } = true;
        public bool DockMagnification { get; set; } = false;
        public double DockScale { get; set; } = 1.45;
        /// <summary>Special seasonal/event theme overlay: None, NewYear.</summary>
        public string EventEffect { get; set; } = "None";

        // ---------- Interface & Displays ----------
        /// <summary>auto, ru, en, uk.</summary>
        public string Language { get; set; } = "auto";
        public bool ShowOnAllDisplays { get; set; } = true;
        /// <summary>All, MainAndWindow, WindowOnly.</summary>
        public string MultiMonitorAppsMode { get; set; } = "All";
        public Dictionary<string, MonitorConfig> MonitorConfigs { get; set; } = new();

        // ---------- Layout Zones (Drag & Drop editor) ----------
        public List<string> ZoneLeft { get; set; } = new() { "Apps", "Folders" };
        public List<string> ZoneCenter { get; set; } = new() { "Media", "Stats", "Net", "Weather", "Pomodoro", "Workspace", "Event", "Devices", "Plugins" };
        public List<string> ZoneRight { get; set; } = new() { "Tray", "Quick", "Clock" };

        // ---------- Elements ----------
        public bool ShowFolderPills { get; set; } = true;
        public List<TaskbarFolderGroup> TaskbarFolders { get; set; } = new();
        public bool ShowWidgets { get; set; } = false;
        public bool ShowSearch { get; set; } = true;
        public bool ShowTaskView { get; set; } = true;
        public bool ShowLanguage { get; set; } = true;
        public bool ShowTray { get; set; } = true;
        public bool ShowClock { get; set; } = true;
        public bool ShowDate { get; set; } = true;
        public bool ShowSeconds { get; set; } = false;
        public bool ShowBell { get; set; } = false;
        public bool ShowNotificationCount { get; set; } = true;
        public bool ShowDesktopButton { get; set; } = true;
        public bool ShowToggleButton { get; set; } = true;
        public string ClockFormat { get; set; } = "HH:mm";
        public string DateFormat { get; set; } = "dd.MM.yyyy";

        // ---------- Popups & Workspaces ----------
        public bool CustomClockFlyout { get; set; } = true;
        public bool CustomQuickSettings { get; set; } = true;
        public string SelectedVpnPath { get; set; } = "";
        public List<string> CustomVpnApps { get; set; } = new();
        public bool WinNumberShortcuts { get; set; } = true;
        public string PreviewStyle { get; set; } = "Default";
        public bool GameModeThrottle { get; set; } = true;
        public string ActiveWorkspace { get; set; } = "Default";
        public List<WorkspaceProfile> Workspaces { get; set; } = new();
        public List<string> PromotedTray { get; set; } = new();
        public List<string> HiddenTray { get; set; } = new();
        public List<string> StartPinnedFolders { get; set; } = new();

        // ---------- Behaviour ----------
        public bool Previews { get; set; } = true;
        public int PreviewDelay { get; set; } = 400;
        public bool PeekOnPreview { get; set; } = true;
        public bool PeekDesktopOnHover { get; set; } = false;
        /// <summary>NewWindow (like Windows) or Close.</summary>
        public string MiddleClick { get; set; } = "NewWindow";
        public bool WheelVolume { get; set; } = true;
        public bool WheelSwitchWindows { get; set; } = false;
        public bool HideOnFullscreen { get; set; } = true;
        public bool AutoHide { get; set; } = false;
        public bool ExcludeFromCapture { get; set; } = false;
        public bool ShowEndTask { get; set; } = false;
        public bool DragReorder { get; set; } = true;
        /// <summary>Copy the button order from the Windows taskbar every start (off after you drag icons yourself).</summary>
        public bool SyncOrderWithWindows { get; set; } = true;
        public bool AutoStart { get; set; } = false;
        public bool AlwaysRunAsAdmin { get; set; } = true;
        public bool AutoUpdate { get; set; } = true;
        public bool PluginsEnabled { get; set; } = false;
        public string InsiderKey { get; set; } = "";

        // ---------- Start & search ----------
        /// <summary>Our own Start menu instead of Windows' (button, corner and Win key).</summary>
        public bool CustomStart { get; set; } = true;
        /// <summary>Search button opens our search instead of Windows'.</summary>
        public bool CustomSearch { get; set; } = true;
        /// <summary>The Win key opens our Start (Win+… shortcuts keep working).</summary>
        public bool WinKeyOpensStart { get; set; } = true;
        /// <summary>Pressing Win a second time while our Start is open opens the Windows Start menu.</summary>
        public bool SecondWinOpensWindowsStart { get; set; } = true;
        public string CustomStartImagePath { get; set; } = "";
        public int StartButtonWidth { get; set; } = 0;
        /// <summary>Auto, Cover, Contain.</summary>
        public string CustomStartImageStretch { get; set; } = "Auto";
        public bool StartShowRecommended { get; set; } = true;
        public int StartColumns { get; set; } = 8;
        public int StartRows { get; set; } = 2;
        /// <summary>How "Все" is shown: Category (like Windows 11), Grid, List.</summary>
        public string StartView { get; set; } = "Category";
        /// <summary>Bumped when the default Start layout changes (re-applies defaults once).</summary>
        public int StartLayoutVersion { get; set; } = 0;
        /// <summary>Auto (like the taskbar icons), Center, Left.</summary>
        public string StartPosition { get; set; } = "Auto";
        public bool StartSearchFiles { get; set; } = true;
        /// <summary>Transparent mode: blur what's behind Start / hidden icons ("glass") so they stay readable.</summary>
        public bool FlyoutBlur { get; set; } = true;
        /// <summary>Transparent mode: tint strength of Start / hidden icons (0..0.9).</summary>
        public double FlyoutOpacity { get; set; } = 0.25;
        public bool StartSearchWeb { get; set; } = true;
        /// <summary>Apps pinned in Start: "shell:AppsFolder\AppId" or file paths.</summary>
        public List<string> StartPinned { get; set; } = new();
        /// <summary>Пользовательские наборы программ меню «Пуск» (Основной, Работа, Игры и т.д.).</summary>
        public string ActiveStartPreset { get; set; } = "Основной";
        public List<StartPinPreset> StartPresets { get; set; } = new();
        /// <summary>Start shows the same pins as Windows' Start. Turns off when you pin or unpin in ours.
        /// Null: settings from an older version, not decided yet.</summary>
        public bool? StartSyncWithWindows { get; set; }

        /// <summary>Your own data and system choices that importing another look must not replace.</summary>
        public void KeepPersonal(Theme from)
        {
            StartPinned = from.StartPinned;
            ActiveStartPreset = from.ActiveStartPreset ?? "Основной";
            StartPresets = from.StartPresets ?? new();
            StartSyncWithWindows = from.StartSyncWithWindows;
            StartLayoutVersion = from.StartLayoutVersion;
            Language = from.Language;
            ShowOnAllDisplays = from.ShowOnAllDisplays;
            MultiMonitorAppsMode = from.MultiMonitorAppsMode;
            AlwaysRunAsAdmin = from.AlwaysRunAsAdmin;
            AutoUpdate = from.AutoUpdate;
            PluginsEnabled = from.PluginsEnabled;
            InsiderKey = from.InsiderKey ?? "";
            MonitorConfigs = from.MonitorConfigs ?? new();
            ZoneLeft = from.ZoneLeft ?? new() { "Apps", "Folders" };
            ZoneCenter = from.ZoneCenter ?? new() { "Media", "Stats", "Net", "Weather", "Pomodoro", "Workspace", "Event", "Devices", "Plugins" };
            ZoneRight = from.ZoneRight ?? new() { "Tray", "Quick", "Clock" };
            ShowFolderPills = from.ShowFolderPills;
            TaskbarFolders = from.TaskbarFolders ?? new();
            Workspaces = from.Workspaces ?? new();
            ActiveWorkspace = from.ActiveWorkspace ?? "Default";
            StartPinnedFolders = from.StartPinnedFolders ?? new();
            SelectedVpnPath = from.SelectedVpnPath ?? "";
            CustomVpnApps = from.CustomVpnApps ?? new();
            ExcludeFromCapture = from.ExcludeFromCapture;
            MediaDetached = from.MediaDetached;
            FloatingMediaLeft = from.FloatingMediaLeft;
            FloatingMediaTop = from.FloatingMediaTop;
            FloatingMediaTopmost = from.FloatingMediaTopmost;
            CustomStartImagePath = from.CustomStartImagePath ?? "";
            StartButtonWidth = from.StartButtonWidth;
            CustomStartImageStretch = from.CustomStartImageStretch ?? "Auto";
        }

        // ---------- Widgets ----------
        public bool WidgetMedia { get; set; } = false;
        public bool MediaAdaptiveColor { get; set; } = true;
        public bool MediaDetached { get; set; } = false;
        public double? FloatingMediaLeft { get; set; } = null;
        public double? FloatingMediaTop { get; set; } = null;
        public bool FloatingMediaTopmost { get; set; } = true;
        public bool WidgetStats { get; set; } = false;
        public bool WidgetNetSpeed { get; set; } = false;
        public bool WidgetWeather { get; set; } = true;
        public string WeatherCity { get; set; } = "";
        public bool WidgetPomodoro { get; set; } = false;
        public bool WidgetWorkspace { get; set; } = false;
        public bool WidgetNextEvent { get; set; } = false;
        public bool WidgetDevices { get; set; } = true;

        // ---------- Data ----------
        /// <summary>Button names in display order (copied from Windows, then changed by dragging).</summary>
        public List<string> Order { get; set; } = new();
        /// <summary>Pinned items: .lnk / .exe paths or "shell:AppsFolder\AppId".</summary>
        public List<string> Pinned { get; set; } = new();
        /// <summary>Apps the user unpinned here that Windows still has pinned.</summary>
        public List<string> Unpinned { get; set; } = new();

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CustomTaskbar");
        public static string FilePath => Path.Combine(Folder, "theme.json");

        private static readonly JsonSerializerOptions Opts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        private static readonly object _saveLock = new();

        public void Sanitize()
        {
            var d = new Theme();
            BackgroundMode ??= d.BackgroundMode;
            Background ??= d.Background;
            Background2 ??= d.Background2;
            BackgroundImage ??= d.BackgroundImage;
            ImageStretch ??= d.ImageStretch;
            Position ??= d.Position;
            BorderColor ??= d.BorderColor;
            Accent ??= d.Accent;
            Foreground ??= d.Foreground;
            HoverBackground ??= d.HoverBackground;
            ActiveBackground ??= d.ActiveBackground;
            Alignment ??= d.Alignment;
            ButtonStyle ??= d.ButtonStyle;
            FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? d.FontFamily : FontFamily;
            FontSize = !double.IsFinite(FontSize) || FontSize <= 0 ? d.FontSize : Math.Clamp(FontSize, 6, 48);
            EventEffect ??= d.EventEffect;
            Language ??= d.Language;
            MultiMonitorAppsMode ??= d.MultiMonitorAppsMode;
            ClockFormat = string.IsNullOrWhiteSpace(ClockFormat) ? d.ClockFormat : ClockFormat;
            DateFormat = string.IsNullOrWhiteSpace(DateFormat) ? d.DateFormat : DateFormat;
            SelectedVpnPath ??= "";
            PreviewStyle ??= d.PreviewStyle;
            ActiveWorkspace = string.IsNullOrWhiteSpace(ActiveWorkspace) ? d.ActiveWorkspace : ActiveWorkspace;
            MiddleClick ??= d.MiddleClick;
            InsiderKey ??= "";
            CustomStartImagePath ??= "";
            CustomStartImageStretch ??= d.CustomStartImageStretch;
            StartView ??= d.StartView;
            StartPosition ??= d.StartPosition;
            ActiveStartPreset = string.IsNullOrWhiteSpace(ActiveStartPreset) ? d.ActiveStartPreset : ActiveStartPreset;
            WeatherCity ??= "";

            MonitorConfigs ??= new();
            ZoneLeft ??= new(d.ZoneLeft);
            ZoneCenter ??= new(d.ZoneCenter);
            ZoneRight ??= new(d.ZoneRight);
            TaskbarFolders ??= new();
            foreach (var f in TaskbarFolders)
            {
                if (f == null) continue;
                f.Id = string.IsNullOrWhiteSpace(f.Id) ? Guid.NewGuid().ToString("N") : f.Id;
                f.Name ??= d.TaskbarFolders.Count > 0 ? d.TaskbarFolders[0].Name : "Folder";
                f.Glyph ??= "\xE8B7";
                f.FolderPath ??= "";
                f.Items ??= new();
            }
            TaskbarFolders.RemoveAll(f => f == null);
            CustomVpnApps ??= new();
            Workspaces ??= new();
            foreach (var w in Workspaces)
            {
                if (w == null) continue;
                w.Name ??= "Default";
                w.Pinned ??= new();
            }
            Workspaces.RemoveAll(w => w == null);
            PromotedTray ??= new();
            HiddenTray ??= new();
            StartPinnedFolders ??= new();
            StartPinned ??= new();
            StartPresets ??= new();
            foreach (var p in StartPresets)
            {
                if (p == null) continue;
                p.Name ??= d.ActiveStartPreset;
                p.Pins ??= new();
            }
            StartPresets.RemoveAll(p => p == null);
            Order ??= new();
            Pinned ??= new();
            Unpinned ??= new();
        }

        public static Theme Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<Theme>(File.ReadAllText(FilePath, System.Text.Encoding.UTF8), Opts) ?? new Theme();
                    loaded.Sanitize();
                    return loaded;
                }
            }
            catch { return new Theme(); /* broken file: defaults, don't overwrite user's file */ }

            // First run: copy everything from the Windows taskbar.
            var t = ImportFromSystem();
            t.Sanitize();
            t.Save();
            return t;
        }

        public void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    string json = JsonSerializer.Serialize(this, Opts);
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
                    File.Move(tmp, FilePath, overwrite: true);
                }
                catch (Exception ex) { try { App.Log("Theme.Save: " + ex.Message); } catch { } }
            }
        }

        // ---------- import from Windows ----------

        private static object Reg(string key, string name) =>
            Registry.GetValue(@"HKEY_CURRENT_USER\" + key, name, null);

        private static string Argb(byte a, byte r, byte g, byte b) => $"#{a:X2}{r:X2}{g:X2}{b:X2}";

        public static bool SystemTransparency() =>
            !(Reg(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency") is int tr && tr == 0);

        public static string SystemAccent()
        {
            if (Reg(@"Software\Microsoft\Windows\DWM", "AccentColor") is int ac)
            {
                uint u = unchecked((uint)ac); // 0xAABBGGRR
                return Argb(0xFF, (byte)u, (byte)(u >> 8), (byte)(u >> 16));
            }
            return "#FF0078D4";
        }

        /// <summary>
        /// Colour Windows 11 uses for the active-app indicator: a lighter shade of the accent in dark mode
        /// (AccentPalette "Light2"), a darker one in light mode ("Dark1").
        /// </summary>
        public static string SystemIndicator(bool lightTheme)
        {
            if (Reg(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette") is byte[] p && p.Length >= 32)
            {
                int i = (lightTheme ? 4 : 1) * 4; // palette = 8 x RGBA
                return Argb(0xFF, p[i], p[i + 1], p[i + 2]);
            }
            return SystemAccent();
        }

        public static Theme ImportFromSystem()
        {
            var t = new Theme();
            double sysH = SystemTaskbar.HeightDip();
            if (sysH >= 24 && sysH <= 200) t.Height = sysH;
            const string adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            const string pers = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

            t.Alignment = Reg(adv, "TaskbarAl") is int al && al == 0 ? "Left" : "Center";
            t.ShowTitles = Reg(adv, "TaskbarGlomLevel") is int glom && glom != 0;
            if (Reg(adv, "TaskbarSmallIcons") is int small && small == 1 || Reg(adv, "TaskbarSi") is int si && si == 0)
            {
                t.IconSize = 18; t.ButtonWidth = 36;
            }
            t.ShowWidgets = Reg(adv, "TaskbarDa") is int da && da == 1;
            t.ShowSeconds = Reg(adv, "ShowSecondsInSystemClock") is int sec && sec == 1;
            t.ShowBell = !(Reg(adv, "ShowNotificationIcon") is int bell && bell == 0) && Reg(adv, "ShowNotificationIcon") != null;

            bool light = Reg(pers, "SystemUsesLightTheme") is int l && l == 1;
            bool transparent = SystemTransparency();
            bool accentBar = Reg(pers, "ColorPrevalence") is int cp && cp == 1;
            byte alpha = transparent ? (byte)0xCC : (byte)0xFF;
            t.LightTheme = light;
            t.Accent = SystemAccent();

            var acc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(t.Accent);
            if (accentBar && !light)
                t.Background = Argb(alpha, (byte)(acc.R * 0.6), (byte)(acc.G * 0.6), (byte)(acc.B * 0.6));
            else if (light)
                t.Background = Argb(alpha, 0xEE, 0xEE, 0xEE);
            else
                t.Background = Argb(alpha, 0x1C, 0x1C, 0x1C);

            if (light)
            {
                t.Foreground = "#FF1A1A1A";
                t.BorderColor = "#1A000000";
                t.HoverBackground = "#0F000000";
                t.ActiveBackground = "#17000000";
            }

            var dtf = CultureInfo.CurrentCulture.DateTimeFormat;
            t.ClockFormat = dtf.ShortTimePattern;
            t.DateFormat = dtf.ShortDatePattern;

            t.ShowSearch = !(Reg(@"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode") is int sm && sm == 0);
            t.ShowTaskView = !(Reg(adv, "ShowTaskViewButton") is int tv && tv == 0);
            t.ShowOnAllDisplays = !(Reg(adv, "MMTaskbarEnabled") is int mme && mme == 0);
            t.MultiMonitorAppsMode = Reg(adv, "MMTaskbarMode") is int mmm ? mmm switch
            {
                1 => "MainAndWindow",
                2 => "WindowOnly",
                _ => "All"
            } : "All";

            t.Pinned = PinnedImport.GetSystemPinned();
            t.Order = TaskbarOrder.Capture();
            return t;
        }

        public Theme Clone()
        {
            var copy = JsonSerializer.Deserialize<Theme>(JsonSerializer.Serialize(this, Opts), Opts) ?? new Theme();
            copy.Sanitize();
            return copy;
        }

        /// <summary>
        /// Factory look: colours, opacity, margins, corner radius, blur and layout.
        /// Pins, button order and behaviour toggles stay as they are.
        /// </summary>
        public void ResetAppearance()
        {
            var d = new Theme();
            BackgroundMode = d.BackgroundMode;
            Background = d.Background;
            Background2 = d.Background2;
            GradientAngle = d.GradientAngle;
            BackgroundImage = d.BackgroundImage;
            ImageOpacity = d.ImageOpacity;
            ImageStretch = d.ImageStretch;
            ImageDim = d.ImageDim;
            Height = d.Height;
            Position = d.Position;
            FloatingMargin = d.FloatingMargin;
            CornerRadius = d.CornerRadius;
            BorderColor = d.BorderColor;
            UseSystemAccent = d.UseSystemAccent;
            Accent = d.Accent;
            Foreground = d.Foreground;
            HoverBackground = d.HoverBackground;
            ActiveBackground = d.ActiveBackground;
            LightTheme = d.LightTheme;
            IconSize = d.IconSize;
            ButtonWidth = d.ButtonWidth;
            ShowTitles = d.ShowTitles;
            TitleMaxWidth = d.TitleMaxWidth;
            Alignment = d.Alignment;
            ButtonStyle = d.ButtonStyle;
            FontFamily = d.FontFamily;
            FontSize = d.FontSize;
            Animations = d.Animations;
            EventEffect = d.EventEffect;
            FlyoutBlur = d.FlyoutBlur;
            FlyoutOpacity = d.FlyoutOpacity;
        }

        /// <summary>
        /// Colours and button style back to neutral before a built-in preset is applied,
        /// so nothing of the previous preset (pills, neon colours...) leaks into the next one.
        /// </summary>
        public void ResetColors(bool light)
        {
            var d = new Theme();
            LightTheme = light;
            ButtonStyle = d.ButtonStyle;
            EventEffect = d.EventEffect;
            Background = light ? "#E6EEEEEE" : d.Background;
            Background2 = d.Background2;
            GradientAngle = d.GradientAngle;
            BorderColor = light ? "#1A000000" : d.BorderColor;
            UseSystemAccent = d.UseSystemAccent;
            Accent = d.Accent;
            Foreground = light ? "#FF1A1A1A" : d.Foreground;
            HoverBackground = light ? "#0F000000" : d.HoverBackground;
            ActiveBackground = light ? "#17000000" : d.ActiveBackground;
        }

        /// <summary>
        /// Full factory defaults reset for all customization options.
        /// Retains only user pinned shortcuts and unpinned list.
        /// </summary>
        public void ResetDefaults()
        {
            var d = new Theme();
            ResetAppearance();

            // Elements
            ShowFolderPills = d.ShowFolderPills;
            ShowWidgets = d.ShowWidgets;
            ShowSearch = d.ShowSearch;
            ShowTaskView = d.ShowTaskView;
            ShowLanguage = d.ShowLanguage;
            ShowTray = d.ShowTray;
            ShowClock = d.ShowClock;
            ShowDate = d.ShowDate;
            ShowSeconds = d.ShowSeconds;
            ShowBell = d.ShowBell;
            ShowDesktopButton = d.ShowDesktopButton;
            ShowToggleButton = d.ShowToggleButton;
            ClockFormat = d.ClockFormat;
            DateFormat = d.DateFormat;

            // Behaviour
            Previews = d.Previews;
            PreviewDelay = d.PreviewDelay;
            PeekOnPreview = d.PeekOnPreview;
            PeekDesktopOnHover = d.PeekDesktopOnHover;
            MiddleClick = d.MiddleClick;
            WheelVolume = d.WheelVolume;
            WheelSwitchWindows = d.WheelSwitchWindows;
            HideOnFullscreen = d.HideOnFullscreen;
            AutoHide = d.AutoHide;
            ExcludeFromCapture = d.ExcludeFromCapture;
            ShowEndTask = d.ShowEndTask;
            ShowOnAllDisplays = d.ShowOnAllDisplays;
            MultiMonitorAppsMode = d.MultiMonitorAppsMode;
            DragReorder = d.DragReorder;
            SyncOrderWithWindows = d.SyncOrderWithWindows;
            AutoStart = d.AutoStart;
            AlwaysRunAsAdmin = d.AlwaysRunAsAdmin;
            AutoUpdate = d.AutoUpdate;

            // Start & search
            CustomStart = d.CustomStart;
            CustomSearch = d.CustomSearch;
            WinKeyOpensStart = d.WinKeyOpensStart;
            SecondWinOpensWindowsStart = d.SecondWinOpensWindowsStart;
            CustomStartImagePath = d.CustomStartImagePath;
            StartButtonWidth = d.StartButtonWidth;
            CustomStartImageStretch = d.CustomStartImageStretch;
            StartShowRecommended = d.StartShowRecommended;
            StartColumns = d.StartColumns;
            StartRows = d.StartRows;
            StartView = d.StartView;
            StartSearchWeb = d.StartSearchWeb;
            StartPosition = d.StartPosition;
            StartSearchFiles = d.StartSearchFiles;

            // Widgets
            WidgetMedia = d.WidgetMedia;
            MediaAdaptiveColor = d.MediaAdaptiveColor;
            MediaDetached = d.MediaDetached;
            FloatingMediaLeft = d.FloatingMediaLeft;
            FloatingMediaTop = d.FloatingMediaTop;
            FloatingMediaTopmost = d.FloatingMediaTopmost;
            WidgetStats = d.WidgetStats;
            WidgetNetSpeed = d.WidgetNetSpeed;
            WidgetNextEvent = d.WidgetNextEvent;
            WidgetDevices = d.WidgetDevices;
        }
    }
}
