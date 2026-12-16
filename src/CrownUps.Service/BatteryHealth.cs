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
        /// <summary>Hours the battery had been on mains since it was last used (-1 = unknown).</summary>
        public double RestHours { get; set; } = -1;
        /// <summary>Minutes of charging-voltage readings the app had before the load (-1 = unknown, before 1.2.3).</summary>
        public double RestDataMinutes { get; set; } = -1;
        /// <summary>Taken after a long enough rest on mains, with enough charging-voltage readings, to be compared fairly.</summary>
        public bool Comparable { get; set; }
    }

    public sealed class BatteryState
    {
        public List<BatteryMeasurement> Measurements { get; set; } = new List<BatteryMeasurement>();
        public long LastTestTime { get; set; }
        public long LastOutageEnd { get; set; }
        /// <summary>When the battery last stopped supplying power (end of a test or power cut).</summary>
        public long LastBatteryUseEnd { get; set; }
        public long StatsSince { get; set; }
        public int OutageCount { get; set; }
        public double OnBatterySeconds { get; set; }
        public string LastVerdict { get; set; }
        /// <summary>The measurement method a "method changed" note was last shown for.</summary>
        public int MethodNoteShown { get; set; }
        /// <summary>When an automatic test is due earlier than the usual interval (first run, new method); 0 = none.</summary>
        public long NextAutoTestDue { get; set; }
        /// <summary>One-time repairs of data written by older versions have run.</summary>
        public bool Repaired122 { get; set; }
        /// <summary>The 1.2.3 repair (measurements taken right after the service started) has run.</summary>
        public bool Repaired123 { get; set; }
        /// <summary>The 1.2.5 repair (a power cut that ended while Windows was off) has run.</summary>
        public bool Repaired125 { get; set; }
        /// <summary>
        /// When the power cut going on now started (0 = none). Saved, so a power cut that ends while Windows is off (the app shut it
        /// down) is still closed off when the service starts again.
        /// </summary>
        public long OutageSince { get; set; }
    }

    /// <summary>
    /// Estimates battery health. Megatec UPSes do not report health, so this measures how far the battery voltage
    /// drops under load during battery tests and power cuts. Ageing lead-acid batteries have higher internal resistance,
    /// so the same load pulls the voltage down further. Results are compared with the battery's own first measurements,
    /// combined with its age.
    ///
    /// Method 4 (current): the charging voltage before the load is the median of the last 10 minutes on mains (it wanders by
    /// about 0.5 V); the loaded voltage is the median of the three lowest readings, and the load is the median load of
    /// those same readings (the UPS updates its status bits a few seconds before its load and voltage, so early readings
    /// in a test still show the mains load; method 3 used all readings and once recorded 19% instead of ~40%); and only
    /// measurements taken after at least 12 hours on mains are compared, because a battery used shortly before reacts
    /// differently (two tests an hour apart on a new battery gave 1.9 V and 2.5 V drops). Since 1.2.3 a measurement also needs
    /// 10 minutes of charging-voltage readings before the load: 1.2.2 ran an automatic test one second after the PC started,
    /// so its charging voltage came from a single reading (27.6 V instead of about 27.3 V).
    /// </summary>
    public sealed class BatteryHealth
    {
        private const double FullOcvPerBlock = 12.73;   // open-circuit voltage of a charged 12 V lead-acid block
        private const double CollapsePerBlock = 10.5;    // below this under a short load the battery is exhausted
        internal const int CurrentMethod = 4;
        internal const double RestHoursNeeded = 12;
        private const double RestWindowMinutes = 10;
        /// <summary>Minutes of charging-voltage readings needed before a measurement can be compared (and before an automatic test).</summary>
        internal const double RestDataMinutesNeeded = 10;
        /// <summary>A longer gap between charging readings (sleep, lost USB link, a test) starts the 10 minutes again.</summary>
        private const double RestGapSeconds = 60;
        private readonly string _path;
        private readonly EventStore _events;
        private readonly Func<DateTime> _utcNow;
        private readonly object _lock = new object();
        private BatteryState _state;

        // Current on-battery window
        private sealed class Window
        {
            public DateTime Start;
            public string Source;
            public double Rest;
            public double RestHours;
            public double RestDataMinutes;
            public double Nominal;
            public readonly List<double> Volts = new List<double>();
            public readonly List<double> Loads = new List<double>();
            public bool Failed;
            public bool Done;
        }
        private Window _window;
        private readonly Queue<KeyValuePair<DateTime, double>> _restSamples = new Queue<KeyValuePair<DateTime, double>>();
        private DateTime _restWatchStart = DateTime.MinValue;   // first charging reading of the current unbroken run
        private DateTime _lastRestSample = DateTime.MinValue;
        private DateTime _lastObserve = DateTime.MinValue;
        private bool _wasOutage;
        private bool _carriedOutage;   // a power cut was going on when the service last stopped; settled by the first reading

        public BatteryHealth(string path, EventStore events) : this(path, events, () => DateTime.UtcNow) { }

        /// <summary>For tests: a clock the test controls.</summary>
        internal BatteryHealth(string path, EventStore events, Func<DateTime> utcNow)
        {
            _path = path;
            _events = events;
            _utcNow = utcNow;
            _state = Load();
            if (_state.StatsSince == 0) { _state.StatsSince = Now(); Save(); }
            _carriedOutage = _state.OutageSince > 0;
        }

        /// <summary>
        /// When a power cut started that was still going on when the service last stopped (usually because this app shut Windows
        /// down), until the first reading after the start settles it; otherwise null.
        /// </summary>
        public DateTime? UnfinishedOutageSince
        {
            get { lock (_lock) return _carriedOutage && _state.OutageSince > 0 ? FromMs(_state.OutageSince) : (DateTime?)null; }
        }

        /// <summary>
        /// Picks up the charging-voltage readings saved in the history file just before the service started (rows: unix ms, status,
        /// battery volts; oldest first), so a restart (for example an update) doesn't start the 10-minute wait again. Only the last
        /// unbroken run on mains counts; if the restart itself took longer than a minute, the first live reading starts over anyway.
        /// </summary>
        public void SeedRestSamples(IEnumerable<Tuple<long, string, double>> rows)
        {
            var run = new List<KeyValuePair<DateTime, double>>();
            foreach (var row in rows)
            {
                DateTime t = FromMs(row.Item1);
                string status = row.Item2 ?? "";
                bool charging = status.StartsWith("OL", StringComparison.Ordinal) && status.IndexOf("CAL", StringComparison.Ordinal) < 0 &&
                                status.IndexOf("FAULT", StringComparison.Ordinal) < 0 && row.Item3 >= 3;   // < 3 V: volts per cell, skip
                if (!charging || (run.Count > 0 && (t - run[run.Count - 1].Key).TotalSeconds > RestGapSeconds)) run.Clear();
                if (charging) run.Add(new KeyValuePair<DateTime, double>(t, row.Item3));
            }
            if (run.Count == 0) return;
            _restSamples.Clear();
            foreach (var p in run) _restSamples.Enqueue(p);
            _restWatchStart = run[0].Key;
            _lastRestSample = run[run.Count - 1].Key;
        }

        private long Now() => new DateTimeOffset(_utcNow()).ToUnixTimeMilliseconds();

        public DateTime LastTestUtc { get { lock (_lock) return FromMs(_state.LastTestTime); } }

        private static DateTime FromMs(long ms) => ms <= 0 ? DateTime.MinValue : DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

        /// <summary>
        /// Makes an automatic test due about an hour from now when there is no measurement of the current method yet (first run,
        /// or the method changed), so a baseline exists early. Kept in <see cref="BatteryState.NextAutoTestDue"/>; the real
        /// time of the last test stays untouched.
        /// </summary>
        public void EnsureTestSchedule(AppSettings s)
        {
            bool note = false;
            lock (_lock)
            {
                bool hasCurrent = _state.Measurements.Any(m => m.Method == CurrentMethod);
                if (!hasCurrent && _state.Measurements.Count > 0 && _state.MethodNoteShown < CurrentMethod)
                {
                    _state.MethodNoteShown = CurrentMethod;
                    note = true;
                }
                ScheduleBaselineIfNeeded(s);
                Save();
            }
            if (note)
                _events.Add("battery_health", "info", "Battery health measurement improved",
                    "Earlier measurements are kept but no longer used for the health score. The next battery test after 12 hours on mains " +
                    "(the automatic one, or one you run) becomes the new baseline.");
        }

        /// <summary>No comparable measurement of the current method yet: make an automatic test due in about an hour (call inside the lock).</summary>
        private void ScheduleBaselineIfNeeded(AppSettings s)
        {
            bool hasComparable = _state.Measurements.Any(m => m.Method == CurrentMethod && m.Comparable && !m.Failed);
            if (s.BatteryAutoTestDays > 0 && !hasComparable && _state.NextAutoTestDue == 0)
                _state.NextAutoTestDue = Now() + 3600000L;
        }

        /// <summary>
        /// The app has watched the charging voltage on mains for at least 10 minutes without a break, so a test now gives a
        /// measurement that can be compared. Called from the monitor thread (the same one that calls <see cref="Observe"/>).
        /// </summary>
        public bool RestDataReady => RestDataMinutes(_utcNow()) >= RestDataMinutesNeeded;

        private double RestDataMinutes(DateTime now)
        {
            if (_restWatchStart == DateTime.MinValue || (now - _lastRestSample).TotalSeconds > RestGapSeconds) return 0;
            return (now - _restWatchStart).TotalMinutes;
        }

        public void MarkTestStarted()
        {
            lock (_lock) { _state.LastTestTime = Now(); _state.NextAutoTestDue = 0; Save(); }
        }

        /// <summary>
        /// When the next automatic test may run, and why then: the regular interval (or an earlier due time), at least 24 h after
        /// a power cut, and at least 12 h after the battery was last used. The engine also waits for a full battery and the chosen test hours.
        /// Returns <see cref="DateTime.MaxValue"/> when automatic tests are off.
        /// </summary>
        public DateTime AutoTestDueUtc(AppSettings s, out string reason)
        {
            reason = null;
            if (s.BatteryAutoTestDays <= 0) return DateTime.MaxValue;
            long due;
            lock (_lock)
            {
                if (_state.NextAutoTestDue > 0) { due = _state.NextAutoTestDue; reason = "to take a new baseline"; }
                else if (_state.LastTestTime > 0) { due = _state.LastTestTime + s.BatteryAutoTestDays * 86400000L; reason = $"every {s.BatteryAutoTestDays} days"; }
                else { due = Now(); reason = "to take a first measurement"; }
                if (_state.LastOutageEnd > 0 && _state.LastOutageEnd + 24 * 3600000L > due)
                {
                    due = _state.LastOutageEnd + 24 * 3600000L;
                    reason = "24 hours after the last power cut, so the battery is fully recharged";
                }
                long rested = _state.LastBatteryUseEnd + (long)(RestHoursNeeded * 3600000L);
                if (_state.LastBatteryUseEnd > 0 && rested > due)
                {
                    due = rested;
                    reason = $"after {RestHoursNeeded:0} hours on mains since the battery was last used, so the result can be compared";
                }
            }
            return FromMs(due);
        }

        /// <summary>
        /// One-time repair of data written by older versions:
        /// - 1.2.0 and earlier back-dated the "last test" time to schedule the first automatic test; put back the real one.
        /// - 1.2.0 counted the end of a battery test as a short power cut (fixed in 1.2.1); remove those from the statistics.
        /// - 1.2.2 could take a measurement right after the service started, with a charging voltage from one or two readings;
        ///   those no longer count for the health score (fixed in 1.2.3).
        /// - 1.2.4 and earlier never recorded the end of a power cut that ended while Windows was off (fixed in 1.2.5).
        /// </summary>
        public void RepairOldData(IList<UpsEvent> events)
        {
            int removed = 0;
            var early = new List<BatteryMeasurement>();
            string restored = null;
            lock (_lock)
            {
                if (!_state.Repaired122) { _state.Repaired122 = true; removed = RepairFalsePowerCuts(events); }
                if (!_state.Repaired123) { _state.Repaired123 = true; early = RepairEarlyMeasurements(events); }
                if (!_state.Repaired125) { _state.Repaired125 = true; restored = RepairUnfinishedOutage(events); }
                Save();
            }
            if (restored != null)
                _events.Add("power_restored", "good", "Power restored while Windows was off", restored);
            if (removed > 0)
                _events.Add("battery_health", "info", "Battery statistics corrected",
                    $"Removed {removed} false power cut{(removed > 1 ? "s" : "")} that version 1.2.0 recorded at the end of a battery test.");
            if (early.Count > 0)
            {
                string when = string.Join(", ", early.Select(m => DateTimeOffset.FromUnixTimeMilliseconds(m.Time).LocalDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture)));
                _events.Add("battery_health", "info", "Battery baseline set aside",
                    $"The battery measurement of {when} started right after the PC started, before the app had read the charging voltage " +
                    $"for {RestDataMinutesNeeded:0} minutes, so its voltage drop was not exact. It is kept but no longer used for the health score. " +
                    "The next automatic test takes a new baseline.");
            }
        }

        /// <summary>
        /// The last power cut in the event log has no "power restored" after it, and the statistics never saw it end (1.2.4 and
        /// earlier: the app shut Windows down and the power came back while it was off). If the service started again after it,
        /// the power was back by then (a start during the cut logs a new power cut). Otherwise it is still open, and the first
        /// reading settles it. Returns the text of a "power restored" event to log, or null. Call inside the lock.
        /// </summary>
        private string RepairUnfinishedOutage(IList<UpsEvent> events)
        {
            if (_state.OutageSince > 0) return null;
            var list = events.OrderBy(e => e.Id).ToList();
            int last = list.FindLastIndex(e => e.Kind == "power_cut" || e.Kind == "power_restored");
            if (last < 0 || list[last].Kind != "power_cut" || list[last].Time <= _state.LastOutageEnd) return null;
            // The cut started at the first "power cut" event after the last "power restored" (later ones: e.g. woke up during it).
            int previousRestore = list.FindLastIndex(last, e => e.Kind == "power_restored");
            var cut = list[list.FindIndex(previousRestore + 1, e => e.Kind == "power_cut")];
            var start = list.Skip(last + 1).FirstOrDefault(e => e.Kind == "service" && e.Title.IndexOf("service started", StringComparison.OrdinalIgnoreCase) >= 0);
            if (start == null)
            {
                _state.OutageSince = cut.Time;   // settled by the first reading
                _carriedOutage = true;
                return null;
            }
            _state.LastOutageEnd = Math.Max(_state.LastOutageEnd, start.Time);
            _state.LastBatteryUseEnd = Math.Max(_state.LastBatteryUseEnd, start.Time);
            return RestoredWhileOffText(FromMs(cut.Time), FromMs(start.Time));
        }

        /// <summary>The message of a "power restored while Windows was off" event.</summary>
        internal static string RestoredWhileOffText(DateTime cutUtc, DateTime backByUtc)
        {
            var inv = CultureInfo.InvariantCulture;
            DateTime cut = cutUtc.ToLocalTime(), back = backByUtc.ToLocalTime();
            string backText = back.Date == cut.Date ? back.ToString("HH:mm", inv) : back.ToString("d MMM HH:mm", inv);
            return $"The power cut that started on {cut.ToString("d MMM", inv)} at {cut.ToString("HH:mm", inv)} ended while Windows was off: " +
                   $"the power was back by {backText}, when the app started again. It can't tell exactly when the power returned, " +
                   "or how long the UPS kept running on battery after Windows shut down.";
        }

        /// <summary>Measurements of method 4 taken within 10 minutes after the service started (call inside the lock).</summary>
        private List<BatteryMeasurement> RepairEarlyMeasurements(IList<UpsEvent> events)
        {
            var starts = events.Where(e => e.Kind == "service" && e.Title.IndexOf("service started", StringComparison.OrdinalIgnoreCase) >= 0)
                               .Select(e => e.Time).ToList();
            var early = new List<BatteryMeasurement>();
            foreach (var m in _state.Measurements.Where(m => m.Method == CurrentMethod && m.Comparable && m.RestDataMinutes < 0))
            {
                // The measurement is saved about 15 s after the load starts; allow 30 s for that.
                long start = starts.Where(t => t <= m.Time && m.Time - t < (long)(RestDataMinutesNeeded * 60000) + 30000).DefaultIfEmpty(0).Max();
                if (start == 0) continue;
                m.RestDataMinutes = Math.Round(Math.Max(0, (m.Time - start - 15000) / 60000.0), 1);
                m.Comparable = false;
                early.Add(m);
            }
            if (early.Count > 0) _state.NextAutoTestDue = 0;   // EnsureTestSchedule makes a new baseline due if none is left
            return early;
        }

        /// <summary>The 1.2.2 repair: real last test time, and power cuts 1.2.0 recorded at the end of a test (call inside the lock).</summary>
        private int RepairFalsePowerCuts(IList<UpsEvent> events)
        {
            int removed = 0;
            {
                long lastTest = _state.Measurements.Where(m => m.Source == "test").Select(m => m.Time).DefaultIfEmpty(0).Max();
                if (lastTest > _state.LastTestTime || lastTest == 0) _state.LastTestTime = lastTest;

                var list = events.OrderBy(e => e.Id).ToList();
                var falseEnds = new HashSet<long>();      // event ids (two events can share a millisecond)
                long lastFalseEnd = 0;
                double falseSeconds = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var cut = list[i];
                    if (cut.Kind != "power_cut" || cut.Time < _state.StatsSince) continue;
                    var test = list.Take(i).LastOrDefault(e => e.Kind == "command" && e.Title.IndexOf("test started", StringComparison.OrdinalIgnoreCase) >= 0);
                    var restored = list.Skip(i + 1).FirstOrDefault(e => e.Kind == "power_restored");
                    if (test == null || restored == null) continue;
                    if (cut.Time - test.Time > 30000 || restored.Time - cut.Time > 30000) continue;
                    removed++;
                    falseSeconds += (restored.Time - cut.Time) / 1000.0;
                    falseEnds.Add(restored.Id);
                    lastFalseEnd = Math.Max(lastFalseEnd, restored.Time);
                }
                if (removed > 0)
                {
                    _state.OutageCount = Math.Max(0, _state.OutageCount - removed);
                    _state.OnBatterySeconds = Math.Max(0, _state.OnBatterySeconds - falseSeconds);
                    // If the last "power cut" was a false one, go back to the last real one (or none).
                    var realEnds = list.Where(e => e.Kind == "power_restored" && !falseEnds.Contains(e.Id) && e.Time >= _state.StatsSince).Select(e => e.Time).ToList();
                    long lastRealEnd = realEnds.DefaultIfEmpty(0).Max();
                    if (Math.Abs(lastFalseEnd - _state.LastOutageEnd) < 10000 && lastFalseEnd >= lastRealEnd)
                        _state.LastOutageEnd = lastRealEnd;
                }
            }
            return removed;
        }

        /// <summary>Called once per poll with the latest reading (null when the UPS is unreachable).</summary>
        public void Observe(UpsReading r, bool outage, bool testActive, AppSettings s)
        {
            DateTime now = _utcNow();
            double dt = _lastObserve == DateTime.MinValue ? 0 : Math.Min(30, (now - _lastObserve).TotalSeconds);
            _lastObserve = now;

            lock (_lock)
            {
                // A power cut was going on when the service stopped. The first reading tells whether it still is (same cut: don't
                // count it again) or the power came back while Windows was off (it ended no later than now).
                if (_carriedOutage && (r != null || outage))
                {
                    _carriedOutage = false;
                    if (outage) _wasOutage = true;
                    else { _state.OutageSince = 0; _state.LastOutageEnd = Now(); _state.LastBatteryUseEnd = Now(); Save(); }
                }
                if (outage) _state.OnBatterySeconds += dt;
                if (_wasOutage && !outage) { _state.OutageSince = 0; _state.LastOutageEnd = Now(); _state.LastBatteryUseEnd = Now(); Save(); }
                else if (!_wasOutage && outage) { _state.OutageCount++; _state.OutageSince = Now(); Save(); }
                else if (outage) Save();   // every poll, so the time on battery survives Windows shutting down during the cut
                _wasOutage = outage;
            }

            if (r == null) { _window = null; return; }
            double v = r.BatteryVoltageTotal ?? 0;
            double rest = RestVoltage(now);
            bool droppedFromRest = rest > 0 && v > 0 && v < rest - 0.6;
            bool onBattery = outage || (testActive && (r.TestInProgress || r.UtilityFail || droppedFromRest));

            if (!onBattery)
            {
                if (_window != null && !_window.Done) Finish(_window, s);
                _window = null;
                // Charging voltage on mains; not right after a test, while the battery recovers.
                if (!r.UtilityFail && !r.TestInProgress && !testActive && v > 0)
                {
                    if (_restWatchStart == DateTime.MinValue || (now - _lastRestSample).TotalSeconds > RestGapSeconds) _restWatchStart = now;
                    _lastRestSample = now;
                    _restSamples.Enqueue(new KeyValuePair<DateTime, double>(now, v));
                }
                return;
            }

            if (_window == null)
            {
                long lastUse;
                lock (_lock) lastUse = _state.LastBatteryUseEnd;
                _window = new Window
                {
                    Start = now, Source = outage ? "outage" : "test", Rest = rest, Nominal = r.NominalBatteryVoltage,
                    RestHours = lastUse > 0 ? (Now() - lastUse) / 3600000.0 : -1,
                    RestDataMinutes = RestDataMinutes(now)
                };
                _restWatchStart = DateTime.MinValue;   // the battery is in use: the next measurement needs 10 fresh minutes
            }
            if (_window.Done) return;

            double age = (now - _window.Start).TotalSeconds;
            double end = _window.Source == "test" ? 12 : 16;
            // The UPS's readings lag a few seconds, so the lowest values in the window are the most settled ones.
            if (age >= 2 && age <= end && v > 0 && r.LoadPercent.HasValue)
            {
                _window.Volts.Add(v);
                _window.Loads.Add(r.LoadPercent.Value);
                double blocks = Math.Max(1, (_window.Nominal > 0 ? _window.Nominal : r.NominalBatteryVoltage) / 12.0);
                if (r.UpsFailed || r.BatteryLow || v < CollapsePerBlock * blocks) _window.Failed = true;
            }
            if (age > end) Finish(_window, s);
        }

        /// <summary>Median charging voltage over the last 10 minutes on mains (0 if there is none).</summary>
        private double RestVoltage(DateTime now)
        {
            while (_restSamples.Count > 0 && (now - _restSamples.Peek().Key).TotalMinutes > RestWindowMinutes) _restSamples.Dequeue();
            return _restSamples.Count == 0 ? 0 : Median(_restSamples.Select(p => p.Value));
        }

        private void Finish(Window w, AppSettings s)
        {
            w.Done = true;
            lock (_lock) { _state.LastBatteryUseEnd = Now(); Save(); }

            // Median of the three lowest readings: settled, but one odd reading can't decide the result. The load comes from
            // those same readings, because the first readings of a test can still show the mains load and voltage.
            var lowest = Enumerable.Range(0, w.Volts.Count).OrderBy(i => w.Volts[i]).Take(3).ToList();
            double loaded = lowest.Count == 0 ? 0 : Median(lowest.Select(i => w.Volts[i]));
            double load = lowest.Count == 0 ? 0 : Median(lowest.Select(i => w.Loads[i]));
            if (w.Volts.Count == 0 || w.Rest <= 0 || loaded > w.Rest - 0.3)
            {
                if (w.Source == "test")
                    _events.Add("battery_test", "warning", "Battery test gave no reading", "The UPS did not seem to run on battery during the test. Try again later.");
                return;
            }
            var m = new BatteryMeasurement
            {
                Time = Now(),
                Source = w.Source,
                LoadPercent = Math.Round(load, 1),
                LoadedVoltage = Math.Round(loaded, 2),
                RestVoltage = Math.Round(w.Rest, 2),
                NominalVoltage = w.Nominal,
                Samples = w.Volts.Count,
                Failed = w.Failed,
                Method = CurrentMethod,
                RestHours = w.RestHours < 0 ? -1 : Math.Round(w.RestHours, 1),
                RestDataMinutes = Math.Round(w.RestDataMinutes, 1),
                Comparable = (w.RestHours < 0 || w.RestHours >= RestHoursNeeded) && w.RestDataMinutes >= RestDataMinutesNeeded
            };
            lock (_lock)
            {
                _state.Measurements.Add(m);
                if (_state.Measurements.Count > 500) _state.Measurements.RemoveRange(0, _state.Measurements.Count - 500);
                ScheduleBaselineIfNeeded(s);
                Save();
            }

            var summary = GetSummary(s);
            string text = $"{m.RestVoltage - m.LoadedVoltage:0.0} V drop ({m.RestVoltage:0.0} to {m.LoadedVoltage:0.0} V) under {m.LoadPercent:0}% load";
            if (m.Failed)
                _events.Add("battery_test", "critical", (w.Source == "test" ? "Battery test failed" : "Battery collapsed during the power cut") + ": replace the battery",
                    text + ". The battery could not hold its voltage.");
            else if (w.Source == "test" && !m.Comparable)
                _events.Add("battery_test", "info", "Battery test passed", text + ". Not used for the health score: " + NotComparableReason(m) + ".");
            else if (w.Source == "test")
                _events.Add("battery_test", "info", "Battery test passed", text + (summary.HealthPercent.HasValue ? $", health {summary.HealthPercent}%." : "."));
            CheckVerdict(s, summary);
        }

        /// <summary>Why a measurement is not compared, in plain words (no full stop).</summary>
        internal static string NotComparableReason(BatteryMeasurement m)
        {
            if (m.RestHours >= 0 && m.RestHours < RestHoursNeeded)
                return $"the battery was used {(m.RestHours < 1 ? "less than an hour" : $"{m.RestHours:0.#} hours")} before, " +
                       $"and needs {RestHoursNeeded:0} hours on mains to compare fairly";
            if (m.RestDataMinutes >= 0 && m.RestDataMinutes < RestDataMinutesNeeded)
                return $"it started {(m.RestDataMinutes < 1 ? "less than a minute" : $"{m.RestDataMinutes:0} minutes")} after the app began " +
                       $"watching the charging voltage (for example right after the PC started), and the app needs {RestDataMinutesNeeded:0} minutes of readings first";
            return "it could not be compared fairly";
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
            /// <summary>Earliest time the next automatic test can run (also moved into the chosen test hours); null when off.</summary>
            public long? NextAutoTest { get; set; }
            /// <summary>Why it is then, in plain words.</summary>
            public string NextAutoTestReason { get; set; }
            public int AutoTestDays { get; set; }
            /// <summary>Hours the automatic test may start, in words ("10:00–20:00" or "at any time").</summary>
            public string AutoTestHours { get; set; }
            public object[] Measurements { get; set; }
        }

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
            // two measurements are compared. The float voltage is the median of the last 10 minutes on mains.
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
            // Only measurements taken after a long enough rest on mains are compared with each other.
            var usable = ms.Where(m => m.Comparable && !m.Failed).OrderBy(m => m.Time).ToList();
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
                AutoTestHours = s.BatteryTestHoursText()
            };
            DateTime due = AutoTestDueUtc(s, out string reason);
            if (due != DateTime.MaxValue)
            {
                // The engine only starts tests during the chosen hours (local time).
                DateTime local = s.NextBatteryTestTime((due < _utcNow() ? _utcNow() : due).ToLocalTime());
                sum.NextAutoTest = new DateTimeOffset(local).ToUnixTimeMilliseconds();
                sum.NextAutoTestReason = reason;
            }

            // Health from the newest kind of measurement, compared with the first ones of the same kind.
            var latest = usable.LastOrDefault();
            if (latest != null)
            {
                var same = usable.Where(m => m.Source == latest.Source).ToList();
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
            else if (usable.Count == 0)
            {
                sum.Verdict = "unknown"; sum.Label = "Not measured yet"; sum.Severity = "info";
                sum.Reasons.Add(ms.Count == 0
                    ? "Run a battery test, or wait for the automatic test or a power cut, to take the first measurement."
                    : "Measured only shortly after the battery had been used or the PC had started, so not yet comparable. A test after " +
                      $"{RestHoursNeeded:0} hours on mains (such as the automatic one) takes the first comparable measurement.");
            }
            else
            {
                sum.Verdict = "good"; sum.Label = "Good"; sum.Severity = "good";
                sum.Reasons.Add(usable.Count(m => m.Source == latest?.Source) <= 1
                    ? "First measurement taken: it is the baseline later measurements are compared with."
                    : "The battery holds its voltage under load as well as when first measured.");
            }

            var baselines = new Dictionary<string, double>();
            foreach (var g in usable.GroupBy(m => m.Source))
                baselines[g.Key] = Median(g.Take(3).Select(Index));
            sum.Measurements = ms.OrderByDescending(m => m.Time).Take(100).Select(m =>
            {
                int? relative = m.Comparable && !m.Failed && baselines.TryGetValue(m.Source, out double b) ? (int?)Math.Round(Math.Min(100, 100 * b / Index(m))) : null;
                return (object)new Dictionary<string, object>
                {
                    ["Time"] = m.Time, ["Source"] = m.Source, ["LoadPercent"] = m.LoadPercent, ["LoadedVoltage"] = m.LoadedVoltage,
                    ["RestVoltage"] = m.RestVoltage, ["Drop"] = Math.Round(Drop(m), 2), ["Failed"] = m.Failed, ["HealthPercent"] = relative,
                    ["Comparable"] = m.Comparable, ["RestHours"] = m.RestHours,
                    ["NotComparedReason"] = m.Comparable ? null : NotComparableReason(m)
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
