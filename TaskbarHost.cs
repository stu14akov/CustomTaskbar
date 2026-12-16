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
        private static FloatingMediaWindow _floatingMedia;
        private static DispatcherTimer _syncTimer;
        private static bool _inSync;
        private static bool _shuttingDown;

        public static IReadOnlyList<MainWindow> Bars => _bars;

        public static MainWindow Primary =>
            _bars.FirstOrDefault(b => b.IsPrimary) ?? _bars.FirstOrDefault();

        public static void Start()
        {
            Theme = Theme.Load();
            Lang.Set(Theme.Language);
            SystemTaskbar.Hide();
            long tHide = App.StartupTimer.ElapsedMilliseconds;
            TelemetryService.UpdateConfig(Theme);
            SystemEvents.DisplaySettingsChanged += (_, _) => ScheduleSync();
            SyncCore();
            long tSync = App.StartupTimer.ElapsedMilliseconds;
            App.Log($"Startup: elevated={Native.IsSelfElevated()}, hide={tHide}ms, sync={tSync}ms");

            WinKeyHook.WinPressedAlone += () =>
                Application.Current?.Dispatcher.BeginInvoke(HandleWinKeyPressed);
            WinKeyHook.WinNumberPressed += n =>
                Application.Current?.Dispatcher.BeginInvoke(() =>
                    (BarUnderCursor() ?? Primary)?.ActivateSlot(n - 1));
            WinKeyHook.Install();
            Updater.StartAutoCheckIfEnabled();
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                TelemetryService.Start();
                ShellApps.PreloadAsync();
            });
        }

        private static void HandleWinKeyPressed()
        {
            if (UsingSystem || Theme == null) { Native.WinKey(); return; }
            if (!Theme.CustomStart) { (BarUnderCursor() ?? Primary)?.OpenStart(search: false); return; }

            var openBar = _bars.FirstOrDefault(b => b.IsStartOpen);
            if (openBar != null)
            {
                if (Theme.SecondWinOpensWindowsStart)
                {
                    openBar.CloseStartWithoutRestoringFocus();
                    Native.WinKey();
                }
                else
                {
                    openBar.OpenStart(search: false);
                }
                return;
            }

            if (Theme.SecondWinOpensWindowsStart && IsWindowsStartForeground())
            {
                // Не зацикливаем переключение: третье нажатие Win закрывает системный «Пуск».
                Native.WinKey();
                return;
            }

            (BarUnderCursor() ?? Primary)?.OpenStart(search: false);
        }

        private static bool IsWindowsStartForeground()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                string name = proc.ProcessName;
                return string.Equals(name, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "SearchHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "SearchApp", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "SearchUI", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void UpdateGameMode()
        {
            bool anyFullscreen = Theme?.GameModeThrottle == true && _bars.Any(b => b.IsFullscreenHidden);
            TelemetryService.SetFullscreenMode(anyFullscreen);
            foreach (var b in _bars) b.SetGameModeThrottle(anyFullscreen);
            SyncFloatingMediaNow();
        }

        public static void ReloadPlugins()
        {
            PluginHost.LoadAll(force: true);
            foreach (var b in _bars) b.LoadPluginsUi();
        }

        public static bool IsPinnedToStart(string target) =>
            !string.IsNullOrWhiteSpace(target) &&
            Theme?.StartPinned != null &&
            Theme.StartPinned.Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));

        /// <summary>Единый ключ приложения (имя / Проводник / AppsFolder) для исключения дублей при закреплении.</summary>
        internal static string StartPinKey(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return "";
            if (target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            {
                string id = target.Substring(17);
                if (string.Equals(id, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
                    return "name:explorer";
                if (id.Contains("Photos", StringComparison.OrdinalIgnoreCase))
                    return "name:photos";
                if (ShellApps.IsReady)
                {
                    var key = ShellApps.All().FirstOrDefault(kv => string.Equals(kv.Value, id, StringComparison.OrdinalIgnoreCase)).Key;
                    if (!string.IsNullOrWhiteSpace(key)) return NormalizePinName(key);
                }
                return "id:" + id.ToLowerInvariant();
            }
            string name = System.IO.Path.GetFileNameWithoutExtension(target);
            if (string.IsNullOrWhiteSpace(name)) name = System.IO.Path.GetFileName(target);
            return NormalizePinName(name);
        }

        private static string NormalizePinName(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n is "file explorer" or "проводник" or "windows explorer") return "name:explorer";
            if (n is "фотографии" or "photos") return "name:photos";
            return "name:" + n;
        }

        /// <summary>Находит уже закреплённый эквивалент в «Пуске» (по точному пути, имени или целевому .exe).</summary>
        public static string FindStartPinMatch(string target, bool checkTargetExe = false)
        {
            if (Theme?.StartPinned == null || string.IsNullOrWhiteSpace(target)) return null;
            var exact = Theme.StartPinned.FirstOrDefault(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            string key = StartPinKey(target);
            if (!string.IsNullOrEmpty(key))
            {
                var byKey = Theme.StartPinned.FirstOrDefault(p => string.Equals(StartPinKey(p), key, StringComparison.OrdinalIgnoreCase));
                if (byKey != null) return byKey;
            }

            if (checkTargetExe && target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(target))
            {
                string exe = PinnedImport.ResolveTarget(target);
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    foreach (var p in Theme.StartPinned)
                    {
                        if (p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(p))
                        {
                            string pExe = PinnedImport.ResolveTarget(p);
                            if (!string.IsNullOrWhiteSpace(pExe) && string.Equals(pExe, exe, StringComparison.OrdinalIgnoreCase))
                                return p;
                        }
                    }
                }
            }
            return null;
        }

        public static bool IsEquivalentPinnedToStart(string target, bool checkTargetExe = false) =>
            FindStartPinMatch(target, checkTargetExe) != null;

        public static int CountStartPinDuplicates()
        {
            if (Theme?.StartPinned == null) return 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int dups = 0;
            foreach (var p in Theme.StartPinned)
            {
                string k = StartPinKey(p);
                if (!string.IsNullOrEmpty(k) && !seen.Add(k)) dups++;
            }
            return dups;
        }

        /// <summary>Удаляет дубликаты из StartPinned, сохраняя первый ярлык каждого приложения.</summary>
        public static int DeduplicateStartPins()
        {
            if (Theme?.StartPinned == null) return 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<string>(Theme.StartPinned.Count);
            int removed = 0;
            foreach (var p in Theme.StartPinned)
            {
                string k = StartPinKey(p);
                if (!string.IsNullOrEmpty(k) && !seen.Add(k)) { removed++; continue; }
                clean.Add(p);
            }
            if (removed > 0)
            {
                Theme.StartPinned = clean;
                SyncActiveStartPreset();
                Theme.Save();
                RefreshStartPins();
            }
            return removed;
        }

        /// <summary>Создаёт стандартные наборы программ меню «Пуск» при первом использовании.</summary>
        public static void EnsureStartPresets()
        {
            if (Theme == null) return;
            Theme.StartPresets ??= new();
            Theme.StartPinned ??= new();
            if (Theme.StartPresets.Count == 0)
            {
                Theme.StartPresets.Add(new StartPinPreset { Name = "Основной", Pins = new List<string>(Theme.StartPinned) });
                Theme.StartPresets.Add(new StartPinPreset { Name = "Работа", Pins = new List<string>() });
                Theme.StartPresets.Add(new StartPinPreset { Name = "Игры", Pins = new List<string>() });
                Theme.ActiveStartPreset = "Основной";
                Theme.Save();
            }
            if (string.IsNullOrWhiteSpace(Theme.ActiveStartPreset) ||
                !Theme.StartPresets.Any(p => string.Equals(p.Name, Theme.ActiveStartPreset, StringComparison.OrdinalIgnoreCase)))
            {
                Theme.ActiveStartPreset = Theme.StartPresets[0].Name;
            }
        }

        private static void SyncActiveStartPreset()
        {
            if (Theme?.StartPresets == null || Theme.StartPresets.Count == 0) return;
            var cur = Theme.StartPresets.FirstOrDefault(p => string.Equals(p.Name, Theme.ActiveStartPreset, StringComparison.OrdinalIgnoreCase));
            if (cur != null) cur.Pins = new List<string>(Theme.StartPinned ?? new());
        }

        private static void ApplyStartPinsCount()
        {
            if (Theme == null) return;
            int cols = Math.Clamp(Theme.StartColumns, 3, 10);
            int neededRows = Math.Clamp(((Theme.StartPinned?.Count ?? 0) + cols - 1) / cols, 1, 6);
            if (neededRows > Theme.StartRows) Theme.StartRows = neededRows;
        }

        public static bool SwitchStartPreset(string name)
        {
            if (Theme == null || string.IsNullOrWhiteSpace(name)) return false;
            EnsureStartPresets();
            SyncActiveStartPreset();
            var next = Theme.StartPresets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (next == null) return false;
            Theme.ActiveStartPreset = next.Name;
            Theme.StartPinned = new List<string>(next.Pins ?? new());
            Theme.StartSyncWithWindows = false;
            ApplyStartPinsCount();
            Theme.Save();
            RefreshStartPins();
            return true;
        }

        public static void SaveCurrentToStartPreset(string name)
        {
            if (Theme == null || string.IsNullOrWhiteSpace(name)) return;
            EnsureStartPresets();
            string trimmed = name.Trim();
            var existing = Theme.StartPresets.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new StartPinPreset { Name = trimmed };
                Theme.StartPresets.Add(existing);
            }
            existing.Pins = new List<string>(Theme.StartPinned ?? new());
            Theme.ActiveStartPreset = existing.Name;
            Theme.StartSyncWithWindows = false;
            Theme.Save();
            RefreshStartPins();
        }

        public static void CreateStartPreset(string name, bool copyCurrent)
        {
            if (Theme == null || string.IsNullOrWhiteSpace(name)) return;
            EnsureStartPresets();
            SyncActiveStartPreset();
            string trimmed = name.Trim();
            var existing = Theme.StartPresets.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new StartPinPreset
                {
                    Name = trimmed,
                    Pins = copyCurrent ? new List<string>(Theme.StartPinned ?? new()) : new List<string>()
                };
                Theme.StartPresets.Add(existing);
            }
            else if (copyCurrent)
            {
                existing.Pins = new List<string>(Theme.StartPinned ?? new());
            }
            Theme.ActiveStartPreset = existing.Name;
            Theme.StartPinned = new List<string>(existing.Pins ?? new());
            Theme.StartSyncWithWindows = false;
            ApplyStartPinsCount();
            Theme.Save();
            RefreshStartPins();
        }

        public static bool DeleteStartPreset(string name)
        {
            if (Theme?.StartPresets == null || Theme.StartPresets.Count <= 1) return false;
            int idx = Theme.StartPresets.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            bool wasActive = string.Equals(Theme.StartPresets[idx].Name, Theme.ActiveStartPreset, StringComparison.OrdinalIgnoreCase);
            Theme.StartPresets.RemoveAt(idx);
            if (wasActive)
            {
                var next = Theme.StartPresets[0];
                Theme.ActiveStartPreset = next.Name;
                Theme.StartPinned = new List<string>(next.Pins ?? new());
                ApplyStartPinsCount();
            }
            Theme.Save();
            RefreshStartPins();
            return true;
        }

        public static void ClearActiveStartPresetPins()
        {
            if (Theme == null) return;
            EnsureStartPresets();
            Theme.StartPinned.Clear();
            SyncActiveStartPreset();
            Theme.StartSyncWithWindows = false;
            Theme.Save();
            RefreshStartPins();
        }

        /// <summary>Закрепляет/открепляет приложение в меню «Пуск», автоматически расширяя сетку и обновляя все мониторы.</summary>
        public static bool ToggleStartPin(string target)
        {
            if (Theme == null || string.IsNullOrWhiteSpace(target)) return false;
            Theme.StartPinned ??= new();
            int existing = Theme.StartPinned.FindIndex(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
            bool nowPinned;
            if (existing >= 0)
            {
                Theme.StartPinned.RemoveAt(existing);
                nowPinned = false;
            }
            else
            {
                Theme.StartPinned.Add(target);
                ApplyStartPinsCount();
                nowPinned = true;
            }
            SyncActiveStartPreset();
            Theme.StartSyncWithWindows = false;
            Theme.Save();
            RefreshStartPins();
            return nowPinned;
        }

        public static void RefreshStartPins()
        {
            foreach (var b in _bars.ToList())
                b.RefreshStartPins();
        }

        public static void RefreshFolderPills()
        {
            foreach (var b in _bars.ToList())
                b.RebuildFolderPills();
        }

        public static List<(string name, List<string> pins)> GetStartPresetSnapshots()
        {
            var res = new List<(string name, List<string> pins)>();
            if (Theme == null) return res;
            EnsureStartPresets();
            if (Theme.StartPresets != null && Theme.StartPresets.Count > 0)
            {
                foreach (var p in Theme.StartPresets)
                {
                    if (p == null) continue;
                    bool active = string.Equals(p.Name, Theme.ActiveStartPreset, StringComparison.OrdinalIgnoreCase);
                    var src = active ? (Theme.StartPinned ?? new()) : (p.Pins ?? new());
                    if (src.Count > 0) res.Add((p.Name, src.ToList()));
                }
            }
            if (res.Count == 0 && Theme.StartPinned != null && Theme.StartPinned.Count > 0)
                res.Add((Theme.ActiveStartPreset ?? "Основной", Theme.StartPinned.ToList()));
            return res;
        }

        public static void HoldAllBarsForClick(int ms = 1500)
        {
            foreach (var b in _bars.ToList())
                b.HoldBarForClick(ms);
        }

        /// <summary>Копирует в нижнюю панель CustomTaskbar закреплённые ярлыки из оригинальной панели Windows (без дубликатов).</summary>
        public static int ImportMissingTaskbarPins()
        {
            if (Theme == null) return 0;
            Theme.Pinned ??= new();
            Theme.Unpinned ??= new();
            int added = 0;
            foreach (var p in PinnedImport.GetSystemPinned())
            {
                string pk = StartPinKey(p);
                bool exists = Theme.Pinned.Contains(p, StringComparer.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(pk) && Theme.Pinned.Any(x => string.Equals(StartPinKey(x), pk, StringComparison.OrdinalIgnoreCase)));
                if (!exists)
                {
                    Theme.Pinned.Add(p);
                    added++;
                }
                string name = System.IO.Path.GetFileNameWithoutExtension(p);
                Theme.Unpinned.RemoveAll(u => string.Equals(u, name, StringComparison.OrdinalIgnoreCase));
            }
            if (added > 0)
            {
                Theme.Save();
                RefreshAll(pinnedChanged: true);
            }
            return added;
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
            SyncFloatingMediaNow();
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

        public static void SyncFloatingMediaNow() => SyncFloatingMedia(TelemetryService.Current);

        public static void SyncFloatingMedia(TelemetrySnapshot snap)
        {
            if (Theme == null || UsingSystem || _shuttingDown
                || !Theme.WidgetMedia || !Theme.MediaDetached
                || (Theme.HideOnFullscreen && _bars.Any(b => b.IsFullscreenHidden))
                || snap?.Media == null)
            {
                if (_floatingMedia != null && _floatingMedia.IsVisible && !_floatingMedia.IsDragging)
                    _floatingMedia.Hide();
                return;
            }

            _floatingMedia ??= new FloatingMediaWindow(Theme);
            _floatingMedia.UpdateState(Theme, snap);
        }

        public static void DetachMediaAtCursor(int screenX, int screenY)
        {
            if (Theme == null) return;
            Theme.MediaDetached = true;
            _floatingMedia ??= new FloatingMediaWindow(Theme);
            RefreshAll();
            if (TelemetryService.Current?.Media != null)
            {
                _floatingMedia.UpdateState(Theme, TelemetryService.Current);
                _floatingMedia.BeginDragFromBar(screenX, screenY);
            }
            RequestSave();
            (Primary ?? _bars.FirstOrDefault())?.RefreshSettingsUiIfOpen();
        }

        public static void DetachMediaAtCenter()
        {
            if (Theme == null) return;
            Theme.MediaDetached = true;
            Theme.FloatingMediaLeft = null;
            Theme.FloatingMediaTop = null;
            RefreshAll();
            RequestSave();
            (Primary ?? _bars.FirstOrDefault())?.RefreshSettingsUiIfOpen();
        }

        public static void DockMediaToBar()
        {
            if (Theme == null) return;
            Theme.MediaDetached = false;
            if (_floatingMedia != null && _floatingMedia.IsVisible) _floatingMedia.Hide();
            RefreshAll();
            RequestSave();
            (Primary ?? _bars.FirstOrDefault())?.RefreshSettingsUiIfOpen();
        }

        public static void BeginShutdown()
        {
            _shuttingDown = true;
            CloseFloatingMedia();
        }

        private static void CloseFloatingMedia()
        {
            if (_floatingMedia == null) return;
            try { _floatingMedia.AllowClose = true; _floatingMedia.Close(); } catch { }
            _floatingMedia = null;
        }

        public static void NotifyClosed(MainWindow window)
        {
            _bars.Remove(window);
            if (_inSync || window.QuietClose) return;
            if (_bars.Count == 0)
            {
                CloseFloatingMedia();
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
