using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomTaskbar
{
    /// <summary>One button an app put into its taskbar preview (ITaskbarList3::ThumbBarAddButtons).</summary>
    public class ThumbButton
    {
        public uint Id;
        public ImageSource Icon;
        public string Tip;
        public uint Flags; // THBF_*: 1 disabled, 2 dismiss on click, 4 no background, 8 hidden, 0x10 non-interactive

        public bool Disabled => (Flags & 1) != 0;
        public bool DismissOnClick => (Flags & 2) != 0;
        public bool NoBackground => (Flags & 4) != 0;
        public bool Hidden => (Flags & 8) != 0;
        public bool NonInteractive => (Flags & 0x10) != 0;
    }

    /// <summary>
    /// Thumbnail toolbar buttons of every window, for all apps at once.
    /// Apps send them to the taskbar as WM_USER+76 (add) / +77 (update) with a shared-memory block:
    /// uint count, then per button: mask, id, bitmap, hIcon (32-bit), tip (260 WCHAR), flags  = 540 bytes.
    /// </summary>
    internal static class ThumbButtons
    {
        private const int WM_ADD = 0x400 + 76, WM_UPDATE = 0x400 + 77;
        private const int Stride = 540;
        private const uint THB_BITMAP = 1, THB_ICON = 2, THB_TOOLTIP = 4, THB_FLAGS = 8;

        private static readonly Dictionary<IntPtr, List<ThumbButton>> _byWindow = new();
        public static event Action<IntPtr> Changed;

        public static IReadOnlyList<ThumbButton> For(IntPtr hwnd) =>
            _byWindow.TryGetValue(hwnd, out var l) ? l.Where(b => !b.Hidden).ToList() : Array.Empty<ThumbButton>();

        /// <summary>Called by the taskband proxy for every message; returns true if it was a thumb-bar message.</summary>
        public static bool Handle(int msg, IntPtr w, IntPtr l)
        {
            if ((msg != WM_ADD && msg != WM_UPDATE) || w == IntPtr.Zero || l == IntPtr.Zero) return false;
            try
            {
                Native.GetWindowThreadProcessId(w, out uint pid);
                IntPtr p = TaskbandProxy.SHLockShared(l, pid);
                if (p == IntPtr.Zero) return false;
                try
                {
                    int count = Marshal.ReadInt32(p);
                    if (count < 0 || count > 7) return false; // Windows allows max 7 buttons
                    if (msg == WM_ADD || !_byWindow.ContainsKey(w)) _byWindow[w] = new List<ThumbButton>();
                    var list = _byWindow[w];
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr b = p + 4 + i * Stride;
                        uint mask = (uint)Marshal.ReadInt32(b);
                        uint id = (uint)Marshal.ReadInt32(b, 4);
                        IntPtr hIcon = (IntPtr)(uint)Marshal.ReadInt32(b, 12);
                        string tip = Marshal.PtrToStringUni(b + 16, 260) ?? "";
                        int nul = tip.IndexOf('\0');
                        if (nul >= 0) tip = tip.Substring(0, nul);
                        uint flags = (uint)Marshal.ReadInt32(b, 16 + 520);

                        var btn = list.FirstOrDefault(x => x.Id == id);
                        if (btn == null) { btn = new ThumbButton { Id = id }; list.Add(btn); }
                        if ((mask & THB_ICON) != 0) btn.Icon = IconFromHandle(hIcon);
                        if ((mask & THB_TOOLTIP) != 0) btn.Tip = tip;
                        if ((mask & THB_FLAGS) != 0) btn.Flags = flags;
                    }
                }
                finally { TaskbandProxy.SHUnlockShared(p); }
                Changed?.Invoke(w);
            }
            catch (Exception ex) { App.Log("thumbbar parse: " + ex.Message); }
            return true;
        }

        private static ImageSource IconFromHandle(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            try
            {
                // Copy now: the app may destroy or reuse the icon later.
                var src = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        public static void Click(IntPtr hwnd, ThumbButton b)
        {
            const int WM_COMMAND = 0x111, THBN_CLICKED = 0x1800;
            Native.PostMessage(hwnd, (uint)WM_COMMAND, (IntPtr)((THBN_CLICKED << 16) | (int)(b.Id & 0xFFFF)), IntPtr.Zero);
        }

        public static void Forget(IntPtr hwnd) => _byWindow.Remove(hwnd);

        public static void PruneDead()
        {
            if (_byWindow.Count == 0) return;
            foreach (var h in _byWindow.Keys.Where(hwnd => !Native.IsWindow(hwnd)).ToList())
                _byWindow.Remove(h);
        }
    }
}
