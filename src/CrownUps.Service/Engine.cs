using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;
using CrownUps.Core.Transport;

namespace CrownUps.Service
{
    /// <summary>
    /// Polls the UPS, records history, raises events and shuts Windows down when the power has been out too long.
    /// All UPS I/O happens under one lock, so dashboard commands never collide with polling.
    /// </summary>
    public sealed class Engine : IDisposable
    {
        /// <summary>shutdown.exe: "A system shutdown has already been scheduled."</summary>
        internal const int ErrorShutdownIsScheduled = 1190;
        /// <summary>shutdown.exe: "A system shutdown is in progress."</summary>
        internal const int ErrorShutdownInProgress = 1115;
        /// <summary>Seconds to wait before trying again when shutdown.exe fails.</summary>
        internal const int ShutdownRetrySeconds = 30;
        /// <summary>A UPS test bit that stays on longer than this is not trusted (a real power cut could hide behind it).</summary>
        internal const int MaxTestSeconds = 60;
        /// <summary>
        /// For this long after the test bit was last seen, "on battery" while the mains input still reads normal is the tail
        /// of a test (the UPS clears the test bit a moment before the on-battery bit), not a power cut.
        /// </summary>
        internal const int TestTailSeconds = 20;

        private readonly SettingsStore _settings;
        private readonly EventStore _events;
        private readonly HistoryStore _history;
        private readonly BatteryHealth _battery;
        private readonly bool _dryRun;
        private readonly Func<AppSettings, IUpsTransport> _openTransport;
        private readonly Func<string, int> _runShutdownExe;
        private readonly Func<DateTime> _utcNow;
        private DateTime _lastVerdictCheck = DateTime.MinValue;
        private readonly object _io = new object();
        private readonly object _state = new object();
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Thread _thread;
        private DateTime _lastTickUtc = DateTime.MinValue;

        // Connection
        private IUpsTransport _transport;
        private DateTime _nextConnectUtc = DateTime.MinValue;
        private int _failCount;
        private DateTime _lastReadingUtc = DateTime.MinValue;
        private int _connectFailures;
        private bool _everConnected;
        private bool _commLost;
        private string _lastError = "Starting";
        private string _transportDescription;
        private double _nominalBatteryVoltage;
        private UpsRating _rating;
        private UpsInfo _info;

        // Readings and power state
        private UpsReading _latest;
        private DateTime? _onBatterySinceUtc;   // when the power cut started (for events and statistics)
        private DateTime? _countdownFromUtc;    // when the shutdown countdown started (restarts after Windows wakes up)
        private bool _lowBatterySent;
        private bool _overload;
        private DateTime _testStartedUtc = DateTime.MinValue;
        private DateTime? _upsTestSeenUtc;      // when the UPS's "test in progress" bit was first seen
        private DateTime? _lastTestBitUtc;      // when the test bit was last seen
        private double _mainsInputVoltage;      // input voltage on the last normal reading on mains
        private bool _resumedDuringOutage;
        private bool _firstReadingSeen;         // the first reading settles a power cut that was going on when the service stopped

        // Shutdown state
        private bool _shutdownIssued;
        private DateTime? _shutdownIssuedUtc;
        private DateTime? _hibernateAtUtc;
        private bool _hibernated;               // shutdown.exe /h succeeded; cleared when Windows wakes up
        private bool _hibernateFailed;          // fall back to shutting down for the rest of this power cut
        private int _issuedWarningSeconds;
        private DateTime? _shutdownRetryAtUtc;
        private int _shutdownFailures;

        public Engine(SettingsStore settings, EventStore events, HistoryStore history, BatteryHealth battery, bool dryRun)
            : this(settings, events, history, battery, dryRun, TransportFactory.Open, RunShutdownExe, () => DateTime.UtcNow)
        {
        }

        /// <summary>For tests: replaceable UPS connection, shutdown.exe runner (returns its exit code) and clock.</summary>
        internal Engine(SettingsStore settings, EventStore events, HistoryStore history, BatteryHealth battery, bool dryRun,
            Func<AppSettings, IUpsTransport> openTransport, Func<string, int> runShutdownExe, Func<DateTime> utcNow)
        {
            _settings = settings;
            _events = events;
            _history = history;
            _battery = battery;
            _dryRun = dryRun;
            _openTransport = openTransport;
            _runShutdownExe = runShutdownExe;
            _utcNow = utcNow;
        }

        public BatteryHealth Battery => _battery;

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public void Start()
        {
            var s = _settings.Current;
            _events.Add("service", "info", "Crown UPS Monitor service started",
                _dryRun ? "Test (dry-run) mode: Windows will NOT be shut down."
                        : s.ShutdownEnabled ? DescribeShutdownPolicy(s) : "Automatic shutdown is turned off in settings.");
            _thread = new Thread(Run) { IsBackground = true, Name = "UPS monitor" };
            _thread.Start();
        }

        public void Stop()
        {
            _stop.Set();
            _thread?.Join(5000);
            lock (_io) { _transport?.Dispose(); _transport = null; }
        }

        public void Dispose() => Stop();

        /// <summary>Drops the current connection so the next poll reconnects with the latest settings.</summary>
        public void Reconnect()
        {
            lock (_io)
            {
                _transport?.Dispose();
                _transport = null;
                _nextConnectUtc = DateTime.MinValue;
            }
        }

        private void Run()
        {
            DateTime lastCleanup = DateTime.MinValue;
            while (!_stop.WaitOne(0))
            {
                var started = DateTime.UtcNow;
                var s = _settings.Current;
                try
                {
                    Tick(s);
                    if ((DateTime.Now - lastCleanup).TotalHours >= 6)
                    {
                        _history.Cleanup(s.HistoryDays);
                        lastCleanup = DateTime.Now;
                    }
                }
                catch (Exception ex)
                {
                    ServiceLog.Write("Monitor loop error: " + ex);
                }
                // Always the normal interval: polling the MEC0003 chip every half second during battery tests (1.2.0)
                // made it stop answering for several seconds (ERROR_DEVICE_NOT_CONNECTED), so faster polling was removed.
                int wait = s.PollSeconds * 1000 - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                _stop.WaitOne(Math.Max(200, wait));
            }
        }

        /// <summary>One poll: read the UPS, then update power state, shutdown, battery health and the automatic test.</summary>
        internal void Tick(AppSettings s)
        {
            DateTime now = _utcNow();
            // Polls run every few seconds, so a long gap means Windows was asleep or hibernating.
            if (_lastTickUtc != DateTime.MinValue && (now - _lastTickUtc).TotalSeconds > Math.Max(30, s.PollSeconds * 5))
                OnResumed(now, (now - _lastTickUtc).TotalSeconds);
            _lastTickUtc = now;

            UpsReading reading = null;
            lock (_io)
            {
                if (_transport == null && now >= _nextConnectUtc) Connect(s);
                if (_transport != null)
                {
                    try
                    {
                        string reply = _transport.Send(MegatecCommand.Status);
                        reading = MegatecParser.ParseStatus(reply, _nominalBatteryVoltage, new DateTimeOffset(now).ToUnixTimeMilliseconds());
                        _failCount = 0;
                        _lastError = null;
                        _lastReadingUtc = now;
                    }
                    catch (Exception ex)
                    {
                        _failCount++;
                        _lastError = ex.Message;
                        // 3 failed polls, and at least 5 seconds without a reading (polls are faster while measuring).
                        if (_failCount >= 3 && (now - _lastReadingUtc).TotalSeconds >= 5) Disconnect(ex.Message);
                    }
                }
            }

            if (reading != null)
            {
                lock (_state) _latest = reading;
                _history.Add(reading);
            }
            Evaluate(s, reading);

            bool outage;
            lock (_state) outage = _onBatterySinceUtc != null;
            bool testActive = (_utcNow() - _testStartedUtc).TotalSeconds < 25;
            _battery.Observe(reading, outage, testActive, s);
            MaybeAutoTest(s, reading);
            if ((_utcNow() - _lastVerdictCheck).TotalHours >= 1)
            {
                _lastVerdictCheck = _utcNow();
                _battery.CheckVerdict(s);
            }
        }

        /// <summary>
        /// Windows woke up from sleep or hibernation. A finished hibernate no longer counts as a pending shutdown, and if the
        /// power was out, the countdown starts again so a PC woken up during a long power cut is shut down again.
        /// </summary>
        private void OnResumed(DateTime now, double gapSeconds)
        {
            ServiceLog.Write($"Windows resumed (no poll for {gapSeconds:0} s)");
            lock (_state)
            {
                if (_hibernated)
                {
                    _hibernated = false;
                    _shutdownIssued = false;
                    _shutdownIssuedUtc = null;
                }
                if (_onBatterySinceUtc != null)
                {
                    _countdownFromUtc = now;
                    _resumedDuringOutage = true;
                }
            }
        }

        /// <summary>Runs the periodic 10-second battery test, only when it is safe and convenient.</summary>
        private void MaybeAutoTest(AppSettings s, UpsReading r)
        {
            if (s.BatteryAutoTestDays <= 0 || r == null) return;
            DateTime now = _utcNow();
            if (r.OnBattery || r.TestInProgress || _onBatterySinceUtc != null || (now - _testStartedUtc).TotalMinutes < 10) return;
            if ((r.BatteryCharge ?? 0) < 100) return;                                  // battery must be full
            // Interval, 24 h after a power cut, 12 h since the battery was last used: the same rule the Battery page shows.
            if (now < _battery.AutoTestDueUtc(s, out _)) return;
            // At least 10 minutes of charging-voltage readings first (1.2.2 tested one second after the PC started).
            if (!_battery.RestDataReady) return;
            if (!s.InBatteryTestHours(now.ToLocalTime().Hour)) return;               // chosen hours only (the UPS beeps)
            try
            {
                lock (_io)
                {
                    if (_transport == null) return;
                    _testStartedUtc = now;
                    _transport.Send(MegatecCommand.TestQuick);
                }
                _battery.MarkTestStarted();
                _events.Add("command", "info", "Automatic battery test started (about 10 seconds)", $"Runs every {s.BatteryAutoTestDays} days to track battery health.");
            }
            catch (Exception ex)
            {
                ServiceLog.Write("Automatic battery test failed to start: " + ex.Message);
            }
        }

        private void Connect(AppSettings s)
        {
            try
            {
                _transport = _openTransport(s);
                _transportDescription = _transport.Description;
                _failCount = 0;
                _connectFailures = 0;
                try { _rating = MegatecParser.ParseRating(_transport.Send(MegatecCommand.Rating)); } catch { _rating = null; }
                try { _info = MegatecParser.ParseInfo(_transport.Send(MegatecCommand.Info)); } catch { _info = null; }
                _nominalBatteryVoltage = _rating?.BatteryVoltage ?? 0;

                if (_commLost)
                    _events.Add("comm_restored", "good", "UPS connection restored", _transportDescription);
                else if (!_everConnected)
                    _events.Add("connected", "info", "UPS connected", _transportDescription + (_info?.Firmware is string fw && fw.Length > 0 ? ", firmware " + fw : ""));
                _commLost = false;
                _everConnected = true;
            }
            catch (Exception ex)
            {
                _transport = null;
                _lastError = ex.Message;
                _nextConnectUtc = _utcNow().AddSeconds(5);
                _connectFailures++;
                if (!_commLost && (_everConnected || _connectFailures >= 3))
                {
                    _commLost = true;
                    lock (_state) _latest = null;
                    _events.Add("comm_lost", "warning", "Cannot reach the UPS", ex.Message);
                }
            }
        }

        private void Disconnect(string reason)
        {
            _transport?.Dispose();
            _transport = null;
            _nextConnectUtc = _utcNow().AddSeconds(2);
            lock (_state) _latest = null;
            if (!_commLost)
            {
                _commLost = true;
                _events.Add("comm_lost", "warning", "Lost connection to the UPS", reason);
            }
        }

        /// <summary>
        /// Notices battery tests, including ones started with the UPS's own button or another program, so they are
        /// not mistaken for a power cut and still count as a battery health measurement.
        /// </summary>
        private void TrackUpsTest(UpsReading r, DateTime now)
        {
            if (!r.OnBattery && !r.TestInProgress && (r.InputVoltage ?? 0) > 0) _mainsInputVoltage = r.InputVoltage.Value;
            if (!r.TestInProgress) { _upsTestSeenUtc = null; return; }
            _lastTestBitUtc = now;
            if (_upsTestSeenUtc != null) return;
            _upsTestSeenUtc = now;
            if ((now - _testStartedUtc).TotalSeconds < MaxTestSeconds || _onBatterySinceUtc != null) return;
            _testStartedUtc = now;
            _battery.MarkTestStarted();
            _events.Add("command", "info", "Battery test started on the UPS",
                "Not started by this app (for example with the UPS's own test button). It is not treated as a power cut.");
        }

        private void Evaluate(AppSettings s, UpsReading r)
        {
            DateTime now = _utcNow();
            bool onBattery;
            if (r != null)
            {
                TrackUpsTest(r, now);
                onBattery = r.OnBattery;
                // A battery test switches to battery for ~10 s: not a power cut. Only while no power cut is already
                // running, and only for a limited time, so a stuck test bit cannot hide a real one.
                if (onBattery && r.TestInProgress && _onBatterySinceUtc == null && _upsTestSeenUtc.HasValue &&
                    (now - _upsTestSeenUtc.Value).TotalSeconds < MaxTestSeconds)
                    onBattery = false;
                // The end of a test: the UPS drops the test bit a moment before the on-battery bit. If the mains input still
                // reads normal (within 10% of before the test), it's that tail, not a power cut. A real cut reads ~0 V, and a
                // brownout that sends the UPS to battery reads well below normal, so both are still caught.
                if (onBattery && !r.TestInProgress && _onBatterySinceUtc == null && _lastTestBitUtc.HasValue &&
                    (now - _lastTestBitUtc.Value).TotalSeconds < TestTailSeconds &&
                    _mainsInputVoltage > 0 && (r.InputVoltage ?? 0) >= 0.9 * _mainsInputVoltage)
                    onBattery = false;
            }
            else
            {
                // No reading: if the power was already out, keep counting (the USB link may have died with it).
                onBattery = _onBatterySinceUtc != null;
            }

            // A power cut was going on when the service stopped (usually: this app shut Windows down during it).
            DateTime? earlierCut = null;
            if (r != null && !_firstReadingSeen)
            {
                _firstReadingSeen = true;
                earlierCut = _battery.UnfinishedOutageSince;
                if (earlierCut != null && !onBattery)
                    _events.Add("power_restored", "good", "Power restored while Windows was off", BatteryHealth.RestoredWhileOffText(earlierCut.Value, now));
            }

            if (onBattery)
            {
                if (_onBatterySinceUtc == null)
                {
                    lock (_state) { _onBatterySinceUtc = now; _countdownFromUtc = now; }
                    string still = earlierCut != null
                        ? $"The power cut that started at {earlierCut.Value.ToLocalTime():HH:mm} is still going on. " : "";
                    _events.Add("power_cut", "warning", "Power cut: running on UPS battery", still +
                        (s.ShutdownEnabled && s.ShutdownAfterSeconds > 0 && !_dryRun
                            ? $"Windows will shut down in {s.ShutdownAfterSeconds} seconds unless power returns."
                            : _dryRun ? "Test mode: Windows will not be shut down." : "Automatic shutdown by timer is off."));
                }
                else if (_resumedDuringOutage && r != null)
                {
                    _resumedDuringOutage = false;
                    _events.Add("power_cut", "warning", "Windows woke up during the power cut",
                        s.ShutdownEnabled && s.ShutdownAfterSeconds > 0 && !_dryRun
                            ? $"Still on UPS battery. Windows will shut down in {s.ShutdownAfterSeconds} seconds unless power returns."
                            : "Still running on UPS battery.");
                }
                double elapsed = (now - (_countdownFromUtc ?? _onBatterySinceUtc.Value)).TotalSeconds;
                bool low = r?.BatteryLow ?? false;
                if (low && !_lowBatterySent)
                {
                    _lowBatterySent = true;
                    _events.Add("low_battery", "critical", "UPS battery is low", "The UPS reports low battery.");
                }

                bool waitingToRetry = _shutdownRetryAtUtc.HasValue && now < _shutdownRetryAtUtc.Value;
                if (s.ShutdownEnabled && !_shutdownIssued && !waitingToRetry)
                {
                    string reason = null;
                    if (s.ShutdownAfterSeconds > 0 && elapsed >= s.ShutdownAfterSeconds) reason = $"on battery for {elapsed:0} seconds";
                    else if (s.ShutdownAtBatteryPercent > 0 && r?.BatteryCharge != null && r.BatteryCharge <= s.ShutdownAtBatteryPercent) reason = $"battery at {r.BatteryCharge:0}%";
                    else if (s.ShutdownOnLowBattery && low) reason = "the UPS reports low battery";
                    if (reason != null) IssueShutdown(s, reason);
                }
            }
            else if (_onBatterySinceUtc != null)
            {
                double elapsed = (now - _onBatterySinceUtc.Value).TotalSeconds;
                _events.Add("power_restored", "good", "Power restored", $"Mains power returned after {elapsed:0} seconds on battery.");
                if (_shutdownIssued) CancelShutdown();
                lock (_state) { _onBatterySinceUtc = null; _countdownFromUtc = null; }
                _lowBatterySent = false;
                _resumedDuringOutage = false;
                _shutdownRetryAtUtc = null;
                _shutdownFailures = 0;
                _hibernateFailed = false;
            }

            if (_hibernateAtUtc != null && now >= _hibernateAtUtc.Value)
            {
                _hibernateAtUtc = null;
                Hibernate();
            }

            if (r?.LoadPercent != null && s.OverloadPercent > 0)
            {
                double load = r.LoadPercent.Value;
                string watts = s.RatedWatts > 0 ? $" (about {Math.Round(load * s.RatedWatts / 100)} W)" : "";
                if (!_overload && load >= s.OverloadPercent)
                {
                    _overload = true;
                    _events.Add("overload", "warning", $"UPS load is high: {load:0}%", $"Above the {s.OverloadPercent}% warning level{watts}.");
                }
                else if (_overload && load < s.OverloadPercent - 5)
                {
                    _overload = false;
                    _events.Add("overload_cleared", "good", "UPS load back to normal", $"Load is {load:0}%{watts}.");
                }
            }
        }

        private void IssueShutdown(AppSettings s, string reason)
        {
            lock (_state)
            {
                _shutdownIssued = true;
                _shutdownIssuedUtc = _utcNow();
                _issuedWarningSeconds = s.ShutdownWarningSeconds;
            }
            bool hibernate = s.ShutdownAction == "hibernate" && !_hibernateFailed;
            string title = (hibernate ? "Hibernating" : "Shutting down") + $" Windows: {reason}";
            // Retries after a failure go to the service log only, so the event list and notifications are not flooded.
            if (_shutdownFailures == 0)
                _events.Add("shutdown", "critical", title,
                    _dryRun ? "Test (dry-run) mode: Windows was NOT shut down."
                            : $"Windows will {(hibernate ? "hibernate" : "turn off")} in {s.ShutdownWarningSeconds} seconds.");
            else
                ServiceLog.Write("Trying again: " + title);
            if (_dryRun) return;

            if (hibernate) _hibernateAtUtc = _utcNow().AddSeconds(s.ShutdownWarningSeconds);
            else StartShutdown(s.ShutdownWarningSeconds, reason);
        }

        /// <summary>Runs shutdown.exe /s. On failure, records it and allows another attempt after a short wait.</summary>
        private bool StartShutdown(int warningSeconds, string reason)
        {
            string msg = $"Power cut: Crown UPS Monitor is shutting down Windows ({reason}). Save your work now.";
            string args = $"/s /f /t {warningSeconds} /d u:6:12 /c \"{msg.Replace("\"", "'")}\"";
            int rc = _runShutdownExe(args);
            if (rc == ErrorShutdownIsScheduled)
            {
                // Another shutdown or restart is already scheduled, possibly much later. The power cut wins: replace it.
                ServiceLog.Write("Another shutdown was already scheduled; replacing it with the power-cut shutdown.");
                _runShutdownExe("/a");
                rc = _runShutdownExe(args);
            }
            if (rc == 0 || rc == ErrorShutdownInProgress) return true;
            ShutdownFailed($"shutdown.exe returned error {rc}");
            return false;
        }

        private void Hibernate()
        {
            int rc = _runShutdownExe("/h");
            if (rc == 0)
            {
                lock (_state) _hibernated = true;
                return;
            }
            // Hibernation is often turned off (powercfg /h off). Never leave the PC running on battery: shut down instead.
            _hibernateFailed = true;
            _events.Add("shutdown", "critical", "Hibernate failed: shutting down Windows instead",
                $"Windows could not hibernate (error {rc}). Hibernation may be turned off on this PC; \"powercfg /h on\" in an administrator terminal turns it on.");
            StartShutdown(0, "hibernate failed");
        }

        private void ShutdownFailed(string detail)
        {
            _shutdownFailures++;
            lock (_state)
            {
                _shutdownIssued = false;
                _shutdownIssuedUtc = null;
            }
            _shutdownRetryAtUtc = _utcNow().AddSeconds(ShutdownRetrySeconds);
            if (_shutdownFailures == 1)
                _events.Add("shutdown_failed", "critical", "Could not shut Windows down",
                    $"{detail}. Trying again every {ShutdownRetrySeconds} seconds while the power is out. Save your work and shut down by hand.");
            else
                ServiceLog.Write($"Shutdown attempt {_shutdownFailures} failed: {detail}");
        }

        private void CancelShutdown()
        {
            bool wasHibernate = _hibernateAtUtc != null;
            _hibernateAtUtc = null;
            if (!_dryRun && !wasHibernate)
            {
                int rc = _runShutdownExe("/a");
                if (rc != 0) ServiceLog.Write($"shutdown.exe /a returned {rc} (nothing to cancel, or too late)");
            }
            lock (_state)
            {
                _shutdownIssued = false;
                _shutdownIssuedUtc = null;
            }
            _events.Add("shutdown_cancelled", "good", "Shutdown cancelled", "Power returned before Windows turned off.");
        }

        /// <summary>Runs shutdown.exe and returns its exit code (0 = accepted), or -1 if it could not be started.</summary>
        private static int RunShutdownExe(string args)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    if (!p.WaitForExit(10000))
                    {
                        // /h can return only after Windows wakes up again; still running means the request was accepted.
                        ServiceLog.Write($"shutdown.exe {args} is still running after 10 s; treating it as accepted");
                        return 0;
                    }
                    ServiceLog.Write($"shutdown.exe {args} exited with code {p.ExitCode}");
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"shutdown.exe {args} could not be started: {ex.Message}");
                return -1;
            }
        }

        /// <summary>Runs one of the safe dashboard commands. Returns a short description.</summary>
        /// <param name="by">Windows account that sent it (shown in the event list).</param>
        public string ExecuteCommand(string name, string by = null)
        {
            MegatecCommand cmd;
            string title;
            switch (name)
            {
                case "beeper.toggle":
                    cmd = MegatecCommand.BeeperToggle;
                    title = "Alarm switched (muted ↔ unmuted). This UPS doesn't report which state it's in: run a quick battery test and listen. If it beeps, the alarm is on.";
                    break;
                case "test.quick": cmd = MegatecCommand.TestQuick; title = "Quick battery test started (about 10 seconds)"; break;
                case "test.cancel": cmd = MegatecCommand.CancelTest; title = "Battery test cancelled"; break;
                default: throw new ArgumentException("Unknown command: " + name);
            }
            if (cmd == MegatecCommand.TestQuick)
            {
                bool powerCut;
                lock (_state) powerCut = _onBatterySinceUtc != null || (_latest?.OnBattery ?? false);
                if (powerCut) throw new InvalidOperationException("Not available during a power cut: the battery is already in use.");
            }
            lock (_io)
            {
                if (_transport == null) throw new InvalidOperationException("The UPS is not connected.");
                if (cmd == MegatecCommand.TestQuick) _testStartedUtc = _utcNow();
                _transport.Send(cmd);
            }
            if (cmd == MegatecCommand.TestQuick) _battery.MarkTestStarted();
            _events.Add("command", "info", title, string.IsNullOrEmpty(by) ? "Sent from the dashboard." : $"Sent from the dashboard by {by}.");
            return title;
        }

        public static string DescribeShutdownPolicy(AppSettings s)
        {
            var parts = new List<string>();
            if (s.ShutdownAfterSeconds > 0) parts.Add($"after {s.ShutdownAfterSeconds} s on battery");
            if (s.ShutdownAtBatteryPercent > 0) parts.Add($"at {s.ShutdownAtBatteryPercent}% battery");
            if (s.ShutdownOnLowBattery) parts.Add("at low battery");
            return "Windows shuts down " + (parts.Count > 0 ? string.Join(", or ", parts) : "never (no trigger set)") + ".";
        }

        private Dictionary<string, object> BatterySummaryShort(AppSettings s)
        {
            var b = _battery.GetSummary(s);
            return new Dictionary<string, object>
            {
                ["verdict"] = b.Verdict, ["label"] = b.Label, ["severity"] = b.Severity, ["healthPercent"] = b.HealthPercent,
                ["ageDays"] = b.AgeDays, ["replaceBy"] = b.ReplaceBy
            };
        }

        /// <summary>Everything the dashboard and tray need, as a JSON-ready dictionary.</summary>
        public Dictionary<string, object> GetStatus()
        {
            var s = _settings.Current;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UpsReading r;
            DateTime? obSince, countdownFrom, issuedAt;
            bool issued;
            int warn;
            lock (_state)
            {
                r = _latest;
                obSince = _onBatterySinceUtc;
                countdownFrom = _countdownFromUtc;
                issued = _shutdownIssued;
                issuedAt = _shutdownIssuedUtc;
                warn = _issuedWarningSeconds;
            }

            long? obMs = obSince.HasValue ? new DateTimeOffset(obSince.Value).ToUnixTimeMilliseconds() : (long?)null;
            long? countdownMs = countdownFrom.HasValue ? new DateTimeOffset(countdownFrom.Value).ToUnixTimeMilliseconds() : obMs;
            long? dueMs = countdownMs.HasValue && s.ShutdownEnabled && s.ShutdownAfterSeconds > 0 ? countdownMs + s.ShutdownAfterSeconds * 1000L : null;
            long? issuedMs = issuedAt.HasValue ? new DateTimeOffset(issuedAt.Value).ToUnixTimeMilliseconds() : (long?)null;

            return new Dictionary<string, object>
            {
                ["version"] = Version,
                ["serverTime"] = now,
                ["connected"] = r != null,
                ["error"] = r == null ? _lastError : null,
                ["transport"] = _transportDescription,
                ["dryRun"] = _dryRun,
                ["reading"] = r,
                ["rating"] = _rating,
                ["info"] = _info,
                ["onBatterySince"] = obMs,
                ["shutdown"] = new Dictionary<string, object>
                {
                    ["enabled"] = s.ShutdownEnabled,
                    ["policy"] = s.ShutdownEnabled ? DescribeShutdownPolicy(s) : "Automatic shutdown is off.",
                    ["dueAt"] = dueMs,
                    ["issued"] = issued,
                    ["issuedAt"] = issuedMs,
                    ["offAt"] = issuedMs.HasValue ? issuedMs + warn * 1000L : null
                },
                ["settings"] = s,
                ["battery"] = BatterySummaryShort(s),
                ["lastEventId"] = _events.LastId
            };
        }
    }
}
