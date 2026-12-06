using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using CrownUps.Core.Hid;
using CrownUps.Core.Protocol;
using Microsoft.Win32.SafeHandles;

namespace CrownUps.Core.Transport
{
    /// <summary>
    /// Megatec over USB for UPSes with a Megatec USB chip (MEC0003 and similar, USB ID 0001:0000).
    /// Each command is a USB string-descriptor request with a fixed index; Windows' built-in HID driver
    /// exposes this through HidD_GetIndexedString, so no extra driver is needed.
    /// </summary>
    public sealed class UsbHidTransport : IUpsTransport
    {
        private readonly HidDeviceInfo _device;
        private SafeFileHandle _handle;

        public UsbHidTransport(HidDeviceInfo device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _handle = HidEnumerator.Open(device.Path);
            if (_handle.IsInvalid)
                throw new IOException($"Cannot open USB device {device.Id} (error {Marshal.GetLastWin32Error()})");
        }

        public string Description => "USB " + _device;

        public HidDeviceInfo Device => _device;

        public string Send(MegatecCommand command)
        {
            if (_handle == null || _handle.IsInvalid || _handle.IsClosed) throw new IOException("USB device is closed");
            int index = MegatecCommands.UsbStringIndex(command);
            char prefix = MegatecCommands.ReplyPrefix(command);
            int lastError = 0;
            bool expectsReply = MegatecCommands.ExpectsReply(command);
            // Action commands (beeper toggle, test) are sent exactly once: a retry could toggle twice.
            int attempts = expectsReply ? 6 : 1;

            for (int attempt = 0; attempt < attempts; attempt++)
            {
                var buffer = new byte[512];
                if (!NativeMethods.HidD_GetIndexedString(_handle, index, buffer, buffer.Length))
                {
                    lastError = Marshal.GetLastWin32Error();
                    // Action commands often return no string even though the UPS executed them.
                    if (!expectsReply && lastError != 1167) return "";
                    // Device unplugged: ERROR_DEVICE_NOT_CONNECTED (1167) or ERROR_GEN_FAILURE (31) - give up quickly.
                    if (lastError == 1167) break;
                    Thread.Sleep(60);
                    continue;
                }

                string reply = HidEnumerator.DecodeString(buffer).TrimEnd('\r');
                if (!expectsReply) return reply;
                if (reply.Length == 0 || reply.StartsWith("UPS No Ack", StringComparison.OrdinalIgnoreCase))
                {
                    Thread.Sleep(60);
                    continue;
                }
                // The chip puts its own byte first; replace it with the protocol prefix (as NUT does).
                return prefix + reply.Substring(1);
            }

            throw new IOException($"No reply from UPS to {MegatecCommands.Text(command)} over USB (error {lastError})");
        }

        public void Dispose()
        {
            _handle?.Dispose();
            _handle = null;
        }
    }
}
