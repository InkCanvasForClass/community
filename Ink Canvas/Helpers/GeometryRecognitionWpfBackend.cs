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
            if (recognition == null || recognition.Candidates.Count == 0)
                return InkShapeRecognitionResult.Empty;

            // Recognition and geometric fitting are owned by GeometryRecognition.
            // This adapter only selects the active-stroke candidate and maps its
            // immutable geometry back to the original WPF Stroke instances.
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
                .Where(item => item.Sources.Count > 0)
                .OrderByDescending(item => IsSemantic2DShape(item.Shape.Kind))
                .ThenByDescending(item => IsSpecific2DShape(item.Shape.Kind))
                .ThenByDescending(item => item.Shape.Confidence)
                .FirstOrDefault();

            if (selected == null)
                return InkShapeRecognitionResult.Empty;

            var candidate = selected.Shape;
            var sourceStrokes = selected.Sources;
            IReadOnlyList<GeoPoint2> points;

            if ((candidate.Kind == ShapeKind.Circle || candidate.Kind == ShapeKind.Ellipse) &&
                candidate.ConicGeometry != null)
            {
                // 0.4.0 returns validated conic parameters and five controls:
                // center, +major, -major, +minor, -minor. The ink-correction
                // contract expects four ordered axis endpoints.
                var conic = candidate.ConicGeometry;
                points = new[]
                {
                    conic.ControlPoints[2],
                    conic.ControlPoints[4],
                    conic.ControlPoints[1],
                    conic.ControlPoints[3]
                };
                var associatedRoundStrokes = new StrokeCollection();
                foreach (var stroke in sourceStrokes)
                    if (stroke != null && !associatedRoundStrokes.Contains(stroke))
                        associatedRoundStrokes.Add(stroke);

                return new InkShapeRecognitionResult(
                    MapShapeName(candidate.Kind),
                    new WpfPoint(conic.Center.X, conic.Center.Y),
                    snapshot.CreateFrozenPointCollection(points),
                    conic.MajorRadius * 2.0,
                    conic.MinorRadius * 2.0,
                    associatedRoundStrokes);
            }

            // Polygon vertices come from the core topology model. Normalize only
            // duplicate/collinear graph vertices for the existing WPF correction
            // contract; do not infer or refit triangle/polygon geometry here.
            points = IsPolygon2DShape(candidate.Kind)
                ? candidate.Vertices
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

            var centroid = new WpfPoint((minX + maxX) / 2.0, (minY + maxY) / 2.0);
            var hotPoints = snapshot.CreateFrozenPointCollection(points);
            var associatedStrokes = new StrokeCollection();
            foreach (var stroke in sourceStrokes)
                if (stroke != null && !associatedStrokes.Contains(stroke))
                    associatedStrokes.Add(stroke);

            string shapeName = MapShapeName(candidate.Kind);
            if (shapeName == "Polygon" && hotPoints.Count == 4)
                shapeName = "Quadrilateral";

            return new InkShapeRecognitionResult(
                shapeName, centroid, hotPoints, width, height, associatedStrokes);
        }
























        private static WpfInkStrokeSnapshot CaptureWpfSnapshot(
            StrokeCollection sourceStrokes,
            Dispatcher ownerDispatcher)
        {
            // The NuGet adapter owns stroke closure classification and immutable capture.
            return WpfInkStrokeAdapter.Capture(sourceStrokes, ownerDispatcher);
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

        /// <summary>
        /// Multi-stroke WPF contours often miss exact endpoint coincidence by a few
        /// pixels. Snap only reciprocal, unambiguous endpoint pairs in the immutable
        /// recognizer snapshot; original WPF strokes and their provenance remain intact.
        /// This is intentionally WPF-specific and does not alter saved/rendered ink.
        /// </summary>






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
