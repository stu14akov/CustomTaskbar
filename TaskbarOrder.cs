using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace CustomTaskbar
{
    /// <summary>Reads the button order straight from the visible Windows taskbar (UI Automation).</summary>
    internal static class TaskbarOrder
    {
        public static List<string> Capture()
        {
            var result = new List<string>();
            try
            {
                IntPtr tray = SystemTaskbar.ExplorerTray();
                if (tray == IntPtr.Zero || !Native.IsWindowVisible(tray)) return result;
                var root = AutomationElement.FromHandle(tray);

                // Windows 11
                var buttons = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"))
                    .Cast<AutomationElement>().ToList();

                // Windows 10
                if (buttons.Count == 0)
                {
                    var list = root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ClassNameProperty, "MSTaskListWClass"));
                    if (list != null)
                        buttons = list.FindAll(TreeScope.Children, Condition.TrueCondition).Cast<AutomationElement>().ToList();
                }

                foreach (var b in buttons.OrderBy(b => b.Current.BoundingRectangle.Left))
                {
                    // Keep the raw label: it says whether the app is pinned.
                    string name = b.Current.Name?.Trim();
                    if (!string.IsNullOrEmpty(name)) result.Add(name);
                }
            }
            catch { }
            return result;
        }

        public static bool IsPinnedLabel(string raw) =>
            Regex.IsMatch(raw ?? "", @"(закреплен|pinned)", RegexOptions.IgnoreCase);

        /// <summary>"Приложение Telegram —1 запущенное окно закреплено" -> "Telegram".</summary>
        public static string BaseName(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return "";
            n = Regex.Replace(n, @"^(Приложение|App)\s+", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+[-—–]\s*\D*\d.*$", "");
            n = Regex.Replace(n, @"\s*[-—–]\s*\d.*$", "");
            n = Regex.Replace(n, @"\s+(закреплено|закреплён|pinned)$", "", RegexOptions.IgnoreCase);
            return n.Trim();
        }

        public static bool Matches(string orderName, IEnumerable<string> candidates)
        {
            string n = BaseName(orderName).ToLowerInvariant();
            foreach (var raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string c = raw.Trim().ToLowerInvariant();
                if (c == n) return true;
                if (c.Length >= 3 && n.Length >= 3 && (n.StartsWith(c) || c.StartsWith(n))) return true;
            }
            return false;
        }
    }
}
