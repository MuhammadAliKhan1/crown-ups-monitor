using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using CrownUps.Core.Control;
using CrownUps.Core.Protocol;
using CrownUps.Core.Util;
using CrownUps.Service;
using Xunit;

namespace CrownUps.Tests
{
    public class ControlHandlerTests
    {
        private static readonly Caller Admin = new Caller { Name = @"PC\admin", IsAdmin = true };
        private static readonly Caller User = new Caller { Name = @"PC\guest", IsAdmin = false };

        private static IDictionary<string, object> Settings(params (string key, object value)[] values) =>
            new Dictionary<string, object> { ["op"] = "settings", ["values"] = values.ToDictionary(v => v.key, v => v.value) };

        private static IDictionary<string, object> Command(string name) =>
            new Dictionary<string, object> { ["op"] = "command", ["command"] = name };

        private static IDictionary<string, object> Reply(object o) => (IDictionary<string, object>)o;

        [Fact]
        public void RefusesSettingsWithoutApproval()
        {
            using (var h = new EngineHarness())
            {
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                var reply = Reply(handler.Handle(Settings(("ShutdownEnabled", false)), User));
                Assert.False((bool)reply["ok"]);
                Assert.True((bool)reply["denied"]);
                Assert.True(h.Settings.Current.ShutdownEnabled);
                Assert.Contains(h.AllEvents, e => e.Kind == "security" && e.Message.Contains(@"PC\guest"));
            }
        }

        [Fact]
        public void RefusesCommandsWithoutApproval()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                foreach (string cmd in new[] { "beeper.toggle", "test.quick", "test.cancel" })
                    Assert.False((bool)Reply(handler.Handle(Command(cmd), User))["ok"]);
                Assert.Empty(h.Ups.Sent);
            }
        }

        [Fact]
        public void RefusesAnUnidentifiedCaller()
        {
            using (var h = new EngineHarness())
            {
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                Assert.False((bool)Reply(handler.Handle(Settings(("ShutdownEnabled", false)), new Caller()))["ok"]);
                Assert.False((bool)Reply(handler.Handle(Settings(("ShutdownEnabled", false)), null))["ok"]);
                Assert.True(h.Settings.Current.ShutdownEnabled);
            }
        }

        [Fact]
        public void RefusalsDoNotFloodTheEventList()
        {
            using (var h = new EngineHarness())
            {
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                for (int i = 0; i < 20; i++) handler.Handle(Settings(("ShutdownEnabled", false)), User);
                Assert.Equal(1, h.Count("security"));
            }
        }

        [Fact]
        public void AppliesApprovedSettingsAndRecordsWhoChangedWhat()
        {
            using (var h = new EngineHarness())
            {
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                var reply = Reply(handler.Handle(Settings(("ShutdownAfterSeconds", 45), ("ShutdownEnabled", true)), Admin));
                Assert.True((bool)reply["ok"]);
                Assert.Equal(new[] { "ShutdownAfterSeconds" }, (List<string>)reply["changed"]);
                Assert.Equal(45, h.Settings.Current.ShutdownAfterSeconds);
                var e = h.AllEvents.Single(x => x.Kind == "settings");
                Assert.Equal(@"Settings changed by PC\admin", e.Title);
                Assert.Equal("ShutdownAfterSeconds 30 → 45", e.Message);
            }
        }

        [Fact]
        public void RunsApprovedCommandsAndRecordsWho()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                Assert.True((bool)Reply(handler.Handle(Command("beeper.toggle"), Admin))["ok"]);
                Assert.Equal(new[] { MegatecCommand.BeeperToggle }, h.Ups.Sent);
                Assert.Contains(h.AllEvents, e => e.Kind == "command" && e.Message.Contains(@"PC\admin"));
            }
        }

        [Fact]
        public void RejectsCommandsOutsideTheAllowList()
        {
            using (var h = new EngineHarness())
            {
                h.Tick();
                var handler = new ControlHandler(h.Engine, h.Settings, h.Events);
                Assert.False((bool)Reply(handler.Handle(Command("shutdown.ups"), Admin))["ok"]);
                Assert.False((bool)Reply(handler.Handle(new Dictionary<string, object> { ["op"] = "format" }, Admin))["ok"]);
                Assert.Empty(h.Ups.Sent);
            }
        }
    }

    /// <summary>The real named pipe, with Windows identifying the caller (this test process).</summary>
    public class ControlPipeTests
    {
        private static int TestPort() => 50000 + new Random().Next(10000);

        [Fact]
        public void WindowsIdentifiesTheCallerAndOnlyAnApprovedAdministratorMayChangeSettings()
        {
            using (var h = new EngineHarness())
            {
                int port = TestPort();
                using (var server = new ControlServer(ControlChannel.PipeName(port), new ControlHandler(h.Engine, h.Settings, h.Events)))
                {
                    server.Start();
                    string json = ControlChannel.Send(port, "{\"op\":\"settings\",\"values\":{\"ShutdownAfterSeconds\":45}}", devRun: true);
                    var reply = (IDictionary<string, object>)Json.Deserialize(json);

                    string me;
                    using (var id = WindowsIdentity.GetCurrent()) me = id.Name;
                    if (ControlChannel.IsElevated())
                    {
                        Assert.True((bool)reply["ok"]);
                        Assert.Equal(45, h.Settings.Current.ShutdownAfterSeconds);
                        Assert.Contains(h.AllEvents, e => e.Title == "Settings changed by " + me);
                    }
                    else
                    {
                        Assert.False((bool)reply["ok"]);
                        Assert.True((bool)reply["denied"]);
                        Assert.Equal(30, h.Settings.Current.ShutdownAfterSeconds);
                        Assert.Contains(h.AllEvents, e => e.Kind == "security" && e.Message.StartsWith(me + " tried"));
                    }
                }
            }
        }

        [Fact]
        public void DoesNotSendToAPipeThatTheServiceDoesNotOwn()
        {
            // A pipe made by this (non-elevated) process is owned by this user, like one made by a program trying to
            // impersonate the service. Elevated test runs create pipes owned by Administrators, so the check can't be shown there.
            if (ControlChannel.IsElevated()) return;
            int port = TestPort();
            using (var fake = new NamedPipeServerStream(ControlChannel.PipeName(port), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                fake.BeginWaitForConnection(null, null);
                // The check happens before anything is written, so the impersonator never sees the request.
                var ex = Assert.Throws<IOException>(() => ControlChannel.Send(port, "{\"op\":\"settings\",\"values\":{}}", devRun: false));
                Assert.Contains("does not belong", ex.Message);
            }
        }
    }
}
