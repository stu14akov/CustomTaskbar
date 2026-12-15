using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CustomTaskbar
{
    internal sealed class VpnClientInfo
    {
        public string Id { get; init; }          // путь к exe или "ras:<name>"
        public string Name { get; init; }
        public string ExePath { get; init; }
        public string[] ProcessNames { get; init; } = Array.Empty<string>();
        public string[] AdapterHints { get; init; } = Array.Empty<string>();
        public bool IsRas { get; init; }
        public bool IsCustom { get; init; }
        public bool SupportsCliToggle { get; init; }
    }

    internal sealed class VpnStatusInfo
    {
        public bool Connected { get; init; }
        public bool TunActive { get; init; }
        public bool ProxyActive { get; init; }
        public bool ClientRunning { get; init; }
        public VpnClientInfo ActiveClient { get; init; }
        public List<VpnClientInfo> Clients { get; init; } = new();
    }

    /// <summary>
    /// Обнаружение, мониторинг и управление сторонними VPN-клиентами (Happ, v2rayTun, v2rayN, Amnezia, Clash, WireGuard и др.)
    /// с поддержкой системного прокси, TUN-адаптеров и быстрого выбора клиента.
    /// </summary>
    internal static class VpnService
    {
        private sealed record KnownVpnDef(
            string DisplayName,
            string[] Exes,
            string[] ProcessNames,
            string[] AdapterHints,
            string[] ExtraPaths);

        private static readonly KnownVpnDef[] Known =
        {
            new("Happ", new[] { "happ.exe" }, new[] { "happ", "xray", "sing-box" }, new[] { "happ" },
                new[] { @"FlyFrogLLC\Happ\Happ.exe" }),
            new("v2rayTun", new[] { "v2raytun.exe" }, new[] { "v2raytun", "xray", "sing-box" }, new[] { "v2raytun", "tun" },
                new[] { @"v2rayTun\v2rayTun.exe" }),
            new("v2rayN", new[] { "v2rayn.exe" }, new[] { "v2rayn", "xray", "sing-box" }, new[] { "v2rayn", "sing-tun", "wintun" },
                new[] { @"v2rayN\v2rayN.exe" }),
            new("AmneziaVPN", new[] { "amneziavpn.exe" }, new[] { "amneziavpn", "amneziawg" }, new[] { "amnezia", "wintun" },
                new[] { @"AmneziaVPN\AmneziaVPN.exe" }),
            new("Hiddify", new[] { "hiddify.exe", "hiddifynext.exe" }, new[] { "hiddify", "hiddifynext", "hiddifycli" }, new[] { "hiddify", "wintun" },
                new[] { @"Hiddify\Hiddify.exe" }),
            new("NekoRay", new[] { "nekoray.exe", "nekobox.exe" }, new[] { "nekoray", "nekobox", "nekobox_core" }, new[] { "neko", "sing-tun" },
                Array.Empty<string>()),
            new("Clash Verge", new[] { "clash-verge.exe", "clash verge.exe" }, new[] { "clash-verge", "verge-mihomo", "mihomo" }, new[] { "clash", "mihomo" },
                new[] { @"Clash Verge\clash-verge.exe" }),
            new("Clash", new[] { "clash for windows.exe" }, new[] { "clash for windows", "clash-win64" }, new[] { "clash" },
                Array.Empty<string>()),
            new("Karing", new[] { "karing.exe" }, new[] { "karing", "karingservice" }, new[] { "karing" },
                Array.Empty<string>()),
            new("WireGuard", new[] { "wireguard.exe" }, new[] { "wireguard" }, new[] { "wireguard" },
                new[] { @"WireGuard\wireguard.exe" }),
            new("OpenVPN", new[] { "openvpn-gui.exe" }, new[] { "openvpn-gui", "openvpn" }, new[] { "openvpn", "tap", "ovpn" },
                new[] { @"OpenVPN\bin\openvpn-gui.exe" }),
            new("Outline", new[] { "outline.exe" }, new[] { "outline" }, new[] { "outline", "tap" },
                new[] { @"Outline\Outline.exe" }),
            new("Proton VPN", new[] { "protonvpn.exe", "protonvpn.client.exe" }, new[] { "protonvpn", "protonvpn.client" }, new[] { "proton" },
                new[] { @"Proton\VPN\ProtonVPN.Launcher.exe" }),
            new("AdGuard VPN", new[] { "adguardvpn.exe" }, new[] { "adguardvpn" }, new[] { "adguard" },
                new[] { @"AdGuardVpn\AdguardVpn.exe" }),
        };

        private static readonly string[] ScanKeywords =
        {
            "happ", "v2ray", "tun", "vpn", "clash", "amnezia", "hiddify", "neko", "wireguard", "openvpn", "outline", "karing", "proton"
        };

        private static readonly string[] GenericTunHints =
        {
            "vpn", "wireguard", "tap", "wintun", "happ", "v2raytun", "amnezia", "sing-tun", "outline", "ovpn", "nekobox", "clash", "proton"
        };

        private static List<VpnClientInfo> _cached;
        private static DateTime _cacheAt;

        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        private const string InetKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        public static List<VpnClientInfo> DiscoverClients(Theme theme, bool force = false)
        {
            if (!force && _cached != null && (DateTime.Now - _cacheAt).TotalSeconds < 12)
                return MergeCustom(theme, _cached);

            var map = new Dictionary<string, VpnClientInfo>(StringComparer.OrdinalIgnoreCase);

            void AddExe(string exePath, string overrideName = null, bool isCustom = false)
            {
                if (string.IsNullOrWhiteSpace(exePath)) return;
                try
                {
                    exePath = Path.GetFullPath(exePath.Trim().Trim('"'));
                    if (!File.Exists(exePath)) return;
                    string file = Path.GetFileName(exePath);
                    if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains("diag", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains("tcping", StringComparison.OrdinalIgnoreCase))
                        return;

                    if (map.ContainsKey(exePath)) return;
                    var known = FindDef(exePath, overrideName);
                    string procStem = Path.GetFileNameWithoutExtension(exePath);
                    if (string.IsNullOrEmpty(procStem)) return;
                    string name = !string.IsNullOrWhiteSpace(overrideName) ? overrideName
                        : known?.DisplayName ?? Capitalize(procStem);

                    bool cliToggle = known?.DisplayName is "OpenVPN";
                    map[exePath] = new VpnClientInfo
                    {
                        Id = exePath,
                        Name = name,
                        ExePath = exePath,
                        ProcessNames = known?.ProcessNames ?? new[] { procStem },
                        AdapterHints = known?.AdapterHints ?? new[] { procStem },
                        IsCustom = isCustom,
                        SupportsCliToggle = cliToggle
                    };
                }
                catch { }
            }

            // 1. Запущенные процессы
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string pn = p.ProcessName;
                        var def = Known.FirstOrDefault(k => k.Exes.Any(e => Path.GetFileNameWithoutExtension(e).Equals(pn, StringComparison.OrdinalIgnoreCase)));
                        if (def == null) continue;
                        string full = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(full)) AddExe(full, def.DisplayName);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }

            // 2. Стандартные пути известных клиентов
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
            };
            foreach (var def in Known)
            {
                foreach (var rel in def.ExtraPaths)
                {
                    foreach (var r in roots)
                    {
                        if (string.IsNullOrEmpty(r)) continue;
                        try
                        {
                            string p = Path.Combine(r, rel);
                            if (File.Exists(p)) AddExe(p, def.DisplayName);
                        }
                        catch { }
                    }
                }
            }

            // 3. Ярлыки Пуск + Рабочий стол
            string[] lnkDirs =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            foreach (var dir in lnkDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                    {
                        string lnkName = Path.GetFileNameWithoutExtension(lnk);
                        if (!ScanKeywords.Any(k => lnkName.Contains(k, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        string target = PinnedImport.ResolveTarget(lnk);
                        if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var def = FindDef(target, lnkName);
                        if (def != null || ScanKeywords.Any(k => target.Contains(k, StringComparison.OrdinalIgnoreCase)))
                            AddExe(target, def?.DisplayName ?? CleanShortcutName(lnkName));
                    }
                }
                catch { }
            }

            // 4. Записи установки из реестра
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AddExe);
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", AddExe);
            ScanUninstallKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AddExe);

            // 5. Классические Windows RAS VPN подключения (в самом конце списка)
            foreach (var rasName in ReadRasConnections())
            {
                string id = "ras:" + rasName;
                if (!map.ContainsKey(id))
                {
                    map[id] = new VpnClientInfo
                    {
                        Id = id,
                        Name = rasName + " (Windows)",
                        IsRas = true,
                        SupportsCliToggle = true,
                        AdapterHints = new[] { rasName }
                    };
                }
            }

            _cached = map.Values
                .OrderBy(c => c.IsRas ? 1 : 0)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cacheAt = DateTime.Now;
            return MergeCustom(theme, _cached);
        }

        private static List<VpnClientInfo> MergeCustom(Theme theme, List<VpnClientInfo> baseList)
        {
            var list = new List<VpnClientInfo>(baseList);
            if (theme == null) return list;

            var extras = new List<string>();
            if (theme.CustomVpnApps != null) extras.AddRange(theme.CustomVpnApps);
            if (!string.IsNullOrWhiteSpace(theme.SelectedVpnPath) && !theme.SelectedVpnPath.StartsWith("ras:", StringComparison.OrdinalIgnoreCase))
                extras.Add(theme.SelectedVpnPath);

            foreach (var raw in extras)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    string full = Path.GetFullPath(raw);
                    if (!File.Exists(full)) continue;
                    if (list.Any(c => string.Equals(c.Id, full, StringComparison.OrdinalIgnoreCase))) continue;
                    string stem = Path.GetFileNameWithoutExtension(full);
                    if (string.IsNullOrEmpty(stem)) continue;
                    var def = FindDef(full, stem);
                    string name = def?.DisplayName ?? Capitalize(stem);
                    list.Insert(0, new VpnClientInfo
                    {
                        Id = full,
                        Name = name,
                        ExePath = full,
                        ProcessNames = def?.ProcessNames ?? new[] { stem },
                        AdapterHints = def?.AdapterHints ?? new[] { stem },
                        IsCustom = true
                    });
                }
                catch { }
            }
            return list;
        }

        private static KnownVpnDef FindDef(string exePath, string hintName)
        {
            string file = Path.GetFileName(exePath);
            var byExe = Known.FirstOrDefault(k => k.Exes.Any(e => e.Equals(file, StringComparison.OrdinalIgnoreCase)));
            if (byExe != null) return byExe;
            if (!string.IsNullOrEmpty(hintName))
                return Known.FirstOrDefault(k => hintName.Contains(k.DisplayName, StringComparison.OrdinalIgnoreCase));
            return null;
        }

        private static string CleanShortcutName(string s) =>
            Regex.Replace(s, @"\s*-\s*Proxy Utility.*$", "", RegexOptions.IgnoreCase).Trim();

        private static void ScanUninstallKey(RegistryKey root, string subKey, Action<string, string, bool> addExe)
        {
            try
            {
                using var rk = root.OpenSubKey(subKey);
                if (rk == null) return;
                foreach (var name in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var app = rk.OpenSubKey(name);
                        string disp = app?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(disp)) continue;
                        var def = Known.FirstOrDefault(k => disp.Contains(k.DisplayName, StringComparison.OrdinalIgnoreCase));
                        if (def == null) continue;

                        string icon = app.GetValue("DisplayIcon") as string;
                        if (!string.IsNullOrEmpty(icon))
                        {
                            string path = icon.Split(',')[0].Trim().Trim('"');
                            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                                addExe(path, def.DisplayName, false);
                        }

                        string loc = (app.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                        if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                        {
                            foreach (var exe in def.Exes)
                            {
                                string candidate = Path.Combine(loc, exe);
                                if (File.Exists(candidate)) addExe(candidate, def.DisplayName, false);
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static List<string> ReadRasConnections()
        {
            var res = new List<string>();
            try
            {
                string pbk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Network\Connections\Pbk\rasphone.pbk");
                if (!File.Exists(pbk)) return res;
                foreach (var line in File.ReadAllLines(pbk))
                {
                    var t = line.Trim();
                    if (t.StartsWith("[") && t.EndsWith("]") && t.Length > 2)
                        res.Add(t[1..^1]);
                }
            }
            catch { }
            return res;
        }

        public static (bool enabled, string server) GetSystemProxy()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(InetKey);
                bool on = k?.GetValue("ProxyEnable") is int v && v == 1;
                string srv = k?.GetValue("ProxyServer") as string ?? "";
                return (on, srv);
            }
            catch { return (false, ""); }
        }

        public static bool SetSystemProxyEnabled(bool enable)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(InetKey);
                if (k == null) return false;
                if (enable)
                {
                    string srv = k.GetValue("ProxyServer") as string;
                    if (string.IsNullOrWhiteSpace(srv)) return false;
                }
                k.SetValue("ProxyEnable", enable ? 1 : 0, RegistryValueKind.DWord);
                InternetSetOption(IntPtr.Zero, 39 /*INTERNET_OPTION_SETTINGS_CHANGED*/, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, 37 /*INTERNET_OPTION_REFRESH*/, IntPtr.Zero, 0);
                return true;
            }
            catch { return false; }
        }

        private static bool IsLocalProxyServer(string srv)
        {
            if (string.IsNullOrWhiteSpace(srv)) return false;
            return srv.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || srv.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                || srv.Contains("[::1]", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsLocalProxyListening(string srv)
        {
            if (!IsLocalProxyServer(srv)) return false;
            try
            {
                var ports = new HashSet<int>();
                foreach (Match m in Regex.Matches(srv, @"(?:127\.0\.0\.1|localhost|\[::1\]):(\d{1,5})", RegexOptions.IgnoreCase))
                {
                    if (int.TryParse(m.Groups[1].Value, out int p) && p > 0 && p <= 65535)
                        ports.Add(p);
                }
                if (ports.Count == 0) return false;
                var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                return listeners.Any(ep => ports.Contains(ep.Port));
            }
            catch { return false; }
        }

        public static bool IsLiveProxyActive()
        {
            var (on, srv) = GetSystemProxy();
            return on && IsLocalProxyListening(srv);
        }

        public static bool HasActiveTunInterface(IEnumerable<string> extraHints = null)
        {
            try
            {
                var hints = extraHints != null ? GenericTunHints.Concat(extraHints).ToArray() : GenericTunHints;
                return NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    (n.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                     n.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                     hints.Any(h => n.Name.Contains(h, StringComparison.OrdinalIgnoreCase) ||
                                    n.Description.Contains(h, StringComparison.OrdinalIgnoreCase))));
            }
            catch { return false; }
        }

        private static bool IsClientRunning(VpnClientInfo client)
        {
            if (client == null || client.IsRas || client.ProcessNames.Length == 0) return false;
            try
            {
                var running = new HashSet<string>(Process.GetProcesses().Select(p =>
                {
                    try { return p.ProcessName; } finally { p.Dispose(); }
                }), StringComparer.OrdinalIgnoreCase);

                string exeStem = !string.IsNullOrEmpty(client.ExePath) ? Path.GetFileNameWithoutExtension(client.ExePath) : "";
                return (!string.IsNullOrEmpty(exeStem) && running.Contains(exeStem))
                    || client.ProcessNames.Any(running.Contains);
            }
            catch { return false; }
        }

        public static VpnStatusInfo GetStatus(Theme theme, bool forceScan = false)
        {
            var clients = DiscoverClients(theme, forceScan);
            var (proxyOn, proxySrv) = GetSystemProxy();
            bool proxyActive = proxyOn && IsLocalProxyListening(proxySrv);
            bool tunActive = HasActiveTunInterface(clients.SelectMany(c => c.AdapterHints));

            VpnClientInfo selected = null;
            if (!string.IsNullOrWhiteSpace(theme?.SelectedVpnPath))
            {
                selected = clients.FirstOrDefault(c => string.Equals(c.Id, theme.SelectedVpnPath, StringComparison.OrdinalIgnoreCase));
            }
            if (selected == null)
            {
                // Выбираем первый запущенный скачанный клиент, иначе первый найденный
                selected = clients.FirstOrDefault(c => !c.IsRas && IsClientRunning(c))
                    ?? clients.FirstOrDefault();
            }

            bool running = IsClientRunning(selected);
            bool connected = tunActive || proxyActive;

            return new VpnStatusInfo
            {
                Connected = connected,
                TunActive = tunActive,
                ProxyActive = proxyActive,
                ClientRunning = running,
                ActiveClient = selected,
                Clients = clients
            };
        }

        /// <summary>
        /// Переключение VPN по ЛКМ. Возвращает true, если потребовалось открыть окно GUI-клиента.
        /// </summary>
        public static async Task<bool> ToggleAsync(Theme theme)
        {
            var st = GetStatus(theme);
            var client = st.ActiveClient;

            if (client == null)
            {
                try { Native.LaunchShellTarget("ms-settings:network-vpn"); } catch { }
                return true;
            }

            // 1. Встроенный Windows RAS VPN
            if (client.IsRas)
            {
                string rasName = client.Id["ras:".Length..];
                if (rasName.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return false;
                string[] rasArgs = st.Connected ? new[] { rasName, "/disconnect" } : new[] { rasName };
                await Task.Run(() => RunHiddenArgs("rasdial.exe", rasArgs));
                return false;
            }

            // 2. OpenVPN GUI (имеет официальный тихий CLI)
            if (client.Name.Equals("OpenVPN", StringComparison.OrdinalIgnoreCase) && File.Exists(client.ExePath))
            {
                string args = st.Connected ? "--command disconnect_all" : "";
                StartClientProcess(client.ExePath, args, minimized: true);
                return false;
            }

            // 3. Активный режим: выключаем
            if (st.Connected)
            {
                if (st.ProxyActive && !st.TunActive)
                {
                    // Чистый живой системный прокси — мгновенно выключаем без открытия окна
                    SetSystemProxyEnabled(false);
                    return false;
                }

                // Если в реестре оставался системный прокси поверх TUN — сбрасываем
                if (GetSystemProxy().enabled && IsLocalProxyServer(GetSystemProxy().server))
                    SetSystemProxyEnabled(false);

                // TUN-режим (Happ / v2rayTun и др.) не имеет CLI отключения: открываем окно клиента для безопасного отключения без обрыва маршрутов.
                OpenClientWindow(client);
                return true;
            }

            // 4. Выключенный режим: включаем
            var (_, srv) = GetSystemProxy();
            if (st.ClientRunning)
            {
                if (IsLocalProxyListening(srv) && SetSystemProxyEnabled(true))
                    return false; // живой прокси-порт уже слушает — включаем без окна

                // Клиент висит в трее в режиме ожидания (порт и TUN выключены) — открываем его окно.
                OpenClientWindow(client);
                return true;
            }

            // Клиент ещё не запущен — пробуем тихий свёрнутый запуск (если включён Auto-Connect, сам поднимет туннель)
            StartClientProcess(client.ExePath, "", minimized: true);
            await Task.Delay(500);
            if (IsLocalProxyListening(GetSystemProxy().server))
                SetSystemProxyEnabled(true);
            return false;
        }

        public static void OpenClientWindow(VpnClientInfo client)
        {
            if (client == null) return;
            if (client.IsRas)
            {
                try { Native.LaunchShellTarget("ms-settings:network-vpn"); } catch { }
                return;
            }
            if (string.IsNullOrEmpty(client.ExePath) || !File.Exists(client.ExePath)) return;

            try
            {
                string stem = Path.GetFileNameWithoutExtension(client.ExePath);
                var pids = new HashSet<uint>();
                foreach (var p in Process.GetProcessesByName(stem))
                {
                    try
                    {
                        pids.Add((uint)p.Id);
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            Native.BringToFront(p.MainWindowHandle);
                            return;
                        }
                    }
                    finally { p.Dispose(); }
                }

                if (pids.Count > 0)
                {
                    // Если клиент свернут в трей со скрытым HWND — ищем среди всех окон процесса.
                    IntPtr found = IntPtr.Zero;
                    Native.EnumWindows((h, _) =>
                    {
                        Native.GetWindowThreadProcessId(h, out uint pid);
                        if (!pids.Contains(pid)) return true;
                        Native.GetWindowRect(h, out var r);
                        if ((r.Right - r.Left) > 80 && (r.Bottom - r.Top) > 80)
                        {
                            found = h;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (found != IntPtr.Zero)
                    {
                        Native.BringToFront(found);
                        return;
                    }

                    // У Qt-трея вроде Happ окно при закрытии может уничтожаться — кликаем по иконке трея!
                    if (ShellHost.TryOpenFromTray(client.ExePath))
                        return;
                }

                Native.LaunchShellTarget(client.ExePath);
            }
            catch { }
        }

        private static string Capitalize(string s) =>
            string.IsNullOrEmpty(s) ? "VPN" : (char.IsLower(s[0]) ? char.ToUpper(s[0]) + s[1..] : s);

        private static void StartClientProcess(string exePath, string args, bool minimized)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(exePath) ?? "";
                if (Native.LaunchUnelevated(exePath, args ?? "", dir, minimized ? 7 /*SW_SHOWMINNOACTIVE*/ : 1))
                    return;
                Process.Start(new ProcessStartInfo(exePath, args)
                {
                    UseShellExecute = true,
                    WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
                    WorkingDirectory = dir
                });
            }
            catch { }
        }

        private static void RunHiddenArgs(string file, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(file)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                if (args != null)
                    foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                p?.WaitForExit(4000);
            }
            catch { }
        }
    }
}
