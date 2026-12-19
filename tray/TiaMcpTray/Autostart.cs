using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TiaMcpTray
{
    /// <summary>"Start with Windows" through HKCU\Software\Microsoft\Windows\CurrentVersion\Run (per user, no admin rights).</summary>
    public static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "TiaMcpTray";

        private static string Command => "\"" + Application.ExecutablePath + "\"";

        public static bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key?.GetValue(ValueName) is string value && value.Length > 0;
                }
            }
        }

        /// <summary>True when the entry exists but points at another copy of the tray app.</summary>
        public static bool PointsElsewhere
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key?.GetValue(ValueName) is string value && value.Length > 0 &&
                           !string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey, true))
            {
                if (key == null) throw new InvalidOperationException("Cannot open HKCU\\" + RunKey);
                if (enabled)
                {
                    key.SetValue(ValueName, Command, RegistryValueKind.String);
                }
                else if (key.GetValue(ValueName) != null)
                {
                    key.DeleteValue(ValueName, false);
                }
            }
            TrayLog.Write(enabled ? $"Autostart enabled: {Command}" : "Autostart disabled.");
        }
    }
}
