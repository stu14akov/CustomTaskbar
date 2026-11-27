using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace CustomTaskbar
{
    /// <summary>Reads the apps pinned to the Windows taskbar, in their on-screen order.</summary>
    internal static class PinnedImport
    {
        public static string PinnedFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        /// <summary>True for shortcuts that live in Windows' own pinned folder.</summary>
        public static bool IsWindowsPin(string path) =>
            path != null && path.StartsWith(PinnedFolder, StringComparison.OrdinalIgnoreCase);

        public static List<string> GetSystemPinned()
        {
            if (!Directory.Exists(PinnedFolder)) return new();
            var files = Directory.GetFiles(PinnedFolder, "*.lnk").ToList();

            // The order lives in the binary "Favorites" value; it embeds each shortcut's
            // file name, so the position of each name in the blob gives the order.
            string blob = "";
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband",
                    "Favorites", null) is byte[] data)
            {
                blob = Encoding.Unicode.GetString(data) + "\0" +
                       (data.Length > 1 ? Encoding.Unicode.GetString(data, 1, data.Length - 1) : "");
            }

            int Pos(string f)
            {
                int i = blob.IndexOf(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase);
                return i < 0 ? int.MaxValue : i;
            }

            return files
                .OrderBy(Pos)
                .ThenBy(f => File.GetCreationTimeUtc(f))
                .ToList();
        }

        /// <summary>Exe a shortcut points to (null for Store apps and special shortcuts).</summary>
        public static string ResolveTarget(string lnk)
        {
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(type);
                dynamic sc = shell.CreateShortcut(lnk);
                string target = sc.TargetPath;
                return string.IsNullOrWhiteSpace(target) ? null : target;
            }
            catch { return null; }
        }
    }
}
