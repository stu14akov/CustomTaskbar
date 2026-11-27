using System;
using System.Collections.Generic;
using System.Linq;
using ManagedShell;
using ManagedShell.WindowsTasks;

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
            Taskband = new TaskbandProxy();
            if (!Taskband.Install()) Taskband = null;
            else AskAppsToResend();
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

        public static void Stop()
        {
            try { Manager?.Dispose(); } catch { }
            Manager = null;
        }
    }
}
