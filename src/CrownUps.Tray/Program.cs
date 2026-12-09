using System;
using System.Threading;
using System.Windows.Forms;

namespace CrownUps.Tray
{
    internal static class Program
    {
        private const string MutexName = @"Local\CrownUPS.Tray";
        private const string ShowEventName = @"Local\CrownUPS.Tray.Show";

        [STAThread]
        private static void Main(string[] args)
        {
            bool minimized = false, devTools = false;
            string dataDir = null, control = null, reply = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--minimized": minimized = true; break;
                    case "--devtools": devTools = true; break;
                    case "--data": if (i + 1 < args.Length) dataDir = args[++i]; break;
                    // The approved copy that delivers one change to the service (see AdminApproval).
                    case "--control": if (i + 1 < args.Length) control = args[++i]; break;
                    case "--reply": if (i + 1 < args.Length) reply = args[++i]; break;
                    case "--set-startup":
                        // Used by the installer, which runs this as the signed-in user (not the administrator account that
                        // approved the install), so the "start when I sign in" entry goes to the right user.
                        string value = i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : "";
                        try { StartupRegistration.Set(value == "on"); return; }
                        catch { Environment.Exit(1); return; }
                }
            }

            if (control != null)
            {
                AdminApproval.RunHelper(control, reply, dataDir);
                return;
            }

            using (var mutex = new Mutex(true, MutexName + DevSuffix(dataDir), out bool firstInstance))
            {
                if (!firstInstance)
                {
                    // Already running: ask the running copy to show its window.
                    try { EventWaitHandle.OpenExisting(ShowEventName + DevSuffix(dataDir)).Set(); } catch { }
                    return;
                }

                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName + DevSuffix(dataDir)))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new TrayContext(minimized, dataDir, devTools, showEvent));
                }
            }
        }

        /// <summary>A development run (--data) gets its own single-instance names, so it can run next to the installed app.</summary>
        private static string DevSuffix(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) return "";
            string full = System.IO.Path.GetFullPath(dataDir).TrimEnd('\\').ToUpperInvariant();
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return ".Dev." + BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(full)), 0, 6).Replace("-", "");
        }
    }
}
