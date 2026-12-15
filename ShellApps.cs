using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomTaskbar
{
    /// <summary>Installed apps from shell:AppsFolder (incl. Store apps) and their real icons.</summary>
    internal static class ShellApps
    {
        private static volatile Dictionary<string, string> _apps;
        private static readonly System.Threading.ManualResetEventSlim _loadDone = new(false);
        private static int _preloading;

        public static bool IsReady => _apps != null;

        /// <summary>Асинхронно предзагружает shell:AppsFolder на выделенном STA-потоке (COM Shell.Application требует STA).</summary>
        public static void PreloadAsync(Action onReady = null)
        {
            if (_apps != null) { onReady?.Invoke(); return; }
            if (System.Threading.Interlocked.CompareExchange(ref _preloading, 1, 0) != 0)
            {
                if (onReady != null)
                {
                    System.Threading.Tasks.Task.Run(() => { _loadDone.Wait(5000); onReady(); });
                }
                return;
            }

            var th = new System.Threading.Thread(() =>
            {
                try { LoadInternal(); }
                finally
                {
                    _loadDone.Set();
                    try { onReady?.Invoke(); } catch { }
                }
            }) { IsBackground = true };
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.Start();
        }

        /// <summary>Display name -> AppUserModelID.</summary>
        public static Dictionary<string, string> All()
        {
            var cached = _apps;
            if (cached != null) return cached;
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA &&
                System.Threading.Interlocked.CompareExchange(ref _preloading, 1, 0) == 0)
            {
                try { return LoadInternal(); }
                finally { _loadDone.Set(); }
            }
            PreloadAsync();
            _loadDone.Wait(4000);
            return _apps ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> LoadInternal()
        {
            var existing = _apps;
            if (existing != null) return existing;
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object shellObj = null, folderObj = null, itemsObj = null;
            try
            {
                shellObj = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic shell = shellObj;
                folderObj = shell.NameSpace("shell:AppsFolder");
                dynamic folder = folderObj;
                itemsObj = folder.Items();
                foreach (dynamic item in (System.Collections.IEnumerable)itemsObj)
                {
                    try
                    {
                        string name = item.Name, path = item.Path;
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(path) && !dict.ContainsKey(name))
                            dict[name] = path;
                    }
                    finally
                    {
                        if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                    }
                }
            }
            catch { }
            finally
            {
                if (itemsObj != null && Marshal.IsComObject(itemsObj)) Marshal.ReleaseComObject(itemsObj);
                if (folderObj != null && Marshal.IsComObject(folderObj)) Marshal.ReleaseComObject(folderObj);
                if (shellObj != null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
            }
            _apps = dict;
            return dict;
        }

        // ----- AppUserModelID of a window (what Windows uses to group buttons and pick icons) -----

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint c);
            [PreserveSig] int GetAt(uint i, out PROPERTYKEY k);
            [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT v);

        public static string GetAppId(IntPtr hwnd)
        {
            IPropertyStore store = null;
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null) return null;
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                if (store.GetValue(ref key, out var pv) != 0) return null;
                string id = pv.vt == 31 /*VT_LPWSTR*/ ? Marshal.PtrToStringUni(pv.p) : null;
                PropVariantClear(ref pv);
                return string.IsNullOrWhiteSpace(id) ? null : id;
            }
            catch { return null; }
            finally
            {
                try { if (store != null) Marshal.ReleaseComObject(store); } catch { }
            }
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(Native.SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);

        /// <summary>Icon for a file path or "shell:AppsFolder\AUMID", without shortcut overlay.</summary>
        // The shell returns straight (non-premultiplied) alpha; treating it as premultiplied gave a white fringe.
        public static ImageSource GetIcon(string parsingName, int size = 32, bool premultiplied = false)
        {
            IntPtr hbm = IntPtr.Zero;
            IShellItemImageFactory factory = null;
            try
            {
                SHCreateItemFromParsingName(parsingName, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
                const int SIIGBF_ICONONLY = 0x4, SIIGBF_BIGGERSIZEOK = 0x1;
                if (factory.GetImage(new Native.SIZE { cx = size, cy = size }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0 || hbm == IntPtr.Zero)
                    return null;

                var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
                var px = new byte[size * size * 4];
                IntPtr dc = GetDC(IntPtr.Zero);
                GetDIBits(dc, hbm, 0, (uint)size, px, ref bmi, 0);
                ReleaseDC(IntPtr.Zero, dc);

                bool anyAlpha = false;
                for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
                if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;

                var src = BitmapSource.Create(size, size, 96, 96, premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, px, size * 4);
                src.Freeze();
                return src;
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (factory != null && Marshal.IsComObject(factory)) Marshal.ReleaseComObject(factory);
            }
        }
    }
}
