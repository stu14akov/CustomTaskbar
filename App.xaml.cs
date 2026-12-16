using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;

namespace CustomTaskbar
{
    public partial class App : Application
    {
        internal const string AppId = "CustomTaskbar";
        internal static readonly Stopwatch StartupTimer = Stopwatch.StartNew();
        private static Mutex _mutex;
        private static volatile bool _suppressRestoreOnExit;
        private static string WatchdogCancelName(int pid) => $"Local\\CustomTaskbar_WatchdogCancel_{pid}";

        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Theme.Folder);
                File.AppendAllText(Path.Combine(Theme.Folder, "log.txt"), $"{DateTime.Now}: {text}\n");
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "log-error.txt"), ex + "\n"); } catch { }
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Length > 0 && e.Args[0] == "--restore")
            {
                SystemTaskbar.Restore();
                Environment.Exit(0);
                return;
            }
            if (e.Args.Length > 0 && e.Args[0] == "--thumbbar-test")
            {
                ThumbTest.Run();
                Environment.Exit(0);
                return;
            }
            if (e.Args.Length > 1 && e.Args[0] == "--icon-test")
            {
                try { IconTest.Run(e.Args[1]); } catch (Exception ex) { Log("icon-test: " + ex); }
                Environment.Exit(0);
                return;
            }
            if (e.Args.Length > 1 && e.Args[0] == "--watchdog" && int.TryParse(e.Args[1], out int pid))
            {
                bool cancelled = false;
                try
                {
                    using var cancelEv = new EventWaitHandle(false, EventResetMode.ManualReset, WatchdogCancelName(pid));
                    Process target = null;
                    try { target = Process.GetProcessById(pid); } catch { }
                    if (target != null)
                    {
                        using (target)
                        {
                            while (!target.HasExited)
                            {
                                if (cancelEv.WaitOne(250)) { cancelled = true; break; }
                            }
                        }
                    }
                    else
                    {
                        if (cancelEv.WaitOne(0)) cancelled = true;
                    }
                }
                catch { }
                if (!cancelled)
                {
                    bool anotherRunning = false;
                    try
                    {
                        if (Mutex.TryOpenExisting(AppId + "_SingleInstance", out var active))
                        {
                            anotherRunning = true;
                            active.Dispose();
                        }
                    }
                    catch { }
                    if (!anotherRunning) SystemTaskbar.Restore();
                }
                Environment.Exit(0);
                return;
            }
            if (e.Args.Length > 2 && e.Args[0] == "--media-bridge" && int.TryParse(e.Args[1], out int parentPid))
            {
                MediaBridgeHost.RunServer(parentPid, e.Args[2]);
                Environment.Exit(0);
                return;
            }
            bool hasWaitPid = false, hasNoUac = false;
            int waitPid = 0;
            for (int i = 0; i < e.Args.Length; i++)
            {
                if (e.Args[i] == "--wait-pid" && i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out waitPid))
                    hasWaitPid = true;
                else if (e.Args[i] == "--no-uac")
                    hasNoUac = true;
            }

            if (hasWaitPid)
            {
                try { using var prev = Process.GetProcessById(waitPid); prev.WaitForExit(15000); } catch { }
            }
            else if (Mutex.TryOpenExisting(AppId + "_SingleInstance", out var existing))
            {
                existing.Dispose();
                Environment.Exit(0);
                return;
            }

            if (!hasNoUac && !Native.IsSelfElevated() && ShouldAutoElevate())
            {
                if (TryStartElevatedWait(Environment.ProcessId))
                {
                    Environment.Exit(0);
                    return;
                }
            }

            _mutex = new Mutex(false, AppId + "_SingleInstance");
            bool isNew;
            try { isNew = _mutex.WaitOne(hasWaitPid ? 15000 : 0, false); }
            catch (AbandonedMutexException) { isNew = true; }
            if (!isNew) { _mutex.Dispose(); _mutex = null; Environment.Exit(0); return; }

            StartWatchdog();

            AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (!_suppressRestoreOnExit) SystemTaskbar.Restore(); };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log("CRASH: " + args.ExceptionObject);
                if (!_suppressRestoreOnExit) SystemTaskbar.Restore();
            };
            DispatcherUnhandledException += (_, args) =>
            {
                // Log and keep running instead of dying and leaving the user without a taskbar.
                Log("UI error: " + args.Exception);
                args.Handled = true;
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log("Task error: " + args.Exception);
                args.SetObserved();
            };
            SessionEnding += (_, _) => SystemTaskbar.Restore();

            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Lang.ApplyToAppResources();
            TaskbarHost.Start();
        }

        private static bool ShouldAutoElevate()
        {
            try { return Theme.Load().AlwaysRunAsAdmin; }
            catch { return true; }
        }

        [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        private static string ResolveUncPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':') return path;
            try
            {
                string drive = path[..2];
                var sb = new System.Text.StringBuilder(512);
                int len = sb.Capacity;
                if (WNetGetConnection(drive, sb, ref len) == 0 && sb.Length > 0)
                    return sb.ToString().TrimEnd('\\') + path[2..];
            }
            catch { }
            return path;
        }

        private static bool TryStartElevatedWait(int pid)
        {
            string exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
            string uncExe = ResolveUncPath(exe);
            string workDir = Path.GetDirectoryName(uncExe) ?? Path.GetDirectoryName(exe) ?? "";
            try
            {
                var p = Process.Start(new ProcessStartInfo(uncExe)
                {
                    Arguments = $"--wait-pid {pid}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = workDir
                });
                return p != null;
            }
            catch (Exception ex)
            {
                Log("AutoElevate: " + ex.Message);
                return false;
            }
        }

        private static void CancelOwnWatchdog()
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(WatchdogCancelName(Environment.ProcessId));
                ev.Set();
            }
            catch { }
        }

        /// <summary>Перезапускает панель с правами администратора через стандартный запрос UAC Windows.</summary>
        public static bool RestartAsAdmin()
        {
            string exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
            try
            {
                if (!TryStartElevatedWait(Environment.ProcessId)) return false;
                _suppressRestoreOnExit = true;
                CancelOwnWatchdog();
                try { _mutex?.ReleaseMutex(); _mutex?.Dispose(); _mutex = null; } catch { }
                Current?.Shutdown();
                return true;
            }
            catch (Exception ex)
            {
                Log("RestartAsAdmin: " + ex.Message);
                return false;
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
            IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        private static string GetWatchdogExePath(string mainExe)
        {
            if (string.IsNullOrEmpty(mainExe) || !File.Exists(mainExe)) return mainExe;
            try
            {
                string localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTaskbar");
                Directory.CreateDirectory(localDir);
                string wdExe = Path.Combine(localDir, "CustomTaskbarWatchdog.exe");
                if (File.Exists(wdExe))
                {
                    try { File.Delete(wdExe); } catch { return wdExe; }
                }
                if (CreateHardLink(wdExe, mainExe, IntPtr.Zero) && File.Exists(wdExe))
                    return wdExe;
                try
                {
                    File.CreateSymbolicLink(wdExe, mainExe);
                    if (File.Exists(wdExe)) return wdExe;
                }
                catch { }
            }
            catch { }
            return mainExe;
        }

        /// <summary>
        /// Starts the watchdog OUTSIDE our job object (CREATE_BREAKAWAY_FROM_JOB), so whatever kills
        /// this process can't take the watchdog with it — it then gives the Windows taskbar back.
        /// </summary>
        private static void StartWatchdog()
        {
            string mainExe = Environment.ProcessPath;
            string exe = GetWatchdogExePath(mainExe);
            string cmd = $"\"{exe}\" --watchdog {Environment.ProcessId}";
            var si = new STARTUPINFO { cb = System.Runtime.InteropServices.Marshal.SizeOf<STARTUPINFO>() };
            const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NO_WINDOW = 0x08000000;
            foreach (uint flags in new[] { CREATE_BREAKAWAY_FROM_JOB | CREATE_NO_WINDOW, CREATE_NO_WINDOW })
            {
                if (CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, null, ref si, out var pi))
                {
                    CloseHandle(pi.hProcess); CloseHandle(pi.hThread);
                    if (flags != (CREATE_BREAKAWAY_FROM_JOB | CREATE_NO_WINDOW)) Log("watchdog started inside the job (breakaway not allowed)");
                    return;
                }
            }
            Log("watchdog failed to start: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Log("exit, code " + e.ApplicationExitCode);
            TelemetryService.Stop();
            WinKeyHook.Uninstall();
            CustomTaskbar.MainWindow.DisposeTrayIcon();
            ShellHost.Stop();
            if (!_suppressRestoreOnExit)
            {
                CancelOwnWatchdog();
                SystemTaskbar.Restore();
            }
            try { _mutex?.ReleaseMutex(); } catch { }
            try { _mutex?.Dispose(); _mutex = null; } catch { }
            base.OnExit(e);
        }
    }
}
