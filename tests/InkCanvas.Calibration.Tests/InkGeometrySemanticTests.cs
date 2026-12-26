using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests
{
    internal static class InkGeometrySemanticTests
    {
        private static readonly Point[] CubeFront =
        {
            new Point(100, 100), new Point(220, 100),
            new Point(220, 220), new Point(100, 220)
        };

        public static void RunAll()
        {
            var tests = new Action[]
            {
                RecognizesCuboid,
                RecognizesStandardCuboidFixture,
                RecognizesImperfectlyDrawnCuboid,
                RecognizesCuboidWithSplitKinkedEdge,
                RejectsLogicalHighlighterGeometry,
                RecognizesSquarePyramid,
                RecognizesTriangularPrism,
                RecognizesTetrahedron,
                RejectsIncompleteCuboid,
                IgnoresDanglingConstructionStroke,
                MatchesSolidSubgraphWithAttachedConstructionLoop,
                RejectsCrossingConstructionLine,
                RejectsWhenActiveStrokeIsOnlyConstructionNoise,
                RejectsUnrelatedActiveStroke,
                SelectsOnlyActiveConnectedComponent,
                CapturesRecentTwentyAndRetainsActiveStroke,
                HonorsConfiguredContextWindow,
                RetriesPromisingPartialTopologyWithExpandedContext,
                HonorsPerSolidTypeToggles,
                PreservesSourceStylePerCorrectedEdge,
                RejectsReplacementOfDashedHiddenEdgeFragments,
                AssignsVisibilityAndRenderingStyleToEverySolidEdge,
                RecognitionDoesNotMutateSourcePoints,
                ContextWindowBenchmark
            };

            int failed = 0;
            foreach (var test in tests)
            {
                try
                {
                    test();
                    Console.WriteLine("PASS Geometry " + test.Method.Name);
                }
                catch (Exception exception)
                {
                    failed++;
                    Console.WriteLine("FAIL Geometry " + test.Method.Name + ": " + exception.GetBaseException());
                }
            }

            if (failed > 0)
                throw new InvalidOperationException("Geometry semantic tests: " + failed + " failure(s)");
        }

        private static void RecognizesCuboid()
        {
            var strokes = CreateCuboid();
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "A complete cuboid wireframe was not recognized");
            Require(result.SolidType == InkSolidGeometryType.Cuboid, "Cuboid was classified as " + result.SolidType);
            Require(result.Segments.Count == 12, "Cuboid should produce 12 unique edges");
            Require(result.StrokesToRemove.Count == 12, "Cuboid should own all 12 source strokes");
        }

        private static void RecognizesStandardCuboidFixture()
        {
            var strokes = LoadStandardCuboidFixture();
            Require(strokes.Count == 39, "The standard cuboid fixture must retain all 39 original strokes");

            var result = InkGeometrySemanticRecognizer.Recognize(
                strokes, strokes[strokes.Count - 1], 40);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid)
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(
                    strokes, strokes[strokes.Count - 1]));
            }
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The standard 39-stroke cuboid fixture was not recognized");
            Require(result.Segments.Count == 12,
                "The standard cuboid fixture must produce exactly twelve semantic edges");
            int[] missingSourceIndices = Enumerable.Range(0, strokes.Count)
                .Where(index => !result.StrokesToRemove.Contains(strokes[index]))
                .ToArray();
            Console.WriteLine("Standard cuboid fixture: replaced=" + result.StrokesToRemove.Count +
                "; missingSourceIndices=[" + string.Join(",", missingSourceIndices) + "]; " +
                "hiddenEdges=" + result.Segments.Count(segment =>
                    segment.Visibility == InkGeometryEdgeVisibility.Hidden) + "; " +
                "visibleEdges=" + result.Segments.Count(segment =>
                    segment.Visibility == InkGeometryEdgeVisibility.Visible));
            if (missingSourceIndices.Length > 1)
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(
                    strokes, strokes[strokes.Count - 1]));
            }
            Require(result.StrokesToRemove.Count == 38,
                "Only the 38 cuboid strokes may be replaced; actual=" + result.StrokesToRemove.Count +
                "; missingSourceIndices=[" + string.Join(",", missingSourceIndices) + "]");
            Require(!result.StrokesToRemove.Contains(strokes[15]),
                "The isolated one-pixel tail must remain untouched as drawing noise");

            var hiddenEdges = result.Segments.Where(segment =>
                segment.Visibility == InkGeometryEdgeVisibility.Hidden).ToArray();
            Require(hiddenEdges.Length == 3,
                "The three dashed rear edges must be classified as hidden");
            Require(hiddenEdges.All(segment =>
                segment.LineStyle == InkGeometryLineStyle.Dashed &&
                !string.IsNullOrWhiteSpace(segment.OccludedByFaceId)),
                "Every hidden edge must carry dashed style and its occluding face");

            Require(result.Segments.Count(segment =>
                segment.Visibility == InkGeometryEdgeVisibility.Visible &&
                segment.LineStyle == InkGeometryLineStyle.Solid) == 9,
                "The nine visible edges must remain continuous solid edges");
        }

        private static void RecognizesImperfectlyDrawnCuboid()
        {
            var ideal = CreateCuboid();
            var imperfect = new StrokeCollection();

            for (int i = 0; i < ideal.Count; i++)
            {
                var source = ideal[i];
                var points = new StylusPointCollection();
                for (int pointIndex = 0; pointIndex < source.StylusPoints.Count; pointIndex++)
                {
                    StylusPoint point = source.StylusPoints[pointIndex];
                    // Independently offset each endpoint by up to 4.5 px. The three
                    // strokes meeting at a vertex therefore no longer share exact points.
                    int xPattern = ((i * 2 + pointIndex) % 3) - 1;
                    int yPattern = ((i + pointIndex * 2) % 3) - 1;
                    points.Add(new StylusPoint(
                        point.X + xPattern * 4.5,
                        point.Y + yPattern * 4.5,
                        point.PressureFactor));
                }

                imperfect.Add(new Stroke(points));
            }

            var result = InkGeometrySemanticRecognizer.Recognize(
                imperfect, imperfect[imperfect.Count - 1]);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A hand-drawn cuboid with small endpoint gaps should still be recognized");
            Require(result.StrokesToRemove.Count == 12,
                "Imperfect endpoint snapping must not omit source strokes");
        }

        private static void RecognizesCuboidWithSplitKinkedEdge()
        {
            var strokes = CreateCuboid();
            Stroke originalEdge = strokes[0];
            strokes.RemoveAt(0);
            Point start = originalEdge.StylusPoints[0].ToPoint();
            Point end = originalEdge.StylusPoints[originalEdge.StylusPoints.Count - 1].ToPoint();
            Point kink = new Point((start.X + end.X) / 2.0 + 9.0, (start.Y + end.Y) / 2.0 + 7.0);
            strokes.Insert(0, Line(start, kink));
            strokes.Insert(1, Line(kink, end));

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A cuboid edge split across two strokes at a small kink should be recognized");
            Require(result.Segments.Count == 12,
                "The contracted kink must produce one semantic edge, not two");
            Require(result.StrokesToRemove.Count == 13,
                "Both source fragments of the contracted edge must be retained for safe replacement");
        }

        private static void RejectsLogicalHighlighterGeometry()
        {
            var strokes = CreateCuboid();
            foreach (Stroke stroke in strokes)
                stroke.AddPropertyData(UInkConversion.LogicalPenKindGuid, (int)UInkInkType.Highlighter);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(!result.IsSuccess,
                "Logical highlighter strokes must not be consumed by solid geometry correction");
        }

        private static void RecognizesSquarePyramid()
        {
            var strokes = CreateSquarePyramid();
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "A square pyramid wireframe was not recognized");
            Require(result.SolidType == InkSolidGeometryType.SquarePyramid, "Unexpected square pyramid classification");
            Require(result.Segments.Count == 8, "Square pyramid should produce 8 edges");
        }

        private static void RecognizesTriangularPrism()
        {
            var strokes = CreateTriangularPrism();
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "A triangular prism wireframe was not recognized");
            Require(result.SolidType == InkSolidGeometryType.TriangularPrism, "Unexpected triangular prism classification");
            Require(result.Segments.Count == 9, "Triangular prism should produce 9 edges");
        }

        private static void RecognizesTetrahedron()
        {
            var strokes = CreateTetrahedron();
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "A tetrahedron wireframe was not recognized");
            Require(result.SolidType == InkSolidGeometryType.Tetrahedron, "Unexpected tetrahedron classification");
            Require(result.Segments.Count == 6, "Tetrahedron should produce 6 edges");
        }

        private static void RejectsIncompleteCuboid()
        {
            var strokes = CreateCuboid();
            strokes.RemoveAt(strokes.Count - 1);
            var active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            Require(!result.IsSuccess, "An 11-edge incomplete cuboid must not be corrected as a complete cuboid");
        }

        private static void IgnoresDanglingConstructionStroke()
        {
            var strokes = CreateCuboid();
            var constructionLine = Line(new Point(100, 100), new Point(55, 65));
            strokes.Add(constructionLine);

            var active = strokes[strokes.Count - 2];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);

            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A dangling construction stroke attached to a cuboid vertex should not block recognition");
            Require(result.Segments.Count == 12,
                "The dangling construction stroke must not become a solid edge");
            Require(result.StrokesToRemove.Count == 12 && !result.StrokesToRemove.Contains(constructionLine),
                "Only the twelve solid source strokes may be replaced");
        }

        private static void MatchesSolidSubgraphWithAttachedConstructionLoop()
        {
            var strokes = CreateCuboid();
            var loopA = Line(new Point(100, 100), new Point(65, 55));
            var loopB = Line(new Point(65, 55), new Point(30, 90));
            var loopC = Line(new Point(30, 90), new Point(100, 100));
            strokes.Add(loopA);
            strokes.Add(loopB);
            strokes.Add(loopC);

            var active = strokes[11];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess)
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The cuboid subgraph should be found despite an attached construction loop");
            Require(result.Segments.Count == 12 && result.StrokesToRemove.Count == 12,
                "Only the twelve cuboid edges should be selected for replacement");
            Require(!result.StrokesToRemove.Contains(loopA) &&
                    !result.StrokesToRemove.Contains(loopB) &&
                    !result.StrokesToRemove.Contains(loopC),
                "The attached construction loop must remain on the canvas");
        }

        private static void RejectsCrossingConstructionLine()
        {
            var strokes = CreateCuboid();
            // This diagonal joins two existing vertices and crosses the face interior.
            // It is not a dangling branch, so the conservative core matcher must reject
            // rather than silently deleting or reinterpreting the construction line.
            strokes.Add(Line(new Point(100, 100), new Point(220, 220)));

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 2]);
            Require(!result.IsSuccess,
                "A connected crossing construction line must not be silently absorbed into a cuboid");
        }

        private static void RejectsWhenActiveStrokeIsOnlyConstructionNoise()
        {
            var strokes = CreateCuboid();
            var constructionLine = Line(new Point(100, 100), new Point(55, 65));
            strokes.Add(constructionLine);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, constructionLine);
            Require(!result.IsSuccess,
                "A construction-only active stroke must not trigger replacement of an older solid");
        }

        private static void RejectsUnrelatedActiveStroke()
        {
            var strokes = CreateCuboid();
            var unrelated = Line(new Point(500, 500), new Point(620, 560));
            strokes.Add(unrelated);
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, unrelated);
            Require(!result.IsSuccess, "A disconnected active stroke must not trigger correction of an older solid");
        }

        private static void SelectsOnlyActiveConnectedComponent()
        {
            var strokes = CreateCuboid();
            var expected = new HashSet<Stroke>(strokes);
            var unrelated = CreateTetrahedron();
            foreach (Stroke stroke in unrelated)
                strokes.Add(Translate(stroke, 360, 320));

            var active = strokes[11];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The active cuboid was not selected when another solid was nearby in history");
            Require(result.StrokesToRemove.Count == expected.Count,
                "Unrelated solid strokes were included in the correction set");
            foreach (Stroke stroke in result.StrokesToRemove)
                Require(expected.Contains(stroke), "The correction set contains a stroke from another solid");
        }

        private static void CapturesRecentTwentyAndRetainsActiveStroke()
        {
            var strokes = new StrokeCollection();
            for (int i = 0; i < 25; i++)
                strokes.Add(Line(new Point(i * 30, 500), new Point(i * 30 + 20, 510)));

            Stroke active = strokes[0];
            var snapshot = InkGeometryContextManager.Capture(strokes, active, 20);
            Require(snapshot.Count == 20, "A 20-stroke context snapshot must contain exactly 20 strokes");
            Require(snapshot.Contains(active), "The active stroke must remain in the context even when it is older than the window");
            Require(!snapshot.Contains(strokes[1]), "The oldest non-active stroke should be evicted to keep the window bounded");
            Require(snapshot.Contains(strokes[24]), "The newest historical stroke was dropped from the context");

            var expanded = InkGeometryContextManager.Capture(strokes, active, 80);
            Require(expanded.Count == 25, "An expanded context should include all available strokes without padding");
        }

        private static void HonorsConfiguredContextWindow()
        {
            var canvas = new StrokeCollection();
            for (int i = 0; i < 72; i++)
            {
                double x = 900 + (i % 12) * 40;
                double y = 700 + (i / 12) * 40;
                canvas.Add(Line(new Point(x, y), new Point(x + 24, y + 10)));
            }

            var target = CreateCuboid();
            foreach (Stroke stroke in target)
                canvas.Add(stroke);
            Stroke active = target[target.Count - 1];

            foreach (int window in new[] { 20, 40, 80 })
            {
                var result = InkGeometrySemanticRecognizer.Recognize(canvas, active, window);
                Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                    "The cuboid should be recognized with configured context window " + window);
                Require(result.ContextStrokeCount == window,
                    "The configured context window should be honored exactly: expected " + window +
                    ", got " + result.ContextStrokeCount);
                Require(result.StrokesToRemove.Count == 12,
                    "The configured context window must not include unrelated strokes in the correction set");
            }
        }

        private static void RetriesPromisingPartialTopologyWithExpandedContext()
        {
            var canvas = new StrokeCollection();
            for (int i = 0; i < 72; i++)
            {
                double x = 900 + (i % 12) * 40;
                double y = 700 + (i / 12) * 40;
                canvas.Add(Line(new Point(x, y), new Point(x + 24, y + 10)));
            }

            var cuboid = CreateCuboid();

            // Put the first half of the solid before enough unrelated strokes that
            // those early edges fall outside the initial 20-stroke window. The last
            // six edges still form a connected, promising partial cuboid.
            for (int i = 0; i < 6; i++)
                canvas.Add(cuboid[i]);

            for (int i = 0; i < 14; i++)
            {
                double x = 1400 + (i % 7) * 35;
                double y = 900 + (i / 7) * 35;
                canvas.Add(Line(new Point(x, y), new Point(x + 20, y + 8)));
            }

            for (int i = 6; i < cuboid.Count; i++)
                canvas.Add(cuboid[i]);

            var result = InkGeometrySemanticRecognizer.Recognize(
                canvas, cuboid[cuboid.Count - 1], 20);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A promising partial cuboid should be recognized after expanding the context window");
            Require(result.ContextStrokeCount == 40,
                "The retry should expand a 20-stroke context to 40 strokes");
            Require(result.StrokesToRemove.Count == 12,
                "Context expansion must not include unrelated historical strokes in the correction set");
        }

        private static void HonorsPerSolidTypeToggles()
        {
            var cuboid = CreateCuboid();
            var cuboidResult = InkGeometrySemanticRecognizer.Recognize(
                cuboid, cuboid[cuboid.Count - 1], 20, false, true, true, true);
            Require(!cuboidResult.IsSuccess, "Cuboid recognition must be disabled when its checkbox is off");

            var pyramid = CreateSquarePyramid();
            var pyramidResult = InkGeometrySemanticRecognizer.Recognize(
                pyramid, pyramid[pyramid.Count - 1], 20, true, false, true, true);
            Require(!pyramidResult.IsSuccess, "Square pyramid recognition must be disabled when its checkbox is off");

            var prism = CreateTriangularPrism();
            var prismResult = InkGeometrySemanticRecognizer.Recognize(
                prism, prism[prism.Count - 1], 20, true, true, false, true);
            Require(!prismResult.IsSuccess, "Triangular prism recognition must be disabled when its checkbox is off");

            var tetrahedron = CreateTetrahedron();
            var tetrahedronResult = InkGeometrySemanticRecognizer.Recognize(
                tetrahedron, tetrahedron[tetrahedron.Count - 1], 20, true, true, true, false);
            Require(!tetrahedronResult.IsSuccess, "Tetrahedron recognition must be disabled when its checkbox is off");
        }

        private static void PreservesSourceStylePerCorrectedEdge()
        {
            var strokes = CreateCuboid();
            for (int i = 0; i < strokes.Count; i++)
            {
                var attributes = strokes[i].DrawingAttributes.Clone();
                attributes.Color = Color.FromRgb((byte)(20 + i * 15), (byte)(30 + i * 11), (byte)(40 + i * 9));
                attributes.Width = 2 + i;
                strokes[i].DrawingAttributes = attributes;
            }

            var result = InkGeometrySemanticRecognizer.Recognize(
                strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "Styled cuboid fixture was not recognized");
            Require(result.Segments.Count == strokes.Count,
                "Every corrected edge must have a corresponding source edge");

            var mappedSources = new HashSet<Stroke>();
            foreach (var segment in result.Segments)
            {
                Require(segment.SourceStroke != null && result.StrokesToRemove.Contains(segment.SourceStroke),
                    "Every replacement edge must reference a source stroke that is being replaced");
                mappedSources.Add(segment.SourceStroke);
            }

            Require(mappedSources.Count == strokes.Count,
                "Each independently styled source edge must retain its own style association");
        }

        private static void RejectsReplacementOfDashedHiddenEdgeFragments()
        {
            var strokes = CreateCuboid();
            var initial = InkGeometrySemanticRecognizer.Recognize(
                strokes, strokes[strokes.Count - 1]);
            Require(initial.IsSuccess, "Dashed-edge fixture cuboid was not recognized");

            // This test concerns source-dash preservation, not visibility inference. Use
            // any semantic edge so an ambiguous projection cannot make the test
            // depend on an invented hidden/visible classification.
            var sourceEdge = initial.Segments.First();
            Stroke original = sourceEdge.SourceStroke;
            Point start = original.StylusPoints[0].ToPoint();
            Point end = original.StylusPoints[original.StylusPoints.Count - 1].ToPoint();
            int sourceIndex = strokes.IndexOf(original);
            strokes.Remove(original);

            // Three regularly spaced dashes retain the edge endpoints so the
            // topology can still be assembled, while the intentional gaps remain.
            foreach (var interval in new[] { Tuple.Create(0.0, 0.28), Tuple.Create(0.38, 0.66), Tuple.Create(0.76, 1.0) })
            {
                Point dashStart = new Point(
                    start.X + (end.X - start.X) * interval.Item1,
                    start.Y + (end.Y - start.Y) * interval.Item1);
                Point dashEnd = new Point(
                    start.X + (end.X - start.X) * interval.Item2,
                    start.Y + (end.Y - start.Y) * interval.Item2);
                strokes.Insert(sourceIndex++, Line(dashStart, dashEnd));
            }

            var result = InkGeometrySemanticRecognizer.Recognize(
                strokes, strokes[strokes.Count - 1]);
            Require(!result.IsSuccess,
                "Recognition must leave a dashed source edge unchanged instead of replacing it with a continuous edge");
            foreach (Stroke stroke in strokes)
                Require(stroke.StylusPoints.Count == 2,
                    "Rejecting dashed-edge replacement must preserve all original dash strokes");
        }

        private static void AssignsVisibilityAndRenderingStyleToEverySolidEdge()
        {
            var cuboidStrokes = CreateCuboid();
            var cuboid = InkGeometrySemanticRecognizer.Recognize(
                cuboidStrokes, cuboidStrokes[cuboidStrokes.Count - 1]);
            Require(cuboid.IsSuccess, "Visibility test cuboid was not recognized");

            // This synthetic parallel projection is depth-ambiguous: it has two
            // vertices contained by opposite projected faces, but no hidden-line
            // drawing evidence. The recognizer must not guess and dash visible edges.
            Require(cuboid.Segments.All(segment =>
                    segment.Visibility == InkGeometryEdgeVisibility.Visible &&
                    segment.LineStyle == InkGeometryLineStyle.Solid),
                "A depth-ambiguous continuous cuboid must keep all edges solid");

            var declaredHidden = new InkGeometryLineSegment(
                new Point(10, 10),
                new Point(40, 40),
                cuboid.Segments[0].SourceStroke,
                InkGeometryEdgeVisibility.Hidden,
                InkGeometryLineStyle.Dashed,
                "F-hidden");
            Require(declaredHidden.Visibility == InkGeometryEdgeVisibility.Hidden &&
                    declaredHidden.LineStyle == InkGeometryLineStyle.Dashed &&
                    declaredHidden.OccludedByFaceId == "F-hidden",
                "An explicitly hidden semantic edge must carry dashed rendering metadata");

            var solids = new[]
            {
                cuboid,
                RecognizeSolid(CreateSquarePyramid()),
                RecognizeSolid(CreateTriangularPrism()),
                RecognizeSolid(CreateTetrahedron())
            };

            foreach (var solid in solids)
            {
                Require(solid.IsSuccess, "A visibility test solid was not recognized");
                foreach (var segment in solid.Segments)
                {
                    Require(segment.Visibility != InkGeometryEdgeVisibility.Unknown,
                        "Every recognized solid edge must have an explicit visibility classification");
                    if (segment.Visibility == InkGeometryEdgeVisibility.Hidden)
                    {
                        Require(segment.LineStyle == InkGeometryLineStyle.Dashed,
                            "Hidden edges must request dashed rendering");
                        Require(!string.IsNullOrWhiteSpace(segment.OccludedByFaceId),
                            "A hidden edge must identify its occluding face");
                    }
                    else
                    {
                        Require(segment.LineStyle == InkGeometryLineStyle.Solid,
                            "Visible edges must request solid rendering");
                        Require(segment.OccludedByFaceId == null,
                            "Visible edges must not name an occluding face");
                    }
                }
            }
        }

        private static InkGeometryRecognitionResult RecognizeSolid(StrokeCollection strokes)
        {
            return InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
        }

        private static void RecognitionDoesNotMutateSourcePoints()
        {
            var strokes = CreateCuboid();
            var original = strokes.ToDictionary(
                stroke => stroke,
                stroke => stroke.StylusPoints.Select(point => point.ToPoint()).ToArray());

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess, "Mutation test fixture was not recognized");

            foreach (Stroke stroke in strokes)
            {
                var before = original[stroke];
                Require(stroke.StylusPoints.Count == before.Length, "Recognition changed the source point count");
                for (int i = 0; i < before.Length; i++)
                {
                    Point after = stroke.StylusPoints[i].ToPoint();
                    Require((after - before[i]).Length < 0.001,
                        "Recognition changed an original StylusPoint at index " + i);
                }
            }
        }

        private static void ContextWindowBenchmark()
        {
            var canvas = new StrokeCollection();
            for (int i = 0; i < 72; i++)
            {
                double x = 800 + (i % 12) * 40;
                double y = 500 + (i / 12) * 40;
                canvas.Add(Line(new Point(x, y), new Point(x + 24, y + 10)));
            }

            var target = CreateCuboid();
            foreach (Stroke stroke in target)
                canvas.Add(stroke);
            Stroke active = target[target.Count - 1];

            Console.WriteLine("Geometry context benchmark (synthetic fixture; timings are diagnostic only)");
            Console.WriteLine("window,iterations,recognized,mean_ms,max_ms");
            foreach (int window in new[] { 20, 40, 80 })
            {
                const int iterations = 50;
                int recognized = 0;
                double totalMilliseconds = 0;
                double maxMilliseconds = 0;

                for (int i = 0; i < iterations; i++)
                {
                    var timer = Stopwatch.StartNew();
                    var result = InkGeometrySemanticRecognizer.RecognizeWithContextWindow(canvas, active, window);
                    timer.Stop();

                    if (result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid)
                        recognized++;
                    totalMilliseconds += timer.Elapsed.TotalMilliseconds;
                    maxMilliseconds = Math.Max(maxMilliseconds, timer.Elapsed.TotalMilliseconds);
                }

                Console.WriteLine($"{window},{iterations},{recognized},{totalMilliseconds / iterations:F3},{maxMilliseconds:F3}");
                Require(recognized == iterations, "The cuboid should remain recognizable with context window " + window);
            }
        }

        private static StrokeCollection CreateCuboid()
        {
            Point[] front =
            {
                new Point(100, 100), new Point(220, 100),
                new Point(220, 220), new Point(100, 220)
            };
            Point offset = new Point(60, -40);
            Point[] back = front.Select(point => new Point(point.X + offset.X, point.Y + offset.Y)).ToArray();
            var edges = new List<Tuple<Point, Point>>();

            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4;
                edges.Add(Tuple.Create(front[i], front[next]));
                edges.Add(Tuple.Create(back[i], back[next]));
                edges.Add(Tuple.Create(front[i], back[i]));
            }

            return FromEdges(edges);
        }

        private static StrokeCollection CreateSquarePyramid()
        {
            Point[] basePoints =
            {
                new Point(100, 120), new Point(220, 120),
                new Point(220, 240), new Point(100, 240)
            };
            Point apex = new Point(160, 35);
            var edges = new List<Tuple<Point, Point>>();

            for (int i = 0; i < 4; i++)
            {
                edges.Add(Tuple.Create(basePoints[i], basePoints[(i + 1) % 4]));
                edges.Add(Tuple.Create(apex, basePoints[i]));
            }

            return FromEdges(edges);
        }

        private static StrokeCollection CreateTriangularPrism()
        {
            Point[] first =
            {
                new Point(100, 100), new Point(200, 100), new Point(150, 190)
            };
            Point offset = new Point(70, -40);
            Point[] second = first.Select(point => new Point(point.X + offset.X, point.Y + offset.Y)).ToArray();
            var edges = new List<Tuple<Point, Point>>();

            for (int i = 0; i < 3; i++)
            {
                int next = (i + 1) % 3;
                edges.Add(Tuple.Create(first[i], first[next]));
                edges.Add(Tuple.Create(second[i], second[next]));
                edges.Add(Tuple.Create(first[i], second[i]));
            }

            return FromEdges(edges);
        }

        private static StrokeCollection CreateTetrahedron()
        {
            Point[] vertices =
            {
                new Point(100, 180), new Point(220, 180),
                new Point(160, 70), new Point(160, 240)
            };
            var edges = new List<Tuple<Point, Point>>();

            for (int i = 0; i < vertices.Length; i++)
            for (int j = i + 1; j < vertices.Length; j++)
                edges.Add(Tuple.Create(vertices[i], vertices[j]));

            return FromEdges(edges);
        }

        private static StrokeCollection FromEdges(IEnumerable<Tuple<Point, Point>> edges)
        {
            var strokes = new StrokeCollection();
            foreach (var edge in edges)
                strokes.Add(Line(edge.Item1, edge.Item2));
            return strokes;
        }

        private static Stroke Line(Point start, Point end)
        {
            return new Stroke(new StylusPointCollection
            {
                new StylusPoint(start.X, start.Y, 0.5f),
                new StylusPoint(end.X, end.Y, 0.5f)
            });
        }

        private static Stroke Translate(Stroke source, double offsetX, double offsetY)
        {
            var points = new StylusPointCollection();
            foreach (StylusPoint point in source.StylusPoints)
                points.Add(new StylusPoint(point.X + offsetX, point.Y + offsetY, point.PressureFactor));
            return new Stroke(points);
        }

        private static StrokeCollection LoadStandardCuboidFixture()
        {
            string fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestData",
                "HandDrawnGeometry",
                "cuboid-standard-39-strokes.xml");
            Require(File.Exists(fixturePath), "Standard cuboid fixture file was not copied to the test output: " + fixturePath);

            XDocument document = XDocument.Load(fixturePath);
            XElement root = document.Root;
            Require(root != null && root.Name == "InkCanvasStrokes",
                "Standard cuboid fixture has an invalid InkCanvas XML root");

            var strokes = new StrokeCollection();
            foreach (XElement strokeElement in root.Elements("Stroke"))
            {
                var attributes = new DrawingAttributes();
                string serializedAttributes =
                    (string)strokeElement.Attribute("DrawingAttributes") ?? string.Empty;
                foreach (string entry in serializedAttributes.Split(
                    new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int separator = entry.IndexOf('=');
                    if (separator <= 0)
                        continue;

                    string key = entry.Substring(0, separator).Trim();
                    string value = entry.Substring(separator + 1).Trim();
                    switch (key)
                    {
                        case "Color":
                            attributes.Color = (Color)ColorConverter.ConvertFromString(value);
                            break;
                        case "Width":
                            attributes.Width = double.Parse(value, CultureInfo.InvariantCulture);
                            break;
                        case "Height":
                            attributes.Height = double.Parse(value, CultureInfo.InvariantCulture);
                            break;
                        case "FitToCurve":
                            attributes.FitToCurve = bool.Parse(value);
                            break;
                        case "IsHighlighter":
                            attributes.IsHighlighter = bool.Parse(value);
                            break;
                        case "IgnorePressure":
                            attributes.IgnorePressure = bool.Parse(value);
                            break;
                        case "StylusTip":
                            if (Enum.TryParse(value, true, out StylusTip stylusTip))
                                attributes.StylusTip = stylusTip;
                            break;
                    }
                }

                var stylusPoints = new StylusPointCollection();
                XElement stylusPointsElement = strokeElement.Element("StylusPoints");
                if (stylusPointsElement != null)
                {
                    foreach (XElement pointElement in stylusPointsElement.Elements("StylusPoint"))
                    {
                        double x = double.Parse(
                            (string)pointElement.Attribute("X"), CultureInfo.InvariantCulture);
                        double y = double.Parse(
                            (string)pointElement.Attribute("Y"), CultureInfo.InvariantCulture);
                        float pressure = float.Parse(
                            (string)pointElement.Attribute("PressureFactor"), CultureInfo.InvariantCulture);
                        stylusPoints.Add(new StylusPoint(x, y, pressure));
                    }
                }

                if (stylusPoints.Count > 0)
                {
                    strokes.Add(new Stroke(stylusPoints)
                    {
                        DrawingAttributes = attributes
                    });
                }
            }

            int declaredStrokeCount = int.Parse(
                (string)root.Attribute("StrokeCount") ?? "0", CultureInfo.InvariantCulture);
            Require(strokes.Count == declaredStrokeCount,
                "Fixture StrokeCount does not match the number of parsed strokes");
            return strokes;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
