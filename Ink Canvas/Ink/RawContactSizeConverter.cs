using System;

namespace Ink_Canvas.Ink
{
    /// <summary>
    /// Converts HID contact lengths into WPF device-independent pixels.
    /// The logical range maps to the same physical screen span used for X/Y.
    /// </summary>
    internal static class RawContactSizeConverter
    {
        public static double ToDip(
            double logicalValue,
            double logicalMaximum,
            double screenSpanPixels,
            double dpiScale)
        {
            if (!IsFiniteNonNegative(logicalValue)
                || !IsFinitePositive(screenSpanPixels)
                || !IsFinitePositive(dpiScale))
            {
                return 0;
            }

            double screenSpanDip = screenSpanPixels / dpiScale;
            if (!IsFinitePositive(screenSpanDip))
                return 0;

            double result = IsFinitePositive(logicalMaximum)
                ? logicalValue / logicalMaximum * screenSpanDip
                : logicalValue / dpiScale;
            return IsFiniteNonNegative(result) ? result : 0;
        }

        public static (double WidthDip, double HeightDip) ToDipPair(
            double logicalWidth,
            double logicalHeight,
            double widthMaximum,
            double heightMaximum,
            double screenWidthPixels,
            double screenHeightPixels,
            double dpiScaleX,
            double dpiScaleY,
            bool isotropic)
        {
            if (!IsFiniteNonNegative(logicalWidth)
                || !IsFiniteNonNegative(logicalHeight)
                || !IsFinitePositive(screenWidthPixels)
                || !IsFinitePositive(screenHeightPixels)
                || !IsFinitePositive(dpiScaleX)
                || !IsFinitePositive(dpiScaleY))
            {
                return (0, 0);
            }

            if (isotropic && IsFinitePositive(widthMaximum) && IsFinitePositive(heightMaximum))
            {
                double factor = Math.Sqrt(
                    screenWidthPixels / widthMaximum
                    * (screenHeightPixels / heightMaximum));
                double width = logicalWidth * factor / dpiScaleX;
                double height = logicalHeight * factor / dpiScaleY;
                return IsFiniteNonNegative(width) && IsFiniteNonNegative(height)
                    ? (width, height)
                    : (0, 0);
            }

            return (
                ToDip(logicalWidth, widthMaximum, screenWidthPixels, dpiScaleX),
                ToDip(logicalHeight, heightMaximum, screenHeightPixels, dpiScaleY));
        }

        private static bool IsFinitePositive(double value) =>
            value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);

        private static bool IsFiniteNonNegative(double value) =>
            value >= 0 && !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
