using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    internal sealed partial class IccShapeDescriptor
    {
        internal static StrokeCollection ImportPublic(UInkShape shape, Stroke outline, UInkCoordinateMap map, Action<string> note)
        {
            if (IsPublicGlyph(shape))
            {
                var dGlyph = Path(outline, Tool.Glyph);
                if (dGlyph.CaptureStyle(outline))
                {
                    var native = dGlyph.Native(outline.DrawingAttributes);
                    if (native.Count > 0)
                    {
                        dGlyph.ObjectId = shape.Object?.Id ?? shape.Object?.Ref ?? Guid.NewGuid().ToString();
                        dGlyph.Part = (int)(shape.Object?.PartIndex ?? 0);
                        dGlyph.Count = (int)(shape.Object?.PartCount ?? 1);
                        dGlyph.Attach(native, 0);
                        return native;
                    }
                }

                note?.Invoke("glyphOutline");
            }

            var d = new IccShapeDescriptor
            {
                Kind = Tool.Public,
                Data = new double[4],
                PublicBlock = PublicBytes(shape),
                ObjectId = shape.Object?.Id ?? shape.Object?.Ref,
                Count = (int)(shape.Object?.PartCount ?? 0),
                Part = (int)(shape.Object?.PartIndex ?? 0),
                Revision = shape.Object?.Revision ?? 1
            };
            d.Map(map, false);
            d.CaptureStyle(outline);
            d.Recognized = shape.Extra != null && shape.Extra.TryGetValue("icc:recognized/v1", out string flag) && flag == "1";
            var strokes = d.NativePublic(outline.DrawingAttributes, note);
            if (strokes.Count > 0)
            {
                d.Members = strokes.Count;
                d.Attach(strokes, 0);
            }

            return strokes;
        }

        private UInkShape DecodePublic()
        {
            if (PublicBlock == null || UInkBlockScanner.Scan(PublicBlock, out int n) != UInkFrame.Complete || n != PublicBlock.Length)
                return null;
            try
            {
                return (UInkShape)new UInkDecoder(new UInkReadResult()).Content((int)UInkBlockType.Shape, new UInkValue(PublicBlock));
            }
            catch (Exception ex) when (ex is UInkFieldException || ex is UInkBudgetException || ex is MessagePack.MessagePackSerializationException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        private StrokeCollection NativePublic(DrawingAttributes da, Action<string> note = null)
        {
            var shape = DecodePublic();
            if (shape == null)
                return new StrokeCollection();
            var outline = UInkConversion.ShapeOutline(shape);
            if (outline == null)
                return new StrokeCollection();
            var strokes = DisplayPublic(shape, outline, UInkCoordinateMap.Identity, note);
            foreach (var stroke in strokes)
            {
                stroke.DrawingAttributes = da.Clone();
                stroke.Transform(Transform, false);
                if (Recognized) stroke.AddPropertyData(Helpers.ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
            }

            return strokes;
        }

        private UInkShape ProjectPublic()
        {
            var shape = DecodePublic();
            var m = Transform;
            if (shape == null || m.IsIdentity)
                return shape;
            double dashScale = 1;
            if (shape.Stroke?.DashArray is { Count: > 0 })
            {
                // SHAPE-7/26：跨顶点的相位连续，所有非零边都必须具有同一长度比。
                var outline = UInkConversion.ComputeShapeOutlinePoints(shape.ShapeType, shape.Geometry);
                double? ratio = null;
                for (int i = 1; i < outline.Count; i++)
                {
                    var edge = new Vector(outline[i].x - outline[i-1].x, outline[i].y - outline[i-1].y);
                    if (edge.LengthSquared == 0) continue;
                    double scale = m.Transform(edge).Length / edge.Length;
                    if (!double.IsFinite(scale) || scale <= 0 ||
                        (ratio.HasValue && Math.Abs(scale - ratio.Value) > 1e-10 * scale))
                        return null;
                    ratio = scale;
                }
                if (!ratio.HasValue) return null;
                dashScale = ratio.Value;
                // 参数图形重建时可能改变起点或绕行方向，此时保留原生实段。
                if (shape.Geometry is not UInkLineGeometry &&
                    (m.Determinant < 0 || (shape.Geometry is UInkCircleGeometry && (m.M12 != 0 || m.M11 < 0))))
                    return null;
            }
            if (shape.Geometry is UInkLineGeometry line)
            {
                for (int i = 0; i < line.Points.Count; i++)
                {
                    var p = m.Transform(new Point(line.Points[i].X, line.Points[i].Y));
                    line.Points[i] = new UInkShapePoint
                    {
                        X = (float)p.X,
                        Y = (float)p.Y
                    };
                }
            }
            else
            {
                double x, y, rx, ry, angle;
                bool ellipse = shape.ShapeType == (int)UInkShapeType.Circle || shape.ShapeType == (int)UInkShapeType.Ellipse;
                if (shape.Geometry is UInkRectGeometry rect)
                {
                    x = rect.CenterX;
                    y = rect.CenterY;
                    rx = rect.Width / 2.0;
                    ry = rect.Height / 2.0;
                    angle = rect.Rotation ?? 0;
                }
                else if (shape.Geometry is UInkSquareGeometry square)
                {
                    x = square.CenterX;
                    y = square.CenterY;
                    rx = ry = square.Size / 2.0;
                    angle = square.Rotation ?? 0;
                }
                else if (shape.Geometry is UInkCircleGeometry circle)
                {
                    x = circle.CenterX;
                    y = circle.CenterY;
                    rx = ry = circle.Radius;
                    angle = 0;
                }
                else
                    return null;
                var center = m.Transform(new Point(x, y));
                var a = m.Transform(new Vector(rx * Math.Cos(angle), rx * Math.Sin(angle)));
                var b = m.Transform(new Vector(-ry * Math.Sin(angle), ry * Math.Cos(angle)));
                if (Math.Abs(Vector.Multiply(a, b)) > 1e-10 * a.Length * b.Length)
                {
                    var polygon = new UInkLineGeometry();
                    if (ellipse)
                    {
                        double steps=Math.Ceiling(2*Math.PI*Math.Sqrt((a.Length+b.Length)/2));
                        if (!double.IsFinite(steps) || steps>UInkBlockScanner.MaxContainer) return null;
                        int count=Math.Max(4,(int)steps);
                        for (int i=0;i<count;i++)
                        {
                            double t=2*Math.PI*i/count;
                            var p=center+a*Math.Cos(t)+b*Math.Sin(t);
                            polygon.Points.Add(new UInkShapePoint { X=(float)p.X,Y=(float)p.Y });
                        }
                    }
                    else foreach (var point in UInkConversion.ComputeShapeOutlinePoints(shape.ShapeType, shape.Geometry))
                    {
                        var p = m.Transform(new Point(point.x, point.y));
                        polygon.Points.Add(new UInkShapePoint { X = (float)p.X, Y = (float)p.Y });
                    }

                    if (ellipse && shape.Stroke?.DashArray is { Count: > 0 }) return null;
                    var points = polygon.Points;
                    if (points.Count > 1 && points[0].X == points[^1].X && points[0].Y == points[^1].Y)
                        points.RemoveAt(points.Count - 1); // SHAPE-2：Polygon 隐式闭合。
                    shape.ShapeType = (int)UInkShapeType.Polygon;
                    shape.Geometry = polygon;
                }
                else if (shape.Geometry is UInkCircleGeometry c && Math.Abs(a.Length - b.Length) <= 1e-10 * a.Length)
                {
                    c.CenterX = (float)center.X;
                    c.CenterY = (float)center.Y;
                    c.Radius = (float)a.Length;
                }
                else
                {
                    var old = shape.Geometry as UInkRectGeometry;
                    shape.ShapeType = (int)(ellipse ? UInkShapeType.Ellipse : UInkShapeType.Rectangle);
                    shape.Geometry = new UInkRectGeometry
                    {
                        CenterX = (float)center.X,
                        CenterY = (float)center.Y,
                        Width = (float)(2 * a.Length),
                        Height = (float)(2 * b.Length),
                        Rotation = (float)Math.Atan2(a.Y, a.X),
                        CornerRadiusX = old?.CornerRadiusX * (float)(a.Length / rx),
                        CornerRadiusY = old?.CornerRadiusY * (float)(b.Length / ry)
                    };
                }
            }

            if (shape.Stroke != null)
            {
                float scale = (float)dashScale;
                shape.Stroke.Width = (float)Width;
                shape.Stroke.DashOffset *= scale;
                if (shape.Stroke.DashOffset is float offset && !float.IsFinite(offset)) return null;
                var dash = shape.Stroke.DashArray;
                if (dash != null)
                    for (int i = 0; i < dash.Count; i++)
                        dash[i] *= scale;
            }

            return shape;
        }

        internal static StrokeCollection DisplayPublic(UInkShape shape, Stroke outline, UInkCoordinateMap map, Action<string> note)
        {
            var parts = new UInkStrokeCollection();
            var points = outline.StylusPoints;
            var da = outline.DrawingAttributes;
            var dash = shape.Stroke?.DashArray;
            var first = points[0].ToPoint();
            var last = points[^1].ToPoint();
            if (dash == null || dash.Count == 0)
            {
                // 单端 OpenArrow 和 ICC 的箭头使用同一条折返折线。
                if (shape.ShapeType == (int)UInkShapeType.Line && shape.Stroke?.StartMarker != 1 && shape.Stroke?.EndMarker == 1)
                    parts.AppendNew(Between(Tool.Arrow, first, last).Native(da)[0]);
                else
                    parts.AppendNew(outline);
            }
            else
            {
                // SHAPE-7/26：相位在跨越折线顶点时连续，零长实段保留一个点。
                var lengths = new double[dash.Count];
                double period = 0;
                for (int i = 0; i < lengths.Length; i++)
                    period += lengths[i] = dash[i];
                double offset = (shape.Stroke.DashOffset ?? 0) % period;
                if (offset < 0)
                    offset += period;
                int index = 0;
                while (offset > 0 && offset >= lengths[index])
                {
                    offset -= lengths[index];
                    index = (index + 1) % lengths.Length;
                }

                double remaining = lengths[index] - offset;
                StylusPointCollection run = null;
                void Add(Point p)
                {
                    run ??= new StylusPointCollection();
                    if (run.Count == 0 || run[^1].X != p.X || run[^1].Y != p.Y)
                        run.Add(new StylusPoint(p.X, p.Y));
                }

                void Finish()
                {
                    if (run != null)
                        parts.AppendNew(new Stroke(run, da.Clone()));
                    run = null;
                }

                int iterations = 0;
                for (int edge = 1; edge < points.Count; edge++)
                {
                    Point start = points[edge - 1].ToPoint(), end = points[edge].ToPoint();
                    var delta = end - start;
                    Point deviceStart = map.FromDip(start.X, start.Y), deviceEnd = map.FromDip(end.X, end.Y);
                    double length = (deviceEnd - deviceStart).Length;
                    for (double s = 0; s < length;)
                    {
                        // 极细图案不能将一个外部块膨胀为无界数量的 WPF 对象。
                        if (++iterations > 65536 + points.Count)
                        {
                            note?.Invoke("shapeDashBudget");
                            return new StrokeCollection
                            {
                                outline
                            };
                        }

                        double step = Math.Min(remaining, length - s);
                        if ((index & 1) == 0)
                        {
                            Add(start + delta * (s / length));
                            if (step > 0)
                                Add(start + delta * ((s + step) / length));
                        }

                        s += step;
                        remaining -= step;
                        if (remaining <= 0)
                        {
                            Finish();
                            index = (index + 1) % lengths.Length;
                            remaining = lengths[index];
                        }
                    }
                }

                Finish();
            }

            void Marker(Point tail, Point tip)
            {
                var arrow = Between(Tool.Arrow, tail, tip).Native(da)[0];
                arrow.StylusPoints.RemoveAt(0);
                parts.AppendNew(arrow);
            }

            if (shape.Stroke?.StartMarker == 1)
                Marker(points[1].ToPoint(), first);
            if (shape.Stroke?.EndMarker == 1 && (shape.ShapeType != 0 || shape.Stroke.StartMarker == 1 || dash?.Count > 0))
                Marker(points[^2].ToPoint(), last);
            return parts;
        }
    }
}
