using System;
using System.Collections.Generic;
using System.IO;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;
using CrownUps.Core.Transport;
using Xunit;

namespace CrownUps.Tests
{
    public class MegatecParserTests
    {
        [Fact]
        public void ParsesStatusFromTheRealUps()
        {
            var r = MegatecParser.ParseStatus("(242.0 000.0 244.0 018 50.1 27.1 29.0 00001000", 24, 123);
            Assert.Equal(242.0, r.InputVoltage);
            Assert.Equal(244.0, r.OutputVoltage);
            Assert.Equal(18, r.LoadPercent);
            Assert.Equal(50.1, r.Frequency);
            Assert.Equal(27.1, r.BatteryVoltage);
            Assert.Equal(29.0, r.Temperature);
            Assert.False(r.OnBattery);
            Assert.True(r.StandbyType);
            Assert.False(r.TestInProgress);
            Assert.Equal("OL", r.StatusText);
            Assert.Equal(123, r.TimeMs);
        }

        [Fact]
        public void ParsesBatteryTestBits()
        {
            var r = MegatecParser.ParseStatus("(242.0 000.0 244.0 040 50.1 25.6 29.0 10001100", 24, 0);
            Assert.True(r.OnBattery);
            Assert.True(r.TestInProgress);
            Assert.Equal("OB CAL", r.StatusText);
        }

        [Theory]
        [InlineData("")]
        [InlineData("242.0 000.0 244.0 018 50.1 27.1 29.0 00001000")]
        [InlineData("(242.0 000.0 244.0 018 50.1 27.1 29.0")]
        [InlineData("(242.0 000.0 244.0 018 50.1 27.1 29.0 0000")]
        public void RejectsMalformedStatus(string reply)
        {
            Assert.Throws<FormatException>(() => MegatecParser.ParseStatus(reply, 24, 0));
        }

        [Fact]
        public void ParsesRatingWithBlankFields()
        {
            var r = MegatecParser.ParseRating("#   .   .  24.00   . ");
            Assert.Null(r.Voltage);
            Assert.Null(r.Current);
            Assert.Equal(24.0, r.BatteryVoltage);
            Assert.Null(r.Frequency);
        }

        [Fact]
        public void ParsesFirmwareOnlyInfo()
        {
            var i = MegatecParser.ParseInfo("#" + new string(' ', 27) + "V3.8");
            Assert.Equal("", i.Manufacturer);
            Assert.Equal("V3.8", i.Firmware);
        }
    }

    public class BatteryEstimatorTests
    {
        private static UpsReading Reading(double volts) => new UpsReading { BatteryVoltage = volts };

        [Theory]
        [InlineData(27.4, 100)]   // float charging voltage
        [InlineData(26.0, 100)]   // 13.0 V per block = full
        [InlineData(23.4, 50)]
        [InlineData(20.8, 0)]     // 10.4 V per block = empty
        [InlineData(19.0, 0)]
        public void EstimatesChargeFor24VoltBattery(double volts, double expected)
        {
            var r = Reading(volts);
            BatteryEstimator.Apply(r, 24);
            Assert.Equal(expected, r.BatteryCharge);
            Assert.Equal(20.8, r.BatteryVoltageLow);
            Assert.Equal(26.0, r.BatteryVoltageHigh);
        }

        [Fact]
        public void ScalesVoltsPerCellToWholeBattery()
        {
            var r = Reading(2.25);
            BatteryEstimator.Apply(r, 24);
            Assert.Equal(27.0, r.BatteryVoltageTotal);
        }

        [Fact]
        public void GuessesNominalVoltageWhenUnknown()
        {
            var r = Reading(27.1);
            BatteryEstimator.Apply(r, 0);
            Assert.Equal(24, r.NominalBatteryVoltage);
        }
    }

    public class AppSettingsTests
    {
        [Fact]
        public void ClampsOutOfRangeValues()
        {
            var s = new AppSettings();
            s.Apply(new Dictionary<string, object>
            {
                ["ShutdownAfterSeconds"] = 999999, ["PollSeconds"] = 0, ["ShutdownAtBatteryPercent"] = 100, ["OverloadPercent"] = -5
            });
            Assert.Equal(3600, s.ShutdownAfterSeconds);
            Assert.Equal(1, s.PollSeconds);
            Assert.Equal(90, s.ShutdownAtBatteryPercent);
            Assert.Equal(0, s.OverloadPercent);
        }

        [Fact]
        public void IgnoresInvalidValuesAndUnknownKeys()
        {
            var s = new AppSettings();
            var changed = s.Apply(new Dictionary<string, object>
            {
                ["ShutdownAction"] = "reboot", ["Connection"] = "wifi", ["ShutdownAfterSeconds"] = "soon",
                ["BatteryInstalledDate"] = "2099-01-01", ["NoSuchSetting"] = 1
            });
            Assert.Empty(changed);
            Assert.Equal("shutdown", s.ShutdownAction);
            Assert.Equal("usb", s.Connection);
            Assert.Equal(60, s.ShutdownAfterSeconds);
            Assert.Equal("", s.BatteryInstalledDate);
        }

        [Fact]
        public void KeepsLowBatteryTriggerWhenNoOtherTriggerIsSet()
        {
            var s = new AppSettings();
            s.Apply(new Dictionary<string, object> { ["ShutdownOnLowBattery"] = false, ["ShutdownAfterSeconds"] = 0, ["ShutdownAtBatteryPercent"] = 0 });
            Assert.True(s.ShutdownOnLowBattery);
        }

        [Fact]
        public void ReportsOnlyChangedKeys()
        {
            var s = new AppSettings();
            var changed = s.Apply(new Dictionary<string, object> { ["ShutdownAfterSeconds"] = 60, ["ShutdownWarningSeconds"] = 20 });
            Assert.Equal(new[] { "ShutdownWarningSeconds" }, changed);
        }

        [Theory]
        [InlineData(10, 20, 9, false)]
        [InlineData(10, 20, 10, true)]
        [InlineData(10, 20, 19, true)]
        [InlineData(10, 20, 20, false)]
        [InlineData(18, 2, 17, false)]    // past midnight
        [InlineData(18, 2, 23, true)]
        [InlineData(18, 2, 1, true)]
        [InlineData(18, 2, 2, false)]
        [InlineData(7, 7, 3, true)]       // same start and end: any time
        public void BatteryTestHours(int from, int to, int hour, bool allowed)
        {
            var s = new AppSettings { BatteryTestFromHour = from, BatteryTestToHour = to };
            Assert.Equal(allowed, s.InBatteryTestHours(hour));
        }

        [Fact]
        public void NextBatteryTestTimeMovesIntoTheChosenHours()
        {
            var s = new AppSettings { BatteryTestFromHour = 18, BatteryTestToHour = 23 };
            var day = new DateTime(2026, 12, 16);
            Assert.Equal(day.AddHours(18), s.NextBatteryTestTime(day.AddHours(10)));             // later today
            Assert.Equal(day.AddHours(21.5), s.NextBatteryTestTime(day.AddHours(21.5)));         // already inside
            Assert.Equal(day.AddDays(1).AddHours(18), s.NextBatteryTestTime(day.AddHours(23.2))); // tomorrow
            Assert.Equal("18:00–23:00", s.BatteryTestHoursText());
        }

        [Fact]
        public void BatteryTestHoursAreClamped()
        {
            var s = new AppSettings();
            var changed = s.Apply(new Dictionary<string, object> { ["BatteryTestFromHour"] = "18", ["BatteryTestToHour"] = 30 });
            Assert.Equal(18, s.BatteryTestFromHour);
            Assert.Equal(23, s.BatteryTestToHour);
            Assert.Equal(new[] { "BatteryTestFromHour", "BatteryTestToHour" }, changed);
        }
    }

    public class SettingsStoreTests
    {
        [Fact]
        public void SavesAndReloads()
        {
            using (var dir = new TempDir())
            {
                string path = Path.Combine(dir.Path, "settings.json");
                var store = new SettingsStore(path);
                store.Update(new Dictionary<string, object> { ["ShutdownAfterSeconds"] = 30 });
                Assert.Equal(30, new SettingsStore(path).Current.ShutdownAfterSeconds);
            }
        }

        [Fact]
        public void DoesNotApplyAChangeThatCouldNotBeSaved()
        {
            using (var dir = new TempDir())
            {
                string path = Path.Combine(dir.Path, "settings.json");
                var store = new SettingsStore(path);
                // A folder where the temporary file should go makes the save fail.
                Directory.CreateDirectory(path + ".tmp");
                Assert.ThrowsAny<Exception>(() => store.Update(new Dictionary<string, object> { ["ShutdownAfterSeconds"] = 30 }));
                Assert.Equal(60, store.Current.ShutdownAfterSeconds);
            }
        }

        [Fact]
        public void FallsBackToDefaultsWhenTheFileIsDamaged()
        {
            using (var dir = new TempDir())
            {
                string path = Path.Combine(dir.Path, "settings.json");
                File.WriteAllText(path, "{ not json");
                Assert.True(new SettingsStore(path).Current.ShutdownEnabled);
            }
        }
    }

    public class TransportFactoryTests
    {
        [Fact]
        public void ParsesUsbIdList()
        {
            var ids = TransportFactory.ParseIds("1:0, 0665:5161; bad zz:1");
            Assert.Contains("0001:0000", ids);
            Assert.Contains("0665:5161", ids);
            Assert.Equal(2, ids.Count);
        }

        [Fact]
        public void DefaultsToMegatecChip()
        {
            Assert.Equal(new[] { "0001:0000" }, TransportFactory.ParseIds(""));
        }
    }
}
