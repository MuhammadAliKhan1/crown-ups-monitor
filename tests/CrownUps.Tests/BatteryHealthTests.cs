using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;
using CrownUps.Service;
using Xunit;

namespace CrownUps.Tests
{
    public class BatteryHealthTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly EventStore _events;
        private readonly AppSettings _settings = new AppSettings { BatteryInstalledDate = "2026-01-01", BatteryAutoTestDays = 30 };
        private DateTime _now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        private BatteryHealth _health;

        public BatteryHealthTests()
        {
            _events = new EventStore(Path.Combine(_dir.Path, "logs", "events.log"));
            _health = NewHealth();
        }

        public void Dispose() => _dir.Dispose();

        private string BatteryFile => Path.Combine(_dir.Path, "battery.json");
        private BatteryHealth NewHealth() => new BatteryHealth(BatteryFile, _events, () => _now);

        private static UpsReading Reading(double volts, double load, bool onBattery, bool test)
        {
            var r = new UpsReading { BatteryVoltage = volts, LoadPercent = load, UtilityFail = onBattery, TestInProgress = test };
            BatteryEstimator.Apply(r, 24);
            return r;
        }

        /// <summary>Ten minutes on mains with a wandering charging voltage, polled every 2 s.</summary>
        private void OnMains(params double[] volts)
        {
            for (int i = 0; i < 300; i++)
            {
                _health.Observe(Reading(volts[i % volts.Length], 18, false, false), false, false, _settings);
                _now = _now.AddSeconds(2);
            }
        }

        /// <summary>A 10-second test sampled every half second, then back on mains.</summary>
        private void BatteryTest(params double[] loadedVolts)
        {
            _health.MarkTestStarted();
            for (int i = 0; i < 30; i++)
            {
                double v = loadedVolts[Math.Min(i, loadedVolts.Length - 1)];
                _health.Observe(Reading(v, 40, true, true), false, true, _settings);
                _now = _now.AddSeconds(0.5);
            }
            _health.Observe(Reading(27.0, 18, false, false), false, true, _settings);
            _now = _now.AddSeconds(30);
        }

        private List<BatteryMeasurement> Saved() => Json.Deserialize<BatteryState>(File.ReadAllText(BatteryFile)).Measurements;

        [Fact]
        public void UsesTheMedianChargingVoltageAndIgnoresOneOddLowReading()
        {
            OnMains(27.3, 27.5, 27.1, 27.3, 27.3);
            //            ...falling...                         one glitch         settled
            BatteryTest(25.9, 25.9, 25.9, 25.9, 25.5, 25.2, 25.0, 24.9, 24.9, 24.5, 24.9, 24.9, 25.0);
            var m = Saved().Single();
            Assert.Equal(27.3, m.RestVoltage);
            Assert.Equal(24.9, m.LoadedVoltage);   // the single 24.5 V reading doesn't decide the result
            Assert.Equal(BatteryHealth.CurrentMethod, m.Method);
            Assert.True(m.Comparable);
            Assert.True(m.Samples >= 15);
        }

        [Fact]
        public void TakesTheLoadFromTheLowestReadingsNotTheEarlyOnes()
        {
            OnMains(27.2);
            // The UPS updates its status bits before its load and voltage: the first readings of a test still show mains values.
            _health.MarkTestStarted();
            var readings = new (double v, double load)[] { (27.2, 18), (27.2, 18), (27.1, 19), (27.1, 19), (27.1, 19), (27.0, 19), (26.9, 19),
                (25.6, 40), (25.4, 41), (25.4, 40), (25.5, 41) };
            for (int i = 0; i < 30; i++)
            {
                var (v, load) = readings[Math.Min(i / 2, readings.Length - 1)];
                _health.Observe(Reading(v, load, true, true), false, true, _settings);
                _now = _now.AddSeconds(0.5);
            }
            _health.Observe(Reading(27.0, 18, false, false), false, true, _settings);
            var m = Saved().Single();
            Assert.Equal(25.4, m.LoadedVoltage);
            Assert.InRange(m.LoadPercent, 40, 41);   // not ~19% from the early readings
        }

        [Fact]
        public void ATestSoonAfterAnotherIsShownButNotCompared()
        {
            OnMains(27.4);
            BatteryTest(25.6);
            _now = _now.AddHours(1);
            OnMains(27.3);
            BatteryTest(24.8);   // the battery hasn't settled: a much bigger drop on the same battery
            var all = Saved();
            Assert.True(all[0].Comparable);
            Assert.False(all[1].Comparable);
            Assert.InRange(all[1].RestHours, 1, 1.5);

            var summary = _health.GetSummary(_settings);
            Assert.Equal("good", summary.Verdict);
            Assert.Equal(100, summary.HealthPercent);   // unaffected by the unsettled test
            Assert.Contains(_events.Since(0, 100), e => e.Message.Contains("Not used for the health score"));
        }

        [Fact]
        public void ATestAfterTwelveHoursOnMainsIsCompared()
        {
            OnMains(27.4);
            BatteryTest(25.6);
            _now = _now.AddHours(13);
            OnMains(27.4);
            BatteryTest(25.6);
            Assert.All(Saved(), m => Assert.True(m.Comparable));
            Assert.Equal(100, _health.GetSummary(_settings).HealthPercent);
        }

        [Fact]
        public void HealthFallsWhenTheDropGrows()
        {
            for (int i = 0; i < 6; i++)
            {
                _now = _now.AddDays(30);
                OnMains(27.4);
                BatteryTest(i < 3 ? 25.6 : 24.4);   // 1.8 V drop for the first three months, 3.0 V later
            }
            var summary = _health.GetSummary(_settings);
            Assert.Equal(63, summary.HealthPercent);   // (1.8 × 25.6) ÷ (3.0 × 24.4) at the same load
            Assert.Equal("fair", summary.Verdict);
        }

        [Fact]
        public void OnlyUnsettledMeasurementsMeansNotMeasuredYet()
        {
            var state = new BatteryState
            {
                StatsSince = 1,
                Measurements = { new BatteryMeasurement { Time = new DateTimeOffset(_now).ToUnixTimeMilliseconds(), Source = "test", LoadPercent = 40,
                    LoadedVoltage = 24.8, RestVoltage = 27.3, NominalVoltage = 24, Method = BatteryHealth.CurrentMethod, RestHours = 1, Comparable = false } }
            };
            File.WriteAllText(BatteryFile, Json.Serialize(state));
            _health = NewHealth();
            var summary = _health.GetSummary(_settings);
            Assert.Equal("unknown", summary.Verdict);
            Assert.Contains("not yet comparable", summary.Reasons.Single());
        }

        [Fact]
        public void ACollapseCountsEvenRightAfterAnotherTest()
        {
            OnMains(27.4);
            BatteryTest(25.6);
            _now = _now.AddMinutes(30);
            OnMains(27.4);
            BatteryTest(20.0);   // below 10.5 V per 12 V block
            var summary = _health.GetSummary(_settings);
            Assert.Equal("replace", summary.Verdict);
        }

        [Fact]
        public void OlderMethodsAreKeptButIgnoredAndANewBaselineIsScheduled()
        {
            var old = new BatteryState
            {
                StatsSince = 1,
                LastTestTime = new DateTimeOffset(_now.AddDays(-3)).ToUnixTimeMilliseconds(),
                Measurements = { new BatteryMeasurement { Time = new DateTimeOffset(_now.AddDays(-3)).ToUnixTimeMilliseconds(), Source = "test", LoadPercent = 40, LoadedVoltage = 25.6, RestVoltage = 27.5, NominalVoltage = 24, Method = 2 } }
            };
            File.WriteAllText(BatteryFile, Json.Serialize(old));
            _health = NewHealth();
            _health.EnsureTestSchedule(_settings);
            _health.EnsureTestSchedule(_settings);

            Assert.Equal("unknown", _health.GetSummary(_settings).Verdict);
            Assert.Single(Saved());                                                        // kept
            Assert.Equal(1, _events.Since(0, 100).Count(e => e.Title == "Battery health measurement improved"));
            var nextTest = _health.AutoTestDueUtc(_settings, out string reason);
            Assert.InRange((nextTest - _now).TotalMinutes, 50, 70);                        // due in about an hour
            Assert.Equal("to take a new baseline", reason);
            Assert.Equal(_now.AddDays(-3), _health.LastTestUtc, TimeSpan.FromSeconds(1));  // the real last test is not back-dated
        }

        private void WriteState(BatteryState state)
        {
            File.WriteAllText(BatteryFile, Json.Serialize(state));
            _health = NewHealth();
        }

        private long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

        [Fact]
        public void RepairPutsBackTheRealLastTestTime()
        {
            var testTime = _now.AddDays(-1);
            WriteState(new BatteryState
            {
                StatsSince = 1,
                LastTestTime = Ms(_now.AddDays(-30)),   // back-dated by 1.2.0 and earlier
                Measurements = { new BatteryMeasurement { Time = Ms(testTime), Source = "test", LoadPercent = 40, LoadedVoltage = 25.4, RestVoltage = 27.2, NominalVoltage = 24, Method = 3 } }
            });
            _health.RepairOldData(_events.Since(0, 100));
            Assert.Equal(testTime, _health.LastTestUtc, TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void RepairRemovesFalsePowerCutsAtTheEndOfATestButKeepsRealOnes()
        {
            _events.Add("power_cut", "warning", "Power cut: running on UPS battery", "real one");
            _events.Add("power_restored", "good", "Power restored", "after 60 seconds");
            _events.Add("command", "info", "Quick battery test started (about 10 seconds)", "Sent from the dashboard.");
            _events.Add("power_cut", "warning", "Power cut: running on UPS battery", "the 1.2.0 test tail");
            var falseEnd = _events.Add("power_restored", "good", "Power restored", "after 4 seconds");
            var realEnd = _events.Since(0, 100).First(e => e.Kind == "power_restored");
            WriteState(new BatteryState { StatsSince = 1, OutageCount = 2, OnBatterySeconds = 64, LastOutageEnd = falseEnd.Time });

            _health.RepairOldData(_events.Since(0, 100));
            var summary = _health.GetSummary(_settings);
            Assert.Equal(1, summary.OutageCount);
            Assert.Contains(_events.Since(0, 100), e => e.Title == "Battery statistics corrected");
            _health.AutoTestDueUtc(_settings, out _);
            var st = Json.Deserialize<BatteryState>(File.ReadAllText(BatteryFile));
            Assert.Equal(realEnd.Time, st.LastOutageEnd);   // back to the real power cut

            // Runs only once.
            _health.RepairOldData(_events.Since(0, 100));
            Assert.Equal(1, _health.GetSummary(_settings).OutageCount);
        }

        [Fact]
        public void RepairTellsEventsApartEvenWithinTheSameMillisecond()
        {
            // On a fast PC several events can share a timestamp; they must be told apart by id, not time.
            const long t = 1796855790000;
            string Line(long time, string kind, string title, long id) =>
                string.Join("\t", "2026-12-10 03:36:30", time.ToString(), kind, "info", title, "", id.ToString());
            string logFile = Path.Combine(_dir.Path, "logs2", "events.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logFile));
            File.WriteAllLines(logFile, new[]
            {
                Line(t, "power_cut", "Power cut: running on UPS battery", 1),
                Line(t, "power_restored", "Power restored", 2),
                Line(t, "command", "Quick battery test started (about 10 seconds)", 3),
                Line(t, "power_cut", "Power cut: running on UPS battery", 4),
                Line(t, "power_restored", "Power restored", 5)
            });
            var events = new EventStore(logFile);
            WriteState(new BatteryState { StatsSince = 1, OutageCount = 2, LastOutageEnd = t });
            _health.RepairOldData(events.Since(0, 100));
            Assert.Equal(1, _health.GetSummary(_settings).OutageCount);
            Assert.Equal(t, Json.Deserialize<BatteryState>(File.ReadAllText(BatteryFile)).LastOutageEnd);   // the real one, same time
        }

        /// <summary>Minutes on mains, polled every 2 s, with a steady charging voltage.</summary>
        private void OnMainsFor(double minutes, double volts = 27.3)
        {
            for (int i = 0; i < minutes * 30; i++)
            {
                _health.Observe(Reading(volts, 18, false, false), false, false, _settings);
                _now = _now.AddSeconds(2);
            }
        }

        [Fact]
        public void ATestSoonAfterStartingIsNotComparedAndABaselineIsScheduled()
        {
            OnMainsFor(0.1, 27.6);   // the PC just started: a couple of charging readings
            BatteryTest(24.8);
            var m = Saved().Single();
            Assert.False(m.Comparable);
            Assert.InRange(m.RestDataMinutes, 0, 1);
            Assert.Equal("unknown", _health.GetSummary(_settings).Verdict);
            Assert.Contains(_events.Since(0, 100), e => e.Message.Contains("after the app began watching the charging voltage"));

            // A new baseline is due soon: after the 12-hour rest that test needs, not 30 days later.
            var due = _health.AutoTestDueUtc(_settings, out string reason);
            Assert.InRange((due - _now).TotalHours, 11, 13);
            Assert.Contains("12 hours", reason);
        }

        [Fact]
        public void RestDataNeedsTenUnbrokenMinutes()
        {
            Assert.False(_health.RestDataReady);
            OnMainsFor(6);
            _now = _now.AddMinutes(5);           // asleep, or the USB link was lost
            OnMainsFor(6);
            Assert.False(_health.RestDataReady);
            OnMainsFor(4.1);
            Assert.True(_health.RestDataReady);
            BatteryTest(25.6);                   // using the battery starts the 10 minutes again
            Assert.False(_health.RestDataReady);
        }

        [Fact]
        public void RepairSetsAsideABaselineTakenRightAfterTheServiceStarted()
        {
            var start = _events.Add("service", "info", "Crown UPS Monitor service started", "");
            long t = start.Time;
            WriteState(new BatteryState
            {
                StatsSince = 1,
                Repaired122 = true,
                LastTestTime = t + 1000,
                Measurements =
                {
                    // 1.2.2: an automatic test one second after the start, charging voltage from a single reading
                    new BatteryMeasurement { Time = t + 15000, Source = "test", LoadPercent = 42, LoadedVoltage = 24.8, RestVoltage = 27.6,
                        NominalVoltage = 24, Method = BatteryHealth.CurrentMethod, RestHours = -1, Comparable = true }
                }
            });
            _health.RepairOldData(_events.Since(0, 100));
            _health.EnsureTestSchedule(_settings);

            var m = Saved().Single();
            Assert.False(m.Comparable);
            Assert.Equal(0, m.RestDataMinutes);
            Assert.Equal("unknown", _health.GetSummary(_settings).Verdict);
            Assert.Contains(_events.Since(0, 100), e => e.Title == "Battery baseline set aside");
            _health.AutoTestDueUtc(_settings, out string reason);
            Assert.Equal("to take a new baseline", reason);

            // Runs only once.
            _health.RepairOldData(_events.Since(0, 100));
            Assert.Equal(1, _events.Since(0, 100).Count(e => e.Title == "Battery baseline set aside"));
        }

        [Fact]
        public void RepairKeepsMeasurementsTakenLongAfterTheServiceStarted()
        {
            var start = _events.Add("service", "info", "Crown UPS Monitor service started", "");
            WriteState(new BatteryState
            {
                StatsSince = 1,
                Repaired122 = true,
                Measurements =
                {
                    new BatteryMeasurement { Time = start.Time + 2 * 3600000L, Source = "test", LoadPercent = 40, LoadedVoltage = 25.4, RestVoltage = 27.3,
                        NominalVoltage = 24, Method = BatteryHealth.CurrentMethod, RestHours = 20, Comparable = true }
                }
            });
            _health.RepairOldData(_events.Since(0, 100));
            Assert.True(Saved().Single().Comparable);
            Assert.DoesNotContain(_events.Since(0, 100), e => e.Title == "Battery baseline set aside");
        }

        /// <summary>History rows every 10 s (like the CSV) from <paramref name="minutesAgo"/> to <paramref name="endSecondsAgo"/>.</summary>
        private List<Tuple<long, string, double>> SavedRows(double minutesAgo, double endSecondsAgo = 5, Func<double, string> status = null)
        {
            var rows = new List<Tuple<long, string, double>>();
            for (double s = minutesAgo * 60; s >= endSecondsAgo; s -= 10)
                rows.Add(Tuple.Create(Ms(_now.AddSeconds(-s)), status?.Invoke(s) ?? "OL", 27.3));
            return rows;
        }

        [Fact]
        public void ARestartKeepsTheChargingReadingsSavedJustBefore()
        {
            _health.SeedRestSamples(SavedRows(12));
            Assert.True(_health.RestDataReady);        // e.g. after an update: no new 10-minute wait
            BatteryTest(25.6);
            var m = Saved().Single();
            Assert.True(m.Comparable);
            Assert.Equal(27.3, m.RestVoltage);
        }

        [Fact]
        public void SavedReadingsDontCountAcrossAGapOrABatteryTest()
        {
            _health.SeedRestSamples(SavedRows(12, endSecondsAgo: 120));   // the PC was off for two minutes
            OnMainsFor(0.1);
            Assert.False(_health.RestDataReady);

            _health = NewHealth();
            _health.SeedRestSamples(SavedRows(12, status: s => s > 170 && s < 200 ? "OB CAL" : "OL"));   // a test 3 minutes ago
            Assert.False(_health.RestDataReady);

            _health = NewHealth();
            _health.SeedRestSamples(SavedRows(12, status: s => "OL AVR"));
            Assert.True(_health.RestDataReady);
        }

        [Fact]
        public void RepairClosesAPowerCutThatEndedWhileWindowsWasOff()
        {
            // 1.2.4: the app shut Windows down during the power cut and never saw the power come back.
            _events.Add("power_restored", "good", "Power restored", "an older one");
            var cut = _events.Add("power_cut", "warning", "Power cut: running on UPS battery", "");
            _events.Add("shutdown", "critical", "Shutting down Windows: on battery for 30 seconds", "");
            var start = _events.Add("service", "info", "Crown UPS Monitor service started", "");
            WriteState(new BatteryState { StatsSince = 1, Repaired122 = true, Repaired123 = true, OutageCount = 1, LastBatteryUseEnd = cut.Time });

            _health.RepairOldData(_events.Since(0, 100));
            var st = Json.Deserialize<BatteryState>(File.ReadAllText(BatteryFile));
            Assert.Equal(start.Time, st.LastOutageEnd);
            Assert.Equal(start.Time, st.LastBatteryUseEnd);
            Assert.Equal(1, st.OutageCount);
            Assert.Contains(_events.Since(0, 100), e => e.Title == "Power restored while Windows was off");
            _health.AutoTestDueUtc(_settings, out string reason);
            Assert.StartsWith("24 hours after the last power cut", reason);

            _health.RepairOldData(_events.Since(0, 100));   // only once
            Assert.Equal(1, _events.Since(0, 100).Count(e => e.Title == "Power restored while Windows was off"));
        }

        [Fact]
        public void RepairLeavesAPowerCutWithoutALaterStartToTheFirstReading()
        {
            var cut = _events.Add("power_cut", "warning", "Power cut: running on UPS battery", "");
            WriteState(new BatteryState { StatsSince = 1, OutageCount = 1 });
            _health.RepairOldData(_events.Since(0, 100));
            Assert.Equal(cut.Time, Ms(_health.UnfinishedOutageSince.Value));
            Assert.DoesNotContain(_events.Since(0, 100), e => e.Kind == "power_restored");
        }

        [Fact]
        public void RepairIgnoresPowerCutsThatEnded()
        {
            _events.Add("power_cut", "warning", "Power cut: running on UPS battery", "");
            _events.Add("power_restored", "good", "Power restored", "");
            _events.Add("service", "info", "Crown UPS Monitor service started", "");
            WriteState(new BatteryState { StatsSince = 1 });
            _health.RepairOldData(_events.Since(0, 100));
            Assert.Null(_health.UnfinishedOutageSince);
            Assert.Equal(1, _events.Since(0, 100).Count(e => e.Kind == "power_restored"));
        }

        [Fact]
        public void NextAutomaticTestExplainsWhatItWaitsFor()
        {
            var settings = new AppSettings { BatteryInstalledDate = "2026-01-01", BatteryAutoTestDays = 30 };
            WriteState(new BatteryState
            {
                StatsSince = 1,
                LastTestTime = Ms(_now.AddDays(-40)),
                LastOutageEnd = Ms(_now.AddHours(-2)),
                LastBatteryUseEnd = Ms(_now.AddHours(-2)),
                Measurements = { new BatteryMeasurement { Time = Ms(_now.AddDays(-40)), Source = "test", LoadPercent = 40, LoadedVoltage = 25.4, RestVoltage = 27.2, NominalVoltage = 24, Method = BatteryHealth.CurrentMethod, Comparable = true } }
            });
            var due = _health.AutoTestDueUtc(settings, out string reason);
            Assert.Equal(_now.AddHours(22), due, TimeSpan.FromSeconds(1));   // 24 h after the power cut
            Assert.StartsWith("24 hours after the last power cut", reason);

            var summary = _health.GetSummary(settings);
            var local = DateTimeOffset.FromUnixTimeMilliseconds(summary.NextAutoTest.Value).LocalDateTime;
            Assert.InRange(local.Hour, 10, 19);                                 // moved into the 10:00–20:00 window
            Assert.True(summary.NextAutoTest.Value >= Ms(due) - 1000);
        }
    }
}
