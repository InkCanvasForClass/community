using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Threading;
using GeometryRecognition;
using GeometryRecognition.Wpf;
using GeoPoint2 = GeometryRecognition.Point2;
using WpfPoint = System.Windows.Point;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// WPF InkCanvas integration for GeometryRecognition 0.2.0.
    /// WPF strokes are captured on the caller's context; only immutable values
    /// cross to the worker thread for geometric analysis.
    /// </summary>
    internal static class GeometryRecognitionWpfBackend
    {
        private const double MinimumConfidence = 0.55;

        public static void Warmup()
        {
            _ = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: true));
        }

        public static InkShapeRecognitionResult Recognize2D(StrokeCollection sourceStrokes)
        {
            return Recognize2D(sourceStrokes, null);
        }

        public static InkShapeRecognitionResult Recognize2D(
            StrokeCollection sourceStrokes,
            Stroke activeStroke)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;

            // WPF Stroke objects are Dispatcher-affine. Use their actual owner rather
            // than Dispatcher.CurrentDispatcher, which can silently create a new
            // dispatcher on the wrong thread when an adapter is called incorrectly.
            _ = GetOwningDispatcher(sourceStrokes, activeStroke);
            var snapshot = WpfInkStrokeAdapter.Capture(sourceStrokes);
            string activeStrokeId = null;
            if (activeStroke != null &&
                !snapshot.TryGetStrokeId(activeStroke, out activeStrokeId))
                return InkShapeRecognitionResult.Empty;

            var recognizer = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false));
            var recognition = recognizer.Recognize(snapshot.Strokes);
            return Map2DResult(snapshot, recognition, activeStrokeId);
        }

        public static Task<InkShapeRecognitionResult> Recognize2DAsync(StrokeCollection sourceStrokes)
        {
            return Recognize2DAsync(sourceStrokes, null);
        }

        public static async Task<InkShapeRecognitionResult> Recognize2DAsync(
            StrokeCollection sourceStrokes,
            Stroke activeStroke)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;

            // Capture the owning Dispatcher before leaving the caller thread. A WPF
            // Freezable result (PointCollection) must be created on that Dispatcher,
            // even when this API is invoked by a test/host with no SynchronizationContext.
            var dispatcher = GetOwningDispatcher(sourceStrokes, activeStroke);
            var snapshot = WpfInkStrokeAdapter.Capture(sourceStrokes);
            string activeStrokeId = null;
            if (activeStroke != null &&
                !snapshot.TryGetStrokeId(activeStroke, out activeStrokeId))
                return InkShapeRecognitionResult.Empty;

            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false))
                    .Recognize(snapshot.Strokes)).ConfigureAwait(false);

            return await dispatcher.InvokeAsync(
                () => Map2DResult(snapshot, recognition, activeStrokeId)).Task.ConfigureAwait(false);
        }

        public static async Task<InkGeometryRecognitionResult> Recognize3DAsync(
            StrokeCollection sourceStrokes,
            Stroke activeStroke,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0 || activeStroke == null)
                return InkGeometryRecognitionResult.Empty;

            var dispatcher = GetOwningDispatcher(sourceStrokes, activeStroke);
            var snapshot = WpfInkStrokeAdapter.Capture(sourceStrokes);
            if (!snapshot.TryGetStrokeId(activeStroke, out string activeStrokeId))
                return InkGeometryRecognitionResult.Empty;

            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: false, recognize3D: true))
                    .Recognize(snapshot.Strokes)).ConfigureAwait(false);

            return await dispatcher.InvokeAsync(() => Map3DResult(
                sourceStrokes.Count,
                activeStroke,
                activeStrokeId,
                snapshot,
                recognition,
                enableCuboid,
                enableSquarePyramid,
                enableTriangularPrism,
                enableTetrahedron)).Task.ConfigureAwait(false);
        }

        private static InkGeometryRecognitionResult Map3DResult(
            int contextStrokeCount,
            Stroke activeStroke,
            string activeStrokeId,
            WpfInkStrokeSnapshot snapshot,
            RecognitionResult recognition,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
        {
            var candidate = recognition.Candidates.FirstOrDefault(shape =>
                shape.Dimension == GeometryDimension.ThreeD &&
                shape.Confidence >= MinimumConfidence &&
                shape.SourceStrokes.Any(source => source.Id == activeStrokeId) &&
                IsEnabled(shape.Kind, enableCuboid, enableSquarePyramid,
                    enableTriangularPrism, enableTetrahedron));

            if (candidate == null || candidate.Vertices.Count < 2 || candidate.Edges.Count < 6)
                return InkGeometryRecognitionResult.Empty;

            var originalSources = snapshot.ResolveSourceStrokes(candidate);
            if (originalSources.Count == 0)
                return InkGeometryRecognitionResult.Empty;

            var strokesToRemove = new StrokeCollection();
            foreach (var stroke in originalSources)
                if (stroke != null && !strokesToRemove.Contains(stroke))
                    strokesToRemove.Add(stroke);

            if (!strokesToRemove.Contains(activeStroke))
                return InkGeometryRecognitionResult.Empty;

            var segments = new List<InkGeometryLineSegment>(candidate.Edges.Count);
            foreach (var edge in candidate.Edges)
            {
                if (edge.StartVertex < 0 || edge.StartVertex >= candidate.Vertices.Count ||
                    edge.EndVertex < 0 || edge.EndVertex >= candidate.Vertices.Count ||
                    edge.StartVertex == edge.EndVertex)
                    continue;

                GeoPoint2 start = candidate.Vertices[edge.StartVertex];
                GeoPoint2 end = candidate.Vertices[edge.EndVertex];
                if (!start.IsFinite || !end.IsFinite ||
                    GeoPoint2.Distance(start, end) < 0.5)
                    continue;

                var edgeSources = snapshot.ResolveSourceStrokes(edge.SourceStrokeIds);
                Stroke sourceStroke = edgeSources.FirstOrDefault() ?? originalSources.FirstOrDefault();
                var visibility = edge.Visibility == EdgeVisibility.Hidden
                    ? InkGeometryEdgeVisibility.Hidden
                    : edge.Visibility == EdgeVisibility.Visible
                        ? InkGeometryEdgeVisibility.Visible
                        : InkGeometryEdgeVisibility.Unknown;
                var lineStyle = edge.LineStyle == GeometryRecognition.InkLineStyle.Dashed
                    ? InkGeometryLineStyle.Dashed
                    : InkGeometryLineStyle.Solid;

                segments.Add(new InkGeometryLineSegment(
                    new WpfPoint(start.X, start.Y),
                    new WpfPoint(end.X, end.Y),
                    sourceStroke,
                    visibility,
                    lineStyle,
                    edge.OccludedByFaceId));
            }

            var solidType = MapSolidType(candidate.Kind);
            if (solidType == InkSolidGeometryType.Unknown || segments.Count < 6)
                return InkGeometryRecognitionResult.Empty;

            return new InkGeometryRecognitionResult(
                solidType,
                candidate.Confidence,
                contextStrokeCount,
                strokesToRemove,
                segments,
                minimumConfidence: MinimumConfidence,
                backendName: "GeometryRecognition 0.2.0");
        }

        private static Dispatcher GetOwningDispatcher(
            StrokeCollection sourceStrokes,
            Stroke activeStroke)
        {
            if (sourceStrokes == null)
                throw new ArgumentNullException(nameof(sourceStrokes));
            if (sourceStrokes.Count == 0)
                throw new ArgumentException("At least one WPF Stroke is required.", nameof(sourceStrokes));

            Stroke firstStroke = sourceStrokes[0];
            if (firstStroke == null)
                throw new ArgumentException("The WPF StrokeCollection contains a null Stroke.", nameof(sourceStrokes));

            Dispatcher dispatcher = firstStroke.Dispatcher;
            if (dispatcher == null || !dispatcher.CheckAccess())
                throw new InvalidOperationException(
                    "GeometryRecognition WPF input must be captured on the Dispatcher that owns its Stroke objects.");

            foreach (Stroke stroke in sourceStrokes)
            {
                if (stroke == null || !ReferenceEquals(stroke.Dispatcher, dispatcher))
                    throw new InvalidOperationException(
                        "All WPF Stroke objects in one recognition request must belong to the same Dispatcher.");
            }

            if (activeStroke != null && !ReferenceEquals(activeStroke.Dispatcher, dispatcher))
                throw new InvalidOperationException(
                    "The active WPF Stroke belongs to a different Dispatcher than the recognition context.");

            return dispatcher;
        }

        private static RecognitionOptions CreateOptions(bool recognize2D, bool recognize3D)
        {
            return new RecognitionOptions
            {
                Recognize2D = recognize2D,
                Recognize3D = recognize3D,
                RecognizeCurvedSolids = true,
                MinimumConfidence = MinimumConfidence,
                CoordinateScale = 1.0
            };
        }

        private static InkShapeRecognitionResult Map2DResult(
            WpfInkStrokeSnapshot snapshot,
            RecognitionResult recognition,
            string activeStrokeId = null)
        {
            if (recognition == null || recognition.Candidates.Count == 0)
                return InkShapeRecognitionResult.Empty;

            // Filter before ranking: a low-confidence semantic hypothesis must not
            // hide a stronger usable candidate. When the caller identifies the stroke
            // just completed, only candidates containing that exact source stroke are
            // eligible; otherwise an older shape in the rolling context can be chosen.
            var selected = recognition.Candidates
                .Where(shape => shape.Dimension == GeometryDimension.TwoD)
                .Where(shape => shape.Confidence >= MinimumConfidence)
                .Where(shape => MapShapeName(shape.Kind) != null)
                .Select(shape => new
                {
                    Shape = shape,
                    Sources = snapshot.ResolveSourceStrokes(shape)
                })
                .Where(item => item.Sources.Count > 0)
                .Where(item => string.IsNullOrEmpty(activeStrokeId) ||
                    item.Shape.SourceStrokes.Any(source => source.Id == activeStrokeId))
                .OrderByDescending(item => IsSemantic2DShape(item.Shape.Kind))
                // Prefer concrete, correctable shape classes over the generic Polygon
                // fallback when both describe the same multi-stroke contour.
                .ThenByDescending(item => IsSpecific2DShape(item.Shape.Kind))
                .ThenByDescending(item => item.Shape.Confidence)
                .FirstOrDefault();

            if (selected == null)
                return InkShapeRecognitionResult.Empty;

            var candidate = selected.Shape;
            var sourceStrokes = selected.Sources;

            // Polygon vertices are a cyclic topological list. Use those vertices
            // rather than arbitrary hot points and normalize the optional repeated
            // closing vertex so WPF's rectangle correction always receives 4 corners.
            IReadOnlyList<GeoPoint2> points = IsPolygon2DShape(candidate.Kind)
                ? NormalizePolygonVertices(candidate.Vertices)
                : candidate.HotPoints.Count >= 2
                    ? candidate.HotPoints
                    : candidate.Vertices;

            if (points.Count < 2 ||
                (IsQuadrilateral2DShape(candidate.Kind) && points.Count != 4))
                return InkShapeRecognitionResult.Empty;

            double minX = points.Min(point => point.X);
            double maxX = points.Max(point => point.X);
            double minY = points.Min(point => point.Y);
            double maxY = points.Max(point => point.Y);
            double width = maxX - minX;
            double height = maxY - minY;
            if (!IsFinite(width) || !IsFinite(height) || width <= 0 || height <= 0)
                return InkShapeRecognitionResult.Empty;

            var hotPoints = new PointCollection();
            foreach (GeoPoint2 point in points)
                if (point.IsFinite)
                    hotPoints.Add(new WpfPoint(point.X, point.Y));

            var associatedStrokes = new StrokeCollection();
            foreach (var stroke in sourceStrokes)
                if (stroke != null && !associatedStrokes.Contains(stroke))
                    associatedStrokes.Add(stroke);

            string shapeName = MapShapeName(candidate.Kind);
            // A graph cycle may retain collinear vertices where multiple independent
            // short strokes form one side. Once those points collapse to four corners,
            // expose the supported quadrilateral contract instead of generic Polygon.
            if (shapeName == "Polygon" && hotPoints.Count == 4)
                shapeName = "Quadrilateral";

            return new InkShapeRecognitionResult(
                shapeName,
                new WpfPoint((minX + maxX) / 2.0, (minY + maxY) / 2.0),
                hotPoints,
                width,
                height,
                associatedStrokes);
        }

        private static bool IsSemantic2DShape(ShapeKind kind)
        {
            return kind != ShapeKind.Line &&
                   kind != ShapeKind.DashedLine &&
                   kind != ShapeKind.Polyline;
        }

        private static bool IsSpecific2DShape(ShapeKind kind)
        {
            return kind != ShapeKind.Polygon && kind != ShapeKind.RegularPolygon;
        }

        private static bool IsPolygon2DShape(ShapeKind kind)
        {
            switch (kind)
            {
                case ShapeKind.Triangle:
                case ShapeKind.RightTriangle:
                case ShapeKind.IsoscelesTriangle:
                case ShapeKind.EquilateralTriangle:
                case ShapeKind.Quadrilateral:
                case ShapeKind.Rectangle:
                case ShapeKind.Square:
                case ShapeKind.Parallelogram:
                case ShapeKind.Rhombus:
                case ShapeKind.Trapezoid:
                case ShapeKind.RegularPolygon:
                case ShapeKind.Polygon:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsQuadrilateral2DShape(ShapeKind kind)
        {
            return kind == ShapeKind.Quadrilateral ||
                   kind == ShapeKind.Rectangle ||
                   kind == ShapeKind.Square ||
                   kind == ShapeKind.Parallelogram ||
                   kind == ShapeKind.Rhombus ||
                   kind == ShapeKind.Trapezoid;
        }

        private static IReadOnlyList<GeoPoint2> NormalizePolygonVertices(
            IReadOnlyList<GeoPoint2> vertices)
        {
            if (vertices == null || vertices.Count == 0)
                return Array.Empty<GeoPoint2>();

            var normalized = new List<GeoPoint2>(vertices.Count);
            foreach (GeoPoint2 point in vertices)
            {
                if (!point.IsFinite)
                    continue;

                if (normalized.Count == 0 ||
                    GeoPoint2.Distance(normalized[normalized.Count - 1], point) > 1e-6)
                    normalized.Add(point);
            }

            if (normalized.Count > 3 &&
                GeoPoint2.Distance(normalized[0], normalized[normalized.Count - 1]) <= 1e-6)
                normalized.RemoveAt(normalized.Count - 1);

            // Composite contours can contain an intermediate graph vertex wherever
            // two independent short strokes meet along one straight side. Remove only
            // near-collinear forward points, preserving actual corners and winding.
            bool removed = true;
            while (removed && normalized.Count > 3)
            {
                removed = false;
                double minX = normalized.Min(point => point.X);
                double maxX = normalized.Max(point => point.X);
                double minY = normalized.Min(point => point.Y);
                double maxY = normalized.Max(point => point.Y);
                double diagonal = Math.Sqrt(
                    (maxX - minX) * (maxX - minX) +
                    (maxY - minY) * (maxY - minY));
                double tolerance = Math.Max(1.0, diagonal * 0.015);

                for (int i = 0; i < normalized.Count; i++)
                {
                    GeoPoint2 previous = normalized[(i + normalized.Count - 1) % normalized.Count];
                    GeoPoint2 current = normalized[i];
                    GeoPoint2 next = normalized[(i + 1) % normalized.Count];
                    GeoPoint2 incoming = current - previous;
                    GeoPoint2 outgoing = next - current;
                    GeoPoint2 chord = next - previous;

                    if (incoming.Length <= 1e-6 || outgoing.Length <= 1e-6 ||
                        chord.Length <= 1e-6 ||
                        GeoPoint2.Dot(incoming, outgoing) <= 0)
                        continue;

                    double distanceToChord = Math.Abs(GeoPoint2.Cross(chord, current - previous)) /
                                             chord.Length;
                    double turnSine = Math.Abs(GeoPoint2.Cross(incoming, outgoing)) /
                                      (incoming.Length * outgoing.Length);
                    if (distanceToChord <= tolerance && turnSine <= 0.20)
                    {
                        normalized.RemoveAt(i);
                        removed = true;
                        break;
                    }
                }
            }

            return normalized;
        }

        private static string MapShapeName(ShapeKind kind)
        {
            switch (kind)
            {
                case ShapeKind.Line:
                case ShapeKind.DashedLine:
                    return "Line";
                case ShapeKind.Arrow:
                    return "Arrow";
                case ShapeKind.Circle:
                    return "Circle";
                case ShapeKind.Ellipse:
                    return "Ellipse";
                case ShapeKind.Arc:
                    return "Arc";
                case ShapeKind.Triangle:
                case ShapeKind.RightTriangle:
                case ShapeKind.IsoscelesTriangle:
                case ShapeKind.EquilateralTriangle:
                    return "Triangle";
                case ShapeKind.Quadrilateral:
                    return "Quadrilateral";
                case ShapeKind.Rectangle:
                    return "Rectangle";
                case ShapeKind.Square:
                    return "Square";
                case ShapeKind.Parallelogram:
                    return "Parallelogram";
                case ShapeKind.Rhombus:
                    return "Diamond";
                case ShapeKind.Trapezoid:
                    return "Trapezoid";
                case ShapeKind.RegularPolygon:
                case ShapeKind.Polygon:
                    return "Polygon";
                default:
                    return null;
            }
        }

        private static bool IsEnabled(
            ShapeKind kind,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
        {
            switch (kind)
            {
                case ShapeKind.Cuboid:
                case ShapeKind.Cube:
                    return enableCuboid;
                case ShapeKind.SquarePyramid:
                    return enableSquarePyramid;
                case ShapeKind.TriangularPrism:
                    return enableTriangularPrism;
                case ShapeKind.Tetrahedron:
                    return enableTetrahedron;
                default:
                    return true;
            }
        }

        private static InkSolidGeometryType MapSolidType(ShapeKind kind)
        {
            switch (kind)
            {
                case ShapeKind.Cuboid:
                    return InkSolidGeometryType.Cuboid;
                case ShapeKind.Cube:
                    return InkSolidGeometryType.Cube;
                case ShapeKind.SquarePyramid:
                    return InkSolidGeometryType.SquarePyramid;
                case ShapeKind.TriangularPrism:
                    return InkSolidGeometryType.TriangularPrism;
                case ShapeKind.Tetrahedron:
                    return InkSolidGeometryType.Tetrahedron;
                case ShapeKind.Prism:
                    return InkSolidGeometryType.Prism;
                case ShapeKind.Pyramid:
                    return InkSolidGeometryType.Pyramid;
                case ShapeKind.Cylinder:
                    return InkSolidGeometryType.Cylinder;
                case ShapeKind.Cone:
                    return InkSolidGeometryType.Cone;
                default:
                    return InkSolidGeometryType.Unknown;
            }
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
