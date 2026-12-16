using System;
using System.Collections.Generic;
using System.Globalization;

namespace CrownUps.Core.Settings
{
    /// <summary>
    /// Service settings, stored as JSON in %ProgramData%\CrownUPS\settings.json.
    /// Defaults are chosen so the app protects the PC out of the box.
    /// </summary>
    public sealed class AppSettings
    {
        // Automatic shutdown
        public bool ShutdownEnabled { get; set; } = true;
        /// <summary>Shut down after this many seconds on battery (0 = off).</summary>
        public int ShutdownAfterSeconds { get; set; } = 60;
        /// <summary>Also shut down when the estimated battery charge falls to this % (0 = off).</summary>
        public int ShutdownAtBatteryPercent { get; set; } = 0;
        /// <summary>Shut down immediately when the UPS reports low battery.</summary>
        public bool ShutdownOnLowBattery { get; set; } = true;
        /// <summary>"shutdown" or "hibernate".</summary>
        public string ShutdownAction { get; set; } = "shutdown";
        /// <summary>Seconds of on-screen warning before Windows turns off.</summary>
        public int ShutdownWarningSeconds { get; set; } = 10;

        // Notifications (shown by the tray app)
        public bool NotifyPowerEvents { get; set; } = true;
        public bool NotifyConnectionEvents { get; set; } = true;
        /// <summary>Warn when load reaches this % (0 = off).</summary>
        public int OverloadPercent { get; set; } = 80;

        // Connection
        /// <summary>"usb" or "serial".</summary>
        public string Connection { get; set; } = "usb";
        public string SerialPort { get; set; } = "";
        /// <summary>USB VID:PID list to look for. 0001:0000 is the Megatec MEC0003 USB chip.</summary>
        public string UsbDeviceIds { get; set; } = "0001:0000";
        public int PollSeconds { get; set; } = 2;

        // Display and data
        public string UpsName { get; set; } = "Crown Micro CMUS-1200-M";
        /// <summary>Rated output in watts, used to show load in watts (the UPS does not report it).</summary>
        public int RatedWatts { get; set; } = 720;
        public int HistoryDays { get; set; } = 30;

        // Battery health
        /// <summary>Date the current battery was installed (yyyy-MM-dd). Set to the first-run date if empty.</summary>
        public string BatteryInstalledDate { get; set; } = "";
        /// <summary>Expected life of the battery in years (sealed lead-acid UPS batteries: typically 3-5).</summary>
        public int BatteryExpectedLifeYears { get; set; } = 3;
        /// <summary>Run a 10-second battery test every this many days (0 = off).</summary>
        public int BatteryAutoTestDays { get; set; } = 30;
        /// <summary>The automatic test starts only from this local hour (0–23)...</summary>
        public int BatteryTestFromHour { get; set; } = 10;
        /// <summary>...until this local hour (0–23, not included). Can wrap past midnight (20 to 2); equal to the start = any time.</summary>
        public int BatteryTestToHour { get; set; } = 20;

        public AppSettings Clone() => (AppSettings)MemberwiseClone();

        /// <summary>The automatic battery test may start during this local hour.</summary>
        public bool InBatteryTestHours(int hour)
        {
            int from = BatteryTestFromHour, to = BatteryTestToHour;
            if (from == to) return true;
            return from < to ? hour >= from && hour < to : hour >= from || hour < to;
        }

        /// <summary>The earliest local time at or after <paramref name="local"/> when the automatic test may start.</summary>
        public DateTime NextBatteryTestTime(DateTime local)
        {
            if (InBatteryTestHours(local.Hour)) return local;
            DateTime start = local.Date.AddHours(BatteryTestFromHour);
            return start > local ? start : start.AddDays(1);
        }

        /// <summary>The test hours in words, for example "10:00–20:00" or "at any time".</summary>
        public string BatteryTestHoursText() =>
            BatteryTestFromHour == BatteryTestToHour ? "at any time" : $"{BatteryTestFromHour:00}:00–{BatteryTestToHour:00}:00";

        /// <summary>Applies known keys from a JSON object, clamping every value to a safe range. Returns the names changed.</summary>
        public List<string> Apply(IDictionary<string, object> values)
        {
            var changed = new List<string>();
            foreach (var kv in values)
            {
                string before = Describe(kv.Key);
                switch (kv.Key)
                {
                    case nameof(ShutdownEnabled): ShutdownEnabled = ToBool(kv.Value, ShutdownEnabled); break;
                    case nameof(ShutdownAfterSeconds): ShutdownAfterSeconds = Clamp(ToInt(kv.Value, ShutdownAfterSeconds), 0, 3600); break;
                    case nameof(ShutdownAtBatteryPercent): ShutdownAtBatteryPercent = Clamp(ToInt(kv.Value, ShutdownAtBatteryPercent), 0, 90); break;
                    case nameof(ShutdownOnLowBattery): ShutdownOnLowBattery = ToBool(kv.Value, ShutdownOnLowBattery); break;
                    case nameof(ShutdownAction):
                        string a = Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.ToLowerInvariant();
                        if (a == "shutdown" || a == "hibernate") ShutdownAction = a;
                        break;
                    case nameof(ShutdownWarningSeconds): ShutdownWarningSeconds = Clamp(ToInt(kv.Value, ShutdownWarningSeconds), 0, 300); break;
                    case nameof(NotifyPowerEvents): NotifyPowerEvents = ToBool(kv.Value, NotifyPowerEvents); break;
                    case nameof(NotifyConnectionEvents): NotifyConnectionEvents = ToBool(kv.Value, NotifyConnectionEvents); break;
                    case nameof(OverloadPercent): OverloadPercent = Clamp(ToInt(kv.Value, OverloadPercent), 0, 100); break;
                    case nameof(Connection):
                        string c = Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.ToLowerInvariant();
                        if (c == "usb" || c == "serial") Connection = c;
                        break;
                    case nameof(SerialPort): SerialPort = Limit(kv.Value, 16); break;
                    case nameof(UsbDeviceIds): UsbDeviceIds = Limit(kv.Value, 200); break;
                    case nameof(PollSeconds): PollSeconds = Clamp(ToInt(kv.Value, PollSeconds), 1, 30); break;
                    case nameof(UpsName): UpsName = Limit(kv.Value, 80); break;
                    case nameof(RatedWatts): RatedWatts = Clamp(ToInt(kv.Value, RatedWatts), 0, 100000); break;
                    case nameof(HistoryDays): HistoryDays = Clamp(ToInt(kv.Value, HistoryDays), 1, 3650); break;
                    case nameof(BatteryInstalledDate):
                        string d = Limit(kv.Value, 10);
                        if (DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt) &&
                            dt.Year >= 2000 && dt <= DateTime.Now.Date.AddDays(1))
                            BatteryInstalledDate = d;
                        break;
                    case nameof(BatteryExpectedLifeYears): BatteryExpectedLifeYears = Clamp(ToInt(kv.Value, BatteryExpectedLifeYears), 1, 15); break;
                    case nameof(BatteryAutoTestDays): BatteryAutoTestDays = Clamp(ToInt(kv.Value, BatteryAutoTestDays), 0, 365); break;
                    case nameof(BatteryTestFromHour): BatteryTestFromHour = Clamp(ToInt(kv.Value, BatteryTestFromHour), 0, 23); break;
                    case nameof(BatteryTestToHour): BatteryTestToHour = Clamp(ToInt(kv.Value, BatteryTestToHour), 0, 23); break;
                    default: continue;
                }
                if (Describe(kv.Key) != before) changed.Add(kv.Key);
            }
            // A zero timer with no other trigger would never shut down; keep at least the low-battery trigger.
            if (ShutdownEnabled && ShutdownAfterSeconds == 0 && ShutdownAtBatteryPercent == 0) ShutdownOnLowBattery = true;
            return changed;
        }

        /// <summary>A setting's value as text (for event messages), or null for an unknown name.</summary>
        public string Describe(string name)
        {
            var p = GetType().GetProperty(name);
            return p == null ? null : Convert.ToString(p.GetValue(this), CultureInfo.InvariantCulture);
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;

        private static int ToInt(object v, int fallback)
        {
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        private static bool ToBool(object v, bool fallback)
        {
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        private static string Limit(object v, int max)
        {
            string s = (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }
    }
}
