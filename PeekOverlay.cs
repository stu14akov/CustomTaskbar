using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CustomTaskbar
{
    /// <summary>
    /// Our own "peek": a full-screen layer showing the desktop with just one window on it
    /// (live DWM thumbnails). Unlike Windows' built-in peek, our bar and the preview stay on top.
    /// </summary>
    public class PeekOverlay : Window
    {
        private IntPtr _hwnd, _desktopThumb, _windowThumb;
        private readonly DispatcherTimer _fade = new() { Interval = TimeSpan.FromMilliseconds(15) };
        private DateTime _fadeStart;
        private Native.RECT _target;
        public bool Animations { get; set; } = true;

        public PeekOverlay()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Black;
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                // tool window, no focus, clicks pass through
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE,
                    (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x20 /*WS_EX_TRANSPARENT*/));
            };
            new WindowInteropHelper(this).EnsureHandle();
            _fade.Tick += (_, _) => FadeStep();
            Closed += (_, _) => Release();
        }

        /// <summary>Shows only <paramref name="target"/> (or just the desktop when Zero), then raises <paramref name="keepOnTop"/>.</summary>
        public void ShowPeek(IntPtr target, params IntPtr[] keepOnTop)
        {
            Release();
            // All monitors together (the desktop window spans them too).
            var all = System.Windows.Forms.SystemInformation.VirtualScreen;
            int sw = all.Width, sh = all.Height;
            if (!IsVisible) Show();
            Native.ApplyCaptureExclusion(_hwnd, TaskbarHost.Theme?.ExcludeFromCapture == true);
            for (int pass = 0; pass < 2; pass++) // second pass: WPF may resize on a DPI change
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, all.Left, all.Top, sw, sh, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

            // Desktop (wallpaper + icons)
            IntPtr desktop = Native.FindWindow("Progman", null);
            if (desktop != IntPtr.Zero && Native.DwmRegisterThumbnail(_hwnd, desktop, out _desktopThumb) == 0)
                SetThumb(_desktopThumb, new Native.RECT { Left = 0, Top = 0, Right = sw, Bottom = sh }, 255);

            // The window itself, exactly where it is on screen
            if (target != IntPtr.Zero && Native.DwmRegisterThumbnail(_hwnd, target, out _windowThumb) == 0)
            {
                Native.GetWindowRect(target, out _target); // thumbnail source = whole window rect
                _target.Left -= all.Left; _target.Right -= all.Left; // screen -> overlay coordinates
                _target.Top -= all.Top; _target.Bottom -= all.Top;
                SetThumb(_windowThumb, _target, 255, sourceFull: true);
            }

            // Bars on all monitors first, then the requested windows (preview above its bar).
            foreach (var h in WindowTracker.Ignored)
                Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x1 | 0x2 | Native.SWP_NOACTIVATE);
            foreach (var h in keepOnTop)
                if (h != IntPtr.Zero)
                    Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x1 | 0x2 | Native.SWP_NOACTIVATE);

            if (Animations) { _fadeStart = DateTime.Now; FadeStep(); _fade.Start(); }
        }

        private void FadeStep()
        {
            double t = Math.Min(1, (DateTime.Now - _fadeStart).TotalMilliseconds / 140);
            byte a = (byte)(255 * t);
            var all = System.Windows.Forms.SystemInformation.VirtualScreen;
            int sw = all.Width, sh = all.Height;
            if (_desktopThumb != IntPtr.Zero) SetThumb(_desktopThumb, new Native.RECT { Right = sw, Bottom = sh }, a);
            if (_windowThumb != IntPtr.Zero) SetThumb(_windowThumb, _target, 255, sourceFull: true);
            if (t >= 1) _fade.Stop();
        }

        private static void SetThumb(IntPtr thumb, Native.RECT dest, byte opacity, bool sourceFull = false)
        {
            var p = new Native.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 | 0x8 | 0x10,
                rcDestination = dest,
                opacity = opacity,
                fVisible = true,
                fSourceClientAreaOnly = false
            };
            Native.DwmUpdateThumbnailProperties(thumb, ref p);
        }

        private void Release()
        {
            _fade.Stop();
            if (_desktopThumb != IntPtr.Zero) { Native.DwmUnregisterThumbnail(_desktopThumb); _desktopThumb = IntPtr.Zero; }
            if (_windowThumb != IntPtr.Zero) { Native.DwmUnregisterThumbnail(_windowThumb); _windowThumb = IntPtr.Zero; }
        }

        public void HidePeek()
        {
            Release();
            if (IsVisible) Hide();
        }
    }
}
