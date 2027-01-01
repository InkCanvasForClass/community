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
    /// All WPF Freezable access and source remapping is marshalled to the
    /// originating Stroke Dispatcher; only immutable values cross to workers.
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
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;

            var dispatcher = GetOwningDispatcher(sourceStrokes);
            var snapshot = InvokeOnDispatcher(dispatcher, () => WpfInkStrokeAdapter.Capture(sourceStrokes));
            var recognizer = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false));
            var recognition = recognizer.Recognize(snapshot.Strokes);
            return InvokeOnDispatcher(dispatcher, () => Map2DResult(snapshot, recognition));
        }

        public static async Task<InkShapeRecognitionResult> Recognize2DAsync(StrokeCollection sourceStrokes)
        {
            if (sourceStrokes == null || sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;

            var dispatcher = GetOwningDispatcher(sourceStrokes);
            var snapshot = InvokeOnDispatcher(dispatcher, () => WpfInkStrokeAdapter.Capture(sourceStrokes));
            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false))
                    .Recognize(snapshot.Strokes)).ConfigureAwait(false);

            return InvokeOnDispatcher(dispatcher, () => Map2DResult(snapshot, recognition));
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

            var dispatcher = GetOwningDispatcher(sourceStrokes);
            var snapshot = InvokeOnDispatcher(dispatcher, () => WpfInkStrokeAdapter.Capture(sourceStrokes));
            if (!snapshot.TryGetStrokeId(activeStroke, out string activeStrokeId))
                return InkGeometryRecognitionResult.Empty;

            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: false, recognize3D: true))
                    .Recognize(snapshot.Strokes)).ConfigureAwait(false);

            return InvokeOnDispatcher(dispatcher, () => Map3DResult(
                sourceStrokes.Count,
                activeStroke,
                activeStrokeId,
                snapshot,
                recognition,
                enableCuboid,
                enableSquarePyramid,
                enableTriangularPrism,
                enableTetrahedron));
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

        private static Dispatcher GetOwningDispatcher(StrokeCollection sourceStrokes)
        {
            return sourceStrokes[0].Dispatcher;
        }

        private static T InvokeOnDispatcher<T>(Dispatcher dispatcher, Func<T> action)
        {
            return dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action);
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
            RecognitionResult recognition)
        {
            if (recognition == null || recognition.Candidates.Count == 0)
                return InkShapeRecognitionResult.Empty;

            var candidate = recognition.Candidates
                .Where(shape => shape.Dimension == GeometryDimension.TwoD)
                .Where(shape => MapShapeName(shape.Kind) != null)
                .OrderByDescending(shape => IsSemantic2DShape(shape.Kind))
                .ThenByDescending(shape => shape.Confidence)
                .FirstOrDefault();

            if (candidate == null || candidate.Confidence < MinimumConfidence)
                return InkShapeRecognitionResult.Empty;

            var sourceStrokes = snapshot.ResolveSourceStrokes(candidate);
            if (sourceStrokes.Count == 0)
                return InkShapeRecognitionResult.Empty;

            var points = candidate.HotPoints.Count >= 2
                ? candidate.HotPoints
                : candidate.Vertices;
            if (points.Count < 2)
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

            return new InkShapeRecognitionResult(
                MapShapeName(candidate.Kind),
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
