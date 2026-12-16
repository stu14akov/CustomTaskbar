using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CustomTaskbar
{
    internal sealed class TelemetrySnapshot
    {
        public int Cpu { get; init; }
        public int Ram { get; init; }
        public double NetDown { get; init; }
        public double NetUp { get; init; }
        public bool NetUpConnected { get; init; }
        public bool NetIsWifi { get; init; }
        public string NetAdapterName { get; init; }
        public (int volume, bool muted)? AudioState { get; init; }
        public bool UpdatePending { get; init; }
        public (string title, string artist, bool playing)? Media { get; init; }
        public string MediaAppLabel { get; init; }
        public int MediaCount { get; init; }
        public string MediaIndexText { get; init; }
        public string MediaThumbBase64 { get; init; }
        public string MediaCoverColor { get; init; }
        public int UnreadNotifications { get; init; }
        public bool DndActive { get; init; }
        public string WeatherShort { get; init; }
    }

    /// <summary>
    /// Единый фоновый сборщик телеметрии (сеть, звук, CPU/RAM, медиа, уведомления, погода) для всех панелей:
    /// не блокирует UI-поток и замедляет опрос в полноэкранном/игровом режиме.
    /// </summary>
    internal static class TelemetryService
    {
        private static readonly SystemStats _stats = new();
        private static readonly MediaWidget _media = new();
        private static volatile TelemetrySnapshot _current = new();
        private static volatile bool _wantStats, _wantNet, _wantMedia, _wantTray, _wantNotif, _wantWeather;
        private static volatile bool _gameModeThrottle = true, _fullscreenActive;
        private static volatile string _weatherCity = "";
        private static CancellationTokenSource _cts;
        private static SemaphoreSlim _wake = new(0, 1);
        private static int _tickCount;

        public static TelemetrySnapshot Current => _current;
        public static MediaWidget Media => _media;

        public static void SetFullscreenMode(bool active) => _fullscreenActive = active;

        public static void UpdateConfig(Theme t)
        {
            if (t == null) return;
            bool mediaTurnedOn = !_wantMedia && t.WidgetMedia;
            _wantStats = t.WidgetStats;
            _wantNet = t.WidgetNetSpeed;
            _wantMedia = t.WidgetMedia;
            _wantTray = t.ShowTray;
            _wantNotif = t.ShowNotificationCount && (t.ShowBell || t.ShowClock);
            _wantWeather = t.WidgetWeather || t.CustomClockFlyout;
            _weatherCity = t.WeatherCity ?? "";
            _gameModeThrottle = t.GameModeThrottle;
            DeviceBatteryService.SetEnabled(t.WidgetDevices);
            if (mediaTurnedOn)
                try { if (_wake.CurrentCount == 0) _wake.Release(); } catch { }
        }

        public static void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => LoopAsync(token), token);
            Task.Run(() => MediaLoopAsync(token), token);
            DeviceBatteryService.Start();
        }

        public static void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            _media.Stop();
            DeviceBatteryService.Stop();
        }

        private static async Task DelayOrWakeAsync(int ms, CancellationToken token)
        {
            try { await _wake.WaitAsync(ms, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        /// <summary>
        /// Выделенный цикл опроса медиа каждые 700 мс (как WatchMedia в Island):
        /// не блокируется сетевыми запросами, уведомлениями Windows, погодой и игровым троттлингом.
        /// </summary>
        private static async Task MediaLoopAsync(CancellationToken token)
        {
            try { await _media.InitAsync().ConfigureAwait(false); } catch { }
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_wantMedia)
                    {
                        await _media.GetAsync().ConfigureAwait(false);
                        RefreshMediaNow();
                    }
                    else if (_current.Media != null)
                    {
                        var prev = _current;
                        _current = new TelemetrySnapshot
                        {
                            Cpu = prev.Cpu,
                            Ram = prev.Ram,
                            NetDown = prev.NetDown,
                            NetUp = prev.NetUp,
                            NetUpConnected = prev.NetUpConnected,
                            NetIsWifi = prev.NetIsWifi,
                            NetAdapterName = prev.NetAdapterName,
                            AudioState = prev.AudioState,
                            UpdatePending = prev.UpdatePending,
                            Media = null,
                            MediaAppLabel = "",
                            MediaCount = 0,
                            MediaIndexText = "",
                            UnreadNotifications = prev.UnreadNotifications,
                            DndActive = prev.DndActive,
                            WeatherShort = prev.WeatherShort
                        };
                    }
                }
                catch { }

                try { await DelayOrWakeAsync(700, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private static async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool gameThrottle = _gameModeThrottle && _fullscreenActive;
                    bool slowTick = (_tickCount++ & 1) == 0;
                    var prev = _current;

                    if (gameThrottle && (_tickCount % 5) != 0)
                    {
                        try { await Task.Delay(1000, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                        continue;
                    }

                    int cpu = _wantStats ? _stats.Cpu() : prev.Cpu;
                    int ram = _wantStats ? SystemStats.Ram() : prev.Ram;

                    bool netConnected = prev.NetUpConnected;
                    bool netWifi = prev.NetIsWifi;
                    string netName = prev.NetAdapterName;
                    double down = prev.NetDown, up = prev.NetUp;

                    if (_wantNet || slowTick)
                    {
                        var netInfo = ReadNetwork(_wantNet);
                        netConnected = netInfo.connected;
                        netWifi = netInfo.wifi;
                        netName = netInfo.name;
                        if (_wantNet) { down = netInfo.down; up = netInfo.up; }
                    }

                    var audio = slowTick ? Audio.Get() : prev.AudioState;
                    bool upd = slowTick ? CheckUpdatePending() : prev.UpdatePending;

                    int notifCount = prev.UnreadNotifications;
                    bool dnd = prev.DndActive;
                    if (slowTick)
                    {
                        dnd = SystemToggles.IsDndEnabled();
                        notifCount = _wantNotif && !gameThrottle ? await SystemToggles.GetUnreadNotificationsCountAsync() : 0;
                    }

                    if (_wantWeather && (_tickCount % 15) == 1)
                        WeatherCalendarService.RefreshWeatherAsync(_weatherCity);
                    var w = WeatherCalendarService.CurrentWeather;
                    string wShort = w != null ? $"{w.Icon} {w.Temp}" : prev.WeatherShort;

                    var mediaState = _wantMedia ? _media.CurrentDisplay : (media: null, appLabel: "", count: 0, indexText: "", thumbBase64: "", coverColor: "");

                    _current = new TelemetrySnapshot
                    {
                        Cpu = cpu,
                        Ram = ram,
                        NetDown = down,
                        NetUp = up,
                        NetUpConnected = netConnected,
                        NetIsWifi = netWifi,
                        NetAdapterName = netName,
                        AudioState = audio,
                        UpdatePending = upd,
                        Media = mediaState.media,
                        MediaAppLabel = mediaState.appLabel,
                        MediaCount = mediaState.count,
                        MediaIndexText = mediaState.indexText,
                        MediaThumbBase64 = mediaState.thumbBase64,
                        MediaCoverColor = mediaState.coverColor,
                        UnreadNotifications = notifCount,
                        DndActive = dnd,
                        WeatherShort = wShort
                    };
                }
                catch { }

                try { await Task.Delay(1000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        public static void RefreshMediaNow()
        {
            var prev = _current;
            var disp = _media.CurrentDisplay;
            _current = new TelemetrySnapshot
            {
                Cpu = prev.Cpu,
                Ram = prev.Ram,
                NetDown = prev.NetDown,
                NetUp = prev.NetUp,
                NetUpConnected = prev.NetUpConnected,
                NetIsWifi = prev.NetIsWifi,
                NetAdapterName = prev.NetAdapterName,
                AudioState = prev.AudioState,
                UpdatePending = prev.UpdatePending,
                Media = disp.media,
                MediaAppLabel = disp.appLabel,
                MediaCount = disp.count,
                MediaIndexText = disp.indexText,
                MediaThumbBase64 = disp.thumbBase64,
                MediaCoverColor = disp.coverColor,
                UnreadNotifications = prev.UnreadNotifications,
                DndActive = prev.DndActive,
                WeatherShort = prev.WeatherShort
            };
        }

        private static (bool connected, bool wifi, string name, double down, double up) ReadNetwork(bool calcSpeed)
        {
            bool connected = false, wifi = false;
            string name = "";
            long rx = 0, tx = 0;
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up ||
                        n.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        n.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;
                    if (!connected) { connected = true; name = n.Name; }
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        wifi = true;
                        name = n.Name;
                    }
                    if (calcSpeed)
                    {
                        var s = n.GetIPStatistics();
                        rx += s.BytesReceived;
                        tx += s.BytesSent;
                    }
                }
            }
            catch { }
            var (down, up) = calcSpeed ? _stats.UpdateNetSample(rx, tx) : (0, 0);
            return (connected, wifi, name, down, up);
        }

        private static bool CheckUpdatePending()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
                return k != null;
            }
            catch { return false; }
        }
    }

    /// <summary>CPU / RAM / network speed.</summary>
    internal class SystemStats
    {
        private long _idle, _kernel, _user;
        private long _rx, _tx;
        private DateTime _netTime;

        public int Cpu()
        {
            if (!Native.GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long di = idle - _idle, dk = kernel - _kernel, du = user - _user;
            _idle = idle; _kernel = kernel; _user = user;
            long total = dk + du;
            return total <= 0 ? 0 : (int)Math.Clamp(100 - di * 100 / total, 0, 100);
        }

        public static int Ram()
        {
            var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
            return Native.GlobalMemoryStatusEx(ref m) ? (int)m.dwMemoryLoad : 0;
        }

        public (double down, double up) UpdateNetSample(long rx, long tx)
        {
            var now = DateTime.Now;
            double sec = (now - _netTime).TotalSeconds;
            (double, double) result = _netTime == default || sec <= 0 ? (0, 0) : ((rx - _rx) / sec, (tx - _tx) / sec);
            _rx = rx; _tx = tx; _netTime = now;
            return (Math.Max(0, result.Item1), Math.Max(0, result.Item2));
        }

        /// <summary>Download / upload in bytes per second.</summary>
        public (double down, double up) Net()
        {
            long rx = 0, tx = 0;
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces()
                             .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                         n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                         n.NetworkInterfaceType != NetworkInterfaceType.Tunnel))
                {
                    var s = n.GetIPStatistics();
                    rx += s.BytesReceived; tx += s.BytesSent;
                }
            }
            catch { }
            return UpdateNetSample(rx, tx);
        }

        public static string Speed(double bps) =>
            bps >= 1 << 20 ? $"{bps / (1 << 20):0.0} {Lang.Get("Unit_Mbps")}" :
            bps >= 1 << 10 ? $"{bps / (1 << 10):0} {Lang.Get("Unit_Kbps")}" : $"{bps:0} {Lang.Get("Unit_Bps")}";
    }

    internal sealed class MediaSourceItem
    {
        public string Key { get; init; }
        public string FamilyKey { get; init; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string AppLabel { get; set; }
        public string ProcessName { get; init; }
        public bool Playing { get; set; }
        public bool IsSmtc { get; init; }
        public bool ViaBridge { get; init; }
        public string ThumbnailBase64 { get; set; } = "";
        public string CoverColorHex { get; set; } = "";
    }

    /// <summary>Whatever is playing (Spotify, browser, YouTube, онлайн-кинотеатры, Яндекс Музыка, Медиаплеер...) via Windows SMTC (+ unelevated bridge) + multi-device Core Audio fallback.</summary>
    internal class MediaWidget
    {
        private sealed class Pend { public bool Want; public DateTime At; }

        private readonly SmtcReader _localSmtc = new();
        private MediaBridgeHost.Client _bridge;
        private readonly object _lock = new();
        private List<MediaSourceItem> _sources = new();
        private readonly Dictionary<string, MediaSourceItem> _heard = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _heardAt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _infoAt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _debounceFirst = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _audioOverPausedAt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Pend> _pends = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _wasPlaying = new(StringComparer.OrdinalIgnoreCase);
        private string _curKey, _userKey;
        private string _lastLogSnap;
        private DateTime _holdUntil = DateTime.MinValue;
        private bool _firstPoll = true;

        private static void LogMedia(string line)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Theme.Folder);
                string path = System.IO.Path.Combine(Theme.Folder, "media.log");
                if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 131072)
                    System.IO.File.WriteAllText(path, "");
                System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}\n");
            }
            catch { }
        }

        private static readonly Regex EdgeMorePagesRx = new(
            @"\s+(?:и\s+ещ[её]\s+\d+\s+стр\.?|and\s+\d+\s+more\s+pages?)\b.*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex EdgeProfileSuffixRx = new(
            @"\s*[—–-]\s*(?:Личный|Работа|Профиль\s*\d*|Personal|Work|Profile\s*\d*|InPrivate|Гость|Guest)\s*[:—–-]\s*Microsoft\s*Edge\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UwpPubHashRx = new(@"_[a-z0-9]{13}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public async Task InitAsync()
        {
            if (!Native.IsSelfElevated())
                await _localSmtc.EnsureManagerAsync().ConfigureAwait(false);
        }

        public void Stop()
        {
            try { _bridge?.Dispose(); } catch { }
            _bridge = null;
        }

        public ((string title, string artist, bool playing)? media, string appLabel, int count, string indexText, string thumbBase64, string coverColor) CurrentDisplay
        {
            get
            {
                lock (_lock)
                {
                    var cur = _sources.FirstOrDefault(x => x.Key == _curKey);
                    if (cur == null) return (null, "", 0, "", "", "");
                    int idx = _sources.IndexOf(cur);
                    return ((cur.Title, cur.Artist, cur.Playing), cur.AppLabel ?? "", _sources.Count, $"{idx + 1}/{_sources.Count}",
                        cur.ThumbnailBase64 ?? "", cur.CoverColorHex ?? "");
                }
            }
        }

        public List<(string key, string title, string app, bool playing, bool active)> GetSources()
        {
            lock (_lock)
            {
                return _sources.Select(s => (s.Key, s.Title, s.AppLabel, s.Playing, s.Key == _curKey)).ToList();
            }
        }

        public void NextSource(int dir = 1)
        {
            lock (_lock)
            {
                if (_sources.Count < 2) return;
                int i = _sources.FindIndex(x => x.Key == _curKey);
                if (i < 0) i = 0;
                var next = _sources[((i + dir) % _sources.Count + _sources.Count) % _sources.Count];
                _userKey = _curKey = next.Key;
                _holdUntil = DateTime.UtcNow.AddSeconds(8);
            }
            TelemetryService.RefreshMediaNow();
        }

        public void SelectSource(string key)
        {
            lock (_lock)
            {
                var found = _sources.FirstOrDefault(x => x.Key == key);
                if (found == null) return;
                _userKey = _curKey = found.Key;
                _holdUntil = DateTime.UtcNow.AddSeconds(8);
            }
            TelemetryService.RefreshMediaNow();
        }

        public async Task<(string title, string artist, bool playing)?> GetAsync()
        {
            var polledAt = DateTime.Now;
            var list = new List<MediaSourceItem>();
            try
            {
                // 1. SMTC: при запуске от админа опрашиваем параллельно не-повышенный мост (Medium Integrity)
                // и локальный SMTC, объединяя сессии без дублей — чтобы видеть и обычные/UWP, и повышенные приложения.
                var smtcCombined = new List<(SmtcSessionDto dto, bool viaBridge)>();
                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (Native.IsSelfElevated())
                {
                    _bridge ??= new MediaBridgeHost.Client();
                    var bridgeTask = _bridge.PollAsync();
                    var localTask = _localSmtc.PollAsync();
                    await Task.WhenAll(bridgeTask, localTask).ConfigureAwait(false);
                    var bridgeList = await bridgeTask.ConfigureAwait(false);
                    var localList = await localTask.ConfigureAwait(false);

                    if (bridgeList != null)
                        foreach (var s in bridgeList)
                            if (seenKeys.Add(s.Key)) smtcCombined.Add((s, true));
                    if (localList != null)
                        foreach (var s in localList)
                            if (seenKeys.Add(s.Key)) smtcCombined.Add((s, false));
                }
                else
                {
                    var localList = await _localSmtc.PollAsync().ConfigureAwait(false);
                    if (localList != null)
                        foreach (var s in localList)
                            if (seenKeys.Add(s.Key)) smtcCombined.Add((s, false));
                }

                foreach (var (s, viaBridge) in smtcCombined)
                {
                    var id = ResolveAppIdentity(s.Aumid);
                    string title = s.Title?.Trim() ?? "";
                    string artist = s.Artist?.Trim() ?? "";
                    string appLabel = id.appLabel;

                    if (string.IsNullOrWhiteSpace(title))
                    {
                        var resolved = ResolveWindowTitle(0, id.exeHints, appLabel);
                        title = resolved.title;
                        if (!string.IsNullOrWhiteSpace(resolved.app)) appLabel = resolved.app;
                    }
                    if (string.IsNullOrWhiteSpace(title))
                        title = appLabel;

                    if (string.IsNullOrWhiteSpace(artist) &&
                        !string.Equals(title, appLabel, StringComparison.OrdinalIgnoreCase))
                    {
                        artist = appLabel;
                    }

                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        list.Add(new MediaSourceItem
                        {
                            Key = s.Key,
                            FamilyKey = id.familyKey,
                            Title = title,
                            Artist = artist,
                            AppLabel = appLabel,
                            ProcessName = id.exeHints.FirstOrDefault() ?? "",
                            Playing = s.Playing,
                            IsSmtc = true,
                            ViaBridge = viaBridge,
                            ThumbnailBase64 = s.ThumbnailBase64 ?? "",
                            CoverColorHex = s.CoverColorHex ?? ""
                        });
                    }
                }

                // 2. Источники без SMTC (Яндекс Браузер, онлайн-кинотеатры, вкладки без SMTC,
                // Яндекс Музыка / Медиаплеер / AIMP / VLC и др.): фиксируем по звуку через Core Audio (как в Island).
                var now = DateTime.UtcNow;
                var activeAudio = AudioMixerService.GetActiveAudioMediaSessions();
                var activeFamiliesThisTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var ap in activeAudio)
                {
                    var id = ResolveAppIdentity(ap.ProcessName, ap.ExecutablePath, ap.SessionId);
                    if (ap.IsAudible) activeFamiliesThisTick.Add(id.familyKey);

                    // Для паузного выделенного плеера (без реального звука сейчас):
                    // если у него уже есть любая SMTC-сессия (играет или на паузе), SMTC её полностью покрывает.
                    if (!ap.IsAudible)
                    {
                        if (!ap.IsDedicatedPlayer) continue;
                        bool hasAnySmtc = list.Any(x => x.IsSmtc &&
                            string.Equals(x.FamilyKey, id.familyKey, StringComparison.OrdinalIgnoreCase));
                        if (hasAnySmtc) continue;

                        string pkey = "s:" + id.familyKey;
                        if (!_heard.ContainsKey(pkey))
                        {
                            var resolvedP = ResolveWindowTitle(ap.Pid, id.exeHints, id.appLabel, ap.ProcessName);
                            string rTitle = resolvedP.title;
                            string rApp = !string.IsNullOrWhiteSpace(resolvedP.app) ? resolvedP.app : id.appLabel;
                            string rArtist = string.Equals(rTitle, rApp, StringComparison.OrdinalIgnoreCase) ? "" : rApp;
                            _heard[pkey] = new MediaSourceItem
                            {
                                Key = pkey,
                                FamilyKey = id.familyKey,
                                Title = rTitle,
                                Artist = rArtist,
                                AppLabel = rApp,
                                ProcessName = ap.ProcessName,
                                Playing = false,
                                IsSmtc = false
                            };
                            _heardAt[pkey] = now.AddSeconds(-5);
                            _infoAt[pkey] = now;
                        }
                        else if ((now - _heardAt[pkey]).TotalSeconds > 30)
                        {
                            _heardAt[pkey] = now.AddSeconds(-5);
                        }
                        continue;
                    }

                    // Если у этого приложения уже есть ИГРАЮЩАЯ SMTC-сессия — Core Audio не дублируем.
                    bool hasPlayingSmtc = list.Any(x => x.IsSmtc && x.Playing &&
                        string.Equals(x.FamilyKey, id.familyKey, StringComparison.OrdinalIgnoreCase));
                    if (hasPlayingSmtc) continue;

                    // Если у приложения есть ПАУЗНАЯ SMTC-сессия (напр. Edge/Chrome только что поставили на паузу,
                    // и 0.2 с доигрывает хвост аудио-буфера) — ждём 1.5 с непрерывного звука, чтобы не плодить
                    // ложный дубликат s:msedge. Для браузеров БЕЗ SMTC (Яндекс Браузер) задержки нет (как в Island).
                    bool hasPausedSmtc = list.Any(x => x.IsSmtc &&
                        string.Equals(x.FamilyKey, id.familyKey, StringComparison.OrdinalIgnoreCase));
                    if (hasPausedSmtc)
                    {
                        if (!_audioOverPausedAt.TryGetValue(id.familyKey, out var overFirst))
                        {
                            _audioOverPausedAt[id.familyKey] = now;
                            continue;
                        }
                        if ((now - overFirst).TotalSeconds < 1.5)
                            continue;
                    }

                    // Для мессенджеров (Telegram) отсекаем короткий 0.2с звук уведомления.
                    if (ap.RequiresDebounce)
                    {
                        if (!_debounceFirst.TryGetValue(id.familyKey, out var firstSeen))
                        {
                            _debounceFirst[id.familyKey] = now;
                            continue;
                        }
                        if ((now - firstSeen).TotalSeconds < 1.2)
                            continue;
                    }

                    // Как в Island: сразу фиксируем звучащий браузер/плеер без искусственных задержек.
                    string skey = "s:" + id.familyKey;
                    if (_heard.TryGetValue(skey, out var existingHeard) &&
                        _infoAt.TryGetValue(skey, out var lastInfo) &&
                        (now - lastInfo).TotalSeconds < 3)
                    {
                        _heardAt[skey] = now;
                        continue;
                    }

                    _infoAt[skey] = now;
                    var resolved = ResolveWindowTitle(ap.Pid, id.exeHints, id.appLabel, ap.ProcessName);
                    string resolvedTitle = resolved.title;
                    string resolvedApp = !string.IsNullOrWhiteSpace(resolved.app) ? resolved.app : id.appLabel;
                    string resolvedArtist = string.Equals(resolvedTitle, resolvedApp, StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : resolvedApp;

                    _heard[skey] = new MediaSourceItem
                    {
                        Key = skey,
                        FamilyKey = id.familyKey,
                        Title = resolvedTitle,
                        Artist = resolvedArtist,
                        AppLabel = resolvedApp,
                        ProcessName = ap.ProcessName,
                        IsSmtc = false
                    };
                    _heardAt[skey] = now;
                }

                // Сбрасываем таймеры дебаунса для незвучащих семейств
                foreach (var k in _debounceFirst.Keys.ToList())
                    if (!activeFamiliesThisTick.Contains(k)) _debounceFirst.Remove(k);
                foreach (var k in _audioOverPausedAt.Keys.ToList())
                    if (!activeFamiliesThisTick.Contains(k)) _audioOverPausedAt.Remove(k);

                // Очистка и добавление услышанных Core Audio источников (как в Island: держим до 600 с, пока процесс жив)
                HashSet<string> presentAudioProcs = _heard.Count > 0 ? AudioMixerService.GetPresentAudioProcessNames() : null;
                foreach (var k in _heard.Keys.ToList())
                {
                    var item = _heard[k];
                    double age = (now - _heardAt[k]).TotalSeconds;
                    bool coveredByPlayingSmtc = list.Any(x => x.IsSmtc && x.Playing &&
                        string.Equals(x.FamilyKey, item.FamilyKey, StringComparison.OrdinalIgnoreCase));
                    // Если звук Core Audio затих (>= 4 с), а у того же приложения всё ещё есть SMTC-сессия —
                    // убираем временный Core Audio fallback, чтобы не держать две паузные карточки одного браузера.
                    // Для браузеров без SMTC (Яндекс Браузер) это условие false — карточка живёт 600 с, как в Island.
                    bool coveredBySmtcAfterSilence = age >= 4.0 && list.Any(x => x.IsSmtc &&
                        string.Equals(x.FamilyKey, item.FamilyKey, StringComparison.OrdinalIgnoreCase));
                    // Тот же ролик уже есть как настоящая SMTC-сессия (семейства не совпали, напр. Firefox
                    // с нестандартным хэш-AUMID) — карточка «по звуку» не нужна: ею нельзя точно управлять.
                    bool coveredBySmtcTitle = list.Any(x => x.IsSmtc && SmtcReader.TitlesMatch(x.Title, item.Title));
                    bool appExited = age > 4.0 &&
                        (presentAudioProcs == null || !presentAudioProcs.Contains(item.ProcessName)) &&
                        !IsProcessAliveByName(item.ProcessName);

                    if (age > 600 || coveredByPlayingSmtc || coveredBySmtcAfterSilence || coveredBySmtcTitle || appExited)
                    {
                        _heard.Remove(k);
                        _heardAt.Remove(k);
                        _infoAt.Remove(k);
                        continue;
                    }

                    item.Playing = age < 3.0;
                    list.Add(item);
                }
            }
            catch { }

            lock (_lock)
            {
                foreach (var src in list)
                {
                    if (!_pends.TryGetValue(src.Key, out var p)) continue;
                    if ((polledAt > p.At.AddMilliseconds(250) && src.Playing == p.Want) || (DateTime.Now - p.At).TotalSeconds > 5)
                        _pends.Remove(src.Key);
                    else
                        src.Playing = p.Want;
                }

                _sources = list;
                var started = list.FirstOrDefault(x => x.Playing && !_wasPlaying.Contains(x.Key) && x.Key != _curKey && !_pends.ContainsKey(x.Key));
                _wasPlaying = new HashSet<string>(list.Where(x => x.Playing).Select(x => x.Key), StringComparer.OrdinalIgnoreCase);

                if (_userKey != null && !list.Any(x => x.Key == _userKey)) _userKey = null;

                var anyPlaying = list.FirstOrDefault(x => x.Playing);
                MediaSourceItem cur;
                if (started != null && !_firstPoll && DateTime.UtcNow > _holdUntil)
                {
                    cur = started;
                    _userKey = null;
                }
                else if (_userKey != null)
                {
                    cur = list.FirstOrDefault(x => x.Key == _userKey);
                }
                else
                {
                    var curExisting = list.FirstOrDefault(x => x.Key == _curKey);
                    if (curExisting != null && (curExisting.Playing || anyPlaying == null || DateTime.UtcNow <= _holdUntil))
                        cur = curExisting;
                    else
                        cur = anyPlaying ?? curExisting ?? list.FirstOrDefault();
                }

                _curKey = cur?.Key;
                _firstPoll = false;

                string snapLog = $"elev={Native.IsSelfElevated()} cnt={list.Count} cur={_curKey ?? "none"} | " +
                    string.Join(" ; ", list.Select(x => $"{x.Key}[{(x.IsSmtc ? (x.ViaBridge ? "B" : "L") : "A")}:{(x.Playing ? "P" : "S")}]='{x.Title}'"));
                if (snapLog != _lastLogSnap)
                {
                    _lastLogSnap = snapLog;
                    LogMedia(snapLog);
                }

                return cur != null ? (cur.Title, cur.Artist, cur.Playing) : null;
            }
        }

        private static bool IsProcessAliveByName(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            string n = processName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
            try
            {
                var procs = Process.GetProcessesByName(n);
                bool alive = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                return alive;
            }
            catch { return true; }
        }

        /// <summary>
        /// Приводит любой AUMID / имя процесса / путь к единому семейству (для дедупликации SMTC + Core Audio),
        /// читаемому названию приложения и списку имён .exe для поиска окна.
        /// </summary>
        private static (string familyKey, string appLabel, string[] exeHints) ResolveAppIdentity(
            string rawId, string exePath = null, string sessionId = null)
        {
            string s = (rawId ?? "").Trim();
            string low = s.ToLowerInvariant();
            string combined = (s + "|" + (exePath ?? "") + "|" + (sessionId ?? "")).ToLowerInvariant();

            // Если пришёл путь вроде {GUID}\VideoLAN\VLC\vlc.exe — берём имя файла
            if (s.Contains('\\') || s.Contains('/'))
            {
                try
                {
                    string file = System.IO.Path.GetFileNameWithoutExtension(s);
                    if (!string.IsNullOrWhiteSpace(file))
                    {
                        s = file;
                        low = s.ToLowerInvariant();
                    }
                }
                catch { }
            }

            // Яндекс Музыка (UWP Store A025C540.Yandex.Music / Y.Music.exe / Electron Яндекс Музыка / ЯндексМузыка / Yandex Music / ru.yandex.desktop.music)
            bool isYandex = combined.Contains("yandex") || combined.Contains("яндекс");
            bool isMusic = combined.Contains("music") || combined.Contains("музык");
            if ((isYandex && isMusic) || combined.Contains("desktop.music") || combined.Contains("y.music"))
            {
                return ("yandex_music", "Яндекс Музыка", new[] { "яндекс музыка", "яндексмузыка", "yandexmusic", "yandex music", "y.music" });
            }

            // Яндекс Браузер (никогда не перехватывает Яндекс Музыку)
            if (low == "browser" || low == "browser.exe" || combined.Contains("yandexbrowser") || (isYandex && !isMusic))
            {
                return ("yandex_browser", "Яндекс Браузер", new[] { "browser", "yandex" });
            }

            // Microsoft Edge (включая PWA MSEdge._crx_...)
            if (low.StartsWith("msedge") || low == "edge" || low == "edge.exe" || combined.Contains("\\msedge.exe"))
            {
                string label = low.Contains("_crx_") ? "Edge (Веб-приложение)" : "Microsoft Edge";
                return ("msedge", label, new[] { "msedge" });
            }

            // Google Chrome (включая PWA Chrome._crx_...)
            if (low == "chrome" || low == "chrome.exe" || low.StartsWith("chrome.") || low.StartsWith("google.chrome") || combined.Contains("\\chrome.exe"))
            {
                string label = low.Contains("_crx_") ? "Chrome (Веб-приложение)" : "Google Chrome";
                return ("chrome", label, new[] { "chrome" });
            }

            // Mozilla Firefox (включая стандартные хэш-AUMID Firefox в Windows)
            if (low.Contains("firefox") ||
                low == "308046b0af4a39cb" || low == "e7cf176e110c211b" ||
                low == "6f193ccc56814779" || low == "3b5b5a29237c4f82" || low == "7d1b797822c42e4c")
            {
                return ("firefox", "Firefox", new[] { "firefox" });
            }

            // Opera / Opera GX
            if (low.Contains("opera"))
            {
                bool gx = low.Contains("gx") || combined.Contains("opera gx");
                return ("opera", gx ? "Opera GX" : "Opera", new[] { "opera", "opera_gx" });
            }

            // Другие популярные браузеры
            if (low.Contains("brave")) return ("brave", "Brave", new[] { "brave" });
            if (low.Contains("vivaldi")) return ("vivaldi", "Vivaldi", new[] { "vivaldi" });
            if (low == "arc" || low.StartsWith("arc.") || low.StartsWith("thebrowsercompany")) return ("arc", "Arc", new[] { "arc" });
            if (low == "zen" || low.StartsWith("zen.")) return ("zen", "Zen Browser", new[] { "zen" });
            if (low.Contains("waterfox")) return ("waterfox", "Waterfox", new[] { "waterfox" });
            if (low.Contains("librewolf")) return ("librewolf", "LibreWolf", new[] { "librewolf" });
            if (low.Contains("floorp")) return ("floorp", "Floorp", new[] { "floorp" });
            if (low.Contains("thorium")) return ("thorium", "Thorium", new[] { "thorium" });
            if (low.Contains("chromium")) return ("chromium", "Chromium", new[] { "chromium" });

            // Windows Медиаплеер (современный Microsoft.ZuneMusic / Microsoft.Media.Player и классический wmplayer)
            if (combined.Contains("zunemusic") || combined.Contains("microsoft.media.player") ||
                low == "wmplayer" || low == "wmplayer.exe" || low.Contains("mediaplayer"))
            {
                return ("windows_media_player", "Медиаплеер", new[] { "microsoft.media.player", "wmplayer" });
            }

            // Кино и ТВ (Windows)
            if (combined.Contains("zunevideo") || low.Contains("video.ui"))
                return ("movies_tv", "Кино и ТВ", new[] { "video.ui" });

            // Популярные музыкальные и видеоплееры
            if (low.Contains("spotify")) return ("spotify", "Spotify", new[] { "spotify" });
            if (low.Contains("applemusic")) return ("apple_music", "Apple Music", new[] { "applemusic" });
            if (low.Contains("itunes")) return ("itunes", "iTunes", new[] { "itunes" });
            if (low.Contains("telegram")) return ("telegram", "Telegram", new[] { "telegram" });
            if (low == "vlc" || low == "vlc.exe" || combined.Contains("\\vlc.exe")) return ("vlc", "VLC", new[] { "vlc" });
            if (low.Contains("aimp")) return ("aimp", "AIMP", new[] { "aimp" });
            if (low.Contains("foobar")) return ("foobar2000", "foobar2000", new[] { "foobar2000", "foobar" });
            if (low.Contains("potplayer")) return ("potplayer", "PotPlayer", new[] { "potplayermini64", "potplayermini", "potplayer" });
            if (low.Contains("mpc-hc")) return ("mpc_hc", "MPC-HC", new[] { "mpc-hc64", "mpc-hc" });
            if (low.Contains("mpc-be")) return ("mpc_be", "MPC-BE", new[] { "mpc-be64", "mpc-be" });
            if (low == "mpv" || low == "mpv.exe" || low == "mpvnet") return ("mpv", "mpv", new[] { "mpv", "mpvnet" });
            if (low.Contains("musicbee")) return ("musicbee", "MusicBee", new[] { "musicbee" });
            if (low.Contains("winamp")) return ("winamp", "Winamp", new[] { "winamp" });
            if (low.Contains("cider")) return ("cider", "Cider", new[] { "cider" });
            if (low.Contains("tidal")) return ("tidal", "TIDAL", new[] { "tidal" });
            if (low.Contains("deezer")) return ("deezer", "Deezer", new[] { "deezer" });
            if (low.Contains("soundcloud")) return ("soundcloud", "SoundCloud", new[] { "soundcloud" });
            if (low.Contains("vkmusic") || low == "vk") return ("vk_music", "VK Музыка", new[] { "vkmusic", "vk" });
            if (low.Contains("zvuk") || low.Contains("звук")) return ("zvuk", "Звук", new[] { "zvuk" });
            if (low.Contains("kodi")) return ("kodi", "Kodi", new[] { "kodi" });
            if (low.Contains("plex")) return ("plex", "Plex", new[] { "plexamp", "plex" });
            if (low.Contains("jellyfin")) return ("jellyfin", "Jellyfin", new[] { "jellyfin" });
            if (low.Contains("stremio")) return ("stremio", "Stremio", new[] { "stremio" });

            // Универсальная очистка неизвестного AUMID / имени процесса
            string clean = s.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
            if (clean.Contains('!')) clean = clean[..clean.IndexOf('!')];
            clean = UwpPubHashRx.Replace(clean, "").Trim();
            string fam = clean.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(fam)) fam = "media";

            string pretty = clean;
            int lastDot = pretty.LastIndexOf('.');
            if (lastDot > 0 && lastDot + 2 < pretty.Length)
                pretty = pretty[(lastDot + 1)..];
            pretty = string.IsNullOrWhiteSpace(pretty)
                ? "Медиа"
                : (char.IsLower(pretty[0]) ? char.ToUpper(pretty[0]) + pretty[1..] : pretty);

            return (fam, pretty, new[] { clean });
        }

        /// <summary>
        /// Потокобезопасный поиск заголовка окна процесса/UWP-приложения через Win32 EnumWindows
        /// с fallback на Process.GetProcessesByName (как в Island) для браузеров и свёрнутых плееров.
        /// </summary>
        private static (string title, string app) ResolveWindowTitle(int preferredPid, string[] exeHints, string fallbackApp, string exactProcessName = null)
        {
            string bestTitle = "";
            string bestApp = fallbackApp;
            int bestScore = int.MinValue;

            try
            {
                var hints = (exeHints ?? Array.Empty<string>())
                    .Where(h => !string.IsNullOrWhiteSpace(h))
                    .Select(h => h.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim())
                    .ToArray();

                for (int pass = 0; pass < 2; pass++)
                {
                    bool requireVisible = pass == 0;
                    int zOrderIndex = 0;
                    Native.EnumWindows((hwnd, _) =>
                    {
                        bool visible = Native.IsWindowVisible(hwnd);
                        if (requireVisible && !visible) return true;
                        int len = Native.GetWindowTextLength(hwnd);
                        if (len <= 0) return true;

                        uint winPid = Native.GetRealWindowProcessId(hwnd, out string path);
                        string exe = !string.IsNullOrEmpty(path)
                            ? System.IO.Path.GetFileNameWithoutExtension(path)
                            : "";
                        if (string.IsNullOrWhiteSpace(exe)) return true; // никогда не матчим пустой exe

                        bool pidMatch = preferredPid != 0 && winPid == (uint)preferredPid;
                        bool nameMatch = !string.IsNullOrWhiteSpace(exactProcessName) &&
                            exe.Equals(exactProcessName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
                        if (!nameMatch)
                        {
                            foreach (var h in hints)
                            {
                                if (exe.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                                    (h.Length >= 4 && exe.Contains(h, StringComparison.OrdinalIgnoreCase)) ||
                                    (exe.Length >= 4 && h.Contains(exe, StringComparison.OrdinalIgnoreCase)))
                                {
                                    nameMatch = true;
                                    break;
                                }
                            }
                        }
                        if (!pidMatch && !nameMatch) return true;

                        string rawTitle = Native.GetTitle(hwnd);
                        if (string.IsNullOrWhiteSpace(rawTitle)) return true;

                        string clean = CleanTabTitle(rawTitle, out string detectedApp);
                        if (string.IsNullOrWhiteSpace(clean)) return true;

                        int score = 1000 - zOrderIndex * 2;
                        zOrderIndex++;
                        if (pidMatch) score += 200;
                        if (visible && !Native.IsCloaked(hwnd)) score += 100;
                        if (LooksLikeMediaTitle(clean)) score += 300;
                        if (LooksLikeBlankBrowserTab(clean)) score -= 400;

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestTitle = clean;
                            if (!string.IsNullOrEmpty(detectedApp)) bestApp = detectedApp;
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (!string.IsNullOrWhiteSpace(bestTitle)) break;
                }

                // Fallback точно как в Island: Process.GetProcessesByName(...).MainWindowTitle
                if (string.IsNullOrWhiteSpace(bestTitle))
                {
                    var probeNames = new List<string>();
                    if (!string.IsNullOrWhiteSpace(exactProcessName)) probeNames.Add(exactProcessName);
                    probeNames.AddRange(hints);
                    foreach (var pn in probeNames.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        string cleanPn = pn.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
                        Process[] procs = null;
                        try { procs = Process.GetProcessesByName(cleanPn); } catch { }
                        if (procs == null) continue;
                        try
                        {
                            foreach (var p in procs)
                            {
                                if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle))
                                    continue;
                                string clean = CleanTabTitle(p.MainWindowTitle, out string detectedApp);
                                if (!string.IsNullOrWhiteSpace(clean))
                                {
                                    bestTitle = clean;
                                    if (!string.IsNullOrEmpty(detectedApp)) bestApp = detectedApp;
                                    break;
                                }
                            }
                        }
                        finally { foreach (var p in procs) p.Dispose(); }
                        if (!string.IsNullOrWhiteSpace(bestTitle)) break;
                    }
                }
            }
            catch { }

            return (string.IsNullOrWhiteSpace(bestTitle) ? fallbackApp : bestTitle, bestApp);
        }

        private static bool LooksLikeMediaTitle(string title)
        {
            string t = title.ToLowerInvariant();
            string[] cues =
            {
                "youtube", "музыка", "music", "кинопоиск", "twitch", "rutube", "vk видео", "vk video",
                "soundcloud", "spotify", "яндекс музыка", "смотреть", "серия", "сезон", "фильм",
                "онлайн", "аудио", "радио", "radio", "подкаст", "podcast", "▶", "🔊", "♫", "♪"
            };
            foreach (var c in cues)
                if (t.Contains(c)) return true;
            return false;
        }

        private static bool LooksLikeBlankBrowserTab(string title)
        {
            string t = title.Trim().ToLowerInvariant();
            return t is "новая вкладка" or "new tab" or "настройки" or "settings" or "расширения" or "extensions" or "загрузки" or "downloads";
        }

        private static string CleanTabTitle(string raw, out string detectedApp)
        {
            detectedApp = null;
            if (string.IsNullOrWhiteSpace(raw)) return "";

            // Убираем невидимые символы (Edge вставляет zero-width space \u200B в "Microsoft​ Edge")
            string s = raw.Replace("\u200B", "").Replace("\uFEFF", "").Trim();

            // Сначала проверяем профильный суффикс Microsoft Edge ("— Личный: Microsoft Edge" и др.)
            var mEdge = EdgeProfileSuffixRx.Match(s);
            if (mEdge.Success && mEdge.Index > 0)
            {
                detectedApp = "Microsoft Edge";
                s = s[..mEdge.Index].Trim();
            }

            string[] suffixes =
            {
                " — Яндекс Браузер", " - Яндекс Браузер", " – Яндекс Браузер", " — Yandex Browser", " - Yandex Browser",
                " - Google Chrome", " — Google Chrome", " – Google Chrome",
                " - Microsoft Edge", " — Microsoft Edge", " – Microsoft Edge",
                " — Mozilla Firefox", " - Mozilla Firefox", " – Mozilla Firefox",
                " - Opera GX", " — Opera GX", " - Opera", " — Opera",
                " - Brave", " — Brave", " - Vivaldi", " — Vivaldi", " - Zen Browser", " — Zen Browser",
                " - VLC media player", " - Медиаплеер VLC", " - PotPlayer", " - AIMP", " - foobar2000",
                " - MPC-HC", " - MPC-BE", " — Яндекс Музыка", " - Яндекс Музыка", " - Медиаплеер"
            };
            foreach (var suf in suffixes)
            {
                int i = s.IndexOf(suf, StringComparison.OrdinalIgnoreCase);
                if (i > 0)
                {
                    if (detectedApp == null)
                    {
                        string app = suf.TrimStart(' ', '-', '–', '—').Trim();
                        detectedApp = app switch
                        {
                            "VLC media player" or "Медиаплеер VLC" => "VLC",
                            "Mozilla Firefox" => "Firefox",
                            "Yandex Browser" => "Яндекс Браузер",
                            _ => app
                        };
                    }
                    s = s[..i].Trim();
                    break;
                }
            }

            // Убираем Edge-хвост "и ещё 5 стр." / "and 5 more pages"
            s = EdgeMorePagesRx.Replace(s, "").Trim();
            return s;
        }

        private async Task<bool> SendSmtcControlAsync(MediaSourceItem cur, string action)
        {
            if (cur == null || !cur.IsSmtc) return false;
            try
            {
                // При запуске от администратора управляем через не-повышенный мост, даже если сессию
                // нашёл локальный опрос: повышенный процесс может видеть сессию, но не управлять ею.
                if (_bridge != null && (cur.ViaBridge || Native.IsSelfElevated()))
                {
                    if (await _bridge.ControlAsync(cur.Key, action, cur.Title).ConfigureAwait(false))
                        return true;
                }
                return await _localSmtc.ControlAsync(cur.Key, action, cur.Title).ConfigureAwait(false);
            }
            catch { return false; }
        }

        /// <summary>SMTC-сессия, которая на самом деле играет то же, что и источник «по звуку» (то же название или то же приложение).</summary>
        private MediaSourceItem FindSmtcTwin(MediaSourceItem cur)
        {
            if (cur == null || cur.IsSmtc) return null;
            lock (_lock)
            {
                return _sources.FirstOrDefault(x => x.IsSmtc && SmtcReader.TitlesMatch(x.Title, cur.Title))
                    ?? _sources.FirstOrDefault(x => x.IsSmtc &&
                        string.Equals(x.FamilyKey, cur.FamilyKey, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// Команда для источника без SMTC (вкладка/плеер, найденный только по звуку).
        /// Глобальную медиа-клавишу Windows всегда отдаёт текущей SMTC-сессии. Если в системе есть ЛЮБАЯ
        /// SMTC-сессия другого приложения (Яндекс Музыка и т.п.), клавиша поставит на паузу её, а не выбранный
        /// источник. Поэтому в этом случае шлём WM_APPCOMMAND прямо в окна нужного процесса,
        /// а клавишу — только когда перехватить её больше некому.
        /// </summary>
        private static readonly HashSet<string> BrowserFamilies = new(StringComparer.OrdinalIgnoreCase)
        {
            "yandex_browser", "chrome", "msedge", "opera", "brave", "vivaldi", "arc", "zen",
            "firefox", "waterfox", "librewolf", "floorp", "thorium", "chromium"
        };

        private static string ForegroundProcessName(IntPtr fg)
        {
            if (fg == IntPtr.Zero) return "none";
            try
            {
                Native.GetRealWindowProcessId(fg, out string path);
                return string.IsNullOrEmpty(path) ? "?" : System.IO.Path.GetFileNameWithoutExtension(path);
            }
            catch { return "?"; }
        }

        /// <summary>Окно процесса источника, в котором открыто то, что показано в плеере (по названию вкладки).</summary>
        private static IntPtr FindSourceWindow(MediaSourceItem cur)
        {
            string target = (cur?.ProcessName ?? "").Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
            if (target.Length == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero;
            int bestScore = int.MinValue, z = 0;
            Native.EnumWindows((h, _) =>
            {
                if (!Native.IsWindowVisible(h) || Native.GetWindowTextLength(h) <= 0) return true;
                Native.GetRealWindowProcessId(h, out string path);
                if (string.IsNullOrEmpty(path) ||
                    !string.Equals(System.IO.Path.GetFileNameWithoutExtension(path), target, StringComparison.OrdinalIgnoreCase))
                    return true;
                string clean = CleanTabTitle(Native.GetTitle(h), out string _);
                int score = -z++;
                if (SmtcReader.TitlesMatch(clean, cur.Title)) score += 1000;
                if (!Native.IsIconic(h)) score += 10;
                if (score > bestScore) { bestScore = score; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        private static bool IsOwnWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(h, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        /// <summary>
        /// Команда для источника без SMTC (вкладка/плеер, найденный только по звуку).
        /// Как в Island: медиа-клавиша (keybd_event). Браузер без SMTC (Яндекс Браузер) принимает её только
        /// как обычное нажатие в своём активном окне — в Island это так, потому что Island никогда
        /// не забирает фокус. Поэтому, если в момент клика активно не окно браузера с этой вкладкой,
        /// на долю секунды делаем его активным, жмём клавишу и возвращаем фокус обратно.
        /// Так клавиша не уходит в чужой SMTC-плеер (Яндекс Музыку).
        /// </summary>
        private async Task<string> SendNonSmtcCommand(MediaSourceItem cur, byte vk, int appCommand)
        {
            IntPtr fg = Native.GetForegroundWindow();
            string fgName = ForegroundProcessName(fg);

            if (cur != null && BrowserFamilies.Contains(cur.FamilyKey ?? ""))
            {
                IntPtr wnd = FindSourceWindow(cur);
                if (wnd != IntPtr.Zero)
                {
                    if (wnd == fg)
                    {
                        Native.SendMediaKey(vk); // ровно как Island: окно браузера уже активно
                        return $"mediakey-fg fg={fgName}";
                    }

                    bool activated = Native.SetForegroundWindow(wnd);
                    for (int i = 0; i < 15 && Native.GetForegroundWindow() != wnd; i++)
                        await Task.Delay(20).ConfigureAwait(false);
                    bool isFg = Native.GetForegroundWindow() == wnd;

                    Native.SendMediaKey(vk);

                    // Возвращаем фокус туда, где он был (кроме окон самой панели — им фокус не нужен).
                    if (isFg && fg != IntPtr.Zero && !IsOwnWindow(fg) && Native.IsWindowVisible(fg) && !Native.IsIconic(fg))
                    {
                        await Task.Delay(150).ConfigureAwait(false);
                        Native.SetForegroundWindow(fg);
                    }
                    return $"activate+mediakey fg={fgName} setFg={activated} isFg={isFg}";
                }
            }

            bool otherSmtcExists;
            lock (_lock) otherSmtcExists = _sources.Any(x => x.IsSmtc);
            if (!otherSmtcExists)
            {
                Native.SendMediaKey(vk);
                return $"mediakey fg={fgName}";
            }
            bool posted = Native.PostMediaAppCommand(cur?.ProcessName, appCommand);
            return (posted ? "appcommand" : "appcommand-nowindow") + $" fg={fgName}";
        }

        private Task<string> PressMediaKeyAsync(byte vk)
        {
            Native.SendMediaKey(vk);
            return Task.FromResult("mediakey");
        }

        private const int APPCOMMAND_MEDIA_NEXTTRACK = 11, APPCOMMAND_MEDIA_PREVIOUSTRACK = 12, APPCOMMAND_MEDIA_PLAY_PAUSE = 14;

        public async void PlayPause()
        {
            MediaSourceItem cur;
            lock (_lock) cur = _sources.FirstOrDefault(x => x.Key == _curKey);
            if (cur == null) { await PressMediaKeyAsync(0xB3).ConfigureAwait(false); return; }

            bool want = !cur.Playing;

            // Как в Island: сразу применяем ожидаемое состояние в UI (мгновенный отклик кнопки).
            // При постановке на паузу НЕ блокируем _userKey навсегда, чтобы плеер мог переключиться на играющий браузер.
            lock (_lock)
            {
                _pends[cur.Key] = new Pend { Want = want, At = DateTime.Now };
                cur.Playing = want;
                _userKey = want ? cur.Key : null;
                _holdUntil = DateTime.UtcNow.AddSeconds(3);
            }
            TelemetryService.RefreshMediaNow();

            bool ok = false;
            string route = "";
            var target = cur.IsSmtc ? cur : FindSmtcTwin(cur);
            try
            {
                if (target != null)
                {
                    // Как в Island: явная команда Play/Pause конкретной сессии, а не «слепая» медиа-клавиша.
                    ok = await SendSmtcControlAsync(target, want ? "play" : "pause").ConfigureAwait(false);
                    route = target == cur ? "smtc" : "smtc-twin:" + target.Key;
                }
                if (!ok && !cur.IsSmtc)
                {
                    route += (route.Length > 0 ? "+" : "") + await SendNonSmtcCommand(cur, 0xB3, APPCOMMAND_MEDIA_PLAY_PAUSE).ConfigureAwait(false);
                    ok = true;
                }
            }
            catch { route += " exception"; }

            LogMedia($"PlayPause key={cur.Key} smtc={cur.IsSmtc} bridge={cur.ViaBridge} bridgeConnected={_bridge?.Connected == true} route={route} want={(want ? "play" : "pause")} ok={ok}");
        }

        private async Task SkipAsync(string action, byte vk, int appCommand)
        {
            MediaSourceItem cur;
            lock (_lock) cur = _sources.FirstOrDefault(x => x.Key == _curKey);
            if (cur == null) { await PressMediaKeyAsync(vk).ConfigureAwait(false); return; }
            bool ok = false;
            string route = "";
            var target = cur.IsSmtc ? cur : FindSmtcTwin(cur);
            try
            {
                if (target != null)
                {
                    ok = await SendSmtcControlAsync(target, action).ConfigureAwait(false);
                    route = target == cur ? "smtc" : "smtc-twin:" + target.Key;
                }
                if (!ok && !cur.IsSmtc)
                {
                    route += (route.Length > 0 ? "+" : "") + await SendNonSmtcCommand(cur, vk, appCommand).ConfigureAwait(false);
                    ok = true;
                }
            }
            catch { route += " exception"; }
            LogMedia($"{action} key={cur.Key} smtc={cur.IsSmtc} route={route} ok={ok}");
        }

        public async void Next() { try { await SkipAsync("next", 0xB0, APPCOMMAND_MEDIA_NEXTTRACK); } catch { } }

        public async void Previous() { try { await SkipAsync("prev", 0xB1, APPCOMMAND_MEDIA_PREVIOUSTRACK); } catch { } }
    }
}
