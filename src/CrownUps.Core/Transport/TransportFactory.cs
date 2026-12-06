using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CrownUps.Core.Hid;
using CrownUps.Core.Protocol;
using CrownUps.Core.Settings;

namespace CrownUps.Core.Transport
{
    public static class TransportFactory
    {
        /// <summary>
        /// Opens the UPS described by the settings. For USB, every HID device with a listed VID:PID is tried
        /// and the first one that answers a status query is used. Never probes serial ports on its own,
        /// because sending commands to an unknown serial device could disturb it.
        /// </summary>
        public static IUpsTransport Open(AppSettings settings)
        {
            if (string.Equals(settings.Connection, "serial", StringComparison.OrdinalIgnoreCase))
            {
                var serial = new SerialTransport(settings.SerialPort);
                try
                {
                    MegatecParser.ParseStatus(serial.Send(MegatecCommand.Status), 0, 0);
                    return serial;
                }
                catch
                {
                    serial.Dispose();
                    throw;
                }
            }

            var wanted = ParseIds(settings.UsbDeviceIds);
            var candidates = HidEnumerator.List().Where(d => wanted.Contains(d.Id)).ToList();
            if (candidates.Count == 0)
                throw new IOException("UPS not found on USB (looking for " + string.Join(", ", wanted) + "). Check the USB cable.");

            Exception last = null;
            foreach (var dev in candidates)
            {
                UsbHidTransport t = null;
                try
                {
                    t = new UsbHidTransport(dev);
                    MegatecParser.ParseStatus(t.Send(MegatecCommand.Status), 0, 0);
                    return t;
                }
                catch (Exception ex)
                {
                    last = ex;
                    t?.Dispose();
                }
            }
            throw new IOException("A USB device was found but did not answer like a Megatec UPS: " + last?.Message, last);
        }

        public static HashSet<string> ParseIds(string list)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in (list ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = part.Split(':');
                if (p.Length == 2 &&
                    ushort.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort vid) &&
                    ushort.TryParse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort pid))
                {
                    set.Add($"{vid:X4}:{pid:X4}");
                }
            }
            if (set.Count == 0) set.Add("0001:0000");
            return set;
        }
    }
}
