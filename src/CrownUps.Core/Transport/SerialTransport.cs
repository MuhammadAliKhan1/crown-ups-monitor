using System;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using CrownUps.Core.Protocol;

namespace CrownUps.Core.Transport
{
    /// <summary>Megatec over RS-232: 2400 baud, 8N1, commands end with CR, replies end with CR.</summary>
    public sealed class SerialTransport : IUpsTransport
    {
        private readonly SerialPort _port;

        public SerialTransport(string portName)
        {
            if (string.IsNullOrWhiteSpace(portName)) throw new ArgumentException("No serial port selected");
            _port = new SerialPort(portName, 2400, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 1500,
                WriteTimeout = 1500,
                Encoding = Encoding.ASCII,
                NewLine = "\r",
                // Megatec cables take power from DTR; RTS must stay low.
                DtrEnable = true,
                RtsEnable = false
            };
            _port.Open();
        }

        public string Description => "Serial " + _port.PortName;

        public string Send(MegatecCommand command)
        {
            try
            {
                _port.DiscardInBuffer();
                _port.Write(MegatecCommands.Text(command) + "\r");
                if (!MegatecCommands.ExpectsReply(command))
                {
                    Thread.Sleep(200);
                    return "";
                }
                string reply = _port.ReadLine().Trim('\r', '\n', '\0');
                char prefix = MegatecCommands.ReplyPrefix(command);
                if (reply.Length == 0 || reply[0] != prefix) throw new IOException("Unexpected reply: " + reply);
                return reply;
            }
            catch (TimeoutException)
            {
                throw new IOException($"No reply from UPS on {_port.PortName}");
            }
            catch (InvalidOperationException ex)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        public void Dispose()
        {
            try { if (_port.IsOpen) _port.Close(); } catch { }
            _port.Dispose();
        }
    }
}
