using System;
using System.Runtime.InteropServices;

namespace CustomTaskbar
{
    /// <summary>Master volume of the default speakers (Core Audio).</summary>
    internal static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr p);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr p);
            [PreserveSig] int GetChannelCount(out uint c);
            [PreserveSig] int SetMasterVolumeLevel(float l, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float l, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float l);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float l);
            [PreserveSig] int SetChannelVolumeLevel(uint ch, float l, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float l, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint ch, out float l);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float l);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        /// <summary>Volume 0..100 and mute; null if there are no speakers.</summary>
        public static (int volume, bool muted)? Get()
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object raw = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out dev) != 0 || dev == null) return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out raw) != 0 || raw is not IAudioEndpointVolume ep) return null;
                ep.GetMasterVolumeLevelScalar(out float v);
                ep.GetMute(out bool m);
                return ((int)Math.Round(v * 100), m);
            }
            catch { return null; }
            finally
            {
                if (raw != null && Marshal.IsComObject(raw)) Marshal.FinalReleaseComObject(raw);
                if (dev != null && Marshal.IsComObject(dev)) Marshal.FinalReleaseComObject(dev);
                if (en != null && Marshal.IsComObject(en)) Marshal.FinalReleaseComObject(en);
            }
        }

        public static void Change(int delta)
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object raw = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out dev) != 0 || dev == null) return;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out raw) != 0 || raw is not IAudioEndpointVolume ep) return;
                var ctx = Guid.Empty;
                ep.GetMasterVolumeLevelScalar(out float v);
                float nv = Math.Clamp(v + delta / 100f, 0f, 1f);
                ep.SetMasterVolumeLevelScalar(nv, ref ctx);
                if (nv > 0) ep.SetMute(false, ref ctx);
            }
            catch { }
            finally
            {
                if (raw != null && Marshal.IsComObject(raw)) Marshal.FinalReleaseComObject(raw);
                if (dev != null && Marshal.IsComObject(dev)) Marshal.FinalReleaseComObject(dev);
                if (en != null && Marshal.IsComObject(en)) Marshal.FinalReleaseComObject(en);
            }
        }
    }
}
