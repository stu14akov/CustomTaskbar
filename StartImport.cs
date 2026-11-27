using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CustomTaskbar
{
    /// <summary>
    /// Apps pinned in the Windows Start menu. Windows keeps them encrypted (start2.bin), but its own
    /// Export-StartLayout command writes them out as JSON (Windows 11).
    /// </summary>
    internal static class StartImport
    {
        private static List<string> _cache;
        private static bool _read;

        /// <summary>Forget the last answer, so the next call asks Windows again.</summary>
        public static void Invalidate() => _read = false;

        /// <summary>Pins in Windows' order, or null when Windows can't tell. Asks once per run.</summary>
        public static List<string> Get()
        {
            if (_read) return _cache;
            _read = true;
            _cache = null;
            string file = Path.Combine(Path.GetTempPath(), $"CustomTaskbar.start.{Environment.ProcessId}.json");
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                             $"Export-StartLayout -Path '{file.Replace("'", "''")}'" })
                    psi.ArgumentList.Add(arg);
                // A PowerShell 7 module path inherited from our parent would break the built-in module.
                psi.Environment.Remove("PSModulePath");
                using var p = Process.Start(psi);
                if (!p.WaitForExit(8000)) { p.Kill(); App.Log("start pins: Windows did not answer"); return null; }
                if (!File.Exists(file)) { App.Log("start pins: nothing exported, code " + p.ExitCode); return null; }
                var pins = Parse(File.ReadAllText(file));
                if (pins.Count > 0) _cache = pins;
            }
            catch (Exception ex) { App.Log("start pins: " + ex.Message); }
            finally { try { File.Delete(file); } catch { } }
            return _cache;
        }

        private static List<string> Parse(string json)
        {
            var pins = new List<string>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("pinnedList", out var list)) return pins;
            foreach (var item in list.EnumerateArray())
            {
                string pin = null;
                if (item.TryGetProperty("packagedAppId", out var v) || item.TryGetProperty("desktopAppId", out v))
                    pin = @"shell:AppsFolder\" + v.GetString();
                else if (item.TryGetProperty("desktopAppLink", out v))
                {
                    string path = Environment.ExpandEnvironmentVariables(v.GetString() ?? "");
                    // Explorer's shortcut has an English file name; the app entry is localised.
                    if (string.Equals(Path.GetFileName(path), "File Explorer.lnk", StringComparison.OrdinalIgnoreCase))
                        pin = @"shell:AppsFolder\Microsoft.Windows.Explorer";
                    else if (File.Exists(path)) pin = path;
                }
                if (pin != null && !pins.Contains(pin)) pins.Add(pin);
            }
            return pins;
        }
    }
}
