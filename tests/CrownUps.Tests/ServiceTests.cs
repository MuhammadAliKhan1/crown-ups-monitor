using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;
using CrownUps.Service;
using Xunit;

namespace CrownUps.Tests
{
    /// <summary>An engine wired to a pretend UPS, a pretend shutdown.exe and a clock the test controls.</summary>
    internal sealed class EngineHarness : IDisposable
    {
        private readonly TempDir _dir;
        private readonly bool _ownsDir;
        private readonly Dictionary<string, object> _settingsValues;
        public FakeUps Ups { get; } = new FakeUps();
        public DateTime Now { get; set; } = new DateTime(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);
        private TimeSpan _clockChange;
        /// <summary>Someone (or a time sync) changes the Windows clock; no real time passes.</summary>
        public void ChangeWindowsClock(TimeSpan by) { Now += by; _clockChange += by; }
        /// <summary>Every shutdown.exe call, with its arguments.</summary>
        public List<string> Calls { get; } = new List<string>();
        /// <summary>Exit code shutdown.exe returns for given arguments (0 = accepted).</summary>
        public Func<string, int> ExitCode { get; set; } = args => 0;
        public SettingsStore Settings { get; }
        public EventStore Events { get; }
        public Engine Engine { get; }

        public EngineHarness(Dictionary<string, object> settings = null) : this(settings, null) { }

        private EngineHarness(Dictionary<string, object> settings, TempDir dir)
        {
            _dir = dir ?? new TempDir();
            _ownsDir = dir == null;
            _settingsValues = settings;
            Settings = new SettingsStore(Path.Combine(_dir.Path, "settings.json"));
            var values = new Dictionary<string, object> { ["BatteryAutoTestDays"] = 0, ["ShutdownAfterSeconds"] = 30, ["ShutdownWarningSeconds"] = 10 };
            if (settings != null) foreach (var kv in settings) values[kv.Key] = kv.Value;
            Settings.Update(values);
            Events = new EventStore(Path.Combine(_dir.Path, "logs", "events.log"));
            var history = new HistoryStore(Path.Combine(_dir.Path, "history"));
            var battery = new BatteryHealth(Path.Combine(_dir.Path, "battery.json"), Events, () => Now);
            Engine = new Engine(Settings, Events, history, battery, false,
                s => Ups.Unplugged ? throw new IOException("UPS not found") : Ups,
                args => { Calls.Add(args); return ExitCode(args); }, () => Now, () => Now - _clockChange);
        }

        public void Tick() => Engine.Tick(Settings.Current);

        /// <summary>Lets time pass, polling every 2 seconds like the service.</summary>
        public void Advance(int seconds)
        {
            for (int t = 0; t < seconds; t += 2)
            {
                Now = Now.AddSeconds(2);
                Tick();
            }
        }

        /// <summary>Connects on mains, then the power goes out.</summary>
        public void StartPowerCut()
        {
            Tick();
            Ups.Status = FakeUps.OnBattery;
            Tick();
        }

        public List<UpsEvent> AllEvents => Events.Since(0, 1000);
        public int Count(string kind) => AllEvents.Count(e => e.Kind == kind);
        public int CallsStartingWith(string prefix) => Calls.Count(c => c.StartsWith(prefix, StringComparison.Ordinal));

        /// <summary>The service starting again over the same data, for example after Windows was shut down and started again.</summary>
        public EngineHarness Restart(DateTime nowUtc) => new EngineHarness(_settingsValues, _dir) { Now = nowUtc };

        public BatteryState SavedBattery() => CrownUps.Core.Util.Json.Deserialize<BatteryState>(File.ReadAllText(Path.Combine(_dir.Path, "battery.json")));

        public void Dispose() { if (_ownsDir) _dir.Dispose(); }
    }

    public class PowerCutAcrossShutdownTests
    {
        // Real case, 2026-12-16: the app shut Windows down 30 s into a power cut; the UPS later ran flat, and the power was
        // back when the PC was started again 40 minutes later. 1.2.4 never recorded the end of that power cut.
        private static readonly Dictionary<string, object> Settings = new Dictionary<string, object> { ["ShutdownAfterSeconds"] = 15, ["BatteryAutoTestDays"] = 30 };

        [Fact]
        public void PowerThatCameBackWhileWindowsWasOffIsRecorded()
        {
            using (var h = new EngineHarness(Settings))
            {
                h.StartPowerCut();
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));
                var saved = h.SavedBattery();
                Assert.InRange(saved.OnBatterySeconds, 28, 34);   // saved during the cut, not lost when Windows shuts down
                Assert.True(saved.OutageSince > 0);

                using (var after = h.Restart(h.Now.AddMinutes(40)))   // Windows off; the UPS is back on mains when the PC starts
                {
                    after.Tick();
                    var restored = after.AllEvents.Last(e => e.Kind == "power_restored");
                    Assert.Equal("Power restored while Windows was off", restored.Title);
                    var battery = after.SavedBattery();
                    Assert.Equal(0, battery.OutageSince);
                    Assert.Equal(1, battery.OutageCount);
                    Assert.Equal(after.Now, DateTimeOffset.FromUnixTimeMilliseconds(battery.LastOutageEnd).UtcDateTime, TimeSpan.FromSeconds(1));

                    // The automatic test waits for the battery to recharge: 24 hours after the power came back.
                    var due = after.Engine.Battery.AutoTestDueUtc(after.Settings.Current, out string reason);
                    Assert.Equal(after.Now.AddHours(24), due, TimeSpan.FromSeconds(1));
                    Assert.StartsWith("24 hours after the last power cut", reason);

                    after.Advance(60);   // only once
                    Assert.Equal(1, after.AllEvents.Count(e => e.Title == "Power restored while Windows was off"));
                }
            }
        }

        [Fact]
        public void StillOnBatteryAfterARestartIsTheSamePowerCut()
        {
            using (var h = new EngineHarness(Settings))
            {
                h.StartPowerCut();
                h.Advance(30);
                using (var after = h.Restart(h.Now.AddMinutes(2)))   // started again during the same power cut
                {
                    after.Ups.Status = FakeUps.OnBattery;
                    after.Tick();
                    Assert.Contains(after.AllEvents, e => e.Kind == "power_cut" && e.Message.Contains("is still going on"));
                    after.Advance(20);
                    Assert.Equal(1, after.CallsStartingWith("/s "));   // protected again
                    Assert.Equal(1, after.SavedBattery().OutageCount);  // not counted twice
                    Assert.DoesNotContain(after.AllEvents, e => e.Kind == "power_restored");

                    after.Ups.Status = FakeUps.Mains;
                    after.Advance(4);
                    Assert.Equal(0, after.SavedBattery().OutageSince);
                    Assert.Contains(after.AllEvents, e => e.Title == "Power restored");
                }
            }
        }

        [Fact]
        public void AStartWithoutAnEarlierPowerCutLogsNothingExtra()
        {
            using (var h = new EngineHarness(Settings))
            {
                h.Advance(10);
                using (var after = h.Restart(h.Now.AddMinutes(5)))
                {
                    after.Tick();
                    Assert.DoesNotContain(after.AllEvents, e => e.Kind == "power_restored");
                }
            }
        }
    }

    public class ShutdownTests
    {
        [Fact]
        public void ShutsDownAfterTheConfiguredTimeOnBattery()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                Assert.Equal(1, h.Count("power_cut"));
                h.Advance(28);
                Assert.Empty(h.Calls);
                h.Advance(2);
                Assert.Single(h.Calls);
                Assert.StartsWith("/s /f /t 10 ", h.Calls[0]);
                Assert.Equal(1, h.Count("shutdown"));
            }
        }

        [Fact]
        public void CancelsTheShutdownWhenPowerReturns()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(30);
                h.Ups.Status = FakeUps.Mains;
                h.Tick();
                Assert.Equal("/a", h.Calls.Last());
                Assert.Equal(1, h.Count("shutdown_cancelled"));
                Assert.Equal(1, h.Count("power_restored"));
            }
        }

        [Fact]
        public void DoesNothingWhenPowerReturnsInTime()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(20);
                h.Ups.Status = FakeUps.Mains;
                h.Advance(60);
                Assert.Empty(h.Calls);
                Assert.Equal(1, h.Count("power_restored"));
            }
        }

        [Fact]
        public void TriesAgainWhenShutdownFails()
        {
            using (var h = new EngineHarness())
            {
                h.ExitCode = args => 5;
                h.StartPowerCut();
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));
                Assert.Equal(1, h.Count("shutdown_failed"));

                h.Advance(28);
                Assert.Equal(1, h.CallsStartingWith("/s "));
                h.Advance(2);
                Assert.Equal(2, h.CallsStartingWith("/s "));
                Assert.Equal(1, h.Count("shutdown_failed"));   // no flood of events

                h.ExitCode = args => 0;
                h.Advance(30);
                Assert.Equal(3, h.CallsStartingWith("/s "));
                h.Advance(60);
                Assert.Equal(3, h.CallsStartingWith("/s "));   // accepted: Windows gets time to shut down
            }
        }

        [Fact]
        public void ReplacesAShutdownThatWasAlreadyScheduled()
        {
            using (var h = new EngineHarness())
            {
                int shutdowns = 0;
                h.ExitCode = args => args.StartsWith("/s ") && shutdowns++ == 0 ? Engine.ErrorShutdownIsScheduled : 0;
                h.StartPowerCut();
                h.Advance(30);
                Assert.Equal(3, h.Calls.Count);
                Assert.StartsWith("/s ", h.Calls[0]);
                Assert.Equal("/a", h.Calls[1]);
                Assert.StartsWith("/s ", h.Calls[2]);
                Assert.Equal(0, h.Count("shutdown_failed"));
            }
        }

        [Fact]
        public void HibernatesAfterTheWarning()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAction"] = "hibernate" }))
            {
                h.StartPowerCut();
                h.Advance(30);
                Assert.Empty(h.Calls);
                h.Advance(10);
                Assert.Equal(new[] { "/h" }, h.Calls);
            }
        }

        [Fact]
        public void ShutsDownInsteadWhenHibernateFails()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAction"] = "hibernate" }))
            {
                h.ExitCode = args => args == "/h" ? 50 : 0;   // 50 = not supported (hibernation turned off)
                h.StartPowerCut();
                h.Advance(40);
                Assert.Equal(2, h.Calls.Count);
                Assert.Equal("/h", h.Calls[0]);
                Assert.StartsWith("/s /f /t 0 ", h.Calls[1]);
                Assert.Contains(h.AllEvents, e => e.Title.StartsWith("Hibernate failed"));
                h.Advance(50);
                Assert.Equal(2, h.Calls.Count);   // accepted: Windows gets time to shut down
            }
        }

        [Fact]
        public void ShutsDownAgainWhenWokenUpDuringThePowerCut()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAction"] = "hibernate" }))
            {
                h.StartPowerCut();
                h.Advance(40);
                Assert.Equal(1, h.CallsStartingWith("/h"));

                h.Now = h.Now.AddHours(1);   // hibernated; someone switches the PC on while the power is still out
                h.Tick();
                Assert.Contains(h.AllEvents, e => e.Title == "Windows woke up during the power cut");
                h.Advance(28);
                Assert.Equal(1, h.CallsStartingWith("/h"));   // the countdown starts again from the wake-up
                h.Advance(12);
                Assert.Equal(2, h.CallsStartingWith("/h"));
            }
        }

        [Fact]
        public void WakingUpAfterPowerReturnedNeedsNoCancel()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAction"] = "hibernate" }))
            {
                h.StartPowerCut();
                h.Advance(40);
                h.Now = h.Now.AddHours(1);
                h.Ups.Status = FakeUps.Mains;
                h.Tick();
                Assert.Equal(new[] { "/h" }, h.Calls);
                Assert.Equal(1, h.Count("power_restored"));
                Assert.Equal(0, h.Count("shutdown_cancelled"));
            }
        }

        [Theory]
        [InlineData(-20)]
        [InlineData(20)]
        public void ChangingTheWindowsClockDoesNotMoveTheShutdown(int minutes)
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(10);
                h.ChangeWindowsClock(TimeSpan.FromMinutes(minutes));

                h.Tick();
                var status = h.Engine.GetStatus();
                var shutdown = (Dictionary<string, object>)status["shutdown"];
                Assert.Equal(20000, (long)shutdown["dueAt"] - (long)status["serverTime"]);   // the dashboard still counts down right

                h.Advance(18);
                Assert.Equal(0, h.CallsStartingWith("/s "));
                h.Advance(2);
                Assert.Equal(1, h.CallsStartingWith("/s "));
                Assert.DoesNotContain(h.AllEvents, e => e.Title == "Windows woke up during the power cut");
            }
        }

        [Fact]
        public void ReconnectsAndCatchesAPowerCutAfterTheWindowsClockWentBack()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Unplugged = true;
                h.Advance(20);
                Assert.Equal(1, h.Count("comm_lost"));

                h.ChangeWindowsClock(TimeSpan.FromHours(-1));
                h.Ups.Unplugged = false;
                h.Ups.Status = FakeUps.OnBattery;
                h.Advance(6);   // it tries every 5 seconds
                Assert.Equal(1, h.Count("comm_restored"));
                Assert.Equal(1, h.Count("power_cut"));
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));
            }
        }

        [Fact]
        public void ShutsDownAgainWhenWindowsStaysOn()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));   // accepted, but cancelled with "shutdown /a"

                h.Advance(10 + Engine.ShutdownOverdueSeconds - 2);
                Assert.Equal(1, h.CallsStartingWith("/s "));
                h.Advance(2);
                Assert.Equal(2, h.CallsStartingWith("/s "));
                Assert.Contains(h.AllEvents, e => e.Kind == "shutdown_failed" && e.Title == "Windows did not shut down");

                h.Advance(10 + Engine.ShutdownOverdueSeconds);
                Assert.Equal(3, h.CallsStartingWith("/s "));
                Assert.Equal(1, h.Count("shutdown_failed"));   // no flood of events
                Assert.Equal(1, h.Count("shutdown"));

                h.Ups.Status = FakeUps.Mains;
                h.Tick();
                Assert.Equal("/a", h.Calls.Last());
                h.Advance(300);
                Assert.Equal(3, h.CallsStartingWith("/s "));
            }
        }

        [Fact]
        public void ShutsDownInsteadWhenWindowsAcceptsHibernateButStaysOn()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAction"] = "hibernate" }))
            {
                h.StartPowerCut();
                h.Advance(40);
                Assert.Equal(new[] { "/h" }, h.Calls);
                h.Advance(Engine.ShutdownOverdueSeconds);
                Assert.Equal(2, h.Calls.Count);
                Assert.StartsWith("/s /f /t 10 ", h.Calls[1]);
                Assert.Contains(h.AllEvents, e => e.Title == "Windows did not hibernate");
            }
        }

        [Fact]
        public void DoesNotAskAgainWhenAutomaticShutdownIsTurnedOff()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(30);
                h.Settings.Update(new Dictionary<string, object> { ["ShutdownEnabled"] = false });
                h.Advance(300);
                Assert.Equal(1, h.CallsStartingWith("/s "));
            }
        }

        [Fact]
        public void KeepsCountingWhenTheUsbLinkDiesDuringAPowerCut()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Ups.Status = "garbage";
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));
            }
        }
    }

    public class BatteryTestDetectionTests
    {
        [Fact]
        public void TestStartedOnTheUpsIsNotAPowerCut()
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["ShutdownAfterSeconds"] = 5 }))
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(12);
                h.Ups.Status = FakeUps.Mains;
                h.Advance(30);
                Assert.Equal(0, h.Count("power_cut"));
                Assert.Empty(h.Calls);
                Assert.Contains(h.AllEvents, e => e.Title == "Battery test started on the UPS");
            }
        }

        [Fact]
        public void AutomaticTestWaitsForTenMinutesOfChargingReadings()
        {
            // 1.2.2 started the automatic test one second after the PC started.
            using (var h = new EngineHarness(new Dictionary<string, object> { ["BatteryAutoTestDays"] = 30 }))
            {
                h.Now = new DateTime(2026, 12, 12, 14, 43, 0, DateTimeKind.Local).ToUniversalTime();   // daytime, test due
                h.Tick();
                h.Advance(9 * 60);
                Assert.DoesNotContain(MegatecCommand.TestQuick, h.Ups.Sent);
                h.Advance(2 * 60);
                Assert.Single(h.Ups.Sent, MegatecCommand.TestQuick);
                Assert.Contains(h.AllEvents, e => e.Title.StartsWith("Automatic battery test started", StringComparison.Ordinal));
            }
        }

        [Theory]
        [InlineData(10, 20, false)]   // default hours: not in the evening
        [InlineData(18, 23, true)]    // the owner's PC is on in the evening
        public void AutomaticTestRunsOnlyDuringTheChosenHours(int from, int to, bool runs)
        {
            using (var h = new EngineHarness(new Dictionary<string, object> { ["BatteryAutoTestDays"] = 30, ["BatteryTestFromHour"] = from, ["BatteryTestToHour"] = to }))
            {
                h.Now = new DateTime(2026, 12, 16, 21, 0, 0, DateTimeKind.Local).ToUniversalTime();
                h.Tick();
                h.Advance(11 * 60);
                Assert.Equal(runs, h.Ups.Sent.Contains(MegatecCommand.TestQuick));
            }
        }

        [Fact]
        public void TestStartedFromTheDashboardIsNotReportedTwice()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Engine.ExecuteCommand("test.quick");
                Assert.Contains(MegatecCommand.TestQuick, h.Ups.Sent);
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(12);
                Assert.Equal(0, h.Count("power_cut"));
                Assert.DoesNotContain(h.AllEvents, e => e.Title == "Battery test started on the UPS");
            }
        }

        [Fact]
        public void TheEndOfATestIsNotAPowerCut()
        {
            // Real readings, 2026-12-10 03:36: OB CAL ... OB (242 V in) ... OL.
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(10);
                h.Ups.Status = FakeUps.TestTail;
                h.Advance(4);
                h.Ups.Status = FakeUps.Mains;
                h.Advance(10);
                Assert.Equal(0, h.Count("power_cut"));
                Assert.Equal(0, h.Count("power_restored"));
            }
        }

        [Fact]
        public void ARealPowerCutRightAfterATestIsCaughtAtOnce()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(10);
                h.Ups.Status = FakeUps.OnBattery;   // 0 V in
                h.Advance(2);
                Assert.Equal(1, h.Count("power_cut"));
            }
        }

        [Fact]
        public void ABrownoutRightAfterATestIsCaughtAtOnce()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(10);
                h.Ups.Status = FakeUps.Brownout;    // 150 V in: well below the 242 V before the test
                h.Advance(2);
                Assert.Equal(1, h.Count("power_cut"));
            }
        }

        [Fact]
        public void OnBatteryWithMainsLongAfterATestIsAPowerCut()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(10);
                h.Ups.Status = FakeUps.Mains;
                h.Advance(30);
                h.Ups.Status = FakeUps.TestTail;    // the UPS left mains for another reason
                h.Advance(2);
                Assert.Equal(1, h.Count("power_cut"));
            }
        }

        [Fact]
        public void AStuckTestBitCannotHideAPowerCut()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(58);
                Assert.Equal(0, h.Count("power_cut"));
                h.Advance(4);
                Assert.Equal(1, h.Count("power_cut"));
                h.Advance(30);
                Assert.Equal(1, h.CallsStartingWith("/s "));
            }
        }

        [Fact]
        public void TestBitDuringAPowerCutDoesNotEndIt()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                h.Advance(4);
                h.Ups.Status = FakeUps.BatteryTest;
                h.Advance(26);
                Assert.Equal(0, h.Count("power_restored"));
                Assert.Equal(1, h.CallsStartingWith("/s "));
            }
        }

        [Fact]
        public void QuickTestIsRefusedDuringAPowerCut()
        {
            using (var h = new EngineHarness())
            {
                h.StartPowerCut();
                Assert.Throws<InvalidOperationException>(() => h.Engine.ExecuteCommand("test.quick"));
                Assert.Empty(h.Ups.Sent);
            }
        }

        [Fact]
        public void UnknownCommandsAreRejected()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                Assert.Throws<ArgumentException>(() => h.Engine.ExecuteCommand("shutdown.ups"));
                Assert.Empty(h.Ups.Sent);
            }
        }
    }

    public class EventStoreTests
    {
        private static string LogPath(TempDir d) => Path.Combine(d.Path, "logs", "events.log");

        [Fact]
        public void IdsContinueAfterARestart()
        {
            using (var d = new TempDir())
            {
                var store = new EventStore(LogPath(d));
                for (int i = 0; i < 3; i++) store.Add("service", "info", "e" + i, "");
                var reopened = new EventStore(LogPath(d));
                Assert.Equal(3, reopened.LastId);
                Assert.Equal(4, reopened.Add("service", "info", "next", "").Id);
            }
        }

        [Fact]
        public void IdsKeepGrowingWhenTheLogIsLongerThanWhatIsLoaded()
        {
            using (var d = new TempDir())
            {
                var store = new EventStore(LogPath(d));
                for (int i = 0; i < 350; i++) store.Add("service", "info", "e" + i, "");
                var reopened = new EventStore(LogPath(d));
                Assert.Equal(350, reopened.LastId);
                Assert.Equal(351, reopened.Add("service", "info", "next", "").Id);
            }
        }

        [Fact]
        public void NumbersLinesFromOlderVersions()
        {
            using (var d = new TempDir())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath(d)));
                File.WriteAllLines(LogPath(d), new[]
                {
                    "2026-12-07 10:00:00\t1765101600000\tpower_cut\twarning\tPower cut\tmsg",
                    "2026-12-07 10:01:00\t1765101660000\tpower_restored\tgood\tPower restored\tmsg"
                });
                var store = new EventStore(LogPath(d));
                Assert.Equal(2, store.LastId);
                Assert.Equal(3, store.Add("service", "info", "new", "").Id);
                Assert.Equal(3, new EventStore(LogPath(d)).LastId);
            }
        }

        [Fact]
        public void RotatesALargeLogAndKeepsIds()
        {
            using (var d = new TempDir())
            {
                var store = new EventStore(LogPath(d));
                string big = new string('x', 20000);
                int count = (int)(EventStore.RotateBytes / big.Length) + 5;
                for (int i = 0; i < count; i++) store.Add("service", "info", "e" + i, big);
                Assert.True(File.Exists(LogPath(d) + ".1"));
                Assert.True(new FileInfo(LogPath(d)).Length < EventStore.RotateBytes);
                Assert.Equal(count, new EventStore(LogPath(d)).LastId);
            }
        }

        [Fact]
        public void SinceReturnsTheNewestEventsOldestFirst()
        {
            using (var d = new TempDir())
            {
                var store = new EventStore(LogPath(d));
                for (int i = 1; i <= 10; i++) store.Add("service", "info", "e" + i, "");
                var list = store.Since(5, 3);
                Assert.Equal(new long[] { 8, 9, 10 }, list.Select(e => e.Id).ToArray());
            }
        }
    }
}
