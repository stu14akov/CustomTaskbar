using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using WinScreen = System.Windows.Forms.Screen;

namespace CustomTaskbar
{
    /// <summary>
    /// One taskbar window per monitor. Recreates them when displays are added or removed.
    /// </summary>
    internal static class TaskbarHost
    {
        public static Theme Theme { get; private set; }
        public static WindowTracker Tracker { get; set; }
        public static bool UsingSystem { get; set; }

        private static readonly List<MainWindow> _bars = new();
        private static DispatcherTimer _syncTimer;
        private static bool _inSync;
        private static bool _shuttingDown;

        public static IReadOnlyList<MainWindow> Bars => _bars;

        public static MainWindow Primary =>
            _bars.FirstOrDefault(b => b.IsPrimary) ?? _bars.FirstOrDefault();

        public static void Start()
        {
            ShellApps.PreloadAsync();
            Theme = Theme.Load();
            Lang.Set(Theme.Language);
            TelemetryService.UpdateConfig(Theme);
            TelemetryService.Start();
            SystemEvents.DisplaySettingsChanged += (_, _) => ScheduleSync();
            SyncCore();

            WinKeyHook.WinPressedAlone += () =>
                Application.Current?.Dispatcher.BeginInvoke(() =>
                    (BarUnderCursor() ?? Primary)?.OpenStart(search: false));
            WinKeyHook.WinNumberPressed += n =>
                Application.Current?.Dispatcher.BeginInvoke(() =>
                    (BarUnderCursor() ?? Primary)?.ActivateSlot(n - 1));
            WinKeyHook.Install();
            Updater.StartAutoCheckIfEnabled();
        }

        public static void UpdateGameMode()
        {
            bool anyFullscreen = Theme?.GameModeThrottle == true && _bars.Any(b => b.IsFullscreenHidden);
            TelemetryService.SetFullscreenMode(anyFullscreen);
            foreach (var b in _bars) b.SetGameModeThrottle(anyFullscreen);
        }

        public static void ReloadPlugins()
        {
            PluginHost.LoadAll(force: true);
            foreach (var b in _bars) b.LoadPluginsUi();
        }

        public static void ScheduleSync()
        {
            var d = Application.Current?.Dispatcher;
            if (d == null) return;
            if (!d.CheckAccess()) { d.BeginInvoke(ScheduleSync); return; }
            if (_syncTimer == null)
            {
                _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _syncTimer.Tick += (_, _) => { _syncTimer.Stop(); SyncCore(); };
            }
            _syncTimer.Stop();
            _syncTimer.Start();
        }

        public static void SetTheme(Theme theme)
        {
            Theme = theme;
            Lang.Set(theme.Language);
            TelemetryService.UpdateConfig(theme);
            foreach (var b in _bars) b.UseTheme(theme);
        }

        /// <summary>Apply the shared theme to every bar (pins are pushed once).</summary>
        public static void RefreshAll(bool pinnedChanged = false)
        {
            Lang.Set(Theme.Language);
            TelemetryService.UpdateConfig(Theme);
            if (NeedsDisplaySync()) SyncCore();
            bool pins = pinnedChanged;
            foreach (var b in _bars.ToList())
            {
                if (!b.IsLoaded) continue;
                b.ApplySettingsCore(pins);
                pins = false;
            }
        }

        private static bool NeedsDisplaySync()
        {
            if (_bars.Count == 0) return true;
            if (!Theme.ShowOnAllDisplays) return _bars.Count > 1;
            int screenCount = WinScreen.AllScreens?.Length ?? 1;
            return _bars.Count != Math.Max(1, screenCount);
        }

        public static void SyncDisplays() => SyncCore();

        public static MainWindow BarUnderCursor()
        {
            if (!Native.GetCursorPos(out var p)) return null;
            return _bars.FirstOrDefault(b =>
            {
                var s = b.MonitorBounds;
                return p.X >= s.Left && p.X < s.Right && p.Y >= s.Top && p.Y < s.Bottom;
            });
        }

        public static void RequestSave() => (Primary ?? _bars.FirstOrDefault())?.RequestSave();

        public static void BeginShutdown() => _shuttingDown = true;

        public static void NotifyClosed(MainWindow window)
        {
            _bars.Remove(window);
            if (_inSync || window.QuietClose) return;
            if (_bars.Count == 0)
            {
                TelemetryService.Stop();
                try { SystemTaskbar.Restore(); } catch { }
                if (!_shuttingDown)
                {
                    _shuttingDown = true;
                    Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
                }
            }
        }

        private static void SyncCore()
        {
            if (_inSync) return;
            _inSync = true;
            try
            {
                var screens = WinScreen.AllScreens;
                if (screens == null || screens.Length == 0)
                    screens = new[] { WinScreen.PrimaryScreen };

                var ordered = screens.Where(s => s != null && !string.IsNullOrEmpty(s.DeviceName))
                    .OrderByDescending(s => s.Primary).ToList();
                if (!Theme.ShowOnAllDisplays && ordered.Count > 1)
                    ordered = ordered.Take(1).ToList();
                var present = new HashSet<string>(ordered.Select(s => s.DeviceName), StringComparer.OrdinalIgnoreCase);

                // 1. Bars of unplugged or disabled secondary monitors go first (this also frees the hotkey).
                bool removedAny = false;
                foreach (var bar in _bars.ToList())
                {
                    if (present.Contains(bar.DeviceName)) continue;
                    _bars.Remove(bar);
                    bar.QuietClose = true;
                    bar.Close();
                    removedAny = true;
                }
                if (removedAny || !Theme.ShowOnAllDisplays)
                    WorkArea.RestoreSecondary();

                // 2. A bar that stops being primary releases the hotkey before the new primary takes it.
                foreach (var bar in _bars)
                    if (!ordered.Any(s => s.Primary && string.Equals(s.DeviceName, bar.DeviceName, StringComparison.OrdinalIgnoreCase)))
                        bar.ReleaseHotkey();

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var screen in ordered)
                {
                    if (!seen.Add(screen.DeviceName)) continue;
                    var existing = _bars.FirstOrDefault(b =>
                        string.Equals(b.DeviceName, screen.DeviceName, StringComparison.OrdinalIgnoreCase));
                    if (existing != null) { existing.BindScreen(screen); continue; }

                    var created = new MainWindow(screen, Theme);
                    _bars.Add(created);
                    if (Application.Current.MainWindow == null || screen.Primary)
                        Application.Current.MainWindow = created;
                    // While the Windows taskbar is shown, set the window up without showing it.
                    if (UsingSystem) new WindowInteropHelper(created).EnsureHandle();
                    else created.Show();
                }

                var primary = Primary;
                if (primary != null) Application.Current.MainWindow = primary;
            }
            catch (Exception ex) { App.Log("monitors: " + ex); }
            finally { _inSync = false; }
        }
    }
}
