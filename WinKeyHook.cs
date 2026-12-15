using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CustomTaskbar
{
    /// <summary>
    /// Win pressed and released on its own → our Start instead of Windows'.
    /// Win+anything (Win+D, Win+E, Win+Shift+S...) is left completely alone.
    /// </summary>
    internal static class WinKeyHook
    {
        private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public KEYBDINPUT ki; public long pad; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
        [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

        private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_MASK = 0xE8; // 0xE8 = unassigned key
        private const uint LLKHF_INJECTED = 0x10, KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;

        private static IntPtr _hook;
        private static HookProc _proc; // keep alive
        private static bool _winDown, _combo;

        public static bool Enabled { get; set; }
        public static bool NumberShortcutsEnabled { get; set; }
        public static event Action WinPressedAlone;
        public static event Action<int> WinNumberPressed;

        public static void Install()
        {
            if (_hook != IntPtr.Zero) return;
            _proc = Callback;
            using var mod = Process.GetCurrentProcess().MainModule;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(mod.ModuleName), 0);
            if (_hook == IntPtr.Zero) App.Log("Win key hook failed: " + Marshal.GetLastWin32Error());
        }

        public static void Uninstall()
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        private static IntPtr Callback(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(l);
                uint flags = (uint)Marshal.ReadInt32(l, 8);
                int msg = (int)w;
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                bool injected = (flags & LLKHF_INJECTED) != 0;

                if (!injected && (vk == VK_LWIN || vk == VK_RWIN))
                {
                    if (down)
                    {
                        if (!_winDown) { _winDown = true; _combo = false; }
                    }
                    else if (up && _winDown)
                    {
                        _winDown = false;
                        if (!_combo && Enabled)
                        {
                            // Tell Windows "Win was used in a combo" (an unassigned key), then release Win:
                            // Windows' Start doesn't open, ours does.
                            var inputs = new[]
                            {
                                Key(VK_MASK, 0), Key(VK_MASK, KEYEVENTF_KEYUP), Key((ushort)vk, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP)
                            };
                            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
                            WinPressedAlone?.Invoke();
                            return (IntPtr)1; // swallow the real Win-up (we sent our own)
                        }
                    }
                }
                else
                {
                    if (_winDown && (GetAsyncKeyState(VK_LWIN) & 0x8000) == 0 && (GetAsyncKeyState(VK_RWIN) & 0x8000) == 0)
                    {
                        _winDown = false;
                        _combo = false;
                    }
                    if (_winDown && down && vk != VK_MASK)
                    {
                        if (NumberShortcutsEnabled && vk >= 0x31 && vk <= 0x39)
                        {
                            _combo = true;
                            var mask = new[] { Key(VK_MASK, 0), Key(VK_MASK, KEYEVENTF_KEYUP) };
                            SendInput((uint)mask.Length, mask, Marshal.SizeOf<INPUT>());
                            WinNumberPressed?.Invoke(vk - 0x30);
                            return (IntPtr)1;
                        }
                        _combo = true; // Win+something: leave to Windows
                    }
                }
            }
            return CallNextHookEx(_hook, code, w, l);
        }

        private static INPUT Key(ushort vk, uint flags) => new()
        {
            type = 1, // INPUT_KEYBOARD
            ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)Native.MapVirtualKey(vk, 0), dwFlags = flags }
        };
    }
}
