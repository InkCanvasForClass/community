using System;
using System.Collections.Generic;
using System.Linq;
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
                RecognizesOneEdgeSplitAcrossMultipleStrokes,
                RecognizesNearMissPenLiftedEdge,
                RecognizesUnsnappedEndpoints,
                RecognizesSmallFreehandWobble,
                RecognizesRepeatedTracingWithMatchingStyle,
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
