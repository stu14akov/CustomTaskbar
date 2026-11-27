using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTaskbar
{
    /// <summary>Diagnostics: "--thumbbar-test" opens a window that adds 3 thumbnail toolbar buttons (like Discord).</summary>
    internal static class ThumbTest
    {
        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] private class TaskbarListCom { }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct THUMBBUTTON
        {
            public uint dwMask, iId, iBitmap;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szTip;
            public uint dwFlags;
        }

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h);
            void MarkFullscreenWindow(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool f);
            void SetProgressValue(IntPtr h, ulong done, ulong total); void SetProgressState(IntPtr h, int flags);
            void RegisterTab(IntPtr tab, IntPtr main); void UnregisterTab(IntPtr tab); void SetTabOrder(IntPtr tab, IntPtr after);
            void SetTabActive(IntPtr tab, IntPtr main, uint res);
            void ThumbBarAddButtons(IntPtr h, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
            void ThumbBarUpdateButtons(IntPtr h, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
            void ThumbBarSetImageList(IntPtr h, IntPtr himl);
            void SetOverlayIcon(IntPtr h, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string desc);
            void SetThumbnailTooltip(IntPtr h, [MarshalAs(UnmanagedType.LPWStr)] string tip);
            void SetThumbnailClip(IntPtr h, IntPtr rect);
        }

        private class TestForm : Form
        {
            private readonly uint _created = Native.RegisterWindowMessage("TaskbarButtonCreated");
            private readonly Label _label = new() { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 14), TextAlign = ContentAlignment.MiddleCenter };
            public TestForm()
            {
                Text = "Thumbbar test";
                Size = new Size(520, 300);
                Controls.Add(_label);
                _label.Text = "Жду TaskbarButtonCreated…";
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == (int)_created)
                {
                    try
                    {
                        var tb = (ITaskbarList3)new TaskbarListCom();
                        tb.HrInit();
                        var buttons = new[]
                        {
                            Button(101, SystemIcons.Information, "Кнопка 1 (инфо)"),
                            Button(102, SystemIcons.Warning, "Кнопка 2 (внимание)"),
                            Button(103, SystemIcons.Error, "Кнопка 3 (ошибка)"),
                        };
                        tb.ThumbBarAddButtons(Handle, (uint)buttons.Length, buttons);
                        _label.Text = "Кнопки добавлены. Наведи на значок в панели.";
                    }
                    catch (Exception ex) { _label.Text = ex.Message; }
                }
                else if (m.Msg == 0x111 /*WM_COMMAND*/ && ((long)m.WParam >> 16 & 0xFFFF) == 0x1800 /*THBN_CLICKED*/)
                {
                    _label.Text = $"Нажата кнопка {(long)m.WParam & 0xFFFF} в {DateTime.Now:HH:mm:ss}";
                    App.Log("thumbbar test: clicked " + ((long)m.WParam & 0xFFFF));
                }
                base.WndProc(ref m);
            }

            private static THUMBBUTTON Button(uint id, Icon icon, string tip) => new()
            {
                dwMask = 0x2 | 0x4 | 0x8, // ICON | TOOLTIP | FLAGS
                iId = id,
                hIcon = icon.Handle,
                szTip = tip,
                dwFlags = 0 // THBF_ENABLED
            };
        }

        public static void Run()
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.Run(new TestForm());
        }
    }
}
