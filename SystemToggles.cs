using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace CustomTaskbar
{
    /// <summary>
    /// Быстрые системные переключатели: «Не беспокоить», яркость, Wi-Fi / Bluetooth / VPN и счётчик уведомлений Windows.
    /// </summary>
    internal static class SystemToggles
    {
        private const string NotifKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
        private static bool _listenerChecked;
        private static bool _listenerAllowed;

        public static bool IsDndEnabled()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(NotifKey);
                if (k?.GetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED") is int v) return v == 0;
            }
            catch { }
            return false;
        }

        public static void SetDnd(bool enable)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(NotifKey);
                k?.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", enable ? 0 : 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        public static async Task<int> GetUnreadNotificationsCountAsync()
        {
            if (IsDndEnabled()) return 0;
            try
            {
                var listener = UserNotificationListener.Current;
                if (!_listenerChecked)
                {
                    _listenerChecked = true;
                    var access = await listener.RequestAccessAsync();
                    _listenerAllowed = access == UserNotificationListenerAccessStatus.Allowed;
                }
                if (!_listenerAllowed) return 0;
                var items = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                return items?.Count ?? 0;
            }
            catch { return 0; }
        }

        public static async Task<(bool hasWifi, bool wifiOn, bool hasBt, bool btOn)> GetRadioStatesAsync()
        {
            bool hasWifi = false, wifiOn = false, hasBt = false, btOn = false;
            try
            {
                var radios = await Radio.GetRadiosAsync();
                foreach (var r in radios)
                {
                    if (r.Kind == RadioKind.WiFi)
                    {
                        hasWifi = true;
                        if (r.State == RadioState.On) wifiOn = true;
                    }
                    else if (r.Kind == RadioKind.Bluetooth)
                    {
                        hasBt = true;
                        if (r.State == RadioState.On) btOn = true;
                    }
                }
            }
            catch { }
            return (hasWifi, wifiOn, hasBt, btOn);
        }

        public static async Task<bool> ToggleRadioAsync(RadioKind kind)
        {
            try
            {
                var radios = await Radio.GetRadiosAsync();
                var target = radios.FirstOrDefault(r => r.Kind == kind);
                if (target != null)
                {
                    var next = target.State == RadioState.On ? RadioState.Off : RadioState.On;
                    var res = await target.SetStateAsync(next);
                    if (res == RadioAccessStatus.Allowed) return true;
                }
            }
            catch { }
            return false;
        }

        public static bool IsVpnConnected()
        {
            return VpnService.HasActiveTunInterface() || VpnService.IsLiveProxyActive();
        }

        // ---- Яркость мониторов через dxva2.dll (DDC/CI) + fallback для ноутбуков через PowerShell/WMI ----

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint size, [Out] PHYSICAL_MONITOR[] arr);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint size, [In] PHYSICAL_MONITOR[] arr);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hPhys, out uint min, out uint cur, out uint max);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hPhys, uint newBrightness);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        public static int? GetBrightness(IntPtr hwnd)
        {
            try
            {
                IntPtr mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
                if (GetNumberOfPhysicalMonitorsFromHMONITOR(mon, out uint cnt) && cnt > 0)
                {
                    var arr = new PHYSICAL_MONITOR[cnt];
                    if (GetPhysicalMonitorsFromHMONITOR(mon, cnt, arr))
                    {
                        try
                        {
                            if (GetMonitorBrightness(arr[0].hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                                return (int)Math.Round((cur - min) * 100.0 / (max - min));
                        }
                        finally { DestroyPhysicalMonitors(cnt, arr); }
                    }
                }
            }
            catch { }
            return null;
        }

        private static int _brightSeq;

        public static void SetBrightness(IntPtr hwnd, int pct)
        {
            pct = Math.Clamp(pct, 0, 100);
            int seq = System.Threading.Interlocked.Increment(ref _brightSeq);
            Task.Run(() =>
            {
                if (System.Threading.Volatile.Read(ref _brightSeq) != seq) return;
                bool appliedDdc = false;
                try
                {
                    IntPtr mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
                    if (GetNumberOfPhysicalMonitorsFromHMONITOR(mon, out uint cnt) && cnt > 0)
                    {
                        var arr = new PHYSICAL_MONITOR[cnt];
                        if (GetPhysicalMonitorsFromHMONITOR(mon, cnt, arr))
                        {
                            try
                            {
                                if (GetMonitorBrightness(arr[0].hPhysicalMonitor, out uint min, out uint _, out uint max) && max > min)
                                {
                                    uint val = min + (uint)Math.Round((max - min) * (pct / 100.0));
                                    appliedDdc = SetMonitorBrightness(arr[0].hPhysicalMonitor, val);
                                }
                            }
                            finally { DestroyPhysicalMonitors(cnt, arr); }
                        }
                    }
                }
                catch { }

                if (!appliedDdc && System.Threading.Volatile.Read(ref _brightSeq) == seq)
                {
                    try
                    {
                        using var p = Process.Start(new ProcessStartInfo("powershell",
                            $"-NoProfile -WindowStyle Hidden -Command \"try{{(Get-WmiObject -Namespace root/WMI -Class WmiMonitorBrightnessMethods).WmiSetBrightness(1,{pct})}}catch{{}}\"")
                        { CreateNoWindow = true, UseShellExecute = false });
                    }
                    catch { }
                }
            });
        }
    }
}
