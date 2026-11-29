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
                if (_start?.IsVisible == true && !StartButton.IsMouseOver && !SearchButton.IsMouseOver && !CornerHit.IsMouseOver)
                    _start.HideMenu();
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

        internal void HideStart() => _start?.HideMenu();

        private void ToggleStart(bool search)
        {
            if (_usingSystem) { Native.WinKey(); return; }
            try
            {
                foreach (var other in TaskbarHost.Bars)
                    if (other != this) other.HideStart();
                _start ??= new StartMenu(this);
                Native.GetWindowRect(_hwnd, out var bar);
                bool effAutoHide = MonCfg()?.AutoHide ?? _theme.AutoHide;
                if (effAutoHide && _barRect.Bottom > _barRect.Top)
                {
                    bar = _barRect;
                    _autoShown = true;
                }
                bool center = string.Equals(_theme.Alignment, "center", StringComparison.OrdinalIgnoreCase);
                HidePreview();
                _start.Toggle(bar, center, search);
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
