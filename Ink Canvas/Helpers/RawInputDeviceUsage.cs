using System;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Carries the top-level HID usage alongside helper-process RawInput frames.
    /// RawInput device handles are process-local, so the parent cannot query preparsed data
    /// for frames received through shared memory.
    /// </summary>
    internal static class RawInputDeviceUsage
    {
        private const char Prefix = '\u001E';
        private const char Separator = '\u001F';
        private const int DeviceCountMask = 0xFFFF;
        private const int PenDeviceCountMax = 0x7FFF;

        public static bool IsPenUsage(ushort usagePage, ushort usage)
            => usagePage == 0x0D && (usage == 0x01 || usage == 0x02 || usage == 0x20);

        public static bool IsTouchUsage(ushort usagePage, ushort usage)
            => usagePage == 0x0D && (usage == 0x04 || usage == 0x22 || usage == 0x05);

        public static bool IsDigitizerUsage(ushort usagePage, ushort usage)
            => IsTouchUsage(usagePage, usage) || IsPenUsage(usagePage, usage);

        public static string Encode(string deviceName, ushort usagePage, ushort usage)
        {
            string plain = Strip(deviceName);
            return $"{Prefix}{usagePage:X2}:{usage:X2}{Separator}{plain}";
        }

        public static bool TryDecode(string encoded, out ushort usagePage, out ushort usage, out string deviceName)
        {
            usagePage = 0;
            usage = 0;
            deviceName = encoded ?? string.Empty;
            if (encoded == null || encoded.Length < 6 || encoded[0] != Prefix)
                return false;

            int separator = encoded.IndexOf(Separator, 1);
            if (separator != 6 || encoded[3] != ':')
                return false;

            if (!byte.TryParse(encoded.Substring(1, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte page)
                || !byte.TryParse(encoded.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte item))
                return false;

            usagePage = page;
            usage = item;
            deviceName = encoded.Substring(separator + 1);
            return true;
        }

        public static string Strip(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName) || deviceName[0] != Prefix)
                return deviceName ?? string.Empty;
            int separator = deviceName.IndexOf(Separator, 1);
            return separator >= 0 ? deviceName.Substring(separator + 1) : deviceName;
        }

        /// <summary>
        /// Packs touch and pen device counts into the single integer published by the
        /// shared ring's ready header without changing the TouchSuite submodule ABI.
        /// </summary>
        public static int PackHelperDeviceCounts(int touchCount, int penCount)
        {
            touchCount = Math.Max(0, Math.Min(DeviceCountMask, touchCount));
            penCount = Math.Max(0, Math.Min(PenDeviceCountMax, penCount));
            return (penCount << 16) | touchCount;
        }

        public static int UnpackHelperTouchDeviceCount(int packed)
            => packed & DeviceCountMask;

        public static int UnpackHelperPenDeviceCount(int packed)
            => (packed >> 16) & PenDeviceCountMax;
    }
}
