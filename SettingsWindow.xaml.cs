using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CustomTaskbar
{
    /// <summary>Windows 11 style settings. Every change is applied to the bar immediately.</summary>
    public partial class SettingsWindow : Window
    {
        private readonly MainWindow _owner;
        private Theme T => _owner.CurrentTheme;
        private string _page = "Appearance";
        private bool _suppressLang;
        private IntPtr _hIconBig, _hIconSmall;

        private static readonly (string id, string key, string glyph)[] Pages =
        {
            ("Appearance", "Page_Appearance", ""),
            ("Size",       "Page_Size",       ""),
            ("Elements",   "Page_Elements",   ""),
            ("Behaviour",  "Page_Behaviour",  ""),
            ("Start",      "Page_Start",      ""),
            ("Widgets",    "Page_Widgets",    ""),
            ("Layout",     "Page_Layout",     ""),
            ("Plugins",    "Page_Plugins",    ""),
            ("Themes",     "Page_Themes",     ""),
            ("Data",       "Page_Data",       ""),
        };

        public SettingsWindow(MainWindow owner)
        {
            _owner = owner;
            InitializeComponent();
            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                ApplyWindowIcon(hwnd);
                int dark = T.LightTheme ? 0 : 1;
                Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                if (Environment.OSVersion.Version.Build >= 22621)
                {
                    var src = HwndSource.FromHwnd(hwnd);
                    if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                    var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
                    int mica = 2; // DWMSBT_MAINWINDOW
                    Native.DwmSetWindowAttribute(hwnd, 38, ref mica, 4);
                    Background = Brushes.Transparent;
                }
            };
            Closed += (_, _) =>
            {
                if (_hIconBig != IntPtr.Zero) { Native.DestroyIcon(_hIconBig); _hIconBig = IntPtr.Zero; }
                if (_hIconSmall != IntPtr.Zero) { Native.DestroyIcon(_hIconSmall); _hIconSmall = IntPtr.Zero; }
            };
            ApplyColors();
            BuildSidebarLang();
            BuildNav();
            ShowPage(_page);
        }

        public void Reload()
        {
            ApplyColors();
            BuildSidebarLang();
            BuildNav();
            ShowPage(_page);
        }

        internal bool BelongsTo(MainWindow window) => _owner == window;

        private void ApplyWindowIcon(IntPtr hwnd)
        {
            try
            {
                var bigStream = Application.GetResourceStream(new Uri("pack://application:,,,/settings.ico"))?.Stream;
                if (bigStream != null)
                {
                    using (bigStream)
                    using (var ico = new System.Drawing.Icon(bigStream, 32, 32))
                    {
                        _hIconBig = Native.CopyIcon(ico.Handle);
                        Native.SendMessage(hwnd, Native.WM_SETICON, (IntPtr)Native.ICON_BIG, _hIconBig);
                    }
                }
                var smallStream = Application.GetResourceStream(new Uri("pack://application:,,,/settings.ico"))?.Stream;
                if (smallStream != null)
                {
                    using (smallStream)
                    using (var ico = new System.Drawing.Icon(smallStream, 16, 16))
                    {
                        _hIconSmall = Native.CopyIcon(ico.Handle);
                        Native.SendMessage(hwnd, Native.WM_SETICON, (IntPtr)Native.ICON_SMALL, _hIconSmall);
                    }
                }
            }
            catch { }
        }

        private void ApplyColors()
        {
            bool light = T.LightTheme;
            Title = Lang.Get("Settings_Title");
            Resources["TextBrush"] = new SolidColorBrush(light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
            Resources["Text2Brush"] = new SolidColorBrush(light ? Color.FromRgb(0x60, 0x60, 0x60) : Color.FromRgb(0xC5, 0xC5, 0xC5));
            Resources["CardBrush"] = new SolidColorBrush(light ? Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
            Resources["ControlBrush"] = new SolidColorBrush(light ? Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
            Resources["ControlHoverBrush"] = new SolidColorBrush(light ? Color.FromArgb(0x80, 0xF9, 0xF9, 0xF9) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Resources["LineBrush"] = new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            Resources["PopupBgBrush"] = new SolidColorBrush(light ? Color.FromRgb(0xF9, 0xF9, 0xF9) : Color.FromRgb(0x2C, 0x2C, 0x2C));
            Resources["AccentBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Theme.SystemAccent()));
            if (Environment.OSVersion.Version.Build >= 22621)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int dark = light ? 0 : 1;
                    Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                }
                Background = Brushes.Transparent;
            }
            else
            {
                Background = new SolidColorBrush(light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20));
            }
        }

        private void BuildSidebarLang()
        {
            _suppressLang = true;
            try
            {
                SidebarLangCombo.Items.Clear();
                var langs = new[]
                {
                    ("auto", Lang.Get("Lang_Auto")),
                    ("ru",   Lang.Get("Lang_Ru")),
                    ("en",   Lang.Get("Lang_En")),
                    ("uk",   Lang.Get("Lang_Uk")),
                };
                int sel = 0;
                for (int i = 0; i < langs.Length; i++)
                {
                    var (code, label) = langs[i];
                    SidebarLangCombo.Items.Add(new ComboBoxItem { Content = label, Tag = code });
                    if (string.Equals(T.Language, code, StringComparison.OrdinalIgnoreCase)) sel = i;
                }
                SidebarLangCombo.SelectedIndex = sel;
            }
            finally { _suppressLang = false; }
        }

        private void SidebarLang_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressLang) return;
            if (SidebarLangCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string code)
                ApplyLanguage(code);
        }

        private void ApplyLanguage(string code)
        {
            T.Language = code;
            Lang.Set(code);
            _owner.ApplySettings();
            Reload();
        }

        private void BuildNav()
        {
            NavPanel.Children.Clear();
            foreach (var (id, key, glyph) in Pages)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TextBlock
                {
                    Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 16,
                    Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center
                });
                content.Children.Add(new TextBlock { Text = Lang.Get(key), VerticalAlignment = VerticalAlignment.Center });
                var rb = new RadioButton { Content = content, GroupName = "nav", Style = (Style)Resources["NavItem"], IsChecked = id == _page };
                string pageId = id;
                rb.Checked += (_, _) => ShowPage(pageId);
                NavPanel.Children.Add(rb);
            }
        }

        // ================= pages =================

        private void ShowPage(string pageId)
        {
            _page = pageId;
            var meta = Pages.FirstOrDefault(p => p.id == pageId);
            PageTitle.Text = Lang.Get(meta.key ?? "Page_Appearance");
            PagePanel.Children.Clear();
            switch (pageId)
            {
                case "Appearance": PageAppearance(); break;
                case "Size":       PageSize(); break;
                case "Elements":   PageElements(); break;
                case "Behaviour":  PageBehaviour(); break;
                case "Start":      PageStart(); break;
                case "Widgets":    PageWidgets(); break;
                case "Layout":     PageLayout(); break;
                case "Plugins":    PagePlugins(); break;
                case "Themes":     PageThemes(); break;
                default:           PageData(); break;
            }
        }

        private void PageAppearance()
        {
            Header(Lang.Get("App_BgHeader"));
            Choice(Lang.Get("App_BgMode"), Lang.Get("App_BgModeDesc"), nameof(Theme.BackgroundMode),
                ("Auto", Lang.Get("App_ModeAuto")), ("Acrylic", Lang.Get("App_ModeAcrylic")),
                ("Solid", Lang.Get("App_ModeSolid")), ("Transparent", Lang.Get("App_ModeTransparent")),
                ("Gradient", Lang.Get("App_ModeGradient")), ("Image", Lang.Get("App_ModeImage")));
            ColorRow(Lang.Get("App_BgColor"), Lang.Get("App_BgColorDesc"), nameof(Theme.Background));
            if (T.BackgroundMode == "Gradient")
            {
                ColorRow(Lang.Get("App_BgColor2"), null, nameof(Theme.Background2));
                SliderRow(Lang.Get("App_GradAngle"), null, nameof(Theme.GradientAngle), 0, 360, "°");
            }
            if (T.BackgroundMode == "Image")
            {
                FileRow(Lang.Get("App_Image"), Lang.Get("App_ImageDesc"), nameof(Theme.BackgroundImage));
                Choice(Lang.Get("App_ImageStretch"), null, nameof(Theme.ImageStretch),
                    ("UniformToFill", Lang.Get("App_StretchFill")), ("Fill", Lang.Get("App_StretchStretch")),
                    ("Uniform", Lang.Get("App_StretchUniform")), ("Tile", Lang.Get("App_StretchTile")));
                SliderRow(Lang.Get("App_ImageOpacity"), null, nameof(Theme.ImageOpacity), 0, 1, "%", percent: true);
                SliderRow(Lang.Get("App_ImageDim"), Lang.Get("App_ImageDimDesc"), nameof(Theme.ImageDim), 0, 0.9, "%", percent: true);
            }
            ColorRow(Lang.Get("App_BorderColor"), null, nameof(Theme.BorderColor));

            Header(Lang.Get("App_ColorsHeader"));
            ColorRow(Lang.Get("App_FgColor"), null, nameof(Theme.Foreground));
            Toggle(Lang.Get("App_SysAccent"), Lang.Get("App_SysAccentDesc"), nameof(Theme.UseSystemAccent), rebuild: true);
            if (!T.UseSystemAccent) ColorRow(Lang.Get("App_CustomAccent"), null, nameof(Theme.Accent));
            ColorRow(Lang.Get("App_HoverBg"), null, nameof(Theme.HoverBackground));
            ColorRow(Lang.Get("App_ActiveBg"), null, nameof(Theme.ActiveBackground));
            Toggle(Lang.Get("App_LightTheme"), Lang.Get("App_LightThemeDesc"), nameof(Theme.LightTheme), rebuild: true);
            Toggle(Lang.Get("App_Animations"), Lang.Get("App_AnimationsDesc"), nameof(Theme.Animations));
            Toggle("Увеличение значков (macOS Dock)", "Плавное увеличение иконок при наведении мыши", nameof(Theme.DockMagnification), rebuild: true);
            if (T.DockMagnification)
                SliderRow("Сила увеличения Dock", null, nameof(Theme.DockScale), 1.15, 1.8, "x", percent: false);
            Choice("Стиль превью окон", null, nameof(Theme.PreviewStyle),
                ("Default", "Обычный"), ("Compact", "Компактный"), ("Large", "Крупный"), ("Minimal", "Мини"));
        }

        private void PageSize()
        {
            string px = Lang.Get("Unit_Px"), pt = Lang.Get("Unit_Pt");
            Header(Lang.Get("Size_Header"));
            SliderRow(Lang.Get("Size_Height"), null, nameof(Theme.Height), 32, 80, px);
            SliderRow(Lang.Get("Size_Icon"), null, nameof(Theme.IconSize), 16, 40, px);
            SliderRow(Lang.Get("Size_BtnWidth"), null, nameof(Theme.ButtonWidth), 32, 72, px);
            SliderRow(Lang.Get("Size_Font"), null, nameof(Theme.FontSize), 10, 16, pt);

            Header(Lang.Get("Size_ShapeHeader"));
            Choice(Lang.Get("Pos_Label"), Lang.Get("Pos_Desc"), nameof(Theme.Position),
                ("Bottom", Lang.Get("Pos_Bottom")),
                ("Top", Lang.Get("Pos_Top")),
                ("Left", Lang.Get("Pos_Left")),
                ("Right", Lang.Get("Pos_Right")));
            SliderRow(Lang.Get("Size_Margin"), Lang.Get("Size_MarginDesc"), nameof(Theme.FloatingMargin), 0, 32, px);
            SliderRow(Lang.Get("Size_Radius"), null, nameof(Theme.CornerRadius), 0, 32, px);
            Choice(Lang.Get("Size_Align"), null, nameof(Theme.Alignment),
                ("Left", Lang.Get("Size_AlignLeft")), ("Center", Lang.Get("Size_AlignCenter")));
            Toggle(Lang.Get("Size_Titles"), Lang.Get("Size_TitlesDesc"), nameof(Theme.ShowTitles));
            SliderRow(Lang.Get("Size_TitleWidth"), null, nameof(Theme.TitleMaxWidth), 60, 300, px);
        }

        private void PageElements()
        {
            Header(Lang.Get("El_LeftHeader"));
            Toggle(Lang.Get("El_Widgets"), Lang.Get("El_WidgetsDesc"), nameof(Theme.ShowWidgets));
            Toggle(Lang.Get("El_Search"), null, nameof(Theme.ShowSearch));
            Toggle(Lang.Get("El_TaskView"), null, nameof(Theme.ShowTaskView));
            Header(Lang.Get("El_RightHeader"));
            Toggle(Lang.Get("El_Tray"), null, nameof(Theme.ShowTray));
            Toggle(Lang.Get("El_Lang"), null, nameof(Theme.ShowLanguage));
            Toggle(Lang.Get("El_Clock"), null, nameof(Theme.ShowClock));
            Toggle(Lang.Get("El_Date"), null, nameof(Theme.ShowDate));
            Toggle(Lang.Get("El_Seconds"), null, nameof(Theme.ShowSeconds));
            Toggle(Lang.Get("El_Bell"), null, nameof(Theme.ShowBell));
            Toggle("Счётчик уведомлений Windows", "Показывать количество непрочитанных тостов на значке колокольчика", nameof(Theme.ShowNotificationCount));
            Toggle("Календарь и погода по клику на часы", "Открывать свой попап вместо панели Windows", nameof(Theme.CustomClockFlyout));
            Toggle("Быстрые переключатели и аудиомикшер", "По клику на сеть/громкость открывать выбор устройства, микшер, яркость, DND", nameof(Theme.CustomQuickSettings));
            var vpnClients = VpnService.DiscoverClients(T, force: true);
            var vpnOpts = new List<(string value, string label)> { ("", "Автопоиск (Happ, v2rayTun и др.)") };
            foreach (var vc in vpnClients) vpnOpts.Add((vc.Id, vc.Name));
            ComboRow("VPN-клиент в быстрых настройках", "Используется при нажатии на плитку VPN (ЛКМ — переключить, ПКМ — выбор и открытие окна)", nameof(Theme.SelectedVpnPath), true, vpnOpts.ToArray());
            ActionRow("Добавить свой VPN (.exe)", "Выберите программу вручную, если её нет в автопоиске", "Выбрать .exe...", () =>
            {
                var dlg = new OpenFileDialog { Filter = "Программы (*.exe)|*.exe", Title = "Выберите VPN-клиент" };
                if (dlg.ShowDialog(this) != true) return;
                T.CustomVpnApps ??= new List<string>();
                if (!T.CustomVpnApps.Contains(dlg.FileName, StringComparer.OrdinalIgnoreCase))
                    T.CustomVpnApps.Add(dlg.FileName);
                T.SelectedVpnPath = dlg.FileName;
                Changed();
                Reload();
            });
            Toggle(Lang.Get("El_Desktop"), null, nameof(Theme.ShowDesktopButton));
            Toggle(Lang.Get("El_Toggle"), Lang.Get("El_ToggleDesc"), nameof(Theme.ShowToggleButton));
        }

        private void PageBehaviour()
        {
            Header(Lang.Get("Beh_WindowsHeader"));
            Toggle(Lang.Get("Beh_Previews"), null, nameof(Theme.Previews));
            SliderRow(Lang.Get("Beh_PreviewDelay"), null, nameof(Theme.PreviewDelay), 0, 1500, Lang.Get("Unit_Ms"));
            Toggle(Lang.Get("Beh_PeekPreview"), Lang.Get("Beh_PeekPreviewDesc"), nameof(Theme.PeekOnPreview));
            Toggle(Lang.Get("Beh_PeekDesktop"), Lang.Get("Beh_PeekDesktopDesc"), nameof(Theme.PeekDesktopOnHover));
            Choice(Lang.Get("Beh_MiddleClick"), null, nameof(Theme.MiddleClick),
                ("NewWindow", Lang.Get("Beh_MidNew")), ("Close", Lang.Get("Beh_MidClose")));
            Toggle(Lang.Get("Beh_Drag"), Lang.Get("Beh_DragDesc"), nameof(Theme.DragReorder));
            Toggle(Lang.Get("Beh_SyncOrder"), Lang.Get("Beh_SyncOrderDesc"), nameof(Theme.SyncOrderWithWindows));
            Toggle(Lang.Get("Beh_WheelSwitch"), Lang.Get("Beh_WheelSwitchDesc"), nameof(Theme.WheelSwitchWindows));
            Toggle(Lang.Get("Beh_WheelVol"), Lang.Get("Beh_WheelVolDesc"), nameof(Theme.WheelVolume));
            Toggle(Lang.Get("Beh_EndTask"), Lang.Get("Beh_EndTaskDesc"), nameof(Theme.ShowEndTask));

            Header(Lang.Get("Beh_BarHeader"));
            Toggle(Lang.Get("Beh_HideFullscreen"), Lang.Get("Beh_HideFullscreenDesc"), nameof(Theme.HideOnFullscreen));
            Toggle("Игровой режим (экономия ресурсов)", "Снижать частоту опроса TelemetryService и WindowTracker в полноэкранном режиме", nameof(Theme.GameModeThrottle));
            Toggle("Горячие клавиши Win + 1..9", "Переключение и запуск закреплённых приложений с клавиатуры", nameof(Theme.WinNumberShortcuts));
            Toggle(Lang.Get("Beh_AutoHide"), Lang.Get("Beh_AutoHideDesc"), nameof(Theme.AutoHide));
            Toggle(Lang.Get("Beh_ExcludeCapture"), Lang.Get("Beh_ExcludeCaptureDesc"), nameof(Theme.ExcludeFromCapture));
            Toggle(Lang.Get("Beh_AutoStart"), null, nameof(Theme.AutoStart));
            var adminToggle = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = T.AlwaysRunAsAdmin };
            adminToggle.Click += (_, _) =>
            {
                T.AlwaysRunAsAdmin = adminToggle.IsChecked == true;
                Changed();
                if (T.AlwaysRunAsAdmin && !Native.IsSelfElevated()) App.RestartAsAdmin();
            };
            Card("Всегда запускать от имени администратора",
                "Для сворачивания и разворачивания окон администратора (Happ, Диспетчер задач и игр). При автозапуске создаётся задача без UAC при входе.",
                adminToggle);
            if (Native.IsSelfElevated())
                ActionRow("Права администратора", "Панель запущена от имени администратора — управление окнами Happ, Диспетчера задач и игр активно", "Активно", () => { });
            else
                ActionRow("Права администратора", "Нужно для сворачивания/разворачивания окон от администратора (Happ, Диспетчер задач и т.д.)", "Перезапустить от админа", () => App.RestartAsAdmin());

            Header(Lang.Get("Beh_MultiDisplayHeader"));
            Toggle(Lang.Get("Beh_ShowAllDisplays"), Lang.Get("Beh_ShowAllDisplaysDesc"), nameof(Theme.ShowOnAllDisplays), rebuild: true);
            ComboRow(Lang.Get("Beh_MultiAppsLabel"), null, nameof(Theme.MultiMonitorAppsMode), enabled: T.ShowOnAllDisplays,
                ("All", Lang.Get("Beh_MultiAppsAll")),
                ("MainAndWindow", Lang.Get("Beh_MultiAppsMainAndWin")),
                ("WindowOnly", Lang.Get("Beh_MultiAppsWinOnly")));
            MonitorOverridesUi();

            Header(Lang.Get("Lang_Header"));
            LanguageRow();
        }

        private void PageStart()
        {
            Header(Lang.Get("Start_Header"));
            Toggle(Lang.Get("Start_Custom"), Lang.Get("Start_CustomDesc"), nameof(Theme.CustomStart), rebuild: true);
            Toggle(Lang.Get("Start_WinKey"), Lang.Get("Start_WinKeyDesc"), nameof(Theme.WinKeyOpensStart), rebuild: true);
            Toggle(Lang.Get("Start_SecondWinKey"), Lang.Get("Start_SecondWinKeyDesc"),
                nameof(Theme.SecondWinOpensWindowsStart), enabled: T.CustomStart && T.WinKeyOpensStart);
            Choice(Lang.Get("Start_Pos"), null, nameof(Theme.StartPosition),
                ("Auto", Lang.Get("Start_PosAuto")), ("Center", Lang.Get("Start_PosCenter")), ("Left", Lang.Get("Start_PosLeft")));
            SliderRow(Lang.Get("Start_Cols"), null, nameof(Theme.StartColumns), 3, 9, "");
            SliderRow(Lang.Get("Start_Rows"), null, nameof(Theme.StartRows), 1, 6, "");
            Toggle(Lang.Get("Start_Recommended"), Lang.Get("Start_RecommendedDesc"), nameof(Theme.StartShowRecommended));
            Toggle(Lang.Get("Start_Blur"), Lang.Get("Start_BlurDesc"), nameof(Theme.FlyoutBlur));
            SliderRow(Lang.Get("Start_Opacity"), Lang.Get("Start_OpacityDesc"), nameof(Theme.FlyoutOpacity), 0, 0.9, "%", percent: true);
            ActionRow(Lang.Get("Start_SyncPins"), Lang.Get("Start_SyncPinsDesc"), Lang.Get("Common_Copy"),
                () => { T.StartPinned.Clear(); T.StartSyncWithWindows = true; StartImport.Invalidate(); _owner.ApplySettings(); });

            Header(Lang.Get("Start_SearchHeader"));
            Toggle(Lang.Get("Start_CustomSearch"), Lang.Get("Start_CustomSearchDesc"), nameof(Theme.CustomSearch));
            Toggle(Lang.Get("Start_SearchFiles"), Lang.Get("Start_SearchFilesDesc"), nameof(Theme.StartSearchFiles));
            Toggle(Lang.Get("Start_SearchWeb"), null, nameof(Theme.StartSearchWeb));

            Header(Lang.Get("Start_BtnHeader"));
            FileRow(Lang.Get("Start_BtnImage"), Lang.Get("Start_BtnImageDesc"), nameof(Theme.CustomStartImagePath), allowClear: true);
            SliderRow(Lang.Get("Start_BtnWidth"), Lang.Get("Start_BtnWidthDesc"), nameof(Theme.StartButtonWidth), 0, 260, " px", zeroLabel: Lang.Get("Common_Auto"));
            Choice(Lang.Get("Start_BtnStretch"), null, nameof(Theme.CustomStartImageStretch),
                ("Auto", Lang.Get("Start_StretchAuto")),
                ("Cover", Lang.Get("Start_StretchCover")),
                ("Contain", Lang.Get("Start_StretchContain")));
        }

        private void PageWidgets()
        {
            Header(Lang.Get("Wid_Header"));
            Toggle(Lang.Get("Wid_Media"), Lang.Get("Wid_MediaDesc"), nameof(Theme.WidgetMedia), rebuild: true);
            Toggle(Lang.Get("Wid_MediaAdaptive"), Lang.Get("Wid_MediaAdaptiveDesc"), nameof(Theme.MediaAdaptiveColor), enabled: T.WidgetMedia);
            Toggle(Lang.Get("Wid_MediaDetached"), Lang.Get("Wid_MediaDetachedDesc"), nameof(Theme.MediaDetached), enabled: T.WidgetMedia);
            Toggle(Lang.Get("Wid_Stats"), Lang.Get("Wid_StatsDesc"), nameof(Theme.WidgetStats));
            Toggle(Lang.Get("Wid_Net"), Lang.Get("Wid_NetDesc"), nameof(Theme.WidgetNetSpeed));
            Toggle("Виджет погоды на панели", "Краткая температура и иконка погоды (клик открывает прогноз и календарь)", nameof(Theme.WidgetWeather));
            TextRow("Город для погоды", "Оставьте пустым для автоопределения по IP", nameof(Theme.WeatherCity));
            Toggle("Таймер фокуса (Pomodoro)", "Компактный таймер 25/5 прямо на панели (ЛКМ — старт/пауза, ПКМ — меню)", nameof(Theme.WidgetPomodoro));
            Toggle("Переключатель профилей (Workspaces)", "Показывать активный профиль рабочего пространства на панели", nameof(Theme.WidgetWorkspace));
            Toggle(Lang.Get("Wid_NextEvent"), Lang.Get("Wid_NextEventDesc"), nameof(Theme.WidgetNextEvent));
            Toggle(Lang.Get("Wid_Devices"), Lang.Get("Wid_DevicesDesc"), nameof(Theme.WidgetDevices));

            Header("Папки-пилюли на панели");
            Toggle(Lang.Get("Wid_FolderPills"), Lang.Get("Wid_FolderPillsDesc"), nameof(Theme.ShowFolderPills), rebuild: true);
            BuildFolderPillsSettingsUi();
        }

        private void BuildFolderPillsSettingsUi()
        {
            T.TaskbarFolders ??= new();
            var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
            actions.Children.Add(MakeSmallActionBtn("+ Новая папка-пилюля", () =>
            {
                T.ShowFolderPills = true;
                T.TaskbarFolders.Add(new TaskbarFolderGroup
                {
                    Name = $"Папка {T.TaskbarFolders.Count + 1}",
                    Glyph = "\xE8B7"
                });
                Changed(rebuild: true);
            }));
            actions.Children.Add(MakeSmallActionBtn("+ Из набора «Пуска»", () =>
            {
                var presets = TaskbarHost.GetStartPresetSnapshots();
                if (presets.Count == 0) return;

                var m = new ContextMenu();
                foreach (var (name, pins) in presets)
                {
                    var mi = new MenuItem { Header = $"{name} ({pins.Count})" };
                    var nCopy = name;
                    var pCopy = pins.ToList();
                    mi.Click += (_, _) =>
                    {
                        T.ShowFolderPills = true;
                        T.TaskbarFolders.Add(new TaskbarFolderGroup
                        {
                            Name = nCopy,
                            Glyph = "\xE8F1",
                            Items = pCopy
                        });
                        Changed(rebuild: true);
                    };
                    m.Items.Add(mi);
                }
                m.PlacementTarget = PagePanel;
                m.IsOpen = true;
            }));
            actions.Children.Add(MakeSmallActionBtn("+ Папка с диска...", () =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Выберите папку для пилюли на панели задач",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                if (dlg.ShowDialog(this) == true && System.IO.Directory.Exists(dlg.FolderName))
                {
                    T.ShowFolderPills = true;
                    string fn = System.IO.Path.GetFileName(dlg.FolderName.TrimEnd('\\', '/'));
                    T.TaskbarFolders.Add(new TaskbarFolderGroup
                    {
                        Name = string.IsNullOrWhiteSpace(fn) ? dlg.FolderName : fn,
                        Glyph = "\xE8B7",
                        FolderPath = dlg.FolderName
                    });
                    Changed(rebuild: true);
                }
            }));
            PagePanel.Children.Add(actions);

            for (int i = 0; i < T.TaskbarFolders.Count; i++)
            {
                var grp = T.TaskbarFolders[i];
                int idx = i;
                int count = (grp.Items?.Count ?? 0);
                string desc = !string.IsNullOrWhiteSpace(grp.FolderPath)
                    ? (count > 0 ? $"Элементов: {count} · Папка: {grp.FolderPath}" : $"Папка: {grp.FolderPath}")
                    : $"Закреплено программ: {count}";

                var rowBtns = new StackPanel { Orientation = Orientation.Horizontal };
                if (idx > 0)
                {
                    var up = MakeSmallActionBtn("↑", () =>
                    {
                        (T.TaskbarFolders[idx - 1], T.TaskbarFolders[idx]) = (T.TaskbarFolders[idx], T.TaskbarFolders[idx - 1]);
                        Changed(rebuild: true);
                    });
                    rowBtns.Children.Add(up);
                }
                if (idx < T.TaskbarFolders.Count - 1)
                {
                    var dn = MakeSmallActionBtn("↓", () =>
                    {
                        (T.TaskbarFolders[idx + 1], T.TaskbarFolders[idx]) = (T.TaskbarFolders[idx], T.TaskbarFolders[idx + 1]);
                        Changed(rebuild: true);
                    });
                    rowBtns.Children.Add(dn);
                }
                rowBtns.Children.Add(MakeSmallActionBtn("Удалить", () =>
                {
                    T.TaskbarFolders.RemoveAt(idx);
                    Changed(rebuild: true);
                }));
                Card($"{grp.Name}", desc, rowBtns, enabled: T.ShowFolderPills);
            }
        }

        private Button MakeSmallActionBtn(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = (Brush)Resources["ControlBrush"],
                Foreground = (Brush)Resources["TextBrush"],
                BorderBrush = (Brush)Resources["LineBrush"],
                BorderThickness = new Thickness(1),
                FontSize = 12
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        private static string CustomThemesFile => System.IO.Path.Combine(Theme.Folder, "user_themes.json");

        private static List<(string name, string json)> LoadUserThemes()
        {
            var list = new List<(string, string)>();
            try
            {
                if (System.IO.File.Exists(CustomThemesFile))
                {
                    var items = System.Text.Json.JsonSerializer.Deserialize<List<string[]>>(System.IO.File.ReadAllText(CustomThemesFile, System.Text.Encoding.UTF8));
                    if (items != null)
                        foreach (var arr in items)
                            if (arr.Length >= 2) list.Add((arr[0], arr[1]));
                }
            }
            catch (Exception ex)
            {
                App.Log("user themes: " + ex.Message);
                try { System.IO.File.Copy(CustomThemesFile, CustomThemesFile + ".bak", true); } catch { }
            }
            return list;
        }

        private static void SaveUserThemes(List<(string name, string json)> themes)
        {
            try
            {
                var list = themes.Select(t => new[] { t.name, t.json }).ToList();
                System.IO.Directory.CreateDirectory(Theme.Folder);
                System.IO.File.WriteAllText(CustomThemesFile, System.Text.Json.JsonSerializer.Serialize(list, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), System.Text.Encoding.UTF8);
            }
            catch (Exception ex) { App.Log("user themes save: " + ex.Message); }
        }

        private void PageThemes()
        {
            Header(Lang.Get("Themes_CreateHeader"));
            var addCard = new Border
            {
                Background = (Brush)Resources["CardBrush"],
                BorderBrush = (Brush)Resources["LineBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 4, 0, 16)
            };

            var addStack = new StackPanel();
            addStack.Children.Add(new TextBlock
            {
                Text = Lang.Get("Themes_SaveTitle"),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Resources["TextBrush"]
            });
            addStack.Children.Add(new TextBlock
            {
                Text = Lang.Get("Themes_SaveDesc"),
                FontSize = 12,
                Foreground = (Brush)Resources["Text2Brush"],
                Margin = new Thickness(0, 4, 0, 14)
            });

            var inputRow = new Grid();
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Height = 36,
                Text = Lang.Get("Themes_DefaultName"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = (Brush)Resources["ControlBrush"],
                Foreground = (Brush)Resources["TextBrush"],
                BorderBrush = (Brush)Resources["LineBrush"],
                CaretBrush = (Brush)Resources["TextBrush"],
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 12, 0),
                FontSize = 13
            };
            Grid.SetColumn(nameBox, 0);
            inputRow.Children.Add(nameBox);

            var saveBtn = new Button
            {
                Content = Lang.Get("Themes_SaveBtn"),
                Style = (Style)Resources["Btn"],
                Height = 36,
                Padding = new Thickness(18, 0, 18, 0),
                FontWeight = FontWeights.SemiBold
            };
            saveBtn.Click += (_, _) =>
            {
                string tName = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(tName)) return;
                var copy = T.Clone();
                copy.Pinned.Clear(); copy.Order.Clear(); copy.Unpinned.Clear();
                string json = System.Text.Json.JsonSerializer.Serialize(copy);
                var all = LoadUserThemes();
                all.RemoveAll(x => string.Equals(x.name, tName, StringComparison.OrdinalIgnoreCase));
                all.Insert(0, (tName, json));
                SaveUserThemes(all);
                Reload();
            };
            Grid.SetColumn(saveBtn, 1);
            inputRow.Children.Add(saveBtn);

            addStack.Children.Add(inputRow);
            addCard.Child = addStack;
            PagePanel.Children.Add(addCard);

            var userThemes = LoadUserThemes();
            if (userThemes.Count > 0)
            {
                Header(Lang.Get("Themes_UserHeader"));
                var userWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 16) };
                foreach (var (uName, uJson) in userThemes)
                {
                    Theme uTheme = null;
                    try { uTheme = System.Text.Json.JsonSerializer.Deserialize<Theme>(uJson); } catch { }

                    string cardBg = uTheme != null ? uTheme.Background : "#FF1E1E1E";
                    string cardAccent = uTheme != null && !string.IsNullOrEmpty(uTheme.Accent) ? uTheme.Accent : "#FF3FB2F5";
                    double cardRadius = uTheme != null ? Math.Min(26, uTheme.CornerRadius) : 8;
                    bool isIslandStyle = uTheme != null && (uTheme.ButtonStyle == "Island" || uTheme.CornerRadius >= 18);
                    string styleName = uTheme?.ButtonStyle switch
                    {
                        "Island" => Lang.Get("Themes_StyleIsland"),
                        "Classic" => Lang.Get("Themes_StyleClassic"),
                        _ => Lang.Get("Themes_StyleModern")
                    };
                    string desc = uTheme != null
                        ? Lang.Format("Themes_UserDescFmt", uTheme.Height, uTheme.CornerRadius, styleName)
                        : Lang.Get("Themes_UserFallbackDesc");

                    userWrap.Children.Add(CreateThemeCard(
                        uName,
                        desc,
                        bg: cardBg,
                        border: cardAccent,
                        radius: cardRadius,
                        accentBottom: cardAccent,
                        badgeIcon: "★",
                        onClick: () =>
                        {
                            try
                            {
                                var loaded = System.Text.Json.JsonSerializer.Deserialize<Theme>(uJson);
                                if (loaded != null)
                                {
                                    loaded.Pinned = T.Pinned;
                                    loaded.Order = T.Order;
                                    loaded.Unpinned = T.Unpinned;
                                    loaded.KeepPersonal(T);
                                    loaded.AutoStart = T.AutoStart;
                                    loaded.SyncOrderWithWindows = T.SyncOrderWithWindows;
                                    _owner.ReplaceTheme(loaded);
                                    loaded.Save();
                                    Reload();
                                }
                            }
                            catch { }
                        },
                        isIsland: isIslandStyle,
                        onDelete: () =>
                        {
                            var list = LoadUserThemes();
                            list.RemoveAll(x => string.Equals(x.name, uName, StringComparison.OrdinalIgnoreCase));
                            SaveUserThemes(list);
                            Reload();
                        }));
                }
                PagePanel.Children.Add(userWrap);
            }

            // Отдельный ивент-раздел: Новогодняя тема + независимый переключатель декора поверх любой темы
            Header(Lang.Get("Themes_EventHeader"));
            var eventCb = new CheckBox
            {
                Style = (Style)Resources["ToggleSwitch"],
                IsChecked = string.Equals(T.EventEffect, "NewYear", StringComparison.OrdinalIgnoreCase)
            };
            eventCb.Click += (_, _) =>
            {
                T.EventEffect = eventCb.IsChecked == true ? "NewYear" : "None";
                Changed(rebuild: true);
            };
            Card(Lang.Get("Themes_NewYearToggle"), Lang.Get("Themes_NewYearToggleDesc"), eventCb);

            var eventWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 12) };
            eventWrap.Children.Add(CreateThemeCard(
                Lang.Get("Themes_NewYearTitle"),
                Lang.Get("Themes_NewYearDesc"),
                bg: "#E60B2247",
                border: "#889AD8FF",
                radius: 10,
                accentBottom: "#FFFFD257",
                badgeIcon: "❄",
                eventBadge: Lang.Get("Themes_EventBadge"),
                onClick: () => ApplyPresetByName("NewYear")));
            PagePanel.Children.Add(eventWrap);

            Header(Lang.Get("Themes_BuiltInHeader"));
            var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 16) };

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_ClassicTitle"),
                Lang.Get("Theme_ClassicDesc"),
                bg: "#FF1A1A1A",
                border: "#33FFFFFF",
                radius: 0,
                accentBottom: "#FF0078D7",
                badgeIcon: "⊞",
                onClick: () => ApplyPresetByName("Classic Windows")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_Win11Title"),
                Lang.Get("Theme_Win11Desc"),
                bg: "#E6242424",
                border: "#4450B0FF",
                radius: 10,
                accentBottom: "#FF60CDFF",
                badgeIcon: "🗔",
                onClick: () => ApplyPresetByName("Windows 11")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_IslandTitle"),
                Lang.Get("Theme_IslandDesc"),
                bg: "#FF080808",
                border: "#5500E5FF",
                radius: 26,
                accentBottom: "#FF00E5FF",
                badgeIcon: "●",
                onClick: () => ApplyPresetByName("Dynamic Island"),
                isIsland: true));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_DockTitle"),
                Lang.Get("Theme_DockDesc"),
                bg: "#B3222222",
                border: "#55FFFFFF",
                radius: 16,
                accentBottom: "#FFD0D0D0",
                badgeIcon: "🗂",
                onClick: () => ApplyPresetByName("Плавающий док")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_NeonTitle"),
                Lang.Get("Theme_NeonDesc"),
                bg: "#E618052E",
                border: "#AA00E5FF",
                radius: 12,
                accentBottom: "#FF00E5FF",
                badgeIcon: "⚡",
                onClick: () => ApplyPresetByName("Неон")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_TransparentTitle"),
                Lang.Get("Theme_TransparentDesc"),
                bg: "#40202020",
                border: "#44FFFFFF",
                radius: 4,
                accentBottom: "#66FFFFFF",
                badgeIcon: "◌",
                onClick: () => ApplyPresetByName("Прозрачная")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_SunsetTitle"),
                Lang.Get("Theme_SunsetDesc"),
                bg: "#E6A8434E",
                border: "#AAFFC371",
                radius: 10,
                accentBottom: "#FFFFC371",
                badgeIcon: "☀",
                onClick: () => ApplyPresetByName("Закат")));

            wrap.Children.Add(CreateThemeCard(
                Lang.Get("Theme_CompactTitle"),
                Lang.Get("Theme_CompactDesc"),
                bg: "#FF141414",
                border: "#28FFFFFF",
                radius: 2,
                accentBottom: "#FF777777",
                badgeIcon: "↕",
                onClick: () => ApplyPresetByName("Компактная")));

            wrap.Children.Add(CreateThemeCard(
                "macOS Dock",
                "Плавающий док по центру с увеличением значков при наведении",
                bg: "#B81E1E22",
                border: "#55FFFFFF",
                radius: 22,
                accentBottom: "#FF0A84FF",
                badgeIcon: "",
                onClick: () => ApplyPresetByName("macOS Dock"),
                isIsland: true));

            wrap.Children.Add(CreateThemeCard(
                "Polybar / Waybar",
                "Минималистичная компактная панель для статусных виджетов",
                bg: "#F0111216",
                border: "#4498E024",
                radius: 10,
                accentBottom: "#FF98E024",
                badgeIcon: "⌨",
                onClick: () => ApplyPresetByName("Polybar / Waybar"),
                isIsland: true));

            PagePanel.Children.Add(wrap);
        }

        private void PageData()
        {
            Header(Lang.Get("Data_ResetHeader"));
            ActionRow(Lang.Get("Data_ResetTitle"), Lang.Get("Data_ResetDesc"),
                Lang.Get("Common_ResetAll"), () => { T.ResetDefaults(); _owner.ApplySettings(pinnedChanged: true); T.Save(); Reload(); });

            Header(Lang.Get("Data_SysHeader"));
            ActionRow(Lang.Get("Data_ImportWin"), Lang.Get("Data_ImportWinDesc"),
                Lang.Get("Common_Copy"), () => _owner.ReimportFromWindows());
            ActionRow(Lang.Get("Data_ResetPins"), Lang.Get("Data_ResetPinsDesc"),
                Lang.Get("Common_Reset"), () =>
                {
                    T.Pinned = PinnedImport.GetSystemPinned();
                    T.Unpinned.Clear();
                    _owner.ApplySettings(pinnedChanged: true);
                });

            Header(Lang.Get("Data_BackupHeader"));
            ActionRow(Lang.Get("Data_Export"), Lang.Get("Data_ExportDesc"), Lang.Get("Common_SaveEllipsis"), ExportTheme);
            ActionRow(Lang.Get("Data_Import"), Lang.Get("Data_ImportDesc"), Lang.Get("Common_OpenEllipsis"), ImportTheme);
            ActionRow(Lang.Get("Data_Folder"), Theme.Folder, Lang.Get("Common_OpenFolder"),
                () => Process.Start(new ProcessStartInfo(Theme.Folder) { UseShellExecute = true }));

            Header(Lang.Get("Upd_Header"));
            UpdateRow();
        }

        private void ApplyPresetByName(string name)
        {
            foreach (var (pName, apply) in Presets())
            {
                if (string.Equals(pName, name, StringComparison.OrdinalIgnoreCase))
                {
                    string prevEvent = T.EventEffect;
                    if (pName == "Компактная" || pName == "Прозрачная") T.ButtonStyle = "Modern";
                    else T.ResetColors(light: T.LightTheme && (pName == "Classic Windows" || pName == "Windows 11"));
                    T.EventEffect = prevEvent;
                    apply(T);
                    Changed(true);
                    return;
                }
            }
        }

        private FrameworkElement CreateThemeCard(string title, string desc, string bg, string border, double radius,
            string accentBottom, string badgeIcon, Action onClick, bool isIsland = false, Action onDelete = null, string eventBadge = null)
        {
            Color bgColor = Colors.Black;
            Color borderColor = Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF);
            Color accentColor = Color.FromRgb(0x3F, 0xB2, 0xF5);
            try { bgColor = (Color)ColorConverter.ConvertFromString(bg); } catch { }
            try { borderColor = (Color)ColorConverter.ConvertFromString(border); } catch { }
            try { accentColor = (Color)ColorConverter.ConvertFromString(accentBottom); } catch { }

            bool lightCard = bgColor.A > 0x60 && bgColor.R * 0.299 + bgColor.G * 0.587 + bgColor.B * 0.114 > 150;
            if (bgColor.A < 0x60) bgColor = Color.FromArgb(0xFF, 0x2A, 0x2A, 0x2A);
            var textColor = lightCard ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;

            var mainBorder = new Border
            {
                Background = new SolidColorBrush(bgColor),
                BorderBrush = new SolidColorBrush(borderColor),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(radius),
                Padding = new Thickness(16, 14, 16, 14),
                MinHeight = 110,
                Width = 295,
                Margin = new Thickness(0, 0, 14, 14),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var stack = new StackPanel();

            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (eventBadge != null || onDelete != null)
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBlock = new TextBlock
            {
                Text = badgeIcon,
                FontSize = isIsland ? 14 : 16,
                Foreground = isIsland ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00FF66")) : new SolidColorBrush(accentColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(iconBlock, 0);
            topRow.Children.Add(iconBlock);

            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(textColor),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(titleBlock, 1);
            topRow.Children.Add(titleBlock);

            if (eventBadge != null)
            {
                var pill = new Border
                {
                    Background = new SolidColorBrush(accentColor),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = eventBadge,
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16))
                    }
                };
                Grid.SetColumn(pill, 2);
                topRow.Children.Add(pill);
            }
            else if (onDelete != null)
            {
                var delBtn = new Button
                {
                    Content = "✕",
                    ToolTip = Lang.Get("Themes_DeleteTip"),
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(textColor),
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Padding = new Thickness(6, 0, 6, 0)
                };
                delBtn.Click += (s, e) => { e.Handled = true; onDelete(); };
                Grid.SetColumn(delBtn, 2);
                topRow.Children.Add(delBtn);
            }

            stack.Children.Add(topRow);

            var descBlock = new TextBlock
            {
                Text = desc,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, textColor.R, textColor.G, textColor.B)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 12)
            };
            stack.Children.Add(descBlock);

            var indicator = new Border
            {
                Height = 3,
                HorizontalAlignment = isIsland ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
                Width = isIsland ? 44 : double.NaN,
                CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(accentColor)
            };
            stack.Children.Add(indicator);

            mainBorder.Child = stack;

            var baseBrush = new SolidColorBrush(borderColor);
            var hoverBrush = new SolidColorBrush(accentColor);

            mainBorder.MouseEnter += (_, _) => { mainBorder.BorderBrush = hoverBrush; };
            mainBorder.MouseLeave += (_, _) => { mainBorder.BorderBrush = baseBrush; };
            mainBorder.MouseLeftButtonUp += (_, _) => onClick();

            return mainBorder;
        }

        private static (string, Action<Theme>)[] Presets() => new (string, Action<Theme>)[]
        {
            ("NewYear", t =>
            {
                t.BackgroundMode = "Gradient";
                t.Background = "#E6091A38";
                t.Background2 = "#E6113462";
                t.GradientAngle = 15;
                t.FloatingMargin = 0;
                t.CornerRadius = 0;
                t.Height = 48;
                t.IconSize = 24;
                t.ButtonWidth = 44;
                t.Alignment = "Center";
                t.ButtonStyle = "Modern";
                t.BorderColor = "#669AD8FF";
                t.UseSystemAccent = false;
                t.Accent = "#FFFFD257";
                t.Foreground = "#FFFFFFFF";
                t.HoverBackground = "#249AD8FF";
                t.ActiveBackground = "#369AD8FF";
                t.LightTheme = false;
                t.EventEffect = "NewYear";
            }),
            ("Classic Windows", t =>
            {
                t.BackgroundMode = "Solid";
                t.Background = t.LightTheme ? "#FFE0E0E0" : "#FF181818";
                t.FloatingMargin = 0;
                t.CornerRadius = 0;
                t.Height = 44;
                t.IconSize = 22;
                t.ButtonWidth = 42;
                t.Alignment = "Left";
                t.ButtonStyle = "Classic";
                t.UseSystemAccent = true;
                t.ShowTitles = false;
                t.BorderColor = "#22FFFFFF";
                t.Foreground = t.LightTheme ? "#FF1A1A1A" : "#FFFFFFFF";
            }),
            ("Dynamic Island", t =>
            {
                t.BackgroundMode = "Solid";
                t.Background = "#FA101010";
                t.FloatingMargin = 10;
                t.CornerRadius = 24;
                t.Height = 52;
                t.IconSize = 24;
                t.ButtonWidth = 46;
                t.Alignment = "Center";
                t.ButtonStyle = "Island";
                t.BorderColor = "#2DFFFFFF";
                t.UseSystemAccent = false;
                t.Accent = "#FF00E5FF";
                t.HoverBackground = "#22FFFFFF";
                t.ActiveBackground = "#33FFFFFF";
                t.Foreground = "#FFFFFFFF";
                t.ShowClock = true;
                t.ShowDate = false;
                t.ShowTray = true;
                t.ShowDesktopButton = false;
            }),
            ("Windows 11", t =>
            {
                t.BackgroundMode = "Auto"; t.FloatingMargin = 0; t.CornerRadius = 0; t.Height = 48; t.IconSize = 24;
                t.ButtonWidth = 44; t.Alignment = "Center"; t.UseSystemAccent = true; t.Foreground = t.LightTheme ? "#FF1A1A1A" : "#FFFFFFFF";
            }),
            ("Плавающий док", t =>
            {
                t.BackgroundMode = "Acrylic"; t.Background = "#B3202020"; t.FloatingMargin = 8; t.CornerRadius = 14;
                t.Height = 52; t.IconSize = 28; t.ButtonWidth = 48; t.Alignment = "Center"; t.BorderColor = "#33FFFFFF";
            }),
            ("Прозрачная", t =>
            {
                t.BackgroundMode = "Transparent"; t.FloatingMargin = 0; t.CornerRadius = 0; t.BorderColor = "#00FFFFFF";
            }),
            ("Неон", t =>
            {
                t.BackgroundMode = "Gradient"; t.Background = "#E6200A3A"; t.Background2 = "#E60A2A4A"; t.GradientAngle = 0;
                t.UseSystemAccent = false; t.Accent = "#FF00E5FF"; t.BorderColor = "#8000E5FF"; t.HoverBackground = "#2200E5FF";
                t.ActiveBackground = "#3300E5FF";
            }),
            ("Закат", t =>
            {
                t.BackgroundMode = "Gradient"; t.Background = "#E6FF5F6D"; t.Background2 = "#E6FFC371"; t.GradientAngle = 0;
                t.Foreground = "#FFFFFFFF"; t.UseSystemAccent = false; t.Accent = "#FFFFFFFF";
            }),
            ("Компактная", t =>
            {
                t.Height = 36; t.IconSize = 18; t.ButtonWidth = 36; t.FloatingMargin = 0; t.CornerRadius = 0;
            }),
            ("macOS Dock", t =>
            {
                t.BackgroundMode = "Acrylic"; t.Background = "#AA1E1E22"; t.FloatingMargin = 10; t.CornerRadius = 22;
                t.Height = 58; t.IconSize = 30; t.ButtonWidth = 52; t.Alignment = "Center"; t.ButtonStyle = "Island";
                t.ShowTitles = false; t.DockMagnification = true; t.DockScale = 1.45;
                t.UseSystemAccent = false; t.Accent = "#FF0A84FF"; t.BorderColor = "#44FFFFFF";
                t.ShowDesktopButton = false;
            }),
            ("Polybar / Waybar", t =>
            {
                t.BackgroundMode = "Solid"; t.Background = "#F0111216"; t.FloatingMargin = 8; t.CornerRadius = 10;
                t.Height = 36; t.IconSize = 18; t.ButtonWidth = 36; t.Alignment = "Left"; t.ButtonStyle = "Island";
                t.UseSystemAccent = false; t.Accent = "#FF98E024"; t.BorderColor = "#4498E024";
                t.Foreground = "#FFEAEAEA"; t.WidgetStats = true; t.WidgetNetSpeed = true; t.WidgetWeather = true;
                t.ShowDate = false; t.ShowDesktopButton = false;
            }),
        };

        private void ExportTheme()
        {
            var dlg = new SaveFileDialog { Filter = Lang.Get("Dlg_ThemeFilter"), FileName = Lang.Get("Dlg_ThemeFileName") };
            if (dlg.ShowDialog(this) != true) return;
            var copy = T.Clone();
            copy.Pinned.Clear(); copy.Order.Clear(); copy.Unpinned.Clear();
            copy.InsiderKey = "";
            copy.SelectedVpnPath = "";
            copy.CustomVpnApps.Clear();
            copy.StartPinned.Clear();
            copy.StartPresets.Clear();
            copy.StartPinnedFolders.Clear();
            copy.TaskbarFolders.Clear();
            copy.Workspaces.Clear();
            System.IO.File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(copy,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), System.Text.Encoding.UTF8);
        }

        private void ImportTheme()
        {
            var dlg = new OpenFileDialog { Filter = Lang.Get("Dlg_ThemeFilter") };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var loaded = System.Text.Json.JsonSerializer.Deserialize<Theme>(System.IO.File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8));
                if (loaded == null) return;
                loaded.Pinned = T.Pinned; loaded.Order = T.Order; loaded.Unpinned = T.Unpinned;
                loaded.KeepPersonal(T);
                _owner.ReplaceTheme(loaded);
                loaded.Save();
                Reload();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Lang.Get("Dlg_ThemeError")); }
        }

        // ================= row builders =================

        private PropertyInfo Prop(string name) => typeof(Theme).GetProperty(name);

        private System.Windows.Threading.DispatcherTimer _applyTimer;

        private void Changed(bool rebuild = false)
        {
            if (rebuild)
            {
                _owner.ApplySettings();
                ApplyColors(); ShowPage(_page);
                return;
            }
            if (_applyTimer == null)
            {
                _applyTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                { Interval = TimeSpan.FromMilliseconds(40) };
                _applyTimer.Tick += (_, _) => { _applyTimer.Stop(); _owner.ApplySettings(); };
            }
            if (!_applyTimer.IsEnabled) _applyTimer.Start();
        }

        private void Header(string text) =>
            PagePanel.Children.Add(new TextBlock
            {
                Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, PagePanel.Children.Count == 0 ? 0 : 20, 0, 8),
                Foreground = (Brush)Resources["TextBrush"]
            });

        private void Card(string title, string desc, FrameworkElement control, bool enabled = true)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(new TextBlock { Text = title, Foreground = (Brush)Resources["TextBrush"], TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(desc))
                text.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = (Brush)Resources["Text2Brush"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            grid.Children.Add(text);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            PagePanel.Children.Add(new Border
            {
                Child = grid, Background = (Brush)Resources["CardBrush"], BorderBrush = (Brush)Resources["LineBrush"],
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(0, 0, 0, 4), MinHeight = 64,
                IsEnabled = enabled, Opacity = enabled ? 1.0 : 0.45
            });
        }

        private void Toggle(string title, string desc, string prop, bool rebuild = false, bool enabled = true)
        {
            var p = Prop(prop);
            var cb = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = (bool)p.GetValue(T) };
            cb.Click += (_, _) => { p.SetValue(T, cb.IsChecked == true); Changed(rebuild); };
            Card(title, desc, cb, enabled);
        }

        private void SliderRow(string title, string desc, string prop, double min, double max, string unit, bool percent = false, string zeroLabel = null)
        {
            var p = Prop(prop);
            double Get() => Convert.ToDouble(p.GetValue(T));
            var label = new TextBlock { Width = 64, TextAlignment = TextAlignment.Right, Foreground = (Brush)Resources["Text2Brush"], VerticalAlignment = VerticalAlignment.Center };
            void Show(double v) => label.Text = (!string.IsNullOrEmpty(zeroLabel) && v <= 0.001)
                ? zeroLabel
                : (percent ? $"{v * 100:0}%" : $"{v:0}{unit}");
            var s = new Slider { Minimum = min, Maximum = max, Value = Get(), Width = 220, VerticalAlignment = VerticalAlignment.Center };
            if (!percent) { s.IsSnapToTickEnabled = true; s.TickFrequency = 1; }
            Show(Get());
            s.ValueChanged += (_, e) =>
            {
                object v = p.PropertyType == typeof(int) ? (int)Math.Round(e.NewValue) : (object)(percent ? Math.Round(e.NewValue, 2) : Math.Round(e.NewValue));
                p.SetValue(T, v);
                Show(Convert.ToDouble(v));
                Changed();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(label);
            row.Children.Add(new Border { Width = 12 });
            row.Children.Add(s);
            Card(title, desc, row);
        }

        private void Choice(string title, string desc, string prop, params (string value, string label)[] options)
        {
            var p = Prop(prop);
            string cur = p.GetValue(T) as string;
            var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 460 };
            string group = "g" + prop;
            foreach (var (value, label) in options)
            {
                var rb = new RadioButton
                {
                    Content = label, GroupName = group, Style = (Style)Resources["Pill"],
                    IsChecked = string.Equals(cur, value, StringComparison.OrdinalIgnoreCase)
                };
                rb.Checked += (_, _) =>
                {
                    if (string.Equals(p.GetValue(T) as string, value)) return;
                    p.SetValue(T, value);
                    Changed(rebuild: prop == nameof(Theme.BackgroundMode));
                };
                wrap.Children.Add(rb);
            }
            Card(title, desc, wrap);
        }

        private void ComboRow(string title, string desc, string prop, bool enabled, params (string value, string label)[] options)
        {
            var p = Prop(prop);
            string cur = p.GetValue(T) as string;
            var combo = new ComboBox { Style = (Style)Resources["Win11Combo"], MinWidth = 280, MaxWidth = 420 };
            int sel = 0;
            for (int i = 0; i < options.Length; i++)
            {
                var (val, label) = options[i];
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = val });
                if (string.Equals(cur, val, StringComparison.OrdinalIgnoreCase)) sel = i;
            }
            combo.SelectedIndex = sel;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string val)
                {
                    if (string.Equals(p.GetValue(T) as string, val, StringComparison.OrdinalIgnoreCase)) return;
                    p.SetValue(T, val);
                    Changed();
                }
            };
            Card(title, desc, combo, enabled);
        }

        private void LanguageRow()
        {
            var options = new[]
            {
                ("auto", Lang.Get("Lang_Auto")),
                ("ru",   Lang.Get("Lang_Ru")),
                ("en",   Lang.Get("Lang_En")),
                ("uk",   Lang.Get("Lang_Uk")),
            };
            var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 460 };
            foreach (var (code, label) in options)
            {
                var rb = new RadioButton
                {
                    Content = label, GroupName = "gLanguage", Style = (Style)Resources["Pill"],
                    IsChecked = string.Equals(T.Language, code, StringComparison.OrdinalIgnoreCase)
                };
                string c = code;
                rb.Checked += (_, _) =>
                {
                    if (!string.Equals(T.Language, c, StringComparison.OrdinalIgnoreCase))
                        ApplyLanguage(c);
                };
                wrap.Children.Add(rb);
            }
            Card(Lang.Get("Lang_Title"), Lang.Get("Lang_Desc"), wrap);
        }

        private void ColorRow(string title, string desc, string prop)
        {
            var p = Prop(prop);
            var swatch = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Resources["LineBrush"], Margin = new Thickness(0, 0, 8, 0)
            };
            var box = new TextBox
            {
                Width = 110, Text = p.GetValue(T) as string, VerticalContentAlignment = VerticalAlignment.Center, Height = 32,
                Background = (Brush)Resources["ControlBrush"], Foreground = (Brush)Resources["TextBrush"],
                BorderBrush = (Brush)Resources["LineBrush"], CaretBrush = (Brush)Resources["TextBrush"], Padding = new Thickness(6, 0, 6, 0)
            };
            void Paint()
            {
                try { swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(box.Text)); } catch { }
            }
            bool IsValidHexColor(string s, out Color parsed)
            {
                parsed = default;
                if (string.IsNullOrWhiteSpace(s)) return false;
                string trimmed = s.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$"))
                    return false;
                try { parsed = (Color)ColorConverter.ConvertFromString(trimmed); return true; }
                catch { return false; }
            }
            Paint();
            box.TextChanged += (_, _) =>
            {
                if (IsValidHexColor(box.Text, out var c))
                {
                    box.BorderBrush = (Brush)Resources["LineBrush"];
                    p.SetValue(T, $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
                    Paint(); Changed();
                }
                else
                {
                    box.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x55, 0x55));
                }
            };
            box.LostFocus += (_, _) =>
            {
                if (!IsValidHexColor(box.Text, out _))
                {
                    box.Text = p.GetValue(T) as string ?? "#FF000000";
                    box.BorderBrush = (Brush)Resources["LineBrush"];
                }
            };
            var pick = new Button { Content = Lang.Get("Common_Pick"), Style = (Style)Resources["Btn"], Margin = new Thickness(8, 0, 0, 0) };
            pick.Click += (_, _) =>
            {
                Color cur;
                try { cur = (Color)ColorConverter.ConvertFromString(box.Text); } catch { cur = Colors.Black; }
                using var dlg = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true, Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B)
                };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    box.Text = $"#{cur.A:X2}{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(swatch); row.Children.Add(box); row.Children.Add(pick);
            Card(title, desc, row);
        }

        private void FileRow(string title, string desc, string prop, bool allowClear = false)
        {
            var p = Prop(prop);
            var name = new TextBlock
            {
                Text = string.IsNullOrEmpty(p.GetValue(T) as string) ? Lang.Get("Common_NotSelected") : System.IO.Path.GetFileName((string)p.GetValue(T)),
                Foreground = (Brush)Resources["Text2Brush"], VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0)
            };
            var clearBtn = allowClear ? new Button
            {
                Content = Lang.Get("Common_Clear"), Style = (Style)Resources["Btn"], Margin = new Thickness(0, 0, 8, 0),
                Visibility = string.IsNullOrEmpty(p.GetValue(T) as string) ? Visibility.Collapsed : Visibility.Visible
            } : null;
            if (clearBtn != null)
            {
                clearBtn.Click += (_, _) =>
                {
                    p.SetValue(T, "");
                    name.Text = Lang.Get("Common_NotSelected");
                    clearBtn.Visibility = Visibility.Collapsed;
                    Changed();
                };
            }
            var browse = new Button { Content = Lang.Get("Common_Browse"), Style = (Style)Resources["Btn"] };
            browse.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = Lang.Get("Dlg_ImgFilter") };
                if (dlg.ShowDialog(this) != true) return;
                p.SetValue(T, dlg.FileName);
                name.Text = System.IO.Path.GetFileName(dlg.FileName);
                if (clearBtn != null) clearBtn.Visibility = Visibility.Visible;
                Changed();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(name);
            if (clearBtn != null) row.Children.Add(clearBtn);
            row.Children.Add(browse);
            Card(title, desc, row);
        }

        private void TextRow(string title, string desc, string prop)
        {
            var p = Prop(prop);
            var tb = new TextBox
            {
                Text = p.GetValue(T) as string ?? "",
                Width = 220,
                Height = 30,
                Padding = new Thickness(8, 4, 8, 4),
                Foreground = (Brush)Resources["TextBrush"],
                Background = (Brush)Resources["ControlBrush"],
                BorderBrush = (Brush)Resources["LineBrush"],
                VerticalContentAlignment = VerticalAlignment.Center
            };
            tb.TextChanged += (_, _) => { p.SetValue(T, tb.Text); Changed(); };
            Card(title, desc, tb);
        }

        private string _selectedMonDevice;

        private void MonitorOverridesUi()
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens == null || screens.Length == 0) return;
            _selectedMonDevice ??= screens[0].DeviceName;

            var combo = new ComboBox { Style = (Style)Resources["Win11Combo"], MinWidth = 240 };
            int sel = 0;
            for (int i = 0; i < screens.Length; i++)
            {
                string label = $"{screens[i].DeviceName} ({screens[i].Bounds.Width}x{screens[i].Bounds.Height})" + (screens[i].Primary ? " [Главный]" : "");
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = screens[i].DeviceName });
                if (string.Equals(screens[i].DeviceName, _selectedMonDevice, StringComparison.OrdinalIgnoreCase)) sel = i;
            }
            combo.SelectedIndex = sel;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string dev)
                {
                    _selectedMonDevice = dev;
                    ShowPage(_page);
                }
            };
            Card("Индивидуальный монитор", "Выберите дисплей для переопределения параметров", combo, T.ShowOnAllDisplays);

            T.MonitorConfigs ??= new();
            T.MonitorConfigs.TryGetValue(_selectedMonDevice, out var mc);

            MonitorConfig EnsureMc()
            {
                if (!T.MonitorConfigs.TryGetValue(_selectedMonDevice, out var c) || c == null)
                    T.MonitorConfigs[_selectedMonDevice] = c = new MonitorConfig();
                return c;
            }

            // Переопределение края экрана на выбранном мониторе
            var posCombo = new ComboBox { Style = (Style)Resources["Win11Combo"], MinWidth = 180 };
            var posOpts = new[]
            {
                ("",       Lang.Get("Pos_Inherit")),
                ("Bottom", Lang.Get("Pos_Bottom")),
                ("Top",    Lang.Get("Pos_Top")),
                ("Left",   Lang.Get("Pos_Left")),
                ("Right",  Lang.Get("Pos_Right")),
            };
            string curMonPos = mc?.Position ?? "";
            int posSel = 0;
            for (int i = 0; i < posOpts.Length; i++)
            {
                posCombo.Items.Add(new ComboBoxItem { Content = posOpts[i].Item2, Tag = posOpts[i].Item1 });
                if (string.Equals(posOpts[i].Item1, curMonPos, StringComparison.OrdinalIgnoreCase)) posSel = i;
            }
            posCombo.SelectedIndex = posSel;
            posCombo.SelectionChanged += (_, _) =>
            {
                if (posCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string val)
                {
                    EnsureMc().Position = string.IsNullOrEmpty(val) ? null : val;
                    Changed();
                }
            };
            Card($"{Lang.Get("Pos_Label")} на {_selectedMonDevice}", Lang.Get("Pos_Desc"), posCombo, T.ShowOnAllDisplays);

            // Переопределение высоты / толщины
            var hSlider = new Slider { Minimum = 32, Maximum = 80, Value = mc?.Height ?? T.Height, Width = 180, IsSnapToTickEnabled = true, TickFrequency = 1 };
            var hLbl = new TextBlock { Text = $"{(int)hSlider.Value}px", Width = 44, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Resources["Text2Brush"] };
            hSlider.ValueChanged += (_, e) => { EnsureMc().Height = (int)e.NewValue; hLbl.Text = $"{(int)e.NewValue}px"; Changed(); };
            var hRow = new StackPanel { Orientation = Orientation.Horizontal };
            hRow.Children.Add(hLbl); hRow.Children.Add(hSlider);
            Card($"Высота на {_selectedMonDevice}", "Переопределить высоту панели для выбранного экрана", hRow, T.ShowOnAllDisplays);

            var trayCb = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = mc?.ShowTray ?? T.ShowTray };
            trayCb.Click += (_, _) => { EnsureMc().ShowTray = trayCb.IsChecked == true; Changed(); };
            Card($"Трей на {_selectedMonDevice}", null, trayCb, T.ShowOnAllDisplays);

            var autoCb = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = mc?.AutoHide ?? T.AutoHide };
            autoCb.Click += (_, _) => { EnsureMc().AutoHide = autoCb.IsChecked == true; Changed(); };
            Card($"Автоскрытие на {_selectedMonDevice}", null, autoCb, T.ShowOnAllDisplays);

            ActionRow($"Сбросить настройки {_selectedMonDevice}", null, "Сбросить", () =>
            {
                T.MonitorConfigs.Remove(_selectedMonDevice);
                Changed(rebuild: true);
            });
        }

        // ================= Layout Drag & Drop Editor =================

        private static readonly (string id, string label)[] LayoutModules =
        {
            ("Apps",      "🪟 Пуск и окна"),
            ("Folders",   "📁 Папки-пилюли"),
            ("Media",     "🎵 Медиаплеер"),
            ("Stats",     "📊 ЦП и ОЗУ"),
            ("Net",       "🌐 Сеть (скорость)"),
            ("Weather",   "☀ Погода"),
            ("Pomodoro",  "🍅 Таймер Pomodoro"),
            ("Workspace", "📁 Профили (Workspaces)"),
            ("Event",     "📅 Ближайшее событие"),
            ("Devices",   "🔋 Заряд устройств"),
            ("Plugins",   "🔌 Плагины"),
            ("Tray",      "📌 Трей и язык"),
            ("Quick",     "🔊 Сеть / Звук / Батарея"),
            ("Clock",     "🕒 Часы и уведомления"),
        };

        private void PageLayout()
        {
            Header("Редактор раскладки зон (Drag & Drop)");
            PagePanel.Children.Add(new TextBlock
            {
                Text = "Перетаскивайте блоки мышью между зонами (Левая, Центр, Правая) или вверх/вниз для смены порядка на панели.",
                Foreground = (Brush)Resources["Text2Brush"],
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            T.ZoneLeft ??= new() { "Apps", "Folders" };
            T.ZoneCenter ??= new() { "Media", "Stats", "Net", "Weather", "Pomodoro", "Workspace", "Event", "Devices", "Plugins" };
            T.ZoneRight ??= new() { "Tray", "Quick", "Clock" };
            if (!T.ZoneLeft.Contains("Folders", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneCenter.Contains("Folders", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneRight.Contains("Folders", StringComparer.OrdinalIgnoreCase))
            {
                int appsIdx = T.ZoneLeft.FindIndex(x => string.Equals(x, "Apps", StringComparison.OrdinalIgnoreCase));
                if (appsIdx >= 0) T.ZoneLeft.Insert(appsIdx + 1, "Folders");
                else T.ZoneLeft.Add("Folders");
            }
            if (!T.ZoneLeft.Contains("Event", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneCenter.Contains("Event", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneRight.Contains("Event", StringComparer.OrdinalIgnoreCase))
            {
                int plugIdx = T.ZoneCenter.FindIndex(x => string.Equals(x, "Plugins", StringComparison.OrdinalIgnoreCase));
                if (plugIdx >= 0) T.ZoneCenter.Insert(plugIdx, "Event");
                else T.ZoneCenter.Add("Event");
            }
            if (!T.ZoneLeft.Contains("Devices", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneCenter.Contains("Devices", StringComparer.OrdinalIgnoreCase)
                && !T.ZoneRight.Contains("Devices", StringComparer.OrdinalIgnoreCase))
            {
                int plugIdx = T.ZoneCenter.FindIndex(x => string.Equals(x, "Plugins", StringComparison.OrdinalIgnoreCase));
                if (plugIdx >= 0) T.ZoneCenter.Insert(plugIdx, "Devices");
                else T.ZoneCenter.Add("Devices");
            }

            var cols = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
            cols.Children.Add(BuildZoneColumn("Левая зона", T.ZoneLeft));
            cols.Children.Add(BuildZoneColumn("Центр", T.ZoneCenter));
            cols.Children.Add(BuildZoneColumn("Правая зона", T.ZoneRight));
            PagePanel.Children.Add(cols);

            ActionRow("Сбросить раскладку", "Вернуть расположение блоков по умолчанию", "Сбросить", () =>
            {
                T.ZoneLeft = new() { "Apps", "Folders" };
                T.ZoneCenter = new() { "Media", "Stats", "Net", "Weather", "Pomodoro", "Workspace", "Event", "Devices", "Plugins" };
                T.ZoneRight = new() { "Tray", "Quick", "Clock" };
                Changed(rebuild: true);
            });
        }

        private Border BuildZoneColumn(string title, List<string> zoneList)
        {
            var listPanel = new StackPanel { MinHeight = 240, Background = Brushes.Transparent };
            listPanel.AllowDrop = true;
            listPanel.Drop += (_, e) =>
            {
                if (e.Data.GetDataPresent("CustomTaskbarModule") && e.Data.GetData("CustomTaskbarModule") is string modId)
                {
                    RemoveModuleFromAllZones(modId);
                    zoneList.Add(modId);
                    Changed(rebuild: true);
                }
            };

            foreach (var id in zoneList.ToList())
            {
                string label = LayoutModules.FirstOrDefault(m => m.id == id).label ?? id;
                var chip = new Border
                {
                    Background = (Brush)Resources["ControlBrush"],
                    BorderBrush = (Brush)Resources["LineBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                    Cursor = System.Windows.Input.Cursors.SizeAll,
                    AllowDrop = true,
                    Child = new TextBlock { Text = label, Foreground = (Brush)Resources["TextBrush"], FontSize = 12 }
                };
                Point dragStart = default;
                string mod = id;
                chip.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(chip);
                chip.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
                    Point cur = e.GetPosition(chip);
                    if (Math.Abs(cur.X - dragStart.X) < 5 && Math.Abs(cur.Y - dragStart.Y) < 5) return;
                    DragDrop.DoDragDrop(chip, new DataObject("CustomTaskbarModule", mod), DragDropEffects.Move);
                };
                chip.Drop += (_, e) =>
                {
                    e.Handled = true;
                    if (e.Data.GetDataPresent("CustomTaskbarModule") && e.Data.GetData("CustomTaskbarModule") is string moved && moved != mod)
                    {
                        RemoveModuleFromAllZones(moved);
                        int at = zoneList.IndexOf(mod);
                        if (at >= 0) zoneList.Insert(at, moved); else zoneList.Add(moved);
                        Changed(rebuild: true);
                    }
                };
                listPanel.Children.Add(chip);
            }

            var outer = new StackPanel();
            outer.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), Foreground = (Brush)Resources["TextBrush"] });
            outer.Children.Add(listPanel);

            return new Border
            {
                Background = (Brush)Resources["CardBrush"],
                BorderBrush = (Brush)Resources["LineBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(4),
                Child = outer
            };
        }

        private void RemoveModuleFromAllZones(string id)
        {
            T.ZoneLeft?.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            T.ZoneCenter?.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            T.ZoneRight?.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        }

        // ================= Workspaces & Plugins =================

        private void PagePlugins()
        {
            Header("Профили (Workspaces)");
            T.Workspaces ??= new();
            if (T.Workspaces.Count == 0)
            {
                T.Workspaces.Add(new WorkspaceProfile { Name = "Default", Pinned = new(T.Pinned ?? new()) });
                T.Workspaces.Add(new WorkspaceProfile { Name = "Работа", Pinned = new(T.Pinned ?? new()) });
                T.Workspaces.Add(new WorkspaceProfile { Name = "Игры", Pinned = new() });
                T.Workspaces.Add(new WorkspaceProfile { Name = "Монтаж", Pinned = new(T.Pinned ?? new()) });
            }

            var wsWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var ws in T.Workspaces)
            {
                bool active = string.Equals(ws.Name, T.ActiveWorkspace, StringComparison.OrdinalIgnoreCase);
                string wsName = ws.Name;
                var b = new Button
                {
                    Content = (active ? "✓ " : "") + wsName + $" ({ws.Pinned?.Count ?? 0})",
                    Style = (Style)Resources["Btn"],
                    Margin = new Thickness(0, 0, 8, 6),
                    BorderBrush = active ? (Brush)Resources["AccentBrush"] : (Brush)Resources["LineBrush"]
                };
                b.Click += (_, _) =>
                {
                    var cur = T.Workspaces.FirstOrDefault(x => string.Equals(x.Name, T.ActiveWorkspace, StringComparison.OrdinalIgnoreCase));
                    if (cur != null) cur.Pinned = new(T.Pinned ?? new());
                    T.ActiveWorkspace = ws.Name;
                    T.Pinned = new(ws.Pinned ?? new());
                    _owner.ApplySettings(pinnedChanged: true);
                    ShowPage(_page);
                };
                wsWrap.Children.Add(b);
            }
            PagePanel.Children.Add(wsWrap);

            ActionRow("Сохранить текущие пины в активный профиль", $"Текущий профиль: {T.ActiveWorkspace}", "Сохранить", () =>
            {
                var cur = T.Workspaces.FirstOrDefault(x => string.Equals(x.Name, T.ActiveWorkspace, StringComparison.OrdinalIgnoreCase));
                if (cur != null) cur.Pinned = new(T.Pinned ?? new());
                T.Save();
                ShowPage(_page);
            });

            Header(Lang.Get("Plugins_Section"));
            var plugEnableCb = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = T.PluginsEnabled };
            plugEnableCb.Click += (_, _) =>
            {
                T.PluginsEnabled = plugEnableCb.IsChecked == true;
                T.Save();
                TaskbarHost.ReloadPlugins();
                ShowPage(_page);
            };
            Card(Lang.Get("Plugins_EnableTitle"), Lang.Get("Plugins_EnableDesc"), plugEnableCb);

            ActionRow(Lang.Get("Plugins_OpenFolder"), PluginHost.PluginsFolder, Lang.Get("Common_OpenFolder"), () =>
            {
                System.IO.Directory.CreateDirectory(PluginHost.PluginsFolder);
                Native.LaunchShellTarget(PluginHost.PluginsFolder);
            });
            ActionRow(Lang.Get("Plugins_Reload"),
                PluginHost.LoadedNames.Count > 0 ? "Loaded: " + string.Join(", ", PluginHost.LoadedNames) : PluginHost.PluginsFolder,
                Lang.Get("Plugins_Reload"), () =>
                {
                    TaskbarHost.ReloadPlugins();
                    ShowPage(_page);
                });

            if (PluginHost.Errors.Count > 0)
            {
                PagePanel.Children.Add(new TextBlock
                {
                    Text = Lang.Get("Plugins_ErrorsPrefix") + string.Join("\n", PluginHost.Errors),
                    Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A)),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 6, 4, 0)
                });
            }
        }

        private void ActionRow(string title, string desc, string button, Action action)
        {
            var b = new Button { Content = button, Style = (Style)Resources["Btn"] };
            b.Click += (_, _) => action();
            Card(title, desc, b);
        }

        private void UpdateRow()
        {
            var status = new TextBlock
            {
                Text = Updater.CurrentVersionTag,
                Foreground = (Brush)Resources["Text2Brush"],
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var checkBtn = new Button
            {
                Content = Lang.Get("Upd_Check"),
                Style = (Style)Resources["Btn"],
                VerticalAlignment = VerticalAlignment.Center
            };
            var toggle = new CheckBox
            {
                Style = (Style)Resources["ToggleSwitch"],
                IsChecked = T.AutoUpdate,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            toggle.Click += (_, _) => { T.AutoUpdate = toggle.IsChecked == true; Changed(); };

            UpdateCheckResult pending = null;
            checkBtn.Click += async (_, _) =>
            {
                checkBtn.IsEnabled = false;
                try
                {
                    if (pending is { UpdateAvailable: true, DownloadUrl: not null } info)
                    {
                        status.Text = Lang.Get("Upd_Downloading");
                        bool ok = await Updater.DownloadAndInstallAsync(info.DownloadUrl, info.ExpectedSha256);
                        if (!ok)
                        {
                            status.Text = Lang.Get("Upd_Error");
                            checkBtn.IsEnabled = true;
                        }
                        return;
                    }

                    status.Text = Lang.Get("Upd_Checking");
                    var res = await Updater.CheckAsync();
                    if (!res.Success)
                    {
                        status.Text = $"{Lang.Get("Upd_Error")} ({res.Error})";
                    }
                    else if (res.UpdateAvailable)
                    {
                        pending = res;
                        status.Text = string.Format(Lang.Get("Upd_Available"), res.LatestTag);
                        checkBtn.Content = string.Format(Lang.Get("Upd_InstallBtn"), res.LatestTag);
                    }
                    else
                    {
                        status.Text = string.Format(Lang.Get("Upd_UpToDate"), Updater.CurrentVersionTag);
                    }
                }
                finally
                {
                    checkBtn.IsEnabled = true;
                }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(status);
            row.Children.Add(checkBtn);
            row.Children.Add(toggle);
            Card(Lang.Get("Beh_AutoUpdate"), Lang.Get("Beh_AutoUpdateDesc"), row);
            TextRow(Lang.Get("Upd_InsiderKey"), Lang.Get("Upd_InsiderKeyDesc"), nameof(Theme.InsiderKey));
        }
    }
}
