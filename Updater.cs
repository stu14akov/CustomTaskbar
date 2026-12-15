using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace CustomTaskbar
{
    internal sealed class UpdateCheckResult
    {
        public bool Success { get; init; }
        public bool UpdateAvailable { get; init; }
        public string LatestTag { get; init; }
        public string DownloadUrl { get; init; }
        public string ExpectedSha256 { get; init; }
        public string Error { get; init; }
    }

    /// <summary>
    /// Проверка и установка обновлений с GitHub Releases (stu14akov/CustomTaskbar).
    /// </summary>
    internal static class Updater
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/stu14akov/CustomTaskbar/releases/latest";
        private const string InsiderApiBase = "https://tg-sub-bot-p1yy.onrender.com";
        private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(35));
        private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));
        private static int _autoStarted;
        private static int _installing;

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("CustomTaskbar/2.3");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        private static string GetDeviceHwid()
        {
            try
            {
                string machineGuid = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography")?.GetValue("MachineGuid")?.ToString() ?? "";
                string raw = $"{machineGuid}|{Environment.MachineName}|{Environment.ProcessorCount}";
                byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
                return Convert.ToHexString(hash).Substring(0, 24).ToLowerInvariant();
            }
            catch
            {
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName))).Substring(0, 24).ToLowerInvariant();
            }
        }

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);
                return Normalize(v);
            }
        }

        public static string CurrentVersionTag
        {
            get
            {
                var v = CurrentVersion;
                return v.Build > 0 ? $"v{v.Major}.{v.Minor}.{v.Build}" : $"v{v.Major}.{v.Minor}";
            }
        }

        public static void StartAutoCheckIfEnabled()
        {
            if (Interlocked.CompareExchange(ref _autoStarted, 1, 0) != 0) return;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(6000).ConfigureAwait(false);
                    if (!TaskbarHost.Theme.AutoUpdate) return;
                    var res = await CheckAsync().ConfigureAwait(false);
                    if (res.Success && res.UpdateAvailable && !string.IsNullOrEmpty(res.DownloadUrl))
                        await DownloadAndInstallAsync(res.DownloadUrl, res.ExpectedSha256).ConfigureAwait(false);
                }
                catch (Exception ex) { App.Log("auto-update: " + ex.Message); }
            });
        }

        public static async Task<UpdateCheckResult> CheckAsync()
        {
            string insiderKey = TaskbarHost.Theme?.InsiderKey?.Trim();
            if (!string.IsNullOrEmpty(insiderKey))
                return await CheckInsiderAsync(insiderKey).ConfigureAwait(false);
            return await CheckGitHubAsync().ConfigureAwait(false);
        }

        private static bool IsAllowedDownloadUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            if (!string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            string host = u.Host.ToLowerInvariant();
            return host == "github.com"
                || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal)
                || host == "tg-sub-bot-p1yy.onrender.com";
        }

        private static string NormalizeSha256(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) s = s[7..].Trim();
            return s.Length == 64 && System.Text.RegularExpressions.Regex.IsMatch(s, "^[0-9a-fA-F]{64}$")
                ? s.ToLowerInvariant()
                : null;
        }

        private static async Task<UpdateCheckResult> CheckInsiderAsync(string key)
        {
            try
            {
                string hwid = GetDeviceHwid();
                string url = $"{InsiderApiBase}/api/update?key={Uri.EscapeDataString(key)}&hwid={Uri.EscapeDataString(hwid)}&ver={Uri.EscapeDataString(CurrentVersionTag)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("X-Insider-Key", key);
                req.Headers.TryAddWithoutValidation("X-Device-Hwid", hwid);
                using var resp = await Http.SendAsync(req).ConfigureAwait(false);
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                bool ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                if (!resp.IsSuccessStatusCode || !ok)
                {
                    string msg = root.TryGetProperty("message", out var mEl) ? mEl.GetString() : $"HTTP {(int)resp.StatusCode}";
                    return new UpdateCheckResult { Error = msg };
                }

                bool hasRel = root.TryGetProperty("hasRelease", out var hrEl) && hrEl.GetBoolean();
                if (!hasRel)
                    return new UpdateCheckResult { Success = true, UpdateAvailable = false, LatestTag = CurrentVersionTag };

                string tag = root.TryGetProperty("latestTag", out var tagEl) ? tagEl.GetString() : null;
                string dlUrl = root.TryGetProperty("downloadUrl", out var dlEl) ? dlEl.GetString() : null;
                string sha = root.TryGetProperty("sha256", out var shEl) ? NormalizeSha256(shEl.GetString()) : null;
                if (!string.IsNullOrEmpty(dlUrl) && !IsAllowedDownloadUrl(dlUrl))
                    return new UpdateCheckResult { Error = "Недопустимый URL загрузки" };

                var remote = ParseVersion(tag);
                if (remote == null)
                    return new UpdateCheckResult { Error = "Некорректная версия релиза" };

                bool newer = remote > CurrentVersion;
                return new UpdateCheckResult
                {
                    Success = true,
                    UpdateAvailable = newer && !string.IsNullOrEmpty(dlUrl),
                    LatestTag = tag ?? $"v{remote.Major}.{remote.Minor}",
                    DownloadUrl = dlUrl,
                    ExpectedSha256 = sha
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { Error = ex.Message };
            }
        }

        private static async Task<UpdateCheckResult> CheckGitHubAsync()
        {
            try
            {
                using var resp = await Http.GetAsync(LatestReleaseApi).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return new UpdateCheckResult { Error = $"HTTP {(int)resp.StatusCode}" };
                }

                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
                    return new UpdateCheckResult { Success = true, LatestTag = CurrentVersionTag };

                string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
                var remote = ParseVersion(tag);
                if (remote == null)
                    return new UpdateCheckResult { Error = "Некорректная версия тега" };

                string url = null;
                string sha = null;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                        string dl = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                        string dig = asset.TryGetProperty("digest", out var dEl) ? NormalizeSha256(dEl.GetString()) : null;
                        if (string.IsNullOrEmpty(dl) || !IsAllowedDownloadUrl(dl)) continue;
                        if (string.Equals(name, "CustomTaskbar.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            url = dl;
                            sha = dig;
                            break;
                        }
                        if (url == null && name != null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            url = dl;
                            sha = dig;
                        }
                    }
                }

                bool newer = remote > CurrentVersion;
                return new UpdateCheckResult
                {
                    Success = true,
                    UpdateAvailable = newer && !string.IsNullOrEmpty(url),
                    LatestTag = tag ?? $"v{remote.Major}.{remote.Minor}",
                    DownloadUrl = url,
                    ExpectedSha256 = sha
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { Error = ex.Message };
            }
        }

        public static async Task<bool> DownloadAndInstallAsync(string downloadUrl, string expectedSha256 = null)
        {
            if (!IsAllowedDownloadUrl(downloadUrl))
            {
                App.Log("update rejected: invalid download url");
                return false;
            }
            if (Interlocked.CompareExchange(ref _installing, 1, 0) != 0) return false;

            try
            {
                string currentExe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(currentExe) ||
                    !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(currentExe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    App.Log("update skipped: not running from CustomTaskbar.exe");
                    Interlocked.Exchange(ref _installing, 0);
                    return false;
                }

                string stageDir = Path.GetDirectoryName(currentExe);
                string stagedExe = Path.Combine(stageDir ?? Path.GetTempPath(), "CustomTaskbar.update.exe");
                try
                {
                    using var testFs = File.Create(stagedExe);
                }
                catch
                {
                    stagedExe = Path.Combine(Path.GetTempPath(), "CustomTaskbar.update.exe");
                }

                using (var resp = await DownloadHttp.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    var finalUri = resp.RequestMessage?.RequestUri;
                    if (finalUri == null || !IsAllowedDownloadUrl(finalUri.ToString()))
                    {
                        App.Log("update rejected: redirect to disallowed url");
                        Interlocked.Exchange(ref _installing, 0);
                        return false;
                    }
                    using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var dst = new FileStream(stagedExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    await src.CopyToAsync(dst).ConfigureAwait(false);
                }

                var fi = new FileInfo(stagedExe);
                if (!fi.Exists || fi.Length < 1024 * 1024)
                {
                    try { File.Delete(stagedExe); } catch { }
                    Interlocked.Exchange(ref _installing, 0);
                    return false;
                }

                using (var vfs = File.OpenRead(stagedExe))
                {
                    int b0 = vfs.ReadByte(), b1 = vfs.ReadByte();
                    if (b0 != 0x4D || b1 != 0x5A) // "MZ"
                    {
                        App.Log("update rejected: not a valid PE binary");
                        vfs.Dispose();
                        try { File.Delete(stagedExe); } catch { }
                        Interlocked.Exchange(ref _installing, 0);
                        return false;
                    }
                    string normExp = NormalizeSha256(expectedSha256);
                    if (normExp != null)
                    {
                        vfs.Position = 0;
                        string actual = Convert.ToHexString(SHA256.HashData(vfs)).ToLowerInvariant();
                        if (!string.Equals(actual, normExp, StringComparison.OrdinalIgnoreCase))
                        {
                            App.Log($"update rejected: sha256 mismatch (expected {normExp}, got {actual})");
                            vfs.Dispose();
                            try { File.Delete(stagedExe); } catch { }
                            Interlocked.Exchange(ref _installing, 0);
                            return false;
                        }
                    }
                }

                string cmdPath = Path.Combine(Path.GetTempPath(), $"customtaskbar_upd_{Environment.ProcessId}.cmd");
                string script =
                    "@echo off\r\n" +
                    "chcp 65001 >nul\r\n" +
                    "setlocal\r\n" +
                    "set /a tries=0\r\n" +
                    ":waitproc\r\n" +
                    "set /a tries+=1\r\n" +
                    "if %tries% GTR 25 goto copyfile\r\n" +
                    $"tasklist /FI \"PID eq {Environment.ProcessId}\" 2>nul | find \"{Environment.ProcessId}\" >nul\r\n" +
                    "if not errorlevel 1 (\r\n" +
                    "  timeout /t 1 /nobreak >nul\r\n" +
                    "  goto waitproc\r\n" +
                    ")\r\n" +
                    ":copyfile\r\n" +
                    "timeout /t 1 /nobreak >nul\r\n" +
                    "for /L %%i in (1,1,6) do (\r\n" +
                    $"  copy /y \"{stagedExe}\" \"{currentExe}\" >nul 2>nul && goto launch\r\n" +
                    "  timeout /t 1 /nobreak >nul\r\n" +
                    ")\r\n" +
                    "goto cleanup\r\n" +
                    ":launch\r\n" +
                    $"del /f /q \"{stagedExe}\" >nul 2>nul\r\n" +
                    $"start \"\" \"{currentExe}\"\r\n" +
                    ":cleanup\r\n" +
                    "del /f /q \"%~f0\" >nul 2>nul\r\n";

                File.WriteAllText(cmdPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{cmdPath}\"\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });

                Application.Current?.Dispatcher?.Invoke(() =>
                {
                    TaskbarHost.BeginShutdown();
                    SystemTaskbar.Restore();
                    Application.Current.Shutdown();
                });
                return true;
            }
            catch (Exception ex)
            {
                App.Log("update install error: " + ex);
                Interlocked.Exchange(ref _installing, 0);
                return false;
            }
        }

        private static Version ParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            if (!Version.TryParse(s, out var v)) return null;
            return Normalize(v);
        }

        private static Version Normalize(Version v) =>
            new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }
}
