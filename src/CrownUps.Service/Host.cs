using System;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using CrownUps.Core.Control;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;

namespace CrownUps.Service
{
    public sealed class Options
    {
        public bool Console, DryRun, Install, Uninstall;
        public string DataDir;
        public int Port = AppPaths.DefaultPort;

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--console": o.Console = true; break;
                    case "--dry-run": o.DryRun = true; break;
                    case "--install": o.Install = true; break;
                    case "--uninstall": o.Uninstall = true; break;
                    case "--data": if (i + 1 < args.Length) o.DataDir = args[++i]; break;
                    case "--port": if (i + 1 < args.Length) int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out o.Port); break;
                }
            }
            return o;
        }
    }

    /// <summary>Wires the engine, stores and API together. Used by both the Windows service and console mode.</summary>
    public sealed class Host : IDisposable
    {
        private readonly Options _options;
        private Engine _engine;
        private ApiServer _api;
        private ControlServer _control;

        public Host(Options options) { _options = options; }

        public void Start()
        {
            var paths = new AppPaths(_options.DataDir);
            Directory.CreateDirectory(paths.DataDir);
            if (IsSystem()) SecureDataDir(paths.DataDir);
            Directory.CreateDirectory(paths.LogDir);
            Directory.CreateDirectory(paths.HistoryDir);
            ServiceLog.Init(paths.ServiceLogFile);
            ServiceLog.Write($"Crown UPS Monitor service {Engine.Version} starting (data: {paths.DataDir}, dry-run: {_options.DryRun})");

            var settings = new SettingsStore(paths.SettingsFile);
            var events = new EventStore(paths.EventsFile);
            var history = new HistoryStore(paths.HistoryDir);
            File.WriteAllText(paths.PortFile, _options.Port.ToString(CultureInfo.InvariantCulture));
            // Versions up to 1.1.3 let any local user change settings with this shared token. Changes now need administrator approval.
            try { if (File.Exists(paths.TokenFile)) { File.Delete(paths.TokenFile); ServiceLog.Write("Removed the old api.token file"); } }
            catch (Exception ex) { ServiceLog.Write("Could not remove the old api.token file: " + ex.Message); }

            if (string.IsNullOrEmpty(settings.Current.BatteryInstalledDate))
                settings.Update(new System.Collections.Generic.Dictionary<string, object> { ["BatteryInstalledDate"] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
            var battery = new BatteryHealth(paths.BatteryFile, events);
            battery.RepairOldData(events.Since(0, 1000));
            battery.EnsureTestSchedule(settings.Current);
            battery.SeedRestSamples(history.RecentBatteryReadings(15));

            _engine = new Engine(settings, events, history, battery, _options.DryRun);
            _engine.Start();

            _control = new ControlServer(ControlChannel.PipeName(_options.Port), new ControlHandler(_engine, settings, events));
            _control.Start();

            string www = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "www");
            _api = new ApiServer(_options.Port, www, _engine, settings, events, history);
            try
            {
                _api.Start();
            }
            catch (Exception ex)
            {
                // The dashboard is optional; UPS protection keeps running without it.
                ServiceLog.Write($"Could not start the dashboard API on port {_options.Port}: {ex.Message}");
                events.Add("service", "warning", "Dashboard could not start", $"Port {_options.Port} is unavailable: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _api?.Dispose();
            _control?.Dispose();
            _engine?.Stop();
            ServiceLog.Write("Service stopped");
        }

        private static bool IsSystem()
        {
            using (var id = WindowsIdentity.GetCurrent()) return id.IsSystem;
        }

        /// <summary>
        /// ProgramData\CrownUPS: SYSTEM and Administrators can change it; other local users can only read it
        /// (the tray app reads the port file; history and logs stay readable for troubleshooting).
        /// </summary>
        private static void SecureDataDir(string dir)
        {
            try
            {
                var sec = new DirectorySecurity();
                sec.SetAccessRuleProtection(true, false);
                var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(dir, sec);
            }
            catch (Exception ex)
            {
                ServiceLog.Write("Could not secure data folder: " + ex.Message);
            }
        }
    }
}
