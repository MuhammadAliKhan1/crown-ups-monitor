using System.Windows.Forms;
using Microsoft.Win32;

namespace CrownUps.Tray
{
    /// <summary>"Start when I sign in": a per-user Run entry that opens the app minimized to the tray.</summary>
    internal static class StartupRegistration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "CrownUPS";

        public static bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, $"\"{Application.ExecutablePath}\" --minimized");
                else key.DeleteValue(ValueName, false);
            }
        }
    }
}
