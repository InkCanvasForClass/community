using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Ink_Canvas.Ink
{
    public sealed record EdidSize(int WidthMm, int HeightMm);

    /// <summary>Reads physical display dimensions from present monitor EDID entries.</summary>
    internal static class EdidReader
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(
            ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(
            IntPtr deviceInfoSet, uint index, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiOpenDevRegKey(
            IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            uint scope, uint hwProfile, uint keyType, uint samDesired);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int RegCloseKey(IntPtr hKey);

        private const int DIGCF_PRESENT = 0x02;
        private const uint DICS_FLAG_GLOBAL = 0x01;
        private const uint DIREG_DEV = 0x01;
        private const uint KEY_READ = 0x20019;
        private static readonly IntPtr InvalidHandle = new(-1);
        private static readonly Guid GuidClassMonitor =
            new(0x4d36e96e, 0xe325, 0x11ce, 0xbf, 0xc1, 0x08, 0x00, 0x2b, 0xe1, 0x03, 0x18);

        public static List<EdidSize> ReadAll()
        {
            var result = new List<EdidSize>();
            Guid classGuid = GuidClassMonitor;
            IntPtr deviceInfo = SetupDiGetClassDevs(
                ref classGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (deviceInfo == IntPtr.Zero || deviceInfo == InvalidHandle)
                return result;

            try
            {
                for (uint index = 0; ; index++)
                {
                    var data = new SP_DEVINFO_DATA
                    {
                        cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
                    };
                    if (!SetupDiEnumDeviceInfo(deviceInfo, index, ref data))
                        break;

                    IntPtr handle = SetupDiOpenDevRegKey(
                        deviceInfo, ref data, DICS_FLAG_GLOBAL, 0, DIREG_DEV, KEY_READ);
                    if (handle == IntPtr.Zero || handle == InvalidHandle)
                        continue;

                    try
                    {
                        using RegistryKey key = RegistryKey.FromHandle(
                            new SafeRegistryHandle(handle, ownsHandle: false));
                        if (key.GetValue("EDID") is not byte[] edid || edid.Length < 69)
                            continue;

                        int widthMm = edid[21] * 10;
                        int heightMm = edid[22] * 10;
                        if (widthMm <= 0 || heightMm <= 0)
                        {
                            widthMm = ((edid[68] & 0xF0) << 4) | edid[66];
                            heightMm = ((edid[68] & 0x0F) << 8) | edid[67];
                        }

                        var size = new EdidSize(widthMm, heightMm);
                        if (widthMm >= 50 && heightMm >= 50 && !result.Contains(size))
                            result.Add(size);
                    }
                    catch
                    {
                        // Some monitor registry keys are unreadable; continue with the rest.
                    }
                    finally
                    {
                        RegCloseKey(handle);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(deviceInfo);
            }

            return result;
        }

        public static EdidSize PickBest(IReadOnlyList<EdidSize> sizes, int pixelWidth, int pixelHeight)
        {
            if (sizes == null || sizes.Count == 0 || pixelWidth <= 0 || pixelHeight <= 0)
                return null;

            double wantedAspect = (double)pixelWidth / pixelHeight;
            return sizes.OrderBy(size =>
                Math.Abs((double)size.WidthMm / size.HeightMm - wantedAspect)).First();
        }
    }
}
