using System;
using System.IO;

namespace CrownUps.Core.Util
{
    /// <summary>Where the service keeps its data. The tray app reads the API port and token from here.</summary>
    public sealed class AppPaths
    {
        public const int DefaultPort = 47815;

        public AppPaths(string dataDir = null)
        {
            DataDir = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CrownUPS")
                : Path.GetFullPath(dataDir);
        }

        public string DataDir { get; }
        public string SettingsFile => Path.Combine(DataDir, "settings.json");
        /// <summary>Shared change token used up to version 1.1.3; the service deletes it on start.</summary>
        public string TokenFile => Path.Combine(DataDir, "api.token");
        public string PortFile => Path.Combine(DataDir, "api.port");
        public string BatteryFile => Path.Combine(DataDir, "battery.json");
        public string LogDir => Path.Combine(DataDir, "logs");
        public string HistoryDir => Path.Combine(DataDir, "history");
        public string EventsFile => Path.Combine(LogDir, "events.log");
        public string ServiceLogFile => Path.Combine(LogDir, "service.log");
    }
}
