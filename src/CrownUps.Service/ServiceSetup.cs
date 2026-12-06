using System;
using System.Diagnostics;
using System.Reflection;

namespace CrownUps.Service
{
    /// <summary>Registers / removes the Windows service with sc.exe (run elevated, normally by the installer).</summary>
    internal static class ServiceSetup
    {
        private const string DisplayName = "Crown UPS Monitor";
        private const string Description = "Monitors a Crown (Megatec protocol) UPS over USB or serial and shuts Windows down safely during a power cut.";

        public static int Install()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string name = Program.ServiceName;

            Sc($"stop {name}", ignoreErrors: true);
            WaitForStop(name);
            int exists = Sc($"query {name}", ignoreErrors: true);
            string binPath = $"binPath= \"\\\"{exe}\\\"\"";
            int rc = exists == 0
                ? Sc($"config {name} {binPath} start= auto DisplayName= \"{DisplayName}\"")
                : Sc($"create {name} {binPath} start= auto DisplayName= \"{DisplayName}\"");
            if (rc != 0) return rc;

            Sc($"description {name} \"{Description}\"", ignoreErrors: true);
            // Restart automatically if it ever crashes: after 5 s, 5 s, then 30 s; reset the counter after a day.
            Sc($"failure {name} reset= 86400 actions= restart/5000/restart/5000/restart/30000", ignoreErrors: true);
            Sc($"failureflag {name} 1", ignoreErrors: true);
            Sc($"start {name}", ignoreErrors: true);
            return 0;
        }

        public static int Uninstall()
        {
            string name = Program.ServiceName;
            Sc($"stop {name}", ignoreErrors: true);
            WaitForStop(name);
            Sc($"delete {name}", ignoreErrors: true);
            return 0;
        }

        private static void WaitForStop(string name)
        {
            for (int i = 0; i < 20; i++)
            {
                string output = ScOutput($"query {name}");
                if (output == null || output.IndexOf("STOPPED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    output.IndexOf("1060", StringComparison.Ordinal) >= 0) return;
                System.Threading.Thread.Sleep(500);
            }
        }

        private static int Sc(string args, bool ignoreErrors = false)
        {
            var psi = new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 && !ignoreErrors) Console.Error.WriteLine($"sc {args} failed ({p.ExitCode}): {output}");
                return p.ExitCode;
            }
        }

        private static string ScOutput(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    return output;
                }
            }
            catch { return null; }
        }
    }
}
