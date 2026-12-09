using System;
using System.Collections.Generic;
using System.IO;
using CrownUps.Core.Protocol;
using CrownUps.Core.Transport;

namespace CrownUps.Tests
{
    /// <summary>A temporary folder deleted at the end of the test.</summary>
    internal sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CrownUpsTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }

    /// <summary>A pretend UPS: returns whatever status reply the test sets, and records commands.</summary>
    internal sealed class FakeUps : IUpsTransport
    {
        public const string Mains = "(242.0 000.0 244.0 018 50.1 27.4 29.0 00001000";
        public const string OnBattery = "(000.0 000.0 230.0 040 50.0 25.6 29.0 10001000";
        public const string BatteryTest = "(242.0 000.0 244.0 040 50.1 25.6 29.0 10001100";
        public const string TestOnMains = "(242.0 000.0 244.0 018 50.1 27.4 29.0 00001100";

        public string Status { get; set; } = Mains;
        public List<MegatecCommand> Sent { get; } = new List<MegatecCommand>();

        public string Description => "Fake UPS";

        public string Send(MegatecCommand command)
        {
            switch (command)
            {
                case MegatecCommand.Status: return Status;
                case MegatecCommand.Rating: return "#   .   .  24.00   . ";
                case MegatecCommand.Info: return "#" + new string(' ', 27) + "V3.8";
                default: Sent.Add(command); return "";
            }
        }

        public void Dispose() { }
    }
}
