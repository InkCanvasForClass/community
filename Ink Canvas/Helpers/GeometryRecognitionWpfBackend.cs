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
    /// WPF InkCanvas integration for GeometryRecognition 0.4.0.
    /// WPF strokes are captured on the caller's context; only immutable values
    /// cross to the worker thread for geometric analysis.
    /// </summary>
    internal static class GeometryRecognitionWpfBackend
    {
        private const double Minimum2DConfidence = 0.42;
        private const double Minimum3DConfidence = 0.55;

        public static void Warmup()
        {
            _ = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: true));
        }

        public static InkShapeRecognitionResult Recognize2D(StrokeCollection sourceStrokes)
            => Recognize2D(sourceStrokes, Dispatcher.CurrentDispatcher, null);

        public static InkShapeRecognitionResult Recognize2D(
            StrokeCollection sourceStrokes,
            Stroke activeStroke)
            => Recognize2D(sourceStrokes, Dispatcher.CurrentDispatcher, activeStroke);

        public static InkShapeRecognitionResult Recognize2D(
            StrokeCollection sourceStrokes,
            Dispatcher ownerDispatcher,
            Stroke activeStroke)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;
            if (ownerDispatcher == null)
                throw new ArgumentNullException(nameof(ownerDispatcher));

            var snapshot = CaptureWpfSnapshot(sourceStrokes, ownerDispatcher);
            string activeStrokeId = null;
            if (activeStroke != null &&
                !snapshot.TryGetStrokeId(activeStroke, out activeStrokeId))
                return InkShapeRecognitionResult.Empty;

            var normalizedStrokes = snapshot.Strokes;
            var recognizer = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false));
            var recognition = recognizer.Recognize(normalizedStrokes);
            return Map2DResult(snapshot, recognition, activeStrokeId);
        }

        public static Task<InkShapeRecognitionResult> Recognize2DAsync(StrokeCollection sourceStrokes)
            => Recognize2DAsync(sourceStrokes, Dispatcher.CurrentDispatcher, null);

        public static Task<InkShapeRecognitionResult> Recognize2DAsync(
            StrokeCollection sourceStrokes,
            Stroke activeStroke)
            => Recognize2DAsync(sourceStrokes, Dispatcher.CurrentDispatcher, activeStroke);

        public static async Task<InkShapeRecognitionResult> Recognize2DAsync(
            StrokeCollection sourceStrokes,
            Dispatcher ownerDispatcher,
            Stroke activeStroke)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;
            if (ownerDispatcher == null)
                throw new ArgumentNullException(nameof(ownerDispatcher));
            if (!ownerDispatcher.CheckAccess())
                throw new InvalidOperationException("GeometryRecognition must capture WPF strokes on their owning Dispatcher.");

            var snapshot = CaptureWpfSnapshot(sourceStrokes, ownerDispatcher);
            string activeStrokeId = null;
            if (activeStroke != null &&
                !snapshot.TryGetStrokeId(activeStroke, out activeStrokeId))
                return InkShapeRecognitionResult.Empty;

            var normalizedStrokes = snapshot.Strokes;
            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false))
                    .Recognize(normalizedStrokes)).ConfigureAwait(false);

            return await ownerDispatcher.InvokeAsync(
                () => Map2DResult(snapshot, recognition, activeStrokeId)).Task.ConfigureAwait(false);
        }

        public static Task<InkGeometryRecognitionResult> Recognize3DAsync(
            StrokeCollection sourceStrokes,
            Stroke activeStroke,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
            => Recognize3DAsync(
                sourceStrokes, activeStroke, Dispatcher.CurrentDispatcher,
                enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron);

        public static async Task<InkGeometryRecognitionResult> Recognize3DAsync(
            StrokeCollection sourceStrokes,
            Stroke activeStroke,
            Dispatcher ownerDispatcher,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0 || activeStroke == null)
                return InkGeometryRecognitionResult.Empty;
            if (ownerDispatcher == null)
                throw new ArgumentNullException(nameof(ownerDispatcher));
            if (!ownerDispatcher.CheckAccess())
                throw new InvalidOperationException("GeometryRecognition must capture WPF strokes on their owning Dispatcher.");

            var snapshot = WpfInkStrokeAdapter.Capture(sourceStrokes, ownerDispatcher);
            if (!snapshot.TryGetStrokeId(activeStroke, out string activeStrokeId))
                return InkGeometryRecognitionResult.Empty;

            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: false, recognize3D: true))
                    .Recognize(snapshot.Strokes)).ConfigureAwait(false);

            return await ownerDispatcher.InvokeAsync(() => Map3DResult(
                snapshot.Strokes.Count,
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
            var candidate = recognition.Candidates
                .Where(shape => shape.Dimension == GeometryDimension.ThreeD)
                .Where(shape => shape.Confidence >= Minimum3DConfidence)
                .Where(shape => shape.SourceStrokes.Any(source => source.Id == activeStrokeId))
                .Where(shape => IsEnabled(shape.Kind, enableCuboid, enableSquarePyramid,
                    enableTriangularPrism, enableTetrahedron))
                .OrderByDescending(shape => shape.Confidence)
                .FirstOrDefault();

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
                minimumConfidence: Minimum3DConfidence,
                backendName: "GeometryRecognition 0.4.0");
        }

        private static RecognitionOptions CreateOptions(bool recognize2D, bool recognize3D)
        {
            return new RecognitionOptions
            {
                Recognize2D = recognize2D,
                Recognize3D = recognize3D,
                RecognizeCurvedSolids = true,
                MinimumConfidence = recognize2D ? Minimum2DConfidence : Minimum3DConfidence,
                VertexMergeDistance = recognize2D ? 36.0 : 28.0,
                LinearResidualRatio = recognize2D ? 0.035 : 0.025,
                CoordinateScale = 1.0
            };
        }

        private static InkShapeRecognitionResult Map2DResult(
            WpfInkStrokeSnapshot snapshot,
            RecognitionResult recognition,
            string activeStrokeId = null)
        {
            if (snapshot == null || recognition == null)
                return InkShapeRecognitionResult.Empty;

            // Candidate generation, semantic classification, fitting and ranking
            // belong to GeometryRecognition. This layer only filters for the active
            // source stroke and maps the core's immutable geometry to WPF objects.
            var selected = recognition.Candidates
                .Where(shape => shape.Dimension == GeometryDimension.TwoD)
                .Where(shape => shape.Confidence >= Minimum2DConfidence)
                .Where(shape => MapShapeName(shape.Kind) != null)
                .Where(shape => string.IsNullOrEmpty(activeStrokeId) ||
                    shape.SourceStrokes.Any(source => source.Id == activeStrokeId))
                .Select(shape => new
                {
                    Shape = shape,
                    Sources = snapshot.ResolveSourceStrokes(shape)
                })
                .FirstOrDefault(item => item.Sources.Count > 0);

            if (selected == null)
                return InkShapeRecognitionResult.Empty;

            var candidate = selected.Shape;
            var sourceStrokes = selected.Sources;
            IReadOnlyList<GeoPoint2> points;
            GeoPoint2 centroid;
            double width;
            double height;

            if (candidate.Kind == ShapeKind.Circle || candidate.Kind == ShapeKind.Ellipse)
            {
                // 0.4.0 carries the validated conic fit on the candidate. Never
                // re-fit WPF StylusPoints or reconstruct circle/ellipse parameters here.
                var conic = candidate.ConicGeometry;
                if (conic == null || conic.ControlPoints == null ||
                    conic.ControlPoints.Count != 5)
                    return InkShapeRecognitionResult.Empty;

                centroid = conic.Center;
                // ConicGeometry controls are ordered: center, +major, -major,
                // +minor, -minor. The legacy WPF correction contract expects
                // -major, -minor, +major, +minor.
                if (candidate.Kind == ShapeKind.Circle)
                {
                    // The core has classified this as a circle. Normalize tiny
                    // numerical axis differences to one radius at the WPF boundary.
                    double radius = (conic.MajorRadius + conic.MinorRadius) / 2.0;
                    var major = conic.ControlPoints[1];
                    var minor = conic.ControlPoints[3];
                    double majorLength = Math.Sqrt(
                        (major.X - centroid.X) * (major.X - centroid.X) +
                        (major.Y - centroid.Y) * (major.Y - centroid.Y));
                    double minorLength = Math.Sqrt(
                        (minor.X - centroid.X) * (minor.X - centroid.X) +
                        (minor.Y - centroid.Y) * (minor.Y - centroid.Y));
                    if (!IsFinite(radius) || radius <= 0 ||
                        !IsFinite(majorLength) || majorLength <= 0 ||
                        !IsFinite(minorLength) || minorLength <= 0)
                        return InkShapeRecognitionResult.Empty;

                    double majorX = (major.X - centroid.X) / majorLength * radius;
                    double majorY = (major.Y - centroid.Y) / majorLength * radius;
                    double minorX = (minor.X - centroid.X) / minorLength * radius;
                    double minorY = (minor.Y - centroid.Y) / minorLength * radius;
                    points = new[]
                    {
                        new GeoPoint2(centroid.X - majorX, centroid.Y - majorY),
                        new GeoPoint2(centroid.X - minorX, centroid.Y - minorY),
                        new GeoPoint2(centroid.X + majorX, centroid.Y + majorY),
                        new GeoPoint2(centroid.X + minorX, centroid.Y + minorY)
                    };
                    width = height = radius * 2.0;
                }
                else
                {
                    points = new[]
                    {
                        conic.ControlPoints[2],
                        conic.ControlPoints[4],
                        conic.ControlPoints[1],
                        conic.ControlPoints[3]
                    };
                    width = conic.MajorRadius * 2.0;
                    height = conic.MinorRadius * 2.0;
                }
            }
            else
            {
                // Polygon vertices and triangle classifications come directly from
                // the core. Do not add local closure, corner, triangle or simplification
                // heuristics after the core has produced its ranked candidate.
                points = candidate.Vertices.Count > 0
                    ? candidate.Vertices
                    : candidate.HotPoints;
                if (points.Count < 2)
                    return InkShapeRecognitionResult.Empty;

                bool quadrilateral =
                    candidate.Kind == ShapeKind.Quadrilateral ||
                    candidate.Kind == ShapeKind.Rectangle ||
                    candidate.Kind == ShapeKind.Square ||
                    candidate.Kind == ShapeKind.Parallelogram ||
                    candidate.Kind == ShapeKind.Rhombus ||
                    candidate.Kind == ShapeKind.Trapezoid;
                if (quadrilateral && points.Count != 4)
                    return InkShapeRecognitionResult.Empty;

                double minX = points.Min(point => point.X);
                double maxX = points.Max(point => point.X);
                double minY = points.Min(point => point.Y);
                double maxY = points.Max(point => point.Y);
                centroid = new GeoPoint2((minX + maxX) / 2.0, (minY + maxY) / 2.0);
                width = maxX - minX;
                height = maxY - minY;
            }

            if (!centroid.IsFinite || !IsFinite(width) || !IsFinite(height) ||
                width <= 0 || height <= 0 || points.Any(point => !point.IsFinite))
                return InkShapeRecognitionResult.Empty;

            var associatedStrokes = new StrokeCollection();
            foreach (var stroke in sourceStrokes)
                if (stroke != null && !associatedStrokes.Contains(stroke))
                    associatedStrokes.Add(stroke);

            return new InkShapeRecognitionResult(
                MapShapeName(candidate.Kind),
                new WpfPoint(centroid.X, centroid.Y),
                snapshot.CreateFrozenPointCollection(points),
                width,
                height,
                associatedStrokes);
        }

        private static WpfInkStrokeSnapshot CaptureWpfSnapshot(
            StrokeCollection sourceStrokes,
            Dispatcher ownerDispatcher)
        {
            // Capture, closure classification and Stroke provenance are provided by
            // the GeometryRecognition.Wpf 0.4.0 adapter. Community owns Dispatcher
            // scheduling only; it does not override closure or resample input ink.
            return WpfInkStrokeAdapter.Capture(sourceStrokes, ownerDispatcher);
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
