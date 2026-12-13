using System;

namespace Ink_Canvas.Ink
{
    /// <summary>
    /// 主画布手掌擦与高级设置预览共用的尺寸公式。
    /// 输入统一为同一坐标系（运行时用 DIP，预览用物理像素），避免两套界面各算一次。
    /// </summary>
    internal static class PalmEraserSizePolicy
    {
        public static double ResolveArea(
            double contactWidth, double contactHeight,
            double palmWidth, double palmHeight,
            double palmContactArea,
            bool followSize, int sizeLimit,
            double pressureGain, double sizeMultiplier)
        {
            if (!Positive(contactWidth) || !Positive(contactHeight)
                || !double.IsFinite(pressureGain) || pressureGain <= 0)
                return 0;

            double trim = Math.Clamp(sizeMultiplier, 0.5, 2.0);
            double palmArea = Positive(palmWidth) && Positive(palmHeight)
                ? palmWidth * palmHeight
                : 0;
            double baseK = palmArea > 0 && Positive(palmContactArea)
                ? palmArea / palmContactArea
                : 1.0;
            double scaled = contactWidth * contactHeight * baseK * trim;
            double fixedPalm = palmArea * trim;

            double area;
            if (!followSize)
            {
                area = fixedPalm > 0 ? fixedPalm : scaled;
            }
            else
            {
                area = sizeLimit switch
                {
                    1 when fixedPalm > 0 => Math.Max(scaled, fixedPalm),
                    2 when fixedPalm > 0 => Math.Min(scaled, fixedPalm),
                    _ => scaled
                };
            }

            double result = area * pressureGain * pressureGain;
            return double.IsFinite(result) && result > 0 ? result : 0;
        }

        public static (double Width, double Height) ResolveDimensions(
            double area, double aspect, bool ellipse)
        {
            if (!Positive(area) || !Positive(aspect) || !double.IsFinite(aspect))
                return (0, 0);

            double height = ellipse
                ? Math.Sqrt(4 * area / (Math.PI * aspect))
                : Math.Sqrt(area / aspect);
            double width = aspect * height;
            if (!Positive(width) || !Positive(height)
                || !double.IsFinite(width) || !double.IsFinite(height))
                return (0, 0);

            return (Math.Clamp(width, 1, 4096), Math.Clamp(height, 1, 4096));
        }

        private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    }
}
