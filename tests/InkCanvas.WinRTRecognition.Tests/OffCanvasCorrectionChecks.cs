using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;

namespace InkCanvas.WinRTRecognition.Tests
{
    internal static class OffCanvasCorrectionChecks
    {
        public const int DefaultIterations = 200;
        private const int Width = 640;
        private const int Height = 480;
        private const int MaxOutputPoints = 32_768;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        public static async Task ShapesAsync(int iterations)
        {
            var settings = SettingsManager.Settings;
            settings.Canvas.EnableInkFade = false;
            settings.Canvas.IsEnableAnnotationDotHint = false;
            settings.Canvas.AutoStraightenLine = false;
            settings.Canvas.DisablePressure = true;
            settings.Canvas.FitToCurve = false;
            settings.Canvas.UseAdvancedBezierSmoothing = false;
            settings.InkToShape.IsInkToShapeEnabled = true;
            settings.InkToShape.IsInkToShapeRounded = true;
            settings.InkToShape.IsInkToShapeRectangle = true;
            settings.InkToShape.EnableWinRtHandwritingStrokeBeautify = false;
            settings.InkToShape.ShapeRecognitionEngine = (int)ShapeRecognitionEngineMode.WinRT;

            var negativeCircle = Move(RecognitionSamples.Circle(), 2, -174, -174);
            var guardTemplate = Rectangle(4, 0, 0);
            var guardCase = new Scenario("same rectangle over 8x viewport width", guardTemplate, true, false, 64, 48);
            var distantRectangle = new StrokeCollection
            {
                new Stroke(new StylusPointCollection { new StylusPoint(80, 80) }),
                Rectangle(2, 4_096, 4_096)[0]
            };
            var cases = new[]
            {
                new Scenario("in-bounds control", Move(RecognitionSamples.Circle(), 2, 20, 25), false, true),
                new Scenario("circle crosses left/top", negativeCircle, true, null),
                new Scenario("rectangle crosses right/bottom", Rectangle(2, 520, 398), true, true),
                new Scenario("rectangle fully off-canvas", Rectangle(2, 4_096, 4_096), true, true),
                new Scenario("rectangle at a distant origin", Rectangle(2, 1_000_000, -1_000_000), true, null),
                new Scenario("rectangle crosses standard viewport", guardTemplate, true, true),
                guardCase,
                new Scenario("rectangle with massive extent", Rectangle(512, -40_000, -30_000), true, false,
                    MaxCorrectionPeakGrowthMiB: 64),
                new Scenario("rectangle distant from earlier ink", distantRectangle, true, true, KeepLeadingStrokes: 1)
            };

            // Use the same recognized ink in both viewports to separate the size guard from recognition failure.
            var recognition = await RecognitionChecks.RecognizeShapeAsync(guardTemplate);
            RecognitionChecks.Require(recognition.IsSuccess && recognition.ShapeWidth > guardCase.CanvasWidth * 8 &&
                recognition.ShapeWidth <= Width * 8 && recognition.ShapeHeight <= Height * 8,
                $"The viewport guard fixture was not recognized at the expected size: '{recognition.ShapeName}', " +
                $"{recognition.ShapeWidth:F0} x {recognition.ShapeHeight:F0} DIP.");
            Console.WriteLine($"  Viewport guard fixture: WinRT recognized {recognition.ShapeName}, {recognition.ShapeWidth:F0} DIP wide for a {guardCase.CanvasWidth}-DIP canvas.");

            var negativeRecognition = await RecognitionChecks.RecognizeShapeAsync(negativeCircle);
            Console.WriteLine($"  Negative-coordinate fixture: {negativeCircle.GetBounds().Width:F0} DIP of ink -> " +
                (negativeRecognition.IsSuccess
                    ? $"{negativeRecognition.ShapeName}, {negativeRecognition.ShapeWidth:F0} x {negativeRecognition.ShapeHeight:F0} DIP"
                    : "no shape"));

            await RunAsync(cases, iterations, correctShapes: true);
        }

        public static Task HandwritingAsync(int iterations)
        {
            var cases = new[]
            {
                new Scenario("in-bounds control", RecognitionSamples.DigitInk("123"), false, true),
                new Scenario("writing crosses left/top", RecognitionSamples.DigitInk("123", offsetX: -40, offsetY: -25), true, true),
                new Scenario("writing crosses right/bottom", RecognitionSamples.DigitInk("123", offsetX: 610, offsetY: 455), true, true),
                new Scenario("writing fully off-canvas", RecognitionSamples.DigitInk("123", offsetX: 4_096, offsetY: -4_096), true, true),
                new Scenario("writing at a distant origin", RecognitionSamples.DigitInk("123", offsetX: 1_000_000, offsetY: -1_000_000), true, null),
                new Scenario("writing with massive extent", RecognitionSamples.DigitInk("123", scale: 10_000, offsetX: -40_000, offsetY: -90_000), true, null)
            };
            return RunAsync(cases, iterations, correctShapes: false);
        }

        private static async Task RunAsync(Scenario[] cases, int iterations, bool correctShapes)
        {
            using var target = new CorrectionSurface(correctShapes);
            using (var process = Process.GetCurrentProcess())
            {
                foreach (var scenario in cases)
                    await target.CheckAsync(scenario, process);
            }

            var repeated = cases.Where(scenario => scenario.Outside).ToArray();
            string label = correctShapes ? "off-canvas shape correction" : "off-canvas handwriting correction";
            await RecognitionStress.MeasureAsync(label, iterations,
                round => target.CheckAsync(repeated[round % repeated.Length]), $"{iterations} {label} rounds");
        }

        private static StrokeCollection Rectangle(double scale, double x, double y) =>
            Move(RecognitionSamples.Rectangle(), scale, x, y);

        private static StrokeCollection Move(StrokeCollection strokes, double scale, double x, double y)
        {
            strokes.Transform(new Matrix(scale, 0, 0, scale, x, y), applyToStylusTip: false);
            return strokes;
        }

        private sealed record Scenario(string Name, StrokeCollection Template, bool Outside, bool? ExpectReplacement,
            int CanvasWidth = Width, int CanvasHeight = Height, double? MaxCorrectionPeakGrowthMiB = null,
            int KeepLeadingStrokes = 0);

        private sealed class CorrectionSurface : IDisposable
        {
            private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private readonly WpfInkCanvas _canvas = new() { ClipToBounds = false, EditingMode = InkCanvasEditingMode.None };
            private readonly RenderTargetBitmap _frame = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
            private readonly MainWindow _window;
            private readonly InkCanvasStrokeCollectedEventHandler _shapeHandler;
            private readonly SemaphoreSlim _shapeSerial;

            public CorrectionSurface(bool correctShapes)
            {
                if (!correctShapes) return;

                // Same isolation as the WPF calibration tests: wire the real StrokeCollected handler
                // without running MainWindow startup, hardware, settings I/O or plugins.
                _window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
                typeof(Window).GetConstructor(Type.EmptyTypes).Invoke(_window, Array.Empty<object>());
                Field("inkCanvas").SetValue(_window, _canvas);
                Field("GridInkCanvasSelectionCover").SetValue(_window, new Grid());
                foreach (string name in new[] { "newStrokes", "circles", "rectangleGuideLines" })
                {
                    var field = Field(name);
                    field.SetValue(_window, Activator.CreateInstance(field.FieldType));
                }

                _shapeHandler = typeof(MainWindow).GetMethod("inkCanvas_StrokeCollected", InstanceMembers)
                    .CreateDelegate<InkCanvasStrokeCollectedEventHandler>(_window);
                _canvas.StrokeCollected += _shapeHandler;
                _shapeSerial = (SemaphoreSlim)typeof(MainWindow).GetField("InkToShapeSerial",
                    BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            }

            public async Task CheckAsync(Scenario scenario, Process diagnostics = null)
            {
                long start = diagnostics == null ? 0 : Stopwatch.GetTimestamp();
                double peakBefore = diagnostics == null ? 0 : ReadPeakCommit(diagnostics);
                var original = scenario.Template.Clone();
                var view = new Rect(0, 0, scenario.CanvasWidth, scenario.CanvasHeight);
                _canvas.Width = view.Width;
                _canvas.Height = view.Height;
                _canvas.Strokes.Add(original);
                try
                {
                    _canvas.Measure(view.Size);
                    _canvas.Arrange(view);
                    var before = original.GetBounds();
                    RecognitionChecks.Require(_canvas.ActualWidth == view.Width && _canvas.ActualHeight == view.Height &&
                        view.Contains(before) != scenario.Outside, $"Invalid placement for '{scenario.Name}'.");
                    double peakArranged = diagnostics == null ? 0 : ReadPeakCommit(diagnostics);

                    if (_window != null)
                    {
                        foreach (var stroke in original)
                        {
                            var args = new InkCanvasStrokeCollectedEventArgs(stroke) { RoutedEvent = WpfInkCanvas.StrokeCollectedEvent };
                            _canvas.RaiseEvent(args);
                            // The handler queues correction at ApplicationIdle. Queue behind it, then wait for the serial gate.
                            await _canvas.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle).Task.WaitAsync(Timeout);
                            if (!await _shapeSerial.WaitAsync(Timeout))
                                throw new TimeoutException($"Shape correction timed out for '{scenario.Name}'.");
                            _shapeSerial.Release();
                        }
                    }
                    else
                    {
                        var corrected = await InkRecognizeHelper.CorrectHandwritingStrokesUnifiedAsync(
                            original, ShapeRecognitionEngineMode.WinRT, applyHandwritingBeautify: true).WaitAsync(Timeout);
                        RecognitionChecks.Require(corrected != null && corrected.Count > 0,
                            $"Handwriting correction discarded '{scenario.Name}'.");
                        _canvas.Strokes.Remove(original);
                        _canvas.Strokes.Add(corrected);
                    }

                    bool replaced = _canvas.Strokes.Any(stroke => !original.Contains(stroke));
                    var after = _canvas.Strokes.GetBounds();
                    int points = _canvas.Strokes.Sum(stroke => stroke.StylusPoints.Count);
                    double peakCorrected = diagnostics == null ? 0 : ReadPeakCommit(diagnostics);
                    RecognitionChecks.Require(points > 0 && points <= MaxOutputPoints &&
                        double.IsFinite(after.Left) && double.IsFinite(after.Top) &&
                        double.IsFinite(after.Right) && double.IsFinite(after.Bottom), $"Invalid output for '{scenario.Name}'.");
                    RecognitionChecks.Require(!scenario.Outside || !view.Contains(after), $"'{scenario.Name}' did not leave ink outside the viewport.");
                    if (scenario.ExpectReplacement is { } expected)
                        RecognitionChecks.Require(replaced == expected, $"Unexpected correction outcome for '{scenario.Name}'.");
                    if (scenario.KeepLeadingStrokes > 0)
                    {
                        RecognitionChecks.Require(original.Take(scenario.KeepLeadingStrokes).All(_canvas.Strokes.Contains) &&
                            !_canvas.Strokes.Contains(original[^1]), $"'{scenario.Name}' must correct the latest stroke and preserve the earlier ink.");
                    }
                    if (!replaced)
                        RecognitionChecks.Require(original.All(_canvas.Strokes.Contains), $"'{scenario.Name}' lost original ink.");

                    // Keep the render surface fixed even when vector bounds are many times the viewport.
                    _canvas.UpdateLayout();
                    _frame.Clear();
                    _frame.Render(_canvas);
                    if (diagnostics != null)
                    {
                        double peakRendered = ReadPeakCommit(diagnostics);
                        Console.WriteLine($"  {scenario.Name}: {Placement(view, before)} -> {Placement(view, after)}, " +
                            $"{(replaced ? "corrected" : "kept original")}, {points:N0} output points, " +
                            $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms; " +
                            $"peak commit before/layout/correction/render: {peakBefore:F2}/{peakArranged:F2}/{peakCorrected:F2}/{peakRendered:F2} MiB");
                        if (scenario.MaxCorrectionPeakGrowthMiB is { } budget)
                        {
                            double growth = peakCorrected - peakArranged;
                            RecognitionChecks.Require(growth <= budget,
                                $"'{scenario.Name}' raised peak commit by {growth:F2} MiB during correction (budget: {budget:F0} MiB).");
                        }
                    }
                }
                finally
                {
                    _canvas.Strokes.Clear();
                }
            }

            public void Dispose()
            {
                if (_window != null)
                {
                    _canvas.StrokeCollected -= _shapeHandler;
                    (Field("_modernInkAnalyzer").GetValue(_window) as IDisposable)?.Dispose();
                }
            }

            private static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, InstanceMembers)
                ?? throw new InvalidOperationException($"Missing MainWindow fixture field '{name}'.");

            private static double ReadPeakCommit(Process process)
            {
                process.Refresh();
                return process.PeakPagedMemorySize64 / (1024.0 * 1024);
            }

            private static string Placement(Rect view, Rect bounds) => view.Contains(bounds) ? "inside" :
                view.IntersectsWith(bounds) ? "crosses viewport" : "outside";
        }
    }
}
