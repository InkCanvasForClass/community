using System;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using static Ink_Canvas.UInk.IccShapeDescriptor;

namespace Ink_Canvas.UInk
{
    internal static class IccShapeTools
    {
        private static Stroke Line(DrawingAttributes da, Point a, Point b) => Between(Tool.Line, a, b).Preview(da)[0];
        internal static Stroke Rectangle(Point a, Point b, bool centered, DrawingAttributes da)
        {
            if (centered)
            {
                var start = b;
                b = a + (a - b);
                a = start;
            }

            var part = new IccShapeDescriptor
            {
                Kind = Tool.Rectangle,
                Data = new[]
                {
                    a.X,
                    a.Y,
                    a.X,
                    b.Y,
                    b.X,
                    b.Y,
                    b.X,
                    a.Y,
                    a.X,
                    a.Y
                }
            };
            return part.Preview(da)[0];
        }

        internal static StrokeCollection Parallel(Point iniP, Point endP, DrawingAttributes da)
        {
            var strokes = new StrokeCollection();
            var d = (endP - iniP).Length;
            if (d == 0)
                return strokes;
            var sinTheta = (iniP.Y - endP.Y) / d;
            var cosTheta = (endP.X - iniP.X) / d;
            var tanTheta = Math.Abs(sinTheta / cosTheta);
            double x = 25;
            if (Math.Abs(tanTheta) < 1.0 / 12)
            {
                sinTheta = 0;
                cosTheta = 1;
                endP.Y = iniP.Y;
            }

            if (tanTheta < 0.63 && tanTheta > 0.52) //30
            {
                sinTheta = sinTheta / Math.Abs(sinTheta) * 0.5;
                cosTheta = cosTheta / Math.Abs(cosTheta) * 0.866;
                endP.Y = iniP.Y - d * sinTheta;
                endP.X = iniP.X + d * cosTheta;
            }

            if (tanTheta < 1.08 && tanTheta > 0.92) //45
            {
                sinTheta = sinTheta / Math.Abs(sinTheta) * 0.707;
                cosTheta = cosTheta / Math.Abs(cosTheta) * 0.707;
                endP.Y = iniP.Y - d * sinTheta;
                endP.X = iniP.X + d * cosTheta;
            }

            if (tanTheta < 1.95 && tanTheta > 1.63) //60
            {
                sinTheta = sinTheta / Math.Abs(sinTheta) * 0.866;
                cosTheta = cosTheta / Math.Abs(cosTheta) * 0.5;
                endP.Y = iniP.Y - d * sinTheta;
                endP.X = iniP.X + d * cosTheta;
            }

            if (Math.Abs(cosTheta / sinTheta) < 1.0 / 12)
            {
                endP.X = iniP.X;
                sinTheta = 1;
                cosTheta = 0;
            }

            strokes.Add(Line(da, new Point(iniP.X - 3 * x * sinTheta, iniP.Y - 3 * x * cosTheta), new Point(endP.X - 3 * x * sinTheta, endP.Y - 3 * x * cosTheta)));
            strokes.Add(Line(da, new Point(iniP.X - x * sinTheta, iniP.Y - x * cosTheta), new Point(endP.X - x * sinTheta, endP.Y - x * cosTheta)));
            strokes.Add(Line(da, new Point(iniP.X + x * sinTheta, iniP.Y + x * cosTheta), new Point(endP.X + x * sinTheta, endP.Y + x * cosTheta)));
            strokes.Add(Line(da, new Point(iniP.X + 3 * x * sinTheta, iniP.Y + 3 * x * cosTheta), new Point(endP.X + 3 * x * sinTheta, endP.Y + 3 * x * cosTheta)));
            return strokes;
        }

        internal static StrokeCollection Axes(int mode, Point origin, Point end, bool ticks, DrawingAttributes da)
        {
            var strokes = new UInkStrokeCollection();
            double dx = end.X - origin.X, dy = end.Y - origin.Y;
            bool shortX = mode == 12 || mode == 14, shortY = mode == 13 || mode == 14;
            if ((shortX && Math.Abs(dx) < 0.01) || (shortY && Math.Abs(dy) < 0.01))
                return strokes;
            var xStart = new Point(shortX ? origin.X - Math.Sign(dx) * 25 : 2 * origin.X - end.X + 20, origin.Y);
            var yStart = new Point(origin.X, shortY ? origin.Y - Math.Sign(dy) * 25 : 2 * origin.Y - end.Y - 20);
            var xEnd = new Point(end.X, origin.Y);
            var yEnd = new Point(origin.X, end.Y);
            Point? z = null;
            if (mode == 17)
            {
                xStart = yStart = origin;
                xEnd.X = origin.X + Math.Abs(dx);
                yEnd.Y = origin.Y - Math.Abs(dy);
                double distance = (Math.Abs(dx) + Math.Abs(dy)) / 2;
                z = new Point(origin.X - distance / 1.76, origin.Y + distance / 1.76);
            }

            strokes.Add(Between(Tool.AxisArrow, xStart, xEnd).Preview(da));
            strokes.Add(Between(Tool.AxisArrow, yStart, yEnd).Preview(da));
            if (z.HasValue)
                strokes.Add(Between(Tool.AxisArrow, origin, z.Value).Preview(da));
            if (ticks)
                AddCoordinateUnitMarks(strokes, origin, xStart, xEnd, yStart, yEnd, da, z);
            return strokes;
        }

        private const double CoordinateCentimeterUnitLength = 37.7952755906;
        private static void AddCoordinateUnitMarks(UInkStrokeCollection strokes, Point origin, Point xAxisStart, Point xAxisEnd, Point yAxisStart, Point yAxisEnd, DrawingAttributes da, Point? zAxisEnd = null)
        {
            AddCoordinateAxisUnitMarks(da, strokes, origin, xAxisStart, xAxisEnd, CoordinateCentimeterUnitLength, new Vector(0, 1));
            AddCoordinateAxisUnitMarks(da, strokes, origin, yAxisStart, yAxisEnd, CoordinateCentimeterUnitLength, new Vector(1, 0));
            if (zAxisEnd is Point zEnd)
                AddCoordinateAxisUnitMarks(da, strokes, origin, origin, zEnd, CoordinateCentimeterUnitLength, new Vector(1, 1));
        }

        private static void AddCoordinateAxisUnitMarks(DrawingAttributes da, UInkStrokeCollection strokes, Point origin, Point axisStart, Point axisEnd, double unitLength, Vector tickDirection)
        {
            var axisVector = axisEnd - origin;
            var axisLength = axisVector.Length;
            if (axisLength < 0.01)
                return;
            axisVector.Normalize();
            if (tickDirection.Length < 0.01)
                tickDirection = new Vector(-axisVector.Y, axisVector.X);
            tickDirection.Normalize();
            for (var distance = unitLength; distance <= axisLength; distance += unitLength)
            {
                var positiveUnitPoint = origin + axisVector * distance;
                if (IsPointOnSegment(positiveUnitPoint, axisStart, axisEnd))
                    strokes.AppendNew(Line(da, positiveUnitPoint - tickDirection * 5, positiveUnitPoint + tickDirection * 5));
                var negativeUnitPoint = origin - axisVector * distance;
                if (IsPointOnSegment(negativeUnitPoint, axisStart, axisEnd))
                    strokes.AppendNew(Line(da, negativeUnitPoint - tickDirection * 5, negativeUnitPoint + tickDirection * 5));
            }
        }

        private static bool IsPointOnSegment(Point point, Point segmentStart, Point segmentEnd)
        {
            const double tolerance = 0.5;
            return point.X >= Math.Min(segmentStart.X, segmentEnd.X) - tolerance && point.X <= Math.Max(segmentStart.X, segmentEnd.X) + tolerance && point.Y >= Math.Min(segmentStart.Y, segmentEnd.Y) - tolerance && point.Y <= Math.Max(segmentStart.Y, segmentEnd.Y) + tolerance;
        }

        private static Stroke Focus(Point p, DrawingAttributes da) =>
            new Stroke(new StylusPointCollection { new StylusPoint(p.X, p.Y, 1) }, da.Clone());

        internal static StrokeCollection EllipseWithFoci(Point start, Point end, DrawingAttributes da)
        {
            double a = Math.Abs(end.X - start.X), b = Math.Abs(end.Y - start.Y);
            var axes = new Vector(a, b);
            var strokes = Between(Tool.Ellipse, start - axes, start + axes).Preview(da);
            if (a == b) return strokes;
            double c = Math.Sqrt(Math.Abs(a * a - b * b));
            // HEAD 横轴焦点先右后左，纵轴焦点先上后下。
            var delta = a > b ? new Vector(c, 0) : new Vector(0, -c);
            strokes.Add(Focus(start + delta, da));
            strokes.Add(Focus(start - delta, da));
            return strokes;
        }

        internal static StrokeCollection ParabolaPreview(int mode, Point start, Point end, DrawingAttributes da)
        {
            double dx = end.X - start.X, dy = end.Y - start.Y;
            if (Math.Abs(dx) < 0.01 || Math.Abs(dy) < 0.01) return new StrokeCollection();
            bool vertical = mode == 20;
            double p = dy * dy / (-2 * dx);
            double coefficient = mode == 22 ? 0.5 / p : vertical ? -dy / (dx * dx) : -dx / (dy * dy);
            var strokes = Parabola(start, coefficient, Math.Abs(vertical ? dx : dy), vertical).Preview(da);
            if (mode == 22) strokes.Add(Focus(new Point(start.X - p / 2, start.Y), da));
            return strokes;
        }

        internal static StrokeCollection HyperbolaAsymptotes(Point start, Point end, DrawingAttributes da)
        {
            var opposite = new Point(2 * start.X - end.X, 2 * start.Y - end.Y);
            return new StrokeCollection
            {
                Between(Tool.Dash, opposite, end).Preview(da),
                Between(Tool.Dash, new Point(opposite.X, end.Y), new Point(end.X, opposite.Y)).Preview(da)
            };
        }

        internal static StrokeCollection HyperbolaPreview(int mode, Point start, Point end, double slope,
            StrokeCollection asymptotes, DrawingAttributes da)
        {
            double dx = end.X - start.X, dy = end.Y - start.Y;
            bool horizontal = Math.Abs(dy / dx) < slope;
            double a = Math.Sqrt(Math.Abs(horizontal ? dx * dx - dy * dy / (slope * slope)
                : dy * dy - dx * dx * (slope * slope)));
            double b = horizontal ? a * slope : a / slope;
            // 保留第一步的原 Stroke 引用，收尾时从预览与撤回组中同步移除。
            var strokes = new StrokeCollection();
            if (asymptotes != null) strokes.Add(asymptotes);
            foreach (double side in new[] { 1d, -1d })
                strokes.Add(Hyperbola(start, a, b, slope, Math.Abs(horizontal ? dx : dy), horizontal, side).Preview(da));
            if (mode == 25)
            {
                double c = Math.Sqrt(a * a + b * b);
                var delta = horizontal ? new Vector(c, 0) : new Vector(0, c);
                strokes.Add(Focus(start + delta, da));
                strokes.Add(Focus(start - delta, da));
            }
            return strokes;
        }

        internal static StrokeCollection TangentEllipse(Point start, Point end, DrawingAttributes da)
        {
            var strokes = Between(Tool.Arc, start, end, 1).Preview(da);
            // HEAD 只保护实半弧；虚半弧仍允许参与 WinRT 识别。
            strokes[0].AddPropertyData(Helpers.ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
            strokes.Add(Between(Tool.DashedArc, start, end, 2).Preview(da));
            Commit(strokes, 4);
            return strokes;
        }

        internal static StrokeCollection Solid(bool cylinder, Point start, Point end, DrawingAttributes da)
        {
            var strokes = new StrokeCollection();
            double top = Math.Min(start.Y, end.Y), bottom = Math.Max(start.Y, end.Y);
            double ry = Math.Abs(end.X - start.X) / 2.646 / 2;
            if (cylinder)
                strokes.Add(Between(Tool.Ellipse, new Point(start.X, top - ry), new Point(end.X, top + ry)).Preview(da));
            var a = new Point(start.X, bottom - ry);
            var b = new Point(end.X, bottom + ry);
            strokes.Add(Between(Tool.Arc, a, b, 1).Preview(da));
            strokes.Add(Between(Tool.DashedArc, a, b, 2).Preview(da));
            double mid = (start.X + end.X) / 2;
            strokes.Add(Line(da, new Point(cylinder ? start.X : mid, top), new Point(start.X, bottom)));
            strokes.Add(Line(da, new Point(cylinder ? end.X : mid, top), new Point(end.X, bottom)));
            return strokes;
        }

        internal static StrokeCollection CuboidFront(Point a, Point b, DrawingAttributes da) => new()
        {
            Line(da, a, new Point(a.X, b.Y)),
            Line(da, new Point(a.X, b.Y), b),
            Line(da, b, new Point(b.X, a.Y)),
            Line(da, a, new Point(b.X, a.Y))
        };
        internal static StrokeCollection CuboidBack(Point a, Point b, double depth, DrawingAttributes da)
        {
            var d = new Vector(depth, -depth);
            var tr = new Point(b.X, a.Y);
            var bl = new Point(a.X, b.Y);
            var strokes = new StrokeCollection();
            strokes.Add(Line(da, a + d, tr + d));
            strokes.Add(Between(Tool.Dash, bl + d, b + d).Preview(da));
            strokes.Add(Line(da, a, a + d));
            strokes.Add(Line(da, tr, tr + d));
            strokes.Add(Between(Tool.Dash, bl, bl + d).Preview(da));
            strokes.Add(Line(da, b, b + d));
            strokes.Add(Between(Tool.Dash, a + d, bl + d).Preview(da));
            strokes.Add(Line(da, tr + d, b + d));
            return strokes;
        }
    }
}
