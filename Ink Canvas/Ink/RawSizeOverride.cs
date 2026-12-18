using System;

namespace Ink_Canvas.Ink
{
    public enum RawSizeOverrideMode
    {
        Dip = 0,
        Raw = 1
    }

    /// <summary>
    /// 调试用：强制替换 raw 触点宽高。
    /// DIP 模式替换换算后的 DIP 尺寸；Raw 模式替换设备原始计数后再走正常换算。
    /// </summary>
    public static class RawSizeOverride
    {
        public static bool Enabled { get; set; }
        public static RawSizeOverrideMode Mode { get; set; } = RawSizeOverrideMode.Raw;
        public static double Width { get; set; }
        public static double Height { get; set; }

        public static bool TryApplyDip(ref double width, ref double height)
        {
            if (!Enabled || Mode != RawSizeOverrideMode.Dip) return false;
            if (!(Width > 0) || !double.IsFinite(Width)) return false;
            if (!(Height > 0) || !double.IsFinite(Height)) return false;
            width = Width;
            height = Height;
            return true;
        }

        public static bool TryGetRaw(out int width, out int height)
        {
            width = 0;
            height = 0;
            if (!Enabled || Mode != RawSizeOverrideMode.Raw) return false;
            if (!(Width > 0) || !double.IsFinite(Width)) return false;
            if (!(Height > 0) || !double.IsFinite(Height)) return false;
            width = (int)Math.Round(Width);
            height = (int)Math.Round(Height);
            return width > 0 && height > 0;
        }

        /// <summary>
        /// Applies the debug override to a calibration sample.
        /// Raw mode reuses the RawInput stack's already converted size so the
        /// calibration page and runtime never use different length formulas.
        /// </summary>
        public static bool TryApplyCalibrationSize(
            ref double width,
            ref double height,
            bool hasFreshRawSample,
            double convertedRawWidth,
            double convertedRawHeight)
        {
            if (!Enabled) return false;

            if (Mode == RawSizeOverrideMode.Dip)
            {
                if (!(Width > 0) || !double.IsFinite(Width)) return false;
                if (!(Height > 0) || !double.IsFinite(Height)) return false;
                width = Width;
                height = Height;
                return true;
            }

            if (!hasFreshRawSample
                || !(convertedRawWidth > 0) || !double.IsFinite(convertedRawWidth)
                || !(convertedRawHeight > 0) || !double.IsFinite(convertedRawHeight))
            {
                return false;
            }

            width = convertedRawWidth;
            height = convertedRawHeight;
            return true;
        }
    }
}
