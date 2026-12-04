using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace CustomTaskbar
{
    internal sealed class SmtcSessionDto
    {
        public string Key { get; set; } = "";
        public string Aumid { get; set; } = "";
        public int Status { get; set; }
        public bool Playing { get; set; }
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string AlbumTitle { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public bool IsPlayEnabled { get; set; }
        public bool IsPauseEnabled { get; set; }
        public bool IsNextEnabled { get; set; }
        public bool IsPrevEnabled { get; set; }
    }

    /// <summary>
    /// Надёжное чтение и управление сессиями Windows SMTC (таймауты на TryGetMediaPropertiesAsync,
    /// авто-переподключение при сбое COM, кэш метаданных на переходах треков).
    /// Используется напрямую в обычном режиме и внутри не-повышенного --media-bridge при запуске от администратора.
    /// </summary>
    internal sealed class SmtcReader
    {
        private sealed class CachedMeta
        {
            public string Title;
            public string Artist;
            public string Album;
            public string Subtitle;
            public bool WasPlaying;
            public DateTime At;
        }

        private GlobalSystemMediaTransportControlsSessionManager _mgr;
        private DateTime _lastInitFail = DateTime.MinValue;
        private readonly object _lock = new();
        private Dictionary<string, GlobalSystemMediaTransportControlsSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Совпадение названий медиа (без регистра; допускается вхождение одного в другое для длинных строк).</summary>
        internal static bool TitlesMatch(string a, string b)
        {
            a = (a ?? "").Trim();
            b = (b ?? "").Trim();
            if (a.Length == 0 || b.Length == 0) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.Length >= 6 && b.Length >= 6 &&
                (a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }
        private readonly Dictionary<string, CachedMeta> _metaCache = new(StringComparer.OrdinalIgnoreCase);

        public async Task<bool> EnsureManagerAsync()
        {
            if (_mgr != null) return true;
            if ((DateTime.UtcNow - _lastInitFail).TotalSeconds < 4) return false;
            try
            {
                var req = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                if (await Task.WhenAny(req, Task.Delay(2500)).ConfigureAwait(false) == req)
                {
                    _mgr = await req.ConfigureAwait(false);
                    if (_mgr != null) return true;
                }
            }
            catch { }
            _lastInitFail = DateTime.UtcNow;
            return false;
        }

        public async Task<List<SmtcSessionDto>> PollAsync()
        {
            if (!await EnsureManagerAsync().ConfigureAwait(false))
                return null;

            List<GlobalSystemMediaTransportControlsSession> rawSessions;
            try
            {
                rawSessions = _mgr.GetSessions()?.ToList() ?? new List<GlobalSystemMediaTransportControlsSession>();
                var cur = _mgr.GetCurrentSession();
                if (cur != null)
                {
                    string curId = cur.SourceAppUserModelId ?? "";
                    int curStatus = (int)(cur.GetPlaybackInfo()?.PlaybackStatus ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed);
                    bool exists = rawSessions.Any(x =>
                        ReferenceEquals(x, cur) ||
                        (string.Equals(x.SourceAppUserModelId ?? "", curId, StringComparison.OrdinalIgnoreCase) &&
                         (int)(x.GetPlaybackInfo()?.PlaybackStatus ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed) == curStatus));
                    if (!exists) rawSessions.Insert(0, cur);
                }
            }
            catch
            {
                _mgr = null;
                _lastInitFail = DateTime.UtcNow;
                return null;
            }

            var seenApps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var keyed = new List<(string key, string aumid, GlobalSystemMediaTransportControlsSession session)>(rawSessions.Count);
            foreach (var s in rawSessions)
            {
                string aumid = s.SourceAppUserModelId ?? "media";
                seenApps.TryGetValue(aumid, out int dup);
                seenApps[aumid] = dup + 1;
                string key = "w:" + aumid + (dup > 0 ? "#" + dup : "");
                keyed.Add((key, aumid, s));
            }

            var tasks = keyed.Select(item => ReadOneAsync(item.key, item.aumid, item.session)).ToArray();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            var list = new List<SmtcSessionDto>(results.Length);
            var nextMap = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);
            var nextTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var aliveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < results.Length; i++)
            {
                var dto = results[i];
                if (dto == null) continue;
                list.Add(dto);
                nextMap[dto.Key] = keyed[i].session;
                nextTitles[dto.Key] = dto.Title ?? "";
                aliveKeys.Add(dto.Key);
            }

            lock (_lock)
            {
                _sessions = nextMap;
                _titles = nextTitles;
                foreach (var k in _metaCache.Keys.ToList())
                {
                    if (!aliveKeys.Contains(k) && (DateTime.UtcNow - _metaCache[k].At).TotalSeconds > 15)
                        _metaCache.Remove(k);
                }
            }

            return list;
        }

        private async Task<SmtcSessionDto> ReadOneAsync(string key, string aumid, GlobalSystemMediaTransportControlsSession s)
        {
            try
            {
                var pb = s.GetPlaybackInfo();
                if (pb == null || pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed)
                    return null;

                var status = pb.PlaybackStatus;
                GlobalSystemMediaTransportControlsSessionMediaProperties props = null;
                bool propsFailed = false;
                try
                {
                    var propTask = s.TryGetMediaPropertiesAsync().AsTask();
                    if (await Task.WhenAny(propTask, Task.Delay(1200)).ConfigureAwait(false) == propTask)
                        props = await propTask.ConfigureAwait(false);
                    else
                        propsFailed = true;
                }
                catch { propsFailed = true; }

                string title = props?.Title?.Trim() ?? "";
                string artist = props?.Artist?.Trim() ?? "";
                string album = props?.AlbumTitle?.Trim() ?? "";
                string subtitle = props?.Subtitle?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(artist))
                    artist = props?.AlbumArtist?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(title))
                    title = !string.IsNullOrWhiteSpace(subtitle) ? subtitle : album;

                CachedMeta cached = null;
                lock (_lock) _metaCache.TryGetValue(key, out cached);

                var now = DateTime.UtcNow;
                bool canUseCache = cached != null && (now - cached.At).TotalSeconds < 6;
                if (string.IsNullOrWhiteSpace(title) && canUseCache &&
                    (propsFailed || status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing))
                {
                    title = cached.Title ?? "";
                    if (string.IsNullOrWhiteSpace(artist)) artist = cached.Artist ?? "";
                    if (string.IsNullOrWhiteSpace(album)) album = cached.Album ?? "";
                    if (string.IsNullOrWhiteSpace(subtitle)) subtitle = cached.Subtitle ?? "";
                }

                bool playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ||
                               (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing && (cached?.WasPlaying ?? true));

                // Игнорируем только полностью остановленные сессии без метаданных; Opened/Paused/Playing сохраняем как в Island.
                if (!playing &&
                    status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped &&
                    string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
                {
                    return null;
                }

                lock (_lock)
                {
                    if (!string.IsNullOrWhiteSpace(title) || cached == null)
                    {
                        _metaCache[key] = new CachedMeta
                        {
                            Title = title,
                            Artist = artist,
                            Album = album,
                            Subtitle = subtitle,
                            WasPlaying = playing,
                            At = now
                        };
                    }
                    else
                    {
                        cached.WasPlaying = playing;
                    }
                }

                var ctrls = pb.Controls;
                return new SmtcSessionDto
                {
                    Key = key,
                    Aumid = aumid,
                    Status = (int)status,
                    Playing = playing,
                    Title = title,
                    Artist = artist,
                    AlbumTitle = album,
                    Subtitle = subtitle,
                    IsPlayEnabled = ctrls?.IsPlayEnabled == true,
                    IsPauseEnabled = ctrls?.IsPauseEnabled == true,
                    IsNextEnabled = ctrls?.IsNextEnabled == true,
                    IsPrevEnabled = ctrls?.IsPreviousEnabled == true
                };
            }
            catch { return null; }
        }

        /// <summary>
        /// Находит сессию по ключу, сверяя название: несколько вкладок одного браузера имеют одинаковый AUMID
        /// и нумеруются по порядку (w:chrome, w:chrome#1), а порядок может поменяться между опросами.
        /// Раньше при промахе бралась «первая сессия того же приложения» — и пауза уходила, например,
        /// в Яндекс Музыку в соседней вкладке вместо YouTube. Теперь — только сессия с тем же названием,
        /// либо единственная сессия этого приложения.
        /// </summary>
        private GlobalSystemMediaTransportControlsSession FindSession(string key, string title)
        {
            lock (_lock)
            {
                string prefix = key.Contains('#') ? key[..key.IndexOf('#')] : key;
                bool SameApp(string k) =>
                    string.Equals(k, prefix, StringComparison.OrdinalIgnoreCase) ||
                    k.StartsWith(prefix + "#", StringComparison.OrdinalIgnoreCase);

                _sessions.TryGetValue(key, out var byKey);
                _titles.TryGetValue(key, out var keyTitle);

                if (!string.IsNullOrWhiteSpace(title))
                {
                    // Ключ указывает на сессию с другим названием — ищем сессию того же приложения с нужным названием.
                    if (byKey == null || (!string.IsNullOrWhiteSpace(keyTitle) && !TitlesMatch(keyTitle, title)))
                    {
                        var byTitle = _titles.FirstOrDefault(kv => SameApp(kv.Key) && TitlesMatch(kv.Value, title)).Key;
                        if (byTitle != null && _sessions.TryGetValue(byTitle, out var s)) return s;
                    }
                }

                var same = _sessions.Where(kv => SameApp(kv.Key)).Select(kv => kv.Value).ToList();
                if (same.Count == 1) return same[0];

                // У приложения несколько сессий, а под ключом другое название — лучше ничего не делать,
                // чем поставить на паузу чужую вкладку.
                bool keyTitleMismatch = byKey != null && !string.IsNullOrWhiteSpace(title) &&
                    !string.IsNullOrWhiteSpace(keyTitle) && !TitlesMatch(keyTitle, title);
                return keyTitleMismatch ? null : byKey;
            }
        }

        public async Task<bool> ControlAsync(string key, string action, string title = null)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(action)) return false;
            var session = FindSession(key, title);

            if (session == null)
            {
                await PollAsync().ConfigureAwait(false);
                session = FindSession(key, title);
            }
            if (session == null) return false;

            try
            {
                var ctrls = session.GetPlaybackInfo()?.Controls;

                async Task<bool> RunOp(Task<bool> t) =>
                    await Task.WhenAny(t, Task.Delay(1500)).ConfigureAwait(false) == t && await t.ConfigureAwait(false);

                if (action == "play")
                {
                    // Явная команда Play (как в Island), без двойного переключения через Toggle
                    if (ctrls == null || ctrls.IsPlayEnabled)
                        return await RunOp(session.TryPlayAsync().AsTask()).ConfigureAwait(false);
                    return await RunOp(session.TryTogglePlayPauseAsync().AsTask()).ConfigureAwait(false);
                }
                if (action == "pause")
                {
                    if (ctrls == null || ctrls.IsPauseEnabled)
                        return await RunOp(session.TryPauseAsync().AsTask()).ConfigureAwait(false);
                    return await RunOp(session.TryTogglePlayPauseAsync().AsTask()).ConfigureAwait(false);
                }
                if (action == "toggle")
                    return await RunOp(session.TryTogglePlayPauseAsync().AsTask()).ConfigureAwait(false);
                if (action == "next")
                    return await RunOp(session.TrySkipNextAsync().AsTask()).ConfigureAwait(false);
                if (action == "prev")
                    return await RunOp(session.TrySkipPreviousAsync().AsTask()).ConfigureAwait(false);
            }
            catch { }
            return false;
        }
    }

    /// <summary>
    /// Не-повышенный фоновый мост SMTC (--media-bridge &lt;parentPid&gt; &lt;pipeName&gt;):
    /// при запуске панели от имени администратора Windows может скрывать часть пользовательских/UWP SMTC-сессий
    /// (Яндекс Музыка, Медиаплеер, браузеры). Этот лёгкий процесс работает в обычном пользовательском токене
    /// (Medium Integrity) и отдаёт сессии родителю по локальному Named Pipe.
    /// </summary>
    internal static class MediaBridgeHost
    {
        private sealed class BridgeReq
        {
            public string Cmd { get; set; }
            public string Key { get; set; }
            public string Action { get; set; }
            public string Title { get; set; }
        }

        private sealed class BridgeResp
        {
            public bool Ok { get; set; }
            public bool SmtcAvailable { get; set; }
            public List<SmtcSessionDto> Sessions { get; set; }
        }

        private static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using var p = Process.GetProcessById(pid);
                return p != null;
            }
            catch { return false; }
        }

        public static void RunServer(int parentPid, string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) return;
            try { Task.Run(() => RunServerAsync(parentPid, pipeName)).GetAwaiter().GetResult(); }
            catch { }
        }

        private static async Task RunServerAsync(int parentPid, string pipeName)
        {
            using var cts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    if (!IsProcessAlive(parentPid))
                    {
                        cts.Cancel();
                        break;
                    }
                    try { await Task.Delay(2500, cts.Token).ConfigureAwait(false); }
                    catch { break; }
                }
            });

            var reader = new SmtcReader();
            await reader.EnsureManagerAsync().ConfigureAwait(false);

            using var pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                connectCts.CancelAfter(15000);
                try { await pipe.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false); }
                catch { return; }
            }

            using var sr = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var sw = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

            while (!cts.IsCancellationRequested && pipe.IsConnected)
            {
                string line;
                try
                {
                    var readTask = sr.ReadLineAsync(cts.Token).AsTask();
                    line = await readTask.ConfigureAwait(false);
                }
                catch { break; }

                if (line == null) break; // родитель закрыл канал или завершился

                BridgeReq req = null;
                try { req = JsonSerializer.Deserialize<BridgeReq>(line); } catch { }
                if (req == null || string.Equals(req.Cmd, "quit", StringComparison.OrdinalIgnoreCase))
                    break;

                BridgeResp resp;
                if (string.Equals(req.Cmd, "poll", StringComparison.OrdinalIgnoreCase))
                {
                    var sessions = await reader.PollAsync().ConfigureAwait(false);
                    resp = new BridgeResp
                    {
                        Ok = sessions != null,
                        SmtcAvailable = sessions != null,
                        Sessions = sessions
                    };
                }
                else if (string.Equals(req.Cmd, "control", StringComparison.OrdinalIgnoreCase))
                {
                    bool ok = await reader.ControlAsync(req.Key, req.Action, req.Title).ConfigureAwait(false);
                    resp = new BridgeResp { Ok = ok, SmtcAvailable = true };
                }
                else
                {
                    resp = new BridgeResp { Ok = true, SmtcAvailable = true };
                }

                try { await sw.WriteLineAsync(JsonSerializer.Serialize(resp)).ConfigureAwait(false); }
                catch { break; }
            }
        }

        internal sealed class Client : IDisposable
        {
            private readonly SemaphoreSlim _ioLock = new(1, 1);
            private NamedPipeClientStream _pipe;
            private StreamReader _sr;
            private StreamWriter _sw;
            private string _pipeName;
            private DateTime _lastLaunch = DateTime.MinValue;
            private int _consecutiveFails;
            private int _connecting;
            private bool _disposed;

            private bool IsConnected => _pipe != null && _pipe.IsConnected;

            private void KickoffConnectIfNeeded()
            {
                if (_disposed || IsConnected) return;
                double cooldown = _consecutiveFails >= 3 ? 20.0 : 4.0;
                if ((DateTime.UtcNow - _lastLaunch).TotalSeconds < cooldown) return;
                if (Interlocked.CompareExchange(ref _connecting, 1, 0) != 0) return;

                _lastLaunch = DateTime.UtcNow;
                _ = Task.Run(ConnectBackgroundAsync);
            }

            private async Task ConnectBackgroundAsync()
            {
                try
                {
                    if (_disposed) return;
                    string exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                    {
                        _consecutiveFails++;
                        return;
                    }

                    string pipeName = $"CustomTaskbar_Smtc_{Environment.ProcessId}_{Guid.NewGuid():N}";
                    bool launched = Native.LaunchUnelevated(
                        exe,
                        $"--media-bridge {Environment.ProcessId} {pipeName}",
                        Path.GetDirectoryName(exe) ?? "",
                        showCmd: 0 /*SW_HIDE*/);
                    if (!launched)
                    {
                        _consecutiveFails++;
                        return;
                    }

                    var deadline = DateTime.UtcNow.AddSeconds(8);
                    while (!_disposed && DateTime.UtcNow < deadline)
                    {
                        var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                        try
                        {
                            await p.ConnectAsync(400).ConfigureAwait(false);
                            await _ioLock.WaitAsync().ConfigureAwait(false);
                            try
                            {
                                if (_disposed)
                                {
                                    try { p.Dispose(); } catch { }
                                    return;
                                }
                                CleanupPipe();
                                _pipeName = pipeName;
                                _pipe = p;
                                _sr = new StreamReader(_pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                                _sw = new StreamWriter(_pipe, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
                                _consecutiveFails = 0;
                                return;
                            }
                            finally { _ioLock.Release(); }
                        }
                        catch
                        {
                            try { p.Dispose(); } catch { }
                            await Task.Delay(200).ConfigureAwait(false);
                        }
                    }

                    _consecutiveFails++;
                }
                catch { _consecutiveFails++; }
                finally { Interlocked.Exchange(ref _connecting, 0); }
            }

            private async Task<BridgeResp> SendAsync(BridgeReq req, int timeoutMs = 2500)
            {
                if (_disposed) return null;
                if (!IsConnected)
                {
                    KickoffConnectIfNeeded();
                    return null;
                }
                if (!await _ioLock.WaitAsync(timeoutMs).ConfigureAwait(false)) return null;
                try
                {
                    if (!IsConnected)
                    {
                        KickoffConnectIfNeeded();
                        return null;
                    }

                    using var cts = new CancellationTokenSource(timeoutMs);
                    await _sw.WriteLineAsync(JsonSerializer.Serialize(req).AsMemory(), cts.Token).ConfigureAwait(false);
                    string line = await _sr.ReadLineAsync(cts.Token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(line))
                    {
                        CleanupPipe();
                        return null;
                    }
                    return JsonSerializer.Deserialize<BridgeResp>(line);
                }
                catch
                {
                    CleanupPipe();
                    _consecutiveFails++;
                    return null;
                }
                finally
                {
                    _ioLock.Release();
                }
            }

            public async Task<List<SmtcSessionDto>> PollAsync()
            {
                var resp = await SendAsync(new BridgeReq { Cmd = "poll" }, 2500).ConfigureAwait(false);
                return resp != null && resp.SmtcAvailable ? resp.Sessions : null;
            }

            public bool Connected => IsConnected;

            public async Task<bool> ControlAsync(string key, string action, string title = null)
            {
                var resp = await SendAsync(new BridgeReq { Cmd = "control", Key = key, Action = action, Title = title }, 2000).ConfigureAwait(false);
                return resp?.Ok == true;
            }

            private void CleanupPipe()
            {
                try { _sw?.Dispose(); } catch { }
                try { _sr?.Dispose(); } catch { }
                try { _pipe?.Dispose(); } catch { }
                _sw = null;
                _sr = null;
                _pipe = null;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    if (_sw != null && _pipe != null && _pipe.IsConnected)
                        _sw.WriteLine("{\"Cmd\":\"quit\"}");
                }
                catch { }
                CleanupPipe();
                try { _ioLock.Dispose(); } catch { }
            }
        }
    }
}
