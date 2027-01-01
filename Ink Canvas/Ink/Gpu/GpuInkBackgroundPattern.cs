using System;
using Vortice.Mathematics;

namespace Ink_Canvas.Ink.Gpu
{
    internal static class GpuInkBackgroundPattern
    {
        private const double PatternStepDip = 24.0;
        private const double PatternDotRadiusDip = 1.0;
        private const double PatternLineWidthDip = 1.0;
        private const double PatternDetailAlpha = 46.0 / 255.0;

        internal static byte[] CreatePremultipliedBgra(
            int width,
            int height,
            Color4 color,
            int pattern,
            double dpiX,
            double dpiY)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            pattern = pattern == 1 ? 1 : pattern == 2 ? 2 : 0;
            dpiX = double.IsFinite(dpiX) && dpiX > 0 ? dpiX : 1.0;
            dpiY = double.IsFinite(dpiY) && dpiY > 0 ? dpiY : 1.0;

            double alpha = Math.Clamp(color.A, 0f, 1f);
            int baseR = (int)Math.Round(Math.Clamp(color.R, 0f, 1f) * 255.0);
            int baseG = (int)Math.Round(Math.Clamp(color.G, 0f, 1f) * 255.0);
            int baseB = (int)Math.Round(Math.Clamp(color.B, 0f, 1f) * 255.0);
            int baseA = (int)Math.Round(alpha * 255.0);
            int basePremulR = (int)Math.Round(baseR * alpha);
            int basePremulG = (int)Math.Round(baseG * alpha);
            int basePremulB = (int)Math.Round(baseB * alpha);

            int luminance = baseR * 299 + baseG * 587 + baseB * 114;
            int detailChannel = luminance > 128000 ? 0 : 255;

            double tileX = PatternStepDip * dpiX;
            double tileY = PatternStepDip * dpiY;
            double radiusX = PatternDotRadiusDip * dpiX;
            double radiusY = PatternDotRadiusDip * dpiY;
            double radius = (radiusX + radiusY) * 0.5;
            double halfLineX = PatternLineWidthDip * dpiX * 0.5;
            double halfLineY = PatternLineWidthDip * dpiY * 0.5;

            var pixels = new byte[checked(width * height * 4)];
            int offset = 0;
            for (int y = 0; y < height; y++)
            {
                double py = y + 0.5;
                for (int x = 0; x < width; x++)
                {
                    double coverage = 0.0;
                    if (pattern == 1)
                    {
                        double dx = PositiveModulo(x + 0.5 - tileX * 0.5, tileX);
                        dx = Math.Min(dx, tileX - dx);
                        double dy = PositiveModulo(py - tileY * 0.5, tileY);
                        dy = Math.Min(dy, tileY - dy);
                        double distance = Math.Sqrt(dx * dx + dy * dy);
                        coverage = Math.Clamp(radius + 0.5 - distance, 0.0, 1.0);
                    }
                    else if (pattern == 2)
                    {
                        double dx = NearestGridLineDistance(x + 0.5, tileX);
                        double dy = NearestGridLineDistance(py, tileY);
                        double coverageX = Math.Clamp(halfLineX + 0.5 - dx, 0.0, 1.0);
                        double coverageY = Math.Clamp(halfLineY + 0.5 - dy, 0.0, 1.0);
                        coverage = Math.Max(coverageX, coverageY);
                    }

                    if (coverage <= 0.0)
                    {
                        pixels[offset++] = (byte)basePremulB;
                        pixels[offset++] = (byte)basePremulG;
                        pixels[offset++] = (byte)basePremulR;
                        pixels[offset++] = (byte)baseA;
                        continue;
                    }

                    int detailAlpha = (int)Math.Round(
                        PatternDetailAlpha * 255.0 * coverage);
                    double detailWeight = detailAlpha / 255.0;
                    double baseWeight = 1.0 - detailWeight;
                    int outA = (int)Math.Round(
                        detailWeight * 255.0 + baseA * baseWeight);
                    int outR = (int)Math.Round(
                        detailChannel * detailWeight + basePremulR * baseWeight);
                    int outG = (int)Math.Round(
                        detailChannel * detailWeight + basePremulG * baseWeight);
                    int outB = (int)Math.Round(
                        detailChannel * detailWeight + basePremulB * baseWeight);

                    pixels[offset++] = (byte)Math.Clamp(outB, 0, 255);
                    pixels[offset++] = (byte)Math.Clamp(outG, 0, 255);
                    pixels[offset++] = (byte)Math.Clamp(outR, 0, 255);
                    pixels[offset++] = (byte)Math.Clamp(outA, 0, 255);
                }
            }
            return pixels;
        }

        private static double PositiveModulo(double value, double modulus)
        {
            double result = value % modulus;
            return result < 0.0 ? result + modulus : result;
        }

        private static double NearestGridLineDistance(double value, double tile)
        {
            double phase = PositiveModulo(value, tile);
            // Each 24 DIP tile draws one line through its midpoint; adjacent tiles
            // therefore produce one line every 24 DIP rather than at both edges.
            return Math.Abs(phase - tile * 0.5);
        }

        internal static byte[] ResizePremultipliedBgra(
            byte[] source,
            int sourceWidth,
            int sourceHeight,
            int targetWidth,
            int targetHeight)
        {
            if (source == null || sourceWidth <= 0 || sourceHeight <= 0)
                return new byte[Math.Max(1, targetWidth) * Math.Max(1, targetHeight) * 4];
            targetWidth = Math.Max(1, targetWidth);
            targetHeight = Math.Max(1, targetHeight);
            if (sourceWidth == targetWidth && sourceHeight == targetHeight)
                return source;

            var target = new byte[checked(targetWidth * targetHeight * 4)];
            for (int y = 0; y < targetHeight; y++)
            {
                double sy = (y + 0.5) * sourceHeight / targetHeight - 0.5;
                int y0 = Math.Clamp((int)Math.Floor(sy), 0, sourceHeight - 1);
                int y1 = Math.Min(sourceHeight - 1, y0 + 1);
                double fy = Math.Clamp(sy - Math.Floor(sy), 0.0, 1.0);
                for (int x = 0; x < targetWidth; x++)
                {
                    double sx = (x + 0.5) * sourceWidth / targetWidth - 0.5;
                    int x0 = Math.Clamp((int)Math.Floor(sx), 0, sourceWidth - 1);
                    int x1 = Math.Min(sourceWidth - 1, x0 + 1);
                    double fx = Math.Clamp(sx - Math.Floor(sx), 0.0, 1.0);
                    int p00 = (y0 * sourceWidth + x0) * 4;
                    int p10 = (y0 * sourceWidth + x1) * 4;
                    int p01 = (y1 * sourceWidth + x0) * 4;
                    int p11 = (y1 * sourceWidth + x1) * 4;
                    int dst = (y * targetWidth + x) * 4;
                    for (int channel = 0; channel < 4; channel++)
                    {
                        double top = source[p00 + channel] * (1.0 - fx)
                                     + source[p10 + channel] * fx;
                        double bottom = source[p01 + channel] * (1.0 - fx)
                                        + source[p11 + channel] * fx;
                        target[dst + channel] = (byte)Math.Clamp(
                            (int)Math.Round(top * (1.0 - fy) + bottom * fy), 0, 255);
                    }
                }
            }
            return target;
        }
    }
}
