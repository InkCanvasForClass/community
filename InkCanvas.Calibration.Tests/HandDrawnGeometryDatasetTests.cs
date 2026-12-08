using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;

namespace InkCanvas.Calibration.Tests
{
    /// <summary>
    /// Independent regression corpus for natural hand-drawn solid geometry.
    /// Each case changes how the same solid is physically drawn, not its ideal topology.
    /// </summary>
    internal static class HandDrawnGeometryDatasetTests
    {
        private static readonly Point[] Front =
        {
            new Point(100, 100), new Point(220, 100),
            new Point(220, 220), new Point(100, 220)
        };

        private static readonly Point[] Back = Front
            .Select(point => new Point(point.X + 60, point.Y - 40)).ToArray();

        public static void RunAll()
        {
            var cases = new Action[]
            {
                RecognizesOneStrokeContainingMultipleEdges,
                RecognizesThreePointOpenCompositeStroke,
                RecognizesOneEdgeSplitAcrossMultipleStrokes,
                RecognizesNearMissPenLiftedEdge,
                RecognizesUnsnappedEndpoints,
                RecognizesSmallFreehandWobble,
                RecognizesWobblyFreehandCuboid,
                RecognizesRoughSingleStrokeFaceOutline,
                RecognizesNaturalPerspectiveCuboid,
                RecognizesNaturalPerspectiveSquarePyramid,
                RecognizesNaturalPerspectiveTriangularPrism,
                RecognizesNaturalPerspectiveTetrahedron,
                RecognizesRoundedCornerCuboidGesture,
                RecognizesRealWorldEightStrokeCuboid,
                RecognizesOriginalSixteenStrokeUserCuboid,
                RecognizesOriginalTwentyStrokeUserCuboid,
                RecognizesReportedFifteenStrokeCuboidWithHiddenEdges,
                RecognizesUserPerspectiveCuboidWithSixCompositeStrokes,
                RecognizesRepeatedTracingWithMatchingStyle,
                RejectsAnInternalCrossingDiagonal,
                RejectsSplitEdgeWithConflictingStyles,
                RejectsAnUnfinishedHandDrawnSolid
            };

            int failed = 0;
            foreach (var test in cases)
            {
                try
                {
                    test();
                    Console.WriteLine("PASS HandDrawnGeometry " + test.Method.Name);
                }
                catch (Exception exception)
                {
                    failed++;
                    Console.WriteLine("FAIL HandDrawnGeometry " + test.Method.Name + ": " + exception.GetBaseException());
                }
            }

            if (failed > 0)
                throw new InvalidOperationException("Hand-drawn geometry dataset: " + failed + " failure(s)");
        }

        private static void RecognizesOneStrokeContainingMultipleEdges()
        {
            // One continuous pen gesture traces an entire face perimeter.
            var strokes = CreateCuboidWithoutFrontFace();
            var perimeter = Polyline(new[]
            {
                Front[0], Front[1], Front[2], Front[3], Front[0]
            });
            strokes.Insert(0, perimeter);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A single continuous stroke containing four connected edges was not recognized");
            Require(result.StrokesToRemove.Contains(perimeter),
                "The multi-edge source stroke was not included in the correction set");
            Require(result.Segments.Count == 12, "The continuous gesture should produce four separate corrected edges");
        }

        private static void RecognizesThreePointOpenCompositeStroke()
        {
            // This mirrors the real failure mode: one pen-down gesture draws two
            // adjacent cuboid edges and RDP leaves only start/corner/end.
            var strokes = CreateCuboidWithoutFrontFace();
            strokes.Add(Line(Front[2], Front[3]));
            strokes.Add(Line(Front[3], Front[0]));

            var composite = Polyline(new[] { Front[0], Front[1], Front[2] });
            strokes.Add(composite);

            var originalPoints = composite.StylusPoints.Cast<StylusPoint>()
                .Select(point => Tuple.Create(point.X, point.Y, point.PressureFactor)).ToArray();

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, composite);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "An open three-point composite stroke must preserve its middle semantic corner");
            Require(result.Segments.Count == 12,
                "The three-point composite stroke must contribute two distinct semantic edges");
            Require(result.StrokesToRemove.Contains(composite),
                "The composite source stroke must remain associated with the corrected geometry");

            Require(composite.StylusPoints.Count == originalPoints.Length,
                "Recognition changed the original three-point composite stroke");
            for (int i = 0; i < originalPoints.Length; i++)
            {
                StylusPoint point = composite.StylusPoints[i];
                Require(point.X == originalPoints[i].Item1 &&
                        point.Y == originalPoints[i].Item2 &&
                        point.PressureFactor == originalPoints[i].Item3,
                    "Recognition modified raw composite-stroke data at point " + i);
            }
        }

        private static void RecognizesOneEdgeSplitAcrossMultipleStrokes()
        {
            var strokes = CreateCuboidWithoutEdge(Front[0], Front[1]);
            Point midpoint = new Point((Front[0].X + Front[1].X) / 2, (Front[0].Y + Front[1].Y) / 2);
            var firstHalf = Line(Front[0], midpoint);
            var secondHalf = Line(midpoint, Front[1]);
            strokes.Insert(0, firstHalf);
            strokes.Insert(1, secondHalf);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, secondHalf);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "Two pen-lifted fragments of one straight edge were not merged");
            Require(result.Segments.Count == 12, "A split edge must collapse into one semantic edge");
            Require(result.StrokesToRemove.Contains(firstHalf) && result.StrokesToRemove.Contains(secondHalf),
                "Both fragments contributing to the merged edge must be replaced together");
        }

        private static void RecognizesNearMissPenLiftedEdge()
        {
            var strokes = CreateCuboidWithoutEdge(Front[0], Front[1]);
            Point midpoint = new Point((Front[0].X + Front[1].X) / 2, (Front[0].Y + Front[1].Y) / 2);
            var firstHalf = Line(Front[0], new Point(midpoint.X - 6, midpoint.Y));
            var secondHalf = Line(new Point(midpoint.X + 6, midpoint.Y), Front[1]);
            strokes.Insert(0, firstHalf);
            strokes.Insert(1, secondHalf);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, secondHalf);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A small pen-lift gap on a straight edge should be joined without changing source strokes");
            Require(result.StrokesToRemove.Contains(firstHalf) && result.StrokesToRemove.Contains(secondHalf),
                "Both near-miss fragments must retain source provenance for safe replacement");
        }

        private static void RecognizesUnsnappedEndpoints()
        {
            var ideal = CreateCuboid();
            var strokes = new StrokeCollection();
            for (int i = 0; i < ideal.Count; i++)
            {
                Stroke source = ideal[i];
                StylusPoint start = source.StylusPoints[0];
                StylusPoint end = source.StylusPoints[source.StylusPoints.Count - 1];
                double startX = ((i * 7) % 5 - 2) * 3.5;
                double startY = ((i * 3) % 5 - 2) * 3.5;
                double endX = ((i * 11 + 1) % 5 - 2) * 3.5;
                double endY = ((i * 13 + 2) % 5 - 2) * 3.5;
                strokes.Add(new Stroke(new StylusPointCollection
                {
                    new StylusPoint(start.X + startX, start.Y + startY, 0.5f),
                    new StylusPoint(end.X + endX, end.Y + endY, 0.5f)
                }));
            }

            var active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "Independent endpoint offsets should still snap into the intended hand-drawn vertices");
        }

        private static void RecognizesSmallFreehandWobble()
        {
            var strokes = CreateCuboid();
            for (int i = 0; i < strokes.Count; i++)
            {
                Stroke original = strokes[i];
                StylusPoint start = original.StylusPoints[0];
                StylusPoint end = original.StylusPoints[1];
                var points = new StylusPointCollection
                {
                    new StylusPoint(start.X, start.Y, start.PressureFactor),
                    new StylusPoint((start.X + end.X) / 2 + 7.0, (start.Y + end.Y) / 2 - 8.0, 0.5f),
                    new StylusPoint(end.X, end.Y, end.PressureFactor)
                };
                strokes[i] = new Stroke(points);
            }

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "Small hand tremor along otherwise straight edges prevented recognition");
        }

        private static void RecognizesWobblyFreehandCuboid()
        {
            var ideal = CreateCuboid();
            var strokes = new StrokeCollection();
            for (int i = 0; i < ideal.Count; i++)
            {
                StylusPoint start = ideal[i].StylusPoints[0];
                StylusPoint end = ideal[i].StylusPoints[ideal[i].StylusPoints.Count - 1];
                strokes.Add(CreateWobblyStroke(
                    start.ToPoint(), end.ToPoint(), i));
            }

            var active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid ||
                result.Segments.Count != 12 || result.StrokesToRemove.Count != 12)
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
                Console.WriteLine("wobbly.resultSources=[" + string.Join(",", result.StrokesToRemove.Select(stroke => strokes.IndexOf(stroke))) + "]");
            }
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A cuboid drawn with visibly bowed, uneven freehand edges should be recognized");
            Require(result.Segments.Count == 12,
                "Curved samples along each hand-drawn edge must not become extra semantic edges");
            Require(result.StrokesToRemove.Count == 12,
                "All source freehand edges must remain associated with the recognized solid");
        }

        private static void RecognizesRoughSingleStrokeFaceOutline()
        {
            var strokes = CreateCuboidWithoutFrontFace();
            Point midpoint = new Point((Front[0].X + Front[1].X) / 2.0, (Front[0].Y + Front[1].Y) / 2.0);
            var roughPerimeter = CreateRoughClosedPolyline(new[]
            {
                midpoint, Front[1], Front[2], Front[3], Front[0], midpoint
            }, seed: 7);
            strokes.Insert(0, roughPerimeter);

            var result = InkGeometrySemanticRecognizer.Recognize(
                strokes, strokes[strokes.Count - 1]);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A rough, continuously drawn face outline with an artificial pen-start seam should be recognized");
            Require(result.StrokesToRemove.Contains(roughPerimeter),
                "The entire rough perimeter stroke must be included in the correction set");
            Require(result.Segments.Count == 12,
                "The rough face outline must retain its four semantic corners without splitting its curved edges");
        }

        private static void RecognizesRealWorldEightStrokeCuboid()
        {
            string fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestData",
                "HandDrawnGeometry",
                "cuboid-user-8-strokes.xml");
            Require(File.Exists(fixturePath), "The original eight-stroke user fixture was not copied to the test output");

            XDocument document = XDocument.Load(fixturePath);
            XElement root = document.Root;
            Require(root != null && (string)root.Attribute("StrokeCount") == "8",
                "The real-world cuboid fixture must contain exactly eight source strokes");

            var strokes = new StrokeCollection();
            foreach (XElement strokeElement in root.Elements("Stroke"))
            {
                var stylusPoints = new StylusPointCollection();
                XElement pointsElement = strokeElement.Element("StylusPoints");
                Require(pointsElement != null, "A source stroke is missing its StylusPoints element");
                foreach (XElement pointElement in pointsElement.Elements("StylusPoint"))
                {
                    double x = (double)pointElement.Attribute("X");
                    double y = (double)pointElement.Attribute("Y");
                    float pressure = (float?)pointElement.Attribute("PressureFactor") ?? 0.5f;
                    stylusPoints.Add(new StylusPoint(x, y, pressure));
                }

                Require(stylusPoints.Count >= 2, "A real-world source stroke has fewer than two points");
                strokes.Add(new Stroke(stylusPoints));
            }

            Require(strokes.Count == 8, "The fixture parser did not preserve all eight independent strokes");
            var originalPoints = strokes.Select(stroke =>
                stroke.StylusPoints.Cast<StylusPoint>().Select(point =>
                    Tuple.Create(point.X, point.Y, point.PressureFactor)).ToArray()).ToArray();

            Stroke active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The original eight-stroke freehand cuboid was not recognized");
            Require(result.Segments.Count == 12,
                "The original freehand cuboid must produce twelve semantic edges");
            Require(result.StrokesToRemove.Count == 8 &&
                    strokes.All(stroke => result.StrokesToRemove.Contains(stroke)),
                "All eight original strokes, including retraced composite edges, must retain provenance");

            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                StylusPoint[] after = strokes[strokeIndex].StylusPoints.Cast<StylusPoint>().ToArray();
                Require(after.Length == originalPoints[strokeIndex].Length,
                    "Recognition changed the original point count of stroke " + strokeIndex);
                for (int pointIndex = 0; pointIndex < after.Length; pointIndex++)
                {
                    var before = originalPoints[strokeIndex][pointIndex];
                    Require(after[pointIndex].X == before.Item1 &&
                            after[pointIndex].Y == before.Item2 &&
                            after[pointIndex].PressureFactor == before.Item3,
                        "Recognition modified original raw stylus data at stroke " + strokeIndex +
                        ", point " + pointIndex);
                }
            }
        }


        private static void RecognizesReportedFifteenStrokeCuboidWithHiddenEdges()
        {
            string fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestData",
                "HandDrawnGeometry",
                "cuboid-user-hidden-edges-15-strokes.xml");
            Require(File.Exists(fixturePath),
                "The reported 15-stroke cuboid fixture was not copied to the test output");

            XDocument document = XDocument.Load(fixturePath);
            XElement root = document.Root;
            Require(root != null && (string)root.Attribute("StrokeCount") == "15",
                "The reported hidden-edge cuboid fixture must contain fifteen source strokes");

            var strokes = new StrokeCollection();
            foreach (XElement strokeElement in root.Elements("Stroke"))
            {
                var points = new StylusPointCollection();
                XElement pointsElement = strokeElement.Element("StylusPoints");
                Require(pointsElement != null, "A reported cuboid stroke is missing StylusPoints");
                foreach (XElement pointElement in pointsElement.Elements("StylusPoint"))
                {
                    points.Add(new StylusPoint(
                        (double)pointElement.Attribute("X"),
                        (double)pointElement.Attribute("Y"),
                        (float?)pointElement.Attribute("PressureFactor") ?? 0.5f));
                }

                Require(points.Count >= 2, "A reported cuboid source stroke has fewer than two points");
                strokes.Add(new Stroke(points));
            }

            Require(strokes.Count == 15, "The reported cuboid fixture parser lost source strokes");
            int rawPointCount = strokes.Sum(stroke => stroke.StylusPoints.Count);
            Require(rawPointCount == 595,
                "The reported cuboid fixture parser did not preserve all 595 raw stylus points");

            var originalPoints = strokes.Select(stroke =>
                stroke.StylusPoints.Cast<StylusPoint>()
                    .Select(point => Tuple.Create(point.X, point.Y, point.PressureFactor))
                    .ToArray()).ToArray();
            Stroke active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid ||
                result.Segments.Count != 12 || result.StrokesToRemove.Count != 15)
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
                Console.WriteLine("reported15.resultSources=[" +
                    string.Join(",", result.StrokesToRemove.Select(stroke => strokes.IndexOf(stroke))) + "]");
            }

            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The reported cuboid with three occluded edges was not recognized");
            Require(result.Segments.Count == 12,
                "The reported cuboid must retain all twelve edges, including its three hidden edges");
            int hiddenEdgeCount = result.Segments.Count(segment =>
                segment.Visibility == InkGeometryEdgeVisibility.Hidden &&
                segment.LineStyle == InkGeometryLineStyle.Dashed);
            if (hiddenEdgeCount != 3)
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
            Require(hiddenEdgeCount == 3,
                "The three edges meeting at the occluded corner must be rendered as hidden dashed edges");
            var hiddenEdges = result.Segments
                .Where(segment => segment.Visibility == InkGeometryEdgeVisibility.Hidden)
                .ToArray();
            bool hiddenEdgesShareVertex = hiddenEdges.Length == 3 &&
                hiddenEdges.SelectMany(segment => new[] { segment.Start, segment.End })
                    .Any(point => hiddenEdges.All(segment =>
                        (segment.Start - point).Length <= 2.0 ||
                        (segment.End - point).Length <= 2.0));
            Require(hiddenEdgesShareVertex,
                "The three dashed hidden edges must meet at the same occluded corner");
            Require(result.Segments.Count(segment =>
                    segment.Visibility == InkGeometryEdgeVisibility.Visible &&
                    segment.LineStyle == InkGeometryLineStyle.Solid) == 9,
                "The nine visible cuboid edges must remain continuous solid lines");
            Require(result.StrokesToRemove.Count == 15 &&
                    strokes.All(stroke => result.StrokesToRemove.Contains(stroke)),
                "All fifteen source strokes must retain provenance when the cuboid is corrected");

            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                StylusPoint[] after = strokes[strokeIndex].StylusPoints.Cast<StylusPoint>().ToArray();
                Require(after.Length == originalPoints[strokeIndex].Length,
                    "Recognition changed raw point count in reported cuboid stroke " + strokeIndex);
                for (int pointIndex = 0; pointIndex < after.Length; pointIndex++)
                {
                    var before = originalPoints[strokeIndex][pointIndex];
                    Require(after[pointIndex].X == before.Item1 &&
                            after[pointIndex].Y == before.Item2 &&
                            after[pointIndex].PressureFactor == before.Item3,
                        "Recognition modified raw stylus data in reported cuboid stroke " +
                        strokeIndex + ", point " + pointIndex);
                }
            }
        }

        private static void RecognizesOriginalTwentyStrokeUserCuboid()
        {
            string fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestData",
                "HandDrawnGeometry",
                "cuboid-user-20-strokes.xml");
            Require(File.Exists(fixturePath),
                "The original 20-stroke user cuboid fixture was not copied to the test output");

            XDocument document = XDocument.Load(fixturePath);
            XElement root = document.Root;
            Require(root != null && (string)root.Attribute("StrokeCount") == "20",
                "The original user cuboid fixture must contain twenty source strokes");

            var strokes = new StrokeCollection();
            foreach (XElement strokeElement in root.Elements("Stroke"))
            {
                var points = new StylusPointCollection();
                XElement pointsElement = strokeElement.Element("StylusPoints");
                Require(pointsElement != null, "A user stroke is missing its StylusPoints element");
                foreach (XElement pointElement in pointsElement.Elements("StylusPoint"))
                {
                    points.Add(new StylusPoint(
                        (double)pointElement.Attribute("X"),
                        (double)pointElement.Attribute("Y"),
                        (float?)pointElement.Attribute("PressureFactor") ?? 0.5f));
                }

                Require(points.Count >= 2, "A user stroke contains fewer than two raw points");
                strokes.Add(new Stroke(points));
            }

            Require(strokes.Count == 20, "The parser did not preserve all twenty original strokes");
            int originalPointCount = strokes.Sum(stroke => stroke.StylusPoints.Count);
            Require(originalPointCount == 970,
                "The fixture parser did not preserve all 970 original stylus points");

            var originalPoints = strokes.Select(stroke =>
                stroke.StylusPoints.Cast<StylusPoint>()
                    .Select(point => Tuple.Create(point.X, point.Y, point.PressureFactor))
                    .ToArray()).ToArray();

            Stroke active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid ||
                result.Segments.Count != 12 || result.StrokesToRemove.Count != 20)
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
                Console.WriteLine("original20.resultSources=[" +
                    string.Join(",", result.StrokesToRemove.Select(stroke => strokes.IndexOf(stroke))) + "]");
            }

            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The original 20-stroke real-world cuboid was not recognized");
            Require(result.Segments.Count == 12,
                "The original 20-stroke cuboid must resolve to twelve semantic edges");
            Require(result.StrokesToRemove.Count == 20 &&
                    strokes.All(stroke => result.StrokesToRemove.Contains(stroke)),
                "All twenty original strokes, including short edge fragments and retracing, must retain source association");

            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                StylusPoint[] after = strokes[strokeIndex].StylusPoints.Cast<StylusPoint>().ToArray();
                Require(after.Length == originalPoints[strokeIndex].Length,
                    "Recognition changed raw point count in original 20-stroke user stroke " + strokeIndex);
                for (int pointIndex = 0; pointIndex < after.Length; pointIndex++)
                {
                    var before = originalPoints[strokeIndex][pointIndex];
                    Require(after[pointIndex].X == before.Item1 &&
                            after[pointIndex].Y == before.Item2 &&
                            after[pointIndex].PressureFactor == before.Item3,
                        "Recognition modified original 20-stroke raw stylus data at stroke " +
                        strokeIndex + ", point " + pointIndex);
                }
            }
        }

        private static void RecognizesOriginalSixteenStrokeUserCuboid()
        {
            string fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestData",
                "HandDrawnGeometry",
                "cuboid-user-16-strokes.xml");
            Require(File.Exists(fixturePath),
                "The original 16-stroke user cuboid fixture was not copied to the test output");

            XDocument document = XDocument.Load(fixturePath);
            XElement root = document.Root;
            Require(root != null && (string)root.Attribute("StrokeCount") == "16",
                "The original user cuboid fixture must contain sixteen source strokes");

            var strokes = new StrokeCollection();
            foreach (XElement strokeElement in root.Elements("Stroke"))
            {
                var points = new StylusPointCollection();
                XElement pointsElement = strokeElement.Element("StylusPoints");
                Require(pointsElement != null, "A user stroke is missing its StylusPoints element");
                foreach (XElement pointElement in pointsElement.Elements("StylusPoint"))
                {
                    points.Add(new StylusPoint(
                        (double)pointElement.Attribute("X"),
                        (double)pointElement.Attribute("Y"),
                        (float?)pointElement.Attribute("PressureFactor") ?? 0.5f));
                }

                Require(points.Count >= 2, "A user stroke contains fewer than two raw points");
                strokes.Add(new Stroke(points));
            }

            Require(strokes.Count == 16, "The parser did not preserve all sixteen original strokes");
            var originalPoints = strokes.Select(stroke =>
                stroke.StylusPoints.Cast<StylusPoint>()
                    .Select(point => Tuple.Create(point.X, point.Y, point.PressureFactor))
                    .ToArray()).ToArray();

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid)
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, strokes[strokes.Count - 1]));
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The original 16-stroke user cuboid, including four retraced connector edges, was not recognized");
            Require(result.Segments.Count == 12,
                "The original user cuboid must resolve to twelve semantic edges");
            if (!strokes.All(stroke => result.StrokesToRemove.Contains(stroke)))
            {
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, strokes[strokes.Count - 1]));
                Console.WriteLine("original16.resultSources=[" + string.Join(",", result.StrokesToRemove.Select(stroke => strokes.IndexOf(stroke))) + "]");
            }
            Require(strokes.All(stroke => result.StrokesToRemove.Contains(stroke)),
                "Every original or retraced stroke contributing to the cuboid must retain source association");

            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                StylusPoint[] after = strokes[strokeIndex].StylusPoints.Cast<StylusPoint>().ToArray();
                Require(after.Length == originalPoints[strokeIndex].Length,
                    "Recognition changed raw point count in original user stroke " + strokeIndex);
                for (int pointIndex = 0; pointIndex < after.Length; pointIndex++)
                {
                    var before = originalPoints[strokeIndex][pointIndex];
                    Require(after[pointIndex].X == before.Item1 &&
                            after[pointIndex].Y == before.Item2 &&
                            after[pointIndex].PressureFactor == before.Item3,
                        "Recognition modified original user stylus data at stroke " +
                        strokeIndex + ", point " + pointIndex);
                }
            }
        }

        private static void RecognizesUserPerspectiveCuboidWithSixCompositeStrokes()
        {
            // Geometry transcribed from the newly reported screenshot: two strongly
            // skewed quadrilateral faces, with four connecting edges. Each face is
            // drawn as one continuous, naturally bowed pen stroke.
            Point[] upper =
            {
                new Point(160, 8), new Point(367, 26),
                new Point(263, 163), new Point(31, 162)
            };
            Point[] lower =
            {
                new Point(107, 245), new Point(367, 237),
                new Point(209, 360), new Point(0, 363)
            };

            var strokes = new StrokeCollection
            {
                CreateRoundedCornerPolyline(upper, radius: 13.0),
                CreateRoundedCornerPolyline(lower, radius: 13.0)
            };
            for (int i = 0; i < upper.Length; i++)
                strokes.Add(CreateWobblyStroke(upper[i], lower[i], 31 + i));

            var originalPoints = strokes.Select(stroke =>
                stroke.StylusPoints.Cast<StylusPoint>()
                    .Select(point => Tuple.Create(point.X, point.Y, point.PressureFactor))
                    .ToArray()).ToArray();

            Stroke active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess || result.SolidType != InkSolidGeometryType.Cuboid)
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "The reported strongly skewed six-stroke cuboid was not recognized");
            Require(result.Segments.Count == 12,
                "The reported cuboid must resolve to twelve semantic edges");
            Require(result.StrokesToRemove.Count == 6 &&
                    strokes.All(stroke => result.StrokesToRemove.Contains(stroke)),
                "All six composite source strokes must retain provenance");

            for (int strokeIndex = 0; strokeIndex < strokes.Count; strokeIndex++)
            {
                StylusPoint[] after = strokes[strokeIndex].StylusPoints.Cast<StylusPoint>().ToArray();
                Require(after.Length == originalPoints[strokeIndex].Length,
                    "Recognition changed raw point count in reported cuboid stroke " + strokeIndex);
                for (int pointIndex = 0; pointIndex < after.Length; pointIndex++)
                {
                    var before = originalPoints[strokeIndex][pointIndex];
                    Require(after[pointIndex].X == before.Item1 &&
                            after[pointIndex].Y == before.Item2 &&
                            after[pointIndex].PressureFactor == before.Item3,
                        "Recognition modified raw stylus data in reported cuboid stroke " +
                        strokeIndex + ", point " + pointIndex);
                }
            }
        }

        private static void RecognizesRoundedCornerCuboidGesture()
        {
            var strokes = CreateCuboidWithoutFrontFace();
            var roundedPerimeter = CreateRoundedCornerPolyline(Front, radius: 14.0);
            strokes.Insert(0, roundedPerimeter);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, roundedPerimeter);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A cuboid face traced with visibly rounded vertex transitions was not recognized");
            Require(result.Segments.Count == 12,
                "Rounded corner transitions must resolve to four semantic perimeter edges");
            Require(result.StrokesToRemove.Contains(roundedPerimeter),
                "The rounded multi-edge gesture must retain its source-stroke association");
        }

        private static Stroke CreateRoundedCornerPolyline(IList<Point> vertices, double radius)
        {
            var points = new List<Point>();
            for (int i = 0; i < vertices.Count; i++)
            {
                Point previous = vertices[(i - 1 + vertices.Count) % vertices.Count];
                Point current = vertices[i];
                Point next = vertices[(i + 1) % vertices.Count];

                double incomingLength = (previous - current).Length;
                double outgoingLength = (next - current).Length;
                double incomingRatio = Math.Min(0.35, radius / Math.Max(1.0, incomingLength));
                double outgoingRatio = Math.Min(0.35, radius / Math.Max(1.0, outgoingLength));
                Point incoming = current + (previous - current) * incomingRatio;
                Point outgoing = current + (next - current) * outgoingRatio;

                if (i == 0)
                    points.Add(incoming);

                // Quadratic Bezier arc: the original vertex is the control point.
                // The incoming/outgoing tangent segments stay straight, creating a
                // genuine rounded transition rather than merely bowing each edge.
                const int arcSamples = 8;
                for (int sample = 1; sample <= arcSamples; sample++)
                {
                    double t = sample / (double)arcSamples;
                    double inverse = 1.0 - t;
                    Point point = new Point(
                        inverse * inverse * incoming.X +
                        2.0 * inverse * t * current.X +
                        t * t * outgoing.X,
                        inverse * inverse * incoming.Y +
                        2.0 * inverse * t * current.Y +
                        t * t * outgoing.Y);
                    points.Add(point);
                }

                Point nextVertex = vertices[(i + 1) % vertices.Count];
                double nextIncomingRatio = Math.Min(
                    0.35, radius / Math.Max(1.0, (current - nextVertex).Length));
                Point nextIncoming = nextVertex + (current - nextVertex) * nextIncomingRatio;
                points.Add(nextIncoming);
            }

            return Polyline(points);
        }

        private static void RecognizesRepeatedTracingWithMatchingStyle()
        {
            var strokes = CreateCuboid();
            var duplicate = Line(Front[0], Front[1]);
            strokes.Add(duplicate);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, duplicate);
            Require(result.IsSuccess && result.SolidType == InkSolidGeometryType.Cuboid,
                "A matching-style repeated edge trace should not invalidate the solid");
            Require(result.StrokesToRemove.Contains(duplicate),
                "The repeated source trace must be removed with the rest of its semantic edge");
        }

        private static void RecognizesNaturalPerspectiveCuboid()
        {
            Point[] front =
            {
                new Point(90, 130), new Point(230, 100),
                new Point(250, 225), new Point(110, 255)
            };
            Point[] back = front.Select(point => new Point(point.X + 78, point.Y - 72)).ToArray();
            var edges = new List<Tuple<Point, Point>>();
            for (int i = 0; i < 4; i++)
            {
                edges.Add(Tuple.Create(front[i], front[(i + 1) % 4]));
                edges.Add(Tuple.Create(back[i], back[(i + 1) % 4]));
                edges.Add(Tuple.Create(front[i], back[i]));
            }

            AssertNaturalizedSolid(edges, InkSolidGeometryType.Cuboid, 12,
                "A naturally bowed cuboid in a strongly oblique perspective was not recognized");
        }

        private static void RecognizesNaturalPerspectiveSquarePyramid()
        {
            Point[] basePoints =
            {
                new Point(95, 160), new Point(220, 125),
                new Point(255, 225), new Point(125, 260)
            };
            Point apex = new Point(175, 45);
            var edges = new List<Tuple<Point, Point>>();
            for (int i = 0; i < 4; i++)
            {
                edges.Add(Tuple.Create(basePoints[i], basePoints[(i + 1) % 4]));
                edges.Add(Tuple.Create(apex, basePoints[i]));
            }

            AssertNaturalizedSolid(edges, InkSolidGeometryType.SquarePyramid, 8,
                "A naturally bowed square pyramid with an oblique base was not recognized");
        }

        private static void RecognizesNaturalPerspectiveTriangularPrism()
        {
            Point[] first =
            {
                new Point(90, 150), new Point(205, 105), new Point(155, 245)
            };
            Point[] second =
            {
                new Point(180, 95), new Point(295, 70), new Point(245, 195)
            };
            var edges = new List<Tuple<Point, Point>>();
            for (int i = 0; i < 3; i++)
            {
                edges.Add(Tuple.Create(first[i], first[(i + 1) % 3]));
                edges.Add(Tuple.Create(second[i], second[(i + 1) % 3]));
                edges.Add(Tuple.Create(first[i], second[i]));
            }

            AssertNaturalizedSolid(edges, InkSolidGeometryType.TriangularPrism, 9,
                "A naturally bowed triangular prism with non-uniform projected faces was not recognized");
        }

        private static void RecognizesNaturalPerspectiveTetrahedron()
        {
            Point[] vertices =
            {
                new Point(90, 210), new Point(235, 185),
                new Point(170, 65), new Point(195, 275)
            };
            var edges = new List<Tuple<Point, Point>>();
            for (int i = 0; i < vertices.Length; i++)
            for (int j = i + 1; j < vertices.Length; j++)
                edges.Add(Tuple.Create(vertices[i], vertices[j]));

            AssertNaturalizedSolid(edges, InkSolidGeometryType.Tetrahedron, 6,
                "A naturally bowed tetrahedron with an asymmetric projection was not recognized");
        }

        private static void AssertNaturalizedSolid(
            IList<Tuple<Point, Point>> edges,
            InkSolidGeometryType expectedType,
            int expectedEdgeCount,
            string failureMessage)
        {
            var strokes = new StrokeCollection();
            for (int i = 0; i < edges.Count; i++)
                strokes.Add(CreateRoundedWobblyStroke(edges[i].Item1, edges[i].Item2, i));

            Stroke active = strokes[strokes.Count - 1];
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, active);
            if (!result.IsSuccess || result.SolidType != expectedType)
                Console.WriteLine(InkGeometrySemanticRecognizer.GetDiagnosticReport(strokes, active));
            Require(result.IsSuccess && result.SolidType == expectedType, failureMessage);
            Require(result.Segments.Count == expectedEdgeCount,
                "Natural perspective fixture produced an unexpected semantic edge count: " + expectedType);
            Require(result.StrokesToRemove.Count == expectedEdgeCount,
                "Natural perspective fixture lost source-stroke provenance: " + expectedType);
        }

        private static Stroke CreateRoundedWobblyStroke(Point start, Point end, int seed)
        {
            const int sampleCount = 25;
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            double normalX = -dy / length;
            double normalY = dx / length;
            double phase = seed * 0.67;
            var points = new StylusPointCollection();

            for (int i = 0; i < sampleCount; i++)
            {
                double t = i / (double)(sampleCount - 1);
                double envelope = Math.Sin(Math.PI * t);
                // Smooth, low-amplitude curvature plus a small asymmetric tremor.
                // The envelope rounds the visible transition into each shared vertex
                // without changing the source endpoints or the solid's graph topology.
                double bow = 5.5 * Math.Sin(Math.PI * t) +
                             1.8 * Math.Sin(4.0 * Math.PI * t + phase) * envelope;
                double x = start.X + dx * t + normalX * bow;
                double y = start.Y + dy * t + normalY * bow;
                points.Add(new StylusPoint(x, y, 0.5f));
            }

            return new Stroke(points);
        }

        private static void RejectsAnInternalCrossingDiagonal()
        {
            var strokes = CreateCuboid();
            // The diagonal crosses the front face and connects two existing
            // semantic vertices. It must not be silently discarded as an
            // unrelated dangling construction stroke.
            var crossing = Line(Front[0], Front[2]);
            strokes.Add(crossing);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, crossing);
            Require(!result.IsSuccess,
                "An internal face diagonal must prevent automatic replacement of an ambiguous wireframe");
        }

        private static void RejectsSplitEdgeWithConflictingStyles()
        {
            var strokes = CreateCuboidWithoutEdge(Front[0], Front[1]);
            Point midpoint = new Point((Front[0].X + Front[1].X) / 2, (Front[0].Y + Front[1].Y) / 2);
            var firstHalf = Line(Front[0], midpoint);
            var secondHalf = Line(midpoint, Front[1]);
            secondHalf.DrawingAttributes = secondHalf.DrawingAttributes.Clone();
            secondHalf.DrawingAttributes.Color = Colors.Red;
            strokes.Insert(0, firstHalf);
            strokes.Insert(1, secondHalf);

            var result = InkGeometrySemanticRecognizer.Recognize(strokes, secondHalf);
            Require(!result.IsSuccess,
                "Conflicting source styles must not be silently flattened into one generated edge");
        }

        private static void RejectsAnUnfinishedHandDrawnSolid()
        {
            var strokes = CreateCuboid();
            strokes.RemoveAt(strokes.Count - 1);
            var result = InkGeometrySemanticRecognizer.Recognize(strokes, strokes[strokes.Count - 1]);
            Require(!result.IsSuccess,
                "An unfinished 11-edge sketch must remain untouched rather than being completed implicitly");
        }

        private static StrokeCollection CreateCuboid()
        {
            var strokes = new StrokeCollection();
            AddLoop(strokes, Front);
            AddLoop(strokes, Back);
            for (int i = 0; i < 4; i++)
                strokes.Add(Line(Front[i], Back[i]));
            return strokes;
        }

        private static StrokeCollection CreateCuboidWithoutFrontFace()
        {
            var strokes = new StrokeCollection();
            AddLoop(strokes, Back);
            for (int i = 0; i < 4; i++)
                strokes.Add(Line(Front[i], Back[i]));
            return strokes;
        }

        private static StrokeCollection CreateCuboidWithoutEdge(Point omittedStart, Point omittedEnd)
        {
            var strokes = new StrokeCollection();
            AddLoopExcept(strokes, Front, omittedStart, omittedEnd);
            AddLoop(strokes, Back);
            for (int i = 0; i < 4; i++)
                strokes.Add(Line(Front[i], Back[i]));
            return strokes;
        }

        private static void AddLoop(StrokeCollection strokes, Point[] points)
        {
            for (int i = 0; i < points.Length; i++)
                strokes.Add(Line(points[i], points[(i + 1) % points.Length]));
        }

        private static void AddLoopExcept(StrokeCollection strokes, Point[] points, Point omittedStart, Point omittedEnd)
        {
            for (int i = 0; i < points.Length; i++)
            {
                Point start = points[i];
                Point end = points[(i + 1) % points.Length];
                if ((start == omittedStart && end == omittedEnd) ||
                    (start == omittedEnd && end == omittedStart))
                    continue;
                strokes.Add(Line(start, end));
            }
        }

        private static Stroke CreateWobblyStroke(Point start, Point end, int seed)
        {
            const int sampleCount = 41;
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            double tangentX = dx / length;
            double tangentY = dy / length;
            double normalX = -tangentY;
            double normalY = tangentX;
            double phase = seed * 0.71;
            double startOffsetX = (((seed * 3) % 5) - 2) * 2.2;
            double startOffsetY = (((seed * 7 + 1) % 5) - 2) * 2.2;
            double endOffsetX = (((seed * 11 + 2) % 5) - 2) * 2.2;
            double endOffsetY = (((seed * 13 + 3) % 5) - 2) * 2.2;
            var points = new StylusPointCollection();

            for (int i = 0; i < sampleCount; i++)
            {
                double t = i / (double)(sampleCount - 1);
                double envelope = Math.Sin(Math.PI * t);
                double normalOffset =
                    12.0 * Math.Sin(Math.PI * t) +
                    2.2 * Math.Sin(6.0 * Math.PI * t + phase) * envelope;
                double tangentOffset = 1.8 * Math.Sin(3.0 * Math.PI * t + phase) * envelope;
                double x = start.X + dx * t +
                           normalX * normalOffset + tangentX * tangentOffset +
                           startOffsetX * (1.0 - t) + endOffsetX * t;
                double y = start.Y + dy * t +
                           normalY * normalOffset + tangentY * tangentOffset +
                           startOffsetY * (1.0 - t) + endOffsetY * t;
                points.Add(new StylusPoint(x, y, 0.5f));
            }

            return new Stroke(points);
        }

        private static Stroke CreateRoughClosedPolyline(IList<Point> vertices, int seed)
        {
            const int samplesPerEdge = 12;
            var points = new StylusPointCollection();
            for (int edgeIndex = 0; edgeIndex < vertices.Count; edgeIndex++)
            {
                Point start = vertices[edgeIndex];
                Point end = vertices[(edgeIndex + 1) % vertices.Count];
                double dx = end.X - start.X;
                double dy = end.Y - start.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                // A closed contour can contain an intentional repeated seam point.
                // Do not normalize a zero-length edge: that produces NaN coordinates
                // and fails before the recognizer is exercised.
                if (length <= 1e-6)
                    continue;

                double normalX = -dy / length;
                double normalY = dx / length;
                double phase = seed * 0.53 + edgeIndex * 0.91;

                for (int sample = 0; sample < samplesPerEdge; sample++)
                {
                    double t = sample / (double)samplesPerEdge;
                    double envelope = Math.Sin(Math.PI * t);
                    double wobble = 4.5 * Math.Sin(2.0 * Math.PI * t + phase) * envelope +
                                    1.5 * Math.Sin(6.0 * Math.PI * t + phase) * envelope;
                    points.Add(new StylusPoint(
                        start.X + dx * t + normalX * wobble,
                        start.Y + dy * t + normalY * wobble,
                        0.5f));
                }
            }

            Point closure = vertices[0];
            points.Add(new StylusPoint(closure.X, closure.Y, 0.5f));
            return new Stroke(points);
        }

        private static Stroke Line(Point start, Point end)
        {
            return new Stroke(new StylusPointCollection
            {
                new StylusPoint(start.X, start.Y, 0.5f),
                new StylusPoint(end.X, end.Y, 0.5f)
            });
        }

        private static Stroke Polyline(IEnumerable<Point> points)
        {
            var stylusPoints = new StylusPointCollection();
            foreach (Point point in points)
                stylusPoints.Add(new StylusPoint(point.X, point.Y, 0.5f));
            return new Stroke(stylusPoints);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}