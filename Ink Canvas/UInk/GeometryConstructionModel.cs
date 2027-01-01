using System;
using System.Collections.Generic;
using System.Windows;

namespace Ink_Canvas.UInk
{
    internal enum GeometryConstructionKind
    {
        Coordinate2D,
        Coordinate3D,
        Sine,
        Cosine,
        Tangent,
        Ellipse,
        Parabola,
        Hyperbola,
        Cylinder,
        Cone,
        Frustum,
        Sphere,
        Prism,
        Pyramid,
        Box
    }

    internal sealed class GeometryConstructionPath
    {
        internal GeometryConstructionPath(List<Point> points, bool dashed = false)
        {
            Points = points ?? new List<Point>();
            Dashed = dashed;
        }

        internal List<Point> Points { get; }
        internal bool Dashed { get; }
    }

    internal static class GeometryConstructionModel
    {
        private const double Unit = 38.0;

        internal static List<GeometryConstructionPath> Build(
            GeometryConstructionKind kind, IReadOnlyList<Point> handles, int polygonSides = 6, bool showTicks = true, int coordinateVariant = 11)
        {
            var paths = new List<GeometryConstructionPath>();
            if (handles == null) return paths;

            switch (kind)
            {
                case GeometryConstructionKind.Coordinate2D:
                    if (handles.Count >= 3) BuildCoordinate2D(paths, handles[0], handles[1], handles[2], showTicks, coordinateVariant);
                    break;
                case GeometryConstructionKind.Coordinate3D:
                    if (handles.Count >= 4) BuildCoordinate3D(paths, handles[0], handles[1], handles[2], handles[3], showTicks, coordinateVariant);
                    break;
                case GeometryConstructionKind.Sine:
                case GeometryConstructionKind.Cosine:
                case GeometryConstructionKind.Tangent:
                    if (handles.Count >= 3) BuildFunction(paths, kind, handles[0], handles[1], handles[2], showTicks);
                    break;
                case GeometryConstructionKind.Ellipse:
                    if (handles.Count >= 3) BuildEllipse(paths, handles[0], handles[1], handles[2]);
                    break;
                case GeometryConstructionKind.Parabola:
                    if (handles.Count >= 2) BuildParabola(paths, handles[0], handles[1]);
                    break;
                case GeometryConstructionKind.Hyperbola:
                    if (handles.Count >= 3) BuildHyperbola(paths, handles[0], handles[1], handles[2]);
                    break;
                case GeometryConstructionKind.Cylinder:
                    if (handles.Count >= 3) BuildCylinder(paths, handles[0], handles[1], handles[2]);
                    break;
                case GeometryConstructionKind.Cone:
                    if (handles.Count >= 3) BuildCone(paths, handles[0], handles[1], handles[2]);
                    break;
                case GeometryConstructionKind.Frustum:
                    if (handles.Count >= 4) BuildFrustum(paths, handles[0], handles[1], handles[2], handles[3]);
                    break;
                case GeometryConstructionKind.Sphere:
                    if (handles.Count >= 2) BuildSphere(paths, handles[0], handles[1]);
                    break;
                case GeometryConstructionKind.Prism:
                    if (handles.Count >= 3) BuildPrism(paths, handles[0], handles[1], handles[2], Math.Max(3, Math.Min(12, polygonSides)));
                    break;
                case GeometryConstructionKind.Pyramid:
                    if (handles.Count >= 3) BuildPyramid(paths, handles[0], handles[1], handles[2], Math.Max(3, Math.Min(12, polygonSides)));
                    break;
                case GeometryConstructionKind.Box:
                    if (handles.Count >= 4) BuildBox(paths, handles[0], handles[1], handles[2], handles[3]);
                    break;
            }

            paths.RemoveAll(path => path.Points == null || path.Points.Count < 2 ||
                path.Points.Exists(p => !IsFinite(p.X) || !IsFinite(p.Y)));
            return paths;
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static void Add(List<GeometryConstructionPath> paths, IEnumerable<Point> points, bool dashed = false)
        {
            paths.Add(new GeometryConstructionPath(new List<Point>(points), dashed));
        }

        private static void Line(List<GeometryConstructionPath> paths, Point a, Point b, bool dashed = false)
        {
            if ((b - a).Length > 0.5) Add(paths, new[] { a, b }, dashed);
        }

        private static void Arrow(List<GeometryConstructionPath> paths, Point start, Point end)
        {
            Line(paths, start, end);
            Vector direction = end - start;
            if (direction.Length < 1) return;
            direction.Normalize();
            Vector normal = new Vector(-direction.Y, direction.X);
            Point root = end - direction * 13;
            Line(paths, end, root + normal * 6);
            Line(paths, end, root - normal * 6);
        }

        private static Vector UnitVector(Vector vector, Vector fallback)
        {
            if (vector.Length < 0.001) vector = fallback;
            if (vector.Length < 0.001) vector = new Vector(1, 0);
            vector.Normalize();
            return vector;
        }

        private static Vector Perpendicular(Vector vector) => new Vector(-vector.Y, vector.X);

        private static void AddAxis(List<GeometryConstructionPath> paths, Point origin, Vector direction,
            double positiveLength, double negativeLength, Vector tickDirection, bool ticks)
        {
            Vector axis = UnitVector(direction, new Vector(1, 0));
            Vector tick = UnitVector(tickDirection, Perpendicular(axis));
            Point start = origin - axis * Math.Max(0, negativeLength);
            Point end = origin + axis * Math.Max(0, positiveLength);
            Arrow(paths, start, end);
            if (!ticks) return;
            double limit = Math.Max(positiveLength, negativeLength);
            for (double distance = Unit; distance < limit; distance += Unit)
            {
                if (distance <= positiveLength)
                {
                    Point p = origin + axis * distance;
                    Line(paths, p - tick * 5, p + tick * 5);
                }
                if (distance <= negativeLength)
                {
                    Point p = origin - axis * distance;
                    Line(paths, p - tick * 5, p + tick * 5);
                }
            }
        }

        private static void BuildCoordinate2D(List<GeometryConstructionPath> paths, Point origin,
            Point xEnd, Point yEnd, bool ticks, int coordinateVariant)
        {
            Vector x = xEnd - origin;
            Vector y = yEnd - origin;
            bool positiveXOnly = coordinateVariant == 12 || coordinateVariant == 14;
            bool positiveYOnly = coordinateVariant == 13 || coordinateVariant == 14;
            double negativeX = positiveXOnly ? 0 : x.Length * 0.45;
            double negativeY = positiveYOnly ? 0 : y.Length * 0.45;
            AddAxis(paths, origin, x, x.Length, negativeX, Perpendicular(UnitVector(x, new Vector(1, 0))), ticks);
            AddAxis(paths, origin, y, y.Length, negativeY, Perpendicular(UnitVector(y, new Vector(0, -1))), ticks);
        }

        private static void BuildCoordinate3D(List<GeometryConstructionPath> paths, Point origin,
            Point xEnd, Point yEnd, Point zEnd, bool ticks, int coordinateVariant)
        {
            Vector x = xEnd - origin;
            Vector y = yEnd - origin;
            Vector z = zEnd - origin;
            // The existing coordinate-system 5 button draws all three axes
            // from the origin into their positive directions.
            double negativeLength = coordinateVariant == 17 ? 0 : 0.28;
            AddAxis(paths, origin, x, x.Length, x.Length * negativeLength, Perpendicular(UnitVector(x, new Vector(1, 0))), ticks);
            AddAxis(paths, origin, y, y.Length, y.Length * negativeLength, Perpendicular(UnitVector(y, new Vector(0, 1))), ticks);
            AddAxis(paths, origin, z, z.Length, z.Length * negativeLength, Perpendicular(UnitVector(z, new Vector(0, -1))), ticks);
        }

        private static void BuildFunction(List<GeometryConstructionPath> paths, GeometryConstructionKind kind,
            Point origin, Point xEnd, Point amplitudePoint, bool ticks)
        {
            Vector xAxis = xEnd - origin;
            double width = xAxis.Length;
            if (width < 8) return;
            Vector u = UnitVector(xAxis, new Vector(1, 0));
            Vector v = Perpendicular(u);
            double signedAmplitude = Vector.Multiply(amplitudePoint - origin, v);
            if (signedAmplitude < 0) v = v * -1;
            double amplitude = Math.Abs(signedAmplitude);
            if (amplitude < 3) return;

            AddAxis(paths, origin, u, width, width, v, ticks);
            AddAxis(paths, origin, v, amplitude * 1.7, amplitude * 1.7, u, ticks);

            const int samples = 360;
            const double domain = Math.PI * 4;
            var current = new List<Point>();
            for (int i = 0; i <= samples; i++)
            {
                double t = -domain + 2 * domain * i / samples;
                double value;
                if (kind == GeometryConstructionKind.Sine) value = Math.Sin(t);
                else if (kind == GeometryConstructionKind.Cosine) value = Math.Cos(t);
                else
                {
                    double cosine = Math.Cos(t);
                    if (Math.Abs(cosine) < 0.10)
                    {
                        if (current.Count > 1) Add(paths, current);
                        current = new List<Point>();
                        continue;
                    }
                    value = Math.Tan(t);
                    value = Math.Max(-3.2, Math.Min(3.2, value));
                }

                double x = width * t / domain;
                Point point = origin + u * x + v * (amplitude * value);
                current.Add(point);
            }
            if (current.Count > 1) Add(paths, current);
        }

        private static void BuildEllipse(List<GeometryConstructionPath> paths, Point center,
            Point majorAxisEnd, Point focus)
        {
            Vector major = majorAxisEnd - center;
            double a = major.Length;
            if (a < 4) return;
            Vector u = UnitVector(major, new Vector(1, 0));
            Vector v = Perpendicular(u);
            double c = Math.Abs(Vector.Multiply(focus - center, u));
            c = Math.Min(c, a * 0.97);
            double b = Math.Sqrt(Math.Max(1, a * a - c * c));
            var ellipse = new List<Point>();
            for (int i = 0; i <= 180; i++)
            {
                double angle = 2 * Math.PI * i / 180;
                ellipse.Add(center + u * (a * Math.Cos(angle)) + v * (b * Math.Sin(angle)));
            }
            Add(paths, ellipse);
            Line(paths, center - u * a, center + u * a, true);
            AddFocusMark(paths, center + u * c);
            AddFocusMark(paths, center - u * c);
        }

        private static void BuildParabola(List<GeometryConstructionPath> paths, Point vertex, Point focus)
        {
            Vector focal = focus - vertex;
            double p = focal.Length;
            if (p < 3) return;
            Vector u = UnitVector(focal, new Vector(0, -1));
            Vector v = Perpendicular(u);
            Line(paths, vertex - u * p * 1.5, vertex + u * p * 3.5, true);
            AddFocusMark(paths, focus);
            var curve = new List<Point>();
            double range = Math.Max(100, Math.Min(360, p * 4));
            for (int i = 0; i <= 240; i++)
            {
                double s = -range + 2 * range * i / 240;
                curve.Add(vertex + u * (s * s / (4 * p)) + v * s);
            }
            Add(paths, curve);
        }

        private static void BuildHyperbola(List<GeometryConstructionPath> paths, Point center,
            Point vertex, Point conjugateEnd)
        {
            Vector major = vertex - center;
            Vector conjugate = conjugateEnd - center;
            double a = major.Length;
            if (a < 3) return;
            Vector u = UnitVector(major, new Vector(1, 0));
            Vector v = Perpendicular(u);
            double b = Math.Abs(Vector.Multiply(conjugate, v));
            if (b < 3) return;
            double c = Math.Sqrt(a * a + b * b);
            for (int side = -1; side <= 1; side += 2)
            {
                var branch = new List<Point>();
                for (int i = 0; i <= 160; i++)
                {
                    double t = -1.45 + 2.9 * i / 160;
                    branch.Add(center + u * (side * a * Math.Cosh(t)) + v * (b * Math.Sinh(t)));
                }
                Add(paths, branch);
            }

            Vector asymptote = UnitVector(u * a + v * b, u);
            Vector other = UnitVector(u * a - v * b, u);
            Line(paths, center - asymptote * 360, center + asymptote * 360, true);
            Line(paths, center - other * 360, center + other * 360, true);
            AddFocusMark(paths, center + u * c);
            AddFocusMark(paths, center - u * c);
        }

        private static List<Point> EllipsePoints(Point center, Vector major, Vector minor, double rx, double ry, int segments = 96)
        {
            var points = new List<Point>(segments + 1);
            Vector u = UnitVector(major, new Vector(1, 0));
            Vector v = UnitVector(minor, Perpendicular(u));
            for (int i = 0; i <= segments; i++)
            {
                double angle = 2 * Math.PI * i / segments;
                points.Add(center + u * (rx * Math.Cos(angle)) + v * (ry * Math.Sin(angle)));
            }
            return points;
        }

        private static void BuildCylinder(List<GeometryConstructionPath> paths, Point bottom,
            Point radiusPoint, Point top)
        {
            Vector radiusVector = radiusPoint - bottom;
            double radius = radiusVector.Length;
            if (radius < 3 || (top - bottom).Length < 5) return;
            Vector u = UnitVector(radiusVector, new Vector(1, 0));
            Vector v = Perpendicular(u);
            double ry = radius * 0.34;
            Add(paths, EllipsePoints(top, u, v, radius, ry));
            Add(paths, EllipsePoints(bottom, u, v, radius, ry), true);
            Line(paths, bottom + u * radius, top + u * radius);
            Line(paths, bottom - u * radius, top - u * radius);
        }

        private static void BuildCone(List<GeometryConstructionPath> paths, Point bottom,
            Point radiusPoint, Point apex)
        {
            Vector radiusVector = radiusPoint - bottom;
            double radius = radiusVector.Length;
            if (radius < 3 || (apex - bottom).Length < 5) return;
            Vector u = UnitVector(radiusVector, new Vector(1, 0));
            Vector v = Perpendicular(u);
            double ry = radius * 0.34;
            Add(paths, EllipsePoints(bottom, u, v, radius, ry));
            Line(paths, bottom + u * radius, apex);
            Line(paths, bottom - u * radius, apex);
            Line(paths, bottom, apex, true);
        }

        private static void BuildFrustum(List<GeometryConstructionPath> paths, Point bottom,
            Point bottomRadiusPoint, Point top, Point topRadiusPoint)
        {
            Vector bottomRadiusVector = bottomRadiusPoint - bottom;
            Vector topRadiusVector = topRadiusPoint - top;
            double bottomRadius = bottomRadiusVector.Length;
            double topRadius = topRadiusVector.Length;
            if (bottomRadius < 3 || topRadius < 2 || (top - bottom).Length < 5) return;
            Vector bottomU = UnitVector(bottomRadiusVector, new Vector(1, 0));
            Vector topU = UnitVector(topRadiusVector, bottomU);
            Vector bottomV = Perpendicular(bottomU);
            Vector topV = Perpendicular(topU);
            Add(paths, EllipsePoints(bottom, bottomU, bottomV, bottomRadius, bottomRadius * 0.34), true);
            Add(paths, EllipsePoints(top, topU, topV, topRadius, topRadius * 0.34));
            Line(paths, bottom + bottomU * bottomRadius, top + topU * topRadius);
            Line(paths, bottom - bottomU * bottomRadius, top - topU * topRadius);
        }

        private static void BuildSphere(List<GeometryConstructionPath> paths, Point center, Point radiusPoint)
        {
            Vector radiusVector = radiusPoint - center;
            double radius = radiusVector.Length;
            if (radius < 3) return;
            Vector u = UnitVector(radiusVector, new Vector(1, 0));
            Vector v = Perpendicular(u);
            Add(paths, EllipsePoints(center, u, v, radius, radius));
            Add(paths, EllipsePoints(center, u, v, radius, radius * 0.36));
        }

        private static Point[] PolygonVertices(Point center, Vector axis, Vector sideAxis, double radius, double depthScale, int sides)
        {
            Vector u = UnitVector(axis, new Vector(1, 0));
            Vector v = UnitVector(sideAxis, Perpendicular(u));
            var vertices = new Point[sides];
            for (int i = 0; i < sides; i++)
            {
                double angle = 2 * Math.PI * i / sides - Math.PI / 2;
                vertices[i] = center + u * (radius * Math.Cos(angle)) + v * (radius * depthScale * Math.Sin(angle));
            }
            return vertices;
        }

        private static void BuildPrism(List<GeometryConstructionPath> paths, Point bottom,
            Point radiusPoint, Point top, int sides)
        {
            double radius = (radiusPoint - bottom).Length;
            if (radius < 3 || (top - bottom).Length < 5) return;
            Vector u = UnitVector(radiusPoint - bottom, new Vector(1, 0));
            Vector v = Perpendicular(u);
            Point[] lower = PolygonVertices(bottom, u, v, radius, 0.45, sides);
            Point[] upper = PolygonVertices(top, u, v, radius, 0.45, sides);
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                Line(paths, lower[i], lower[next], lower[i].Y < bottom.Y && lower[next].Y < bottom.Y);
                Line(paths, upper[i], upper[next]);
                Line(paths, lower[i], upper[i]);
            }
        }

        private static void BuildPyramid(List<GeometryConstructionPath> paths, Point bottom,
            Point radiusPoint, Point apex, int sides)
        {
            double radius = (radiusPoint - bottom).Length;
            if (radius < 3 || (apex - bottom).Length < 5) return;
            Vector u = UnitVector(radiusPoint - bottom, new Vector(1, 0));
            Vector v = Perpendicular(u);
            Point[] lower = PolygonVertices(bottom, u, v, radius, 0.45, sides);
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                Line(paths, lower[i], lower[next], lower[i].Y < bottom.Y && lower[next].Y < bottom.Y);
                Line(paths, lower[i], apex);
            }
        }

        private static void BuildBox(List<GeometryConstructionPath> paths, Point origin,
            Point xEnd, Point yEnd, Point zEnd)
        {
            Vector x = xEnd - origin;
            Vector y = yEnd - origin;
            Vector z = zEnd - origin;
            if (x.Length < 4 || y.Length < 4 || z.Length < 4) return;
            var vertices = new Point[8];
            for (int mask = 0; mask < 8; mask++)
            {
                Point point = origin;
                if ((mask & 1) != 0) point += x;
                if ((mask & 2) != 0) point += y;
                if ((mask & 4) != 0) point += z;
                vertices[mask] = point;
            }

            for (int mask = 0; mask < 8; mask++)
            {
                for (int bit = 0; bit < 3; bit++)
                {
                    int next = mask ^ (1 << bit);
                    if (next <= mask) continue;
                    bool hidden = (mask & 4) != 0 && (mask & 2) != 0;
                    Line(paths, vertices[mask], vertices[next], hidden);
                }
            }
        }

        private static void AddFocusMark(List<GeometryConstructionPath> paths, Point point)
        {
            const double size = 5;
            Line(paths, new Point(point.X - size, point.Y), new Point(point.X + size, point.Y));
            Line(paths, new Point(point.X, point.Y - size), new Point(point.X, point.Y + size));
        }
    }
}
