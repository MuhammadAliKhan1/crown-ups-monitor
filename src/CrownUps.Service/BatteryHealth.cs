using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;

namespace CrownUps.Service
{
    /// <summary>One load measurement: battery voltage while the UPS runs on battery, a few seconds in.</summary>
    public sealed class BatteryMeasurement
    {
        public long Time { get; set; }
        /// <summary>"test" (10-second battery test) or "outage" (real power cut).</summary>
        public string Source { get; set; }
        public double LoadPercent { get; set; }
        public double LoadedVoltage { get; set; }
        public double RestVoltage { get; set; }
        public double NominalVoltage { get; set; }
        public int Samples { get; set; }
        /// <summary>Measurement method version; older methods are ignored.</summary>
        public int Method { get; set; }
        /// <summary>The battery collapsed (below 10.5 V per 12 V block) or the UPS reported a fault / low battery.</summary>
        public bool Failed { get; set; }
    }

    public sealed class BatteryState
    {
        public List<BatteryMeasurement> Measurements { get; set; } = new List<BatteryMeasurement>();
        public long LastTestTime { get; set; }
        public long LastOutageEnd { get; set; }
        public long StatsSince { get; set; }
        public int OutageCount { get; set; }
        public double OnBatterySeconds { get; set; }
        public string LastVerdict { get; set; }
    }

    /// <summary>
    /// Estimates battery health. Megatec UPSes do not report health, so this measures how far the battery voltage
    /// drops under load during battery tests and power cuts. Ageing lead-acid batteries have higher internal resistance,
    /// so the same load pulls the voltage down further. Results are compared with the battery's own first measurements,
    /// combined with its age.
    /// </summary>
    public sealed class BatteryHealth
    {
        private const double FullOcvPerBlock = 12.73;   // open-circuit voltage of a charged 12 V lead-acid block
        private const double CollapsePerBlock = 10.5;    // below this under a short load the battery is exhausted
        private readonly string _path;
        private readonly EventStore _events;
        private readonly object _lock = new object();
        private BatteryState _state;

        // Current on-battery window
        private sealed class Window
        {
            public DateTime Start;
            public string Source;
            public double Rest;
            public double Nominal;
            public double MinV = double.MaxValue, LoadAtMin;
            public int Count;
            public bool Failed;
            public bool Done;
        }
        private Window _window;
        private double _restVoltage;
        private DateTime _lastObserve = DateTime.MinValue;
        private bool _wasOutage;

        public BatteryHealth(string path, EventStore events)
        {
            _path = path;
            _events = events;
            _state = Load();
            if (_state.StatsSince == 0) { _state.StatsSince = Now(); Save(); }
        }

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public DateTime LastTestUtc { get { lock (_lock) return FromMs(_state.LastTestTime); } }
        public DateTime LastOutageEndUtc { get { lock (_lock) return FromMs(_state.LastOutageEnd); } }

        private static DateTime FromMs(long ms) => ms <= 0 ? DateTime.MinValue : DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

        /// <summary>Schedules the first automatic test about an hour after first run, so a baseline exists early.</summary>
        public void EnsureTestSchedule(AppSettings s)
        {
            lock (_lock)
            {
                if (_state.LastTestTime != 0 || s.BatteryAutoTestDays <= 0) return;
                _state.LastTestTime = Now() - s.BatteryAutoTestDays * 86400000L + 3600000L;
                Save();
            }
        }

        public void MarkTestStarted()
        {
            lock (_lock) { _state.LastTestTime = Now(); Save(); }
        }

        /// <summary>Called once per poll with the latest reading (null when the UPS is unreachable).</summary>
        public void Observe(UpsReading r, bool outage, bool testActive, AppSettings s)
        {
            DateTime now = DateTime.UtcNow;
            double dt = _lastObserve == DateTime.MinValue ? 0 : Math.Min(30, (now - _lastObserve).TotalSeconds);
            _lastObserve = now;

            lock (_lock)
            {
                if (outage) _state.OnBatterySeconds += dt;
                if (_wasOutage && !outage) { _state.LastOutageEnd = Now(); Save(); }
                if (!_wasOutage && outage) { _state.OutageCount++; Save(); }
                _wasOutage = outage;
            }

            if (r == null) { _window = null; return; }
            double v = r.BatteryVoltageTotal ?? 0;
            bool droppedFromRest = _restVoltage > 0 && v > 0 && v < _restVoltage - 0.6;
            bool onBattery = outage || (testActive && (r.TestInProgress || r.UtilityFail || droppedFromRest));

            if (!onBattery)
            {
                if (_window != null && !_window.Done) Finish(_window, s);
                _window = null;
                if (!r.UtilityFail && !r.TestInProgress && v > 0) _restVoltage = v;
                return;
            }

            if (_window == null)
                _window = new Window { Start = now, Source = outage ? "outage" : "test", Rest = _restVoltage, Nominal = r.NominalBatteryVoltage };
            if (_window.Done) return;

            double age = (now - _window.Start).TotalSeconds;
            double end = _window.Source == "test" ? 12 : 16;
            // The UPS's readings lag a few seconds, so the lowest voltage in the window is the most settled value.
            if (age >= 2 && age <= end && v > 0 && r.LoadPercent.HasValue)
            {
                if (v < _window.MinV) { _window.MinV = v; _window.LoadAtMin = r.LoadPercent.Value; }
                _window.Count++;
                double blocks = Math.Max(1, (_window.Nominal > 0 ? _window.Nominal : r.NominalBatteryVoltage) / 12.0);
                if (r.UpsFailed || r.BatteryLow || v < CollapsePerBlock * blocks) _window.Failed = true;
            }
            if (age > end) Finish(_window, s);
        }

        private void Finish(Window w, AppSettings s)
        {
            w.Done = true;
            if (w.Count == 0 || w.Rest <= 0 || w.MinV > w.Rest - 0.3)
            {
                if (w.Source == "test")
                    _events.Add("battery_test", "warning", "Battery test gave no reading", "The UPS did not seem to run on battery during the test. Try again later.");
                return;
            }
            var m = new BatteryMeasurement
            {
                Time = Now(),
                Source = w.Source,
                LoadPercent = Math.Round(w.LoadAtMin, 1),
                LoadedVoltage = Math.Round(w.MinV, 2),
                RestVoltage = Math.Round(w.Rest, 2),
                NominalVoltage = w.Nominal,
                Samples = w.Count,
                Failed = w.Failed,
                Method = CurrentMethod
            };
            lock (_lock)
            {
                _state.Measurements.Add(m);
                if (_state.Measurements.Count > 500) _state.Measurements.RemoveRange(0, _state.Measurements.Count - 500);
                Save();
            }

            var summary = GetSummary(s);
            string text = $"{m.RestVoltage - m.LoadedVoltage:0.0} V drop ({m.RestVoltage:0.0} to {m.LoadedVoltage:0.0} V) under {m.LoadPercent:0}% load";
            if (m.Failed)
                _events.Add("battery_test", "critical", (w.Source == "test" ? "Battery test failed" : "Battery collapsed during the power cut") + ": replace the battery",
                    text + ". The battery could not hold its voltage.");
            else if (w.Source == "test")
                _events.Add("battery_test", "info", "Battery test passed", text + (summary.HealthPercent.HasValue ? $", health {summary.HealthPercent}%." : "."));
            CheckVerdict(s, summary);
        }

        /// <summary>Raises an event when the verdict gets worse (also used for the age reminder).</summary>
        public void CheckVerdict(AppSettings s, Summary summary = null)
        {
            summary = summary ?? GetSummary(s);
            string previous;
            lock (_lock)
            {
                previous = _state.LastVerdict;
                if (previous == summary.Verdict) return;
                _state.LastVerdict = summary.Verdict;
                Save();
            }
            if (Rank(summary.Verdict) > Rank(previous) && Rank(summary.Verdict) >= 2)
                _events.Add("battery_health", summary.Verdict == "replace" ? "critical" : "warning", "Battery health: " + summary.Label, string.Join(" ", summary.Reasons));
        }

        private static int Rank(string verdict)
        {
            switch (verdict)
            {
                case "good": return 1;
                case "fair": return 2;
                case "replace_soon": return 3;
                case "replace": return 4;
                default: return 0;
            }
        }

        public sealed class Summary
        {
            public string Verdict { get; set; }
            public string Label { get; set; }
            public string Severity { get; set; }
            public int? HealthPercent { get; set; }
            public List<string> Reasons { get; set; } = new List<string>();
            public string InstalledDate { get; set; }
            public double AgeDays { get; set; }
            public int ExpectedLifeYears { get; set; }
            public string ReplaceBy { get; set; }
            public double LifeUsedPercent { get; set; }
            public int OutageCount { get; set; }
            public double OnBatterySeconds { get; set; }
            public long StatsSince { get; set; }
            public long LastTestTime { get; set; }
            public long? NextAutoTest { get; set; }
            public int AutoTestDays { get; set; }
            public object[] Measurements { get; set; }
        }

        private const int CurrentMethod = 2;

        private static double Drop(BatteryMeasurement m)
        {
            if (m.RestVoltage > m.LoadedVoltage + 0.1) return m.RestVoltage - m.LoadedVoltage;
            double blocks = Math.Max(1, (m.NominalVoltage > 0 ? m.NominalVoltage : BatteryEstimator.GuessNominal(m.LoadedVoltage)) / 12.0);
            return Math.Max(0.1, FullOcvPerBlock * blocks - m.LoadedVoltage);
        }

        private static double Index(BatteryMeasurement m)
        {
            // Grows with internal resistance: the voltage drop from the charging (float) voltage just before the
            // battery took the load, per unit of current (current ~ load / voltage). Rated watts cancel out when
            // two measurements are compared, and the float voltage is set by the UPS charger, so it is stable.
            return Drop(m) * m.LoadedVoltage / Math.Max(5, m.LoadPercent);
        }

        private static double Median(IEnumerable<double> values)
        {
            var a = values.OrderBy(x => x).ToArray();
            if (a.Length == 0) return double.NaN;
            return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
        }

        public Summary GetSummary(AppSettings s)
        {
            BatteryState st;
            lock (_lock) st = Json.Deserialize<BatteryState>(Json.Serialize(_state));

            DateTime installed = DateTime.TryParseExact(s.BatteryInstalledDate ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : DateTime.Now.Date;
            long installedMs = new DateTimeOffset(installed).ToUnixTimeMilliseconds();
            var ms = st.Measurements.Where(m => m.Time >= installedMs && m.Method == CurrentMethod).ToList();
            double ageDays = Math.Max(0, (DateTime.Now - installed).TotalDays);
            double lifeDays = s.BatteryExpectedLifeYears * 365.25;

            var sum = new Summary
            {
                InstalledDate = installed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                AgeDays = Math.Round(ageDays, 1),
                ExpectedLifeYears = s.BatteryExpectedLifeYears,
                ReplaceBy = installed.AddDays(lifeDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                LifeUsedPercent = Math.Round(Math.Min(100, ageDays / lifeDays * 100), 1),
                OutageCount = st.OutageCount,
                OnBatterySeconds = Math.Round(st.OnBatterySeconds),
                StatsSince = st.StatsSince,
                LastTestTime = st.LastTestTime,
                AutoTestDays = s.BatteryAutoTestDays,
                NextAutoTest = s.BatteryAutoTestDays > 0 && st.LastTestTime > 0 ? st.LastTestTime + s.BatteryAutoTestDays * 86400000L : (long?)null
            };

            // Health from the newest kind of measurement, compared with the first ones of the same kind.
            var latest = ms.Where(m => !m.Failed).OrderBy(m => m.Time).LastOrDefault();
            if (latest != null)
            {
                var same = ms.Where(m => m.Source == latest.Source && !m.Failed).OrderBy(m => m.Time).ToList();
                double baseline = Median(same.Take(3).Select(Index));
                double current = Median(same.Skip(Math.Max(0, same.Count - 3)).Select(Index));
                if (same.Count > 3) current = Median(same.Skip(Math.Max(3, same.Count - 3)).Select(Index));
                sum.HealthPercent = (int)Math.Round(Math.Max(0, Math.Min(100, 100 * baseline / current)));
            }

            bool failed = ms.Count > 0 && ms.OrderBy(m => m.Time).Last().Failed;
            if (failed)
            {
                sum.Verdict = "replace"; sum.Label = "Replace now"; sum.Severity = "critical";
                sum.Reasons.Add("The battery could not hold its voltage under load in the latest measurement.");
            }
            else if ((sum.HealthPercent ?? 100) < 60 || ageDays >= lifeDays)
            {
                sum.Verdict = "replace_soon"; sum.Label = "Replace soon"; sum.Severity = "warning";
                if ((sum.HealthPercent ?? 100) < 60) sum.Reasons.Add($"The voltage drop under load has grown a lot since the battery was new (health {sum.HealthPercent}%).");
                if (ageDays >= lifeDays) sum.Reasons.Add($"The battery is {ageDays / 365.25:0.0} years old, past its expected life of {s.BatteryExpectedLifeYears} years.");
            }
            else if ((sum.HealthPercent ?? 100) < 80 || ageDays >= lifeDays - 182)
            {
                sum.Verdict = "fair"; sum.Label = "Fair"; sum.Severity = "info";
                if ((sum.HealthPercent ?? 100) < 80) sum.Reasons.Add($"The battery is ageing: health {sum.HealthPercent}% of its first measurements.");
                if (ageDays >= lifeDays - 182) sum.Reasons.Add("The battery is within 6 months of its expected life. Plan a replacement.");
            }
            else if (ms.Count == 0)
            {
                sum.Verdict = "unknown"; sum.Label = "Not measured yet"; sum.Severity = "info";
                sum.Reasons.Add("Run a battery test, or wait for the automatic test or a power cut, to take the first measurement.");
            }
            else
            {
                sum.Verdict = "good"; sum.Label = "Good"; sum.Severity = "good";
                sum.Reasons.Add(ms.Count(m => m.Source == latest?.Source && !m.Failed) <= 1
                    ? "First measurement taken: it is the baseline later measurements are compared with."
                    : "The battery holds its voltage under load as well as when first measured.");
            }

            var baselines = new Dictionary<string, double>();
            foreach (var g in ms.Where(m => !m.Failed).GroupBy(m => m.Source))
                baselines[g.Key] = Median(g.OrderBy(m => m.Time).Take(3).Select(Index));
            sum.Measurements = ms.OrderByDescending(m => m.Time).Take(100).Select(m =>
            {
                int? relative = !m.Failed && baselines.TryGetValue(m.Source, out double b) ? (int?)Math.Round(Math.Min(100, 100 * b / Index(m))) : null;
                return (object)new Dictionary<string, object>
                {
                    ["Time"] = m.Time, ["Source"] = m.Source, ["LoadPercent"] = m.LoadPercent, ["LoadedVoltage"] = m.LoadedVoltage,
                    ["RestVoltage"] = m.RestVoltage, ["Drop"] = Math.Round(Drop(m), 2), ["Failed"] = m.Failed, ["HealthPercent"] = relative
                };
            }).ToArray();
            return sum;
        }

        private BatteryState Load()
        {
            try
            {
                if (File.Exists(_path)) return Json.Deserialize<BatteryState>(File.ReadAllText(_path)) ?? new BatteryState();
            }
            catch (Exception ex)
            {
                ServiceLog.Write("Battery data could not be read, starting fresh: " + ex.Message);
            }
            return new BatteryState();
        }

        private void Save()
        {
            try
            {
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(_state, indent: true));
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
            }
            catch (Exception ex)
            {
                ServiceLog.Write("Battery data could not be saved: " + ex.Message);
            }
        }
    }
}
