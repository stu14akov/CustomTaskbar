using System;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTaskbar
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3,
                          ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        public const uint ABE_BOTTOM = 3;
        public const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;
        public const int ABN_POSCHANGED = 1;

        public const int SW_HIDE = 0, SW_SHOW = 5, SW_MINIMIZE = 6, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8, SW_RESTORE = 9, SW_FORCEMINIMIZE = 11;
        public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        public const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZE = 0x01000000;
        public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
        public const uint GW_OWNER = 4, GA_ROOT = 2, GA_ROOTOWNER = 3;
        public const uint WM_GETICON = 0x7F, WM_SETICON = 0x80, WM_CLOSE = 0x10, WM_SYSCOMMAND = 0x0112;
        public const int SC_MINIMIZE = 0xF020, SC_RESTORE = 0xF120;
        public const int ICON_SMALL = 0, ICON_BIG = 1, ICON_SMALL2 = 2;
        public const int GCLP_HICON = -14, GCLP_HICONSM = -34;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero, HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_ASYNCWINDOWPOS = 0x4000;
        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
        public const uint PW_RENDERFULLCONTENT = 0x2;

        [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("user32.dll")] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll")] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr h, bool fUnknown);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int dwProcessId);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool ChangeWindowMessageFilter(uint msg, uint flags);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool EndTask(IntPtr hWnd, bool fShutDown, bool fForce);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr v);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr CopyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int idx);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }
        public struct SIZE { public int cx, cy; }
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);

        // Undocumented "Aero Peek": shows one window, fades the rest.
        [DllImport("dwmapi.dll", EntryPoint = "#113")]
        public static extern int DwmpActivateLivePreview(int peekOn, IntPtr hPeek, IntPtr hTopmost, int peekType, IntPtr reserved);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint threadId);

        /// <summary>Presses Win (+ optional key), e.g. Win+D.</summary>
        public static void WinKey(byte vk = 0)
        {
            const byte VK_LWIN = 0x5B; const uint UP = 0x2;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            if (vk != 0) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, UP, UIntPtr.Zero); }
            keybd_event(VK_LWIN, 0, UP, UIntPtr.Zero);
        }

        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool SendNotifyMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint flags);
        public const uint SPI_SETWORKAREA = 0x2F, SPI_GETWORKAREA = 0x30, SPIF_SENDCHANGE = 0x2;

        // ----- backdrop / shape -----
        [StructLayout(LayoutKind.Sequential)]
        public struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }
        [DllImport("user32.dll")] public static extern int SetWindowCompositionAttribute(IntPtr h, ref WindowCompositionAttributeData d);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [StructLayout(LayoutKind.Sequential)] public struct MARGINS { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

        // ----- misc -----
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
        public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSE_KEYBD_INPUT { public uint type; public KEYBDINPUT ki; public long pad; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
        [DllImport("user32.dll")] private static extern uint SendInput(uint n, MOUSE_KEYBD_INPUT[] inputs, int size);

        /// <summary>Короткое нажатие Alt для получения Foreground Lock, когда SetForegroundWindow и AttachThreadInput отклонены игрой.</summary>
        public static void FocusWithAltUnlock(IntPtr h)
        {
            const ushort VK_MENU = 0x12;
            const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;
            ushort scan = (ushort)MapVirtualKey(VK_MENU, 0);
            var down = new[] { new MOUSE_KEYBD_INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MENU, wScan = scan, dwFlags = KEYEVENTF_EXTENDEDKEY } } };
            var up = new[] { new MOUSE_KEYBD_INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MENU, wScan = scan, dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP } } };
            SendInput(1, down, Marshal.SizeOf<MOUSE_KEYBD_INPUT>());
            try { SetForegroundWindow(h); }
            finally { SendInput(1, up, Marshal.SizeOf<MOUSE_KEYBD_INPUT>()); }
        }

        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd;
            public POINT ptMinPosition, ptMaxPosition;
            public RECT rcNormalPosition;
        }
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromRect(ref RECT lprc, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
        [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumProc lpEnumFunc, IntPtr lParam);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        /// <summary>DPI scale (96 = 1) for the monitor that contains the point.</summary>
        public static double DpiScaleAt(int x, int y)
        {
            var pt = new POINT { X = x, Y = y };
            IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0 /*MDT_EFFECTIVE_DPI*/, out uint dx, out _) == 0 && dx > 0)
                return dx / 96.0;
            return 1;
        }
        [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);

        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int size, out int returnLength);

        public static bool IsCloaked(IntPtr h) =>
            h != IntPtr.Zero && DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int c, 4) == 0 && c != 0;

        public static string MonitorDeviceForWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !IsWindow(h)) return null;
            IntPtr mon = IntPtr.Zero;
            if (IsIconic(h))
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(h, ref wp))
                {
                    var r = wp.rcNormalPosition;
                    mon = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
                }
            }
            if (mon == IntPtr.Zero) mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return null;
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            return GetMonitorInfo(mon, ref mi) ? mi.szDevice : null;
        }

        public enum ActivateOutcome { Activated, ElevatedBlocked, Failed }

        private static readonly bool _selfElevated = QueryProcessElevated((uint)Environment.ProcessId);

        public static bool IsSelfElevated() => _selfElevated;

        public static bool IsProcessElevated(uint pid) => QueryProcessElevated(pid);

        private static bool QueryProcessElevated(uint pid)
        {
            if (pid == 0) return false;
            IntPtr p = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (p == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5;
            try
            {
                if (!OpenProcessToken(p, 0x0008 /*TOKEN_QUERY*/, out IntPtr tok))
                    return Marshal.GetLastWin32Error() == 5;
                try
                {
                    return GetTokenInformation(tok, 20 /*TokenElevation*/, out int elev, 4, out _) && elev != 0;
                }
                finally { CloseHandle(tok); }
            }
            finally { CloseHandle(p); }
        }

        public static bool IsSelfForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        public static void BringToFront(IntPtr h) => TryBringToFront(h);

        public static ActivateOutcome TryBringToFront(IntPtr h)
        {
            if (h == IntPtr.Zero || !IsWindow(h)) return ActivateOutcome.Failed;

            GetWindowThreadProcessId(h, out uint targetPid);
            bool uipiBlocked = targetPid != 0 && !_selfElevated && IsProcessElevated(targetPid);
            if (uipiBlocked)
            {
                // UIPI запрещает неадмин-процессу менять ShowWindow/Z-order/ThreadInput у окна администратора.
                // Пробуем SetForegroundWindow ровно один раз (и только если окно не свёрнуто), чтобы не мигать оранжевым.
                if (!IsIconic(h) && IsWindowVisible(h) && IsSelfForeground() && SetForegroundWindow(h))
                {
                    BringWindowToTop(h);
                    return ActivateOutcome.Activated;
                }
                return ActivateOutcome.ElevatedBlocked;
            }

            bool hung = IsHungAppWindow(h);
            if (!IsWindowVisible(h))
            {
                if (hung) ShowWindowAsync(h, SW_SHOW);
                else ShowWindow(h, SW_SHOW);
            }
            if (IsIconic(h))
            {
                if (hung) ShowWindowAsync(h, SW_RESTORE);
                else ShowWindow(h, SW_RESTORE);
            }

            if (targetPid != 0) AllowSetForegroundWindow((int)targetPid);

            if (SetForegroundWindow(h))
            {
                BringWindowToTop(h);
                return ActivateOutcome.Activated;
            }

            IntPtr fg = GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(h, out _);
            uint me = GetCurrentThreadId();

            bool attachedFg = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != me && targetThread != fgThread && AttachThreadInput(me, targetThread, true);
            bool ok = false;
            try
            {
                if (attachedFg || attachedTarget)
                {
                    ok = SetForegroundWindow(h);
                    BringWindowToTop(h);
                }
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(me, targetThread, false);
                if (attachedFg) AttachThreadInput(me, fgThread, false);
            }

            if (ok || GetForegroundWindow() == h)
                return ActivateOutcome.Activated;

            // Классический обход ForegroundLock, когда полноэкранная игра удерживает фокус.
            const byte VK_MENU = 0x12;
            keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
            keybd_event(VK_MENU, 0, 2 /*KEYEVENTF_KEYUP*/, UIntPtr.Zero);
            if (SetForegroundWindow(h))
            {
                BringWindowToTop(h);
                return ActivateOutcome.Activated;
            }

            // Если AttachThreadInput заблокирован чужим окном (напр. защитой игры), поднимаем по Z-order
            // без повторных SetForegroundWindow, чтобы не провоцировать ложное мигание.
            bool wasTopmost = (GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & 0x8 /*WS_EX_TOPMOST*/) != 0;
            if (!wasTopmost)
            {
                SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            SetWindowPos(h, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            return GetForegroundWindow() == h ? ActivateOutcome.Activated : ActivateOutcome.Failed;
        }

        /// <summary>Мягкий возврат фокуса в окно/игру при закрытии меню «Пуск» без вмешательства в AttachThreadInput и Z-order.</summary>
        public static void RestoreAndFocusForStartClose(IntPtr h)
        {
            if (h == IntPtr.Zero || !IsWindow(h)) return;
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            SetForegroundWindow(h);
        }

        /// <summary>После сворачивания активного окна передаёт фокус следующему видимому окну, а не оставляет его на панели.</summary>
        public static void FocusNextWindowAfterMinimize(IntPtr excludedHwnd)
        {
            IntPtr next = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (h == excludedHwnd || WindowTracker.Ignored.Contains(h)) return true;
                if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                if ((ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return true;
                if (GetWindowTextLength(h) == 0) return true;
                if (!GetWindowRect(h, out var r) || r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return true;
                next = h;
                return false;
            }, IntPtr.Zero);
            if (next != IntPtr.Zero) SetForegroundWindow(next);
        }

        public static void ReleaseForegroundIfSelf()
        {
            if (!IsSelfForeground()) return;
            IntPtr prog = FindWindow("Progman", null);
            if (prog != IntPtr.Zero) SetForegroundWindow(prog);
        }

        public static bool IsPopupMenuClass(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            var sb = new StringBuilder(32);
            return GetClassName(h, sb, sb.Capacity) > 0 && sb.ToString() == "#32768";
        }

        /// <summary>Лёгкий временный WH_MOUSE_LL перехватчик кликов вне всплывающего окна/меню.</summary>
        internal sealed class OutsideClickWatcher : IDisposable
        {
            private readonly System.Windows.Threading.Dispatcher _disp;
            private readonly Func<int, int, bool> _isInside;
            private readonly Action<int, int> _onOutside;
            private IntPtr _hook;
            private HookProc _proc;

            public OutsideClickWatcher(System.Windows.Threading.Dispatcher disp, Func<int, int, bool> isInside, Action<int, int> onOutside)
            {
                _disp = disp;
                _isInside = isInside;
                _onOutside = onOutside;
            }

            public void Start()
            {
                if (_hook != IntPtr.Zero) return;
                _proc ??= Callback;
                using var mod = System.Diagnostics.Process.GetCurrentProcess().MainModule;
                _hook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, _proc, GetModuleHandle(mod.ModuleName), 0);
            }

            public void Stop()
            {
                if (_hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
            }

            private IntPtr Callback(int code, IntPtr w, IntPtr l)
            {
                const int WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
                int msg = (int)w;
                if (code >= 0 && (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN))
                {
                    int x = Marshal.ReadInt32(l, 0);
                    int y = Marshal.ReadInt32(l, 4);
                    if (!_isInside(x, y))
                        _disp.BeginInvoke(() => _onOutside(x, y));
                }
                return CallNextHookEx(_hook, code, w, l);
            }

            public void Dispose() => Stop();
        }

        public static string GetTitle(IntPtr h)
        {
            int len = GetWindowTextLength(h);
            if (len <= 0) return "";
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static bool IsDesktopShellWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            var sb = new StringBuilder(64);
            if (GetClassName(h, sb, sb.Capacity) <= 0) return false;
            string cls = sb.ToString();
            return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
        }

        public static string GetProcessPath(IntPtr h)
        {
            GetWindowThreadProcessId(h, out uint pid);
            return GetProcessPathByPid(pid);
        }

        public static string GetProcessPathByPid(uint pid)
        {
            if (pid == 0) return null;
            IntPtr p = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (p == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(p, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(p); }
        }

        /// <summary>
        /// Возвращает реальный PID окна (для UWP-окон внутри ApplicationFrameHost находит PID дочернего CoreWindow).
        /// </summary>
        public static uint GetRealWindowProcessId(IntPtr hwnd, out string processPath)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            processPath = GetProcessPathByPid(pid);
            if (!string.IsNullOrEmpty(processPath) &&
                string.Equals(System.IO.Path.GetFileNameWithoutExtension(processPath), "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                uint realPid = 0;
                string realPath = null;
                EnumChildWindows(hwnd, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out uint cpid);
                    if (cpid != 0 && cpid != pid)
                    {
                        string cp = GetProcessPathByPid(cpid);
                        if (!string.IsNullOrEmpty(cp) &&
                            !string.Equals(System.IO.Path.GetFileNameWithoutExtension(cp), "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        {
                            realPid = cpid;
                            realPath = cp;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
                if (realPid != 0)
                {
                    processPath = realPath;
                    return realPid;
                }
            }
            return pid;
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void _VtblGap1_12();
            [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellView ppshv);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            void _VtblGap1_12();
            [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
            int ImpersonationLevel, int TokenType, out IntPtr phNewToken);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFO { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr hToken, uint dwLogonFlags, string lpApplicationName, string lpCommandLine,
            uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFOW lpStartupInfo, out PROCESS_INFO lpProcessInformation);

        /// <summary>
        /// Запускает процесс с обычным пользовательским токеном (Medium Integrity) от explorer.exe
        /// через DuplicateTokenEx + CreateProcessWithTokenW (надёжно работает на Windows 10/11 без COM).
        /// </summary>
        private static bool LaunchUnelevatedViaShellToken(string file, string args, string workingDir, int showCmd)
        {
            IntPtr hShellProc = IntPtr.Zero, hShellTok = IntPtr.Zero, hPrimaryTok = IntPtr.Zero;
            try
            {
                IntPtr shellWnd = GetShellWindow();
                if (shellWnd == IntPtr.Zero) return false;
                GetWindowThreadProcessId(shellWnd, out uint shellPid);
                if (shellPid == 0) return false;

                hShellProc = OpenProcess(0x0400 /*PROCESS_QUERY_INFORMATION*/, false, shellPid);
                if (hShellProc == IntPtr.Zero) return false;
                if (!OpenProcessToken(hShellProc, 0x0002 /*TOKEN_DUPLICATE*/ | 0x0008 /*TOKEN_QUERY*/, out hShellTok)) return false;

                // TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID
                const uint TOKEN_LAUNCH_RIGHTS = 0x0001 | 0x0002 | 0x0008 | 0x0080 | 0x0100;
                if (!DuplicateTokenEx(hShellTok, TOKEN_LAUNCH_RIGHTS, IntPtr.Zero, 2 /*SecurityImpersonation*/, 1 /*TokenPrimary*/, out hPrimaryTok))
                    return false;

                string cmd = string.IsNullOrWhiteSpace(args) ? $"\"{file}\"" : $"\"{file}\" {args}";
                var si = new STARTUPINFOW
                {
                    cb = Marshal.SizeOf<STARTUPINFOW>(),
                    lpDesktop = @"winsta0\default", // интерактивный рабочий стол: мост должен уметь нажимать медиа-клавиши
                    dwFlags = 0x1 /*STARTF_USESHOWWINDOW*/,
                    wShowWindow = (short)showCmd
                };
                uint flags = showCmd == 0 ? 0x08000000u /*CREATE_NO_WINDOW*/ : 0u;
                string dir = string.IsNullOrWhiteSpace(workingDir) ? null : workingDir;
                if (!CreateProcessWithTokenW(hPrimaryTok, 0, file, cmd, flags, IntPtr.Zero, dir, ref si, out var pi))
                    return false;

                CloseHandle(pi.hProcess);
                CloseHandle(pi.hThread);
                return true;
            }
            catch { return false; }
            finally
            {
                if (hPrimaryTok != IntPtr.Zero) CloseHandle(hPrimaryTok);
                if (hShellTok != IntPtr.Zero) CloseHandle(hShellTok);
                if (hShellProc != IntPtr.Zero) CloseHandle(hShellProc);
            }
        }

        /// <summary>Запускает приложение с обычными правами через токен explorer.exe (чтобы при запуске панели от админа браузеры/игры/Telegram и SMTC-мост работали в обычном токене).</summary>
        public static bool LaunchUnelevated(string file, string args = "", string workingDir = "", int showCmd = 1)
        {
            // Для .exe сначала используем прямой Win32-запуск через токен explorer.exe (быстрее и надёжнее COM ShellWindows).
            if (_selfElevated && !string.IsNullOrWhiteSpace(file) &&
                file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                System.IO.File.Exists(file) &&
                LaunchUnelevatedViaShellToken(file, args, workingDir, showCmd))
            {
                return true;
            }

            if (System.Threading.Thread.CurrentThread.GetApartmentState() != System.Threading.ApartmentState.STA)
            {
                bool ok = false;
                var t = new System.Threading.Thread(() => ok = LaunchUnelevatedCore(file, args, workingDir, showCmd))
                {
                    IsBackground = true
                };
                t.SetApartmentState(System.Threading.ApartmentState.STA);
                t.Start();
                t.Join(3000);
                return ok;
            }
            return LaunchUnelevatedCore(file, args, workingDir, showCmd);
        }

        private static bool LaunchUnelevatedCore(string file, string args, string workingDir, int showCmd)
        {
            try
            {
                var swType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
                if (swType == null) return false;
                dynamic sw = Activator.CreateInstance(swType);
                int hwnd;
                object disp = sw.FindWindowSW(Type.Missing, Type.Missing, 8 /*SWC_DESKTOP*/, out hwnd, 1 /*SWFO_NEEDDISPATCH*/);
                if (disp == null)
                    disp = sw.FindWindowSW(0, Type.Missing, 8 /*SWC_DESKTOP*/, out hwnd, 1 /*SWFO_NEEDDISPATCH*/);
                if (disp is not IServiceProvider sp) return false;
                Guid topBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
                Guid iShellBrowser = new("000214E2-0000-0000-C000-000000000046");
                if (sp.QueryService(ref topBrowser, ref iShellBrowser, out object browserObj) != 0 || browserObj is not IShellBrowser sb)
                    return false;
                if (sb.QueryActiveShellView(out var view) != 0 || view == null) return false;
                Guid iDispatch = new("00020400-0000-0000-C000-000000000046");
                if (view.GetItemObject(0 /*SVGIO_BACKGROUND*/, ref iDispatch, out object folderDisp) != 0 || folderDisp == null)
                    return false;
                dynamic folderView = folderDisp;
                dynamic shellDisp = folderView.Application;
                if (shellDisp == null) return false;
                shellDisp.ShellExecute(file, args ?? "", workingDir ?? "", "", showCmd);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Отправляет системную медиа-клавишу (0xB3 PlayPause, 0xB0 Next, 0xB1 Prev) так же, как в Island (EXTENDEDKEY без дублирования).</summary>
        public static void SendMediaKey(byte vk)
        {
            keybd_event(vk, 0, 1 /*KEYEVENTF_EXTENDEDKEY*/, UIntPtr.Zero);
            keybd_event(vk, 0, 3 /*KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP*/, UIntPtr.Zero);
        }

        /// <summary>Отправляет WM_APPCOMMAND напрямую в окна указанного процесса (не затрагивая другие SMTC-плееры вроде Яндекс Музыки).</summary>
        public static bool PostMediaAppCommand(string processName, int appCommand)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            const uint WM_APPCOMMAND = 0x0319;
            IntPtr lParam = (IntPtr)(appCommand << 16);
            string target = processName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);

            bool sent = false;
            for (int pass = 0; pass < 2 && !sent; pass++)
            {
                bool requireVisible = pass == 0;
                EnumWindows((w, _) =>
                {
                    if (requireVisible && !IsWindowVisible(w)) return true;
                    GetRealWindowProcessId(w, out string path);
                    if (string.IsNullOrEmpty(path)) return true;
                    string proc = System.IO.Path.GetFileNameWithoutExtension(path);
                    if (!string.Equals(proc, target, StringComparison.OrdinalIgnoreCase)) return true;

                    PostMessage(w, WM_APPCOMMAND, w, lParam);
                    sent = true;
                    EnumChildWindows(w, (child, _) =>
                    {
                        PostMessage(child, WM_APPCOMMAND, child, lParam);
                        return true;
                    }, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
            }
            return sent;
        }

        /// <summary>Переносит окно на указанный монитор с сохранением размера или состояния Maximized.</summary>
        public static void MoveWindowToScreen(IntPtr h, System.Windows.Forms.Screen targetScreen)
        {
            if (h == IntPtr.Zero || targetScreen == null || !IsWindow(h)) return;
            var cur = System.Windows.Forms.Screen.FromHandle(h);
            if (string.Equals(cur.DeviceName, targetScreen.DeviceName, StringComparison.OrdinalIgnoreCase))
                return;

            bool maximized = IsZoomed(h);
            if (maximized) ShowWindow(h, SW_RESTORE);

            if (!GetWindowRect(h, out var r)) return;
            var wa = targetScreen.WorkingArea;
            int w = Math.Min(Math.Max(200, r.Right - r.Left), Math.Max(200, wa.Width));
            int hitH = Math.Min(Math.Max(150, r.Bottom - r.Top), Math.Max(150, wa.Height));
            int x = wa.Left + Math.Max(0, (wa.Width - w) / 2);
            int y = wa.Top + Math.Max(0, (wa.Height - hitH) / 2);

            const uint SWP_NOZORDER = 0x0004;
            SetWindowPos(h, IntPtr.Zero, x, y, w, hitH, SWP_NOZORDER | SWP_NOACTIVATE);
            if (maximized) ShowWindow(h, 3 /*SW_MAXIMIZE*/);
        }

        /// <summary>Единый запуск ярлыков, UWP (shell:AppsFolder) и URI без лишнего наследования прав администратора.</summary>
        public static void LaunchShellTarget(string target, string args = "", bool asAdmin = false)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            bool isShell = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
            bool isUri = target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            if (!asAdmin && _selfElevated)
            {
                string file = isShell ? "explorer.exe" : target;
                string finalArgs = isShell ? target : (args ?? "");
                string dir = !isShell && !isUri ? (System.IO.Path.GetDirectoryName(target) ?? "") : "";
                if (LaunchUnelevated(file, finalArgs, dir)) return;
                // Fallback через explorer.exe с обычным токеном, чтобы .lnk/URI/папки не наследовали права администратора
                string exp = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (LaunchUnelevatedViaShellToken(exp, $"\"{target}\"", "", 1)) return;
            }

            if (isShell)
                System.Diagnostics.Process.Start("explorer.exe", target);
            else if (isUri)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target, args ?? "")
                {
                    UseShellExecute = true,
                    Verb = asAdmin ? "runas" : ""
                });
        }

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, System.Text.StringBuilder lpszFile, uint cch);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        public static void EnableAdminDrop(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            ChangeWindowMessageFilterEx(hwnd, 0x0233 /*WM_DROPFILES*/, 1, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, 0x0049 /*WM_COPYGLOBALDATA*/, 1, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, 0x004A /*WM_COPYDATA*/, 1, IntPtr.Zero);
            DragAcceptFiles(hwnd, true);
        }

        public static string[] ReadDroppedPaths(IntPtr hDrop)
        {
            try
            {
                uint count = DragQueryFile(hDrop, 0xFFFFFFFFu, null, 0);
                var list = new System.Collections.Generic.List<string>((int)count);
                var sb = new System.Text.StringBuilder(1024);
                for (uint i = 0; i < count; i++)
                {
                    sb.Clear();
                    if (DragQueryFile(hDrop, i, sb, (uint)sb.Capacity) > 0)
                        list.Add(sb.ToString());
                }
                return list.ToArray();
            }
            catch { return Array.Empty<string>(); }
            finally { DragFinish(hDrop); }
        }

        // ----- display affinity (exclude from capture / screenshots / streams) -----
        public const uint WDA_NONE = 0x00000000;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        /// <summary>Скрывает или возвращает окно текущего процесса при захвате экрана (OBS, Discord, скриншоты).</summary>
        public static void ApplyCaptureExclusion(IntPtr hwnd, bool exclude)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
            if (!SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE))
                App.Log("SetWindowDisplayAffinity failed: " + Marshal.GetLastWin32Error());
        }

        public static void ApplyVisualCaptureExclusion(System.Windows.Media.Visual visual, bool exclude)
        {
            if (visual != null && System.Windows.PresentationSource.FromVisual(visual) is System.Windows.Interop.HwndSource src)
                ApplyCaptureExclusion(src.Handle, exclude);
        }
    }
}
