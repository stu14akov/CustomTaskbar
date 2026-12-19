using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace CustomTaskbar
{
    public sealed class DeviceBatteryInfo
    {
        public string Id { get; init; }
        public string Name { get; init; }
        public string Kind { get; init; }      // "Keyboard", "Mouse", "Headset", "Gamepad", "Other"
        public int Percent { get; init; }
        public bool IsCharging { get; init; }
        public string Transport { get; init; } // "Bluetooth", "2.4G"
    }

    /// <summary>
    /// Фоновый мониторинг уровня заряда беспроводных устройств:
    /// - Bluetooth (универсально через SetupAPI DEVPKEY_Bluetooth_Battery);
    /// - 2.4 ГГц устройства на чипе Compx (VID_1D57, включая AJAZZ 2.4G);
    /// - Logitech HID++ 2.0 (VID_046D: Lightspeed / Bolt / Unifying);
    /// - Стандартный HID Battery (Feature Report UsagePage 0x06/0x20 и 0x85/0x66).
    /// </summary>
    internal static class DeviceBatteryService
    {
        private static readonly object _lock = new();
        private static List<DeviceBatteryInfo> _btDevices = new();
        private static readonly Dictionary<string, DeviceBatteryInfo> _hidDevices = new(StringComparer.OrdinalIgnoreCase);
        private static List<DeviceBatteryInfo> _polledHidDevices = new();

        private static CancellationTokenSource _cts;
        private static CancellationTokenSource _hidReadCts;
        private static readonly SemaphoreSlim _btWake = new(0, 1);
        private static readonly SemaphoreSlim _pollWake = new(0, 1);
        private static volatile bool _enabled;

        public static void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => BtLoopAsync(token), token);
            Task.Run(() => HidLoopAsync(token), token);
            Task.Run(() => PollExtraHidLoopAsync(token), token);
        }

        public static void Stop()
        {
            try { _hidReadCts?.Cancel(); } catch { }
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            _hidReadCts = null;
            lock (_lock)
            {
                _btDevices.Clear();
                _hidDevices.Clear();
                _polledHidDevices.Clear();
            }
        }

        public static void SetEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (enabled)
            {
                WakeAll();
            }
            else
            {
                try { _hidReadCts?.Cancel(); } catch { }
                lock (_lock)
                {
                    _btDevices.Clear();
                    _hidDevices.Clear();
                    _polledHidDevices.Clear();
                }
            }
        }

        public static void RefreshNow()
        {
            if (!_enabled) return;
            WakeAll();
        }

        private static void WakeAll()
        {
            try
            {
                if (_btWake.CurrentCount == 0)
                    _btWake.Release();
            }
            catch { }
            try
            {
                if (_pollWake.CurrentCount == 0)
                    _pollWake.Release();
            }
            catch { }
        }

        public static IReadOnlyList<DeviceBatteryInfo> GetSnapshot()
        {
            lock (_lock)
            {
                if (_btDevices.Count == 0 && _hidDevices.Count == 0 && _polledHidDevices.Count == 0)
                    return Array.Empty<DeviceBatteryInfo>();

                var byName = new Dictionary<string, DeviceBatteryInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in _btDevices)
                    byName[d.Name] = d;
                foreach (var d in _polledHidDevices)
                {
                    if (!byName.ContainsKey(d.Name))
                        byName[d.Name] = d;
                }
                foreach (var d in _hidDevices.Values)
                    byName[d.Name] = d;

                return byName.Values
                    .OrderBy(d => KindOrder(d.Kind))
                    .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static int KindOrder(string kind) => kind switch
        {
            "Keyboard" => 0,
            "Mouse" => 1,
            "Headset" => 2,
            "Gamepad" => 3,
            _ => 4
        };

        // ==================== Bluetooth (SetupAPI) ====================

        private static async Task BtLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_enabled)
                    {
                        var found = ScanBluetoothBatteries();
                        lock (_lock)
                        {
                            _btDevices = found;
                        }
                    }
                    await _btWake.WaitAsync(_enabled ? 20000 : 30000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    try { await Task.Delay(5000, token).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private sealed class BtBatteryCandidate
        {
            public string InstanceId { get; init; }
            public string Name { get; init; }
            public byte Percent { get; init; }
            public bool HasConnectedProp { get; init; }
            public bool IsConnected { get; init; }
            public Guid ContainerId { get; init; }
            public string BtAddr { get; init; }
            public Guid ServiceGuid { get; init; }
            public uint ClassOfDevice { get; init; }
        }

        private static readonly Guid HfpAgServiceGuid = new("0000111E-0000-1000-8000-00805F9B34FB");
        private static readonly Guid HspServiceGuid = new("00001108-0000-1000-8000-00805F9B34FB");
        private static readonly Guid A2dpSinkServiceGuid = new("0000110B-0000-1000-8000-00805F9B34FB");

        private static List<DeviceBatteryInfo> ScanBluetoothBatteries()
        {
            var result = new List<DeviceBatteryInfo>();
            var candidates = new List<BtBatteryCandidate>();
            var connectedContainers = new HashSet<Guid>();
            var connectedBtAddrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var containersWithConnProp = new HashSet<Guid>();
            var parentNamesByContainer = new Dictionary<Guid, string>();
            var parentCodByContainer = new Dictionary<Guid, uint>();

            IntPtr devInfoSet = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
                return result;

            try
            {
                var devInfo = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var keyBattery = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
                var keyConnected = new DEVPROPKEY { fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), pid = 15 };
                var keyContainerId = new DEVPROPKEY { fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), pid = 2 };
                var keyBtAddr = new DEVPROPKEY { fmtid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), pid = 1 };
                var keyServiceGuid = new DEVPROPKEY { fmtid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), pid = 2 };
                var keyClassOfDevice = new DEVPROPKEY { fmtid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), pid = 10 };
                var keyFriendly = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };
                var keyDesc = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 2 };

                byte[] propBuf = new byte[512];
                char[] idBuf = new char[512];

                // Проход 1: собираем статус подключения контейнеров/адресов,
                // родительские имена/CoD Bluetooth-устройств и все узлы с уровнем заряда.
                // Для классических гарнитур (HFP) Windows хранит заряд на дочернем узле
                // «Hands-Free AG», где IsConnected часто False, хотя основной узел устройства
                // в том же ContainerId имеет IsConnected == True.
                for (uint i = 0; SetupDiEnumDeviceInfo(devInfoSet, i, ref devInfo); i++)
                {
                    bool hasBattery = TryGetByteProperty(devInfoSet, ref devInfo, ref keyBattery, propBuf, out byte pct) && pct <= 100;
                    bool hasConn = TryGetByteProperty(devInfoSet, ref devInfo, ref keyConnected, propBuf, out byte connByte);
                    bool isConn = hasConn && connByte != 0;

                    string btAddr = GetStringProperty(devInfoSet, ref devInfo, ref keyBtAddr, propBuf);
                    bool hasBtAddr = !string.IsNullOrWhiteSpace(btAddr);
                    if (hasBtAddr) btAddr = btAddr.Trim();

                    Guid containerId = TryGetGuidProperty(devInfoSet, ref devInfo, ref keyContainerId, propBuf, out Guid cid) ? cid : Guid.Empty;
                    Guid serviceGuid = TryGetGuidProperty(devInfoSet, ref devInfo, ref keyServiceGuid, propBuf, out Guid svc) ? svc : Guid.Empty;
                    uint cod = TryGetUInt32Property(devInfoSet, ref devInfo, ref keyClassOfDevice, propBuf, out uint rawCod) ? rawCod : 0;

                    bool isPrimaryBtNode = hasBtAddr && serviceGuid == Guid.Empty;
                    if (hasConn && containerId != Guid.Empty && (hasBtAddr || cod != 0))
                        containersWithConnProp.Add(containerId);

                    if (isConn && (hasBtAddr || cod != 0))
                    {
                        if (hasBtAddr) connectedBtAddrs.Add(btAddr);
                        if (containerId != Guid.Empty) connectedContainers.Add(containerId);
                    }

                    if (!hasBattery && !(isPrimaryBtNode && containerId != Guid.Empty))
                        continue;

                    string rawName = GetStringProperty(devInfoSet, ref devInfo, ref keyFriendly, propBuf)
                                     ?? GetStringProperty(devInfoSet, ref devInfo, ref keyDesc, propBuf);
                    string trimmedName = string.IsNullOrWhiteSpace(rawName) ? null : rawName.Trim();

                    if (isPrimaryBtNode && containerId != Guid.Empty)
                    {
                        if (!string.IsNullOrEmpty(trimmedName) && !parentNamesByContainer.ContainsKey(containerId))
                            parentNamesByContainer[containerId] = trimmedName;
                        if (cod != 0 && !parentCodByContainer.ContainsKey(containerId))
                            parentCodByContainer[containerId] = cod;
                    }

                    if (!hasBattery)
                        continue;

                    string id = SetupDiGetDeviceInstanceIdW(devInfoSet, ref devInfo, idBuf, idBuf.Length, out int reqLen) && reqLen > 1
                        ? new string(idBuf, 0, reqLen - 1)
                        : (trimmedName ?? "");

                    // На случай, если какой-то стек Bluetooth не выставил BtAddr на подключённом узле BTH*
                    if (isConn && id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) && containerId != Guid.Empty)
                        connectedContainers.Add(containerId);

                    candidates.Add(new BtBatteryCandidate
                    {
                        InstanceId = id,
                        Name = trimmedName,
                        Percent = pct,
                        HasConnectedProp = hasConn,
                        IsConnected = isConn,
                        ContainerId = containerId,
                        BtAddr = btAddr,
                        ServiceGuid = serviceGuid,
                        ClassOfDevice = cod
                    });
                }

                // Проход 2: оставляем только реально подключённые устройства
                // (если у узла батареи IsConnected == False, проверяем весь его ContainerId/BtAddr).
                var seenContainers = new HashSet<Guid>();
                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var c in candidates.OrderByDescending(x => x.IsConnected))
                {
                    bool connected = (c.HasConnectedProp && c.IsConnected)
                                     || (c.ContainerId != Guid.Empty && connectedContainers.Contains(c.ContainerId))
                                     || (!string.IsNullOrEmpty(c.BtAddr) && connectedBtAddrs.Contains(c.BtAddr))
                                     || (!c.HasConnectedProp && (c.ContainerId == Guid.Empty || !containersWithConnProp.Contains(c.ContainerId)));
                    if (!connected)
                        continue;

                    string name = (c.ContainerId != Guid.Empty && parentNamesByContainer.TryGetValue(c.ContainerId, out string parentName))
                        ? parentName
                        : CleanBluetoothName(c.Name);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (c.ContainerId != Guid.Empty && !seenContainers.Add(c.ContainerId))
                        continue;
                    if (!seenNames.Add(name))
                        continue;

                    uint cod = c.ClassOfDevice != 0
                        ? c.ClassOfDevice
                        : (c.ContainerId != Guid.Empty && parentCodByContainer.TryGetValue(c.ContainerId, out uint parentCod) ? parentCod : 0);

                    result.Add(new DeviceBatteryInfo
                    {
                        Id = "BT:" + (string.IsNullOrEmpty(c.InstanceId) ? name : c.InstanceId),
                        Name = name,
                        Kind = DetectKind(name, cod, c.ServiceGuid),
                        Percent = c.Percent,
                        IsCharging = false,
                        Transport = "Bluetooth"
                    });
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfoSet);
            }

            return result;
        }

        private static bool TryGetByteProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, byte[] buf, out byte value)
        {
            value = 0;
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buf, buf.Length, out int req, 0) || req < 1)
                return false;
            value = buf[0];
            return true;
        }

        private static bool TryGetUInt32Property(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, byte[] buf, out uint value)
        {
            value = 0;
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out uint propType, buf, buf.Length, out int req, 0))
                return false;
            if (propType != DEVPROP_TYPE_UINT32 || req < 4)
                return false;
            value = BitConverter.ToUInt32(buf, 0);
            return true;
        }

        private static bool TryGetGuidProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, byte[] buf, out Guid value)
        {
            value = Guid.Empty;
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out uint propType, buf, buf.Length, out int req, 0))
                return false;
            if (propType != DEVPROP_TYPE_GUID || req < 16)
                return false;
            value = new Guid(buf.AsSpan(0, 16));
            return true;
        }

        private static string CleanBluetoothName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return name;
            string n = name.Trim();
            string[] suffixes = { " Hands-Free AG Audio", " Hands-Free AG", " Hands-Free HF Audio", " Hands-Free HF", " Hands-Free" };
            foreach (string s in suffixes)
            {
                if (n.EndsWith(s, StringComparison.OrdinalIgnoreCase) && n.Length > s.Length)
                {
                    n = n.Substring(0, n.Length - s.Length).Trim();
                    break;
                }
            }
            return n;
        }

        private static string GetStringProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, byte[] buf)
        {
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out uint propType, buf, buf.Length, out int req, 0))
                return null;
            if (propType != DEVPROP_TYPE_STRING || req < 2)
                return null;
            string s = Encoding.Unicode.GetString(buf, 0, Math.Min(req, buf.Length));
            int nul = s.IndexOf('\0');
            if (nul >= 0) s = s.Substring(0, nul);
            return s;
        }

        private static string DetectKind(string name, uint classOfDevice = 0, Guid serviceGuid = default)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                string n = name.ToLowerInvariant();

                if (n.Contains("keyboard") || n.Contains("клавиатур") || n.Contains(" kb") || n.EndsWith("kb")
                    || n.Contains("aula") || n.Contains("keychron") || n.Contains("rk61") || n.Contains("akko"))
                    return "Keyboard";

                if (n.Contains("mouse") || n.Contains("мышь") || n.Contains("ajazz")
                    || n.Contains("logitech g") || n.Contains("razer") || n.Contains("superlight") || n.Contains("attack shark"))
                    return "Mouse";

                if (n.Contains("headset") || n.Contains("headphone") || n.Contains("buds") || n.Contains("pods")
                    || n.Contains("airpods") || n.Contains("wh-") || n.Contains("wf-") || n.Contains("audio") || n.Contains("наушник"))
                    return "Headset";

                if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("xbox")
                    || n.Contains("dualsense") || n.Contains("dualshock") || n.Contains("геймпад"))
                    return "Gamepad";
            }

            // Универсальное определение типа по Bluetooth Class of Device (CoD)
            if (classOfDevice != 0)
            {
                uint major = (classOfDevice >> 8) & 0x1F;
                uint minor = (classOfDevice >> 2) & 0x3F;
                if (major == 0x04) // Audio/Video
                {
                    if (minor is 0x00 or 0x01 or 0x02 or 0x05 or 0x06 or 0x07 or 0x08 or 0x0A)
                        return "Headset";
                }
                else if (major == 0x05) // Peripheral
                {
                    uint hi = minor & 0x30;
                    if (hi == 0x10 || hi == 0x30) return "Keyboard";
                    if (hi == 0x20) return "Mouse";
                    if ((minor & 0x0F) is 0x01 or 0x02) return "Gamepad";
                }
            }

            // Резервное определение по профилю Bluetooth (HFP AG / HSP / A2DP Sink)
            if (serviceGuid == HfpAgServiceGuid || serviceGuid == HspServiceGuid || serviceGuid == A2dpSinkServiceGuid)
                return "Headset";

            return "Other";
        }

        // ==================== 2.4 ГГц HID Compx (VID_1D57) ====================

        private static async Task HidLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (!_enabled)
                {
                    try { await Task.Delay(1500, token).ConfigureAwait(false); } catch { break; }
                    continue;
                }

                string path = FindCompxBatteryHidPath(out string prodName);
                if (string.IsNullOrEmpty(path))
                {
                    lock (_lock) _hidDevices.Remove("Compx");
                    try { await Task.Delay(5000, token).ConfigureAwait(false); } catch { break; }
                    continue;
                }

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                _hidReadCts = readCts;

                try
                {
                    using var handle = CreateFile(
                        path,
                        GENERIC_READ,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_FLAG_OVERLAPPED,
                        IntPtr.Zero);

                    if (handle.IsInvalid)
                    {
                        lock (_lock) _hidDevices.Remove("Compx");
                        try { await Task.Delay(5000, token).ConfigureAwait(false); } catch { break; }
                        continue;
                    }

                    using var fs = new FileStream(handle, FileAccess.Read, 5, isAsync: true);
                    byte[] buf = new byte[5];
                    string mouseName = string.IsNullOrWhiteSpace(prodName) ? "Compx 2.4G" : prodName;
                    string kind = DetectKind(mouseName);
                    if (kind == "Other") kind = "Mouse";

                    while (!readCts.Token.IsCancellationRequested && _enabled)
                    {
                        int n = await fs.ReadAsync(buf, 0, 5, readCts.Token).ConfigureAwait(false);
                        if (n == 0) break;

                        if (n == 5 && buf[0] == 0x03 && (buf[1] & 0x7F) == 0x65 && buf[2] == 0x40 && buf[4] <= 100)
                        {
                            int pct = buf[4];
                            bool charging = buf[3] == 0x03;
                            lock (_lock)
                            {
                                _hidDevices["Compx"] = new DeviceBatteryInfo
                                {
                                    Id = "HID:Compx:" + mouseName,
                                    Name = mouseName,
                                    Kind = kind,
                                    Percent = pct,
                                    IsCharging = charging,
                                    Transport = "2.4G"
                                };
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    lock (_lock) _hidDevices.Remove("Compx");
                }
                finally
                {
                    if (ReferenceEquals(_hidReadCts, readCts))
                        _hidReadCts = null;
                }

                if (!_enabled)
                {
                    lock (_lock) _hidDevices.Remove("Compx");
                    continue;
                }

                try { await Task.Delay(5000, token).ConfigureAwait(false); } catch { break; }
            }
        }

        private static string FindCompxBatteryHidPath(out string productName)
        {
            productName = null;
            HidD_GetHidGuid(out Guid hidGuid);
            IntPtr set = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1))
                return null;

            try
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did); i++)
                {
                    var det = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = IntPtr.Size == 8 ? 8 : 6 };
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, ref det, Marshal.SizeOf(det), out _, IntPtr.Zero))
                        continue;

                    if (det.DevicePath == null || det.DevicePath.IndexOf("vid_1d57&", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    using var hProbe = CreateFile(det.DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (hProbe.IsInvalid) continue;

                    if (HidD_GetPreparsedData(hProbe, out IntPtr pp))
                    {
                        try
                        {
                            if (HidP_GetCaps(pp, out var caps) == HIDP_STATUS_SUCCESS
                                && caps.UsagePage == 0x000A && caps.InputReportByteLength == 5)
                            {
                                productName = ReadProductString(hProbe);
                                return det.DevicePath;
                            }
                        }
                        finally
                        {
                            HidD_FreePreparsedData(pp);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return null;
        }

        // ==================== Опрос Logitech HID++ 2.0 и стандартного HID Battery ====================

        private static async Task PollExtraHidLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_enabled)
                    {
                        var found = await ScanExtraHidBatteriesAsync(token).ConfigureAwait(false);
                        lock (_lock)
                        {
                            _polledHidDevices = found;
                        }
                    }
                    await _pollWake.WaitAsync(_enabled ? 25000 : 30000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    try { await Task.Delay(5000, token).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private static async Task<List<DeviceBatteryInfo>> ScanExtraHidBatteriesAsync(CancellationToken token)
        {
            var result = new List<DeviceBatteryInfo>();
            var btNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                foreach (var b in _btDevices)
                    btNames.Add(b.Name);
            }

            var hidCandidates = EnumerateExtraHidCandidates();
            foreach (var cand in hidCandidates)
            {
                if (token.IsCancellationRequested) break;

                if (cand.IsLogitechHidPp)
                {
                    var logi = await QueryLogitechHidPpAsync(cand, token).ConfigureAwait(false);
                    foreach (var d in logi)
                    {
                        if (!btNames.Contains(d.Name))
                            result.Add(d);
                    }
                }
                else if (cand.HasFeatureValues)
                {
                    var std = QueryStandardHidBattery(cand);
                    if (std != null && !btNames.Contains(std.Name))
                        result.Add(std);
                }
            }

            return result;
        }

        private sealed class ExtraHidCandidate
        {
            public string DevicePath { get; init; }
            public string ProductName { get; init; }
            public ushort InputReportLen { get; init; }
            public ushort OutputReportLen { get; init; }
            public ushort FeatureReportLen { get; init; }
            public ushort NumFeatureValueCaps { get; init; }
            public bool IsLogitechHidPp { get; init; }
            public bool HasFeatureValues { get; init; }
        }

        private static List<ExtraHidCandidate> EnumerateExtraHidCandidates()
        {
            var list = new List<ExtraHidCandidate>();
            HidD_GetHidGuid(out Guid hidGuid);
            IntPtr set = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1))
                return list;

            try
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did); i++)
                {
                    var det = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = IntPtr.Size == 8 ? 8 : 6 };
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, ref det, Marshal.SizeOf(det), out _, IntPtr.Zero))
                        continue;

                    string p = det.DevicePath;
                    if (string.IsNullOrEmpty(p)) continue;

                    using var hProbe = CreateFile(p, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (hProbe.IsInvalid) continue;

                    if (!HidD_GetPreparsedData(hProbe, out IntPtr pp))
                        continue;

                    try
                    {
                        if (HidP_GetCaps(pp, out var caps) != HIDP_STATUS_SUCCESS)
                            continue;

                        bool isLogi = p.IndexOf("vid_046d&", StringComparison.OrdinalIgnoreCase) >= 0
                            && caps.UsagePage == 0xFF00
                            && caps.InputReportByteLength >= 20
                            && caps.OutputReportByteLength >= 20;

                        bool hasFeatureBattery = false;
                        if (!isLogi && caps.FeatureReportByteLength > 1 && caps.NumberFeatureValueCaps > 0)
                        {
                            ushort len = caps.NumberFeatureValueCaps;
                            var vcaps = new HIDP_VALUE_CAPS[len];
                            if (HidP_GetValueCaps(HIDP_REPORT_TYPE_FEATURE, vcaps, ref len, pp) == HIDP_STATUS_SUCCESS)
                            {
                                for (int k = 0; k < len; k++)
                                {
                                    ushort up = vcaps[k].UsagePage;
                                    ushort u = vcaps[k].UsageMin;
                                    if ((up == 0x0006 && u == 0x0020) || (up == 0x0085 && u == 0x0066))
                                    {
                                        hasFeatureBattery = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (!isLogi && !hasFeatureBattery)
                            continue;

                        list.Add(new ExtraHidCandidate
                        {
                            DevicePath = p,
                            ProductName = ReadProductString(hProbe),
                            InputReportLen = caps.InputReportByteLength,
                            OutputReportLen = caps.OutputReportByteLength,
                            FeatureReportLen = caps.FeatureReportByteLength,
                            NumFeatureValueCaps = caps.NumberFeatureValueCaps,
                            IsLogitechHidPp = isLogi,
                            HasFeatureValues = hasFeatureBattery
                        });
                    }
                    finally
                    {
                        HidD_FreePreparsedData(pp);
                    }
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return list;
        }

        private static DeviceBatteryInfo QueryStandardHidBattery(ExtraHidCandidate cand)
        {
            try
            {
                using var h = CreateFile(cand.DevicePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) return null;
                if (!HidD_GetPreparsedData(h, out IntPtr pp)) return null;
                try
                {
                    ushort len = cand.NumFeatureValueCaps;
                    var vcaps = new HIDP_VALUE_CAPS[len];
                    if (HidP_GetValueCaps(HIDP_REPORT_TYPE_FEATURE, vcaps, ref len, pp) != HIDP_STATUS_SUCCESS)
                        return null;

                    for (int i = 0; i < len; i++)
                    {
                        ushort up = vcaps[i].UsagePage;
                        ushort u = vcaps[i].UsageMin;
                        if (!((up == 0x0006 && u == 0x0020) || (up == 0x0085 && u == 0x0066)))
                            continue;

                        var report = new byte[cand.FeatureReportLen];
                        report[0] = vcaps[i].ReportID;
                        if (!HidD_GetFeature(h, report, report.Length))
                            continue;

                        if (HidP_GetUsageValue(HIDP_REPORT_TYPE_FEATURE, up, 0, u, out uint rawVal, pp, report, (uint)report.Length) != HIDP_STATUS_SUCCESS)
                            continue;

                        int min = vcaps[i].LogicalMin;
                        int max = vcaps[i].LogicalMax;
                        int pct;
                        if (max > min && max != 100)
                            pct = (int)Math.Round(((double)rawVal - min) * 100.0 / (max - min));
                        else
                            pct = (int)rawVal;

                        if (pct < 0 || pct > 100) continue;

                        string name = string.IsNullOrWhiteSpace(cand.ProductName) ? "HID Device" : cand.ProductName;
                        return new DeviceBatteryInfo
                        {
                            Id = "HIDSTD:" + cand.DevicePath,
                            Name = name,
                            Kind = DetectKind(name),
                            Percent = pct,
                            IsCharging = false,
                            Transport = "2.4G"
                        };
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(pp);
                }
            }
            catch { }
            return null;
        }

        private static async Task<List<DeviceBatteryInfo>> QueryLogitechHidPpAsync(ExtraHidCandidate cand, CancellationToken token)
        {
            var found = new List<DeviceBatteryInfo>();
            try
            {
                using var h = CreateFile(
                    cand.DevicePath,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED,
                    IntPtr.Zero);
                if (h.IsInvalid) return found;

                int outLen = Math.Max(20, (int)cand.OutputReportLen);
                int inLen = Math.Max(20, (int)cand.InputReportLen);
                using var fs = new FileStream(h, FileAccess.ReadWrite, Math.Max(outLen, inLen), isAsync: true);

                string baseName = string.IsNullOrWhiteSpace(cand.ProductName) ? "Logitech 2.4G" : cand.ProductName;
                byte[] receiverIndices = { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 };

                var direct = await TryReadLogitechSlotAsync(fs, outLen, inLen, 0xFF, baseName, cand.DevicePath, token).ConfigureAwait(false);
                if (direct != null)
                {
                    found.Add(direct);
                    return found;
                }

                foreach (byte idx in receiverIndices)
                {
                    if (token.IsCancellationRequested) break;
                    var slotDev = await TryReadLogitechSlotAsync(fs, outLen, inLen, idx, $"{baseName} #{idx}", cand.DevicePath, token).ConfigureAwait(false);
                    if (slotDev != null)
                        found.Add(slotDev);
                }

                if (found.Count == 1 && found[0].Name.EndsWith(" #1", StringComparison.Ordinal))
                {
                    var only = found[0];
                    found[0] = new DeviceBatteryInfo
                    {
                        Id = only.Id,
                        Name = baseName,
                        Kind = only.Kind,
                        Percent = only.Percent,
                        IsCharging = only.IsCharging,
                        Transport = only.Transport
                    };
                }
            }
            catch { }
            return found;
        }

        private static async Task<DeviceBatteryInfo> TryReadLogitechSlotAsync(
            FileStream fs, int outLen, int inLen, byte devIdx, string name, string devPath, CancellationToken token)
        {
            const byte swId = 0x0A;

            // 1) Пробуем 0x1004 (UNIFIED_BATTERY), затем 0x1000 (BATTERY_STATUS)
            byte featIdx = await HidPpGetFeatureIndexAsync(fs, outLen, inLen, devIdx, 0x1004, swId, token).ConfigureAwait(false);
            byte queryFunc = 0x1A; // fn 1 = get_status
            if (featIdx == 0)
            {
                featIdx = await HidPpGetFeatureIndexAsync(fs, outLen, inLen, devIdx, 0x1000, swId, token).ConfigureAwait(false);
                queryFunc = 0x0A; // fn 0 = GetBatteryLevelStatus
            }
            if (featIdx == 0) return null;

            byte[] req = new byte[outLen];
            req[0] = 0x11;
            req[1] = devIdx;
            req[2] = featIdx;
            req[3] = queryFunc;

            byte[] resp = await HidPpTransactAsync(fs, req, inLen, devIdx, featIdx, queryFunc, token).ConfigureAwait(false);
            if (resp == null || resp.Length < 7) return null;

            int pct = resp[4];
            if (pct > 100) return null;

            bool charging = resp[6] is 1 or 2 or 3;
            string kind = DetectKind(name);
            if (kind == "Other") kind = "Mouse";

            return new DeviceBatteryInfo
            {
                Id = $"LOGI:{devIdx}:{devPath}",
                Name = name,
                Kind = kind,
                Percent = pct,
                IsCharging = charging,
                Transport = "2.4G"
            };
        }

        private static async Task<byte> HidPpGetFeatureIndexAsync(
            FileStream fs, int outLen, int inLen, byte devIdx, ushort featureId, byte swId, CancellationToken token)
        {
            byte[] req = new byte[outLen];
            req[0] = 0x11;
            req[1] = devIdx;
            req[2] = 0x00; // IRoot
            req[3] = swId; // GetFeature (fn=0)
            req[4] = (byte)(featureId >> 8);
            req[5] = (byte)(featureId & 0xFF);

            byte[] resp = await HidPpTransactAsync(fs, req, inLen, devIdx, 0x00, swId, token).ConfigureAwait(false);
            if (resp == null || resp.Length < 5) return 0;
            return resp[4];
        }

        private static async Task<byte[]> HidPpTransactAsync(
            FileStream fs, byte[] req, int inLen, byte devIdx, byte expectedFeatIdx, byte expectedFuncSw, CancellationToken token)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(250);

            try
            {
                await fs.WriteAsync(req, 0, req.Length, timeoutCts.Token).ConfigureAwait(false);
                byte[] buf = new byte[inLen];

                while (!timeoutCts.Token.IsCancellationRequested)
                {
                    int n = await fs.ReadAsync(buf, 0, buf.Length, timeoutCts.Token).ConfigureAwait(false);
                    if (n < 7) continue;

                    // Ошибка HID++ 1.0/2.0 (0x8F или 0xFF) для нашего устройства
                    if (buf[1] == devIdx && (buf[2] == 0x8F || buf[2] == 0xFF))
                        return null;

                    if (buf[0] == 0x11 && buf[1] == devIdx && buf[2] == expectedFeatIdx && buf[3] == expectedFuncSw)
                    {
                        var copy = new byte[n];
                        Buffer.BlockCopy(buf, 0, copy, 0, n);
                        return copy;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string ReadProductString(SafeFileHandle handle)
        {
            try
            {
                var sb = new StringBuilder(256);
                if (HidD_GetProductString(handle, sb, sb.Capacity * 2))
                {
                    string s = sb.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(s))
                        return s;
                }
            }
            catch { }
            return null;
        }

        // ==================== Win32 P/Invoke ====================

        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_ALLCLASSES = 0x04;
        private const uint DIGCF_DEVICEINTERFACE = 0x10;
        private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
        private const uint DEVPROP_TYPE_GUID = 0x0000000D;
        private const uint DEVPROP_TYPE_STRING = 0x00000012;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;
        private const int HIDP_REPORT_TYPE_FEATURE = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SP_DEVICE_INTERFACE_DETAIL_DATA
        {
            public int cbSize;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)]
            public string DevicePath;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        private struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(2)] public byte ReportID;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(40)] public int LogicalMin;
            [FieldOffset(44)] public int LogicalMax;
            [FieldOffset(56)] public ushort UsageMin;
            [FieldOffset(58)] public ushort UsageMax;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, ref DEVPROPKEY PropertyKey,
            out uint PropertyType, byte[] PropertyBuffer, int PropertyBufferSize, out int RequiredSize, uint Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, char[] DeviceInstanceId,
            int DeviceInstanceIdSize, out int RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid,
            uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
            ref SP_DEVICE_INTERFACE_DETAIL_DATA DeviceInterfaceDetailData, int DeviceInterfaceDetailDataSize,
            out int RequiredSize, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid HidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle HidDeviceObject, out IntPtr PreparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_FreePreparsedData(IntPtr PreparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr PreparsedData, out HIDP_CAPS Capabilities);

        [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool HidD_GetProductString(SafeFileHandle HidDeviceObject, StringBuilder Buffer, int BufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetFeature(SafeFileHandle HidDeviceObject, [Out] byte[] ReportBuffer, int ReportBufferLength);

        [DllImport("hid.dll")]
        private static extern int HidP_GetValueCaps(int ReportType, [Out] HIDP_VALUE_CAPS[] ValueCaps, ref ushort ValueCapsLength, IntPtr PreparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(
            int ReportType, ushort UsagePage, ushort LinkCollection, ushort Usage,
            out uint UsageValue, IntPtr PreparsedData, byte[] Report, uint ReportLength);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
    }
}
