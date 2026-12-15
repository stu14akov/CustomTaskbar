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
        public string ThumbnailBase64 { get; set; } = "";
        public string CoverColorHex { get; set; } = "";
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
            public string ThumbTrackSig;
            public string ThumbnailBase64;
            public string CoverColorHex;
            public int ThumbAttempts;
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

                string trackSig = $"{title}\n{artist}\n{album}";
                bool sameThumbTrack = cached != null && string.Equals(cached.ThumbTrackSig, trackSig, StringComparison.Ordinal);
                string thumbB64 = sameThumbTrack ? (cached.ThumbnailBase64 ?? "") : "";
                string coverHex = sameThumbTrack ? (cached.CoverColorHex ?? "") : "";
                int thumbAttempts = sameThumbTrack ? cached.ThumbAttempts : 0;

                if (string.IsNullOrEmpty(thumbB64) && thumbAttempts < 2 && props?.Thumbnail != null)
                {
                    thumbAttempts++;
                    var extracted = await TryExtractThumbAsync(props.Thumbnail).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(extracted.base64))
                    {
                        thumbB64 = extracted.base64;
                        coverHex = extracted.colorHex;
                    }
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
                            ThumbTrackSig = trackSig,
                            ThumbnailBase64 = thumbB64,
                            CoverColorHex = coverHex,
                            ThumbAttempts = thumbAttempts,
                            WasPlaying = playing,
                            At = now
                        };
                    }
                    else
                    {
                        cached.ThumbTrackSig = trackSig;
                        cached.ThumbnailBase64 = thumbB64;
                        cached.CoverColorHex = coverHex;
                        cached.ThumbAttempts = thumbAttempts;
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
                    IsPrevEnabled = ctrls?.IsPreviousEnabled == true,
                    ThumbnailBase64 = thumbB64,
                    CoverColorHex = coverHex
                };
            }
            catch { return null; }
        }

        private static async Task<(string base64, string colorHex)> TryExtractThumbAsync(Windows.Storage.Streams.IRandomAccessStreamReference thumbRef)
        {
            if (thumbRef == null) return ("", "");
            try
            {
                var openTask = thumbRef.OpenReadAsync().AsTask();
                if (await Task.WhenAny(openTask, Task.Delay(800)).ConfigureAwait(false) != openTask)
                    return ("", "");
                using var ras = await openTask.ConfigureAwait(false);
                if (ras == null || ras.Size == 0) return ("", "");

                using var srcStream = ras.AsStreamForRead();
                using var mem = new MemoryStream();
                await srcStream.CopyToAsync(mem).ConfigureAwait(false);
                if (mem.Length == 0 || mem.Length > 8 * 1024 * 1024) return ("", "");
                mem.Position = 0;

                using var orig = System.Drawing.Image.FromStream(mem, useEmbeddedColorManagement: false, validateImageData: true);
                const int size = 72;
                using var thumb = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = System.Drawing.Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                    g.Clear(System.Drawing.Color.Transparent);
                    g.DrawImage(orig, 0, 0, size, size);
                }

                string colorHex = ExtractCoverHex(thumb);
                using var outMs = new MemoryStream();
                thumb.Save(outMs, System.Drawing.Imaging.ImageFormat.Png);
                return (Convert.ToBase64String(outMs.ToArray()), colorHex);
            }
            catch { return ("", ""); }
        }

        private static string ExtractCoverHex(System.Drawing.Bitmap bmp)
        {
            double vr = 0, vg = 0, vb = 0, vw = 0;
            double ar = 0, ag = 0, ab = 0, aw = 0;
            int w = bmp.Width, h = bmp.Height;

            for (int y = 2; y < h - 2; y += 2)
            {
                for (int x = 2; x < w - 2; x += 2)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.A < 128) continue;

                    double r = px.R, g = px.G, b = px.B;
                    double max = Math.Max(r, Math.Max(g, b));
                    double min = Math.Min(r, Math.Min(g, b));
                    double sat = max > 1 ? (max - min) / max : 0;

                    ar += r; ag += g; ab += b; aw += 1;
                    if (sat > 0.25 && max > 32 && min < 235)
                    {
                        double weight = 1.0 + sat * sat * 5.0;
                        vr += r * weight; vg += g * weight; vb += b * weight; vw += weight;
                    }
                }
            }

            if (aw < 1) return "";
            double cr = vw >= 10 ? vr / vw : ar / aw;
            double cg = vw >= 10 ? vg / vw : ag / aw;
            double cb = vw >= 10 ? vb / vw : ab / aw;

            // Переводим в HSL и приводим яркость в диапазон насыщенных читаемых оттенков под белый текст.
            RgbToHsl(cr / 255.0, cg / 255.0, cb / 255.0, out double hue, out double s, out double l);
            if (s < 0.08)
            {
                l = Math.Clamp(l, 0.18, 0.30);
            }
            else
            {
                s = Math.Clamp(s * 1.15, 0.38, 0.88);
                l = Math.Clamp(l, 0.26, 0.44);
            }
            HslToRgb(hue, s, l, out double nr, out double ng, out double nb);
            byte R = (byte)Math.Clamp((int)Math.Round(nr * 255), 0, 255);
            byte G = (byte)Math.Clamp((int)Math.Round(ng * 255), 0, 255);
            byte B = (byte)Math.Clamp((int)Math.Round(nb * 255), 0, 255);
            return $"#E8{R:X2}{G:X2}{B:X2}";
        }

        private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2.0;
            if (Math.Abs(max - min) < 1e-6) { h = 0; s = 0; return; }
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6.0;
        }

        private static void HslToRgb(double h, double s, double l, out double r, out double g, out double b)
        {
            if (s < 1e-6) { r = g = b = l; return; }
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            double p = 2 * l - q;
            static double Hue2Rgb(double p, double q, double t)
            {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
                if (t < 1.0 / 2.0) return q;
                if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
                return p;
            }
            r = Hue2Rgb(p, q, h + 1.0 / 3.0);
            g = Hue2Rgb(p, q, h);
            b = Hue2Rgb(p, q, h - 1.0 / 3.0);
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
            private int _disposed;

            private bool IsConnected => Volatile.Read(ref _disposed) == 0 && _pipe != null && _pipe.IsConnected;

            private void KickoffConnectIfNeeded()
            {
                if (Volatile.Read(ref _disposed) != 0 || IsConnected) return;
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
                    if (Volatile.Read(ref _disposed) != 0) return;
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
                    while (Volatile.Read(ref _disposed) == 0 && DateTime.UtcNow < deadline)
                    {
                        var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                        try
                        {
                            await p.ConnectAsync(400).ConfigureAwait(false);
                            await _ioLock.WaitAsync().ConfigureAwait(false);
                            try
                            {
                                if (Volatile.Read(ref _disposed) != 0)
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
                if (Volatile.Read(ref _disposed) != 0) return null;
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
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                bool locked = false;
                try
                {
                    locked = _ioLock.Wait(500);
                    if (_sw != null && _pipe != null && _pipe.IsConnected)
                        _sw.WriteLine("{\"Cmd\":\"quit\"}");
                }
                catch { }
                finally
                {
                    CleanupPipe();
                    if (locked) try { _ioLock.Release(); } catch { }
                }
            }
        }
    }
}
