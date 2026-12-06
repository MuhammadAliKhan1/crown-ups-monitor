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
        private readonly SettingsStore _settings;
        private readonly EventStore _events;
        private readonly HistoryStore _history;
        private readonly BatteryHealth _battery;
        private readonly bool _dryRun;
        private DateTime _lastVerdictCheck = DateTime.MinValue;
        private readonly object _io = new object();
        private readonly object _state = new object();
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Thread _thread;

        // Connection
        private IUpsTransport _transport;
        private DateTime _nextConnectUtc = DateTime.MinValue;
        private int _failCount;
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
        private DateTime? _onBatterySinceUtc;
        private bool _lowBatterySent;
        private bool _overload;
        private DateTime _testStartedUtc = DateTime.MinValue;

        // Shutdown state
        private bool _shutdownIssued;
        private DateTime? _shutdownIssuedUtc;
        private DateTime? _hibernateAtUtc;
        private int _issuedWarningSeconds;

        public Engine(SettingsStore settings, EventStore events, HistoryStore history, BatteryHealth battery, bool dryRun)
        {
            _settings = settings;
            _events = events;
            _history = history;
            _battery = battery;
            _dryRun = dryRun;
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
                int wait = s.PollSeconds * 1000 - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                _stop.WaitOne(Math.Max(200, wait));
            }
        }

        private void Tick(AppSettings s)
        {
            UpsReading reading = null;
            lock (_io)
            {
                if (_transport == null && DateTime.UtcNow >= _nextConnectUtc) Connect(s);
                if (_transport != null)
                {
                    try
                    {
                        string reply = _transport.Send(MegatecCommand.Status);
                        reading = MegatecParser.ParseStatus(reply, _nominalBatteryVoltage, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                        _failCount = 0;
                        _lastError = null;
                    }
                    catch (Exception ex)
                    {
                        _failCount++;
                        _lastError = ex.Message;
                        if (_failCount >= 3) Disconnect(ex.Message);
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
            bool testActive = (DateTime.UtcNow - _testStartedUtc).TotalSeconds < 25;
            _battery.Observe(reading, outage, testActive, s);
            MaybeAutoTest(s, reading);
            if ((DateTime.UtcNow - _lastVerdictCheck).TotalHours >= 1)
            {
                _lastVerdictCheck = DateTime.UtcNow;
                _battery.CheckVerdict(s);
            }
        }

        /// <summary>Runs the periodic 10-second battery test, only when it is safe and convenient.</summary>
        private void MaybeAutoTest(AppSettings s, UpsReading r)
        {
            if (s.BatteryAutoTestDays <= 0 || r == null) return;
            DateTime now = DateTime.UtcNow;
            if (r.OnBattery || r.TestInProgress || _onBatterySinceUtc != null || (now - _testStartedUtc).TotalMinutes < 10) return;
            if ((r.BatteryCharge ?? 0) < 100) return;                                  // battery must be full
            if ((now - _battery.LastOutageEndUtc).TotalHours < 24) return;            // let it recharge after a power cut
            int hour = DateTime.Now.Hour;
            if (hour < 10 || hour >= 20) return;                                      // daytime only (the UPS may beep)
            if ((now - _battery.LastTestUtc).TotalDays < s.BatteryAutoTestDays) return;
            try
            {
                lock (_io)
                {
                    if (_transport == null) return;
                    _testStartedUtc = DateTime.UtcNow;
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
                _transport = TransportFactory.Open(s);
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
                _nextConnectUtc = DateTime.UtcNow.AddSeconds(5);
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
            _nextConnectUtc = DateTime.UtcNow.AddSeconds(2);
            lock (_state) _latest = null;
            if (!_commLost)
            {
                _commLost = true;
                _events.Add("comm_lost", "warning", "Lost connection to the UPS", reason);
            }
        }

        private void Evaluate(AppSettings s, UpsReading r)
        {
            DateTime now = DateTime.UtcNow;
            bool onBattery;
            if (r != null)
            {
                onBattery = r.OnBattery;
                // A battery test we started switches to battery for ~10 s: not a power cut.
                if (onBattery && r.TestInProgress && (now - _testStartedUtc).TotalSeconds < 60) onBattery = false;
            }
            else
            {
                // No reading: if the power was already out, keep counting (the USB link may have died with it).
                onBattery = _onBatterySinceUtc != null;
            }

            if (onBattery)
            {
                if (_onBatterySinceUtc == null)
                {
                    lock (_state) _onBatterySinceUtc = now;
                    _events.Add("power_cut", "warning", "Power cut: running on UPS battery",
                        s.ShutdownEnabled && s.ShutdownAfterSeconds > 0 && !_dryRun
                            ? $"Windows will shut down in {s.ShutdownAfterSeconds} seconds unless power returns."
                            : _dryRun ? "Test mode: Windows will not be shut down." : "Automatic shutdown by timer is off.");
                }
                double elapsed = (now - _onBatterySinceUtc.Value).TotalSeconds;
                bool low = r?.BatteryLow ?? false;
                if (low && !_lowBatterySent)
                {
                    _lowBatterySent = true;
                    _events.Add("low_battery", "critical", "UPS battery is low", "The UPS reports low battery.");
                }

                if (s.ShutdownEnabled && !_shutdownIssued)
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
                lock (_state) _onBatterySinceUtc = null;
                _lowBatterySent = false;
            }

            if (_hibernateAtUtc != null && now >= _hibernateAtUtc.Value)
            {
                _hibernateAtUtc = null;
                RunShutdownExe("/h", "hibernate");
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
                _shutdownIssuedUtc = DateTime.UtcNow;
                _issuedWarningSeconds = s.ShutdownWarningSeconds;
            }
            bool hibernate = s.ShutdownAction == "hibernate";
            _events.Add("shutdown", "critical", (hibernate ? "Hibernating" : "Shutting down") + $" Windows: {reason}",
                _dryRun ? "Test (dry-run) mode: Windows was NOT shut down."
                        : $"Windows will {(hibernate ? "hibernate" : "turn off")} in {s.ShutdownWarningSeconds} seconds.");
            if (_dryRun) return;

            if (hibernate)
            {
                _hibernateAtUtc = DateTime.UtcNow.AddSeconds(s.ShutdownWarningSeconds);
            }
            else
            {
                string msg = $"Power cut: Crown UPS Monitor is shutting down Windows ({reason}). Save your work now.";
                RunShutdownExe($"/s /f /t {s.ShutdownWarningSeconds} /d u:6:12 /c \"{msg.Replace("\"", "'")}\"", "shutdown");
            }
        }

        private void CancelShutdown()
        {
            bool wasHibernate = _hibernateAtUtc != null;
            _hibernateAtUtc = null;
            if (!_dryRun && !wasHibernate) RunShutdownExe("/a", "abort");
            lock (_state)
            {
                _shutdownIssued = false;
                _shutdownIssuedUtc = null;
            }
            _events.Add("shutdown_cancelled", "good", "Shutdown cancelled", "Power returned before Windows turned off.");
        }

        private static void RunShutdownExe(string args, string what)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi)) p?.WaitForExit(10000);
                ServiceLog.Write($"shutdown.exe {args} ({what}) started");
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"shutdown.exe {what} failed: {ex.Message}");
            }
        }

        /// <summary>Runs one of the safe dashboard commands. Returns a short description.</summary>
        public string ExecuteCommand(string name)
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
            lock (_io)
            {
                if (_transport == null) throw new InvalidOperationException("The UPS is not connected.");
                if (cmd == MegatecCommand.TestQuick) _testStartedUtc = DateTime.UtcNow;
                _transport.Send(cmd);
            }
            if (cmd == MegatecCommand.TestQuick) _battery.MarkTestStarted();
            _events.Add("command", "info", title, "Sent from the dashboard.");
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
            DateTime? obSince, issuedAt;
            bool issued;
            int warn;
            lock (_state)
            {
                r = _latest;
                obSince = _onBatterySinceUtc;
                issued = _shutdownIssued;
                issuedAt = _shutdownIssuedUtc;
                warn = _issuedWarningSeconds;
            }

            long? obMs = obSince.HasValue ? new DateTimeOffset(obSince.Value).ToUnixTimeMilliseconds() : (long?)null;
            long? dueMs = obMs.HasValue && s.ShutdownEnabled && s.ShutdownAfterSeconds > 0 ? obMs + s.ShutdownAfterSeconds * 1000L : null;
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
