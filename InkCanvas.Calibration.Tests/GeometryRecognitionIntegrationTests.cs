using System;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Windows.Threading;
using GeometryRecognition.Wpf;
using Ink_Canvas.Helpers;

namespace InkCanvas.Calibration.Tests
{
    internal static class GeometryRecognitionIntegrationTests
    {
        public static void RunAll()
        {
            WpfAdapterKeepsOriginalStrokeMapping();
            GeometryRecognitionShapeKindsAreAdvertised();
            GeometryRecognitionReplacesTwoDimensionalSquare();
            GeometryRecognitionNormalizesSplitEdgeSquare();
            GeometryRecognitionClosesNearMissMultiStrokeSquare();
            GeometryRecognitionDoesNotJoinNearbyParallelShapes();
            GeometryRecognitionSelectsTheCandidateContainingTheActiveStroke();
            GeometryRecognitionRecognizesTwoDimensionalTriangle();
            GeometryRecognitionRecognizesThreeDimensionalCuboid();
        }

        private static void WpfAdapterKeepsOriginalStrokeMapping()
        {
            var strokes = CreateSquare();
            var snapshot = WpfInkStrokeAdapter.Capture(strokes);
            Require(snapshot.Strokes.Count == strokes.Count,
                "WPF adapter must capture every source stroke");

            for (int i = 0; i < strokes.Count; i++)
            {
                Require(snapshot.TryResolveSourceStroke(snapshot.Strokes[i].Id, out var mapped),
                    "WPF source stroke ID must resolve");
                Require(ReferenceEquals(strokes[i], mapped),
                    "WPF source mapping must retain the exact original Stroke instance");
            }
        }

        private static void GeometryRecognitionShapeKindsAreAdvertised()
        {
            string[] shapeNames =
            {
                "Line", "Arrow", "Circle", "Ellipse", "Arc", "Triangle",
                "Quadrilateral", "Rectangle", "Square", "Parallelogram",
                "Diamond", "Trapezoid", "Polygon"
            };

            foreach (string shapeName in shapeNames)
                Require(InkRecognitionManager.Instance.IsValidShapeType(shapeName),
                    $"The plugin shape contract must accept GeometryRecognition output '{shapeName}'");
        }

        private static void GeometryRecognitionReplacesTwoDimensionalSquare()
        {
            var strokes = CreateSquare();
            var owningDispatcher = Dispatcher.CurrentDispatcher;
            var activeStroke = strokes[strokes.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, activeStroke));
            Require(result.IsSuccess, "GeometryRecognition must recognize a four-stroke 2D square");
            Require(result.ShapeName == "Square" || result.ShapeName == "Rectangle" ||
                    result.ShapeName == "Quadrilateral",
                "The 2D square must map to a supported WPF shape name");
            Require(result.StrokesToRemove.Count == 4,
                "The composite square must retain provenance for all four source strokes");
            Require(result.StrokesToRemove.Contains(activeStroke),
                "A composite 2D candidate must retain the just-completed source stroke");
            Require(owningDispatcher.CheckAccess(),
                "The async test must resume on the Dispatcher that owns its source strokes");
            Require(result.HotPoints.IsFrozen,
                "WPF hot points must be immutable so continuations can inspect them across threads");
            Require(result.HotPoints.Count == 4,
                "A quadrilateral candidate must expose exactly four normalized corner points");
            int workerThreadHotPointCount = Task.Run(() => result.HotPoints.Count).GetAwaiter().GetResult();
            Require(workerThreadHotPointCount == 4,
                "HotPoints.Count must remain safe when an async consumer resumes on a worker thread");
        }

        private static void GeometryRecognitionNormalizesSplitEdgeSquare()
        {
            var strokes = CreateSplitSquare();
            var activeStroke = strokes[strokes.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, activeStroke));

            Require(result.IsSuccess, "GeometryRecognition must recognize a square made from eight independent edge segments");
            Require(result.ShapeName == "Square" || result.ShapeName == "Rectangle" ||
                    result.ShapeName == "Quadrilateral",
                "A split-edge polygon must map to the supported quadrilateral correction contract");
            Require(result.HotPoints.Count == 4,
                "Collinear graph vertices along split sides must collapse to four semantic corners");
            Require(result.StrokesToRemove.Count == 8,
                "The composite square must preserve all eight original source strokes");
            Require(result.StrokesToRemove.Contains(activeStroke),
                "The split-edge candidate must include the active source stroke");
        }

        private static void GeometryRecognitionClosesNearMissMultiStrokeSquare()
        {
            var strokes = CreateGappedSquare();
            var activeStroke = strokes[strokes.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, activeStroke));

            Require(result.IsSuccess,
                "GeometryRecognition must bridge small, unambiguous endpoint gaps in a composite square");
            Require(result.HotPoints.Count == 4,
                "A near-miss composite square must expose four semantic corners");
            Require(result.StrokesToRemove.Count == 4,
                "The corrected near-miss square must preserve all four original source strokes");
            Require(result.StrokesToRemove.Contains(activeStroke),
                "The near-miss contour must retain the active source stroke");
        }

        private static void GeometryRecognitionDoesNotJoinNearbyParallelShapes()
        {
            var strokes = CreateSquare();
            var nearbySquare = CreateSquare(0, 132);
            foreach (var stroke in nearbySquare)
                strokes.Add(stroke);

            var activeStroke = nearbySquare[nearbySquare.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, activeStroke));

            Require(result.IsSuccess,
                "A lower square must remain recognizable beside a nearby parallel square");
            Require(result.StrokesToRemove.Count == 4,
                "Near-parallel endpoints from separate diagrams must not be welded into one contour");
            Require(result.StrokesToRemove.Contains(activeStroke),
                "The selected lower-square candidate must include the active stroke");
            Require(result.Centroid.Y > 220,
                "The active lower square must be selected instead of the upper square");
        }

        private static void GeometryRecognitionSelectsTheCandidateContainingTheActiveStroke()
        {
            var strokes = CreateSquare();
            var currentSquare = CreateSquare(360, 0);
            foreach (var stroke in currentSquare)
                strokes.Add(stroke);

            var activeStroke = currentSquare[currentSquare.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, activeStroke));

            Require(result.IsSuccess, "GeometryRecognition must find a square in a mixed context");
            Require(result.StrokesToRemove.Count == 4,
                "The selected candidate must not consume an unrelated older square");
            Require(result.StrokesToRemove.Contains(activeStroke),
                "The selected candidate must include the current stroke");
            Require(result.Centroid.X > 360,
                "The active-stroke candidate must be selected instead of the older shape");
        }

        private static void GeometryRecognitionRecognizesTwoDimensionalTriangle()
        {
            var strokes = new StrokeCollection();
            Point a = new Point(40, 35);
            Point b = new Point(205, 52);
            Point c = new Point(112, 190);
            strokes.Add(Line(a, b));
            strokes.Add(Line(b, c));
            strokes.Add(Line(c, a));

            var dispatcher = Dispatcher.CurrentDispatcher;
            var activeStroke = strokes[strokes.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize2DAsync(
                strokes, dispatcher, activeStroke));

            Require(result.IsSuccess, "GeometryRecognition must recognize a triangle drawn with three independent WPF strokes");
            Require(result.ShapeName == "Triangle", "The WPF adapter must map specialized triangle classes to the shared Triangle shape contract");
            Require(result.HotPoints.Count == 3, "A triangle correction must expose exactly three semantic corners");
            Require(result.StrokesToRemove.Count == 3, "The triangle candidate must preserve all three original source strokes");
            Require(result.StrokesToRemove.Contains(activeStroke), "The selected triangle candidate must include the active stroke");
            Require(result.HotPoints.IsFrozen, "Triangle hot points must be frozen before returning from asynchronous recognition");
        }

        private static void GeometryRecognitionRecognizesThreeDimensionalCuboid()
        {
            var strokes = CreateCuboid();
            var active = strokes[strokes.Count - 1];
            var result = WaitWithDispatcher(GeometryRecognitionWpfBackend.Recognize3DAsync(
                strokes, active, true, true, true, true));

            Require(result.IsSuccess, "GeometryRecognition must recognize a WPF cuboid wireframe");
            Require(result.SolidType == InkSolidGeometryType.Cuboid ||
                    result.SolidType == InkSolidGeometryType.Cube,
                "The 3D sample must be classified as a cuboid/cube");
            Require(result.Segments.Count == 12,
                "A cuboid must return twelve semantic edges");
            Require(result.StrokesToRemove.Count == 12,
                "All twelve WPF source strokes must be mapped for safe replacement");
        }

        private static T WaitWithDispatcher<T>(Task<T> task)
        {
            if (task.IsCompleted)
                return task.GetAwaiter().GetResult();

            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            task.ContinueWith(
                _ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
                TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return task.GetAwaiter().GetResult();
        }

        private static StrokeCollection CreateSquare(double offsetX = 0, double offsetY = 0)
        {
            var result = new StrokeCollection();
            Point[] corners =
            {
                new Point(100 + offsetX, 100 + offsetY),
                new Point(220 + offsetX, 100 + offsetY),
                new Point(220 + offsetX, 220 + offsetY),
                new Point(100 + offsetX, 220 + offsetY)
            };
            for (int i = 0; i < corners.Length; i++)
                result.Add(Line(corners[i], corners[(i + 1) % corners.Length]));
            return result;
        }

        private static StrokeCollection CreateSplitSquare()
        {
            var result = new StrokeCollection();
            Point[] corners =
            {
                new Point(100, 100),
                new Point(220, 100),
                new Point(220, 220),
                new Point(100, 220)
            };

            for (int i = 0; i < corners.Length; i++)
            {
                Point start = corners[i];
                Point end = corners[(i + 1) % corners.Length];
                Point midpoint = new Point((start.X + end.X) / 2.0, (start.Y + end.Y) / 2.0);
                result.Add(Line(start, midpoint));
                result.Add(Line(midpoint, end));
            }

            return result;
        }

        private static StrokeCollection CreateGappedSquare()
        {
            var result = new StrokeCollection();
            Point[] corners =
            {
                new Point(100, 100),
                new Point(220, 100),
                new Point(220, 220),
                new Point(100, 220)
            };

            // Leave a small diagonal gap at each corner, as happens when users lift
            // the pen slightly before the next side. The recognition adapter may join
            // only reciprocal, unambiguous endpoints in its immutable input snapshot.
            const double insetRatio = 0.12;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector edge = corners[(i + 1) % corners.Length] - corners[i];
                Point start = corners[i] + edge * insetRatio;
                Point end = corners[(i + 1) % corners.Length] - edge * insetRatio;
                result.Add(Line(start, end));
            }

            return result;
        }

        private static StrokeCollection CreateCuboid()
        {
            var result = new StrokeCollection();
            Point[] front =
            {
                new Point(100, 100), new Point(220, 100),
                new Point(220, 220), new Point(100, 220)
            };
            Vector offset = new Vector(55, -35);
            var back = new Point[4];
            for (int i = 0; i < 4; i++)
                back[i] = front[i] + offset;

            for (int i = 0; i < 4; i++)
            {
                result.Add(Line(front[i], front[(i + 1) % 4]));
                result.Add(Line(back[i], back[(i + 1) % 4]));
                result.Add(Line(front[i], back[i]));
            }
            return result;
        }

        private static Stroke Line(Point start, Point end)
        {
            return new Stroke(new StylusPointCollection
            {
                new StylusPoint(start.X, start.Y, 0.5f),
                new StylusPoint(end.X, end.Y, 0.5f)
            });
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
