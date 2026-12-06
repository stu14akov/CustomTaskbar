using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace CustomTaskbar
{
    public partial class MainWindow
    {
        private StartMenu _start;

        private void InitStart()
        {
            UpdateWinKeyHook();
            // A click anywhere on the bar (except the Start button itself) closes Start, like Windows.
            PreviewMouseDown += (_, e) =>
            {
                if (!StartButton.IsMouseOver && !SearchButton.IsMouseOver && !CornerHit.IsMouseOver)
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
    }
}
