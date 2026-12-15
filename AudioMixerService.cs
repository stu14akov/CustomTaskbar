using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CustomTaskbar
{
    internal sealed class AudioDeviceInfo
    {
        public string Id { get; init; }
        public string Name { get; init; }
        public bool IsDefault { get; init; }
    }

    internal sealed class AudioSessionInfo
    {
        public int ProcessId { get; init; }
        public List<int> ProcessIds { get; init; } = new();
        public string Name { get; init; }
        public int Volume { get; set; }
        public bool Muted { get; set; }
        public string SessionId { get; init; }
    }

    /// <summary>
    /// Переключение аудиовыхода и микшер громкости по приложениям (Core Audio COM).
    /// </summary>
    internal static class AudioMixerService
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] private class PolicyConfigClientCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint c);
            [PreserveSig] int GetAt(uint i, out PROPERTYKEY k);
            [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT v);

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(string id, IntPtr fmt);
            [PreserveSig] int GetDeviceFormat(string id, int def, IntPtr fmt);
            [PreserveSig] int ResetDeviceFormat(string id);
            [PreserveSig] int SetDeviceFormat(string id, IntPtr fmt, IntPtr mix);
            [PreserveSig] int GetProcessingPeriod(string id, int def, IntPtr p1, IntPtr p2);
            [PreserveSig] int SetProcessingPeriod(string id, IntPtr p);
            [PreserveSig] int GetShareMode(string id, IntPtr mode);
            [PreserveSig] int SetShareMode(string id, IntPtr mode);
            [PreserveSig] int GetPropertyValue(string id, int b, IntPtr key, IntPtr val);
            [PreserveSig] int SetPropertyValue(string id, int b, IntPtr key, IntPtr val);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr guid, uint flags, out IntPtr ctrl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, uint flags, out IntPtr vol);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl ctrl);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName(string val, ref Guid ctx);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath(string val, ref Guid ctx);
            [PreserveSig] int GetGroupingParam(out Guid p);
            [PreserveSig] int SetGroupingParam(ref Guid p, ref Guid ctx);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr c);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr c);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out uint pid);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private static readonly PROPERTYKEY PkeyFriendlyName = new()
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 14
        };

        private static void Release(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
                try { Marshal.FinalReleaseComObject(obj); } catch { }
        }

        public static List<AudioDeviceInfo> GetOutputDevices()
        {
            var list = new List<AudioDeviceInfo>();
            IMMDeviceEnumerator en = null;
            IMMDevice defDev = null;
            IMMDeviceCollection col = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                string defId = null;
                if (en.GetDefaultAudioEndpoint(0, 1, out defDev) == 0 && defDev != null)
                    defDev.GetId(out defId);

                if (en.EnumAudioEndpoints(0, 1 /*ACTIVE*/, out col) == 0 && col != null)
                {
                    col.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice dev = null;
                        IPropertyStore ps = null;
                        try
                        {
                            if (col.Item(i, out dev) != 0 || dev == null) continue;
                            dev.GetId(out string id);
                            string name = id;
                            if (dev.OpenPropertyStore(0, out ps) == 0 && ps != null)
                            {
                                var k = PkeyFriendlyName;
                                if (ps.GetValue(ref k, out var pv) == 0)
                                {
                                    if (pv.vt == 31 && pv.p != IntPtr.Zero) name = Marshal.PtrToStringUni(pv.p);
                                    PropVariantClear(ref pv);
                                }
                            }
                            list.Add(new AudioDeviceInfo
                            {
                                Id = id,
                                Name = string.IsNullOrWhiteSpace(name) ? "Audio" : name,
                                IsDefault = string.Equals(id, defId, StringComparison.OrdinalIgnoreCase)
                            });
                        }
                        finally { Release(ps); Release(dev); }
                    }
                }
            }
            catch { }
            finally { Release(col); Release(defDev); Release(en); }
            return list;
        }

        public static bool SetDefaultOutputDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            object cfg = null;
            try
            {
                cfg = new PolicyConfigClientCom();
                if (cfg is IPolicyConfig pc)
                {
                    pc.SetDefaultEndpoint(deviceId, 0);
                    pc.SetDefaultEndpoint(deviceId, 1);
                    pc.SetDefaultEndpoint(deviceId, 2);
                    return true;
                }
            }
            catch { }
            finally { Release(cfg); }
            return false;
        }

        public static void SetMasterVolume(int vol0to100, bool? mute = null)
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object raw = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return;
                var iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out raw) == 0 && raw is IAudioEndpointVolumeProxy ep)
                {
                    var ctx = Guid.Empty;
                    ep.SetMasterVolumeLevelScalar(Math.Clamp(vol0to100 / 100f, 0f, 1f), ref ctx);
                    if (mute.HasValue) ep.SetMute(mute.Value, ref ctx);
                }
            }
            catch { }
            finally { Release(raw); Release(dev); Release(en); }
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolumeProxy
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr p);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr p);
            [PreserveSig] int GetChannelCount(out uint c);
            [PreserveSig] int SetMasterVolumeLevel(float l, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float l, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float l);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float l);
            [PreserveSig] int SetChannelVolumeLevel(uint ch, float l, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float l, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint ch, out float l);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float l);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        public static List<AudioSessionInfo> GetAppSessions()
        {
            var result = new List<AudioSessionInfo>();
            var byName = new Dictionary<string, AudioSessionInfo>(StringComparer.OrdinalIgnoreCase);
            var seenPids = new HashSet<int>();
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object rawMgr = null;
            IAudioSessionEnumerator sessEnum = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return result;
                var iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out rawMgr) != 0 || rawMgr is not IAudioSessionManager2 mgr)
                    return result;
                if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null) return result;

                sessEnum.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctrl = null;
                    try
                    {
                        if (sessEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                        if (ctrl is not IAudioSessionControl2 c2) continue;
                        c2.GetState(out int state);
                        if (state == 2 /*Expired*/) continue;
                        c2.GetProcessId(out uint pid);
                        if (pid == 0 || !seenPids.Add((int)pid)) continue;
                        if (ctrl is not ISimpleAudioVolume vol) continue;

                        vol.GetMasterVolume(out float lvl);
                        vol.GetMute(out bool muted);
                        string name = null;
                        try { using var proc = Process.GetProcessById((int)pid); name = proc.ProcessName; } catch { }
                        if (string.IsNullOrWhiteSpace(name))
                            c2.GetDisplayName(out name);
                        if (string.IsNullOrWhiteSpace(name) || name.Contains("@%")) continue;

                        string display = char.IsLower(name[0]) ? char.ToUpper(name[0]) + name[1..] : name;
                        int vInt = (int)Math.Round(lvl * 100);
                        if (byName.TryGetValue(name, out var existing))
                        {
                            existing.ProcessIds.Add((int)pid);
                            if (vInt > existing.Volume) existing.Volume = vInt;
                            existing.Muted = existing.Muted && muted;
                        }
                        else
                        {
                            var info = new AudioSessionInfo
                            {
                                ProcessId = (int)pid,
                                ProcessIds = new List<int> { (int)pid },
                                Name = display,
                                Volume = vInt,
                                Muted = muted
                            };
                            byName[name] = info;
                            result.Add(info);
                        }
                    }
                    finally { Release(ctrl); }
                }
            }
            catch { }
            finally { Release(sessEnum); Release(rawMgr); Release(dev); Release(en); }
            return result;
        }

        public static void SetAppVolume(int targetPid, int vol0to100, bool? mute = null) =>
            SetAppVolume(new[] { targetPid }, vol0to100, mute);

        public static void SetAppVolume(IReadOnlyCollection<int> targetPids, int vol0to100, bool? mute = null)
        {
            if (targetPids == null || targetPids.Count == 0) return;
            var pidSet = targetPids as HashSet<int> ?? new HashSet<int>(targetPids);
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object rawMgr = null;
            IAudioSessionEnumerator sessEnum = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return;
                var iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out rawMgr) != 0 || rawMgr is not IAudioSessionManager2 mgr) return;
                if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null) return;

                sessEnum.GetCount(out int count);
                var ctx = Guid.Empty;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctrl = null;
                    try
                    {
                        if (sessEnum.GetSession(i, out ctrl) != 0 || ctrl is not IAudioSessionControl2 c2) continue;
                        c2.GetProcessId(out uint pid);
                        if (!pidSet.Contains((int)pid) || ctrl is not ISimpleAudioVolume vol) continue;
                        vol.SetMasterVolume(Math.Clamp(vol0to100 / 100f, 0f, 1f), ref ctx);
                        if (mute.HasValue) vol.SetMute(mute.Value, ref ctx);
                    }
                    finally { Release(ctrl); }
                }
            }
            catch { }
            finally { Release(sessEnum); Release(rawMgr); Release(dev); Release(en); }
        }

        internal sealed class ActiveAudioMediaInfo
        {
            public int Pid { get; init; }
            public string ProcessName { get; init; }
            public string ExecutablePath { get; init; }
            public string DisplayName { get; init; }
            public string SessionId { get; init; }
            public float Peak { get; init; }
            public bool IsAudible { get; init; }
            public bool IsDedicatedPlayer { get; init; }
            public bool RequiresDebounce { get; init; }
        }

        private static readonly HashSet<string> DeniedMediaProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "discord", "discordptb", "discordcanary", "teams", "ms-teams", "zoom", "skype", "teamspeak", "ts3client_win64",
            "mumble", "ventrilo", "steam", "steamwebhelper", "wallpaper32", "wallpaper64", "webwallpaper32", "webwallpaper64",
            "searchhost", "shellexperiencehost", "startmenuexperiencehost", "lockapp", "audiodg", "svchost", "explorer",
            "system", "idle", "robloxplayerbeta", "robloxstudiobeta", "obs64", "obs32", "antigravity", "code", "devenv",
            "rider64", "clion64", "idea64", "pycharm64", "webstorm64", "soundpad", "voicemoddesktop"
        };

        private static readonly HashSet<string> ExactMediaProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            // Браузеры
            "browser", "chrome", "msedge", "edge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "arc", "zen",
            "waterfox", "librewolf", "floorp", "thorium", "palemoon", "seamonkey", "maxthon", "whale", "comet", "cent",
            "iron", "tor", "duckduckgo", "iridium", "basilisk", "uran", "atom", "sputnik",
            // Аудио/видео плееры и музыкальные приложения
            "vlc", "mpv", "mpvnet", "kodi", "aimp", "winamp", "itunes", "spotify", "cider", "tidal", "deezer",
            "qobuz", "zvuk", "roon", "plex", "plexamp", "stremio", "emby", "daum", "qmmp", "xmplay", "1by1",
            "y.music", "yandexmusic", "applemusic", "musicbee", "foobar2000", "wmplayer", "kmplayer", "potplayer",
            "potplayermini", "potplayermini64", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "gom", "ivi", "okko",
            "wink", "kion", "vk", "vkmusic", "ytmusic", "microsoft.media.player", "video.ui",
            // Мессенджеры с встроенным плеером музыки/аудио
            "telegram"
        };

        private static readonly string[] MediaNameSubstrings =
        {
            "yandex", "яндекс", "chromium", "msedge", "firefox", "waterfox", "librewolf", "floorp", "thorium",
            "palemoon", "seamonkey", "maxthon", "duckduckgo", "opera", "vivaldi", "brave", "браузер",
            "spotify", "music", "музык", "mediaplayer", "media.player", "wmplayer", "kmplayer", "potplayer",
            "bsplayer", "smplayer", "mplayer", "zoomplayer", "realplayer", "lightalloy", "foobar", "aimp",
            "winamp", "itunes", "applemusic", "mpc-hc", "mpc-be", "soundcloud", "youtube", "ytmusic",
            "kinopoisk", "кинопоиск", "jellyfin", "audacious", "strawberry", "clementine", "dopamine",
            "mediamonkey", "deadbeef", "jetaudio", "groove", "zune", "video.ui", "radioboss", "spotube",
            "moosync", "nuclear", "feishin", "supersonic", "плеер", "аудио"
        };

        private static readonly string[] MediaPathHints =
        {
            "yandex.music", "yandexmusic", "yandex music", "яндекс музык", "яндексмузык",
            "yandexbrowser", "microsoft.zunemusic", "microsoft.zunevideo",
            "videolan\\vlc", "\\spotify\\", "\\aimp", "\\foobar", "\\potplayer", "\\mpc-hc", "\\mpc-be",
            "\\apple music", "\\itunes", "\\musicbee", "\\telegram desktop"
        };

        private static readonly HashSet<string> DedicatedPlayerExact = new(StringComparer.OrdinalIgnoreCase)
        {
            "vlc", "mpv", "mpvnet", "kodi", "aimp", "winamp", "itunes", "spotify", "cider", "tidal", "deezer",
            "qobuz", "zvuk", "roon", "plex", "plexamp", "stremio", "emby", "daum", "qmmp", "xmplay", "1by1",
            "y.music", "yandexmusic", "applemusic", "musicbee", "foobar2000", "wmplayer", "kmplayer", "potplayer",
            "potplayermini", "potplayermini64", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "gom",
            "vkmusic", "ytmusic", "microsoft.media.player", "video.ui"
        };

        private static readonly string[] DedicatedPlayerSubstrings =
        {
            "spotify", "music", "музык", "mediaplayer", "media.player", "wmplayer", "kmplayer", "potplayer",
            "bsplayer", "smplayer", "mplayer", "zoomplayer", "realplayer", "lightalloy", "foobar", "aimp",
            "winamp", "itunes", "applemusic", "mpc-hc", "mpc-be", "soundcloud", "ytmusic",
            "jellyfin", "audacious", "strawberry", "clementine", "dopamine", "mediamonkey",
            "deadbeef", "jetaudio", "groove", "zune", "video.ui", "radioboss", "spotube",
            "moosync", "nuclear", "feishin", "supersonic", "плеер"
        };

        public static bool IsDedicatedMediaPlayer(string name, string exePath = null, string sessionId = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim().ToLowerInvariant();
            if (n.EndsWith(".exe")) n = n[..^4];
            if (string.IsNullOrWhiteSpace(n) || DeniedMediaProcesses.Contains(n)) return false;
            if (DedicatedPlayerExact.Contains(n)) return true;
            foreach (var s in DedicatedPlayerSubstrings)
                if (n.Contains(s, StringComparison.OrdinalIgnoreCase)) return true;
            string combined = (exePath ?? "") + "|" + (sessionId ?? "");
            if (combined.Length > 1)
            {
                if (combined.Contains("yandexmusic", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("yandex.music", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("yandex music", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("яндекс музык", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("microsoft.zunemusic", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("\\spotify\\", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("videolan\\vlc", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string ExtractExeNameFromSessionId(string sid)
        {
            if (string.IsNullOrWhiteSpace(sid)) return null;
            int bar = sid.IndexOf('|');
            if (bar < 0 || bar + 1 >= sid.Length) return null;
            string part = sid[(bar + 1)..];
            int pct = part.IndexOf("%b", StringComparison.OrdinalIgnoreCase);
            if (pct > 0) part = part[..pct];
            if (part.StartsWith("#", StringComparison.Ordinal)) return null;
            try
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(part);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch { return null; }
        }

        private static List<IMMDevice> EnumerateActiveRenderDevices(IMMDeviceEnumerator en)
        {
            var devices = new List<IMMDevice>();
            IMMDeviceCollection col = null;
            try
            {
                if (en.EnumAudioEndpoints(0 /*eRender*/, 1 /*ACTIVE*/, out col) == 0 && col != null)
                {
                    col.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (col.Item(i, out var dev) == 0 && dev != null)
                            devices.Add(dev);
                    }
                }
            }
            catch { }
            finally { Release(col); }

            if (devices.Count == 0 && en.GetDefaultAudioEndpoint(0, 1, out var defDev) == 0 && defDev != null)
                devices.Add(defDev);
            return devices;
        }

        /// <summary>
        /// Возвращает все процессы браузеров/плееров, которые прямо сейчас воспроизводят звук на любом активном аудиовыходе (включая без SMTC).
        /// </summary>
        public static List<ActiveAudioMediaInfo> GetActiveAudioMediaSessions()
        {
            var byName = new Dictionary<string, ActiveAudioMediaInfo>(StringComparer.OrdinalIgnoreCase);
            IMMDeviceEnumerator en = null;
            List<IMMDevice> devices = null;

            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                devices = EnumerateActiveRenderDevices(en);
                var iid = typeof(IAudioSessionManager2).GUID;

                foreach (var dev in devices)
                {
                    object rawMgr = null;
                    IAudioSessionEnumerator sessEnum = null;
                    try
                    {
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out rawMgr) != 0 || rawMgr is not IAudioSessionManager2 mgr)
                            continue;
                        if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null)
                            continue;

                        sessEnum.GetCount(out int count);
                        for (int i = 0; i < count; i++)
                        {
                            IAudioSessionControl ctrl = null;
                            try
                            {
                                if (sessEnum.GetSession(i, out ctrl) != 0 || ctrl is not IAudioSessionControl2 c2) continue;
                                c2.GetState(out int state);
                                if (state == 2 /*Expired*/) continue;

                                bool muted = ctrl is ISimpleAudioVolume vol && vol.GetMute(out bool m) == 0 && m;
                                float peak = 0f;
                                // Как в Island: читаем пик у любой неистёкшей сессии без жёсткой привязки к state == 1
                                if (!muted && ctrl is IAudioMeterInformation meter && meter.GetPeakValue(out float p) == 0)
                                    peak = p;
                                bool audible = !muted && peak > 0.0005f;

                                c2.GetProcessId(out uint pid);
                                c2.GetSessionIdentifier(out string sid);
                                c2.GetDisplayName(out string disp);

                                string exePath = pid != 0 ? Native.GetProcessPathByPid(pid) : null;
                                string name = !string.IsNullOrEmpty(exePath)
                                    ? System.IO.Path.GetFileNameWithoutExtension(exePath)
                                    : null;
                                if (string.IsNullOrWhiteSpace(name) && pid != 0)
                                    try { using var proc = Process.GetProcessById((int)pid); name = proc.ProcessName; } catch { }
                                if (string.IsNullOrWhiteSpace(name))
                                    name = ExtractExeNameFromSessionId(sid);
                                if (string.IsNullOrWhiteSpace(name)) continue;

                                bool dedicated = IsDedicatedMediaPlayer(name, exePath, sid);
                                if (!audible && !dedicated) continue;
                                if (!dedicated && !IsMediaProcessName(name, exePath, sid)) continue;

                                bool debounce = string.Equals(name, "telegram", StringComparison.OrdinalIgnoreCase);
                                if (!byName.TryGetValue(name, out var existing) ||
                                    (audible && !existing.IsAudible) ||
                                    peak > existing.Peak)
                                {
                                    byName[name] = new ActiveAudioMediaInfo
                                    {
                                        Pid = (int)pid,
                                        ProcessName = name,
                                        ExecutablePath = exePath ?? "",
                                        DisplayName = disp ?? "",
                                        SessionId = sid ?? "",
                                        Peak = peak,
                                        IsAudible = audible,
                                        IsDedicatedPlayer = dedicated,
                                        RequiresDebounce = debounce
                                    };
                                }
                            }
                            finally { Release(ctrl); }
                        }
                    }
                    finally { Release(sessEnum); Release(rawMgr); }
                }
            }
            catch { }
            finally
            {
                if (devices != null) foreach (var d in devices) Release(d);
                Release(en);
            }

            return new List<ActiveAudioMediaInfo>(byName.Values);
        }

        /// <summary>
        /// Возвращает множество имён процессов, у которых прямо сейчас есть активная или неистекшая аудиосессия.
        /// </summary>
        public static HashSet<string> GetPresentAudioProcessNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IMMDeviceEnumerator en = null;
            List<IMMDevice> devices = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                devices = EnumerateActiveRenderDevices(en);
                var iid = typeof(IAudioSessionManager2).GUID;
                foreach (var dev in devices)
                {
                    object rawMgr = null;
                    IAudioSessionEnumerator sessEnum = null;
                    try
                    {
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out rawMgr) != 0 || rawMgr is not IAudioSessionManager2 mgr) continue;
                        if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null) continue;
                        sessEnum.GetCount(out int count);
                        for (int i = 0; i < count; i++)
                        {
                            IAudioSessionControl ctrl = null;
                            try
                            {
                                if (sessEnum.GetSession(i, out ctrl) != 0 || ctrl is not IAudioSessionControl2 c2) continue;
                                c2.GetState(out int state);
                                if (state == 2 /*Expired*/) continue;
                                c2.GetProcessId(out uint pid);
                                c2.GetSessionIdentifier(out string sid);
                                string exePath = pid != 0 ? Native.GetProcessPathByPid(pid) : null;
                                string name = !string.IsNullOrEmpty(exePath)
                                    ? System.IO.Path.GetFileNameWithoutExtension(exePath)
                                    : ExtractExeNameFromSessionId(sid);
                                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                            }
                            finally { Release(ctrl); }
                        }
                    }
                    finally { Release(sessEnum); Release(rawMgr); }
                }
            }
            catch { }
            finally
            {
                if (devices != null) foreach (var d in devices) Release(d);
                Release(en);
            }
            return names;
        }

        public static List<(int pid, string processName)> GetActiveAudioMediaProcesses()
        {
            var sessions = GetActiveAudioMediaSessions();
            var list = new List<(int pid, string processName)>(sessions.Count);
            foreach (var s in sessions)
                if (s.IsAudible) list.Add((s.Pid, s.ProcessName));
            return list;
        }

        public static bool IsMediaProcessName(string name, string exePath = null, string sessionId = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim().ToLowerInvariant();
            if (n.EndsWith(".exe")) n = n[..^4];
            if (string.IsNullOrWhiteSpace(n)) return false;

            if (DeniedMediaProcesses.Contains(n)) return false;
            if (n.Contains("discord") || n.Contains("wallpaper") || n.Contains("roblox") || n.Contains("steam"))
                return false;

            if (ExactMediaProcesses.Contains(n)) return true;

            foreach (var m in MediaNameSubstrings)
                if (n.Contains(m, StringComparison.OrdinalIgnoreCase)) return true;

            string combined = (exePath ?? "") + "|" + (sessionId ?? "");
            if (combined.Length > 1)
            {
                foreach (var h in MediaPathHints)
                    if (combined.Contains(h, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }
}
