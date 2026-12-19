using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;

namespace InkCanvas.WinRTRecognition.Tests
{
    internal sealed record RecognitionSample(string Id, string Expected, StrokeCollection Strokes, bool IsControl = false);

    internal static class RecognitionSamples
    {
        public static IEnumerable<RecognitionSample> Shapes()
        {
            var paths = new (string Expected, IEnumerable<Point> Path)[]
            {
                ("Circle", Ellipse(55, 55, 96)),
                ("Ellipse", Ellipse(75, 37, 96)),
                ("Rectangle", RectanglePath()),
                ("Square", Polyline((0, 0), (92, 0), (92, 92), (0, 92), (0, 0))),
                ("Triangle", Polyline((52, 0), (120, 105), (0, 105), (52, 0)))
            };

            foreach (var (expected, path) in paths)
            {
                var points = path.ToArray();
                yield return new RecognitionSample($"{expected}/reference", expected, Ink(points), IsControl: true);
                yield return new RecognitionSample($"{expected}/small-reversed", expected,
                    Ink(points.Reverse(), scale: 0.55, offsetX: 24, offsetY: 40));
                yield return new RecognitionSample($"{expected}/large-jitter", expected,
                    Ink(points, scale: 1.65, offsetX: 85, offsetY: 29, jitter: 1.5));
                yield return new RecognitionSample($"{expected}/small-gap", expected,
                    Ink(points.Take(points.Length - 3), offsetX: 30, offsetY: 95));
            }
        }

        public static StrokeCollection Circle(int segments = 96) => Ink(Ellipse(55, 55, segments));

        public static StrokeCollection Rectangle() => Ink(RectanglePath());

        private static IEnumerable<Point> RectanglePath() => Polyline((0, 0), (148, 0), (148, 82), (0, 82), (0, 0));

        public static IEnumerable<RecognitionSample> Digits()
        {
            yield return new RecognitionSample("digits/123", "123", DigitInk("123"), IsControl: true);
            yield return new RecognitionSample("digits/42", "42", DigitInk("42"));
            yield return new RecognitionSample("digits/321-small", "321", DigitInk("321", scale: 0.65));
            yield return new RecognitionSample("digits/24-large", "24", DigitInk("24", scale: 1.35));
        }

        public static IEnumerable<RecognitionSample> SimplifiedChinese()
        {
            yield return Glyph("中", true,
                [(10, 17), (11, 43)], [(10, 18), (55, 16), (52, 43)], [(11, 42), (52, 41)], [(32, 3), (31, 61)]);
            yield return Glyph("大", false,
                [(5, 22), (58, 19)], [(34, 4), (31, 28), (25, 42), (14, 53), (4, 57)], [(31, 29), (41, 44), (59, 58)]);
            yield return Glyph("木", false,
                [(6, 20), (57, 18)], [(32, 4), (31, 61)], [(30, 24), (22, 37), (5, 51)], [(33, 25), (44, 38), (60, 51)]);
            yield return Glyph("山", false,
                [(32, 5), (32, 50)], [(10, 22), (9, 52), (55, 49)], [(55, 20), (56, 54)]);
            yield return Glyph("小", false,
                [(32, 5), (32, 53), (29, 57), (22, 53)], [(18, 25), (12, 37), (5, 45)], [(45, 26), (54, 36), (60, 46)]);
            yield return Glyph("水", false,
                [(32, 4), (32, 54), (29, 58), (21, 53)], [(5, 26), (21, 23), (17, 36), (6, 47)],
                [(50, 14), (38, 27)], [(34, 27), (44, 43), (59, 53)]);
        }

        public static StrokeCollection DigitInk(string digits, double scale = 1, double offsetX = 16, double offsetY = 16)
        {
            var strokes = new StrokeCollection();
            foreach (char digit in digits)
            {
                var path = digit switch
                {
                    '1' => Polyline((1, 13), (12, 5), (12, 44)),
                    '2' => Polyline((2, 14), (6, 8), (13, 5), (20, 7), (24, 12), (23, 19), (17, 27), (2, 44), (25, 44)),
                    '3' => Polyline((2, 8), (10, 5), (19, 6), (23, 11), (23, 17), (17, 23), (10, 24),
                        (17, 25), (23, 30), (25, 36), (21, 42), (13, 45), (5, 44), (1, 41)),
                    '4' => Polyline((19, 5), (1, 31), (26, 31), (19, 31), (19, 13), (19, 45)),
                    _ => throw new ArgumentOutOfRangeException(nameof(digits))
                };
                strokes.Add(CreateStroke(path, scale, offsetX, offsetY));
                offsetX += (digit == '1' ? 19 : 32) * scale;
            }
            return strokes;
        }

        private static RecognitionSample Glyph(string expected, bool control, params (double X, double Y)[][] paths) =>
            new($"zh-CN/{expected}", expected,
                new StrokeCollection(paths.Select(path => CreateStroke(Polyline(path), 1, 20, 20))), control);

        private static StrokeCollection Ink(IEnumerable<Point> path, double scale = 1,
            double offsetX = 32, double offsetY = 32, double jitter = 0) =>
            new() { CreateStroke(path, scale, offsetX, offsetY, jitter) };

        private static Stroke CreateStroke(IEnumerable<Point> path, double scale, double offsetX, double offsetY, double jitter = 0)
        {
            var points = new StylusPointCollection();
            int i = 0;
            foreach (var point in path)
            {
                points.Add(new StylusPoint(
                    offsetX + point.X * scale + jitter * Math.Sin(i * 0.61),
                    offsetY + point.Y * scale + jitter * Math.Sin(i * 0.43)));
                i++;
            }
            return new Stroke(points, new DrawingAttributes { Width = 2, Height = 2 });
        }

        private static IEnumerable<Point> Ellipse(double rx, double ry, int segments)
        {
            for (int i = 0; i <= segments; i++)
            {
                double angle = Math.Tau * i / segments;
                yield return new Point(rx + rx * Math.Cos(angle), ry + ry * Math.Sin(angle));
            }
        }

        private static IEnumerable<Point> Polyline(params (double X, double Y)[] vertices)
        {
            yield return new Point(vertices[0].X, vertices[0].Y);
            for (int i = 1; i < vertices.Length; i++)
            {
                var (x, y) = vertices[i - 1];
                double dx = vertices[i].X - x;
                double dy = vertices[i].Y - y;
                int segments = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / 3));
                for (int j = 1; j <= segments; j++)
                    yield return new Point(x + dx * j / segments, y + dy * j / segments);
            }
        }
    }
}
