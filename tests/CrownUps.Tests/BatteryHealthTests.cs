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
            var nextTest = _health.LastTestUtc.AddDays(_settings.BatteryAutoTestDays);
            Assert.InRange((nextTest - _now).TotalMinutes, 50, 70);                        // due in about an hour
        }
    }
}
