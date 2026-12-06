using System;
using CrownUps.Core.Protocol;

namespace CrownUps.Core.Transport
{
    /// <summary>A connection to a Megatec-protocol UPS (USB or serial).</summary>
    public interface IUpsTransport : IDisposable
    {
        /// <summary>Human-readable description, e.g. "USB 0001:0000 (MEC0003)" or "Serial COM3".</summary>
        string Description { get; }

        /// <summary>
        /// Sends a command. Returns the reply text (without trailing CR) for commands that have one,
        /// or an empty string for action commands. Throws <see cref="System.IO.IOException"/> when the UPS cannot be reached.
        /// </summary>
        string Send(MegatecCommand command);
    }
}
