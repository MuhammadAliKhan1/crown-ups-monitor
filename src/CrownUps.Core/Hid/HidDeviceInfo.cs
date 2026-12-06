using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CrownUps.Core.Hid
{
    /// <summary>A HID device interface found on this PC.</summary>
    public sealed class HidDeviceInfo
    {
        public string Path { get; set; }
        public ushort VendorId { get; set; }
        public ushort ProductId { get; set; }
        public string Manufacturer { get; set; }
        public string Product { get; set; }

        public string Id => $"{VendorId:X4}:{ProductId:X4}";

        public override string ToString() => string.IsNullOrEmpty(Product) ? Id : $"{Id} ({Product})";
    }

    public static class HidEnumerator
    {
        /// <summary>Lists every present HID interface with its vendor/product IDs.</summary>
        public static List<HidDeviceInfo> List()
        {
            var result = new List<HidDeviceInfo>();
            NativeMethods.HidD_GetHidGuid(out Guid hidGuid);
            IntPtr set = NativeMethods.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;

            try
            {
                var data = new NativeMethods.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<NativeMethods.SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; NativeMethods.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data); i++)
                {
                    string path = GetDevicePath(set, ref data);
                    if (path == null) continue;
                    var info = Describe(path);
                    if (info != null) result.Add(info);
                }
            }
            finally
            {
                NativeMethods.SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        private static string GetDevicePath(IntPtr set, ref NativeMethods.SP_DEVICE_INTERFACE_DATA data)
        {
            NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
            if (size <= 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                // SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize is 8 on 64-bit Windows, 6 on 32-bit.
                Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, size, out _, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(IntPtr.Add(buffer, 4));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static HidDeviceInfo Describe(string path)
        {
            using (SafeFileHandle h = Open(path))
            {
                if (h.IsInvalid) return null;
                var attr = new NativeMethods.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<NativeMethods.HIDD_ATTRIBUTES>() };
                if (!NativeMethods.HidD_GetAttributes(h, ref attr)) return null;
                var buf = new byte[256];
                string product = NativeMethods.HidD_GetProductString(h, buf, buf.Length) ? DecodeString(buf) : null;
                buf = new byte[256];
                string mfr = NativeMethods.HidD_GetManufacturerString(h, buf, buf.Length) ? DecodeString(buf) : null;
                return new HidDeviceInfo { Path = path, VendorId = attr.VendorID, ProductId = attr.ProductID, Product = product, Manufacturer = mfr };
            }
        }

        /// <summary>Opens a HID device for queries only (no read/write access needed for string descriptors).</summary>
        internal static SafeFileHandle Open(string path) =>
            NativeMethods.CreateFile(path, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE, IntPtr.Zero,
                NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);

        internal static string DecodeString(byte[] buffer)
        {
            string s = Encoding.Unicode.GetString(buffer);
            int end = s.IndexOf('\0');
            return (end >= 0 ? s.Substring(0, end) : s).Trim();
        }
    }
}
