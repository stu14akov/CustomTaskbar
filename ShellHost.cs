using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ManagedShell;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTasks;
using ManagedShell.WindowsTray;

namespace CustomTaskbar
{
    /// <summary>
    /// The universal part: we become the receiver of everything apps tell the taskbar —
    /// window list, flashing, overlay badges (Discord/Telegram), progress, tray icons.
    /// </summary>
    internal static class ShellHost
    {
        public static ShellManager Manager { get; private set; }

        public static void Start()
        {
            if (Manager != null) return;
            var config = ShellManager.DefaultShellConfig;
            config.EnableTasksService = true;
            config.AutoStartTasksService = true;
            config.TaskIconSize = ManagedShell.Common.Enums.IconSize.Large;
            config.EnableTrayService = true;
            config.AutoStartTrayService = true;
            Manager = new ShellManager(config);
            AllowTrayUipiMessages();
            if (Native.IsSelfElevated())
                RefreshTrayHost(forceResend: true);

            // Если при запуске от админа или старте оболочки приложения ещё не успели переслать значки в трей,
            // делаем мягкую повторную синхронизацию через 1.5 сек.
            Task.Run(async () =>
            {
                await Task.Delay(1500).ConfigureAwait(false);
                var disp = Application.Current?.Dispatcher;
                if (disp == null) return;
                _ = disp.BeginInvoke(() =>
                {
                    if (Manager?.NotificationArea?.TrayIcons != null && Manager.NotificationArea.TrayIcons.Count <= 1)
                        RefreshTrayHost(forceResend: true);
                });
            });

            Taskband = new TaskbandProxy();
            if (!Taskband.Install()) Taskband = null;
            else AskAppsToResend();
        }

        private static object GetTrayService()
        {
            var area = Manager?.NotificationArea;
            if (area == null) return null;
            return typeof(NotificationArea).GetField("_trayService", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(area);
        }

        /// <summary>
        /// Разрешает неадминистративным приложениям отправлять Shell_NotifyIcon (WM_COPYDATA)
        /// в наш TrayService, когда панель запущена от имени администратора.
        /// </summary>
        public static void AllowTrayUipiMessages()
        {
            const uint MSGFLT_ALLOW = 1;
            const uint WM_COPYDATA = 0x004A;
            const uint WM_COPYGLOBALDATA = 0x0049;
            const uint WM_COMMAND = 0x0111;
            uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

            var hwnds = new HashSet<IntPtr>();
            if (Manager?.NotificationArea?.Handle is IntPtr nh && nh != IntPtr.Zero) hwnds.Add(nh);
            object ts = GetTrayService();
            if (ts != null)
            {
                foreach (string name in new[] { "HwndTray", "HwndNotify", "HwndFwd" })
                {
                    if (ts.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(ts) is IntPtr h && h != IntPtr.Zero)
                        hwnds.Add(h);
                }
            }

            try
            {
                if (Native.IsSelfElevated())
                {
                    Native.ChangeWindowMessageFilter(WM_COPYDATA, MSGFLT_ALLOW);
                    Native.ChangeWindowMessageFilter(WM_COPYGLOBALDATA, MSGFLT_ALLOW);
                    Native.ChangeWindowMessageFilter(WM_COMMAND, MSGFLT_ALLOW);
                    Native.ChangeWindowMessageFilter(0x0574 /*ForwardMessagesPost*/, MSGFLT_ALLOW);
                    if (taskbarCreated != 0) Native.ChangeWindowMessageFilter(taskbarCreated, MSGFLT_ALLOW);
                }
                foreach (IntPtr h in hwnds)
                {
                    Native.ChangeWindowMessageFilterEx(h, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
                    Native.ChangeWindowMessageFilterEx(h, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
                    Native.ChangeWindowMessageFilterEx(h, WM_COMMAND, MSGFLT_ALLOW, IntPtr.Zero);
                    Native.ChangeWindowMessageFilterEx(h, 0x0574, MSGFLT_ALLOW, IntPtr.Zero);
                    for (uint m = 0x0400; m <= 0x0420; m++)
                        Native.ChangeWindowMessageFilterEx(h, m, MSGFLT_ALLOW, IntPtr.Zero);
                    if (taskbarCreated != 0) Native.ChangeWindowMessageFilterEx(h, taskbarCreated, MSGFLT_ALLOW, IntPtr.Zero);
                }
            }
            catch { }
        }

        /// <summary>Восстанавливает приоритет нашего Shell_TrayWnd после переключений и при необходимости запрашивает значки заново.</summary>
        public static void RefreshTrayHost(bool forceResend = false)
        {
            AllowTrayUipiMessages();
            object ts = GetTrayService();
            if (ts == null) return;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                ts.GetType().GetMethod("MakeTrayTopmost", bf)?.Invoke(ts, null);
                ts.GetType().GetMethod("SetWindowsTrayBottommost", bf)?.Invoke(ts, null);
                if (forceResend || (Manager?.NotificationArea?.TrayIcons?.Count ?? 0) <= 1)
                    ts.GetType().GetMethod("SendTaskbarCreated", bf)?.Invoke(ts, null);
            }
            catch { }
        }

        private static DateTime _lastExplorerRestart = DateTime.MinValue;

        /// <summary>Переподключает хост трея и TaskbandProxy после перезапуска explorer.exe (с защитой от рекурсии).</summary>
        public static void OnExplorerRestarted()
        {
            if (Manager == null) return;
            var now = DateTime.UtcNow;
            if ((now - _lastExplorerRestart).TotalMilliseconds < 2000) return;
            _lastExplorerRestart = now;

            RefreshTrayHost(forceResend: true);
            try
            {
                Taskband?.Dispose();
                Taskband = new TaskbandProxy();
                if (!Taskband.Install()) Taskband = null;
                else AskAppsToResend();
            }
            catch { }

            Task.Run(async () =>
            {
                await Task.Delay(600).ConfigureAwait(false);
                var disp = Application.Current?.Dispatcher;
                if (disp == null) return;
                _ = disp.BeginInvoke(() =>
                {
                    if (Manager == null) return;
                    RefreshTrayHost(forceResend: false);
                    AskAppsToResend();
                });
            });
        }

        /// <summary>
        /// Tells every window "your taskbar button was created": apps answer by sending their
        /// thumbnail buttons, overlay badge and progress again — now through our proxy.
        /// </summary>
        public static void AskAppsToResend()
        {
            uint created = Native.RegisterWindowMessage("TaskbarButtonCreated");
            foreach (var w in Windows())
                Native.PostMessage(w.Handle, created, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>Receives what apps tell the taskbar (incl. thumbnail toolbar buttons).</summary>
        public static TaskbandProxy Taskband { get; private set; }

        public static IEnumerable<ApplicationWindow> Windows()
        {
            if (Manager?.Tasks?.GroupedWindows?.SourceCollection is not IEnumerable<ApplicationWindow> src)
                return Enumerable.Empty<ApplicationWindow>();
            return src.Where(w => w.ShowInTaskbar).ToList();
        }

        public static bool TryOpenFromTray(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            var icons = Manager?.NotificationArea?.TrayIcons;
            if (icons == null) return false;
            try
            {
                string file = Path.GetFileName(exePath);
                NotifyIcon match = null;
                foreach (var ic in icons.ToList())
                {
                    if (string.IsNullOrEmpty(ic?.Path)) continue;
                    if (string.Equals(ic.Path, exePath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Path.GetFileName(ic.Path), file, StringComparison.OrdinalIgnoreCase))
                    {
                        match = ic;
                        break;
                    }
                }
                if (match == null) return false;
                uint pos = MouseHelper.GetCursorPositionParam();
                int dbl = System.Windows.Forms.SystemInformation.DoubleClickTime;
                match.IconMouseDown(MouseButton.Left, pos, dbl);
                match.IconMouseUp(MouseButton.Left, pos, dbl);
                return true;
            }
            catch { return false; }
        }

        public static void Stop()
        {
            try { Taskband?.Dispose(); } catch { }
            Taskband = null;
            try { Manager?.Dispose(); } catch { }
            Manager = null;
        }
    }
}
