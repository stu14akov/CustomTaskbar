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
            Toggle(Lang.Get("Beh_AutoHide"), Lang.Get("Beh_AutoHideDesc"), nameof(Theme.AutoHide));
            Toggle(Lang.Get("Beh_AutoStart"), null, nameof(Theme.AutoStart));

            Header(Lang.Get("Beh_MultiDisplayHeader"));
            Toggle(Lang.Get("Beh_ShowAllDisplays"), Lang.Get("Beh_ShowAllDisplaysDesc"), nameof(Theme.ShowOnAllDisplays), rebuild: true);
            ComboRow(Lang.Get("Beh_MultiAppsLabel"), null, nameof(Theme.MultiMonitorAppsMode), enabled: T.ShowOnAllDisplays,
                ("All", Lang.Get("Beh_MultiAppsAll")),
                ("MainAndWindow", Lang.Get("Beh_MultiAppsMainAndWin")),
                ("WindowOnly", Lang.Get("Beh_MultiAppsWinOnly")));

            Header(Lang.Get("Lang_Header"));
            LanguageRow();
        }

        private void PageStart()
        {
            Header(Lang.Get("Start_Header"));
            Toggle(Lang.Get("Start_Custom"), Lang.Get("Start_CustomDesc"), nameof(Theme.CustomStart));
            Toggle(Lang.Get("Start_WinKey"), Lang.Get("Start_WinKeyDesc"), nameof(Theme.WinKeyOpensStart));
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
        }

        private void PageWidgets()
        {
            Header(Lang.Get("Wid_Header"));
            Toggle(Lang.Get("Wid_Media"), Lang.Get("Wid_MediaDesc"), nameof(Theme.WidgetMedia));
            Toggle(Lang.Get("Wid_Stats"), Lang.Get("Wid_StatsDesc"), nameof(Theme.WidgetStats));
            Toggle(Lang.Get("Wid_Net"), Lang.Get("Wid_NetDesc"), nameof(Theme.WidgetNetSpeed));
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
        };

        private void ExportTheme()
        {
            var dlg = new SaveFileDialog { Filter = Lang.Get("Dlg_ThemeFilter"), FileName = Lang.Get("Dlg_ThemeFileName") };
            if (dlg.ShowDialog(this) != true) return;
            var copy = T.Clone();
            copy.Pinned.Clear(); copy.Order.Clear(); copy.Unpinned.Clear();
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

        private void Toggle(string title, string desc, string prop, bool rebuild = false)
        {
            var p = Prop(prop);
            var cb = new CheckBox { Style = (Style)Resources["ToggleSwitch"], IsChecked = (bool)p.GetValue(T) };
            cb.Click += (_, _) => { p.SetValue(T, cb.IsChecked == true); Changed(rebuild); };
            Card(title, desc, cb);
        }

        private void SliderRow(string title, string desc, string prop, double min, double max, string unit, bool percent = false)
        {
            var p = Prop(prop);
            double Get() => Convert.ToDouble(p.GetValue(T));
            var label = new TextBlock { Width = 64, TextAlignment = TextAlignment.Right, Foreground = (Brush)Resources["Text2Brush"], VerticalAlignment = VerticalAlignment.Center };
            void Show(double v) => label.Text = percent ? $"{v * 100:0}%" : $"{v:0}{unit}";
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
            Paint();
            box.TextChanged += (_, _) =>
            {
                try
                {
                    var c = (Color)ColorConverter.ConvertFromString(box.Text);
                    p.SetValue(T, $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
                    Paint(); Changed();
                }
                catch { }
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

        private void FileRow(string title, string desc, string prop)
        {
            var p = Prop(prop);
            var name = new TextBlock
            {
                Text = string.IsNullOrEmpty(p.GetValue(T) as string) ? Lang.Get("Common_NotSelected") : System.IO.Path.GetFileName((string)p.GetValue(T)),
                Foreground = (Brush)Resources["Text2Brush"], VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0)
            };
            var browse = new Button { Content = Lang.Get("Common_Browse"), Style = (Style)Resources["Btn"] };
            browse.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = Lang.Get("Dlg_ImgFilter") };
                if (dlg.ShowDialog(this) != true) return;
                p.SetValue(T, dlg.FileName);
                name.Text = System.IO.Path.GetFileName(dlg.FileName);
                Changed();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(name); row.Children.Add(browse);
            Card(title, desc, row);
        }

        private void ActionRow(string title, string desc, string button, Action action)
        {
            var b = new Button { Content = button, Style = (Style)Resources["Btn"] };
            b.Click += (_, _) => action();
            Card(title, desc, b);
        }
    }
}
