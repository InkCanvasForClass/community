using System;
using System.Collections.Generic;
using System.Windows;

namespace Ink_Canvas.UInk
{
    internal sealed partial class IccShapeDescriptor
    {
        // 一条连续曲线对应两条原生半支。记录解析参数，避免把工具的 0.5 DIP 步长当成设备像素误差保证。
        internal static IccShapeDescriptor Parabola(Point center, double coefficient, double extent, bool vertical) => new()
        {
            Kind = Tool.Parabola,
            Data = new[]
            {
                center.X,
                center.Y,
                coefficient,
                extent,
                vertical ? 1d : 0d,
                0d
            }
        };
        internal static IccShapeDescriptor Hyperbola(Point center, double a, double b, double slope, double extent, bool horizontal, double side) => new()
        {
            Kind = Tool.Hyperbola,
            Data = new[]
            {
                center.X,
                center.Y,
                a,
                b,
                slope,
                extent,
                horizontal ? 1d : 0d,
                side
            }
        };
        private void NativeBranch(Action<List<Point>> append)
        {
            for (int half = 0; half < 2; half++)
            {
                var points = new List<Point>();
                if (Kind == Tool.Parabola)
                {
                    for (double i = 0; i <= Data[3]; i += 0.5)
                    {
                        double s = half == 0 ? i : -i, bend = -Data[2] * i * i;
                        points.Add(Data[4] == 1 ? new Point(Data[0] + s, Data[1] + bend) : new Point(Data[0] + bend, Data[1] + s));
                    }
                }
                else
                {
                    double a = Data[2], b = Data[3], k = Data[4];
                    for (double i = a; i <= Data[5]; i += 0.5)
                    {
                        double off = Math.Sqrt(Math.Abs(Data[6] == 1 ? k * k * i * i - b * b : i * i / k / k - b * b));
                        double v = half == 0 ? -off : off;
                        points.Add(Data[6] == 1 ? new Point(Data[0] + Data[7] * i, Data[1] + v) : new Point(Data[0] + v, Data[1] + Data[7] * i));
                    }
                }

                if (points.Count != 0)
                    append(points);
            }
        }

        private bool SampleBranch(Action<Point> add)
        {
            var matrix = Transform;
            bool parabola = Kind == Tool.Parabola;
            bool primaryX = parabola ? Data[4] == 1 : Data[6] == 1;
            var center = matrix.Transform(new Point(Data[0], Data[1]));
            var x = matrix.Transform(primaryX ? new Vector(1, 0) : new Vector(0, 1));
            var y = matrix.Transform(primaryX ? new Vector(0, 1) : new Vector(1, 0));
            double t, bound;
            if (parabola)
            {
                t = Math.Floor(Data[3] * 2) / 2;
                bound = 2 * Math.Abs(Data[2]) * y.Length;
            }
            else
            {
                double a = Data[2], b = Data[3];
                if (a <= 0 || b <= 0)
                    return false;
                double end = a + Math.Floor((Data[5] - a) * 2) / 2;
                t = Math.Acosh(Math.Max(1, end / a));
                bound = a * Math.Cosh(t) * x.Length + b * Math.Sinh(t) * y.Length;
            }

            // SHAPE-24：对二阶导数取上界，最大弦误差 ≤ M·h²/8。
            double segments = Math.Max(1, Math.Ceiling(2 * t * Math.Sqrt(bound / 2)));
            if (!double.IsFinite(segments) || segments > UInkBlockScanner.MaxContainer - 1)
                return false;
            for (int j = 0; j <= (int)segments; j++)
            {
                double s = t * (2.0 * j / segments - 1);
                add(parabola ? center + x * s - y * (Data[2] * s * s) : center + x * (Data[7] * Data[2] * Math.Cosh(s)) + y * (Data[3] * Math.Sinh(s)));
            }

            return true;
        }
    }
}
