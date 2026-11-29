using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Media.Control;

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
        private static int _tickCount;

        public static TelemetrySnapshot Current => _current;
        public static MediaWidget Media => _media;

        public static void SetFullscreenMode(bool active) => _fullscreenActive = active;

        public static void UpdateConfig(Theme t)
        {
            if (t == null) return;
            _wantStats = t.WidgetStats;
            _wantNet = t.WidgetNetSpeed;
            _wantMedia = t.WidgetMedia;
            _wantTray = t.ShowTray;
            _wantNotif = t.ShowNotificationCount && (t.ShowBell || t.ShowClock);
            _wantWeather = t.WidgetWeather || t.CustomClockFlyout;
            _weatherCity = t.WeatherCity ?? "";
            _gameModeThrottle = t.GameModeThrottle;
        }

        public static void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => LoopAsync(token), token);
        }

        public static void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            _cts = null;
        }

        private static async Task LoopAsync(CancellationToken token)
        {
            await _media.InitAsync();
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool gameThrottle = _gameModeThrottle && _fullscreenActive;
                    bool slowTick = (_tickCount++ & 1) == 0;
                    var prev = _current;

                    if (gameThrottle && (_tickCount % 5) != 0)
                    {
                        try { await Task.Delay(1000, token); }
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
                    var media = _wantMedia && !gameThrottle ? await _media.GetAsync() : null;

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
                        Media = media,
                        UnreadNotifications = notifCount,
                        DndActive = dnd,
                        WeatherShort = wShort
                    };
                }
                catch { }

                try { await Task.Delay(1000, token); }
                catch (OperationCanceledException) { break; }
            }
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

    /// <summary>Whatever is playing (Spotify, browser, Яндекс Музыка...) via Windows media controls.</summary>
    internal class MediaWidget
    {
        private GlobalSystemMediaTransportControlsSessionManager _mgr;

        public async Task InitAsync()
        {
            try { _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); } catch { }
        }

        public async Task<(string title, string artist, bool playing)?> GetAsync()
        {
            try
            {
                var s = _mgr?.GetCurrentSession();
                if (s == null) return null;
                var p = await s.TryGetMediaPropertiesAsync();
                var pb = s.GetPlaybackInfo();
                if (string.IsNullOrWhiteSpace(p?.Title)) return null;
                return (p.Title, p.Artist, pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
            }
            catch { return null; }
        }

        public async void PlayPause() { try { await _mgr?.GetCurrentSession()?.TryTogglePlayPauseAsync(); } catch { } }
        public async void Next() { try { await _mgr?.GetCurrentSession()?.TrySkipNextAsync(); } catch { } }
        public async void Previous() { try { await _mgr?.GetCurrentSession()?.TrySkipPreviousAsync(); } catch { } }
    }
}
