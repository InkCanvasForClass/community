using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    internal sealed partial class IccShapeDescriptor
    {
        internal static bool IsPublicGlyph(UInkShape shape) => shape.Geometry is UInkLineGeometry && shape.ShapeType == (int)UInkShapeType.Polygon && shape.Fill != null && shape.Stroke == null && shape.Extra != null && shape.Extra.TryGetValue("icc:glyph/v1", out string marker) && marker == "1";
        private static IEnumerable<List<Point>> Contours(PathGeometry flat)
        {
            var matrix = flat.Transform?.Value ?? Matrix.Identity;
            foreach (var figure in flat.Figures)
            {
                if (!figure.IsFilled)
                    continue;
                var points = new List<Point>
                {
                    matrix.Transform(figure.StartPoint)
                };
                foreach (var seg in figure.Segments)
                {
                    if (seg is PolyLineSegment poly)
                        foreach (var point in poly.Points)
                            points.Add(matrix.Transform(point));
                    else if (seg is LineSegment line)
                        points.Add(matrix.Transform(line.Point));
                }

                if (points.Count > 1 && points[^1] == points[0])
                    points.RemoveAt(points.Count - 1);
                if (points.Count >= 3)
                    yield return points;
            }
        }

        private static bool HasLinearGlyphOutline(Geometry geometry)
        {
            // 三次曲线的实心边界不能用有限个直线段无损表示，按 D5 写实际轮廓 Ink。
            foreach (var figure in PathGeometry.CreateFromGeometry(geometry).Figures)
                foreach (var segment in figure.Segments)
                    if (segment is not LineSegment && segment is not PolyLineSegment)
                        return false;
            return true;
        }

        internal static void TagGlyph(FilledGlyphStroke stroke) =>
            BuildGlyphDescriptor(stroke.GlyphGeometry, stroke)?.Attach(new StrokeCollection { stroke }, 0);

        // 由实际绘制的填充轮廓生成字形 Polygon；创建与导出共用，选区变换后也以实际轮廓为准。
        internal static IccShapeDescriptor BuildGlyphDescriptor(Geometry geometry, Stroke style)
        {
            if (!HasLinearGlyphOutline(geometry)) return null;
            var flat = geometry.GetOutlinedPathGeometry(0.0001, ToleranceType.Absolute).GetFlattenedPathGeometry(0.0001, ToleranceType.Absolute);
            var vertices = new List<double>();
            void Add(Point p)
            {
                vertices.Add(p.X);
                vertices.Add(p.Y);
            }

            foreach (var contour in Contours(flat))
            {
                // SHAPE-2：沿原方向走完每个环。连接桥往返重合，对非零环绕数的贡献为零。
                foreach (var point in contour)
                    Add(point);
                Add(contour[0]);
                if (contour[0].X != vertices[0] || contour[0].Y != vertices[1])
                    Add(new Point(vertices[0], vertices[1]));
            }

            if (vertices.Count < 6)
                return null;
            var d = new IccShapeDescriptor
            {
                Kind = Tool.Glyph,
                Data = vertices.ToArray(),
                Count = 1,
                ObjectId = Guid.NewGuid().ToString()
            };
            if (!d.CaptureStyle(style))
                return null;
            var polygon = d.GlyphGeometry();
            // EvenOdd 字体的洞或面积擦镂空也必须通过非零填充的对称差检查。
            var difference = Geometry.Combine(flat, polygon, GeometryCombineMode.Xor, null, 0.01, ToleranceType.Absolute);
            double flatArea = Math.Max(1.0, flat.GetArea(0.01, ToleranceType.Absolute));
            double areaTol = Math.Max(0.01, flatArea * 1e-4);
            if (difference.GetArea(0.01, ToleranceType.Absolute) > areaTol || d.Payload().Length > 1000000)
                return null;
            return d;
        }

        internal static IEnumerable<Stroke> OutlineGlyph(Geometry geometry, DrawingAttributes da)
        {
            var flat = geometry.GetFlattenedPathGeometry(0.001, ToleranceType.Absolute);
            foreach (var points in Contours(flat))
            {
                points.Add(points[0]);
                var s = new Stroke(new StylusPointCollection(points), da.Clone());
                yield return s;
            }
        }
    }
}
