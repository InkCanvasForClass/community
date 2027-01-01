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
    /// WPF InkCanvas integration for GeometryRecognition 0.3.0.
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

            var normalizedStrokes = NormalizeMultiStrokeEndpoints(snapshot.Strokes);
            var recognizer = new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false));
            var recognition = recognizer.Recognize(normalizedStrokes);
            Log2DCoreResult(snapshot, normalizedStrokes, recognition, activeStrokeId);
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

            var normalizedStrokes = NormalizeMultiStrokeEndpoints(snapshot.Strokes);
            var recognition = await Task.Run(() =>
                new GeometryRecognizer(CreateOptions(recognize2D: true, recognize3D: false))
                    .Recognize(normalizedStrokes)).ConfigureAwait(false);

            Log2DCoreResult(snapshot, normalizedStrokes, recognition, activeStrokeId);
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
                backendName: "GeometryRecognition 0.3.0");
        }

        private static RecognitionOptions CreateOptions(bool recognize2D, bool recognize3D)
        {
            return new RecognitionOptions
            {
                Recognize2D = recognize2D,
                Recognize3D = recognize3D,
                RecognizeCurvedSolids = true,
                EnableDiagnostics = true,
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

            // Filter before ranking: a low-confidence semantic hypothesis must not
            // hide a stronger usable candidate. When the caller identifies the stroke
            // just completed, only candidates containing that exact source stroke are
            // eligible; otherwise an older shape in the rolling context can be chosen.
            var evaluated = recognition.Candidates.Select(shape =>
            {
                var sources = snapshot.ResolveSourceStrokes(shape);
                bool hasActiveStroke = string.IsNullOrEmpty(activeStrokeId) ||
                    shape.SourceStrokes.Any(source => source.Id == activeStrokeId);
                string rejection = shape.Dimension != GeometryDimension.TwoD
                    ? "wrong-dimension"
                    : shape.Confidence < Minimum2DConfidence
                        ? "below-confidence"
                        : MapShapeName(shape.Kind) == null
                            ? "unsupported-kind"
                            : sources.Count == 0
                                ? "source-map-empty"
                                : !hasActiveStroke
                                    ? "active-stroke-not-in-candidate"
                                    : null;
                return new
                {
                    Shape = shape,
                    Sources = sources,
                    Rejection = rejection
                };
            }).ToArray();

            WriteRecognitionLog(
                "[GeometryRecognition 2D/Map] candidates=" +
                (evaluated.Length == 0
                    ? "none"
                    : string.Join(" | ", evaluated.Take(16).Select(item =>
                        $"{item.Shape.Dimension}/{item.Shape.Kind} conf={item.Shape.Confidence:P1}" +
                        $" src={item.Shape.SourceStrokes.Count}/{item.Sources.Count}" +
                        $" v={item.Shape.Vertices.Count} hp={item.Shape.HotPoints.Count}" +
                        $" => {item.Rejection ?? "eligible"}"))));

            var selected = evaluated
                .Where(item => item.Rejection == null)
                .OrderByDescending(item => IsSemantic2DShape(item.Shape.Kind))
                // Prefer concrete, correctable shape classes over the generic Polygon
                // fallback when both describe the same contour.
                .ThenByDescending(item => IsSpecific2DShape(item.Shape.Kind))
                .ThenByDescending(item => item.Shape.Confidence)
                .FirstOrDefault();

            if (selected == null)
            {
                WriteRecognitionLog(
                    $"[GeometryRecognition 2D/Map] no correctable candidate; active={activeStrokeId ?? "(not specified)"}, " +
                    $"inputStrokes={snapshot.Strokes.Count}.");
                return InkShapeRecognitionResult.Empty;
            }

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
            {
                WriteRecognitionLog(
                    $"[GeometryRecognition 2D/Map] reject {candidate.Kind}: invalid hot-point count={points.Count}, " +
                    $"vertices={candidate.Vertices.Count}, sourceStrokes={sourceStrokes.Count}.");
                return InkShapeRecognitionResult.Empty;
            }

            double minX = points.Min(point => point.X);
            double maxX = points.Max(point => point.X);
            double minY = points.Min(point => point.Y);
            double maxY = points.Max(point => point.Y);
            double width = maxX - minX;
            double height = maxY - minY;
            if (!IsFinite(width) || !IsFinite(height) || width <= 0 || height <= 0)
            {
                WriteRecognitionLog(
                    $"[GeometryRecognition 2D/Map] reject {candidate.Kind}: invalid bounds {width:0.##}x{height:0.##}.");
                return InkShapeRecognitionResult.Empty;
            }

            WpfPoint centroid = new WpfPoint((minX + maxX) / 2.0, (minY + maxY) / 2.0);
            if (candidate.Kind == ShapeKind.Circle)
            {
                // Circle correction must not inherit an oval aspect ratio from rough ink bounds.
                double diameter = (width + height) / 2.0;
                width = diameter;
                height = diameter;
            }
            else if (candidate.Kind == ShapeKind.Ellipse &&
                     TryBuildEllipseAxisHotPoints(sourceStrokes, out var ellipseCenter,
                         out var ellipseMajor, out var ellipseMinor, out var ellipseHotPoints))
            {
                centroid = ellipseCenter;
                width = ellipseMajor * 2.0;
                height = ellipseMinor * 2.0;
                points = ellipseHotPoints;
            }

            var hotPoints = snapshot.CreateFrozenPointCollection(points);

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

            var mappedResult = new InkShapeRecognitionResult(
                shapeName,
                centroid,
                hotPoints,
                width,
                height,
                associatedStrokes);

            WriteRecognitionLog(
                $"[GeometryRecognition 2D/Map] selected={candidate.Dimension}/{candidate.Kind}->{shapeName}, " +
                $"confidence={candidate.Confidence:P1}, sourceStrokes={associatedStrokes.Count}, " +
                $"vertices={candidate.Vertices.Count}, hotPoints={hotPoints.Count}, size={width:0.#}x{height:0.#}, " +
                $"center=({centroid.X:0.#},{centroid.Y:0.#}), detail={candidate.Diagnostic ?? "(none)"}.");
            return mappedResult;
        }

        private static WpfInkStrokeSnapshot CaptureWpfSnapshot(
            StrokeCollection sourceStrokes,
            Dispatcher ownerDispatcher)
        {
            var captureOptions = new WpfInkStrokeCaptureOptions
            {
                // WPF's default closure cutoff is capped at 8 px. A single continuous
                // triangle/circle often finishes a little short of its start; use a
                // bounded path-length-aware override, while leaving clearly open traces
                // to the adapter's normal closure detector.
                ClosedOverrideSelector = (stroke, _) =>
                {
                    var stylusPoints = stroke?.StylusPoints;
                    if (stylusPoints == null || stylusPoints.Count < 8)
                        return null;

                    double pathLength = 0;
                    for (int i = 1; i < stylusPoints.Count; i++)
                    {
                        double dx = stylusPoints[i].X - stylusPoints[i - 1].X;
                        double dy = stylusPoints[i].Y - stylusPoints[i - 1].Y;
                        pathLength += Math.Sqrt(dx * dx + dy * dy);
                    }

                    if (!IsFinite(pathLength) || pathLength < 60)
                        return null;

                    double dxEnd = stylusPoints[0].X - stylusPoints[stylusPoints.Count - 1].X;
                    double dyEnd = stylusPoints[0].Y - stylusPoints[stylusPoints.Count - 1].Y;
                    double endpointGap = Math.Sqrt(dxEnd * dxEnd + dyEnd * dyEnd);
                    double adaptiveTolerance = Math.Min(36.0, Math.Max(8.0, pathLength * 0.055));
                    return endpointGap <= adaptiveTolerance ? (bool?)true : null;
                }
            };

            return WpfInkStrokeAdapter.Capture(sourceStrokes, ownerDispatcher, captureOptions);
        }

        private static void Log2DCoreResult(
            WpfInkStrokeSnapshot snapshot,
            IReadOnlyList<GeometryRecognition.InkStroke> normalizedStrokes,
            RecognitionResult recognition,
            string activeStrokeId)
        {
            string input = string.Join(", ", normalizedStrokes.Take(20).Select(stroke =>
                $"{stroke.Id}:{stroke.Points.Count}p/{(stroke.IsClosed ? "closed" : "open")}"));
            string candidates = recognition.Candidates.Count == 0
                ? "none"
                : string.Join(" | ", recognition.Candidates.Take(16).Select(shape =>
                    $"{shape.Dimension}/{shape.Kind}={shape.Confidence:P1}" +
                    $" src={shape.SourceStrokes.Count} v={shape.Vertices.Count}" +
                    $" hp={shape.HotPoints.Count} e={shape.Edges.Count}" +
                    (string.IsNullOrWhiteSpace(shape.Diagnostic) ? "" : $" [{shape.Diagnostic}]")));

            var d = recognition.Diagnostics;
            string diagnostics = d == null
                ? "diagnostics=off"
                : $"graph={d.GraphVertexCount}v/{d.GraphEdgeCount}e/{d.GraphConnectedComponentCount}cc" +
                  $", cycles={d.TwoDCycleCount}, cycleStates={d.TwoDCycleSearchVisitedStates}" +
                  $", line={d.TwoDLinearStrokeCount}/{d.TwoDStrokeCount}" +
                  $", circleFits={d.TwoDCircleFitAttempts}, ellipseFits={d.TwoDEllipseFitAttempts}" +
                  $", ellipsePreflight={d.TwoDEllipsePreflightAcceptedCount}/{d.TwoDEllipsePreflightCount}" +
                  $", ellipseReject={d.TwoDEllipsePreflightTooFewPointsRejectCount}few/" +
                  $"{d.TwoDEllipsePreflightDegenerateRejectCount}deg/" +
                  $"{d.TwoDEllipsePreflightAngularCoverageRejectCount}coverage" +
                  $", curvatureReject={d.TwoDEllipseCurvatureRejectCount}" +
                  $", suppressed={d.TwoDContourAlternativeSuppressionCount}" +
                  $", arcLoops={d.TwoDArcEndpointLoopCount}" +
                  $", build={d.GraphBuildTotalMilliseconds:0.0}ms, 2D={d.TwoDRecognitionMilliseconds:0.0}ms";

            WriteRecognitionLog(
                $"[GeometryRecognition 2D/Core] input={snapshot.Strokes.Count} strokes [{input}], " +
                $"active={activeStrokeId ?? "(none)"}, candidates={recognition.Candidates.Count}: {candidates}; {diagnostics}.");
        }

        private static void WriteRecognitionLog(string message)
        {
            try
            {
                LogHelper.WriteLogToFile(message, LogHelper.LogType.Info);
            }
            catch
            {
                // Diagnostics must never interfere with pen-up recognition.
            }
        }

        private static bool TryBuildEllipseAxisHotPoints(
            IReadOnlyList<Stroke> sourceStrokes,
            out WpfPoint center,
            out double majorRadius,
            out double minorRadius,
            out IReadOnlyList<GeoPoint2> hotPoints)
        {
            center = new WpfPoint();
            majorRadius = 0;
            minorRadius = 0;
            hotPoints = Array.Empty<GeoPoint2>();

            var raw = sourceStrokes
                .Where(stroke => stroke?.StylusPoints != null)
                .SelectMany(stroke => stroke.StylusPoints)
                .Select(point => new GeoPoint2(point.X, point.Y))
                .Where(point => point.IsFinite)
                .ToArray();
            if (raw.Length < 20)
                return false;

            double meanX = raw.Average(point => point.X);
            double meanY = raw.Average(point => point.Y);
            double covarianceXX = 0;
            double covarianceYY = 0;
            double covarianceXY = 0;
            foreach (var point in raw)
            {
                double dx = point.X - meanX;
                double dy = point.Y - meanY;
                covarianceXX += dx * dx;
                covarianceYY += dy * dy;
                covarianceXY += dx * dy;
            }

            double angle = 0.5 * Math.Atan2(
                2.0 * covarianceXY, covarianceXX - covarianceYY);
            var majorAxis = new GeoPoint2(Math.Cos(angle), Math.Sin(angle));
            var minorAxis = new GeoPoint2(-majorAxis.Y, majorAxis.X);
            double minMajor = double.MaxValue;
            double maxMajor = double.MinValue;
            double minMinor = double.MaxValue;
            double maxMinor = double.MinValue;
            foreach (var point in raw)
            {
                var relative = point - new GeoPoint2(meanX, meanY);
                double majorProjection = GeoPoint2.Dot(relative, majorAxis);
                double minorProjection = GeoPoint2.Dot(relative, minorAxis);
                minMajor = Math.Min(minMajor, majorProjection);
                maxMajor = Math.Max(maxMajor, majorProjection);
                minMinor = Math.Min(minMinor, minorProjection);
                maxMinor = Math.Max(maxMinor, minorProjection);
            }

            majorRadius = (maxMajor - minMajor) / 2.0;
            minorRadius = (maxMinor - minMinor) / 2.0;
            if (!IsFinite(majorRadius) || !IsFinite(minorRadius) ||
                majorRadius < 6 || minorRadius < 6)
                return false;

            double centerMajor = (minMajor + maxMajor) / 2.0;
            double centerMinor = (minMinor + maxMinor) / 2.0;
            var centerValue = new GeoPoint2(meanX, meanY) +
                              majorAxis * centerMajor + minorAxis * centerMinor;
            if (majorRadius < minorRadius)
            {
                double radius = majorRadius;
                majorRadius = minorRadius;
                minorRadius = radius;
                var axis = majorAxis;
                majorAxis = minorAxis;
                minorAxis = axis * -1.0;
            }

            center = new WpfPoint(centerValue.X, centerValue.Y);
            hotPoints = new[]
            {
                centerValue - majorAxis * majorRadius,
                centerValue - minorAxis * minorRadius,
                centerValue + majorAxis * majorRadius,
                centerValue + minorAxis * minorRadius
            };
            return true;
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
        private static IReadOnlyList<GeometryRecognition.InkStroke> NormalizeMultiStrokeEndpoints(
            IReadOnlyList<GeometryRecognition.InkStroke> strokes)
        {
            if (strokes == null || strokes.Count < 2)
                return strokes ?? Array.Empty<GeometryRecognition.InkStroke>();

            var lengths = new List<double>(strokes.Count);
            foreach (var stroke in strokes)
            {
                double length = 0;
                for (int i = 1; i < stroke.Points.Count; i++)
                    length += GeoPoint2.Distance(stroke.Points[i - 1], stroke.Points[i]);
                if (IsFinite(length) && length > 0)
                    lengths.Add(length);
            }

            if (lengths.Count < 2)
                return strokes;

            lengths.Sort();
            double medianLength = lengths[lengths.Count / 2];
            double snapRadius = Math.Max(24.0, Math.Min(36.0, medianLength * 0.26));

            var endpoints = new List<(int StrokeIndex, bool IsFirst, GeoPoint2 Position)>();
            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                var stroke = strokes[strokeIndex];
                if (stroke.IsClosed || stroke.Points.Count < 2)
                    continue;

                endpoints.Add((strokeIndex, true, stroke.Points[0]));
                endpoints.Add((strokeIndex, false, stroke.Points[stroke.Points.Count - 1]));
            }

            if (endpoints.Count < 4)
                return strokes;

            var nearest = Enumerable.Repeat(-1, endpoints.Count).ToArray();
            for (int i = 0; i < endpoints.Count; i++)
            {
                double bestDistance = snapRadius;
                double secondDistance = double.MaxValue;
                int bestIndex = -1;

                for (int j = 0; j < endpoints.Count; j++)
                {
                    if (i == j || endpoints[i].StrokeIndex == endpoints[j].StrokeIndex)
                        continue;

                    GeoPoint2 rayI = GetEndpointRay(strokes[endpoints[i].StrokeIndex], endpoints[i].IsFirst);
                    GeoPoint2 rayJ = GetEndpointRay(strokes[endpoints[j].StrokeIndex], endpoints[j].IsFirst);
                    if (rayI.Length <= 1e-6 || rayJ.Length <= 1e-6)
                        continue;

                    // Do not weld endpoints that merely face the same direction on
                    // nearby parallel strokes (for example, two stacked rectangles).
                    // Corners and genuine end-to-end joins have a materially different
                    // pair of inward rays.
                    double rayAlignment = GeoPoint2.Dot(rayI.Normalized, rayJ.Normalized);
                    if (rayAlignment > Math.Cos(20.0 * Math.PI / 180.0))
                        continue;

                    double distance = GeoPoint2.Distance(
                        endpoints[i].Position, endpoints[j].Position);
                    if (distance < bestDistance)
                    {
                        // The radius is only a search cutoff, not a competing endpoint.
                        // Record a second-nearest candidate only after a real best match
                        // has already been found; otherwise valid near-limit gaps are
                        // incorrectly rejected as ambiguous.
                        if (bestIndex >= 0)
                            secondDistance = bestDistance;
                        bestDistance = distance;
                        bestIndex = j;
                    }
                    else if (distance < secondDistance)
                    {
                        secondDistance = distance;
                    }
                }

                // Equal/near-equal alternatives are deliberately left untouched:
                // snapping an ambiguous endpoint could join two adjacent diagrams.
                if (bestIndex >= 0 &&
                    (secondDistance == double.MaxValue ||
                     secondDistance - bestDistance >= Math.Max(4.0, bestDistance * 0.25)))
                    nearest[i] = bestIndex;
            }

            var firstOverrides = new Dictionary<int, GeoPoint2>();
            var lastOverrides = new Dictionary<int, GeoPoint2>();
            for (int i = 0; i < nearest.Length; i++)
            {
                int partner = nearest[i];
                if (partner <= i || nearest[partner] != i)
                    continue;

                GeoPoint2 midpoint = (endpoints[i].Position + endpoints[partner].Position) / 2.0;
                var first = endpoints[i];
                var second = endpoints[partner];
                if (first.IsFirst)
                    firstOverrides[first.StrokeIndex] = midpoint;
                else
                    lastOverrides[first.StrokeIndex] = midpoint;

                if (second.IsFirst)
                    firstOverrides[second.StrokeIndex] = midpoint;
                else
                    lastOverrides[second.StrokeIndex] = midpoint;
            }

            if (firstOverrides.Count == 0 && lastOverrides.Count == 0)
                return strokes;

            var normalized = new GeometryRecognition.InkStroke[strokes.Count];
            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                var source = strokes[strokeIndex];
                if (!firstOverrides.ContainsKey(strokeIndex) &&
                    !lastOverrides.ContainsKey(strokeIndex))
                {
                    normalized[strokeIndex] = source;
                    continue;
                }

                var samples = new InkSample[source.Samples.Count];
                for (int pointIndex = 0; pointIndex < source.Samples.Count; pointIndex++)
                {
                    InkSample sample = source.Samples[pointIndex];
                    GeoPoint2 position = sample.Position;
                    if (pointIndex == 0 &&
                        firstOverrides.TryGetValue(strokeIndex, out GeoPoint2 first))
                        position = first;
                    else if (pointIndex == source.Samples.Count - 1 &&
                             lastOverrides.TryGetValue(strokeIndex, out GeoPoint2 last))
                        position = last;

                    samples[pointIndex] = new InkSample(
                        position, sample.Pressure, sample.TimestampMilliseconds);
                }

                normalized[strokeIndex] = GeometryRecognition.InkStroke.FromSamples(
                    samples, source.Id, source.IsClosed, source.LineStyle);
            }

            return normalized;
        }

        private static GeoPoint2 GetEndpointRay(
            GeometryRecognition.InkStroke stroke,
            bool isFirst)
        {
            int lastIndex = stroke.Points.Count - 1;
            return isFirst
                ? stroke.Points[1] - stroke.Points[0]
                : stroke.Points[lastIndex - 1] - stroke.Points[lastIndex];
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
