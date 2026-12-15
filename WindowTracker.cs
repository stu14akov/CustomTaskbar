using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedShell.WindowsTasks;
using static ManagedShell.Interop.NativeMethods;

namespace CustomTaskbar
{
    /// <summary>One taskbar button = one app (pinned and/or with open windows).</summary>
    public class TaskItem : INotifyPropertyChanged
    {
        /// <summary>Мастер-элемент из WindowTracker.Items (если это проекция для конкретного монитора).</summary>
        public TaskItem SourceItem { get; init; }
        public TaskItem Master => SourceItem ?? this;

        /// <summary>Entry in Theme.Pinned (.lnk, .exe or shell:AppsFolder\id); null if not pinned.</summary>
        public string PinnedLnk { get; set; }
        /// <summary>Pinned only because Windows has it pinned (read from the Windows taskbar).</summary>
        public bool FromWindowsOrder { get; init; }
        public bool IsPinned => PinnedLnk != null;
        public string Exe { get; init; }
        public string AppId { get; set; }
        public string AppName { get; set; }
        public List<string> NameCandidates { get; } = new();

        public List<IntPtr> Windows { get; private set; } = new();
        internal List<ApplicationWindow> AppWindows { get; set; } = new();
        public IntPtr Hwnd => Windows.Count > 0 ? Windows[0] : IntPtr.Zero;
        public bool IsRunning => Windows.Count > 0;

        public void SetWindows(List<IntPtr> w)
        {
            if (w.SequenceEqual(Windows)) return;
            Windows = w;
            On(nameof(Hwnd)); On(nameof(IsRunning));
        }

        internal void SetWindowsFrom(List<ApplicationWindow> ws)
        {
            if (ws.Count == Windows.Count)
            {
                bool same = true;
                for (int i = 0; i < ws.Count; i++)
                    if (ws[i].Handle != Windows[i]) { same = false; break; }
                if (same) return;
            }
            var list = new List<IntPtr>(ws.Count);
            for (int i = 0; i < ws.Count; i++) list.Add(ws[i].Handle);
            Windows = list;
            On(nameof(Hwnd)); On(nameof(IsRunning));
        }

        private string _title; public string Title { get => _title; set => Set(ref _title, value); }
        private ImageSource _icon; public ImageSource Icon { get => _icon; set => Set(ref _icon, value); }
        private bool _isActive; public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
        private bool _isLaunching; public bool IsLaunching { get => _isLaunching; set => Set(ref _isLaunching, value); }
        public DateTime LaunchedAt { get; set; }

        // ---- what apps report to the taskbar (universal, no per-app code) ----
        private bool _isFlashing; public bool IsFlashing { get => _isFlashing; set => Set(ref _isFlashing, value); }
        private ImageSource _overlay; public ImageSource OverlayIcon { get => _overlay; set => Set(ref _overlay, value); }
        private string _progress = "None"; public string Progress { get => _progress; set => Set(ref _progress, value); }
        private double _progressValue; public double ProgressValue { get => _progressValue; set => Set(ref _progressValue, value); }

        /// <summary>What to start for "new window" / launching a pinned app.</summary>
        public string LaunchTarget =>
            PinnedLnk ?? (AppId != null && AppId.Contains('!') ? @"shell:AppsFolder\" + AppId : Exe);

        public event PropertyChangedEventHandler PropertyChanged;
        private void On(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        private void Set<T>(ref T field, T value, [CallerMemberName] string n = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value; On(n);
        }
    }

    public sealed class ConcurrentSet<T> : IEnumerable<T>
    {
        private readonly ConcurrentDictionary<T, byte> _dict = new();
        public bool Add(T item) => _dict.TryAdd(item, 0);
        public bool Remove(T item) => _dict.TryRemove(item, out _);
        public bool Contains(T item) => _dict.ContainsKey(item);
        public IEnumerator<T> GetEnumerator() => _dict.Keys.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class WindowTracker
    {
        public ObservableCollection<TaskItem> Items { get; } = new();
        /// <summary>Our own taskbar HWNDs (one per monitor) — never shown as buttons.</summary>
        public static readonly ConcurrentSet<IntPtr> Ignored = new();
        private readonly IntPtr _self;
        private readonly Dictionary<string, ImageSource> _fileIcons = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<TaskItem> _pinned = new();
        private readonly Dictionary<string, TaskItem> _groups = new();
        private readonly List<string> _groupOrder = new();
        private readonly Dictionary<string, TaskItem> _pinnedByKey = new();
        private List<string> _order = new();
        private List<string> _unpinned = new();

        public WindowTracker(IntPtr self) { _self = self; }

        /// <summary>Icon size in physical pixels (icon size x DPI), like the Windows taskbar uses.</summary>
        public static int IconPx { get; set; } = 24;

        public void ClearIconCache() => _fileIcons.Clear();

        /// <summary>The order list changed by itself (an app closed) — save it.</summary>
        public event Action OrderChanged;
        /// <summary>Вызывается после каждого обновления списка окон.</summary>
        public event Action Refreshed;
        private IntPtr _lastCapturedFg;

        // ---------- pinned ----------

        public void SetPinned(IEnumerable<string> entries, IEnumerable<string> unpinned = null)
        {
            _unpinned = unpinned?.ToList() ?? new();
            _pinned.Clear();
            _pinnedByKey.Clear();
            if (entries == null) return;
            var apps = ShellApps.All();
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry)) continue;
                TaskItem item;
                if (entry.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    string id = entry.Substring(entry.IndexOf('\\') + 1);
                    string name = apps.FirstOrDefault(kv => string.Equals(kv.Value, id, StringComparison.OrdinalIgnoreCase)).Key ?? id;
                    item = new TaskItem { PinnedLnk = entry, AppId = id, AppName = name, Icon = ShellApps.GetIcon(entry, IconPx) };
                    item.NameCandidates.Add(name);
                }
                else
                {
                    if (!File.Exists(entry)) continue;
                    bool isExe = entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    string exe = isExe ? entry : PinnedImport.ResolveTarget(entry);
                    if (exe != null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = null;
                    // Localized name, e.g. "File Explorer.lnk" is shown as "Проводник".
                    string display = DisplayName(entry) ?? Path.GetFileNameWithoutExtension(entry);
                    item = new TaskItem
                    {
                        PinnedLnk = entry,
                        Exe = exe,
                        AppName = display,
                        // Target exe icon has no shortcut arrow; shell item icon for special shortcuts.
                        Icon = exe != null ? GetFileIcon(exe) : (ShellApps.GetIcon(entry, IconPx) ?? GetFileIcon(entry))
                    };
                    item.NameCandidates.Add(display);
                    item.NameCandidates.Add(Path.GetFileNameWithoutExtension(entry));
                    if (exe != null && !isExe) AddExeNames(item, exe);
                    else if (isExe) AddExeNames(item, exe);
                }
                if (_unpinned.Any(u => TaskbarOrder.Matches(u, item.NameCandidates))) continue;
                _pinned.Add(item);
            }
            AddStorePinned();
            Refresh();
        }

        public void SetOrder(List<string> order)
        {
            _order = order ?? new();
            AddStorePinned();
            Refresh();
        }

        /// <summary>Pinned Store apps (e.g. Microsoft Store) have no .lnk; take them from shell:AppsFolder.</summary>
        private void AddStorePinned()
        {
            _pinned.RemoveAll(p => p.FromWindowsOrder);
            _pinnedByKey.Clear();
            var apps = ShellApps.All();
            foreach (var raw in _order.Where(TaskbarOrder.IsPinnedLabel))
            {
                string name = TaskbarOrder.BaseName(raw);
                if (_pinned.Any(p => TaskbarOrder.Matches(name, p.NameCandidates))) continue;
                if (_unpinned.Any(u => TaskbarOrder.Matches(u, new[] { name }))) continue;
                if (!apps.TryGetValue(name, out var aumid)) continue;
                string parsing = @"shell:AppsFolder\" + aumid;
                var item = new TaskItem { PinnedLnk = parsing, AppId = aumid, FromWindowsOrder = true, AppName = name, Icon = ShellApps.GetIcon(parsing, IconPx) };
                item.NameCandidates.Add(name);
                _pinned.Add(item);
            }
        }

        private static string DisplayName(string path)
        {
            var info = new Native.SHFILEINFO();
            if (Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x200 /*SHGFI_DISPLAYNAME*/) == IntPtr.Zero)
                return null;
            string n = info.szDisplayName;
            if (string.IsNullOrWhiteSpace(n)) return null;
            if (n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                n = Path.GetFileNameWithoutExtension(n);
            return n;
        }

        private static void AddExeNames(TaskItem item, string exe)
        {
            if (exe == null || !File.Exists(exe)) return;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                item.NameCandidates.Add(v.FileDescription);
                item.NameCandidates.Add(v.ProductName);
            }
            catch { }
            item.NameCandidates.Add(Path.GetFileNameWithoutExtension(exe));
        }

        /// <summary>
        /// Pinned button for a running app. Shortcuts often point elsewhere
        /// (Discord -> Update.exe, Steam windows -> steamwebhelper.exe), so fall back to names / folders.
        /// </summary>
        private TaskItem FindPinned(string key, string appId, string exe)
        {
            if (_pinnedByKey.TryGetValue(key, out var cached)) return cached;
            TaskItem p = null;
            if (appId != null)
                p = _pinned.FirstOrDefault(x => x.AppId != null && string.Equals(x.AppId, appId, StringComparison.OrdinalIgnoreCase));
            if (p == null && exe != null && !exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                p = _pinned.FirstOrDefault(x => x.Exe != null && string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase));
                if (p == null)
                {
                    var probe = new TaskItem();
                    AddExeNames(probe, exe);
                    p = _pinned.FirstOrDefault(x => TaskbarOrder.Matches(x.AppName, probe.NameCandidates));
                    p ??= _pinned.FirstOrDefault(x => x.Exe != null && SameAppFolder(x.Exe, exe));
                }
            }
            _pinnedByKey[key] = p;
            return p;
        }

        private static bool SameAppFolder(string a, string b)
        {
            string da = Path.GetDirectoryName(a), db = Path.GetDirectoryName(b);
            if (da == null || db == null) return false;
            string[] generic = { @"c:\windows", @"c:\windows\system32", @"c:\program files", @"c:\program files (x86)" };
            if (generic.Any(g => da.Equals(g, StringComparison.OrdinalIgnoreCase))) return false;
            return db.StartsWith(da, StringComparison.OrdinalIgnoreCase) || da.StartsWith(db, StringComparison.OrdinalIgnoreCase);
        }

        private int Rank(TaskItem item)
        {
            for (int i = 0; i < _order.Count; i++)
                if (TaskbarOrder.Matches(_order[i], item.NameCandidates) ||
                    (item.Title != null && TaskbarOrder.Matches(_order[i], new[] { item.Title })))
                    return i;
            return int.MaxValue;
        }

        // ---------- user actions ----------

        /// <summary>Moves a button while dragging; returns the new order of names.</summary>
        public List<string> Move(TaskItem item, int newIndex)
        {
            if (Items.Count == 0) return _order;
            int old = Items.IndexOf(item);
            newIndex = Math.Clamp(newIndex, 0, Items.Count - 1);
            if (old >= 0 && old != newIndex) Items.Move(old, newIndex);
            _order = Items.Select(i => i.AppName).ToList();
            return _order;
        }

        /// <summary>Pin entry for a running app (exe path, or Store app id).</summary>
        public static string PinEntryFor(TaskItem item) =>
            item.AppId != null && item.AppId.Contains('!') ? @"shell:AppsFolder\" + item.AppId :
            item.Exe != null && !item.Exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ? item.Exe : null;

        // ---------- refresh from the shell's window list ----------

        public void Refresh()
        {
            var windows = ShellHost.Windows().Where(w => w.Handle != _self && !Ignored.Contains(w.Handle)).ToList();

            var buckets = new Dictionary<TaskItem, List<ApplicationWindow>>();
            var liveKeys = new HashSet<string>();
            foreach (var w in windows)
            {
                string exe = w.WinFileName;
                string appId = w.AppUserModelID;
                string key = !string.IsNullOrEmpty(appId) ? "id:" + appId.ToLowerInvariant()
                           : !string.IsNullOrEmpty(exe) ? exe.ToLowerInvariant()
                           : "h:" + w.Handle;

                TaskItem target = FindPinned(key, appId, exe);
                if (target == null)
                {
                    if (!_groups.TryGetValue(key, out target))
                    {
                        target = new TaskItem { Exe = exe, AppId = string.IsNullOrEmpty(appId) ? null : appId };
                        if (w.IsUWP) target.NameCandidates.Add(w.Title);
                        else AddExeNames(target, exe);
                        target.NameCandidates.Add(w.WinFileDescription);
                        target.AppName = target.NameCandidates.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? w.Title;
                        _groups[key] = target;
                        _groupOrder.Add(key);
                    }
                    liveKeys.Add(key);
                }
                if (!buckets.TryGetValue(target, out var list)) buckets[target] = list = new List<ApplicationWindow>();
                list.Add(w);
            }

            if (_groupOrder.Count > 0)
            {
                bool anyRemoved = false;
                foreach (var key in _groupOrder.Where(k => !liveKeys.Contains(k)).ToList())
                {
                    // Like Windows: a closed (unpinned) app forgets its place and reopens at the end.
                    var gone = _groups[key];
                    int removed = _order.RemoveAll(n => TaskbarOrder.Matches(n, gone.NameCandidates) &&
                                                        !_pinned.Any(p => TaskbarOrder.Matches(n, p.NameCandidates)));
                    if (removed > 0) OrderChanged?.Invoke();
                    _groups.Remove(key);
                    _groupOrder.Remove(key);
                    anyRemoved = true;
                }
                if (anyRemoved) ThumbButtons.PruneDead();
            }

            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _self && !Ignored.Contains(fg))
            {
                if (_lastCapturedFg != IntPtr.Zero && _lastCapturedFg != fg)
                    WindowPreviewCache.QueueCapture(_lastCapturedFg, 4000);
                WindowPreviewCache.QueueCapture(fg, 12000);
                _lastCapturedFg = fg;
            }

            foreach (var item in _pinned.Concat(_groups.Values))
            {
                buckets.TryGetValue(item, out var ws);
                ws ??= new List<ApplicationWindow>();
                item.AppWindows = ws;
                ApplySlice(item, item, ws, fg);
            }

            // Pinned first, then running apps; ordered like the user's order.
            var desired = _pinned.Concat(_groupOrder.Select(k => _groups[k]))
                .Select((it, i) => (it, i))
                .OrderBy(x => Rank(x.it)).ThenBy(x => x.i)
                .Select(x => x.it).ToList();

            if (!desired.SequenceEqual(Items))
            {
                // Minimal changes, so existing buttons keep their state and only new ones animate in.
                for (int i = Items.Count - 1; i >= 0; i--)
                    if (!desired.Contains(Items[i])) Items.RemoveAt(i);
                for (int i = 0; i < desired.Count; i++)
                {
                    if (i < Items.Count && Items[i] == desired[i]) continue;
                    int at = Items.IndexOf(desired[i]);
                    if (at >= 0) Items.Move(at, i); else Items.Insert(i, desired[i]);
                }
                DumpForDebug(windows);
            }
            Refreshed?.Invoke();
        }

        private static void ApplySlice(TaskItem target, TaskItem master, List<ApplicationWindow> ws, IntPtr fg)
        {
            target.SetWindowsFrom(ws);

            if (master.IsLaunching && (ws.Count > 0 || (DateTime.Now - master.LaunchedAt).TotalSeconds > 8))
                master.IsLaunching = false;
            target.IsLaunching = master.IsLaunching;

            if (ws.Count == 0)
            {
                target.Title = master.AppName;
                if (master.Icon != null) target.Icon = master.Icon;
                target.IsFlashing = false; target.OverlayIcon = null; target.Progress = "None"; target.IsActive = false;
                return;
            }
            var first = ws[0];
            target.Title = first.Title;
            if (!master.IsPinned && first.Icon != null)
            {
                master.Icon = first.Icon;
                target.Icon = first.Icon;
            }
            else if (master.Icon != null)
            {
                target.Icon = master.Icon;
            }
            target.IsActive = ws.Any(w => w.Handle == fg);
            target.IsFlashing = !target.IsActive && ws.Any(w => w.State == ApplicationWindow.WindowState.Flashing);
            target.OverlayIcon = ws.Select(w => w.OverlayIcon).FirstOrDefault(i => i != null);

            var prog = ws.FirstOrDefault(w => w.ProgressState != TBPFLAG.TBPF_NOPROGRESS);
            if (prog == null) target.Progress = "None";
            else
            {
                target.Progress = prog.ProgressState switch
                {
                    TBPFLAG.TBPF_ERROR => "Error",
                    TBPFLAG.TBPF_PAUSED => "Paused",
                    TBPFLAG.TBPF_INDETERMINATE => "Indeterminate",
                    _ => "Normal"
                };
                target.ProgressValue = Math.Clamp(prog.ProgressValue / 100.0, 0, 1);
            }
        }

        /// <summary>Формирует список кнопок для конкретного дисплея с учётом режима MultiMonitorAppsMode.</summary>
        public void SyncMonitorItems(ObservableCollection<TaskItem> target, Dictionary<TaskItem, TaskItem> cache,
            string deviceName, bool isPrimary, string mode)
        {
            IntPtr fg = Native.GetForegroundWindow();
            var desired = new List<TaskItem>();
            var activeMasters = new HashSet<TaskItem>();

            foreach (var master in Items)
            {
                List<ApplicationWindow> slice;
                bool show;
                if (string.Equals(mode, "MainAndWindow", StringComparison.OrdinalIgnoreCase))
                {
                    if (isPrimary) { slice = master.AppWindows; show = true; }
                    else { slice = FilterByMonitor(master.AppWindows, deviceName, isPrimary: false); show = slice.Count > 0; }
                }
                else if (string.Equals(mode, "WindowOnly", StringComparison.OrdinalIgnoreCase))
                {
                    slice = FilterByMonitor(master.AppWindows, deviceName, isPrimary);
                    show = slice.Count > 0 || (isPrimary && master.IsPinned);
                }
                else
                {
                    slice = master.AppWindows;
                    show = true;
                }

                if (!show) continue;
                activeMasters.Add(master);
                if (!cache.TryGetValue(master, out var view))
                {
                    view = new TaskItem
                    {
                        SourceItem = master,
                        PinnedLnk = master.PinnedLnk,
                        FromWindowsOrder = master.FromWindowsOrder,
                        Exe = master.Exe,
                        AppId = master.AppId,
                        AppName = master.AppName,
                        Icon = master.Icon,
                        LaunchedAt = master.LaunchedAt
                    };
                    view.NameCandidates.AddRange(master.NameCandidates);
                    cache[master] = view;
                }
                else
                {
                    view.PinnedLnk = master.PinnedLnk;
                    view.AppId = master.AppId;
                    view.AppName = master.AppName;
                    view.LaunchedAt = master.LaunchedAt;
                }

                ApplySlice(view, master, slice, fg);
                desired.Add(view);
            }

            foreach (var stale in cache.Keys.Where(k => !Items.Contains(k)).ToList())
                cache.Remove(stale);

            if (!desired.SequenceEqual(target))
            {
                for (int i = target.Count - 1; i >= 0; i--)
                    if (!desired.Contains(target[i])) target.RemoveAt(i);
                for (int i = 0; i < desired.Count; i++)
                {
                    if (i < target.Count && target[i] == desired[i]) continue;
                    int at = target.IndexOf(desired[i]);
                    if (at >= 0) target.Move(at, i); else target.Insert(i, desired[i]);
                }
            }
        }

        private static List<ApplicationWindow> FilterByMonitor(List<ApplicationWindow> all, string deviceName, bool isPrimary)
        {
            if (all == null || all.Count == 0) return new List<ApplicationWindow>();
            var list = new List<ApplicationWindow>();
            foreach (var w in all)
            {
                string dev = Native.MonitorDeviceForWindow(w.Handle);
                if (string.Equals(dev, deviceName, StringComparison.OrdinalIgnoreCase) || (dev == null && isPrimary))
                    list.Add(w);
            }
            return list;
        }

        /// <summary>Writes what each button is made of to items.txt (for diagnosing odd buttons).</summary>
        private void DumpForDebug(List<ApplicationWindow> windows)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var it in Items)
                    sb.AppendLine($"[{(it.IsPinned ? "pinned" : "running")}] {it.AppName} | pin={it.PinnedLnk} | exe={it.Exe} | id={it.AppId} | windows={it.Windows.Count}");
                sb.AppendLine("--- windows ---");
                foreach (var w in windows)
                    sb.AppendLine($"{w.Handle} | {w.Title} | class={w.ClassName} | exe={w.WinFileName} | appid={w.AppUserModelID}");
                File.WriteAllText(Path.Combine(Theme.Folder, "items.txt"), sb.ToString());
            }
            catch { }
        }

        private ImageSource GetFileIcon(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_fileIcons.TryGetValue(path, out var cached)) return cached;
            ImageSource result = ShellApps.GetIcon(path, IconPx); // exact size like Windows, no shortcut arrow
            if (result == null)
            {
                var info = new Native.SHFILEINFO();
                if (Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x100 /*ICON|LARGE*/) != IntPtr.Zero
                    && info.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        result = src;
                    }
                    catch { }
                    Native.DestroyIcon(info.hIcon);
                }
            }
            _fileIcons[path] = result;
            return result;
        }

        public static void Launch(TaskItem item, bool asAdmin = false)
        {
            string target = item.LaunchTarget;
            if (target == null) return;
            item.IsLaunching = true;
            item.LaunchedAt = DateTime.Now;
            try
            {
                if (!asAdmin && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    string exe = item.Exe ?? (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : PinnedImport.ResolveTarget(target));
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string stem = Path.GetFileNameWithoutExtension(exe);
                        var procs = Process.GetProcessesByName(stem);
                        bool runningInTray = procs.Length > 0;
                        foreach (var p in procs) p.Dispose();
                        if (runningInTray && ShellHost.TryOpenFromTray(exe))
                        {
                            item.IsLaunching = false;
                            return;
                        }
                    }
                }
                Native.LaunchShellTarget(target, asAdmin: asAdmin);
            }
            catch { item.IsLaunching = false; }
        }

        private static bool IsWindowForegroundOrOwned(IntPtr h, IntPtr fgOverride = default)
        {
            IntPtr fg = fgOverride != IntPtr.Zero ? fgOverride : Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == h) return true;
            if (Native.GetAncestor(fg, Native.GA_ROOTOWNER) == h || Native.GetAncestor(fg, Native.GA_ROOT) == h)
                return true;
            if (Native.GetWindow(fg, Native.GW_OWNER) == h)
                return true;
            // У ряда админ-приложений (Electron/Qt/и др.) фокус держит соседнее/внутреннее окно того же процесса.
            Native.GetWindowThreadProcessId(h, out uint hPid);
            Native.GetWindowThreadProcessId(fg, out uint fgPid);
            if (hPid != 0 && hPid == fgPid && fgPid != (uint)Environment.ProcessId)
                return true;
            return false;
        }

        public static void ActivateWindow(IntPtr h) => ActivateWindow(h, IntPtr.Zero, IntPtr.Zero, false);

        internal static Native.ActivateOutcome ActivateWindow(IntPtr h, IntPtr fgBeforeClick, IntPtr callerBarHwnd, bool fallbackWasActive = false)
        {
            if (!Native.IsWindow(h)) return Native.ActivateOutcome.Failed;
            if (Native.IsIconic(h) || !Native.IsWindowVisible(h) || Native.IsCloaked(h))
                return Native.TryBringToFront(h);

            bool barHeldFocus = fgBeforeClick == callerBarHwnd || fgBeforeClick == IntPtr.Zero;
            if (IsWindowForegroundOrOwned(h, fgBeforeClick) || (barHeldFocus && fallbackWasActive))
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != 0 && !Native.IsSelfElevated() && Native.IsProcessElevated(pid))
                    return Native.ActivateOutcome.ElevatedBlocked;

                Native.ShowWindow(h, Native.SW_MINIMIZE);
                if (!Native.IsIconic(h) && Native.IsWindowVisible(h))
                {
                    Native.PostMessage(h, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_MINIMIZE, IntPtr.Zero);
                    Native.ShowWindowAsync(h, Native.SW_MINIMIZE);
                    // Подстраховка для упрямых админ-окон (Happ / игры), которые игнорируют обычный SW_MINIMIZE.
                    System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(60).ConfigureAwait(false);
                        if (Native.IsWindow(h) && !Native.IsIconic(h) && Native.IsWindowVisible(h))
                            Native.ShowWindowAsync(h, Native.SW_FORCEMINIMIZE);
                    });
                }
                if (Native.IsSelfForeground() || (callerBarHwnd != IntPtr.Zero && Native.GetForegroundWindow() == callerBarHwnd))
                    Native.FocusNextWindowAfterMinimize(h);
                return Native.ActivateOutcome.Activated;
            }
            return Native.TryBringToFront(h);
        }

        /// <summary>
        /// Фиксирует открытые до запуска окна и переносит первое новое главное окно программы на целевой монитор.
        /// </summary>
        public static Action CaptureWindowScreenMover(System.Windows.Forms.Screen targetScreen)
        {
            if (targetScreen == null) return () => { };
            var before = new HashSet<IntPtr>();
            Native.EnumWindows((w, _) =>
            {
                if (Native.IsWindowVisible(w)) before.Add(w);
                return true;
            }, IntPtr.Zero);

            return () => System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    IntPtr found = IntPtr.Zero;
                    for (int step = 0; step < 36 && found == IntPtr.Zero; step++)
                    {
                        await System.Threading.Tasks.Task.Delay(120).ConfigureAwait(false);
                        Native.EnumWindows((w, _) =>
                        {
                            if (before.Contains(w) || Ignored.Contains(w)) return true;
                            if (!Native.IsWindowVisible(w) || Native.IsIconic(w) || Native.IsCloaked(w)) return true;
                            Native.GetWindowThreadProcessId(w, out uint wPid);
                            if (wPid == (uint)Environment.ProcessId) return true;
                            long ex = Native.GetWindowLongPtr(w, Native.GWL_EXSTYLE).ToInt64();
                            if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return true;
                            if (!Native.GetWindowRect(w, out var r) || (r.Right - r.Left) < 120 || (r.Bottom - r.Top) < 80) return true;
                            long st = Native.GetWindowLongPtr(w, Native.GWL_STYLE).ToInt64();
                            if (Native.GetWindowTextLength(w) == 0 && (st & (Native.WS_CAPTION | Native.WS_THICKFRAME)) == 0) return true;
                            found = w;
                            return false;
                        }, IntPtr.Zero);
                    }
                    if (found == IntPtr.Zero) return;
                    Native.MoveWindowToScreen(found, targetScreen);
                    // Повторная проверка: часть приложений перепозиционируется в первом кадре после показа.
                    await System.Threading.Tasks.Task.Delay(250).ConfigureAwait(false);
                    if (Native.IsWindow(found) && Native.IsWindowVisible(found) && !Native.IsIconic(found))
                        Native.MoveWindowToScreen(found, targetScreen);
                }
                catch { }
            });
        }

        public static void CloseWindow(IntPtr h) => Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        /// <summary>Принудительно завершает задачу окна (аналог «Завершить задачу» на панели Windows 11).</summary>
        public static void EndTask(List<IntPtr> windows, Action onDone = null)
        {
            if (windows == null || windows.Count == 0) return;
            uint selfPid = (uint)Environment.ProcessId;
            var targets = new List<(IntPtr hwnd, uint pid)>();

            foreach (var h in windows)
            {
                if (h == IntPtr.Zero || !Native.IsWindow(h)) continue;
                // Для UWP-окон реальный процесс находится в дочернем CoreWindow, чтобы не закрыть весь ApplicationFrameHost.
                IntPtr core = Native.FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                Native.GetWindowThreadProcessId(core != IntPtr.Zero ? core : h, out uint pid);
                if (pid == 0 || pid == selfPid) continue;
                targets.Add((h, pid));
            }

            System.Threading.Tasks.Task.Run(async () =>
            {
                var pids = new HashSet<uint>();
                foreach (var (h, pid) in targets)
                {
                    try { Native.EndTask(h, false, true); } catch { }
                    pids.Add(pid);
                }

                await System.Threading.Tasks.Task.Delay(350);

                foreach (var (h, pid) in targets)
                {
                    if (!Native.IsWindow(h) || !pids.Remove(pid)) continue;
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        string name = proc.ProcessName;
                        if (string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
                            continue;
                        proc.Kill();
                    }
                    catch { }
                }
                onDone?.Invoke();
            });
        }
    }
}
