using System;
using System.Buffers;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using MessagePack;

namespace Ink_Canvas.UInk
{
    internal sealed partial class IccShapeDescriptor
    {
        // 只序列化公开几何和样式用于核对；私有信息不能覆盖文件里的公共字段。
        private static byte[] PublicBytes(UInkShape shape)
        {
            var buffer = new ArrayBufferWriter<byte>();
            var w = new MessagePackWriter(buffer);
            UInkSerializer.WriteBlock(ref w, new UInkShape { ShapeType = shape.ShapeType, Geometry = shape.Geometry, Stroke = shape.Stroke, Fill = shape.Fill });
            w.Flush();
            return buffer.WrittenSpan.ToArray();
        }

        private UInkShape PublicShape()
        {
            if (Kind == Tool.Public)
                return ProjectPublic();
            var matrix = Transform;
            Point P(int i) => matrix.Transform(new Point(Data[i], Data[i + 1]));
            var first = P(0);
            var last = P(Data.Length - 2);
            var color = new UInkColor
            {
                Fallback = Argb & 0xffffff
            };
            var style = new UInkStroke
            {
                Color = color,
                Opacity = (Argb >> 24) / 255f,
                Width = (float)(Width * (IgnorePressure ? 1 : 0.25 + 1.5 * Pressure))
            };
            var shape = new UInkShape
            {
                Stroke = style
            };
            var path = new UInkLineGeometry();
            shape.Geometry = path;
            void Add(Point p) => path.Points.Add(new UInkShapePoint { X = (float)p.X, Y = (float)p.Y });
            bool closed = Kind == Tool.Polygon || Kind == Tool.Glyph || Kind == Tool.Rectangle;
            if (Kind == Tool.Glyph)
            {
                shape.Stroke = null;
                shape.Fill = new UInkFill
                {
                    Color = color,
                    Opacity = style.Opacity
                };
            }

            shape.ShapeType = (int)(closed ? UInkShapeType.Polygon : UInkShapeType.Polyline);
            var corners = Kind == Tool.Polygon && Recognized ? RectangleCorners() : null;
            if (Kind == Tool.Rectangle || Kind == Tool.Ellipse || corners != null)
            {
                Point center;
                Vector x, y;
                if (Kind == Tool.Rectangle || corners != null)
                {
                    if (corners == null && Data.Length != 10)
                        return null;
                    x = (P(corners == null ? 6 : corners[3]) - first) / 2;
                    y = (P(corners == null ? 2 : corners[1]) - first) / 2;
                    center = first + x + y;
                    if ((last-first).Length>0.001 || (P(corners == null ? 4 : corners[2])-(center+x+y)).Length>0.001)
                        return null;
                }
                else
                {
                    center = first + (P(2) - first) / 2;
                    x = matrix.Transform(new Vector((Data[2] - Data[0]) / 2, 0));
                    y = matrix.Transform(new Vector(0, (Data[3] - Data[1]) / 2));
                }

                double rx = x.Length, ry = y.Length;
                if (rx <= 0 || ry <= 0)
                    return null;
                if (Math.Abs(Vector.Multiply(x, y)) <= 1e-10 * rx * ry)
                {
                    if (Kind == Tool.Ellipse && Math.Abs(rx - ry) <= 1e-10 * rx)
                    {
                        shape.ShapeType = (int)UInkShapeType.Circle;
                        shape.Geometry = new UInkCircleGeometry
                        {
                            CenterX = (float)center.X,
                            CenterY = (float)center.Y,
                            Radius = (float)rx
                        };
                    }
                    else
                    {
                        shape.ShapeType = (int)(Kind == Tool.Ellipse ? UInkShapeType.Ellipse : UInkShapeType.Rectangle);
                        shape.Geometry = new UInkRectGeometry
                        {
                            CenterX = (float)center.X,
                            CenterY = (float)center.Y,
                            Width = (float)(2 * rx),
                            Height = (float)(2 * ry),
                            Rotation = (float)Math.Atan2(x.Y, x.X)
                        };
                    }

                    return shape;
                }

                if (Kind == Tool.Ellipse)
                    shape.ShapeType = (int)UInkShapeType.Polygon;
            }

            if (Kind == Tool.Ellipse || Kind == Tool.Arc || Kind == Tool.DashedArc)
            {
                var center = first + (P(2) - first) / 2;
                var x = matrix.Transform(new Vector((Data[2] - Data[0]) / 2, 0));
                var y = matrix.Transform(new Vector(0, (Data[3] - Data[1]) / 2));
                // SHAPE-24：弦插值误差不超过 max|p''| * dt² / 8。
                double step = Math.Min(0.01, Math.Sqrt(2 / (x.Length + y.Length)));
                if (!(step > 0) || Math.PI * 2 / step > UInkBlockScanner.MaxContainer)
                    return null;
                Point At(double angle) => center + x * Math.Cos(angle) + y * Math.Sin(angle);
                if (Kind != Tool.DashedArc)
                {
                    double start = (ArcMask & 1) != 0 ? 0 : Math.PI;
                    double end = (ArcMask & 2) != 0 ? 2 * Math.PI : Math.PI;
                    if (Kind == Tool.Arc)
                        end = start + Math.Floor((end - start) / 0.01) * 0.01;
                    for (double angle = start; angle < end; angle += step)
                        Add(At(angle));
                    if (Kind != Tool.Ellipse)
                        Add(At(end));
                }
                else
                {
                    // ICC 在半周边界重新起相位，末段还可能越过半周。用一条带精确段长的路径保留重叠。
                    var dash = new List<float>();
                    Point previous = default;
                    for (int half = 0; half < 2; half++)
                    {
                        if ((ArcMask & (1 << half)) == 0)
                            continue;
                        for (double i = half; i < half + 1; i += 0.05 * 1.66)
                        {
                            var point = At(Math.PI * i);
                            if (dash.Count > 0)
                                dash.Add((float)(point - previous).Length);
                            Add(point);
                            previous = point;
                            double length = 0;
                            // 原生循环最后一个样点距起点 0.15 弧度。
                            int samples = (int)Math.Ceiling(0.15 / step);
                            for (int j = 1; j <= samples; j++)
                            {
                                point = At(Math.PI * i + 0.15 * j / samples);
                                Add(point);
                                length += (point - previous).Length;
                                previous = point;
                            }

                            dash.Add((float)length);
                        }
                    }

                    dash.Add(0);
                    style.DashArray = dash;
                }
            }
            else if (Kind == Tool.Line || Kind == Tool.Arrow || Kind == Tool.AxisArrow || Kind == Tool.Dash || Kind == Tool.Dot)
            {
                if (Kind == Tool.Line && Data.Length > 4)
                {
                    // 识别出的直线可以有均匀插值点，但私有点列不能偏离公开线段或折返。
                    var axis=last-first;
                    double length=axis.Length;
                    if (length==0) return null;
                    axis/=length;
                    double previous=0;
                    for (int i=2;i<Data.Length;i+=2)
                    {
                        var delta=P(i)-first;
                        double along=Vector.Multiply(axis,delta);
                        if (Math.Abs(Vector.CrossProduct(axis,delta))>0.001 || along<previous-0.001 || along>length+0.001)
                            return null;
                        previous=along;
                    }
                }
                if (Kind == Tool.Arrow || Kind == Tool.AxisArrow)
                {
                    // 非相似变换会改变两翼的夹角与比例，保留 ICC 已变形的折线。
                    var x = matrix.Transform(new Vector(1, 0));
                    var y = matrix.Transform(new Vector(0, 1));
                    if (Math.Abs(x.Length - y.Length) > 1e-10 * x.Length || Math.Abs(Vector.Multiply(x, y)) > 1e-10 * x.Length * y.Length)
                    {
                        double angle = Math.Atan2(Data[1] - Data[3], Data[0] - Data[2]);
                        double w = Kind == Tool.Arrow ? 15 : 20, h = Kind == Tool.Arrow ? 10 : 7;
                        var along = new Vector(Math.Cos(angle), Math.Sin(angle));
                        var normal = new Vector(-along.Y, along.X);
                        Add(first);
                        Add(last);
                        Add(last + matrix.Transform(along * w + normal * h));
                        Add(last);
                        Add(last + matrix.Transform(along * w - normal * h));
                        return shape;
                    }
                }

                Add(first);
                Add(last);
                shape.ShapeType = (int)UInkShapeType.Line;
                if (Kind == Tool.Arrow || Kind == Tool.AxisArrow)
                    style.EndMarker = 1;
                if (Kind == Tool.Dash || Kind == Tool.Dot)
                {
                    double length = new Vector(Data[2] - Data[0], Data[3] - Data[1]).Length;
                    if (length == 0)
                        return null;
                    double scale = (last - first).Length / length;
                    style.DashArray = Kind == Tool.Dot ? new List<float>
                    {
                        0,
                        (float)(8.28 * scale)
                    }

                    : new List<float>
                    {
                        (float)(5 * scale),
                        (float)(8.8 * scale)
                    };
                    if (Kind == Tool.Dot)
                        style.LineCap = 0;
                }
            }
            else if (Kind == Tool.Parabola || Kind == Tool.Hyperbola)
            {
                if (!SampleBranch(Add))
                    return null;
            }
            else
            {
                for (int i = 0; i < Data.Length; i += 2)
                    Add(P(i));
            }

            if (closed && path.Points.Count > 1 && path.Points[0].X == path.Points[^1].X && path.Points[0].Y == path.Points[^1].Y)
                path.Points.RemoveAt(path.Points.Count - 1);
            if (path.Points.Count < (closed ? 3 : 2))
                return null;
            return shape;
        }

        private List<int> RectangleCorners()
        {
            if (Data.Length < 10 || Data[0] != Data[^2] || Data[1] != Data[^1])
                return null;
            var corners = new List<int>
            {
                0
            };
            Vector previous = default;
            for (int i = 2; i < Data.Length; i += 2)
            {
                var direction = new Vector(Data[i] - Data[i - 2], Data[i + 1] - Data[i - 1]);
                if (direction.LengthSquared == 0)
                    continue;
                direction.Normalize();
                if (previous.LengthSquared > 0 && (direction - previous).Length > 1e-6)
                {
                    if (Math.Abs(Vector.Multiply(previous, direction)) > 1e-6 || corners.Count == 4)
                        return null;
                    corners.Add(i - 2);
                }

                previous = direction;
            }

            return corners.Count == 4 ? corners : null;
        }

        private void Map(UInkCoordinateMap map, bool export)
        {
            Apply(map.ShapeMatrix(export));
            Width = export ? map.LengthFromDip(Width) : map.LengthToDip(Width);
        }

        internal UInkShape Export(UInkCoordinateMap map)
        {
            Map(map, true);
            var shape = PublicShape();
            if (shape == null)
                return null;
            // SHAPE-7：在设备坐标转成 float 后检查，退化虚线由调用方逐笔保存。
            if (shape.Stroke?.DashArray is { Count: > 0 } dash &&
                ((dash.Count & 1) != 0 || dash.Exists(value => !float.IsFinite(value) || value < 0) ||
                 !dash.Exists(value => value > 0)))
                return null;
            if (Kind == Tool.Public)
            {
                if (Recognized) shape.Extra = new Dictionary<string,string> { ["icc:recognized/v1"] = "1" };
                return shape;
            }
            // 对象层只来自公开 head/ref，避免复制对象后把旧 ID 带进私有配方。
            string id = ObjectId;
            int index = Part, count = Count;
            ulong revision = Revision;
            ObjectId = null;
            Part = Count = 0;
            Revision = 1;
            string payload = Payload();
            ObjectId = id;
            Part = index;
            Count = count;
            Revision = revision;
            if (payload.Length > 1000000)
                return null;
            shape.Extra = new Dictionary<string, string>();
            for (int i = 0; i < payload.Length; i += 64000)
            {
                string key = i == 0 ? Key : Key + "/" + (i / 64000).ToString(System.Globalization.CultureInfo.InvariantCulture);
                shape.Extra[key] = payload.Substring(i, Math.Min(64000, payload.Length - i));
            }

            if (Kind == Tool.Glyph)
                shape.Extra["icc:glyph/v1"] = "1";
            if (Recognized)
                shape.Extra["icc:recognized/v1"] = "1";
            return shape;
        }

        internal static StrokeCollection Restore(UInkShape shape, UInkCoordinateMap map)
        {
            if (shape.Extra == null || !shape.Extra.TryGetValue(Key, out string payload))
                return null;
            if (shape.Extra.ContainsKey(Key + "/1"))
            {
                var joined = new System.Text.StringBuilder(payload);
                for (int i = 1; shape.Extra.TryGetValue(Key + "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), out string chunk); i++)
                {
                    if (joined.Length + chunk.Length > 1000000)
                        return null;
                    joined.Append(chunk);
                }

                payload = joined.ToString();
            }

            var d = Read(payload);
            if (d == null || d.Kind == Tool.Public || (d.Kind == Tool.Glyph && !shape.Extra.ContainsKey("icc:glyph/v1")))
                return null;
            // 私有配方只有在能再生相同公共块时才生效。窗口外的异常坐标和无限细分均走公共回退。
            if (!d.SafeNativeSize())
                return null;
            var check = d.PublicShape();
            if (check == null || !PublicBytes(check).AsSpan().SequenceEqual(PublicBytes(shape)))
                return null;
            d.Map(map, false);
            if (d.Width < DrawingAttributes.MinWidth || d.Width > DrawingAttributes.MaxWidth)
                return null;
            if (!d.SafeNativeSize())
                return null;
            var strokes = d.Native(d.Attributes());
            if (strokes.Count == 0 || strokes.Count != d.Members)
                return null;
            d.ObjectId = shape.Object?.Id ?? shape.Object?.Ref;
            d.Part = (int)(shape.Object?.PartIndex ?? 0);
            d.Count = (int)(shape.Object?.PartCount ?? 0);
            d.Revision = shape.Object?.Revision ?? 1;
            d.Attach(strokes, 0);
            return strokes;
        }

        private bool SafeNativeSize()
        {
            if (Array.Exists(Frame, v => !double.IsFinite(v) || Math.Abs(v) > 1e15) ||
                Array.Exists(Data, v => !double.IsFinite(v) || Math.Abs(v) > 1e15))
                return false;
            if (Kind == Tool.Dot || Kind == Tool.Dash)
            {
                double length = new Vector(Data[2] - Data[0], Data[3] - Data[1]).Length;
                if (Math.Ceiling(length / (Kind == Tool.Dot ? 8.28 : 13.8)) > 65536)
                    return false;
            }

            if (Kind == Tool.Parabola && (Data[3] < 0 || Data[3] > 500000))
                return false;
            if (Kind == Tool.Hyperbola && (Data[2] <= 0 || Data[2] > 1e12 || Data[3] <= 0 || Data[4] <= 0 || Data[5] < Data[2] ||
                Data[5] - Data[2] > 500000))
                return false;
            if (Kind == Tool.Hyperbola)
            {
                double expectedB = Data[6] == 1 ? Data[2] * Data[4] : Data[2] / Data[4];
                if (Math.Abs(Data[3]-expectedB) > Data[3]*1e-12 || Math.Abs(Data[7]) != 1)
                    return false;
            }
            if ((Kind == Tool.Ellipse || Kind == Tool.Arc || Kind == Tool.DashedArc ||
                Kind == Tool.Arrow || Kind == Tool.AxisArrow || Kind == Tool.Dash || Kind == Tool.Dot) && Data.Length != 4)
                return false;
            return Members <= 65536;
        }
    }
}
