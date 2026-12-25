using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas
{
    internal static class BackgroundPatternVisual
    {
        // CANVAS-9 允许软件决定纹理细节；ICCE 与 Inkeys 预览统一使用 24 DIP、1 DIP 和 18% 对比色。
        internal const double PatternStep = 24;
        internal const double PatternDotRadius = 1;
        internal const double PatternLineWidth = 1;
        internal const byte PatternDetailAlpha = 46;

        internal static int NormalizePattern(int pattern) =>
            pattern == 1 ? 1 : pattern == 2 ? 2 : 0;

        internal static Color ColorFromRgb(uint rgb) =>
            Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        internal static uint RgbFromColor(Color color) =>
            (uint)(color.R << 16 | color.G << 8 | color.B);

        internal static bool TryParseHexRgb(string value, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(value))
                return false;
            value = value.Trim().TrimStart('#');
            if (value.Length != 6
                || !uint.TryParse(value, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
                return false;
            color = ColorFromRgb(rgb);
            return true;
        }

        internal static Brush CreateBrush(Color color, int pattern)
        {
            pattern = NormalizePattern(pattern);
            var fill = new SolidColorBrush(color);
            fill.Freeze();
            if (pattern == 0) return fill;

            var tile = new Rect(0, 0, PatternStep, PatternStep);
            int luminance = color.R * 299 + color.G * 587 + color.B * 114;
            byte detailChannel = luminance > 128000 ? (byte)0 : (byte)255;
            var detail = new SolidColorBrush(Color.FromArgb(
                PatternDetailAlpha, detailChannel, detailChannel, detailChannel));
            detail.Freeze();

            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(fill, null, tile);
                if (pattern == 1)
                {
                    dc.DrawEllipse(detail, null,
                        new Point(PatternStep / 2, PatternStep / 2),
                        PatternDotRadius, PatternDotRadius);
                }
                else
                {
                    var pen = new Pen(detail, PatternLineWidth);
                    pen.Freeze();
                    dc.DrawLine(pen,
                        new Point(PatternStep / 2, 0),
                        new Point(PatternStep / 2, PatternStep));
                    dc.DrawLine(pen,
                        new Point(0, PatternStep / 2),
                        new Point(PatternStep, PatternStep / 2));
                }
            }
            drawing.Freeze();

            var brush = new DrawingBrush(drawing)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = tile
            };
            brush.Freeze();
            return brush;
        }
    }
}
