using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    // Data 使用工具创建时的 DIP；Frame 将这些点映射至当前 DIP（写文件时为 Device px）。
    internal sealed partial class IccShapeDescriptor
    {
        internal static readonly Guid FocusProperty = new("828f897d-2a4d-4801-a54a-7b133abdc750");
        internal const string Key = "icc:shape/v1";
        internal static readonly Guid Property = new("94b50dc7-4e62-4c68-a62b-a7e07e615a87");
        internal enum Tool
        {
            Path,
            Line,
            Polygon,
            Rectangle,
            Ellipse,
            Arrow,
            AxisArrow,
            Dash,
            Dot,
            Arc,
            DashedArc,
            Parabola,
            Hyperbola,
            Glyph,
            Public
        }

        public Tool Kind { get; set; }
        public double[] Data { get; set; }
        public double[] Frame { get; set; } = new double[]
        {
            1,
            0,
            0,
            1,
            0,
            0
        };
        public byte[] PublicBlock { get; set; }
        public int ArcMask { get; set; } = 3;
        public double Width { get; set; }
        public uint Argb { get; set; }
        public bool IgnorePressure { get; set; }
        public bool Fit { get; set; }
        public float Pressure { get; set; } = 0.5f;
        public float[] Pressures { get; set; }
        public bool Recognized { get; set; }
        public string ObjectId { get; set; }
        public ulong Revision { get; set; } = 1;
        internal bool Edited { get; set; }
        public int Part { get; set; }
        public int Count { get; set; }
        public int Members { get; set; } = 1;

        internal static IccShapeDescriptor Between(Tool kind, Point a, Point b, int mask = 3) => new()
        {
            Kind = kind,
            Data = new[]
            {
                a.X,
                a.Y,
                b.X,
                b.Y
            },
            ArcMask = mask
        };
        internal static IccShapeDescriptor Path(Stroke s, Tool kind)
        {
            var points = s.StylusPoints;
            var data = new double[points.Count * 2];
            for (int i = 0; i < points.Count; i++)
            {
                data[2 * i] = points[i].X;
                data[2 * i + 1] = points[i].Y;
            }

            return new IccShapeDescriptor
            {
                Kind = kind,
                Data = data
            };
        }

        internal Matrix Transform => new(Frame[0], Frame[1], Frame[2], Frame[3], Frame[4], Frame[5]);

        internal void Apply(Matrix m)
        {
            var result = Transform;
            result.Append(m);
            Frame = new[]
            {
                result.M11,
                result.M12,
                result.M21,
                result.M22,
                result.OffsetX,
                result.OffsetY
            };
        }

        internal bool CaptureStyle(Stroke s)
        {
            var da = s.DrawingAttributes;
            if (Kind == Tool.Glyph)
            {
                Width = Math.Clamp(
                    Math.Max(da.Width, da.Height),
                    DrawingAttributes.MinWidth,
                    DrawingAttributes.MaxWidth);
                IgnorePressure = true;
                Fit = false;
                var gc = da.Color;
                byte alpha = gc.A;
                if (s.ContainsPropertyData(UInkConversion.ImportedOpacityGuid)
                    && s.GetPropertyData(UInkConversion.ImportedOpacityGuid) is float imported
                    && float.IsFinite(imported))
                {
                    alpha = (byte)Math.Clamp((int)Math.Round(imported * 255f), 0, 255);
                }
                else if (da.IsHighlighter && alpha == 255)
                {
                    alpha = 128;
                }
                Argb = ((uint)alpha << 24) | ((uint)gc.R << 16) | ((uint)gc.G << 8) | gc.B;
                Pressure = s.StylusPoints.Count > 0 ? s.StylusPoints[0].PressureFactor : 0.5f;
                Recognized = s.ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid);
                return true;
            }
            if (da.Width != da.Height || da.StylusTip != StylusTip.Ellipse || da.IsHighlighter ||
                !da.StylusTipTransform.IsIdentity || UInkConversion.IsLogicalHighlighter(s))
                return false;
            Width = da.Width;
            IgnorePressure = da.IgnorePressure;
            Fit = da.FitToCurve;
            var c = da.Color;
            Argb = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            Pressure = s.StylusPoints[0].PressureFactor;
            Recognized = s.ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid);
            return true;
        }

        internal DrawingAttributes Attributes() => new()
        {
            Width = Width,
            Height = Width,
            IgnorePressure = IgnorePressure,
            FitToCurve = Fit,
            Color = Color.FromArgb((byte)(Argb >> 24), (byte)(Argb >> 16), (byte)(Argb >> 8), (byte)Argb)
        };
        internal static IccShapeDescriptor Read(string json)
        {
            if (json == null || json.Length > UInkBlockScanner.MaxObject || !json.StartsWith(Key + " ", StringComparison.Ordinal))
                return null;
            try
            {
                var d = JsonSerializer.Deserialize<IccShapeDescriptor>(json.Substring(Key.Length + 1));
                if (d?.Data == null || d.Data.Length < 4 || (d.Data.Length & 1) != 0 || d.Frame?.Length != 6 || d.Members < 1 ||
                    d.ArcMask < 1 || d.ArcMask > 3 || !Enum.IsDefined(typeof(Tool), d.Kind) || d.Width <= 0 || d.Pressure < 0 ||
                    d.Pressure > 1 || (d.Kind == Tool.Parabola && d.Data.Length != 6) ||
                    (d.Kind == Tool.Hyperbola && d.Data.Length != 8))
                    return null;
                if (d.Pressures != null && (!d.IgnorePressure || d.Pressures.Length != d.Data.Length / 2 ||
                    (d.Kind != Tool.Line && d.Kind != Tool.Polygon && d.Kind != Tool.Rectangle) ||
                    Array.Exists(d.Pressures, v => !(v >= 0 && v <= 1))))
                    return null;
                if (Array.Exists(d.Data, v => !double.IsFinite(v)) || Array.Exists(d.Frame, v => !double.IsFinite(v)) ||
                    !double.IsFinite(d.Width))
                    return null;
                if (d.ObjectId != null && (!Guid.TryParseExact(d.ObjectId, "D", out Guid id) || id == Guid.Empty || d.Count < 0 ||
                    d.Part < 0 || d.Revision == 0 && d.Part == 0))
                    return null;
                return d;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal string Payload() => Key + " " + JsonSerializer.Serialize(this);
        internal static void CopyProperties(Stroke source, Stroke copy)
        {
            if (source.ContainsPropertyData(FocusProperty)) copy.AddPropertyData(FocusProperty, true);
            if (source.ContainsPropertyData(Property))
                copy.AddPropertyData(Property, source.GetPropertyData(Property));
            if (source.ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid))
                copy.AddPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
        }

        internal void Attach(StrokeCollection strokes, int index)
        {
            strokes[index].AddPropertyData(Property, Payload());
            // 从属笔画仅存部件内序号；首笔被擦除后不能单独恢复旧图形。
            for (int i = 1; i < Members; i++)
                strokes[index + i].AddPropertyData(Property, i);
        }

        internal static List<Point> EllipsePoints(Point st, Point ed, bool top, bool bottom)
        {
            var points = new List<Point>();
            if ((!top && !bottom) || !double.IsFinite(st.X) || !double.IsFinite(st.Y) || !double.IsFinite(ed.X) || !double.IsFinite(ed.Y))
                return points;
            AddArc(points, st, ed, bottom ? 0 : Math.PI, top ? 2 * Math.PI : Math.PI);
            return points;
        }

        private static void AddArc(List<Point> points, Point st, Point ed, double from, double to)
        {
            for (double angle = from; angle <= to; angle += 0.01)
                points.Add(new Point((st.X + ed.X) / 2 + (ed.X - st.X) / 2 * Math.Cos(angle), (st.Y + ed.Y) / 2 + (ed.Y - st.Y) / 2 * Math.Sin(angle)));
        }

        internal StrokeCollection Native(DrawingAttributes da)
        {
            if (Kind == Tool.Public)
                return NativePublic(da);
            var result = new UInkStrokeCollection();
            var m = Transform;
            var a = new Point(Data[0], Data[1]);
            var b = new Point(Data[2], Data[3]);
            void Add(List<Point> points)
            {
                var stylus = new StylusPointCollection(points.Count);
                for (int i = 0; i < points.Count; i++)
                {
                    Point p = m.Transform(points[i]);
                    stylus.Add(new StylusPoint(p.X, p.Y, Pressures == null ? Pressure : Pressures[i]));
                }

                result.AppendNew(new Stroke(stylus, da.Clone()));
            }

            if (Kind == Tool.Dash || Kind == Tool.Dot)
            {
                var delta = b - a;
                double length = delta.Length;
                if (length == 0)
                    return result;
                delta /= length;
                double step = Kind == Tool.Dot ? 3 : 5;
                for (double s = 0; s < length; s += step * 2.76)
                {
                    var points = new List<Point>
                    {
                        a + delta * s
                    };
                    if (Kind == Tool.Dash)
                        points.Add(a + delta * Math.Min(s + step, length));
                    Add(points);
                }
            }
            else if (Kind == Tool.DashedArc)
            {
                if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(b.X) || !double.IsFinite(b.Y))
                    return result;
                for (int half = 0; half < 2; half++)
                {
                    if ((ArcMask & (1 << half)) == 0)
                        continue;
                    for (double i = half; i < half + 1; i += 0.05 * 1.66)
                    {
                        var points = new List<Point>();
                        AddArc(points, a, b, Math.PI * i, Math.PI * (i + 0.05));
                        Add(points);
                    }
                }
            }
            else if (Kind == Tool.Ellipse || Kind == Tool.Arc)
                Add(EllipsePoints(a, b, (ArcMask & 2) != 0, (ArcMask & 1) != 0));
            else if (Kind == Tool.Arrow || Kind == Tool.AxisArrow)
            {
                double w = Kind == Tool.Arrow ? 15 : 20, h = Kind == Tool.Arrow ? 10 : 7;
                double theta = Math.Atan2(a.Y - b.Y, a.X - b.X);
                var along = new Vector(Math.Cos(theta), Math.Sin(theta));
                var normal = new Vector(-along.Y, along.X);
                Add(new List<Point> { a, b, b + along * w + normal * h, b, b + along * w - normal * h });
            }
            else if (Kind == Tool.Parabola || Kind == Tool.Hyperbola)
                NativeBranch(Add);
            else if (Kind == Tool.Glyph)
            {
                var geometry = GlyphGeometry();
                var glyph = FilledGlyphStroke.FromPolygon(geometry, da);
                if (glyph != null)
                    result.AppendNew(glyph);
            }
            else
            {
                var points = new List<Point>(Data.Length / 2);
                for (int i = 0; i < Data.Length; i += 2)
                    points.Add(new Point(Data[i], Data[i + 1]));
                Add(points);
            }

            if (Recognized)
                foreach (var s in result)
                    s.AddPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
            return result;
        }

        private StreamGeometry GlyphGeometry()
        {
            var g = new StreamGeometry
            {
                FillRule = FillRule.Nonzero
            };
            using var ctx = g.Open();
            var matrix = Transform;
            ctx.BeginFigure(matrix.Transform(new Point(Data[0], Data[1])), true, true);
            for (int i = 2; i < Data.Length; i += 2)
                ctx.LineTo(matrix.Transform(new Point(Data[i], Data[i + 1])), true, false);
            ctx.Close();
            if (g.CanFreeze) g.Freeze();
            return g;
        }
    }
}
