using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CustomTaskbar
{
    /// <summary>
    /// Всплывающее окно папки-пилюли на панели задач: быстрый запуск программ/файлов,
    /// содержимое привязанной папки, добавление ярлыков/наборов Пуска и редактирование группы.
    /// </summary>
    internal sealed class FolderPopoverWindow : Window
    {
        private static readonly (string glyph, string tipKey)[] IconChoices =
        {
            ("\xE8B7", "Folder_IconFolder"),
            ("\xE7BE", "Folder_IconStudy"),
            ("\xE7FC", "Folder_IconGames"),
            ("\xE821", "Folder_IconWork"),
            ("\xE943", "Folder_IconCode"),
            ("\xE774", "Folder_IconWeb"),
            ("\xE8D6", "Folder_IconMusic"),
            ("\xE714", "Folder_IconMedia"),
            ("\xE90F", "Folder_IconTools"),
            ("\xE734", "Folder_IconFav"),
            ("\xE8F1", "Folder_IconApps"),
            ("\xE99A", "Folder_IconAi")
        };

        private static readonly ConcurrentDictionary<string, ImageSource> _iconCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentQueue<(Image img, string parsing, int px, Dispatcher disp)> _iconQueue = new();
        private static int _iconWorkerRunning;

        private readonly MainWindow _owner;
        private Theme _theme;
        private TaskbarFolderGroup _group;
        private IntPtr _hwnd;
        private Native.RECT _anchorBarRect;
        private Rect? _anchorBtnScreen;

        private readonly Border _rootCard = new() { Padding = new Thickness(14) };
        private readonly TextBlock _hdrGlyph = new()
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };
        private readonly TextBlock _hdrTitle = new()
        {
            FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 175
        };
        private readonly TextBlock _hdrCount = new()
        {
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
        };
        private readonly Button _explorerBtn, _addBtn, _editBtn, _backBtn;
        private readonly StackPanel _listPanel = new();
        private readonly ScrollViewer _listScroll = new() { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox _searchBox = new() { MinHeight = 34, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) };
        private readonly StackPanel _pickerList = new();
        private readonly ScrollViewer _pickerScroll = new() { MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox _editNameBox = new() { MinHeight = 36, FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
        private readonly WrapPanel _editGlyphWrap = new() { Margin = new Thickness(0, 0, 0, 10) };
        private readonly TextBlock _editFolderLbl = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

        private readonly Grid _listView = new();
        private readonly StackPanel _addView = new() { Visibility = Visibility.Collapsed };
        private readonly StackPanel _editView = new() { Visibility = Visibility.Collapsed };

        private string _editSelectedGlyph = "\xE8B7";
        private string _editSelectedFolder = "";
        private Brush _fg, _fg2, _card, _hover, _accent, _onAccent, _line;
        private bool _keepOpenForMenu;

        public TaskbarFolderGroup CurrentGroup => _group;
        public DateTime HiddenAt { get; private set; }

        public FolderPopoverWindow(MainWindow owner, Theme theme)
        {
            _owner = owner;
            _theme = theme;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 336;
            MaxHeight = 520;
            SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Owner = owner;
            AllowDrop = true;

            _explorerBtn = MakeHeaderBtn("\xE838", Lang.Get("Folder_TipOpenExplorer"), () =>
            {
                if (_group != null && Directory.Exists(_group.FolderPath))
                    LaunchTarget(_group.FolderPath);
            });
            _addBtn = MakeHeaderBtn("\xE710", Lang.Get("Folder_TipAddItem"), () => SwitchView("Add"));
            _editBtn = MakeHeaderBtn("\xE70F", Lang.Get("Folder_TipEditPill"), () => SwitchView("Edit"));
            _backBtn = MakeHeaderBtn("\xE72B", Lang.Get("Folder_Back"), () => SwitchView("List"));
            _backBtn.Visibility = Visibility.Collapsed;

            BuildUi();

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
                ApplyColors();
            };
            Deactivated += (_, _) =>
            {
                if (_keepOpenForMenu) return;
                HiddenAt = DateTime.Now;
                Hide();
                _owner?.NotifyFolderPopupVisibilityChanged();
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || _keepOpenForMenu) return;
                if (_addView.Visibility == Visibility.Visible || _editView.Visibility == Visibility.Visible)
                {
                    SwitchView("List");
                    e.Handled = true;
                    return;
                }
                HiddenAt = DateTime.Now;
                Hide();
                _owner?.NotifyFolderPopupVisibilityChanged();
                e.Handled = true;
            };
            Drop += OnFilesDrop;
        }

        private static Button MakeHeaderBtn(string glyph, string tip, Action onClick)
        {
            var b = new Button
            {
                Style = PopupUi.FlatBtnStyle,
                Width = 28, Height = 28,
                Margin = new Thickness(2, 0, 0, 0),
                ToolTip = tip,
                Content = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13
                }
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        private void BuildUi()
        {
            var main = new StackPanel();

            var topBar = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rightBtns.Children.Add(_explorerBtn);
            rightBtns.Children.Add(_addBtn);
            rightBtns.Children.Add(_editBtn);
            DockPanel.SetDock(rightBtns, Dock.Right);
            topBar.Children.Add(rightBtns);

            var leftHdr = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftHdr.Children.Add(_backBtn);
            leftHdr.Children.Add(_hdrGlyph);
            leftHdr.Children.Add(_hdrTitle);
            leftHdr.Children.Add(_hdrCount);
            topBar.Children.Add(leftHdr);
            main.Children.Add(topBar);

            // 1. Main list view
            _listScroll.Content = _listPanel;
            _listView.Children.Add(_listScroll);
            main.Children.Add(_listView);

            // 2. Inline Add-Item view
            _searchBox.Style = PopupUi.TextBoxStyle;
            _searchBox.TextChanged += (_, _) => RenderPickerList();
            _addView.Children.Add(_searchBox);
            _pickerScroll.Content = _pickerList;
            _addView.Children.Add(_pickerScroll);

            var addFooter = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            addFooter.Children.Add(MakePillActionBtn("\xE8E5", Lang.Get("Folder_AddFile"), BrowseFileToAdd));
            addFooter.Children.Add(MakePillActionBtn("\xE8B7", Lang.Get("Folder_AddDiskFolder"), BrowseFolderToAdd));
            addFooter.Children.Add(MakePillActionBtn("\xE8F1", Lang.Get("Folder_AddFromStart"), ShowImportPresetMenu));
            _addView.Children.Add(addFooter);
            main.Children.Add(_addView);

            // 3. Inline Edit view
            var nameLbl = new TextBlock { Text = Lang.Get("Folder_LabelName"), FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
            nameLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
            _editView.Children.Add(nameLbl);
            _editNameBox.Style = PopupUi.TextBoxStyle;
            _editNameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SaveEditedGroup(); e.Handled = true; } };
            _editView.Children.Add(_editNameBox);

            var iconLbl = new TextBlock { Text = Lang.Get("Folder_LabelIcon"), FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
            iconLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
            _editView.Children.Add(iconLbl);
            _editView.Children.Add(_editGlyphWrap);

            var folderHdr = new TextBlock { Text = Lang.Get("Folder_LabelBoundFolder"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 4) };
            folderHdr.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
            _editView.Children.Add(folderHdr);

            var folderCard = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10) };
            folderCard.SetResourceReference(Border.CornerRadiusProperty, "PopSmallRadius");
            folderCard.SetResourceReference(Border.BackgroundProperty, "PopCard");
            folderCard.SetResourceReference(Border.BorderBrushProperty, "PopLine");
            var fDock = new DockPanel();
            var fBtns = new StackPanel { Orientation = Orientation.Horizontal };
            fBtns.Children.Add(MakePillActionBtn("\xE8B7", Lang.Get("Folder_Pick"), PickAttachedFolder));
            fBtns.Children.Add(MakePillActionBtn("\xE711", Lang.Get("Folder_Clear"), () => { _editSelectedFolder = ""; UpdateAttachedFolderLabel(); }));
            DockPanel.SetDock(fBtns, Dock.Right);
            fDock.Children.Add(fBtns);
            _editFolderLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            fDock.Children.Add(_editFolderLbl);
            folderCard.Child = fDock;
            _editView.Children.Add(folderCard);

            var editActions = new DockPanel();
            var delBtn = MakePillActionBtn("\xE74D", Lang.Get("Folder_DeletePill"), DeleteCurrentGroup);
            DockPanel.SetDock(delBtn, Dock.Left);
            editActions.Children.Add(delBtn);
            var saveBtn = MakePillActionBtn("\xE73E", Lang.Get("Folder_Save"), SaveEditedGroup, accent: true);
            saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
            editActions.Children.Add(saveBtn);
            _editView.Children.Add(editActions);
            main.Children.Add(_editView);

            _rootCard.Child = main;
            Content = _rootCard;
        }

        private Button MakePillActionBtn(string glyph, string text, Action onClick, bool accent = false)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            var btn = new Button
            {
                Style = PopupUi.TileBtnStyle,
                Content = row,
                Padding = new Thickness(9, 5, 10, 5),
                Margin = new Thickness(0, 0, 5, 4),
                BorderThickness = new Thickness(1)
            };
            if (accent)
            {
                btn.SetResourceReference(Button.BackgroundProperty, "PopAccent");
                btn.SetResourceReference(Button.BorderBrushProperty, "PopAccent");
                btn.SetResourceReference(Button.ForegroundProperty, "PopOnAccent");
            }
            else
            {
                btn.SetResourceReference(Button.BackgroundProperty, "PopCard");
                btn.SetResourceReference(Button.BorderBrushProperty, "PopLine");
                btn.SetResourceReference(Button.ForegroundProperty, "PopFg");
            }
            btn.Click += (_, _) => onClick();
            return btn;
        }

        public void ApplyLiveTheme(Theme theme)
        {
            _theme = theme ?? _theme;
            if (!IsVisible) return;
            ApplyColors();
            if (_group != null)
            {
                RenderHeader();
                if (_listView.Visibility == Visibility.Visible) RenderItems();
                else if (_addView.Visibility == Visibility.Visible) RenderPickerList();
                else if (_editView.Visibility == Visibility.Visible) RenderEditView();
            }
        }

        private void ApplyColors()
        {
            (_fg, _fg2, _card, _hover, _line, _, _accent, _onAccent) =
                PopupUi.ApplyThemeResources(this, _hwnd, _rootCard, _theme);
            _hdrGlyph.Foreground = _fg;
            _hdrTitle.Foreground = _fg;
            _hdrCount.Foreground = _fg2;
        }

        public void ShowGroup(Theme theme, TaskbarFolderGroup group, Native.RECT barRect, Rect? anchorBtnScreen, string initialView = "List")
        {
            _theme = theme ?? _theme;
            _group = group;
            _anchorBarRect = barRect;
            _anchorBtnScreen = anchorBtnScreen;
            ApplyColors();
            SwitchView(initialView, reposition: false);
            PopupUi.PlacePopup(this, _hwnd, _theme, _anchorBarRect, _anchorBtnScreen);
            _owner?.NotifyFolderPopupVisibilityChanged();
        }

        private void SwitchView(string view, bool reposition = true)
        {
            _listView.Visibility = view == "List" ? Visibility.Visible : Visibility.Collapsed;
            _addView.Visibility = view == "Add" ? Visibility.Visible : Visibility.Collapsed;
            _editView.Visibility = view == "Edit" ? Visibility.Visible : Visibility.Collapsed;

            bool isMain = view == "List";
            _backBtn.Visibility = isMain ? Visibility.Collapsed : Visibility.Visible;
            _hdrGlyph.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;
            _addBtn.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;
            _editBtn.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;

            if (view == "List")
            {
                RenderHeader();
                RenderItems();
            }
            else if (view == "Add")
            {
                _hdrTitle.Text = Lang.Format("Folder_AddToTitle", _group?.Name ?? "");
                _hdrCount.Text = "";
                _explorerBtn.Visibility = Visibility.Collapsed;
                _searchBox.Text = "";
                RenderPickerList();
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { try { _searchBox.Focus(); } catch { } });
            }
            else if (view == "Edit")
            {
                _hdrTitle.Text = Lang.Get("Folder_EditTitle");
                _hdrCount.Text = "";
                _explorerBtn.Visibility = Visibility.Collapsed;
                RenderEditView();
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { try { _editNameBox.Focus(); _editNameBox.SelectAll(); } catch { } });
            }

            if (reposition && IsVisible)
                PopupUi.PlacePopup(this, _hwnd, _theme, _anchorBarRect, _anchorBtnScreen);
        }

        private void RenderHeader()
        {
            if (_group == null) return;
            _hdrGlyph.Text = string.IsNullOrEmpty(_group.Glyph) ? "\xE8B7" : _group.Glyph;
            _hdrTitle.Text = _group.Name ?? Lang.Get("Folder_DefaultName");
            bool hasDisk = !string.IsNullOrEmpty(_group.FolderPath) && Directory.Exists(_group.FolderPath);
            _explorerBtn.Visibility = hasDisk ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderItems()
        {
            _listPanel.Children.Clear();
            if (_group == null) return;
            _group.Items ??= new();

            int totalCount = 0;
            foreach (var raw in _group.Items.ToList())
            {
                string target = raw;
                if (string.IsNullOrWhiteSpace(target)) continue;
                totalCount++;
                _listPanel.Children.Add(BuildEntryRow(target, isPinnedItem: true, isDir: Directory.Exists(target)));
            }

            if (!string.IsNullOrWhiteSpace(_group.FolderPath) && Directory.Exists(_group.FolderPath))
            {
                var diskEntries = ReadDirectoryEntries(_group.FolderPath);
                if (totalCount > 0 && diskEntries.Count > 0)
                {
                    _listPanel.Children.Add(new Border
                    {
                        Height = 1,
                        Background = _line,
                        Margin = new Thickness(4, 6, 4, 6)
                    });
                }
                if (diskEntries.Count > 0)
                {
                    var lbl = new TextBlock
                    {
                        Text = Path.GetFileName(_group.FolderPath.TrimEnd('\\', '/')) is { Length: > 0 } dn ? dn : _group.FolderPath,
                        FontSize = 11,
                        Foreground = _fg2,
                        Margin = new Thickness(6, 2, 6, 4)
                    };
                    _listPanel.Children.Add(lbl);
                    foreach (var de in diskEntries)
                    {
                        totalCount++;
                        _listPanel.Children.Add(BuildEntryRow(de.path, isPinnedItem: false, isDir: de.isDir));
                    }
                }
            }

            _hdrCount.Text = totalCount > 0 ? $"· {totalCount}" : "";

            if (totalCount == 0)
            {
                var emptyBox = new StackPanel { Margin = new Thickness(8, 16, 8, 12), HorizontalAlignment = HorizontalAlignment.Center };
                emptyBox.Children.Add(new TextBlock
                {
                    Text = Lang.Get("Folder_EmptyTitle"),
                    FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _fg,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                emptyBox.Children.Add(new TextBlock
                {
                    Text = Lang.Get("Folder_EmptyHint"),
                    FontSize = 11.5, Foreground = _fg2, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 12)
                });
                var addNow = MakePillActionBtn("\xE710", Lang.Get("Folder_AddAppsBtn"), () => SwitchView("Add"), accent: true);
                addNow.HorizontalAlignment = HorizontalAlignment.Center;
                emptyBox.Children.Add(addNow);
                _listPanel.Children.Add(emptyBox);
            }
        }

        private Button BuildEntryRow(string target, bool isPinnedItem, bool isDir)
        {
            string title = ResolveEntryName(target, isDir);
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };

            var iconHost = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var fallbackGlyph = new TextBlock
            {
                Text = isDir ? "\xE8B7" : "\xE8A5",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15, Foreground = _fg2,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            iconHost.Children.Add(fallbackGlyph);

            if (!isDir)
            {
                var img = new Image { Width = 22, Height = 22, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconHost.Children.Add(img);
                SetIconAsync(img, fallbackGlyph, target, 24);
            }

            DockPanel.SetDock(iconHost, Dock.Left);
            row.Children.Add(iconHost);

            var arrow = new TextBlock
            {
                Text = "\xE76C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10, Foreground = _fg2, Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0)
            };
            DockPanel.SetDock(arrow, Dock.Right);
            row.Children.Add(arrow);

            row.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                Foreground = _fg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var btn = new Button
            {
                Style = PopupUi.FlatBtnStyle,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = row,
                Height = 36,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 1, 0, 1),
                ToolTip = target
            };
            btn.Click += (_, _) => { Hide(); _owner?.NotifyFolderPopupVisibilityChanged(); LaunchTarget(target); };

            var cm = new ContextMenu();
            cm.Opened += (_, _) => { _keepOpenForMenu = true; Native.ApplyVisualCaptureExclusion(cm, _theme?.ExcludeFromCapture == true); };
            cm.Closed += (_, _) => { _keepOpenForMenu = false; };

            var openMi = new MenuItem { Header = Lang.Get("Folder_MenuOpen") };
            openMi.Click += (_, _) => { Hide(); _owner?.NotifyFolderPopupVisibilityChanged(); LaunchTarget(target); };
            cm.Items.Add(openMi);

            if (!isDir && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            {
                var admMi = new MenuItem { Header = Lang.Get("Task_RunAdmin") };
                admMi.Click += (_, _) => { Hide(); _owner?.NotifyFolderPopupVisibilityChanged(); LaunchTarget(target, asAdmin: true); };
                cm.Items.Add(admMi);

                var expMi = new MenuItem { Header = Lang.Get("Folder_MenuShowExplorer") };
                expMi.Click += (_, _) =>
                {
                    Hide();
                    _owner?.NotifyFolderPopupVisibilityChanged();
                    try { Process.Start("explorer.exe", $"/select,\"{target}\""); } catch { }
                };
                cm.Items.Add(expMi);
            }

            if (isPinnedItem)
            {
                cm.Items.Add(new Separator());
                int idx = _group.Items.IndexOf(target);
                if (idx > 0)
                {
                    var upMi = new MenuItem { Header = Lang.Get("Folder_MenuMoveUp") };
                    upMi.Click += (_, _) =>
                    {
                        _group.Items.RemoveAt(idx);
                        _group.Items.Insert(idx - 1, target);
                        SaveAndRefresh();
                    };
                    cm.Items.Add(upMi);
                }
                if (idx >= 0 && idx < _group.Items.Count - 1)
                {
                    var dnMi = new MenuItem { Header = Lang.Get("Folder_MenuMoveDown") };
                    dnMi.Click += (_, _) =>
                    {
                        _group.Items.RemoveAt(idx);
                        _group.Items.Insert(idx + 1, target);
                        SaveAndRefresh();
                    };
                    cm.Items.Add(dnMi);
                }
                var remMi = new MenuItem { Header = Lang.Get("Folder_MenuRemove") };
                remMi.Click += (_, _) =>
                {
                    _group.Items.Remove(target);
                    SaveAndRefresh();
                };
                cm.Items.Add(remMi);
            }

            btn.ContextMenu = cm;
            return btn;
        }

        private void RenderPickerList()
        {
            _pickerList.Children.Clear();
            if (_group == null) return;
            _group.Items ??= new();

            string q = (_searchBox.Text ?? "").Trim().ToLowerInvariant();
            var apps = ShellApps.All()
                .Where(kv => string.IsNullOrEmpty(q) || kv.Key.ToLowerInvariant().Contains(q))
                .OrderBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase)
                .Take(40)
                .ToList();

            foreach (var kv in apps)
            {
                string parsing = @"shell:AppsFolder\" + kv.Value;
                bool added = _group.Items.Any(x => string.Equals(x, parsing, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(TaskbarHost.StartPinKey(x), TaskbarHost.StartPinKey(parsing), StringComparison.OrdinalIgnoreCase));

                var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                var iconHost = new Grid { Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0) };
                var img = new Image { Width = 20, Height = 20, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconHost.Children.Add(img);
                SetIconAsync(img, null, parsing, 22);
                DockPanel.SetDock(iconHost, Dock.Left);
                row.Children.Add(iconHost);

                var stateTb = new TextBlock
                {
                    Text = added ? "\xE73E" : "\xE710",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12,
                    Foreground = added ? _accent : _fg2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 2, 0)
                };
                DockPanel.SetDock(stateTb, Dock.Right);
                row.Children.Add(stateTb);

                row.Children.Add(new TextBlock
                {
                    Text = kv.Key,
                    FontSize = 12,
                    Foreground = _fg,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var b = new Button
                {
                    Style = PopupUi.FlatBtnStyle,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = row,
                    Height = 32,
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 1, 0, 1)
                };
                string target = parsing;
                b.Click += (_, _) =>
                {
                    if (added)
                        _group.Items.RemoveAll(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(TaskbarHost.StartPinKey(x), TaskbarHost.StartPinKey(target), StringComparison.OrdinalIgnoreCase));
                    else
                        _group.Items.Add(target);
                    SaveAndRefresh(keepView: true);
                    RenderPickerList();
                };
                _pickerList.Children.Add(b);
            }
        }

        private void RenderEditView()
        {
            if (_group == null) return;
            _editNameBox.Text = _group.Name ?? "";
            _editSelectedGlyph = string.IsNullOrEmpty(_group.Glyph) ? "\xE8B7" : _group.Glyph;
            _editSelectedFolder = _group.FolderPath ?? "";
            RenderGlyphChoices();
            UpdateAttachedFolderLabel();
        }

        private void RenderGlyphChoices()
        {
            _editGlyphWrap.Children.Clear();
            foreach (var (glyph, tipKey) in IconChoices)
            {
                bool active = string.Equals(_editSelectedGlyph, glyph, StringComparison.Ordinal);
                var b = new Button
                {
                    Style = PopupUi.TileBtnStyle,
                    Width = 34, Height = 32,
                    Margin = new Thickness(0, 0, 4, 4),
                    Padding = new Thickness(0),
                    ToolTip = Lang.Get(tipKey),
                    Background = active ? _accent : _card,
                    BorderBrush = active ? _accent : _line,
                    Content = new TextBlock
                    {
                        Text = glyph,
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 15,
                        Foreground = active ? _onAccent : _fg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                string g = glyph;
                b.Click += (_, _) => { _editSelectedGlyph = g; RenderGlyphChoices(); };
                _editGlyphWrap.Children.Add(b);
            }
        }

        private void UpdateAttachedFolderLabel()
        {
            if (string.IsNullOrWhiteSpace(_editSelectedFolder))
                _editFolderLbl.Text = Lang.Get("Common_NotSelected");
            else
                _editFolderLbl.Text = Path.GetFileName(_editSelectedFolder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : _editSelectedFolder;
        }

        private void SaveEditedGroup()
        {
            if (_group == null) return;
            string name = (_editNameBox.Text ?? "").Trim();
            if (name.Length > 0) _group.Name = name;
            _group.Glyph = _editSelectedGlyph;
            _group.FolderPath = _editSelectedFolder ?? "";
            SaveAndRefresh(switchToList: true);
        }

        private void DeleteCurrentGroup()
        {
            if (_group == null || _theme?.TaskbarFolders == null) return;
            _theme.TaskbarFolders.Remove(_group);
            _theme.Save();
            Hide();
            TaskbarHost.RefreshFolderPills();
            _owner?.RefreshSettingsUiIfOpen();
        }

        private void BrowseFileToAdd()
        {
            if (_group == null) return;
            _keepOpenForMenu = true;
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = Lang.Get("Folder_DlgPickFile"),
                    Filter = Lang.Get("Folder_DlgFileFilter")
                };
                if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
                {
                    _group.Items ??= new();
                    if (!_group.Items.Contains(dlg.FileName, StringComparer.OrdinalIgnoreCase))
                        _group.Items.Add(dlg.FileName);
                    SaveAndRefresh(switchToList: true);
                }
            }
            finally
            {
                _keepOpenForMenu = false;
                if (IsVisible) Activate();
            }
        }

        private void BrowseFolderToAdd()
        {
            if (_group == null) return;
            _keepOpenForMenu = true;
            try
            {
                var dlg = new OpenFolderDialog
                {
                    Title = Lang.Get("Folder_DlgPickFolder"),
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                if (dlg.ShowDialog(this) == true && Directory.Exists(dlg.FolderName))
                {
                    if (string.IsNullOrWhiteSpace(_group.FolderPath))
                    {
                        _group.FolderPath = dlg.FolderName;
                        if (string.Equals(_group.Name, "Новая папка", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(_group.Name, "Папка", StringComparison.OrdinalIgnoreCase))
                        {
                            string fn = Path.GetFileName(dlg.FolderName.TrimEnd('\\', '/'));
                            if (!string.IsNullOrWhiteSpace(fn)) _group.Name = fn;
                        }
                    }
                    else
                    {
                        _group.Items ??= new();
                        if (!_group.Items.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase))
                            _group.Items.Add(dlg.FolderName);
                    }
                    SaveAndRefresh(switchToList: true);
                }
            }
            finally
            {
                _keepOpenForMenu = false;
                if (IsVisible) Activate();
            }
        }

        private void PickAttachedFolder()
        {
            _keepOpenForMenu = true;
            try
            {
                var dlg = new OpenFolderDialog
                {
                    Title = Lang.Get("Folder_DlgBindFolder"),
                    InitialDirectory = Directory.Exists(_editSelectedFolder)
                        ? _editSelectedFolder
                        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                if (dlg.ShowDialog(this) == true && Directory.Exists(dlg.FolderName))
                {
                    _editSelectedFolder = dlg.FolderName;
                    UpdateAttachedFolderLabel();
                }
            }
            finally
            {
                _keepOpenForMenu = false;
                if (IsVisible) Activate();
            }
        }

        private void ShowImportPresetMenu()
        {
            if (_group == null || _theme == null) return;
            var presets = TaskbarHost.GetStartPresetSnapshots();
            if (presets.Count == 0) return;

            var menu = new ContextMenu();
            menu.Opened += (_, _) => { _keepOpenForMenu = true; Native.ApplyVisualCaptureExclusion(menu, _theme.ExcludeFromCapture); };
            menu.Closed += (_, _) => { _keepOpenForMenu = false; };
            foreach (var (name, pins) in presets)
            {
                var mi = new MenuItem { Header = $"{name} ({pins.Count})" };
                var listCopy = pins.ToList();
                mi.Click += (_, _) =>
                {
                    _group.Items ??= new();
                    foreach (var p in listCopy)
                    {
                        if (!_group.Items.Contains(p, StringComparer.OrdinalIgnoreCase))
                            _group.Items.Add(p);
                    }
                    SaveAndRefresh(switchToList: true);
                };
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = _addView;
            menu.IsOpen = true;
        }

        private void OnFilesDrop(object sender, DragEventArgs e)
        {
            if (_group == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            _group.Items ??= new();
            bool changed = false;
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f)) continue;
                if (!_group.Items.Contains(f, StringComparer.OrdinalIgnoreCase))
                {
                    _group.Items.Add(f);
                    changed = true;
                }
            }
            if (changed) SaveAndRefresh(switchToList: true);
        }

        private void SaveAndRefresh(bool switchToList = false, bool keepView = false)
        {
            _theme?.Save();
            TaskbarHost.RefreshFolderPills();
            _owner?.RefreshSettingsUiIfOpen();
            if (!keepView && (switchToList || _listView.Visibility == Visibility.Visible))
                SwitchView("List");
        }

        private void LaunchTarget(string target, bool asAdmin = false)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            TaskbarHost.HoldAllBarsForClick(2200);
            try
            {
                var mover = WindowTracker.CaptureWindowScreenMover(_owner?.CurrentScreen);
                Native.LaunchShellTarget(target, asAdmin: asAdmin);
                mover();
            }
            catch (Exception ex) { App.Log("folder pill launch: " + ex.Message); }
        }

        private static string ResolveEntryName(string target, bool isDir)
        {
            if (target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                string id = target.Substring(17);
                var found = ShellApps.All().FirstOrDefault(kv => string.Equals(kv.Value, id, StringComparison.OrdinalIgnoreCase)).Key;
                if (!string.IsNullOrEmpty(found)) return found;
                return id;
            }
            if (isDir)
            {
                string trimmed = target.TrimEnd('\\', '/');
                string name = Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(name) ? target : name;
            }
            string ext = Path.GetExtension(target);
            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(target);
            return Path.GetFileName(target);
        }

        private static List<(string path, bool isDir)> ReadDirectoryEntries(string dir)
        {
            var res = new List<(string, bool)>();
            try
            {
                var di = new DirectoryInfo(dir);
                foreach (var sub in di.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    res.Add((sub.FullName, true));
                    if (res.Count >= 60) return res;
                }
                foreach (var f in di.EnumerateFiles().OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    res.Add((f.FullName, false));
                    if (res.Count >= 60) return res;
                }
            }
            catch { }
            return res;
        }

        private void SetIconAsync(Image img, TextBlock fallbackGlyph, string parsing, int size)
        {
            if (img == null || string.IsNullOrEmpty(parsing)) return;
            double scale = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1.0;
            int px = (int)Math.Round(size * Math.Max(1.0, scale));
            string key = parsing + "|" + px;
            if (_iconCache.TryGetValue(key, out var cached))
            {
                img.Source = cached;
                if (fallbackGlyph != null) fallbackGlyph.Visibility = cached != null ? Visibility.Collapsed : Visibility.Visible;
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
                            if (!_iconCache.TryGetValue(k, out var bmp))
                            {
                                bmp = ShellApps.GetIcon(job.parsing, job.px);
                                if (bmp != null)
                                {
                                    if (_iconCache.Count > 512) _iconCache.Clear();
                                    _iconCache[k] = bmp;
                                }
                            }
                            if (bmp != null)
                            {
                                var targetImg = job.img;
                                var loaded = bmp;
                                job.disp.BeginInvoke(DispatcherPriority.Background, () =>
                                {
                                    targetImg.Source = loaded;
                                    if (targetImg.Parent is Grid g && g.Children.Count > 0 && g.Children[0] is TextBlock fb)
                                        fb.Visibility = Visibility.Collapsed;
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
    }
}
