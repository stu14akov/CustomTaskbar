using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CustomTaskbar
{
    public partial class MainWindow
    {
        private StartMenu _start;
        private DispatcherTimer _startGifTimer;
        private DecodedStartMedia _decodedStartArt;
        private ImageBrush _startArtBrush;
        private string _startArtKey;
        private int _startGifFrameIdx;
        private bool _resizingStart, _startResizeMoving;
        private int _startResizeOriginX, _startResizeOriginY;
        private double _startResizeBaseW;

        private void InitStart()
        {
            UpdateWinKeyHook();
            // A click anywhere on the bar (except the Start button itself) closes Start, like Windows.
            PreviewMouseDown += (_, e) =>
            {
                if (!StartButton.IsMouseOver && !SearchButton.IsMouseOver && !CornerHit.IsMouseOver && !StartResizeGrip.IsMouseOver)
                {
                    if (!_fullscreenHidden || _start?.IsVisible == true)
                        HoldBarForClick(1500);
                    if (_start?.IsVisible == true)
                        _start.HideMenu(restorePrevious: false, clearPrevious: true);
                }
            };

            // Build Start in the background once the primary bar is up: opening it later is instant.
            if (IsPrimary)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    if (_closed) return;
                    try { _start ??= new StartMenu(this); _start.Warm(); }
                    catch (Exception ex) { App.Log("start prewarm: " + ex); }
                });
            }
        }

        /// <summary>Win key / another monitor asks this bar to open Start where the pointer is.</summary>
        internal void OpenStart(bool search)
        {
            if (_usingSystem) { Native.WinKey(); return; }
            if (_theme.CustomStart) ToggleStart(search);
            else Native.WinKey(search ? (byte)0x53 : (byte)0);
        }

        private void UpdateWinKeyHook()
        {
            WinKeyHook.Enabled = _theme.CustomStart && _theme.WinKeyOpensStart && !_usingSystem;
            WinKeyHook.NumberShortcutsEnabled = _theme.WinNumberShortcuts && !_usingSystem;
        }

        public System.Windows.Forms.Screen CurrentScreen => _screen;

        internal bool IsStartOpen => _start?.IsVisible == true;

        internal void CloseStartWithoutRestoringFocus() =>
            _start?.HideMenu(restorePrevious: false, clearPrevious: true);

        internal void HideStart() => _start?.HideMenu();

        internal void RefreshStartPins() => _start?.RefreshPinnedFromHost();

        private void ToggleStart(bool search)
        {
            if (_usingSystem) { Native.WinKey(); return; }
            try
            {
                foreach (var other in TaskbarHost.Bars)
                    if (other != this) other.HideStart();
                _start ??= new StartMenu(this);
                bool wasOpen = _start.IsVisible;
                bool justClosed = (DateTime.Now - _start.HiddenAt).TotalMilliseconds < 250;
                if (!wasOpen && !justClosed && _hwnd != IntPtr.Zero)
                {
                    // Раскрываем панель до расчёта координат (учитывая и HideOnFullscreen, и AutoHide).
                    _fullscreenHidden = false;
                    _autoShown = true;
                    PositionBar();
                }
                Native.GetWindowRect(_hwnd, out var bar);
                bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
                if ((effAutoHide || !wasOpen) && _barRect.Bottom > _barRect.Top)
                    bar = _barRect;
                bool center = string.Equals(_theme.Alignment, "center", StringComparison.OrdinalIgnoreCase);
                HidePreview();
                _folderPopup?.Hide();
                _start.Toggle(bar, center, search);
                if (_start.IsVisible && _hwnd != IntPtr.Zero)
                {
                    // Поднимаем панель в TOPMOST уже ПОСЛЕ того, как StartMenu забрал фокус у полноэкранной игры,
                    // а затем ставим сам StartMenu поверх панели.
                    _fullscreenHidden = false;
                    _autoShown = true;
                    Native.ShowWindow(_hwnd, Native.SW_SHOWNA);
                    PositionBar();
                    Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _barRect.Left, _barRect.Top,
                        _barRect.Right - _barRect.Left, _barRect.Bottom - _barRect.Top,
                        Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                    _start.EnsureAboveBar();
                }
                UpdateFullscreen();
            }
            catch (Exception ex) { App.Log("start: " + ex); }
        }

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            if (_theme.CustomStart) ToggleStart(search: false);
            else Native.WinKey();
        }

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            if (_theme.CustomSearch) ToggleStart(search: true);
            else Native.WinKey(0x53); // Win+S
        }

        /// <summary>Pin an app (from Start) to the taskbar.</summary>
        public void PinEntry(string entry)
        {
            if (!_theme.Pinned.Contains(entry)) _theme.Pinned.Add(entry);
            ApplySettings(pinnedChanged: true);
        }

        public void OpenSettings() => Settings_Click(null, null);

        // ================= Custom Start Image / GIF & Width =================

        internal void PauseStartGif() => _startGifTimer?.Stop();

        internal void ResumeStartGifIfNeeded()
        {
            if (_decodedStartArt?.IsAnimated == true && !_fullscreenHidden && !_usingSystem && !_closed && _startGifTimer != null)
            {
                if (!_startGifTimer.IsEnabled)
                {
                    _startGifTimer.Interval = TimeSpan.FromMilliseconds(_decodedStartArt.DelaysMs[_startGifFrameIdx]);
                    _startGifTimer.Start();
                }
            }
        }

        internal void ApplyStartVisual()
        {
            if (_theme == null || StartButton == null) return;

            double effHeight = MonCfg()?.Height ?? _theme.Height;
            bool vertical = IsVerticalEdge();
            bool classic = _theme.ButtonStyle == "Classic";
            bool island = _theme.ButtonStyle == "Island";
            double btnW = _theme.StartButtonWidth > 0 ? Math.Clamp(_theme.StartButtonWidth, 36, 260) : _theme.ButtonWidth;

            if (vertical)
            {
                StartButton.Width = double.NaN;
                StartButton.MinWidth = 0;
                if (_theme.StartButtonWidth > 0)
                {
                    StartButton.Height = btnW;
                    StartButton.MinHeight = btnW;
                    StartButton.Padding = new Thickness(0);
                }
                else
                {
                    StartButton.Height = double.NaN;
                    StartButton.SetResourceReference(FrameworkElement.MinHeightProperty, "BtnMinH");
                    StartButton.Padding = new Thickness(0, 6, 0, 6);
                }
                if (StartResizeGrip != null)
                {
                    StartResizeGrip.Width = double.NaN;
                    StartResizeGrip.Height = 7;
                    StartResizeGrip.HorizontalAlignment = HorizontalAlignment.Stretch;
                    StartResizeGrip.VerticalAlignment = VerticalAlignment.Bottom;
                    StartResizeGrip.Margin = new Thickness(4, 0, 4, 0);
                    StartResizeGrip.Cursor = Cursors.SizeNS;
                }
            }
            else
            {
                StartButton.Height = double.NaN;
                StartButton.MinHeight = 0;
                if (_theme.StartButtonWidth > 0)
                {
                    StartButton.Width = btnW;
                    StartButton.MinWidth = btnW;
                    StartButton.Padding = new Thickness(0);
                }
                else
                {
                    StartButton.Width = double.NaN;
                    StartButton.SetResourceReference(FrameworkElement.MinWidthProperty, "BtnMinW");
                    StartButton.Padding = new Thickness(8, 0, 8, 0);
                }
                if (StartResizeGrip != null)
                {
                    StartResizeGrip.Width = 7;
                    StartResizeGrip.Height = double.NaN;
                    StartResizeGrip.HorizontalAlignment = HorizontalAlignment.Right;
                    StartResizeGrip.VerticalAlignment = VerticalAlignment.Stretch;
                    StartResizeGrip.Margin = new Thickness(0, 4, 0, 4);
                    StartResizeGrip.Cursor = Cursors.SizeWE;
                }
            }

            string imgPath = _theme.CustomStartImagePath ?? "";
            string artKey = string.IsNullOrWhiteSpace(imgPath) ? "" : $"{imgPath}|{(File.Exists(imgPath) ? File.GetLastWriteTimeUtc(imgPath).Ticks : 0)}";
            if (!string.Equals(_startArtKey, artKey, StringComparison.Ordinal))
            {
                _startArtKey = artKey;
                _startGifTimer?.Stop();
                _decodedStartArt = string.IsNullOrWhiteSpace(imgPath) ? null : StartButtonArt.Load(imgPath);
                _startGifFrameIdx = 0;
                _startArtBrush = _decodedStartArt != null
                    ? new ImageBrush(_decodedStartArt.Frames[0])
                    : null;
                if (_startArtBrush != null) RenderOptions.SetBitmapScalingMode(_startArtBrush, BitmapScalingMode.HighQuality);
            }

            if (_decodedStartArt == null || _startArtBrush == null)
            {
                _startGifTimer?.Stop();
                StartCustomBox.Background = null;
                StartCustomBox.Visibility = Visibility.Collapsed;
                StartDefaultLogo.Visibility = Visibility.Visible;
                return;
            }

            StartDefaultLogo.Visibility = Visibility.Collapsed;
            StartCustomBox.Visibility = Visibility.Visible;

            double innerThick = Math.Max(18, classic ? effHeight : island ? effHeight - 12 : effHeight - 8);
            double insetCross = island ? 6 : 2;
            string stretchMode = _theme.CustomStartImageStretch ?? "Auto";
            bool useBanner = string.Equals(stretchMode, "Cover", StringComparison.OrdinalIgnoreCase)
                || (!string.Equals(stretchMode, "Contain", StringComparison.OrdinalIgnoreCase) && btnW >= innerThick + 14);

            if (useBanner)
            {
                StartCustomBox.Width = vertical ? innerThick : Math.Max(20, btnW - insetCross);
                StartCustomBox.Height = vertical ? Math.Max(20, btnW - insetCross) : innerThick;
                StartCustomBox.CornerRadius = new CornerRadius(classic ? 0 : island ? Math.Max(8, innerThick / 2.0 - 1) : 4);
                _startArtBrush.Stretch = Stretch.UniformToFill;
            }
            else
            {
                double sq = Math.Clamp(Math.Min(btnW - insetCross - 4, innerThick - 4), 18, 44);
                StartCustomBox.Width = sq;
                StartCustomBox.Height = sq;
                StartCustomBox.CornerRadius = new CornerRadius(classic ? 0 : 6);
                _startArtBrush.Stretch = Stretch.Uniform;
            }

            RenderOptions.SetBitmapScalingMode(StartCustomBox, BitmapScalingMode.HighQuality);
            StartCustomBox.Background = _startArtBrush;

            if (_decodedStartArt.IsAnimated)
            {
                if (_startGifTimer == null)
                {
                    _startGifTimer = new DispatcherTimer(DispatcherPriority.Render);
                    _startGifTimer.Tick += (_, _) =>
                    {
                        if (_decodedStartArt == null || !_decodedStartArt.IsAnimated || _startArtBrush == null
                            || _fullscreenHidden || _usingSystem || _closed)
                        {
                            _startGifTimer.Stop();
                            return;
                        }
                        _startGifFrameIdx = (_startGifFrameIdx + 1) % _decodedStartArt.Frames.Count;
                        _startArtBrush.ImageSource = _decodedStartArt.Frames[_startGifFrameIdx];
                        int delay = _decodedStartArt.DelaysMs[_startGifFrameIdx];
                        var wanted = TimeSpan.FromMilliseconds(delay);
                        if (_startGifTimer.Interval != wanted) _startGifTimer.Interval = wanted;
                    };
                }
                ResumeStartGifIfNeeded();
            }
            else
            {
                _startGifTimer?.Stop();
            }
        }

        private void StartResize_Down(object sender, MouseButtonEventArgs e)
        {
            if (!Native.GetCursorPos(out var pt)) return;
            bool vertical = IsVerticalEdge();
            _resizingStart = true;
            _startResizeMoving = false;
            _startResizeOriginX = pt.X;
            _startResizeOriginY = pt.Y;
            _startResizeBaseW = vertical
                ? (StartButton.ActualHeight > 0 ? StartButton.ActualHeight : _theme.ButtonWidth)
                : (StartButton.ActualWidth > 0 ? StartButton.ActualWidth : _theme.ButtonWidth);
            StartResizeGrip.CaptureMouse();
            e.Handled = true;
        }

        private void StartResize_Move(object sender, MouseEventArgs e)
        {
            if (!_resizingStart || e.LeftButton != MouseButtonState.Pressed) return;
            if (!Native.GetCursorPos(out var cur)) return;
            bool vertical = IsVerticalEdge();
            int delta = vertical ? (cur.Y - _startResizeOriginY) : (cur.X - _startResizeOriginX);
            if (!_startResizeMoving)
            {
                if (Math.Abs(delta) < 3) return;
                _startResizeMoving = true;
            }
            double scale = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1.0;
            if (scale <= 0) scale = 1.0;
            int newW = (int)Math.Round(Math.Clamp(_startResizeBaseW + delta / scale, 36, 260));
            if (newW == _theme.StartButtonWidth) return;
            _theme.StartButtonWidth = newW;
            ApplyStartVisual();
        }

        private void StartResize_Up(object sender, MouseButtonEventArgs e)
        {
            if (!_resizingStart) return;
            bool clicked = !_startResizeMoving;
            _resizingStart = false;
            _startResizeMoving = false;
            if (StartResizeGrip.IsMouseCaptured) StartResizeGrip.ReleaseMouseCapture();
            e.Handled = true;
            if (clicked)
            {
                Start_Click(StartButton, e);
            }
            else
            {
                ApplySettings();
                RefreshSettingsUiIfOpen();
            }
        }

        private void StartResize_LostCapture(object sender, MouseEventArgs e)
        {
            _resizingStart = false;
            _startResizeMoving = false;
        }

        private void StartButton_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var m = new ContextMenu();
            m.Opened += (_, _) => Native.ApplyVisualCaptureExclusion(m, _theme.ExcludeFromCapture);

            var pick = new MenuItem { Header = "Выбрать картинку или GIF..." };
            pick.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = Lang.Get("Dlg_ImgFilter") };
                if (dlg.ShowDialog(this) != true) return;
                _theme.CustomStartImagePath = dlg.FileName;
                ApplySettings();
                RefreshSettingsUiIfOpen();
            };
            m.Items.Add(pick);

            var stretchMenu = new MenuItem { Header = "Масштаб картинки" };
            void AddStretch(string title, string val)
            {
                var sub = new MenuItem
                {
                    Header = title,
                    IsCheckable = true,
                    IsChecked = string.Equals(_theme.CustomStartImageStretch ?? "Auto", val, StringComparison.OrdinalIgnoreCase)
                };
                sub.Click += (_, _) =>
                {
                    _theme.CustomStartImageStretch = val;
                    ApplySettings();
                    RefreshSettingsUiIfOpen();
                };
                stretchMenu.Items.Add(sub);
            }
            AddStretch("Авто (по ширине кнопки)", "Auto");
            AddStretch("Заполнить кнопку (баннер)", "Cover");
            AddStretch("Вписать целиком", "Contain");
            stretchMenu.IsEnabled = !string.IsNullOrWhiteSpace(_theme.CustomStartImagePath);
            m.Items.Add(stretchMenu);

            var resetW = new MenuItem
            {
                Header = "Сбросить ширину (Авто)",
                IsEnabled = _theme.StartButtonWidth > 0
            };
            resetW.Click += (_, _) =>
            {
                _theme.StartButtonWidth = 0;
                ApplySettings();
                RefreshSettingsUiIfOpen();
            };
            m.Items.Add(resetW);

            var resetImg = new MenuItem
            {
                Header = "Вернуть стандартный логотип",
                IsEnabled = !string.IsNullOrWhiteSpace(_theme.CustomStartImagePath)
            };
            resetImg.Click += (_, _) =>
            {
                _theme.CustomStartImagePath = "";
                ApplySettings();
                RefreshSettingsUiIfOpen();
            };
            m.Items.Add(resetImg);

            m.Items.Add(new Separator());
            var openSet = new MenuItem { Header = Lang.Get("Bar_Settings") };
            openSet.Click += (_, _) => OpenSettings();
            m.Items.Add(openSet);

            m.PlacementTarget = StartButton;
            m.IsOpen = true;
        }
    }
}
