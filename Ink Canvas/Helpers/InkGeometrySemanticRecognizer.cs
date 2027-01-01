using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Ink;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// A conservative, backend-independent semantic pass for 2D projections of common
    /// wire-frame solids. It never modifies input Stroke instances or their StylusPoints.
    /// </summary>
    internal static class InkGeometrySemanticRecognizer
    {
        private const double MinimumEndpointSnapTolerance = 14.0;
        private const double MaximumEndpointSnapTolerance = 28.0;
        private const double MinimumEdgeLength = 12.0;
        private const double MinimumDashFragmentLength = 4.0;
        private const double MinimumSimplificationTolerance = 8.0;
        private const double MaximumSimplificationTolerance = 16.0;
        private const int MaximumSimplifiedPointCount = 256;
        private const int MaximumSemanticSegmentCount = 12;
        private const double ParallelAngleTolerance = 0.32; // approximately 18.3 degrees

        // Test-only, side-effect-free stage diagnostics. This deliberately does not
        // write to the application log or alter the production recognition path.
        internal static string GetDiagnosticReport(StrokeCollection strokes, Stroke activeStroke)
        {
            var report = new StringBuilder();
            report.AppendLine("=== Hand-drawn geometry diagnostic ===");
            report.AppendLine($"input.strokes={strokes?.Count ?? 0}; activeStrokeIndex={(strokes == null || activeStroke == null ? -1 : strokes.IndexOf(activeStroke))}");
            if (strokes == null || activeStroke == null || !strokes.Contains(activeStroke))
                return report.AppendLine("stop=invalid-input-or-active-stroke-not-in-context").ToString();

            var raw = new List<RawSegment>();
            var strokeSegmentCounts = new List<int>();
            for (int i = 0; i < strokes.Count; i++)
            {
                int before = raw.Count;
                bool accepted = ExtractStrokeFeatures(strokes[i], raw);
                strokeSegmentCounts.Add(raw.Count - before);
                report.AppendLine($"stroke[{i}].points={strokes[i].StylusPoints?.Count ?? 0}; extractedSegments={raw.Count - before}; accepted={accepted}");
            }
            report.AppendLine($"stage1.rawSegments={raw.Count}; strokesWithSegments={strokeSegmentCounts.Count(count => count > 0)}");
            for (int i = 0; i < raw.Count; i++)
            {
                var segment = raw[i];
                report.AppendLine($"  raw[{i}]={segment.Start.X:F1},{segment.Start.Y:F1}->{segment.End.X:F1},{segment.End.Y:F1}; sources=[{string.Join(",", segment.SourceStrokes.Select(source => strokes.IndexOf(source)))}]; corners={segment.StartIsSemanticCorner}/{segment.EndIsSemanticCorner}");
            }
            if (raw.Count < 3)
                return report.AppendLine("stop=raw-segment-count-below-3").ToString();

            double medianLength = Median(raw.Select(segment => Distance(segment.Start, segment.End)));
            double snapTolerance = Math.Max(MinimumEndpointSnapTolerance,
                Math.Min(MaximumEndpointSnapTolerance, medianLength * 0.18));
            var merged = MergeCollinearPenLiftFragments(raw, snapTolerance);
            report.AppendLine($"stage2.penLiftMerge: before={raw.Count}; after={merged.Count}; merged={raw.Count - merged.Count}; endpointSnapTolerance={snapTolerance:F2}");
            for (int i = 0; i < merged.Count; i++)
            {
                var segment = merged[i];
                report.AppendLine($"  merged[{i}]={segment.Start.X:F1},{segment.Start.Y:F1}->{segment.End.X:F1},{segment.End.Y:F1}; sources=[{string.Join(",", segment.SourceStrokes.Select(source => strokes.IndexOf(source)))}]");
            }
            var junctionSegments = SplitAtNearbyHandDrawnJunctions(merged, snapTolerance);
            report.AppendLine($"stage2.junctionProjection: before={merged.Count}; after={junctionSegments.Count}; splitDelta={junctionSegments.Count - merged.Count}");
            for (int i = 0; i < junctionSegments.Count; i++)
            {
                var segment = junctionSegments[i];
                report.AppendLine($"  junction[{i}]={segment.Start.X:F1},{segment.Start.Y:F1}->{segment.End.X:F1},{segment.End.Y:F1}; sources=[{string.Join(",", segment.SourceStrokes.Select(source => strokes.IndexOf(source)))}]");
            }

            var graph = BuildHandDrawnGeometryGraph(junctionSegments);
            report.AppendLine($"stage3.graph: vertices={graph.Vertices.Count}; edges={graph.Edges.Count}; components={graph.Components.Count}");
            for (int i = 0; i < graph.Vertices.Count; i++)
                report.AppendLine($"  vertex[{i}]={graph.Vertices[i].Position.X:F1},{graph.Vertices[i].Position.Y:F1}; semanticCorner={graph.Vertices[i].IsSemanticCorner}");
            var strokeIds = strokes.Select((stroke, index) => new { stroke, index })
                .ToDictionary(item => item.stroke, item => item.index);
            for (int c = 0; c < graph.Components.Count; c++)
            {
                var component = graph.Components[c];
                report.AppendLine($"component[{c}]: vertices={component.Vertices.Count}; edges={component.Edges.Count}; degrees=[{string.Join(",", component.GetDegrees())}]; sources=[{string.Join(",", component.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id))}]; containsActive={component.ContainsStroke(activeStroke)}");
                foreach (var edge in component.Edges)
                {
                    report.AppendLine($"  edge {edge.Start}-{edge.End} ({graph.Vertices[edge.Start].Position.X:F1},{graph.Vertices[edge.Start].Position.Y:F1}->{graph.Vertices[edge.End].Position.X:F1},{graph.Vertices[edge.End].Position.Y:F1}): sources=[{string.Join(",", edge.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id))}]");
                }

                var core = CreateTopologyCore(graph, component);
                if (core == null)
                {
                    report.AppendLine($"stage4.core[{c}]: null (remaining edges below minimum); originalEdges={component.Edges.Count}");
                    continue;
                }
                report.AppendLine($"stage4.core[{c}]: vertices={core.Vertices.Count}; edges={core.Edges.Count}; degrees=[{string.Join(",", core.GetDegrees())}]; removedEdges={component.Edges.Count - core.Edges.Count}; sources=[{string.Join(",", core.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id))}]; containsActive={core.ContainsStroke(activeStroke)}");

                bool topology = TryMatchSolidTopology(core, true, true, true, true, out var exactType, out var exactScore);
                report.AppendLine($"stage5.exactTopology[{c}]: matched={topology}; type={exactType}; score={exactScore:F3}; cuboidGraph={IsCuboidGraphTopology(core)}");
                bool subgraph = TryMatchSolidSubgraph(graph, core, activeStroke, true, true, true, true,
                    out var matched, out var matchedType, out var matchedScore);
                report.AppendLine($"stage5.subgraphMatch[{c}]: matched={subgraph}; type={matchedType}; score={matchedScore:F3}; matchedVertices={matched?.Vertices.Count ?? 0}; matchedEdges={matched?.Edges.Count ?? 0}; matchedSources=[{string.Join(",", matched?.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id) ?? Enumerable.Empty<int>())}]");
                if (subgraph && matched != null)
                {
                    var discardedSources = component.Edges.Where(edge => !matched.Edges.Contains(edge))
                        .SelectMany(edge => edge.SourceStrokes).ToHashSet();
                    report.AppendLine($"  provenance: sharedAcrossComponents={graph.IsAnySourceStrokeSharedAcrossComponents(matched)}; selectedSourcesWithDiscardedGeometry={string.Join(",", matched.SourceStrokes.Where(discardedSources.Contains).Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1))}; incompatibleStyles={matched.Edges.Count(edge => !HaveCompatibleDrawingAttributes(edge.SourceStrokes))}");
                }
            }

            var branchAwareMerged = MergeCollinearPenLiftFragments(
                raw, snapTolerance, allowJunctionSeamMerge: true);
            report.AppendLine($"stage2.branchAwareMerge: before={raw.Count}; after={branchAwareMerged.Count}; merged={raw.Count - branchAwareMerged.Count}");
            for (int i = 0; i < branchAwareMerged.Count; i++)
            {
                var segment = branchAwareMerged[i];
                report.AppendLine($"  branchAware[{i}]={segment.Start.X:F1},{segment.Start.Y:F1}->{segment.End.X:F1},{segment.End.Y:F1}; sources=[{string.Join(",", segment.SourceStrokes.Select(source => strokes.IndexOf(source)))}]");
            }

            var branchAwareGraph = BuildHandDrawnGeometryGraph(
                branchAwareMerged, allowSingleEndpointSupportSnap: true);
            report.AppendLine($"stage3.branchAwareGraph: vertices={branchAwareGraph.Vertices.Count}; edges={branchAwareGraph.Edges.Count}; components={branchAwareGraph.Components.Count}");
            for (int c = 0; c < branchAwareGraph.Components.Count; c++)
            {
                var component = branchAwareGraph.Components[c];
                report.AppendLine($"branchAware.component[{c}]: vertices={component.Vertices.Count}; edges={component.Edges.Count}; degrees=[{string.Join(",", component.GetDegrees())}]; sources=[{string.Join(",", component.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id))}]; containsActive={component.ContainsStroke(activeStroke)}");
                foreach (var edge in component.Edges)
                    report.AppendLine($"  branchAware.edge {edge.Start}-{edge.End}: sources=[{string.Join(",", edge.SourceStrokes.Select(source => strokeIds.TryGetValue(source, out int id) ? id : -1).OrderBy(id => id))}]");
            }
            var branchAwareResult = AnalyzeGraph(
                branchAwareGraph, activeStroke, strokes.Count,
                true, true, true, true, requireWholeComponentMatch: true);
            var branchAwareComponent = branchAwareGraph.Components
                .FirstOrDefault(component => component.ContainsStroke(activeStroke));
            if (branchAwareComponent != null)
            {
                var branchVisibility = InferEdgeVisibility(branchAwareComponent);
                foreach (var edge in branchAwareComponent.Edges)
                {
                    report.AppendLine($"  visibility.edge {edge.Start}-{edge.End}: sources=[{string.Join(",", edge.SourceStrokes.Select(source => strokes.IndexOf(source)).OrderBy(index => index))}]; separatedFragments={HasSeparatedSourceFragments(edge.SourceStrokes)}; visibility={branchVisibility[edge].Visibility}; style={branchVisibility[edge].LineStyle}; face={branchVisibility[edge].OccludedByFaceId ?? "none"}");
                }

                foreach (int vertex in branchAwareComponent.VerticesByIndex.Keys)
                {
                    var incidentEdges = branchAwareComponent.Edges
                        .Where(edge => edge.Start == vertex || edge.End == vertex)
                        .ToArray();
                    if (incidentEdges.Length != 3)
                        continue;

                    Point vertexPosition = branchAwareComponent.VerticesByIndex[vertex].Position;
                    var containingFaces = FindSolidFaceCycles(branchAwareComponent)
                        .Where(face => face.Vertices.Length == 4 && !face.Vertices.Contains(vertex))
                        .Select(face => new
                        {
                            Face = face,
                            Polygon = face.Vertices.Select(index =>
                                branchAwareComponent.VerticesByIndex[index].Position).ToArray()
                        })
                        .Where(item => IsConvexPolygon(item.Polygon) &&
                                       IsStrictlyInsidePolygon(vertexPosition, item.Polygon))
                        .Select(item => item.Face.Id)
                        .ToArray();
                    report.AppendLine($"  visibility.vertex[{vertex}]={vertexPosition.X:F1},{vertexPosition.Y:F1}; degree=3; separatedIncidentEdges={incidentEdges.Count(edge => HasSeparatedSourceFragments(edge.SourceStrokes))}; sourceSets=[{string.Join(";", incidentEdges.Select(edge => string.Join(",", edge.SourceStrokes.Select(source => strokes.IndexOf(source)).OrderBy(index => index))))}]; containingFaces=[{string.Join(",", containingFaces)}]");
                }
            }

            report.AppendLine($"branchAware.final: success={branchAwareResult.Result.IsSuccess}; type={branchAwareResult.Result.SolidType}; score={branchAwareResult.Result.TopologyScore:F3}; semanticEdges={branchAwareResult.Result.Segments.Count}; sourceStrokes={branchAwareResult.Result.StrokesToRemove?.Count ?? 0}");

            var finalResult = Recognize(strokes, activeStroke);
            report.AppendLine($"final: success={finalResult.IsSuccess}; type={finalResult.SolidType}; score={finalResult.TopologyScore:F3}; semanticEdges={finalResult.Segments.Count}; sourceStrokes={finalResult.StrokesToRemove?.Count ?? 0}");
            for (int i = 0; i < (finalResult.Segments?.Count ?? 0); i++)
            {
                var segment = finalResult.Segments[i];
                report.AppendLine($"  final.segment[{i}]={segment.Start.X:F1},{segment.Start.Y:F1}->{segment.End.X:F1},{segment.End.Y:F1}; source={strokes.IndexOf(segment.SourceStroke)}; visibility={segment.Visibility}; style={segment.LineStyle}; face={segment.OccludedByFaceId ?? "none"}");
            }
            return report.ToString();
        }

        public static InkGeometryRecognitionResult Recognize(
            StrokeCollection canvasStrokes,
            Stroke activeStroke)
        {
            return Recognize(canvasStrokes, activeStroke, InkGeometryContextManager.DefaultContextStrokeCount);
        }

        public static InkGeometryRecognitionResult Recognize(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int contextStrokeCount)
        {
            return Recognize(canvasStrokes, activeStroke, contextStrokeCount, true, true, true, true, null);
        }

        public static InkGeometryRecognitionResult Recognize(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int contextStrokeCount,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron)
        {
            return Recognize(canvasStrokes, activeStroke, contextStrokeCount,
                enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron, null);
        }

        internal static InkGeometryRecognitionResult Recognize(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int contextStrokeCount,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            IList<InkShapeRecognitionResult> backendHints)
        {
            if (canvasStrokes == null || activeStroke == null)
                return InkGeometryRecognitionResult.Empty;

            return AnalyzeWithContextExpansion(
                canvasStrokes, activeStroke, contextStrokeCount,
                enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                backendHints);

        }

        internal static InkGeometryRecognitionResult RecognizeWithContextWindow(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int contextStrokeCount)
        {
            if (canvasStrokes == null || activeStroke == null)
                return InkGeometryRecognitionResult.Empty;

            return AnalyzeWithContextExpansion(
                canvasStrokes, activeStroke, contextStrokeCount,
                true, true, true, true);
        }

        private static InkGeometryRecognitionResult AnalyzeWithContextExpansion(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int contextStrokeCount,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            IList<InkShapeRecognitionResult> backendHints = null)
        {
            int windowSize = Math.Max(5, Math.Min(80, contextStrokeCount));
            while (true)
            {
                var snapshot = InkGeometryContextManager.Capture(canvasStrokes, activeStroke, windowSize);
                var attempt = AnalyzeSnapshot(
                    snapshot, activeStroke, snapshot.Count,
                    enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                    backendHints);

                if (attempt.Result.IsSuccess || !attempt.HasPromisingPartialTopology || windowSize >= 80)
                    return attempt.Result;

                int expandedWindowSize = windowSize < 40 ? 40 : 80;
                if (expandedWindowSize <= windowSize || snapshot.Count >= canvasStrokes.Count)
                    return attempt.Result;

                windowSize = expandedWindowSize;
            }
        }

        private static RecognitionAttempt AnalyzeSnapshot(
            StrokeCollection snapshot,
            Stroke activeStroke,
            int windowSize,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            IList<InkShapeRecognitionResult> backendHints = null)
        {
            var rawSegments = new List<RawSegment>();
            foreach (Stroke stroke in snapshot)
            {
                if (!ExtractStrokeFeatures(stroke, rawSegments, backendHints))
                    continue;
            }

            if (rawSegments.Count < 3)
                return RecognitionAttempt.Empty;

            // Keep the production topology path aligned with the diagnostic
            // pipeline: join collinear pen-lift fragments, then restore genuine
            // junction vertices before graph construction. The original Stroke
            // instances remain the provenance owners; no StylusPoints are changed.
            double medianSegmentLength = Median(rawSegments.Select(segment =>
                Distance(segment.Start, segment.End)));
            double endpointSnapTolerance = Math.Max(MinimumEndpointSnapTolerance,
                Math.Min(MaximumEndpointSnapTolerance, medianSegmentLength * 0.18));
            var mergedSegments = MergeCollinearPenLiftFragments(rawSegments, endpointSnapTolerance);
            var topologySegments = SplitAtNearbyHandDrawnJunctions(
                mergedSegments, endpointSnapTolerance);

            var graph = BuildHandDrawnGeometryGraph(topologySegments);
            var primaryAttempt = AnalyzeGraph(
                graph, activeStroke, windowSize,
                enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                requireWholeComponentMatch: false);

            // The primary graph can recognize a solid while losing short endpoint
            // fragments from the source set (for example, the first/last dash at a
            // hidden corner). Only pay for the stricter branch-aware interpretation
            // when the primary success does not account for every extracted source.
            int extractedSourceCount = rawSegments
                .SelectMany(segment => segment.SourceStrokes)
                .Distinct()
                .Count();
            int primarySourceCount = primaryAttempt.Result.StrokesToRemove?.Count ?? 0;
            if (primaryAttempt.Result.IsSuccess &&
                primarySourceCount >= extractedSourceCount)
                return primaryAttempt;

            // A projected T-junction can be a false 2D connection: two short,
            // nearly collinear fragments may belong to one solid edge while a
            // separate edge endpoint happens to land near their pen-lift seam.
            // The branch-aware graph is stricter: it must match the entire connected
            // component, without dropping any edge or source Stroke.
            var branchAwareMerge = MergeCollinearPenLiftFragments(
                rawSegments, endpointSnapTolerance, allowJunctionSeamMerge: true);
            var branchAwareGraph = BuildHandDrawnGeometryGraph(
                branchAwareMerge, allowSingleEndpointSupportSnap: true);
            var branchAwareAttempt = AnalyzeGraph(
                branchAwareGraph, activeStroke, windowSize,
                enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                requireWholeComponentMatch: true);

            int branchAwareSourceCount = branchAwareAttempt.Result.StrokesToRemove?.Count ?? 0;
            if (branchAwareAttempt.Result.IsSuccess &&
                (!primaryAttempt.Result.IsSuccess || branchAwareSourceCount > primarySourceCount))
                return branchAwareAttempt;

            return primaryAttempt;
        }

        private static RecognitionAttempt AnalyzeGraph(
            Graph graph,
            Stroke activeStroke,
            int windowSize,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            bool requireWholeComponentMatch)
        {
            if (graph.Components.Count == 0)
                return RecognitionAttempt.Empty;

            for (int componentIndex = 0; componentIndex < graph.Components.Count; componentIndex++)
            {
                var component = graph.Components[componentIndex];
                if (!component.ContainsStroke(activeStroke))
                    continue;

                // Ignore dangling construction strokes while retaining only the
                // graph's 2-core. This is deliberately conservative: a source Stroke
                // that contributes both to the solid and to discarded geometry makes
                // whole-Stroke replacement unsafe and is rejected below.
                var candidate = CreateTopologyCore(graph, component);
                if (candidate != null &&
                    TryCollapseSingleDegreeTwoVertexToSolidTopology(
                        graph, candidate,
                        enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                        out var collapsedCandidate))
                {
                    candidate = collapsedCandidate;
                }

                if (candidate == null)
                {
                    // A partial solid may have leaves until its missing edges are
                    // supplied by older context. Preserve the original component's
                    // retry signal instead of letting core pruning suppress expansion.
                    bool partialPromising = component.Vertices.Count >= 4 &&
                                            component.Vertices.Count <= 8 &&
                                            component.Edges.Count >= 3 &&
                                            component.Edges.Count <= 12;
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, partialPromising);
                }

                if (!candidate.ContainsStroke(activeStroke))
                {
                    // The newest stroke may be one edge of a still-incomplete solid
                    // whose current 2-core does not retain every edge yet. Keep the
                    // original component eligible for context expansion; once a full
                    // core exists, the active-stroke ownership check is applied again.
                    bool partialPromising = component.Vertices.Count >= 4 &&
                                            component.Vertices.Count <= 8 &&
                                            component.Edges.Count >= 3 &&
                                            component.Edges.Count <= 12;
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, partialPromising);
                }

                bool promising = candidate.Vertices.Count >= 4 &&
                                 candidate.Vertices.Count <= 8 &&
                                 candidate.Edges.Count >= 3 &&
                                 candidate.Edges.Count <= 12;

                if (!TryMatchSolidSubgraph(
                    graph, candidate, activeStroke,
                    enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                    out var matchedComponent, out var solidType, out var topologyScore))
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, promising);

                candidate = matchedComponent;
                if (requireWholeComponentMatch &&
                    (candidate.Edges.Count != component.Edges.Count ||
                     component.SourceStrokes.Any(source => !candidate.SourceStrokes.Contains(source)) ||
                     candidate.SourceStrokes.Any(source => !component.SourceStrokes.Contains(source))))
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, promising);

                AbsorbCollinearRetraceSources(graph, component, candidate);

                if (topologyScore < 0.82 || component.SourceStrokes.Count < 1)
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, promising);

                // Removing a WPF Stroke removes all of its segments. Never correct a
                // component if one source Stroke also contributes geometry to another
                // disconnected component.
                if (graph.IsAnySourceStrokeSharedAcrossComponents(candidate))
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, promising);

                var sources = new StrokeCollection();
                foreach (Stroke source in candidate.SourceStrokes)
                    sources.Add(source);

                // A WPF Stroke is indivisible. If any selected source also owns a
                // pruned branch, replacing it would silently erase user ink.
                var discardedSources = component.Edges
                    .Where(edge => !candidate.Edges.Contains(edge))
                    .SelectMany(edge => edge.SourceStrokes)
                    .ToHashSet();
                if (candidate.SourceStrokes.Any(discardedSources.Contains))
                    return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, false);

                var edgeVisibility = InferEdgeVisibility(candidate);
                var segments = new List<InkGeometryLineSegment>(candidate.Edges.Count);
                foreach (var edge in candidate.Edges)
                {
                    // Several strokes may form one hand-drawn edge (for example, a
                    // line continued after lifting the pen). They can be replaced only
                    // when their visible drawing styles agree; otherwise preserve input.
                    if (!HaveCompatibleDrawingAttributes(edge.SourceStrokes))
                        return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, false);

                    // A sequence of separated, collinear source strokes can be an
                    // intentional hidden-edge dash pattern. Replacing the entire
                    // source set with one semantic edge would erase those gaps (and
                    // could turn a hidden edge into a solid one). WPF Stroke is
                    // indivisible, so conservatively keep the original component.
                    var visibility = edgeVisibility[edge];
                    if (HasSeparatedDashFragments(edge.SourceStrokes) &&
                        (visibility.Visibility != InkGeometryEdgeVisibility.Hidden ||
                         visibility.LineStyle != InkGeometryLineStyle.Dashed))
                        return new RecognitionAttempt(InkGeometryRecognitionResult.Empty, false);
                    segments.Add(new InkGeometryLineSegment(
                        graph.Vertices[edge.Start].Position,
                        graph.Vertices[edge.End].Position,
                        edge.SourceStrokes.First(),
                        visibility.Visibility,
                        visibility.LineStyle,
                        visibility.OccludedByFaceId));
                }

                var result = new InkGeometryRecognitionResult(
                    solidType,
                    topologyScore,
                    windowSize,
                    sources,
                    segments);

                return new RecognitionAttempt(result, true);
            }

            return RecognitionAttempt.Empty;
        }

        private static bool ExtractStrokeFeatures(
            Stroke stroke,
            IList<RawSegment> output,
            IList<InkShapeRecognitionResult> backendHints = null)
        {
            if (stroke == null || stroke.StylusPoints == null || stroke.StylusPoints.Count < 2)
                return false;

            if (stroke.DrawingAttributes != null && stroke.DrawingAttributes.IsHighlighter)
                return false;

            var points = new List<Point>(stroke.StylusPoints.Count);
            foreach (var stylusPoint in stroke.StylusPoints)
            {
                var point = stylusPoint.ToPoint();
                if (!IsFinite(point))
                    return false;

                if (points.Count == 0 || Distance(points[points.Count - 1], point) > 1.5)
                    points.Add(point);
            }

            if (points.Count < 2)
                return false;

            double simplificationTolerance = CalculateSimplificationTolerance(points);
            var simplified = SimplifyHandDrawnPath(points, simplificationTolerance);
            if (simplified.Count < 2 || simplified.Count > MaximumSimplifiedPointCount)
                return false;

            // RDP retains some local extrema on a naturally wobbly edge. Those are
            // useful samples, but they are not necessarily semantic corners. Keep only
            // persistent multi-scale turns as graph anchors; the points between anchors
            // describe one curved hand-drawn edge, not many separate edges.
            bool closed = simplified.Count > 3 &&
                          Distance(simplified[0], simplified[simplified.Count - 1]) <= simplificationTolerance;
            var semanticCorners = FindSemanticCornerIndices(simplified, simplificationTolerance);
            AddBackendCornerHints(stroke, simplified, semanticCorners, backendHints, simplificationTolerance);

            // A closed contour can begin anywhere along an edge. Treating the pen-down
            // seam as a mandatory graph vertex creates an artificial extra edge and can
            // split one real side into two. Rotate the closed path to a detected corner
            // before extracting semantic segments, so its duplicated first/last point
            // is a real corner rather than an arbitrary start location.
            if (closed && semanticCorners.Count > 0)
            {
                int pivot = semanticCorners.OrderBy(index => index).First();
                if (pivot > 0 && pivot < simplified.Count - 1)
                {
                    var rotated = new List<Point>(simplified.Count);
                    int uniqueCount = simplified.Count - 1;
                    for (int offset = 0; offset < uniqueCount; offset++)
                        rotated.Add(simplified[(pivot + offset) % uniqueCount]);
                    rotated.Add(rotated[0]);
                    simplified = rotated;
                    semanticCorners = FindSemanticCornerIndices(simplified, simplificationTolerance);
                    AddBackendCornerHints(stroke, simplified, semanticCorners, backendHints, simplificationTolerance);
                }
            }

            var anchors = new SortedSet<int> { 0, simplified.Count - 1 };
            foreach (int cornerIndex in semanticCorners)
                anchors.Add(cornerIndex);

            if (anchors.Count < 2 || anchors.Count - 1 > MaximumSemanticSegmentCount)
                return false;

            // Stage segments locally. A single gesture may contain several semantic
            // edges, including a closed face outline. Never emit a partial description
            // of a Stroke that the replacement path would later remove in its entirety.
            var anchorIndices = anchors.ToArray();
            var extractedSegments = new List<RawSegment>(anchorIndices.Length - 1);
            for (int i = 1; i < anchorIndices.Length; i++)
            {
                int startIndex = anchorIndices[i - 1];
                int endIndex = anchorIndices[i];
                var start = simplified[startIndex];
                var end = simplified[endIndex];
                double segmentLength = Distance(start, end);
                bool isShortTwoPointFragment =
                    stroke.StylusPoints.Count == 2 &&
                    segmentLength >= MinimumDashFragmentLength;
                if (segmentLength < MinimumEdgeLength && !isShortTwoPointFragment)
                    return false;

                bool startIsCorner = semanticCorners.Contains(startIndex);
                bool endIsCorner = semanticCorners.Contains(endIndex);
                if (closed && startIndex == 0 && semanticCorners.Contains(0))
                    startIsCorner = true;
                if (closed && endIndex == simplified.Count - 1 && semanticCorners.Contains(0))
                    endIsCorner = true;

                extractedSegments.Add(new RawSegment(
                    new[] { stroke }, start, end, startIsCorner, endIsCorner,
                    startIndex == 0, endIndex == simplified.Count - 1, closed));
            }

            foreach (var segment in extractedSegments)
                output.Add(segment);

            return extractedSegments.Count > 0;
        }

        private static void AddBackendCornerHints(
            Stroke stroke,
            IList<Point> simplified,
            ISet<int> semanticCorners,
            IList<InkShapeRecognitionResult> backendHints,
            double simplificationTolerance)
        {
            if (stroke == null || simplified == null || semanticCorners == null ||
                backendHints == null || backendHints.Count == 0)
                return;

            double maximumDistance = Math.Max(12.0, simplificationTolerance * 2.0);
            foreach (var hint in backendHints)
            {
                if (hint == null || !hint.IsSuccess || hint.HotPoints == null ||
                    hint.HotPoints.Count < 3 || hint.StrokesToRemove == null ||
                    !hint.StrokesToRemove.Contains(stroke))
                    continue;

                foreach (Point hotPoint in hint.HotPoints)
                {
                    int nearestIndex = -1;
                    double nearestDistance = double.MaxValue;
                    for (int i = 0; i < simplified.Count; i++)
                    {
                        double distance = Distance(simplified[i], hotPoint);
                        if (distance < nearestDistance)
                        {
                            nearestDistance = distance;
                            nearestIndex = i;
                        }
                    }

                    // Backend hot points are evidence, not commands. Only accept points
                    // that lie close to this source stroke's simplified contour.
                    if (nearestIndex > 0 && nearestIndex < simplified.Count - 1 &&
                        nearestDistance <= maximumDistance)
                        semanticCorners.Add(nearestIndex);
                }
            }
        }

        private static HashSet<int> FindSemanticCornerIndices(
            IList<Point> points,
            double simplificationTolerance)
        {
            var result = new HashSet<int>();
            // An open two-edge gesture simplifies to exactly three points:
            // start, semantic corner, end. Rejecting paths shorter than four
            // points silently erased that real corner in continuous freehand strokes.
            if (points == null || points.Count < 3)
                return result;

            bool closed = Distance(points[0], points[points.Count - 1]) <= simplificationTolerance;
            int uniquePointCount = closed ? points.Count - 1 : points.Count;
            if (uniquePointCount < 3)
                return result;

            double pathLength = 0;
            for (int i = 1; i < points.Count; i++)
                pathLength += Distance(points[i - 1], points[i]);

            double shortWindow = Math.Max(8.0, Math.Min(18.0, pathLength * 0.035));
            double longWindow = Math.Max(16.0, Math.Min(36.0, pathLength * 0.075));
            var candidates = new List<Tuple<int, double>>();

            int firstIndex = closed ? 0 : 1;
            int lastIndex = closed ? uniquePointCount : points.Count - 1;
            for (int i = firstIndex; i < lastIndex; i++)
            {
                Point current = points[i];
                Point beforeShort = SampleAlongPath(points, i, shortWindow, -1, closed, uniquePointCount);
                Point afterShort = SampleAlongPath(points, i, shortWindow, 1, closed, uniquePointCount);
                Point beforeLong = SampleAlongPath(points, i, longWindow, -1, closed, uniquePointCount);
                Point afterLong = SampleAlongPath(points, i, longWindow, 1, closed, uniquePointCount);

                double shortTurn = CalculateTurnAngle(beforeShort, current, afterShort);
                double longTurn = CalculateTurnAngle(beforeLong, current, afterLong);

                // A real corner remains visible at both local and broader scales.
                // High-frequency tremor may create a sharp local turn, but usually does
                // not create the same persistent direction change over the wider window.
                // Strong perspective can produce very obtuse interior corners,
                // whose direction change is only 35-50 degrees. Keep the multi-scale
                // persistence requirement, but do not discard those real vertices.
                bool persistentCorner =
                    (shortTurn >= 0.55 && longTurn >= 0.35) ||
                    longTurn >= 1.0;
                if (persistentCorner)
                    candidates.Add(Tuple.Create(i, longTurn + shortTurn * 0.25));
            }

            // Non-maximum suppression prevents a rounded corner from becoming several
            // adjacent graph vertices. Keep the strongest sample in each spatial region.
            double minimumCornerSeparation = Math.Max(18.0, Math.Min(30.0, pathLength * 0.06));
            foreach (var candidate in candidates.OrderByDescending(item => item.Item2))
            {
                if (result.Any(existing =>
                    Distance(points[existing], points[candidate.Item1]) < minimumCornerSeparation))
                    continue;

                result.Add(candidate.Item1);
            }

            return result;
        }

        private static Point SampleAlongPath(
            IList<Point> points,
            int startIndex,
            double distance,
            int direction,
            bool closed,
            int uniquePointCount)
        {
            int currentIndex = startIndex;
            Point current = points[currentIndex];
            double remaining = distance;

            for (int step = 0; step < points.Count; step++)
            {
                int nextIndex = currentIndex + direction;
                if (closed)
                {
                    nextIndex = (nextIndex % uniquePointCount + uniquePointCount) % uniquePointCount;
                }
                else if (nextIndex < 0 || nextIndex >= points.Count)
                {
                    return current;
                }

                Point next = points[nextIndex];
                double segmentLength = Distance(current, next);
                if (segmentLength >= remaining && segmentLength > 0.001)
                    return Interpolate(current, next, remaining / segmentLength);

                remaining -= segmentLength;
                currentIndex = nextIndex;
                current = next;
                if (remaining <= 0.001)
                    return current;
            }

            return current;
        }

        private static double CalculateTurnAngle(Point before, Point current, Point after)
        {
            double ax = current.X - before.X;
            double ay = current.Y - before.Y;
            double bx = after.X - current.X;
            double by = after.Y - current.Y;
            double lengths = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
            if (lengths < 0.001)
                return 0;

            double cosine = (ax * bx + ay * by) / lengths;
            cosine = Math.Max(-1.0, Math.Min(1.0, cosine));
            return Math.Acos(cosine);
        }

        private static double CalculateSimplificationTolerance(IList<Point> points)
        {
            // Scale line fitting to the gesture rather than applying one fixed pixel
            // threshold to every drawing size. This absorbs natural hand tremor while
            // retaining corners that represent separate semantic edges.
            double minX = points.Min(point => point.X);
            double maxX = points.Max(point => point.X);
            double minY = points.Min(point => point.Y);
            double maxY = points.Max(point => point.Y);
            double diagonal = Distance(new Point(minX, minY), new Point(maxX, maxY));
            return Math.Max(MinimumSimplificationTolerance,
                Math.Min(MaximumSimplificationTolerance, diagonal * 0.045));
        }

        private static List<Point> SimplifyHandDrawnPath(IList<Point> points, double epsilon)
        {
            if (points == null || points.Count < 2)
                return new List<Point>();

            // Ramer-Douglas-Peucker assumes distinct endpoints. For a closed hand-drawn
            // contour, choose a stable opposite pivot and unwrap the loop into an open
            // path so the closing edge is retained instead of collapsing to zero length.
            bool closed = points.Count > 3 && Distance(points[0], points[points.Count - 1]) <= epsilon;
            if (!closed)
                return Simplify(points, epsilon);

            int pivot = 1;
            double farthestDistance = 0;
            for (int i = 1; i < points.Count - 1; i++)
            {
                double distance = Distance(points[0], points[i]);
                if (distance > farthestDistance)
                {
                    farthestDistance = distance;
                    pivot = i;
                }
            }

            // Split the cycle at its farthest point and simplify the two open arcs
            // independently. Passing the whole loop to RDP would give it identical
            // endpoints and collapse the contour into a degenerate segment.
            var firstArc = new List<Point>();
            for (int i = 0; i <= pivot; i++)
                firstArc.Add(points[i]);

            var secondArc = new List<Point>();
            for (int i = pivot; i < points.Count; i++)
                secondArc.Add(points[i]);

            var simplified = Simplify(firstArc, epsilon);
            var secondSimplified = Simplify(secondArc, epsilon);
            for (int i = 1; i < secondSimplified.Count; i++)
                simplified.Add(secondSimplified[i]);

            // The last point is the original closure point (within epsilon of the
            // first); preserve it so the closing edge remains part of the gesture.
            return simplified;
        }

        private static List<Point> Simplify(IList<Point> points, double epsilon)
        {
            var keep = new bool[points.Count];
            keep[0] = true;
            keep[points.Count - 1] = true;
            int retainedPointCount = 2;

            var pending = new Stack<Tuple<int, int>>();
            pending.Push(Tuple.Create(0, points.Count - 1));

            while (pending.Count > 0)
            {
                var range = pending.Pop();
                int first = range.Item1;
                int last = range.Item2;
                double maximumDistance = epsilon;
                int maximumIndex = -1;

                for (int i = first + 1; i < last; i++)
                {
                    double distance = DistanceFromLine(points[first], points[last], points[i]);
                    if (distance > maximumDistance)
                    {
                        maximumDistance = distance;
                        maximumIndex = i;
                    }
                }

                if (maximumIndex < 0)
                    continue;

                keep[maximumIndex] = true;
                retainedPointCount++;
                // Bound the amount of geometry emitted from one gesture. The bound
                // is intentionally larger than the old five-point limit: natural users
                // commonly trace an entire face or several connected edges in one stroke.
                // More complex gestures are rejected atomically by the caller.
                if (retainedPointCount > MaximumSimplifiedPointCount)
                    return new List<Point>();

                pending.Push(Tuple.Create(first, maximumIndex));
                pending.Push(Tuple.Create(maximumIndex, last));
            }

            var simplified = new List<Point>();
            for (int i = 0; i < points.Count; i++)
            {
                if (keep[i])
                    simplified.Add(points[i]);
            }

            return simplified;
        }

        private static GraphComponent CreateTopologyCore(Graph graph, GraphComponent component)
        {
            var remaining = new HashSet<GraphEdge>(component.Edges);
            bool changed;
            do
            {
                changed = false;
                var degrees = new Dictionary<int, int>();
                foreach (var edge in remaining)
                {
                    degrees[edge.Start] = degrees.TryGetValue(edge.Start, out int startDegree)
                        ? startDegree + 1 : 1;
                    degrees[edge.End] = degrees.TryGetValue(edge.End, out int endDegree)
                        ? endDegree + 1 : 1;
                }

                var leaves = new HashSet<int>(degrees.Where(pair => pair.Value == 1).Select(pair => pair.Key));
                if (leaves.Count == 0)
                    break;

                foreach (var edge in remaining.ToArray())
                {
                    if (leaves.Contains(edge.Start) || leaves.Contains(edge.End))
                    {
                        remaining.Remove(edge);
                        changed = true;
                    }
                }
            } while (changed);

            if (remaining.Count < 6)
                return null;
            if (remaining.Count == component.Edges.Count)
                return component;

            return new GraphComponent(graph.Vertices, remaining.ToList());
        }

        private static Graph BuildHandDrawnGeometryGraph(
            IList<RawSegment> rawSegments,
            bool allowSingleEndpointSupportSnap = false)
        {
            var vertices = new List<Vertex>();
            var edgesByKey = new Dictionary<long, GraphEdge>();
            // Topology normalization is a single, ordered stage owned by
            // AnalyzeSnapshot: merge pen-lift fragments, then restore real junctions.
            // Re-running either operation here used to re-merge projected fragments
            // and manufacture extra branches/vertices, making diagnostics and
            // production disagree about the graph being matched.
            IList<RawSegment> junctionAwareSegments = rawSegments;
            double medianEdgeLength = Median(junctionAwareSegments.Select(
                segment => Distance(segment.Start, segment.End)));
            double endpointSnapTolerance = Math.Max(
                MinimumEndpointSnapTolerance,
                Math.Min(MaximumEndpointSnapTolerance, medianEdgeLength * 0.18));

            // Build endpoint clusters from the complete endpoint set instead of
            // assigning vertices incrementally. Incremental nearest-centroid snapping
            // is order-dependent: a retraced edge can bridge two endpoint samples that
            // are each close to the same real corner, while neither sample is close
            // enough to the first centroid when it is processed. A bounded transitive
            // cluster retains that evidence without allowing an arbitrarily long chain.
            int endpointCount = junctionAwareSegments.Count * 2;
            var endpointPoints = new Point[endpointCount];
            var endpointCorners = new bool[endpointCount];
            var endpointIsStrokeEndpoint = new bool[endpointCount];
            var endpointPreservesCorners = new bool[endpointCount];
            var endpointSources = new HashSet<Stroke>[endpointCount];
            for (int i = 0; i < junctionAwareSegments.Count; i++)
            {
                var segment = junctionAwareSegments[i];
                endpointPoints[i * 2] = segment.Start;
                endpointPoints[i * 2 + 1] = segment.End;
                endpointCorners[i * 2] = segment.StartIsSemanticCorner;
                endpointCorners[i * 2 + 1] = segment.EndIsSemanticCorner;
                endpointIsStrokeEndpoint[i * 2] = segment.StartIsStrokeEndpoint;
                endpointIsStrokeEndpoint[i * 2 + 1] = segment.EndIsStrokeEndpoint;
                endpointPreservesCorners[i * 2] = segment.PreserveSemanticCorners;
                endpointPreservesCorners[i * 2 + 1] = segment.PreserveSemanticCorners;
                endpointSources[i * 2] = segment.SourceStrokes;
                endpointSources[i * 2 + 1] = segment.SourceStrokes;
            }

            var parents = Enumerable.Range(0, endpointCount).ToArray();
            var clusterMembers = Enumerable.Range(0, endpointCount)
                .Select(index => new List<int> { index })
                .ToArray();
            // The minimum snap radius can be dominated by many short pen-lift
            // fragments. Give only that minimum-scale case a wider bounded join; larger
            // drawings retain the original scale-relative limits.
            bool minimumScaleSketch = endpointSnapTolerance <= MinimumEndpointSnapTolerance + 0.01;
            double clusterJoinTolerance = minimumScaleSketch
                ? 28.0
                : endpointSnapTolerance + Math.Min(4.0, endpointSnapTolerance * 0.1);
            double maximumClusterDiameter = minimumScaleSketch
                ? 29.4
                : endpointSnapTolerance * 1.5;

            for (int first = 0; first < endpointCount; first++)
            for (int second = first + 1; second < endpointCount; second++)
            {
                if (Distance(endpointPoints[first], endpointPoints[second]) > clusterJoinTolerance)
                    continue;

                int firstRoot = FindEndpointClusterRoot(parents, first);
                int secondRoot = FindEndpointClusterRoot(parents, second);
                if (firstRoot == secondRoot)
                    continue;

                bool withinDiameter = true;
                foreach (int firstMember in clusterMembers[firstRoot])
                {
                    foreach (int secondMember in clusterMembers[secondRoot])
                    {
                        if (Distance(endpointPoints[firstMember], endpointPoints[secondMember]) >
                            maximumClusterDiameter)
                        {
                            withinDiameter = false;
                            break;
                        }
                    }

                    if (!withinDiameter)
                        break;
                }

                if (!withinDiameter)
                    continue;

                if (clusterMembers[firstRoot].Count < clusterMembers[secondRoot].Count)
                {
                    int temporary = firstRoot;
                    firstRoot = secondRoot;
                    secondRoot = temporary;
                }

                parents[secondRoot] = firstRoot;
                clusterMembers[firstRoot].AddRange(clusterMembers[secondRoot]);
                clusterMembers[secondRoot].Clear();
            }

            // Some users draw a complete edge as several short strokes whose
            // endpoints stop just outside two already well-supported corners. Only
            // bridge such a fragment when BOTH ends independently resolve to
            // different multi-stroke corner clusters; this avoids globally widening
            // the endpoint snap radius.
            const double maximumSupportedEndpointGap = 26.0;
            const double maximumSupportedClusterDiameter = 48.0;
            for (int segmentIndex = 0; segmentIndex < junctionAwareSegments.Count; segmentIndex++)
            {
                int firstEndpoint = segmentIndex * 2;
                int secondEndpoint = firstEndpoint + 1;
                int firstRoot = FindEndpointClusterRoot(parents, firstEndpoint);
                int secondRoot = FindEndpointClusterRoot(parents, secondEndpoint);
                if (firstRoot == secondRoot)
                    continue;

                var segmentSources = junctionAwareSegments[segmentIndex].SourceStrokes;
                int firstTargetRoot = FindSupportedEndpointCluster(
                    firstEndpoint, firstRoot, secondRoot, segmentSources,
                    parents, clusterMembers, endpointPoints, endpointSources,
                    endpointIsStrokeEndpoint, maximumSupportedEndpointGap);
                int secondTargetRoot = FindSupportedEndpointCluster(
                    secondEndpoint, firstRoot, secondRoot, segmentSources,
                    parents, clusterMembers, endpointPoints, endpointSources,
                    endpointIsStrokeEndpoint, maximumSupportedEndpointGap);
                if (firstTargetRoot < 0 || secondTargetRoot < 0 ||
                    firstTargetRoot == secondTargetRoot)
                    continue;

                int firstSupportCount = CountIndependentEndpointSources(
                    firstTargetRoot, segmentSources, parents, clusterMembers,
                    endpointSources, endpointIsStrokeEndpoint);
                int secondSupportCount = CountIndependentEndpointSources(
                    secondTargetRoot, segmentSources, parents, clusterMembers,
                    endpointSources, endpointIsStrokeEndpoint);
                if (Math.Max(firstSupportCount, secondSupportCount) < 2)
                    continue;

                firstRoot = FindEndpointClusterRoot(parents, firstRoot);
                secondRoot = FindEndpointClusterRoot(parents, secondRoot);
                firstTargetRoot = FindEndpointClusterRoot(parents, firstTargetRoot);
                secondTargetRoot = FindEndpointClusterRoot(parents, secondTargetRoot);
                if (firstRoot == firstTargetRoot || secondRoot == secondTargetRoot ||
                    firstTargetRoot == secondTargetRoot)
                    continue;

                bool withinDiameter = true;
                foreach (int firstMember in clusterMembers[firstRoot])
                foreach (int secondMember in clusterMembers[firstTargetRoot])
                {
                    if (Distance(endpointPoints[firstMember], endpointPoints[secondMember]) >
                        maximumSupportedClusterDiameter)
                    {
                        withinDiameter = false;
                        break;
                    }
                }
                if (!withinDiameter)
                    continue;

                foreach (int firstMember in clusterMembers[secondRoot])
                foreach (int secondMember in clusterMembers[secondTargetRoot])
                {
                    if (Distance(endpointPoints[firstMember], endpointPoints[secondMember]) >
                        maximumSupportedClusterDiameter)
                    {
                        withinDiameter = false;
                        break;
                    }
                }
                if (!withinDiameter)
                    continue;

                UnionEndpointClusters(parents, clusterMembers, firstRoot, firstTargetRoot);
                UnionEndpointClusters(parents, clusterMembers, secondRoot, secondTargetRoot);
            }

            if (allowSingleEndpointSupportSnap)
            {
                // In a projected wireframe, a hidden edge may be interrupted around
                // a visible crossing. Once the two hidden fragments are joined, the
                // crossing-side endpoint can be left slightly short of its real
                // corner. Snap only that one unsupported endpoint when the opposite
                // endpoint is already anchored by two independent strokes and there
                // is exactly one nearby independently-supported corner. The fallback
                // is accepted only if the complete resulting graph matches a solid.
                const double maximumSingleEndpointGap = 26.0;
                const double maximumSingleEndpointClusterDiameter = 48.0;
                for (int segmentIndex = 0; segmentIndex < junctionAwareSegments.Count; segmentIndex++)
                {
                    int firstEndpoint = segmentIndex * 2;
                    int secondEndpoint = firstEndpoint + 1;
                    int firstRoot = FindEndpointClusterRoot(parents, firstEndpoint);
                    int secondRoot = FindEndpointClusterRoot(parents, secondEndpoint);
                    if (firstRoot == secondRoot)
                        continue;

                    var segmentSources = junctionAwareSegments[segmentIndex].SourceStrokes;
                    int firstSupport = CountIndependentEndpointSources(
                        firstRoot, segmentSources, parents, clusterMembers,
                        endpointSources, endpointIsStrokeEndpoint);
                    int secondSupport = CountIndependentEndpointSources(
                        secondRoot, segmentSources, parents, clusterMembers,
                        endpointSources, endpointIsStrokeEndpoint);
                    if ((firstSupport >= 2) == (secondSupport >= 2))
                        continue;

                    int unsupportedEndpoint = firstSupport >= 2 ? secondEndpoint : firstEndpoint;
                    int unsupportedRoot = firstSupport >= 2 ? secondRoot : firstRoot;
                    int anchoredRoot = firstSupport >= 2 ? firstRoot : secondRoot;
                    int bestTargetRoot = -1;
                    double bestTargetDistance = maximumSingleEndpointGap;
                    bool ambiguousTarget = false;

                    for (int rootIndex = 0; rootIndex < endpointCount; rootIndex++)
                    {
                        if (FindEndpointClusterRoot(parents, rootIndex) != rootIndex ||
                            rootIndex == unsupportedRoot ||
                            rootIndex == anchoredRoot)
                            continue;

                        int independentSources = CountIndependentEndpointSources(
                            rootIndex, segmentSources, parents, clusterMembers,
                            endpointSources, endpointIsStrokeEndpoint);
                        if (independentSources < 2)
                            continue;

                        double nearestDistance = clusterMembers[rootIndex]
                            .Select(member => Distance(
                                endpointPoints[unsupportedEndpoint], endpointPoints[member]))
                            .DefaultIfEmpty(double.MaxValue)
                            .Min();
                        if (nearestDistance > maximumSingleEndpointGap)
                            continue;

                        if (nearestDistance < bestTargetDistance - 2.0)
                        {
                            bestTargetDistance = nearestDistance;
                            bestTargetRoot = rootIndex;
                            ambiguousTarget = false;
                        }
                        else if (Math.Abs(nearestDistance - bestTargetDistance) <= 2.0)
                        {
                            ambiguousTarget = true;
                        }
                    }

                    if (bestTargetRoot < 0 || ambiguousTarget)
                        continue;

                    bool withinDiameter = true;
                    foreach (int firstMember in clusterMembers[unsupportedRoot])
                    foreach (int secondMember in clusterMembers[bestTargetRoot])
                    {
                        if (Distance(endpointPoints[firstMember], endpointPoints[secondMember]) >
                            maximumSingleEndpointClusterDiameter)
                        {
                            withinDiameter = false;
                            break;
                        }
                    }

                    if (withinDiameter)
                        UnionEndpointClusters(parents, clusterMembers,
                            unsupportedRoot, bestTargetRoot);
                }
            }

            var endpointVertexIndices = new int[endpointCount];
            var verticesByCluster = new Dictionary<int, int>();
            for (int endpointIndex = 0; endpointIndex < endpointCount; endpointIndex++)
            {
                int root = FindEndpointClusterRoot(parents, endpointIndex);
                if (!verticesByCluster.TryGetValue(root, out int vertexIndex))
                {
                    vertexIndex = vertices.Count;
                    verticesByCluster.Add(root, vertexIndex);
                    vertices.Add(new Vertex(endpointPoints[endpointIndex]));
                }
                else
                {
                    vertices[vertexIndex].AddSample(endpointPoints[endpointIndex]);
                }

                int[] cluster = clusterMembers[root].ToArray();
                bool cornerHasIndependentStrokeEndpoint = endpointSources[endpointIndex] != null &&
                    cluster.Any(member => endpointIsStrokeEndpoint[member] &&
                        endpointSources[member] != null &&
                        endpointSources[member].Any(source => !endpointSources[endpointIndex].Contains(source)));
                if (endpointCorners[endpointIndex] &&
                    (endpointPreservesCorners[endpointIndex] || cornerHasIndependentStrokeEndpoint))
                    vertices[vertexIndex].MarkSemanticCorner();
                endpointVertexIndices[endpointIndex] = vertexIndex;
            }

            for (int i = 0; i < junctionAwareSegments.Count; i++)
            {
                int start = endpointVertexIndices[i * 2];
                int end = endpointVertexIndices[i * 2 + 1];
                if (start == end)
                    continue;

                int first = Math.Min(start, end);
                int second = Math.Max(start, end);
                long key = ((long)first << 32) | (uint)second;

                if (!edgesByKey.TryGetValue(key, out var edge))
                {
                    edge = new GraphEdge(first, second);
                    edgesByKey.Add(key, edge);
                }

                foreach (var sourceStroke in junctionAwareSegments[i].SourceStrokes)
                    edge.SourceStrokes.Add(sourceStroke);
            }

            var edges = edgesByKey.Values.ToList();
            CollapseCollinearDegreeTwoVertices(vertices, edges);
            var adjacency = new Dictionary<int, List<GraphEdge>>();
            for (int i = 0; i < vertices.Count; i++)
                adjacency[i] = new List<GraphEdge>();

            foreach (var edge in edges)
            {
                adjacency[edge.Start].Add(edge);
                adjacency[edge.End].Add(edge);
            }

            var components = new List<GraphComponent>();
            var visited = new HashSet<int>();
            foreach (var initialVertex in Enumerable.Range(0, vertices.Count))
            {
                if (visited.Contains(initialVertex) || adjacency[initialVertex].Count == 0)
                    continue;

                var componentEdges = new HashSet<GraphEdge>();
                var queue = new Queue<int>();
                queue.Enqueue(initialVertex);
                visited.Add(initialVertex);

                while (queue.Count > 0)
                {
                    int vertex = queue.Dequeue();

                    foreach (var edge in adjacency[vertex])
                    {
                        componentEdges.Add(edge);
                        int other = edge.Start == vertex ? edge.End : edge.Start;
                        if (visited.Add(other))
                            queue.Enqueue(other);
                    }
                }

                components.Add(new GraphComponent(
                    vertices,
                    componentEdges.ToList()));
            }

            return new Graph(vertices, edges, components);
        }

        private static int FindSupportedEndpointCluster(
            int endpointIndex,
            int excludedRootA,
            int excludedRootB,
            ISet<Stroke> excludedSources,
            int[] parents,
            List<int>[] clusterMembers,
            Point[] endpointPoints,
            HashSet<Stroke>[] endpointSources,
            bool[] endpointIsStrokeEndpoint,
            double maximumGap)
        {
            int bestRoot = -1;
            double bestDistance = maximumGap;
            for (int rootIndex = 0; rootIndex < parents.Length; rootIndex++)
            {
                if (FindEndpointClusterRoot(parents, rootIndex) != rootIndex ||
                    rootIndex == excludedRootA || rootIndex == excludedRootB)
                    continue;

                var supportingSources = new HashSet<Stroke>();
                double nearestDistance = double.MaxValue;
                foreach (int member in clusterMembers[rootIndex])
                {
                    if (endpointIsStrokeEndpoint[member] && endpointSources[member] != null)
                    {
                        foreach (Stroke source in endpointSources[member])
                        {
                            if (!excludedSources.Contains(source))
                                supportingSources.Add(source);
                        }
                    }

                    nearestDistance = Math.Min(nearestDistance,
                        Distance(endpointPoints[endpointIndex], endpointPoints[member]));
                }

                if (supportingSources.Count < 1 || nearestDistance > bestDistance)
                    continue;

                bestDistance = nearestDistance;
                bestRoot = rootIndex;
            }

            return bestRoot;
        }

        private static int CountIndependentEndpointSources(
            int root,
            ISet<Stroke> excludedSources,
            int[] parents,
            List<int>[] clusterMembers,
            HashSet<Stroke>[] endpointSources,
            bool[] endpointIsStrokeEndpoint)
        {
            root = FindEndpointClusterRoot(parents, root);
            var sources = new HashSet<Stroke>();
            foreach (int member in clusterMembers[root])
            {
                if (!endpointIsStrokeEndpoint[member] || endpointSources[member] == null)
                    continue;
                foreach (Stroke source in endpointSources[member])
                {
                    if (!excludedSources.Contains(source))
                        sources.Add(source);
                }
            }

            return sources.Count;
        }

        private static void UnionEndpointClusters(
            int[] parents,
            List<int>[] clusterMembers,
            int firstRoot,
            int secondRoot)
        {
            firstRoot = FindEndpointClusterRoot(parents, firstRoot);
            secondRoot = FindEndpointClusterRoot(parents, secondRoot);
            if (firstRoot == secondRoot)
                return;

            if (clusterMembers[firstRoot].Count < clusterMembers[secondRoot].Count)
            {
                int temporary = firstRoot;
                firstRoot = secondRoot;
                secondRoot = temporary;
            }

            parents[secondRoot] = firstRoot;
            clusterMembers[firstRoot].AddRange(clusterMembers[secondRoot]);
            clusterMembers[secondRoot].Clear();
        }

        private static int FindEndpointClusterRoot(int[] parents, int index)
        {
            int root = index;
            while (parents[root] != root)
                root = parents[root];

            while (parents[index] != index)
            {
                int next = parents[index];
                parents[index] = root;
                index = next;
            }

            return root;
        }

        private static List<RawSegment> SplitAtNearbyHandDrawnJunctions(
            IList<RawSegment> segments,
            double snapTolerance)
        {
            // A hand-drawn endpoint may stop just short of, or slightly overshoot, an
            // existing edge. Project only endpoints from a different source Stroke onto
            // the interior of a host segment. Requiring a close interior projection avoids
            // treating arbitrary long-line crossings as graph vertices.
            var splitParameters = new List<double>[segments.Count];
            for (int i = 0; i < segments.Count; i++)
                splitParameters[i] = new List<double> { 0.0, 1.0 };

            double maximumProjectionGap = Math.Max(4.0, snapTolerance * 0.45);
            for (int endpointSegmentIndex = 0; endpointSegmentIndex < segments.Count; endpointSegmentIndex++)
            {
                var endpointSegment = segments[endpointSegmentIndex];
                Point[] endpoints = { endpointSegment.Start, endpointSegment.End };
                bool[] isStrokeEndpoint =
                {
                    endpointSegment.StartIsStrokeEndpoint,
                    endpointSegment.EndIsStrokeEndpoint
                };
                for (int endpointIndex = 0; endpointIndex < endpoints.Length; endpointIndex++)
                {
                    // A semantic corner inside a continuous stroke is not a pen-up
                    // endpoint. Projecting it onto another edge invents a T-junction
                    // from the bend of a bowed edge.
                    if (!isStrokeEndpoint[endpointIndex])
                        continue;
                    Point endpoint = endpoints[endpointIndex];
                    // Do not reinterpret an endpoint that already participates in a
                    // multi-stroke vertex as a T-junction merely because its 2D
                    // projection happens to lie near another edge (common in prisms).
                    bool alreadyConnected = false;
                    for (int otherIndex = 0; otherIndex < segments.Count && !alreadyConnected; otherIndex++)
                    {
                        if (otherIndex == endpointSegmentIndex ||
                            segments[otherIndex].SourceStrokes.Overlaps(endpointSegment.SourceStrokes))
                            continue;

                        alreadyConnected =
                            Distance(segments[otherIndex].Start, endpoint) <= snapTolerance ||
                            Distance(segments[otherIndex].End, endpoint) <= snapTolerance;
                    }

                    if (alreadyConnected)
                        continue;

                    for (int hostIndex = 0; hostIndex < segments.Count; hostIndex++)
                    {
                        if (hostIndex == endpointSegmentIndex ||
                            segments[hostIndex].SourceStrokes.Overlaps(endpointSegment.SourceStrokes))
                            continue;

                        var host = segments[hostIndex];
                        double dx = host.End.X - host.Start.X;
                        double dy = host.End.Y - host.Start.Y;
                        double lengthSquared = dx * dx + dy * dy;
                        if (lengthSquared < MinimumEdgeLength * MinimumEdgeLength)
                            continue;

                        double t = ((endpoint.X - host.Start.X) * dx +
                                    (endpoint.Y - host.Start.Y) * dy) / lengthSquared;
                        if (t < 0.08 || t > 0.92)
                            continue;

                        // A projection very near a host endpoint creates a tiny spur
                        // owned by the same WPF Stroke. Prefer endpoint clustering for
                        // these near-end joins so 2-core pruning cannot discard part of
                        // a selected source Stroke.
                        double hostLength = Math.Sqrt(lengthSquared);
                        double projectionTailLength = Math.Min(t, 1.0 - t) * hostLength;
                        double minimumProjectionTailLength = Math.Max(
                            MinimumEdgeLength * 1.75, snapTolerance * 0.75);
                        if (projectionTailLength < minimumProjectionTailLength)
                            continue;

                        var projection = new Point(host.Start.X + t * dx, host.Start.Y + t * dy);
                        if (Distance(endpoint, projection) > maximumProjectionGap)
                            continue;

                        splitParameters[hostIndex].Add(t);
                    }
                }
            }

            var result = new List<RawSegment>(segments.Count);
            for (int i = 0; i < segments.Count; i++)
            {
                var source = segments[i];
                var parameters = splitParameters[i]
                    .Distinct()
                    .OrderBy(value => value)
                    .ToArray();

                for (int p = 1; p < parameters.Length; p++)
                {
                    double startT = parameters[p - 1];
                    double endT = parameters[p];
                    if (endT - startT < 0.02)
                        continue;

                    Point start = Interpolate(source.Start, source.End, startT);
                    Point end = Interpolate(source.Start, source.End, endT);
                    if (Distance(start, end) >= MinimumEdgeLength * 0.5)
                    {
                        bool startIsCorner = p == 1 && source.StartIsSemanticCorner;
                        bool endIsCorner = p == parameters.Length - 1 && source.EndIsSemanticCorner;
                        bool startIsStrokeEndpoint = p == 1 && source.StartIsStrokeEndpoint;
                        bool endIsStrokeEndpoint = p == parameters.Length - 1 && source.EndIsStrokeEndpoint;
                        result.Add(new RawSegment(
                            source.SourceStrokes, start, end, startIsCorner, endIsCorner,
                            startIsStrokeEndpoint, endIsStrokeEndpoint, source.PreserveSemanticCorners));
                    }
                }
            }

            return result;
        }

        private static List<RawSegment> MergeCollinearPenLiftFragments(
            IList<RawSegment> input,
            double endpointTolerance,
            bool allowJunctionSeamMerge = false)
        {
            // Merge pen-lifted fragments before graph construction, but only at an
            // isolated degree-2 endpoint cluster. Crossings and real junctions remain.
            var segments = input.ToList();
            const double maximumDeviationRadians = 0.45;
            const double maximumAdaptiveGap = 28.0;
            double medianSegmentLength = Median(segments.Select(segment =>
                Distance(segment.Start, segment.End)));
            bool changed;
            do
            {
                changed = false;
                for (int firstIndex = 0; firstIndex < segments.Count && !changed; firstIndex++)
                {
                    for (int secondIndex = firstIndex + 1; secondIndex < segments.Count && !changed; secondIndex++)
                    {
                        var first = segments[firstIndex];
                        var second = segments[secondIndex];
                        if (first.SourceStrokes.Overlaps(second.SourceStrokes))
                            continue;

                        Point[] firstEnds = { first.Start, first.End };
                        Point[] secondEnds = { second.Start, second.End };
                        for (int a = 0; a < 2 && !changed; a++)
                        for (int b = 0; b < 2 && !changed; b++)
                        {
                            Point firstJoint = firstEnds[a];
                            Point secondJoint = secondEnds[b];
                            double firstLength = Distance(first.Start, first.End);
                            double secondLength = Distance(second.Start, second.End);
                            bool bothAreShortFragments =
                                firstLength <= medianSegmentLength * 1.25 &&
                                secondLength <= medianSegmentLength * 1.25;
                            bool extendsAnExistingFragmentChain =
                                Math.Min(firstLength, secondLength) <= medianSegmentLength * 1.25 &&
                                (first.SourceStrokes.Count > 1 || second.SourceStrokes.Count > 1);
                            double pairEndpointTolerance = bothAreShortFragments || extendsAnExistingFragmentChain
                                ? Math.Max(endpointTolerance,
                                    Math.Min(maximumAdaptiveGap, Math.Min(firstLength, secondLength) * 1.25))
                                : endpointTolerance;
                            double endpointGap = Distance(firstJoint, secondJoint);
                            if (endpointGap > pairEndpointTolerance)
                                continue;

                            Point joint = Interpolate(firstJoint, secondJoint, 0.5);
                            Point firstOuter = firstEnds[1 - a];
                            Point secondOuter = secondEnds[1 - b];
                            double candidateAngle = NormalizeUndirectedAngle(
                                Math.Atan2(secondOuter.Y - firstOuter.Y, secondOuter.X - firstOuter.X));
                            double junctionEndpointGap = pairEndpointTolerance > endpointTolerance
                                ? Math.Max(4.0, endpointTolerance * 0.70)
                                : endpointTolerance;
                            bool hasThirdEndpoint = false;
                            for (int otherIndex = 0; otherIndex < segments.Count && !hasThirdEndpoint; otherIndex++)
                            {
                                if (otherIndex == firstIndex || otherIndex == secondIndex)
                                    continue;
                                var other = segments[otherIndex];
                                Point nearbyEndpoint = Distance(other.Start, joint) <= junctionEndpointGap
                                    ? other.Start
                                    : other.End;
                                bool endpointNearGap = Distance(nearbyEndpoint, joint) <= junctionEndpointGap;
                                if (!endpointNearGap)
                                    continue;

                                // Any third endpoint near the shared joint proves
                                // that this is not an isolated degree-2 pen-lift seam.
                                // Do not merge through it: the projected junction pass
                                // cannot reliably restore a vertex after the joint has
                                // been erased, especially when the branch is itself
                                // almost collinear with one of the incident edges.
                                double candidateDx = secondOuter.X - firstOuter.X;
                                double candidateDy = secondOuter.Y - firstOuter.Y;
                                double candidateLengthSquared =
                                    candidateDx * candidateDx + candidateDy * candidateDy;
                                double projection = candidateLengthSquared < 0.001
                                    ? -1
                                    : ((nearbyEndpoint.X - firstOuter.X) * candidateDx +
                                       (nearbyEndpoint.Y - firstOuter.Y) * candidateDy) /
                                      candidateLengthSquared;
                                double projectedX = firstOuter.X + projection * candidateDx;
                                double projectedY = firstOuter.Y + projection * candidateDy;
                                double distanceToCandidateLine = projection < 0 || projection > 1
                                    ? double.MaxValue
                                    : Distance(nearbyEndpoint, new Point(projectedX, projectedY));
                                bool isInteriorJunction =
                                    projection >= 0.04 && projection <= 0.96 &&
                                    distanceToCandidateLine <= junctionEndpointGap;
                                // Even an interior endpoint is a topological junction.
                                // Preserve the two segments so graph construction sees
                                // the original degree instead of collapsing the branch.
                                hasThirdEndpoint = true;
                            }
                            if (hasThirdEndpoint && !allowJunctionSeamMerge)
                                continue;
                            double ax = firstOuter.X - joint.X;
                            double ay = firstOuter.Y - joint.Y;
                            double bx = secondOuter.X - joint.X;
                            double by = secondOuter.Y - joint.Y;
                            double lengths = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
                            if (lengths < 0.001)
                                continue;

                            double cosine = (ax * bx + ay * by) / lengths;
                            // Two short fragments may drift more at a pen-lift
                            // seam than a full-length edge. Permit a wider but still
                            // bounded turn only inside the adaptive short-fragment gap;
                            // the third-endpoint guard above continues to protect real
                            // vertices and branches from being collapsed.
                            double allowedDeviation = endpointGap <= endpointTolerance
                                ? maximumDeviationRadians
                                : bothAreShortFragments ? 0.40 : 0.22;
                            if (cosine > -Math.Cos(allowedDeviation))
                                continue;

                            var sources = new HashSet<Stroke>(first.SourceStrokes);
                            sources.UnionWith(second.SourceStrokes);
                            segments.RemoveAt(secondIndex);
                            segments.RemoveAt(firstIndex);
                            segments.Add(new RawSegment(sources, firstOuter, secondOuter));
                            changed = true;
                        }
                    }
                }
            } while (changed);

            return segments;
        }

        private static Point Interpolate(Point start, Point end, double amount)
        {
            return new Point(
                start.X + (end.X - start.X) * amount,
                start.Y + (end.Y - start.Y) * amount);
        }

        private static void AbsorbCollinearRetraceSources(
            Graph graph,
            GraphComponent component,
            GraphComponent matched)
        {
            if (graph == null || component == null || matched == null)
                return;

            // A retraced edge can be drawn slightly beyond both semantic vertices.
            // Keep that source associated with the matched edge only when its entire
            // extracted geometry is a close, near-collinear cover of that edge.
            // This does not add topology edges or absorb crossing/branching strokes.
            foreach (Stroke source in component.SourceStrokes.ToArray())
            {
                if (matched.SourceStrokes.Contains(source))
                    continue;

                var discardedEdges = component.Edges
                    .Where(edge => !matched.Edges.Contains(edge) && edge.SourceStrokes.Contains(source))
                    .ToArray();
                if (discardedEdges.Length == 0)
                    continue;

                var sourceEdges = component.Edges
                    .Where(edge => edge.SourceStrokes.Contains(source))
                    .ToArray();
                if (sourceEdges.Length != discardedEdges.Length)
                    continue;

                var assignments = new List<Tuple<GraphEdge, GraphEdge>>();
                bool fullyCovered = true;
                foreach (var sourceEdge in sourceEdges)
                {
                    GraphEdge target = matched.Edges.FirstOrDefault(candidateEdge =>
                        IsCollinearRetrace(graph, sourceEdge, candidateEdge) &&
                        HaveCompatibleDrawingAttributes(
                            sourceEdge.SourceStrokes.Concat(candidateEdge.SourceStrokes)));
                    if (target == null)
                    {
                        fullyCovered = false;
                        break;
                    }

                    assignments.Add(Tuple.Create(sourceEdge, target));
                }

                if (!fullyCovered)
                    continue;

                foreach (var assignment in assignments)
                {
                    assignment.Item2.SourceStrokes.Add(source);
                    assignment.Item1.SourceStrokes.Remove(source);
                }
            }
        }

        private static bool IsCollinearRetrace(Graph graph, GraphEdge source, GraphEdge target)
        {
            Point sourceStart = graph.Vertices[source.Start].Position;
            Point sourceEnd = graph.Vertices[source.End].Position;
            Point targetStart = graph.Vertices[target.Start].Position;
            Point targetEnd = graph.Vertices[target.End].Position;

            double targetDx = targetEnd.X - targetStart.X;
            double targetDy = targetEnd.Y - targetStart.Y;
            double targetLength = Math.Sqrt(targetDx * targetDx + targetDy * targetDy);
            double sourceDx = sourceEnd.X - sourceStart.X;
            double sourceDy = sourceEnd.Y - sourceStart.Y;
            double sourceLength = Math.Sqrt(sourceDx * sourceDx + sourceDy * sourceDy);
            if (targetLength < MinimumEdgeLength || sourceLength < MinimumEdgeLength)
                return false;

            double cosine = Math.Abs((targetDx * sourceDx + targetDy * sourceDy) /
                (targetLength * sourceLength));
            if (cosine < Math.Cos(0.22))
                return false;

            double maximumOffset = Math.Max(8.0, Math.Min(14.0, targetLength * 0.06));
            if (DistanceFromLine(targetStart, targetEnd, sourceStart) > maximumOffset ||
                DistanceFromLine(targetStart, targetEnd, sourceEnd) > maximumOffset)
                return false;

            double startT = ((sourceStart.X - targetStart.X) * targetDx +
                             (sourceStart.Y - targetStart.Y) * targetDy) /
                            (targetLength * targetLength);
            double endT = ((sourceEnd.X - targetStart.X) * targetDx +
                           (sourceEnd.Y - targetStart.Y) * targetDy) /
                          (targetLength * targetLength);
            double overlap = Math.Max(0.0,
                Math.Min(1.0, Math.Max(startT, endT)) -
                Math.Max(0.0, Math.Min(startT, endT)));
            double extension = Math.Max(
                Math.Max(0.0, -Math.Min(startT, endT)),
                Math.Max(0.0, Math.Max(startT, endT) - 1.0));
            return overlap >= 0.80 && extension <= 0.22;
        }

        private static void CollapseCollinearDegreeTwoVertices(
            IList<Vertex> vertices,
            IList<GraphEdge> edges)
        {
            // A hand-drawn edge is often split across multiple pen lifts. Collapse
            // near-collinear degree-2 joints into one topological edge, while keeping
            // every contributing Stroke for safe removal and style validation.
            const double maximumDeviationRadians = 0.45;
            bool changed;
            do
            {
                changed = false;
                var adjacency = new Dictionary<int, List<GraphEdge>>();
                for (int i = 0; i < vertices.Count; i++)
                    adjacency[i] = new List<GraphEdge>();
                foreach (var edge in edges)
                {
                    adjacency[edge.Start].Add(edge);
                    adjacency[edge.End].Add(edge);
                }

                for (int vertexIndex = 0; vertexIndex < vertices.Count; vertexIndex++)
                {
                    var incident = adjacency[vertexIndex];
                    if (incident.Count != 2)
                        continue;

                    var first = incident[0];
                    var second = incident[1];
                    if (vertices[vertexIndex].IsSemanticCorner)
                        continue;

                    int firstOther = first.Start == vertexIndex ? first.End : first.Start;
                    int secondOther = second.Start == vertexIndex ? second.End : second.Start;
                    if (firstOther == secondOther)
                        continue;

                    Point center = vertices[vertexIndex].Position;
                    Point firstPoint = vertices[firstOther].Position;
                    Point secondPoint = vertices[secondOther].Position;
                    double ax = firstPoint.X - center.X;
                    double ay = firstPoint.Y - center.Y;
                    double bx = secondPoint.X - center.X;
                    double by = secondPoint.Y - center.Y;
                    double lengths = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
                    if (lengths < 0.001)
                        continue;

                    double cosine = (ax * bx + ay * by) / lengths;
                    bool sameContinuousStroke = first.SourceStrokes.Overlaps(second.SourceStrokes);
                    if (!sameContinuousStroke && cosine > -Math.Cos(maximumDeviationRadians))
                        continue;

                    int start = Math.Min(firstOther, secondOther);
                    int end = Math.Max(firstOther, secondOther);
                    var merged = edges.FirstOrDefault(edge =>
                        edge.Start == start && edge.End == end &&
                        !ReferenceEquals(edge, first) && !ReferenceEquals(edge, second));

                    edges.Remove(first);
                    edges.Remove(second);
                    if (merged == null)
                    {
                        merged = new GraphEdge(start, end);
                        edges.Add(merged);
                    }

                    foreach (var source in first.SourceStrokes)
                        merged.SourceStrokes.Add(source);
                    foreach (var source in second.SourceStrokes)
                        merged.SourceStrokes.Add(source);

                    changed = true;
                    break; // rebuild adjacency after each contraction
                }
            } while (changed);
        }

        private static bool HasSeparatedDashFragments(IEnumerable<Stroke> strokes)
        {
            var fragments = (strokes ?? Enumerable.Empty<Stroke>())
                .Where(stroke => stroke?.StylusPoints != null && stroke.StylusPoints.Count >= 2)
                .Select(stroke =>
                {
                    Point first = stroke.StylusPoints[0].ToPoint();
                    Point last = stroke.StylusPoints[stroke.StylusPoints.Count - 1].ToPoint();
                    return new { Start = first, End = last, Length = Distance(first, last) };
                })
                .Where(fragment => fragment.Length > 0.5)
                .ToArray();

            if (fragments.Length < 3)
                return false;

            var reference = fragments.OrderByDescending(fragment => fragment.Length).First();
            double dx = (reference.End.X - reference.Start.X) / reference.Length;
            double dy = (reference.End.Y - reference.Start.Y) / reference.Length;
            const double maximumAngularDeviation = 0.13962634015954636; // 8 degrees
            var intervals = new List<Tuple<double, double>>();

            foreach (var fragment in fragments)
            {
                double startProjection = (fragment.Start.X - reference.Start.X) * dx +
                                         (fragment.Start.Y - reference.Start.Y) * dy;
                double endProjection = (fragment.End.X - reference.Start.X) * dx +
                                       (fragment.End.Y - reference.Start.Y) * dy;
                double perpendicularStart = Math.Abs(
                    (fragment.Start.X - reference.Start.X) * dy -
                    (fragment.Start.Y - reference.Start.Y) * dx);
                double perpendicularEnd = Math.Abs(
                    (fragment.End.X - reference.Start.X) * dy -
                    (fragment.End.Y - reference.Start.Y) * dx);
                double angle = Math.Acos(Math.Max(-1, Math.Min(1,
                    Math.Abs((fragment.End.X - fragment.Start.X) * dx +
                             (fragment.End.Y - fragment.Start.Y) * dy) / fragment.Length)));

                if (angle > maximumAngularDeviation ||
                    perpendicularStart > Math.Max(3.0, reference.Length * 0.05) ||
                    perpendicularEnd > Math.Max(3.0, reference.Length * 0.05))
                    return false;

                intervals.Add(Tuple.Create(
                    Math.Min(startProjection, endProjection),
                    Math.Max(startProjection, endProjection)));
            }

            intervals.Sort((first, second) => first.Item1.CompareTo(second.Item1));
            var gaps = new List<double>();
            double coveredLength = intervals[0].Item2 - intervals[0].Item1;
            double currentEnd = intervals[0].Item2;
            for (int i = 1; i < intervals.Count; i++)
            {
                if (intervals[i].Item1 > currentEnd + 1.0)
                {
                    gaps.Add(intervals[i].Item1 - currentEnd);
                    coveredLength += intervals[i].Item2 - intervals[i].Item1;
                }
                else if (intervals[i].Item2 > currentEnd)
                {
                    coveredLength += intervals[i].Item2 - currentEnd;
                }

                currentEnd = Math.Max(currentEnd, intervals[i].Item2);
            }

            if (gaps.Count < 2)
                return false;

            double medianGap = Median(gaps);
            if (medianGap < 2.0 ||
                gaps.Any(gap => Math.Abs(gap - medianGap) > Math.Max(2.0, medianGap * 0.45)))
                return false;

            double span = intervals[intervals.Count - 1].Item2 - intervals[0].Item1;
            double coverage = span <= 0 ? 1 : coveredLength / span;
            return coverage >= 0.20 && coverage <= 0.85;
        }

        private static bool HaveCompatibleDrawingAttributes(IEnumerable<Stroke> strokes)
        {
            var sourceStrokes = strokes.Where(stroke => stroke != null).ToArray();
            if (sourceStrokes.Length == 0)
                return false;

            var baseline = sourceStrokes[0].DrawingAttributes;
            if (baseline == null)
                return sourceStrokes.All(stroke => stroke.DrawingAttributes == null);

            return sourceStrokes.Skip(1).All(stroke =>
            {
                var attributes = stroke.DrawingAttributes;
                return attributes != null &&
                       attributes.Color == baseline.Color &&
                       Math.Abs(attributes.Width - baseline.Width) < 0.01 &&
                       Math.Abs(attributes.Height - baseline.Height) < 0.01 &&
                       attributes.FitToCurve == baseline.FitToCurve &&
                       attributes.IsHighlighter == baseline.IsHighlighter &&
                       attributes.IgnorePressure == baseline.IgnorePressure &&
                       attributes.StylusTip == baseline.StylusTip;
            });
        }

        private static int GetOrAddVertex(IList<Vertex> vertices, Point point, double snapTolerance)
        {
            // Select the nearest candidate rather than the first one encountered. This
            // avoids order-dependent snapping when several endpoints are close together.
            int nearestIndex = -1;
            double nearestDistance = snapTolerance;
            for (int i = 0; i < vertices.Count; i++)
            {
                double distance = Distance(vertices[i].Position, point);
                if (distance > nearestDistance)
                    continue;

                nearestDistance = distance;
                nearestIndex = i;
            }

            if (nearestIndex >= 0)
            {
                vertices[nearestIndex].AddSample(point);
                return nearestIndex;
            }

            vertices.Add(new Vertex(point));
            return vertices.Count - 1;
        }

        private static double Median(IEnumerable<double> values)
        {
            var ordered = values.Where(value => value > 0 && !double.IsNaN(value) && !double.IsInfinity(value))
                .OrderBy(value => value)
                .ToArray();
            if (ordered.Length == 0)
                return 0;

            int middle = ordered.Length / 2;
            return ordered.Length % 2 == 0
                ? (ordered[middle - 1] + ordered[middle]) / 2.0
                : ordered[middle];
        }

        /// <summary>
        /// A hand-drawn edge can be split into two strokes at a sharp but non-semantic
        /// point. If the component has exactly one degree-two vertex and contracting
        /// that vertex produces one of the exact supported solid graphs, preserve both
        /// source strokes on the resulting semantic edge. This is not general 2-core
        /// pruning: the full component must become an exact template after one
        /// unambiguous contraction.
        /// </summary>
        private static bool TryCollapseSingleDegreeTwoVertexToSolidTopology(
            Graph graph,
            GraphComponent component,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            out GraphComponent collapsedComponent)
        {
            collapsedComponent = null;
            if (graph == null || component == null ||
                component.GetDegrees().Count(degree => degree == 2) != 1 ||
                component.GetDegrees().Any(degree => degree != 2 && degree != 3 && degree != 4))
                return false;

            var matches = new List<GraphComponent>();
            foreach (int globalVertex in component.VerticesByIndex.Keys)
            {
                var incident = component.Edges
                    .Where(edge => edge.Start == globalVertex || edge.End == globalVertex)
                    .ToArray();
                if (incident.Length != 2)
                    continue;

                int firstNeighbor = incident[0].Start == globalVertex
                    ? incident[0].End
                    : incident[0].Start;
                int secondNeighbor = incident[1].Start == globalVertex
                    ? incident[1].End
                    : incident[1].Start;
                if (firstNeighbor == secondNeighbor)
                    continue;

                int start = Math.Min(firstNeighbor, secondNeighbor);
                int end = Math.Max(firstNeighbor, secondNeighbor);
                var remainingEdges = component.Edges
                    .Where(edge => !ReferenceEquals(edge, incident[0]) &&
                                   !ReferenceEquals(edge, incident[1]))
                    .ToList();
                var existing = remainingEdges.FirstOrDefault(edge =>
                    edge.Start == start && edge.End == end);
                if (existing != null)
                    continue;

                var replacement = new GraphEdge(start, end);
                replacement.SourceStrokes.UnionWith(incident[0].SourceStrokes);
                replacement.SourceStrokes.UnionWith(incident[1].SourceStrokes);
                remainingEdges.Add(replacement);

                var candidate = new GraphComponent(graph.Vertices, remainingEdges);
                if (TryMatchSolidTopology(
                    candidate,
                    enableCuboid, enableSquarePyramid, enableTriangularPrism, enableTetrahedron,
                    out _, out _))
                    matches.Add(candidate);
            }

            if (matches.Count != 1)
                return false;

            collapsedComponent = matches[0];
            return true;
        }

        private static bool TryMatchSolidSubgraph(
            Graph graph,
            GraphComponent component,
            Stroke activeStroke,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            out GraphComponent matchedComponent,
            out InkSolidGeometryType solidType,
            out double confidence)
        {
            matchedComponent = null;
            solidType = InkSolidGeometryType.Unknown;
            confidence = 0;

            // Fast path: exact component topology remains the highest-confidence case.
            if (component.ContainsStroke(activeStroke) &&
                TryMatchSolidTopology(component, enableCuboid, enableSquarePyramid,
                    enableTriangularPrism, enableTetrahedron, out solidType, out confidence))
            {
                matchedComponent = component;
                return true;
            }

            // Bounded edge-subgraph search handles a small number of connected
            // construction/crossing edges without weakening the solid templates.
            // The search is deliberately capped to keep input latency predictable.
            const int maximumSearchEdges = 20;
            const int maximumCandidates = 50000;
            const double minimumConfidence = 0.82;
            const double ambiguityMargin = 0.035;
            if (component.Edges.Count <= 0 || component.Edges.Count > maximumSearchEdges)
                return false;

            var activeEdges = component.Edges
                .Where(edge => edge.SourceStrokes.Contains(activeStroke))
                .ToArray();
            if (activeEdges.Length == 0)
                return false;

            var ranked = new List<Tuple<GraphComponent, InkSolidGeometryType, double>>();
            int examined = 0;
            int[] targetEdgeCounts = new[] { 6, 8, 9, 12 }
                .Where(count => count < component.Edges.Count)
                .Distinct()
                .OrderBy(count => count)
                .ToArray();

            foreach (int targetCount in targetEdgeCounts)
            {
                if (targetCount > component.Edges.Count || activeEdges.Length > targetCount)
                    continue;

                var selected = new List<GraphEdge>(targetCount);
                var selectedSet = new HashSet<GraphEdge>();
                Search(0, targetCount);
                if (examined >= maximumCandidates)
                    break;

                void Search(int startIndex, int remaining)
                {
                    if (examined >= maximumCandidates)
                        return;

                    if (remaining == 0)
                    {
                        examined++;
                        if (!activeEdges.Any(selectedSet.Contains))
                            return;

                        var candidateEdges = selected.ToList();
                        var candidate = new GraphComponent(graph.Vertices, candidateEdges);
                        if (!IsConnected(candidate) ||
                            !candidate.ContainsStroke(activeStroke) ||
                            HasInternalOmittedEdge(component, candidate) ||
                            !TryMatchSolidTopology(candidate, enableCuboid, enableSquarePyramid,
                                enableTriangularPrism, enableTetrahedron,
                                out var candidateType, out var templateConfidence))
                            return;

                        // Each omitted edge lowers confidence. Whole-Stroke safety is
                        // checked by the caller before replacement, so an omitted edge
                        // sharing a selected source stroke will still cause rejection.
                        int omittedEdges = component.Edges.Count - candidateEdges.Count;
                        double candidateConfidence = templateConfidence -
                            Math.Min(0.12, omittedEdges * 0.018);
                        if (candidateConfidence < minimumConfidence)
                            return;

                        ranked.Add(Tuple.Create(candidate, candidateType, candidateConfidence));
                        return;
                    }

                    int lastStart = component.Edges.Count - remaining;
                    for (int i = startIndex; i <= lastStart && examined < maximumCandidates; i++)
                    {
                        var edge = component.Edges[i];
                        selected.Add(edge);
                        selectedSet.Add(edge);
                        Search(i + 1, remaining - 1);
                        selected.RemoveAt(selected.Count - 1);
                        selectedSet.Remove(edge);
                    }
                }
            }

            if (ranked.Count == 0)
                return false;

            var ordered = ranked
                .OrderByDescending(item => item.Item3)
                .ToArray();
            if (ordered.Length > 1 &&
                ordered[0].Item3 - ordered[1].Item3 < ambiguityMargin)
                return false;

            matchedComponent = ordered[0].Item1;
            solidType = ordered[0].Item2;
            confidence = ordered[0].Item3;
            return true;
        }

        private static bool HasInternalOmittedEdge(
            GraphComponent source,
            GraphComponent candidate)
        {
            var candidateVertices = new HashSet<int>(candidate.VerticesByIndex.Keys);
            return source.Edges.Any(edge =>
                !candidate.Edges.Contains(edge) &&
                candidateVertices.Contains(edge.Start) &&
                candidateVertices.Contains(edge.End));
        }

        private static bool IsConnected(GraphComponent component)
        {
            if (component == null || component.Vertices.Count == 0 || component.Edges.Count == 0)
                return false;

            var adjacency = Enumerable.Range(0, component.Vertices.Count)
                .Select(_ => new List<int>())
                .ToArray();
            foreach (var edge in component.Edges)
            {
                int start = component.LocalIndexOf(edge.Start);
                int end = component.LocalIndexOf(edge.End);
                if (start < 0 || end < 0)
                    return false;
                adjacency[start].Add(end);
                adjacency[end].Add(start);
            }

            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            queue.Enqueue(0);
            visited.Add(0);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                foreach (int next in adjacency[current])
                {
                    if (visited.Add(next))
                        queue.Enqueue(next);
                }
            }

            return visited.Count == component.Vertices.Count;
        }

        private static bool TryMatchSolidTopology(
            GraphComponent component,
            bool enableCuboid,
            bool enableSquarePyramid,
            bool enableTriangularPrism,
            bool enableTetrahedron,
            out InkSolidGeometryType solidType,
            out double topologyScore)
        {
            solidType = InkSolidGeometryType.Unknown;
            topologyScore = 0;

            int vertexCount = component.Vertices.Count;
            int edgeCount = component.Edges.Count;
            var degrees = component.GetDegrees();

            // Cuboid / cube wireframe: 8 vertices, 12 edges, degree 3 at every vertex.
            if (enableCuboid && vertexCount == 8 && edgeCount == 12 && degrees.All(degree => degree == 3))
            {
                // Perspective projection does not preserve parallelism: opposite
                // world-space edge families may converge in the image. The cuboid's
                // 1-skeleton is the 3-cube graph, which is a connected 3-regular
                // bipartite graph with four vertices in each partition. Validate that
                // invariant instead of requiring three image-space parallel families.
                if (IsCuboidGraphTopology(component))
                {
                    solidType = InkSolidGeometryType.Cuboid;
                    topologyScore = 0.92;
                    return true;
                }
            }

            // Square pyramid: one degree-4 apex and four degree-3 base vertices.
            if (enableSquarePyramid && vertexCount == 5 && edgeCount == 8 &&
                degrees.Count(degree => degree == 4) == 1 &&
                degrees.Count(degree => degree == 3) == 4 &&
                IsSquarePyramidTopology(component))
            {
                solidType = InkSolidGeometryType.SquarePyramid;
                topologyScore = 0.90;
                return true;
            }

            // Triangular prism: two disjoint triangular faces joined by three matching edges.
            if (enableTriangularPrism && vertexCount == 6 && edgeCount == 9 && degrees.All(degree => degree == 3) &&
                IsTriangularPrismTopology(component))
            {
                solidType = InkSolidGeometryType.TriangularPrism;
                topologyScore = 0.90;
                return true;
            }

            // Tetrahedron: complete graph K4.
            if (enableTetrahedron && vertexCount == 4 && edgeCount == 6 && degrees.All(degree => degree == 3))
            {
                solidType = InkSolidGeometryType.Tetrahedron;
                topologyScore = 0.88;
                return true;
            }

            return false;
        }

        private static bool IsCuboidGraphTopology(GraphComponent component)
        {
            int count = component.Vertices.Count;
            if (count != 8 || component.Edges.Count != 12 ||
                component.GetDegrees().Any(degree => degree != 3))
                return false;

            // Bipartite coloring is sufficient here: a simple 3-regular bipartite
            // graph with 8 vertices has 4 vertices per side and is K4,4 minus a
            // perfect matching, i.e. exactly the cube graph.
            var colors = Enumerable.Repeat(-1, count).ToArray();
            var queue = new Queue<int>();
            colors[0] = 0;
            queue.Enqueue(0);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                for (int neighbor = 0; neighbor < count; neighbor++)
                {
                    if (!component.HasEdge(current, neighbor))
                        continue;

                    if (colors[neighbor] < 0)
                    {
                        colors[neighbor] = 1 - colors[current];
                        queue.Enqueue(neighbor);
                    }
                    else if (colors[neighbor] == colors[current])
                    {
                        return false;
                    }
                }
            }

            if (colors.Any(color => color < 0))
                return false;

            return colors.Count(color => color == 0) == 4 &&
                   colors.Count(color => color == 1) == 4;
        }

        private static bool HasThreeParallelEdgeFamilies(GraphComponent component)
        {
            var groups = new List<DirectionGroup>();
            foreach (var edge in component.Edges)
            {
                var start = component.VerticesByIndex[edge.Start].Position;
                var end = component.VerticesByIndex[edge.End].Position;
                double angle = NormalizeUndirectedAngle(Math.Atan2(end.Y - start.Y, end.X - start.X));

                DirectionGroup match = groups.FirstOrDefault(
                    group => AngleDistance(group.MeanAngle, angle) <= ParallelAngleTolerance);
                if (match == null)
                {
                    match = new DirectionGroup();
                    groups.Add(match);
                }

                match.Add(angle, Distance(start, end));
            }

            if (groups.Count != 3 || groups.Any(group => group.Count != 4))
                return false;

            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].LengthCoefficientOfVariation > 0.65)
                    return false;

                for (int j = i + 1; j < groups.Count; j++)
                {
                    var separation = AngleDistance(groups[i].MeanAngle, groups[j].MeanAngle);
                    if (separation < 0.12)
                        return false;
                }
            }

            return true;
        }

        private static bool IsSquarePyramidTopology(GraphComponent component)
        {
            int apex = -1;
            for (int i = 0; i < component.Vertices.Count; i++)
            {
                if (component.GetDegree(i) == 4)
                {
                    apex = i;
                    break;
                }
            }

            if (apex < 0)
                return false;

            var baseVertices = Enumerable.Range(0, component.Vertices.Count)
                .Where(index => index != apex)
                .ToArray();

            var baseEdges = new List<Tuple<int, int>>();
            foreach (var edge in component.Edges)
            {
                int start = component.LocalIndexOf(edge.Start);
                int end = component.LocalIndexOf(edge.End);
                if (start != apex && end != apex)
                    baseEdges.Add(Tuple.Create(start, end));
            }

            if (baseEdges.Count != 4)
                return false;

            foreach (int vertex in baseVertices)
            {
                if (baseEdges.Count(edge => edge.Item1 == vertex || edge.Item2 == vertex) != 2)
                    return false;
                if (!component.HasEdge(apex, vertex))
                    return false;
            }

            return true;
        }

        private static bool IsTriangularPrismTopology(GraphComponent component)
        {
            var triangles = new List<int[]>();
            int count = component.Vertices.Count;

            for (int a = 0; a < count; a++)
            for (int b = a + 1; b < count; b++)
            for (int c = b + 1; c < count; c++)
            {
                if (component.HasEdge(a, b) && component.HasEdge(b, c) && component.HasEdge(c, a))
                    triangles.Add(new[] { a, b, c });
            }

            for (int i = 0; i < triangles.Count; i++)
            for (int j = i + 1; j < triangles.Count; j++)
            {
                var first = triangles[i];
                var second = triangles[j];
                if (first.Intersect(second).Any())
                    continue;

                int crossEdges = 0;
                var matchedSecondVertices = new HashSet<int>();
                foreach (int firstVertex in first)
                {
                    var matches = second.Where(secondVertex => component.HasEdge(firstVertex, secondVertex)).ToArray();
                    if (matches.Length != 1 || !matchedSecondVertices.Add(matches[0]))
                        break;
                    crossEdges++;
                }

                if (crossEdges == 3 && matchedSecondVertices.Count == 3)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Infers projected face occlusion from the recognized polyhedron's actual
        /// face cycles. An edge is hidden only when most of its interior samples lie
        /// strictly inside a face that does not contain that edge as a boundary.
        /// This is deliberately conservative: an edge with no unambiguous projected
        /// occluder remains visible.
        /// </summary>
        private static Dictionary<GraphEdge, EdgeVisibilityInfo> InferEdgeVisibility(
            GraphComponent component)
        {
            var faces = FindSolidFaceCycles(component);
            var result = component.Edges.ToDictionary(
                edge => edge,
                _ => new EdgeVisibilityInfo(
                    InkGeometryEdgeVisibility.Visible,
                    InkGeometryLineStyle.Solid,
                    null));

            // A 2D point-inside-face test alone cannot determine depth: in an
            // isometric/perspective projection, a front vertex can also lie inside
            // the projected polygon of a rear face. Treat separated source fragments
            // as explicit drawing evidence and require all three edges from exactly
            // one non-incident corner to carry that evidence before calling the
            // corner occluded. Ambiguous or continuous sketches stay solid.
            var occludedCornerCandidates = new List<Tuple<int, SolidFaceCycle>>();
            foreach (int globalVertex in component.VerticesByIndex.Keys)
            {
                var incidentEdges = component.Edges
                    .Where(edge => edge.Start == globalVertex || edge.End == globalVertex)
                    .ToArray();
                if (incidentEdges.Length != 3 ||
                    !incidentEdges.All(edge => HasSeparatedSourceFragments(edge.SourceStrokes)))
                    continue;

                Point vertexPosition = component.VerticesByIndex[globalVertex].Position;
                foreach (var face in faces)
                {
                    if (face.Vertices.Length != 4 || face.Vertices.Contains(globalVertex))
                        continue;

                    var polygon = face.Vertices
                        .Select(index => component.VerticesByIndex[index].Position)
                        .ToArray();
                    if (IsConvexPolygon(polygon) &&
                        IsStrictlyInsidePolygon(vertexPosition, polygon))
                    {
                        occludedCornerCandidates.Add(Tuple.Create(globalVertex, face));
                    }
                }
            }

            var candidateVertices = occludedCornerCandidates
                .Select(candidate => candidate.Item1)
                .Distinct()
                .ToArray();
            if (candidateVertices.Length != 1)
                return result;

            int hiddenVertex = candidateVertices[0];
            var selectedFace = occludedCornerCandidates
                .Where(candidate => candidate.Item1 == hiddenVertex)
                .Select(candidate => candidate.Item2)
                .OrderByDescending(face => face.Vertices.Length)
                .FirstOrDefault();
            if (selectedFace == null)
                return result;

            foreach (var edge in component.Edges.Where(
                         edge => edge.Start == hiddenVertex || edge.End == hiddenVertex))
            {
                result[edge] = new EdgeVisibilityInfo(
                    InkGeometryEdgeVisibility.Hidden,
                    InkGeometryLineStyle.Dashed,
                    selectedFace.Id);
            }

            return result;
        }

        private static bool IsConvexPolygon(IList<Point> polygon)
        {
            if (polygon == null || polygon.Count < 3)
                return false;

            double sign = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                Point a = polygon[i];
                Point b = polygon[(i + 1) % polygon.Count];
                Point c = polygon[(i + 2) % polygon.Count];
                double cross = (b.X - a.X) * (c.Y - b.Y) -
                               (b.Y - a.Y) * (c.X - b.X);
                if (Math.Abs(cross) < 0.001)
                    continue;

                if (sign == 0)
                    sign = Math.Sign(cross);
                else if (Math.Sign(cross) != sign)
                    return false;
            }

            return sign != 0;
        }

        private static bool HasSeparatedSourceFragments(IEnumerable<Stroke> strokes)
        {
            var fragments = (strokes ?? Enumerable.Empty<Stroke>())
                .Where(stroke => stroke?.StylusPoints != null && stroke.StylusPoints.Count >= 2)
                .Select(stroke =>
                {
                    Point start = stroke.StylusPoints[0].ToPoint();
                    Point end = stroke.StylusPoints[stroke.StylusPoints.Count - 1].ToPoint();
                    return new { Start = start, End = end, Length = Distance(start, end) };
                })
                .Where(fragment => fragment.Length >= MinimumDashFragmentLength)
                .ToArray();
            if (fragments.Length < 2)
                return false;

            // A dash near a multi-edge hidden corner can be assigned to the adjacent
            // semantic edge by endpoint projection. Do not let that single outlier
            // suppress the drawing evidence from the dominant collinear fragment set.
            // Find the largest line-consistent subset rather than anchoring to the
            // first (possibly misattributed) fragment.
            const double maximumAngularDeviation = 0.3490658503988659; // 20 degrees
            var bestIntervals = new List<Tuple<double, double>>();
            double bestReferenceLength = 0;

            foreach (var reference in fragments)
            {
                double dx = (reference.End.X - reference.Start.X) / reference.Length;
                double dy = (reference.End.Y - reference.Start.Y) / reference.Length;
                double maximumPerpendicularDeviation = Math.Max(8.0, reference.Length * 0.12);
                var candidateIntervals = new List<Tuple<double, double>>();

                foreach (var fragment in fragments)
                {
                    double dot = Math.Abs(
                        (fragment.End.X - fragment.Start.X) * dx +
                        (fragment.End.Y - fragment.Start.Y) * dy) / fragment.Length;
                    double angle = Math.Acos(Math.Max(-1, Math.Min(1, dot)));
                    double perpendicularStart = Math.Abs(
                        (fragment.Start.X - reference.Start.X) * dy -
                        (fragment.Start.Y - reference.Start.Y) * dx);
                    double perpendicularEnd = Math.Abs(
                        (fragment.End.X - reference.Start.X) * dy -
                        (fragment.End.Y - reference.Start.Y) * dx);
                    if (angle > maximumAngularDeviation ||
                        perpendicularStart > maximumPerpendicularDeviation ||
                        perpendicularEnd > maximumPerpendicularDeviation)
                        continue;

                    double startProjection =
                        (fragment.Start.X - reference.Start.X) * dx +
                        (fragment.Start.Y - reference.Start.Y) * dy;
                    double endProjection =
                        (fragment.End.X - reference.Start.X) * dx +
                        (fragment.End.Y - reference.Start.Y) * dy;
                    candidateIntervals.Add(Tuple.Create(
                        Math.Min(startProjection, endProjection),
                        Math.Max(startProjection, endProjection)));
                }

                if (candidateIntervals.Count > bestIntervals.Count)
                {
                    bestIntervals = candidateIntervals;
                    bestReferenceLength = reference.Length;
                }
            }

            if (bestIntervals.Count < 2)
                return false;

            bestIntervals.Sort((first, second) => first.Item1.CompareTo(second.Item1));
            double maximumGap = Math.Max(28.0, bestReferenceLength * 0.35);
            double currentEnd = bestIntervals[0].Item2;
            for (int i = 1; i < bestIntervals.Count; i++)
            {
                double gap = bestIntervals[i].Item1 - currentEnd;
                if (gap >= 2.0 && gap <= maximumGap)
                    return true;
                currentEnd = Math.Max(currentEnd, bestIntervals[i].Item2);
            }

            return false;
        }

        private static List<SolidFaceCycle> FindSolidFaceCycles(GraphComponent component)
        {
            var faces = new List<SolidFaceCycle>();
            int vertexCount = component.Vertices.Count;
            var adjacency = Enumerable.Range(0, vertexCount)
                .Select(_ => new List<int>())
                .ToArray();
            foreach (var edge in component.Edges)
            {
                int a = component.LocalIndexOf(edge.Start);
                int b = component.LocalIndexOf(edge.End);
                if (a < 0 || b < 0)
                    continue;
                adjacency[a].Add(b);
                adjacency[b].Add(a);
            }

            var unique = new HashSet<string>();
            for (int start = 0; start < vertexCount; start++)
            {
                var path = new List<int> { start };
                var visited = new HashSet<int> { start };
                Search(start, start);

                void Search(int current, int previous)
                {
                    foreach (int next in adjacency[current])
                    {
                        if (next == start && path.Count >= 3)
                        {
                            if (path[1] >= path[path.Count - 1])
                                continue;
                            string key = string.Join("-", path);
                            if (unique.Add(key))
                            {
                                faces.Add(new SolidFaceCycle(
                                    "F" + (faces.Count + 1),
                                    path.Select(component.GlobalIndexAt).ToArray()));
                            }
                            continue;
                        }

                        // Keep the smallest local vertex as the cycle's first
                        // vertex, preventing duplicate rotations during enumeration.
                        if (next <= start || next == previous || visited.Contains(next) ||
                            path.Count >= 4)
                            continue;

                        visited.Add(next);
                        path.Add(next);
                        Search(next, current);
                        path.RemoveAt(path.Count - 1);
                        visited.Remove(next);
                    }
                }
            }

            return faces;
        }

        private static bool IsStrictlyInsidePolygon(Point point, IList<Point> polygon)
        {
            if (polygon == null || polygon.Count < 3)
                return false;

            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                Point a = polygon[j];
                Point b = polygon[i];
                if (DistanceFromLine(a, b, point) < 2.0 &&
                    point.X >= Math.Min(a.X, b.X) - 2.0 &&
                    point.X <= Math.Max(a.X, b.X) + 2.0 &&
                    point.Y >= Math.Min(a.Y, b.Y) - 2.0 &&
                    point.Y <= Math.Max(a.Y, b.Y) + 2.0)
                    return false;

                bool crosses = (a.Y > point.Y) != (b.Y > point.Y) &&
                    point.X < (b.X - a.X) * (point.Y - a.Y) /
                    ((b.Y - a.Y) == 0 ? double.Epsilon : (b.Y - a.Y)) + a.X;
                if (crosses)
                    inside = !inside;
            }

            return inside;
        }

        private sealed class SolidFaceCycle
        {
            public SolidFaceCycle(string id, int[] vertices)
            {
                Id = id;
                Vertices = vertices;
            }

            public string Id { get; }
            public int[] Vertices { get; }
        }

        private sealed class EdgeVisibilityInfo
        {
            public EdgeVisibilityInfo(
                InkGeometryEdgeVisibility visibility,
                InkGeometryLineStyle lineStyle,
                string occludedByFaceId)
            {
                Visibility = visibility;
                LineStyle = lineStyle;
                OccludedByFaceId = occludedByFaceId;
            }

            public InkGeometryEdgeVisibility Visibility { get; }
            public InkGeometryLineStyle LineStyle { get; }
            public string OccludedByFaceId { get; }
        }

        private static double NormalizeUndirectedAngle(double angle)
        {
            while (angle < 0) angle += Math.PI;
            while (angle >= Math.PI) angle -= Math.PI;
            return angle;
        }

        private static double AngleDistance(double first, double second)
        {
            double delta = Math.Abs(first - second);
            return Math.Min(delta, Math.PI - delta);
        }

        private static double Distance(Point first, Point second)
        {
            double dx = first.X - second.X;
            double dy = first.Y - second.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double DistanceFromLine(Point start, Point end, Point point)
        {
            double length = Distance(start, end);
            if (length < 0.001)
                return Distance(start, point);

            return Math.Abs(
                (end.Y - start.Y) * point.X -
                (end.X - start.X) * point.Y +
                end.X * start.Y - end.Y * start.X) / length;
        }

        private static bool IsFinite(Point point)
        {
            return double.IsFinite(point.X) && double.IsFinite(point.Y);
        }

        private sealed class RecognitionAttempt
        {
            public static readonly RecognitionAttempt Empty =
                new RecognitionAttempt(InkGeometryRecognitionResult.Empty, false);

            public RecognitionAttempt(InkGeometryRecognitionResult result, bool hasPromisingPartialTopology)
            {
                Result = result;
                HasPromisingPartialTopology = hasPromisingPartialTopology;
            }

            public InkGeometryRecognitionResult Result { get; }
            public bool HasPromisingPartialTopology { get; }
        }

        private sealed class RawSegment
        {
            public RawSegment(
                IEnumerable<Stroke> sourceStrokes,
                Point start,
                Point end,
                bool startIsSemanticCorner = false,
                bool endIsSemanticCorner = false,
                bool startIsStrokeEndpoint = true,
                bool endIsStrokeEndpoint = true,
                bool preserveSemanticCorners = false)
            {
                SourceStrokes = new HashSet<Stroke>(sourceStrokes ?? Enumerable.Empty<Stroke>());
                Start = start;
                End = end;
                StartIsSemanticCorner = startIsSemanticCorner;
                EndIsSemanticCorner = endIsSemanticCorner;
                StartIsStrokeEndpoint = startIsStrokeEndpoint;
                EndIsStrokeEndpoint = endIsStrokeEndpoint;
                PreserveSemanticCorners = preserveSemanticCorners;
            }

            public HashSet<Stroke> SourceStrokes { get; }
            public Point Start { get; }
            public Point End { get; }
            public bool StartIsSemanticCorner { get; }
            public bool EndIsSemanticCorner { get; }
            public bool StartIsStrokeEndpoint { get; }
            public bool EndIsStrokeEndpoint { get; }
            public bool PreserveSemanticCorners { get; }
        }

        private sealed class Vertex
        {
            private double _sumX;
            private double _sumY;
            private int _sampleCount;

            public Vertex(Point point)
            {
                AddSample(point);
            }

            public Point Position { get; private set; }
            public bool IsSemanticCorner { get; private set; }

            public void MarkSemanticCorner()
            {
                IsSemanticCorner = true;
            }

            public void AddSample(Point point)
            {
                _sumX += point.X;
                _sumY += point.Y;
                _sampleCount++;
                Position = new Point(_sumX / _sampleCount, _sumY / _sampleCount);
            }
        }

        private sealed class GraphEdge
        {
            public GraphEdge(int start, int end)
            {
                Start = start;
                End = end;
                SourceStrokes = new HashSet<Stroke>();
            }

            public int Start { get; }
            public int End { get; }
            public HashSet<Stroke> SourceStrokes { get; }
        }

        private sealed class GraphComponent
        {
            private readonly Dictionary<int, int> _localIndices;

            public GraphComponent(List<Vertex> vertices, List<GraphEdge> edges)
            {
                VerticesByIndex = new Dictionary<int, Vertex>();
                var degrees = new Dictionary<int, int>();

                foreach (var edge in edges)
                {
                    VerticesByIndex[edge.Start] = null;
                    VerticesByIndex[edge.End] = null;
                    degrees[edge.Start] = degrees.TryGetValue(edge.Start, out var startDegree) ? startDegree + 1 : 1;
                    degrees[edge.End] = degrees.TryGetValue(edge.End, out var endDegree) ? endDegree + 1 : 1;
                }

                // The caller passes the full vertex list; map global indexes to local indexes.
                var orderedGlobalIndices = degrees.Keys.OrderBy(index => index).ToArray();
                _localIndices = new Dictionary<int, int>();
                for (int i = 0; i < orderedGlobalIndices.Length; i++)
                {
                    _localIndices[orderedGlobalIndices[i]] = i;
                    VerticesByIndex[orderedGlobalIndices[i]] = vertices[orderedGlobalIndices[i]];
                }

                Vertices = orderedGlobalIndices.Select(index => vertices[index]).ToList();
                Edges = edges;
                Degrees = orderedGlobalIndices.Select(index => degrees[index]).ToArray();
                // Keep provenance live because matched retrace sources may be absorbed
                // into a semantic edge after the topology subgraph is selected.
            }

            public List<Vertex> Vertices { get; }
            public Dictionary<int, Vertex> VerticesByIndex { get; }
            public List<GraphEdge> Edges { get; }
            public int[] Degrees { get; }
            public HashSet<Stroke> SourceStrokes => Edges
                .SelectMany(edge => edge.SourceStrokes)
                .ToHashSet();

            public int GetDegree(int localIndex) => Degrees[localIndex];
            public int[] GetDegrees() => Degrees;

            public int LocalIndexOf(int globalIndex) => _localIndices.TryGetValue(globalIndex, out var local) ? local : -1;

            public int GlobalIndexAt(int localIndex)
            {
                if (localIndex < 0 || localIndex >= _localIndices.Count)
                    return -1;
                return _localIndices.First(pair => pair.Value == localIndex).Key;
            }

            public bool ContainsStroke(Stroke stroke) => SourceStrokes.Contains(stroke);

            public bool HasEdge(int localStart, int localEnd)
            {
                if (localStart < 0 || localEnd < 0 || localStart >= Vertices.Count || localEnd >= Vertices.Count)
                    return false;

                int globalStart = _localIndices.First(pair => pair.Value == localStart).Key;
                int globalEnd = _localIndices.First(pair => pair.Value == localEnd).Key;
                return Edges.Any(edge =>
                    (edge.Start == globalStart && edge.End == globalEnd) ||
                    (edge.Start == globalEnd && edge.End == globalStart));
            }
        }

        private sealed class Graph
        {
            public Graph(List<Vertex> vertices, List<GraphEdge> edges, List<GraphComponent> components)
            {
                Vertices = vertices;
                Edges = edges;
                Components = components;
            }

            public List<Vertex> Vertices { get; }
            public List<GraphEdge> Edges { get; }
            public List<GraphComponent> Components { get; }

            public bool IsAnySourceStrokeSharedAcrossComponents(GraphComponent target)
            {
                var componentCounts = new Dictionary<Stroke, int>();
                foreach (var component in Components)
                {
                    foreach (var source in component.SourceStrokes)
                    {
                        componentCounts[source] = componentCounts.TryGetValue(source, out var count) ? count + 1 : 1;
                    }
                }

                return target.SourceStrokes.Any(source =>
                    componentCounts.TryGetValue(source, out var count) && count > 1);
            }
        }

        private sealed class DirectionGroup
        {
            private double _sumSin;
            private double _sumCos;
            private readonly List<double> _lengths = new List<double>();

            public int Count => _lengths.Count;

            public double MeanAngle
            {
                get
                {
                    double angle = Math.Atan2(_sumSin, _sumCos) / 2.0;
                    return NormalizeUndirectedAngle(angle);
                }
            }

            public double LengthCoefficientOfVariation
            {
                get
                {
                    if (_lengths.Count < 2)
                        return 1;

                    double mean = _lengths.Average();
                    if (mean <= 0)
                        return 1;

                    double variance = _lengths.Select(length => (length - mean) * (length - mean)).Average();
                    return Math.Sqrt(variance) / mean;
                }
            }

            public void Add(double angle, double length)
            {
                _sumSin += Math.Sin(angle * 2.0);
                _sumCos += Math.Cos(angle * 2.0);
                _lengths.Add(length);
            }
        }
    }

    internal static class InkGeometryContextManager
    {
        public const int DefaultContextStrokeCount = 20;
        private const int MaximumContextStrokeCount = 80;

        public static StrokeCollection Capture(
            StrokeCollection canvasStrokes,
            Stroke activeStroke,
            int requestedCount = DefaultContextStrokeCount)
        {
            var snapshot = new StrokeCollection();
            if (canvasStrokes == null)
                return snapshot;

            int limit = Math.Max(1, Math.Min(MaximumContextStrokeCount, requestedCount));
            int start = Math.Max(0, canvasStrokes.Count - limit);
            for (int i = start; i < canvasStrokes.Count; i++)
                snapshot.Add(canvasStrokes[i]);

            if (activeStroke != null && !snapshot.Contains(activeStroke))
            {
                snapshot.Add(activeStroke);
                while (snapshot.Count > limit)
                {
                    int removeIndex = 0;
                    while (removeIndex < snapshot.Count && ReferenceEquals(snapshot[removeIndex], activeStroke))
                        removeIndex++;

                    if (removeIndex >= snapshot.Count)
                        break;

                    snapshot.RemoveAt(removeIndex);
                }
            }

            return snapshot;
        }
    }

    internal enum InkSolidGeometryType
    {
        Unknown = 0,
        Cuboid = 1,
        SquarePyramid = 2,
        TriangularPrism = 3,
        Tetrahedron = 4,
        Cube = 5,
        Prism = 6,
        Pyramid = 7,
        Cylinder = 8,
        Cone = 9
    }

    /// <summary>
    /// Visibility is a geometric property of an edge in the projected solid,
    /// not a synonym for the source stroke's dash pattern.
    /// </summary>
    internal enum InkGeometryEdgeVisibility
    {
        Unknown = 0,
        Visible = 1,
        Hidden = 2
    }

    /// <summary>
    /// Rendering intent for a semantic edge. Kept separate from visibility so
    /// imported or user-authored line styles can be preserved independently.
    /// </summary>
    internal enum InkGeometryLineStyle
    {
        Solid = 0,
        Dashed = 1,
        Dotted = 2,
        DashDot = 3
    }

    internal sealed class InkGeometryLineSegment
    {
        public InkGeometryLineSegment(
            Point start,
            Point end,
            Stroke sourceStroke,
            InkGeometryEdgeVisibility visibility = InkGeometryEdgeVisibility.Unknown,
            InkGeometryLineStyle lineStyle = InkGeometryLineStyle.Solid,
            string occludedByFaceId = null)
        {
            Start = start;
            End = end;
            SourceStroke = sourceStroke;
            Visibility = visibility;
            LineStyle = lineStyle;
            OccludedByFaceId = occludedByFaceId;
        }

        public Point Start { get; }
        public Point End { get; }
        public Stroke SourceStroke { get; }
        public InkGeometryEdgeVisibility Visibility { get; }
        public InkGeometryLineStyle LineStyle { get; }
        public string OccludedByFaceId { get; }
    }

    internal sealed class InkGeometryRecognitionResult
    {
        public static readonly InkGeometryRecognitionResult Empty =
            new InkGeometryRecognitionResult(
                InkSolidGeometryType.Unknown,
                0,
                0,
                new StrokeCollection(),
                new List<InkGeometryLineSegment>());

        private readonly double _minimumConfidence;

        public InkGeometryRecognitionResult(
            InkSolidGeometryType solidType,
            double topologyScore,
            int contextStrokeCount,
            StrokeCollection strokesToRemove,
            IList<InkGeometryLineSegment> segments,
            double minimumConfidence = 0.82,
            string backendName = "CommunityTopology")
        {
            SolidType = solidType;
            TopologyScore = topologyScore;
            ContextStrokeCount = contextStrokeCount;
            StrokesToRemove = strokesToRemove ?? new StrokeCollection();
            Segments = segments ?? new List<InkGeometryLineSegment>();
            _minimumConfidence = minimumConfidence;
            BackendName = backendName ?? "Unknown";
        }

        public bool IsSuccess =>
            SolidType != InkSolidGeometryType.Unknown &&
            TopologyScore >= _minimumConfidence &&
            StrokesToRemove.Count >= 1 &&
            Segments.Count >= 6;

        public InkSolidGeometryType SolidType { get; }
        public double TopologyScore { get; }
        public int ContextStrokeCount { get; }
        public StrokeCollection StrokesToRemove { get; }
        public IList<InkGeometryLineSegment> Segments { get; }
        public string BackendName { get; }
    }
}
