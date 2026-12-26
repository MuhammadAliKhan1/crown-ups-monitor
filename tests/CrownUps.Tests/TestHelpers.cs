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
        /// <summary>Seen on the real UPS right after a test: test bit already cleared, on-battery bit not yet, mains still present.</summary>
        public const string TestTail = "(242.0 000.0 230.0 039 49.8 24.6 29.0 10001000";
        /// <summary>Mains too low: the UPS switches to battery although some voltage is still there.</summary>
        public const string Brownout = "(150.0 000.0 230.0 040 50.0 25.6 29.0 10001000";

        public string Status { get; set; } = Mains;
        /// <summary>The USB cable is out: no replies, and the device cannot be opened.</summary>
        public bool Unplugged { get; set; }
        public List<MegatecCommand> Sent { get; } = new List<MegatecCommand>();

        public string Description => "Fake UPS";

        public string Send(MegatecCommand command)
        {
            if (Unplugged) throw new IOException("No reply from UPS");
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
