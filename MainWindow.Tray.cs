using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTray;
using Microsoft.Win32;
using TrayIcon = ManagedShell.WindowsTray.NotifyIcon;

namespace CustomTaskbar
{
    public partial class MainWindow
    {
        private readonly ObservableCollection<TrayIcon> _pinnedTray = new();
        private readonly ObservableCollection<TrayIcon> _overflowTray = new();
        private HashSet<string> _promoted = new(StringComparer.OrdinalIgnoreCase);
        private DateTime _promotedRead;

        // Windows' own status icons that Windows always shows next to the clock
        // (update pending, microphone / location in use, safely remove hardware, Meet Now).
        private static readonly HashSet<Guid> AlwaysShown = new[]
        {
            NotificationArea.UPDATE_GUID, NotificationArea.MICROPHONE_GUID, NotificationArea.LOCATION_GUID,
            NotificationArea.HARDWARE_GUID, NotificationArea.MEETNOW_GUID
        }.Select(Guid.Parse).ToHashSet();

        // Network / volume / power are drawn by us (with real levels), skip duplicates.
        private static readonly HashSet<Guid> DrawnByUs = new[]
        {
            NotificationArea.NETWORK_GUID, NotificationArea.VOLUME_GUID, NotificationArea.POWER_GUID
        }.Select(Guid.Parse).ToHashSet();

        /// <summary>Microphone-in-use is drawn orange (like Windows); everything else uses the app's icon.</summary>
        private class TraySelector : DataTemplateSelector
        {
            public DataTemplate Normal, Mic;
            public override DataTemplate SelectTemplate(object item, DependencyObject container) =>
                item is TrayIcon i && i.GUID == Guid.Parse(NotificationArea.MICROPHONE_GUID) ? Mic : Normal;
        }

        private void InitTray()
        {
            PinnedTray.ItemTemplate = null;
            PinnedTray.ItemTemplateSelector = new TraySelector
            {
                Normal = (DataTemplate)Resources["TrayIconTemplate"],
                Mic = (DataTemplate)Resources["MicIconTemplate"]
            };
            PinnedTray.ItemsSource = _pinnedTray;
            OverflowTray.ItemsSource = _overflowTray;
            var area = ShellHost.Manager?.NotificationArea;
            if (area == null) return;
            _trayChanged = (_, _) => Dispatcher.BeginInvoke(() => { if (!_closed) RefreshTray(); });
            area.TrayIcons.CollectionChanged += _trayChanged;
            RefreshTray();
        }

        private System.Collections.Specialized.NotifyCollectionChangedEventHandler _trayChanged;
        private Native.OutsideClickWatcher _overflowWatcher;

        private void DetachTray()
        {
            _overflowWatcher?.Stop();
            var area = ShellHost.Manager?.NotificationArea;
            if (area != null && _trayChanged != null) area.TrayIcons.CollectionChanged -= _trayChanged;
        }

        /// <summary>Exe names of tray icons "shown on the taskbar" in Windows settings.</summary>
        private void ReadPromoted()
        {
            if ((DateTime.Now - _promotedRead).TotalSeconds < 10) return;
            _promotedRead = DateTime.Now;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root != null)
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var k = root.OpenSubKey(name);
                        if (k?.GetValue("IsPromoted") is int p && p == 1 && k.GetValue("ExecutablePath") is string path)
                            set.Add(Path.GetFileName(path));
                    }
            }
            catch { }
            _promoted = set;
        }

        private void RefreshTray()
        {
            var area = ShellHost.Manager?.NotificationArea;
            if (area == null) return;
            ReadPromoted();

            var icons = area.TrayIcons.Where(i => !i.IsHidden && i.Icon != null && !DrawnByUs.Contains(i.GUID)).ToList();
            string KeyOf(TrayIcon i) => !string.IsNullOrEmpty(i.Path) ? Path.GetFileName(i.Path) : i.GUID.ToString();
            var pinned = icons.Where(i =>
            {
                string k = KeyOf(i);
                if (_theme.HiddenTray != null && _theme.HiddenTray.Contains(k, StringComparer.OrdinalIgnoreCase)) return false;
                if (_theme.PromotedTray != null && _theme.PromotedTray.Contains(k, StringComparer.OrdinalIgnoreCase)) return true;
                return AlwaysShown.Contains(i.GUID) ||
                       (i.Path != null && _promoted.Contains(Path.GetFileName(i.Path)));
            }).ToList();
            var overflow = icons.Except(pinned).ToList();

            Sync(_pinnedTray, pinned);
            Sync(_overflowTray, overflow);
            bool effTray = MonCfg()?.ShowTray ?? _theme.ShowTray;
            ChevronButton.Visibility = effTray && overflow.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DumpTray(icons);
        }

        private string _lastTrayDump;
        private void DumpTray(List<TrayIcon> icons)
        {
            string dump = string.Join("\n", icons.Select(i => $"{i.Title} | guid={i.GUID} | path={i.Path} | hidden={i.IsHidden}"));
            if (dump == _lastTrayDump) return;
            _lastTrayDump = dump;
            try { File.WriteAllText(Path.Combine(Theme.Folder, "tray.txt"), dump); } catch { }
        }

        private static void Sync(ObservableCollection<TrayIcon> target, List<TrayIcon> wanted)
        {
            if (target.SequenceEqual(wanted)) return;
            for (int i = target.Count - 1; i >= 0; i--) if (!wanted.Contains(target[i])) target.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < target.Count && target[i] == wanted[i]) continue;
                int at = target.IndexOf(wanted[i]);
                if (at >= 0) target.Move(at, i); else target.Insert(i, wanted[i]);
            }
        }

        private void Chevron_Click(object sender, RoutedEventArgs e)
        {
            if (OverflowPopup.IsOpen)
            {
                OverflowPopup.IsOpen = false;
                return;
            }
            // Same look as Start: tinted with the taskbar colour when Windows shows accent on Start/taskbar,
            // or whatever background the bar is customised to.
            var (tint, brush, neutral) = Surface.For(_theme);
            OverflowBorder.Background = neutral ? (Brush)Application.Current.Resources["MenuBg"]
                : brush ?? new SolidColorBrush(tint ?? Color.FromRgb(0x2C, 0x2C, 0x2C)); // keep the setting's own transparency
            OverflowBorder.BorderBrush = _theme.BackgroundMode == "Transparent"
                ? Brushes.Transparent
                : (neutral ? (Brush)Application.Current.Resources["MenuBorder"] : new SolidColorBrush(Surface.ThemeBorder(_theme, minAlpha: 0x36)));
            OverflowBorder.Effect = _theme.BackgroundMode == "Transparent" ? null
                : new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.3 };
            bool glass = !neutral && tint != null && brush == null; // acrylic-style setting
            OverflowBorder.Margin = new Thickness(glass ? 0 : 12);
            if (glass) { OverflowBorder.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); OverflowBorder.Effect = null; }
            string edge = EffectiveEdge();
            OverflowPopup.Placement = edge switch
            {
                "Top" => System.Windows.Controls.Primitives.PlacementMode.Bottom,
                "Left" => System.Windows.Controls.Primitives.PlacementMode.Right,
                "Right" => System.Windows.Controls.Primitives.PlacementMode.Left,
                _ => System.Windows.Controls.Primitives.PlacementMode.Top
            };
            OverflowPopup.HorizontalOffset = edge == "Left" ? 4 : edge == "Right" ? -4 : 0;
            OverflowPopup.VerticalOffset = edge == "Top" ? 4 : edge == "Bottom" ? -4 : 0;
            OverflowPopup.IsOpen = true;
            _overflowWatcher ??= new Native.OutsideClickWatcher(
                Dispatcher,
                IsPointInsideOverflowOrChevron,
                (_, _) => { if (OverflowPopup.IsOpen) OverflowPopup.IsOpen = false; });
            _overflowWatcher.Start();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (System.Windows.PresentationSource.FromVisual(OverflowBorder) is System.Windows.Interop.HwndSource src)
                {
                    Native.ApplyCaptureExclusion(src.Handle, _theme.ExcludeFromCapture);
                    if (glass)
                    {
                        // blur behind the popup itself, clipped to its rounded shape
                        Backdrop.SetAcrylic(src.Handle, tint);
                        double s = Native.GetDpiForWindow(src.Handle) / 96.0; if (s <= 0) s = 1;
                        Backdrop.RoundRegion(src.Handle, (int)(OverflowBorder.ActualWidth * s), (int)(OverflowBorder.ActualHeight * s),
                            (int)(OverflowBorder.CornerRadius.TopLeft * s));
                    }
                }
            });
            RotateChevron(true);
        }

        private bool IsPointInsideOverflowOrChevron(int x, int y)
        {
            if (!OverflowPopup.IsOpen) return true;
            if (IsScreenPointInElement(ChevronButton, x, y)) return true;
            if (System.Windows.PresentationSource.FromVisual(OverflowBorder) is System.Windows.Interop.HwndSource src
                && src.Handle != IntPtr.Zero && Native.GetWindowRect(src.Handle, out var r))
                return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
            return false;
        }

        private void Overflow_Closed(object sender, EventArgs e)
        {
            _overflowWatcher?.Stop();
            RotateChevron(false);
        }

        private void RotateChevron(bool open) =>
            ChevronRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(open ? 180 : 0, TimeSpan.FromMilliseconds(_theme.Animations ? 180 : 0))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        // ---- forward mouse input to the app that owns the icon ----

        private static TrayIcon IconOf(object sender) => (sender as FrameworkElement)?.DataContext as TrayIcon;

        private static void UpdatePlacement(FrameworkElement el, TrayIcon icon)
        {
            try
            {
                var tl = el.PointToScreen(new Point(0, 0));
                var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
                icon.Placement = new ManagedShell.Interop.NativeMethods.Rect
                {
                    Left = (int)tl.X, Top = (int)tl.Y, Right = (int)br.X, Bottom = (int)br.Y
                };
            }
            catch { }
        }

        private bool _suppressTrayClick;

        private static void PrepareForegroundForTray(TrayIcon icon)
        {
            Native.ReleaseForegroundIfSelf();
            uint trayPid = 0;
            if (icon?.HWnd is IntPtr h && h != IntPtr.Zero)
                Native.GetWindowThreadProcessId(h, out trayPid);
            if (trayPid != 0) Native.AllowSetForegroundWindow((int)trayPid);
            Native.AllowSetForegroundWindow(-1);
        }

        private static bool DismissOpenNativeMenu()
        {
            IntPtr menu = Native.FindWindow("#32768", null);
            if (menu != IntPtr.Zero && Native.IsWindowVisible(menu))
            {
                Native.PostMessage(menu, 0x001F /*WM_CANCELMODE*/, IntPtr.Zero, IntPtr.Zero);
                Native.PostMessage(menu, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return true;
            }
            return false;
        }

        private void Tray_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (IconOf(sender) is not TrayIcon icon) return;
            _suppressTrayClick = false;
            if (e.ChangedButton == MouseButton.Left && DismissOpenNativeMenu())
            {
                _suppressTrayClick = true;
                e.Handled = true;
                return;
            }
            UpdatePlacement((FrameworkElement)sender, icon);
            PrepareForegroundForTray(icon);
            icon.IconMouseDown(e.ChangedButton, MouseHelper.GetCursorPositionParam(),
                System.Windows.Forms.SystemInformation.DoubleClickTime);
            e.Handled = true;
        }

        private void Tray_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (IconOf(sender) is not TrayIcon icon) return;
            if (e.ChangedButton == MouseButton.Right && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                string k = !string.IsNullOrEmpty(icon.Path) ? Path.GetFileName(icon.Path) : icon.GUID.ToString();
                bool isOver = OverflowPopup.IsOpen;
                _theme.PromotedTray ??= new();
                _theme.HiddenTray ??= new();
                if (isOver)
                {
                    _theme.HiddenTray.RemoveAll(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
                    if (!_theme.PromotedTray.Contains(k, StringComparer.OrdinalIgnoreCase)) _theme.PromotedTray.Add(k);
                }
                else
                {
                    _theme.PromotedTray.RemoveAll(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
                    if (!_theme.HiddenTray.Contains(k, StringComparer.OrdinalIgnoreCase)) _theme.HiddenTray.Add(k);
                }
                RefreshTray();
                TaskbarHost.RequestSave();
                e.Handled = true;
                return;
            }
            if (_suppressTrayClick)
            {
                _suppressTrayClick = false;
                e.Handled = true;
                return;
            }
            UpdatePlacement((FrameworkElement)sender, icon);
            PrepareForegroundForTray(icon);
            icon.IconMouseUp(e.ChangedButton, MouseHelper.GetCursorPositionParam(),
                System.Windows.Forms.SystemInformation.DoubleClickTime);
            e.Handled = true; // don't open our own context menu
            if (OverflowPopup.IsOpen && e.ChangedButton == MouseButton.Left) OverflowPopup.IsOpen = false;
        }

        private void Tray_MouseEnter(object sender, MouseEventArgs e)
        {
            if (IconOf(sender) is not TrayIcon icon) return;
            ((Border)sender).Background = (Brush)Resources["HoverBrush"];
            UpdatePlacement((FrameworkElement)sender, icon);
            icon.IconMouseEnter(MouseHelper.GetCursorPositionParam());
        }

        private void Tray_MouseLeave(object sender, MouseEventArgs e)
        {
            if (IconOf(sender) is not TrayIcon icon) return;
            ((Border)sender).Background = Brushes.Transparent;
            icon.IconMouseLeave(MouseHelper.GetCursorPositionParam());
        }

        private void Tray_MouseMove(object sender, MouseEventArgs e) =>
            IconOf(sender)?.IconMouseMove(MouseHelper.GetCursorPositionParam());
    }
}
