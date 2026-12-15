using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace CustomTaskbar
{
    /// <summary>
    /// Sits in front of the window that receives ITaskbarList calls from apps (progress, overlay,
    /// thumbnail toolbar buttons...). Forwards everything to ManagedShell and lets us see what it ignores.
    /// </summary>
    internal class TaskbandProxy
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr h, string name, IntPtr v);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        private delegate bool PropEnumProcEx(IntPtr h, IntPtr name, IntPtr data, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int EnumPropsEx(IntPtr h, PropEnumProcEx cb, IntPtr param);

        private HwndSource _src;
        private IntPtr _target;          // ManagedShell's receiver
        /// <summary>Write every message to taskband.txt (diagnostics; off normally).</summary>
        public bool Logging { get; set; } = File.Exists(Path.Combine(Theme.Folder, "debug-taskband"));
        public event Func<int, IntPtr, IntPtr, IntPtr?> Message; // return a result to swallow

        private static readonly string LogFile = Path.Combine(Theme.Folder, "taskband.txt");
        private static void Log(string s) { try { File.AppendAllText(LogFile, $"{DateTime.Now:HH:mm:ss.fff} {s}\n"); } catch { } }

        public static IntPtr OurTray()
        {
            uint self = (uint)Environment.ProcessId;
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == self) return h;
            }
            return IntPtr.Zero;
        }

        public bool Install()
        {
            if (Logging) try { File.Delete(LogFile); } catch { }
            IntPtr tray = OurTray();
            if (tray == IntPtr.Zero) { Log("no tray window of ours"); return false; }

            if (Logging)
            {
                var props = new List<string>();
                EnumPropsEx(tray, (h, name, data, p) =>
                {
                    string n = (long)name > 0xFFFF ? Marshal.PtrToStringUni(name) : "#" + (long)name;
                    props.Add($"{n}={data}");
                    return true;
                }, IntPtr.Zero);
                Log("tray " + tray + " props: " + string.Join(", ", props));
            }

            _target = GetProp(tray, "TaskbandHWND");
            if (_target == IntPtr.Zero) { Log("TaskbandHWND not set"); return false; }

            _src = new HwndSource(new HwndSourceParameters("CustomTaskbarTaskband") { ParentWindow = new IntPtr(-3) /*message-only*/ });
            _src.AddHook(WndProc);
            SetProp(tray, "TaskbandHWND", _src.Handle);
            if (Logging) Log($"proxy {_src.Handle} -> {_target}");
            return true;
        }

        public void Dispose()
        {
            try
            {
                IntPtr tray = OurTray();
                if (tray != IntPtr.Zero && _target != IntPtr.Zero && _src != null && GetProp(tray, "TaskbandHWND") == _src.Handle)
                    SetProp(tray, "TaskbandHWND", _target);
            }
            catch { }
            try { _src?.RemoveHook(WndProc); _src?.Dispose(); } catch { }
            _src = null;
            _target = IntPtr.Zero;
        }

        [DllImport("shlwapi.dll", EntryPoint = "#8")] public static extern IntPtr SHLockShared(IntPtr hData, uint pid);
        [DllImport("shlwapi.dll", EntryPoint = "#9")] public static extern bool SHUnlockShared(IntPtr p);
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public IntPtr RegionSize;
            public uint State, Protect, Type;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr VirtualQuery(IntPtr a, out MEMORY_BASIC_INFORMATION m, IntPtr len);

        /// <summary>Maps the shared-memory block an app sent and returns it (hex) — for working out the format.</summary>
        private static string DumpShared(IntPtr hwnd, IntPtr handle)
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            IntPtr p = SHLockShared(handle, pid);
            if (p == IntPtr.Zero) return $"(lock failed, pid {pid})";
            try
            {
                VirtualQuery(p, out var mbi, (IntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>());
                long avail = (long)mbi.BaseAddress + (long)mbi.RegionSize - (long)p;
                int n = (int)Math.Min(avail, 2400);
                var sb = new StringBuilder($"[{avail} bytes] ");
                for (int i = 0; i < n; i++) sb.Append(Marshal.ReadByte(p, i).ToString("X2"));
                return sb.ToString();
            }
            finally { SHUnlockShared(p); }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (Logging && (msg >= 0x400 || msg == 0x4A))
            {
                var sb = new StringBuilder($"msg=0x{msg:X} (WM_USER+{msg - 0x400}) w={w} l={l}");
                if (msg == 0x4A && l != IntPtr.Zero)
                {
                    long dw = Marshal.ReadIntPtr(l).ToInt64();
                    int cb = Marshal.ReadInt32(l, IntPtr.Size);
                    IntPtr data = Marshal.ReadIntPtr(l, IntPtr.Size * 2);
                    sb.Append($" COPYDATA dw={dw} cb={cb} bytes=");
                    int n = Math.Min(cb, 1200);
                    for (int i = 0; i < n; i++) sb.Append(Marshal.ReadByte(data, i).ToString("X2"));
                }
                if (msg >= 0x44C && msg <= 0x450 && l != IntPtr.Zero) sb.Append(" SHARED=" + DumpShared(w, l));
                Log(sb.ToString());
            }
            ThumbButtons.Handle(msg, w, l); // read thumbnail toolbar buttons, then still forward
            var r = Message?.Invoke(msg, w, l);
            handled = true;
            if (r.HasValue) return r.Value;
            return SendMessage(_target, msg, w, l);
        }
    }
}
