using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Input;

namespace Ink_Canvas.UInk
{
    /// <summary>
    /// Serializable definition of one parametric construction object.
    /// Every generated member stroke carries the same descriptor so that a
    /// selection made from any visible part can resolve the complete object.
    /// </summary>
    internal sealed class GeometryConstructionDescriptor
    {
        public int Version { get; set; } = 1;
        public string ObjectId { get; set; } = Guid.NewGuid().ToString("N");
        public GeometryConstructionKind Kind { get; set; }
        public double[] Handles { get; set; } = Array.Empty<double>();
        public int PolygonSides { get; set; } = 6;
        public int CoordinateVariant { get; set; } = 11;
        public bool ShowTicks { get; set; } = true;

        internal Point[] GetHandlePoints()
        {
            if (Handles == null || Handles.Length < 4 || (Handles.Length & 1) != 0)
                return Array.Empty<Point>();

            var points = new Point[Handles.Length / 2];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Point(Handles[i * 2], Handles[i * 2 + 1]);
            return points;
        }

        internal GeometryConstructionDescriptor Clone()
        {
            return new GeometryConstructionDescriptor
            {
                Version = Version,
                ObjectId = ObjectId,
                Kind = Kind,
                Handles = Handles == null ? Array.Empty<double>() : (double[])Handles.Clone(),
                PolygonSides = PolygonSides,
                CoordinateVariant = CoordinateVariant,
                ShowTicks = ShowTicks
            };
        }

        internal void SetHandle(int index, Point point)
        {
            if (Handles == null || index < 0 || index >= Handles.Length / 2 ||
                !IsFinite(point.X) || !IsFinite(point.Y))
                return;

            var points = GetHandlePoints();
            if (points.Length < 2) return;

            // The first handle is the object's anchor. Moving it translates the
            // entire construction while preserving its dimensions and orientation.
            if (index == 0)
            {
                Vector delta = point - points[0];
                for (int i = 0; i < points.Length; i++)
                {
                    Handles[i * 2] = points[i].X + delta.X;
                    Handles[i * 2 + 1] = points[i].Y + delta.Y;
                }
                return;
            }

            // Definition points that mathematically belong to an axis remain on
            // that axis while being dragged, rather than silently changing the
            // meaning of the construction.
            if (Kind == GeometryConstructionKind.Ellipse && index == 2 && points.Length >= 3)
            {
                Vector axis = points[1] - points[0];
                if (axis.Length > 0.001)
                {
                    axis.Normalize();
                    Vector offset = point - points[0];
                    double axisLength = (points[1] - points[0]).Length * 0.97;
                    double distance = Math.Max(-axisLength,
                        Math.Min(axisLength, Vector.Multiply(offset, axis)));
                    point = points[0] + axis * distance;
                }
            }
            else if (Kind == GeometryConstructionKind.Hyperbola && index == 2 && points.Length >= 3)
            {
                Vector axis = points[1] - points[0];
                if (axis.Length > 0.001)
                {
                    axis.Normalize();
                    Vector normal = new Vector(-axis.Y, axis.X);
                    double distance = Vector.Multiply(point - points[0], normal);
                    point = points[0] + normal * distance;
                }
            }
            else if ((Kind == GeometryConstructionKind.Sine ||
                      Kind == GeometryConstructionKind.Cosine ||
                      Kind == GeometryConstructionKind.Tangent) && index == 2 && points.Length >= 3)
            {
                Vector axis = points[1] - points[0];
                if (axis.Length > 0.001)
                {
                    axis.Normalize();
                    Vector normal = new Vector(-axis.Y, axis.X);
                    point = points[0] + normal * Vector.Multiply(point - points[0], normal);
                }
            }

            Handles[index * 2] = point.X;
            Handles[index * 2 + 1] = point.Y;
        }

        internal static GeometryConstructionDescriptor FromDrag(
            GeometryConstructionKind kind, Point start, Point end, int coordinateVariant = 11)
        {
            if (!IsFinite(start.X) || !IsFinite(start.Y) ||
                !IsFinite(end.X) || !IsFinite(end.Y) ||
                (end - start).Length < 3)
                return null;

            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double safeX = Math.Abs(dx) < 24 ? (dx < 0 ? -24 : 24) : dx;
            double safeY = Math.Abs(dy) < 24 ? (dy < 0 ? -24 : 24) : dy;
            Point xEnd = new Point(start.X + safeX, start.Y);
            Point yEnd = new Point(start.X, start.Y + safeY);
            Point diagonal = new Point(start.X + safeX, start.Y + safeY);
            Point radiusPoint = new Point(start.X + safeX * 0.32, start.Y);
            Point top = yEnd;
            Point topRadius = new Point(top.X + safeX * 0.20, top.Y);

            Point[] points;
            switch (kind)
            {
                case GeometryConstructionKind.Coordinate2D:
                    points = new[] { start, xEnd, yEnd };
                    break;
                case GeometryConstructionKind.Coordinate3D:
                {
                    // Coordinate-system 5 in the original palette has +X,
                    // +Y (screen-up), and +Z (down-left) axes.
                    double width = Math.Abs(safeX);
                    double height = Math.Abs(safeY);
                    double depth = (width + height) / 2;
                    Point positiveX = new Point(start.X + width, start.Y);
                    Point positiveY = new Point(start.X, start.Y - height);
                    Point positiveZ = new Point(start.X - depth / 1.76, start.Y + depth / 1.76);
                    points = new[] { start, positiveX, positiveY, positiveZ };
                    break;
                }
                case GeometryConstructionKind.Sine:
                case GeometryConstructionKind.Cosine:
                case GeometryConstructionKind.Tangent:
                    points = new[] { start, xEnd, yEnd };
                    break;
                case GeometryConstructionKind.Ellipse:
                    points = new[] { start, diagonal, start + (diagonal - start) * 0.5 };
                    break;
                case GeometryConstructionKind.Parabola:
                    points = new[] { start, diagonal };
                    break;
                case GeometryConstructionKind.Hyperbola:
                    points = new[] { start, xEnd, yEnd };
                    break;
                case GeometryConstructionKind.Cylinder:
                case GeometryConstructionKind.Cone:
                    points = new[] { start, radiusPoint, top };
                    break;
                case GeometryConstructionKind.Frustum:
                    points = new[] { start, radiusPoint, top, topRadius };
                    break;
                case GeometryConstructionKind.Sphere:
                    points = new[] { start, diagonal };
                    break;
                case GeometryConstructionKind.Prism:
                case GeometryConstructionKind.Pyramid:
                    points = new[] { start, radiusPoint, top };
                    break;
                case GeometryConstructionKind.Box:
                    points = new[]
                    {
                        start,
                        xEnd,
                        new Point(start.X + safeX * 0.36, start.Y + safeY * 0.36),
                        yEnd
                    };
                    break;
                default:
                    return null;
            }

            return new GeometryConstructionDescriptor
            {
                Kind = kind,
                Handles = points.SelectMany(point => new[] { point.X, point.Y }).ToArray(),
                PolygonSides = 6,
                CoordinateVariant = coordinateVariant,
                ShowTicks = true
            };
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>
    /// Creates the editable stroke group for a construction and stores its
    /// parameter definition in native WPF Stroke extended properties.
    /// </summary>
    internal static class GeometryConstructionStroke
    {
        internal static readonly Guid PropertyId = new Guid("fd903b24-55ce-4e14-9c3c-d990f8bd34a6");
        private const string PropertyPrefix = "icc:geometry-construction/v1 ";
        internal const string ExtraKey = "icc:geometry-construction/v1";

        internal static StrokeCollection Build(
            GeometryConstructionDescriptor descriptor, DrawingAttributes drawingAttributes)
        {
            var result = new StrokeCollection();
            if (descriptor == null || drawingAttributes == null) return result;

            var handles = descriptor.GetHandlePoints();
            var paths = GeometryConstructionModel.Build(descriptor.Kind, handles,
                descriptor.PolygonSides, descriptor.ShowTicks, descriptor.CoordinateVariant);
            string serialized = PropertyPrefix + JsonSerializer.Serialize(descriptor);

            foreach (var path in paths)
            {
                IEnumerable<List<Point>> pieces = path.Dashed
                    ? CreateDashPieces(path.Points)
                    : new[] { path.Points };

                foreach (var piece in pieces)
                {
                    if (piece == null || piece.Count < 2) continue;
                    var points = new StylusPointCollection();
                    foreach (Point point in piece)
                    {
                        if (!IsFinite(point.X) || !IsFinite(point.Y)) continue;
                        points.Add(new StylusPoint(point.X, point.Y, 0.5f));
                    }

                    if (points.Count < 2) continue;
                    var attributes = drawingAttributes.Clone();
                    attributes.FitToCurve = false;
                    var stroke = new Stroke(points, attributes);
                    stroke.AddPropertyData(PropertyId, serialized);
                    result.Add(stroke);
                }
            }

            return result;
        }

        internal static bool TryRead(Stroke stroke, out GeometryConstructionDescriptor descriptor)
        {
            descriptor = null;
            if (stroke == null || !stroke.ContainsPropertyData(PropertyId)) return false;

            try
            {
                if (!(stroke.GetPropertyData(PropertyId) is string raw) ||
                    !raw.StartsWith(PropertyPrefix, StringComparison.Ordinal))
                    return false;

                var parsed = JsonSerializer.Deserialize<GeometryConstructionDescriptor>(
                    raw.Substring(PropertyPrefix.Length));
                if (parsed == null || parsed.Version != 1 ||
                    string.IsNullOrWhiteSpace(parsed.ObjectId) ||
                    !Enum.IsDefined(typeof(GeometryConstructionKind), parsed.Kind) ||
                    parsed.Handles == null || parsed.Handles.Length < 4 ||
                    (parsed.Handles.Length & 1) != 0 ||
                    parsed.Handles.Any(value => !IsFinite(value)))
                    return false;

                descriptor = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryGetExtraPayload(Stroke stroke, out string payload)
        {
            payload = null;
            if (!TryRead(stroke, out _)) return false;
            var raw = stroke.GetPropertyData(PropertyId) as string;
            if (raw == null || !raw.StartsWith(PropertyPrefix, StringComparison.Ordinal)) return false;
            payload = raw.Substring(PropertyPrefix.Length);
            return true;
        }

        internal static void CopyProperty(Stroke source, Stroke destination)
        {
            if (source == null || destination == null ||
                !TryGetExtraPayload(source, out string payload))
                return;

            destination.AddPropertyData(PropertyId, PropertyPrefix + payload);
        }

        internal static void RestoreProperty(Stroke stroke, string payload)
        {
            if (stroke == null || string.IsNullOrWhiteSpace(payload)) return;
            string raw = payload.StartsWith(PropertyPrefix, StringComparison.Ordinal)
                ? payload
                : PropertyPrefix + payload;

            try
            {
                stroke.AddPropertyData(PropertyId, raw);
                if (!TryRead(stroke, out _))
                    stroke.RemovePropertyData(PropertyId);
            }
            catch
            {
                if (stroke.ContainsPropertyData(PropertyId))
                    stroke.RemovePropertyData(PropertyId);
            }
        }

        internal static StrokeCollection FindObject(StrokeCollection canvas, string objectId)
        {
            var result = new StrokeCollection();
            if (canvas == null || string.IsNullOrWhiteSpace(objectId)) return result;

            foreach (Stroke stroke in canvas)
            {
                if (TryRead(stroke, out var descriptor) &&
                    string.Equals(descriptor.ObjectId, objectId, StringComparison.Ordinal))
                    result.Add(stroke);
            }
            return result;
        }

        private static IEnumerable<List<Point>> CreateDashPieces(IReadOnlyList<Point> points)
        {
            const double dashLength = 8;
            const double gapLength = 5;
            var result = new List<List<Point>>();
            bool drawing = true;
            double remaining = dashLength;

            for (int i = 1; i < points.Count; i++)
            {
                Point start = points[i - 1];
                Vector segment = points[i] - start;
                double length = segment.Length;
                if (length < 0.001) continue;
                Vector direction = segment / length;
                double offset = 0;

                while (offset < length - 0.001)
                {
                    double amount = Math.Min(remaining, length - offset);
                    if (drawing && amount > 0.001)
                        result.Add(new List<Point>
                        {
                            start + direction * offset,
                            start + direction * (offset + amount)
                        });

                    offset += amount;
                    remaining -= amount;
                    if (remaining <= 0.001)
                    {
                        drawing = !drawing;
                        remaining = drawing ? dashLength : gapLength;
                    }
                }
            }

            return result;
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
