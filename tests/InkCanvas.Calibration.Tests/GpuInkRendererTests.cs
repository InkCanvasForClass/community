using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using Ink_Canvas.UInk;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace InkCanvas.Calibration.Tests
{
    internal static class GpuInkRendererTests
    {
        private static readonly string SampleUInkPath =
            Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "132600507_25454c3f.uink");

        public static void RunAll()
        {
            var previousShutdown = Application.Current?.ShutdownMode;
            if (Application.Current != null)
                Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                // 像素级用例只验证着色器与调度逻辑，WARP 是符合规范的实现，
                // 所以测试允许在没有硬件 D3D11 设备的机器上用软件光栅化跑完。
                GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                // 第一轮按显卡能力建设备：Feature Level 11_0+ 用 SM 5.0 着色器。
                RunEngineTests();
                // 第二轮只请求 Feature Level 10_0：着色器改走 SM 4.0 StructuredBuffer 变体；
                // 第三轮强制启用 Typed Buffer（Buffer<float4>/Buffer<uint4>）回退路径，
                // 覆盖不支持 SM 4.x 结构化缓冲区的真实 Win7 FL10.0 老显卡。
                GpuInkD3D11Engine.FeatureLevelsOverride = new[] { Vortice.Direct3D.FeatureLevel.Level_10_0 };
                try
                {
                    RunEngineTests();
                    GpuInkD3D11Engine.ForceTypedBuffers = true;
                    RunEngineTests();
                }
                finally
                {
                    GpuInkD3D11Engine.ForceTypedBuffers = false;
                    GpuInkD3D11Engine.FeatureLevelsOverride = null;
                }
                TestPresentationPolicy();
                TestBackgroundPatternRasterizer();
                TestParallelBuildWithUnfrozenFilledGlyphStroke();
                TestPendingAppendNotDroppedOnUnrelatedRemovalOrInvalidation();
                TestDestinationOutEraseAndLineEraseDimming();
                TestZoomedInPanLoadsOffscreenInkWithoutZoomOut();
                TestTileBoundaryHasNoSeamAlphaDrop();
                TestIncrementalDirectCompositionLiveStrokesAndIdleHudStatus();
                TestDirectCompositionHostPresent();
                TestDirectCompositionVideoLayerBelowInkAndReadback();
                TestNativeHwndYuy2VideoLayerReadback();
                TestD3D11MultiMouseCursorOverlay();
                TestWin32LayeredMultiMouseCursorOverlay();
                TestRealUInkBenchmark();
            }
            finally
            {
                if (Application.Current != null && previousShutdown.HasValue)
                    Application.Current.ShutdownMode = previousShutdown.Value;
            }
        }

        public static void RunPresentationBenchmark()
        {
            string mode = Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT");
            GpuInkD3D11Engine.PreferDirectCompositionPresent =
                GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(
                    Environment.OSVersion.Version, mode);
            GpuInkD3D11Engine.PreferWriteableBitmapPresent =
                GpuInkD3D11Engine.ResolvePreferWriteableBitmapPresentFor(
                    Environment.OSVersion.Version, mode);

            Window window = null;
            GpuInkCanvasHost host = null;
            try
            {
                var canvas = new System.Windows.Controls.InkCanvas
                {
                    Width = 960,
                    Height = 540,
                    Background = Brushes.Transparent
                };
                window = new PerformanceTransparentWin
                {
                    Width = 980,
                    Height = 560,
                    Content = canvas,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 30,
                    Top = 30
                };
                window.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(100));

                canvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(240, 260, 0.5f),
                        new StylusPoint(720, 260, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Red,
                        Width = 14,
                        Height = 14,
                        IgnorePressure = true
                    }));
                host = GpuInkCanvasHost.TryAttach(canvas);
                Check(host != null && host.IsActive, "Presentation benchmark host attach failed");
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(100));

                const int frames = 180;
                var sw = Stopwatch.StartNew();
                var frameTimes = new double[frames];
                for (int i = 0; i < frames; i++)
                {
                    long frameStart = Stopwatch.GetTimestamp();
                    double phase = i / (double)frames * Math.PI * 2;
                    var transform = Matrix.Identity;
                    double scale = 0.82 + 0.18 * Math.Sin(phase);
                    transform.ScaleAt(scale, scale, 480, 270);
                    transform.RotateAt(12 * Math.Sin(phase * 0.5), 480, 270);
                    transform.Translate(26 * Math.Cos(phase), 14 * Math.Sin(phase));
                    host.SetPreviewTransform(transform);
                    host.FlushNow();
                    window.Dispatcher.Invoke(
                        () => { },
                        System.Windows.Threading.DispatcherPriority.Render);
                    frameTimes[i] = (Stopwatch.GetTimestamp() - frameStart)
                        * 1000.0 / Stopwatch.Frequency;
                    System.Threading.Thread.Sleep(10);
                }
                double elapsed = sw.Elapsed.TotalMilliseconds;
                host.ClearPreviewTransform(flushIfNeeded: true);
                PumpDispatcher(TimeSpan.FromMilliseconds(80));

                Array.Sort(frameTimes);
                Console.WriteLine(
                    $"PRESENT-BENCH mode={(host.UsingDirectComposition ? "dcomp" : host.UsingD3DImage ? "d3dimage" : "bitmap")} " +
                    $"frames={frames} wall={elapsed:F0}ms p50={frameTimes[frames / 2]:F2}ms " +
                    $"p95={frameTimes[(int)(frames * 0.95)]:F2}ms max={frameTimes[^1]:F2}ms " +
                    $"presents={host.Engine.DirectCompositionPresentCount}");
            }
            finally
            {
                host?.Dispose();
                try { window?.Close(); } catch { }
            }
        }

        private static void RunEngineTests()
        {
            TestRoundCapsuleVariableWidth();
            TestHighlighterNoDoubleBlend();
            TestBatchedHighlighterPreviewBitmap();
            TestFilledGlyphStrokeFallback();
            TestHostAttachAppendEraseDetach();
            TestShrinkDrawZoomBackPreservesOriginalStrokeWidth();
            TestExtremeStrokeWidthRoundTripPreservesHighlighter();
            TestDoubleBufferedAtomicBatchFlush();
            TestSingleStrokeTailAppendFlushesSynchronously();
            TestBatchedAddAndMutateUsesIncrementalSyncFlush();
            TestOffCanvasStrokeAppearsDuringPreviewPanAndZoom();
            TestHighlighterRotationRotatesNibAngle();
            TestHighlighterArbitraryRotationMatchesPreview();
            TestClearAndRestoreInWriteableBitmapModeForcesVisualRedrawAndPixels();
            TestRecoveryFlagsAndPreservedD3D9Failure();
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("GpuInkRendererTests FAILED: " + message);
        }

        private static (byte B, byte G, byte R, byte A) SamplePixel(byte[] bgra, int width, int x, int y)
        {
            int idx = (y * width + x) * 4;
            return (bgra[idx], bgra[idx + 1], bgra[idx + 2], bgra[idx + 3]);
        }

        private static (byte B, byte G, byte R, byte A) SampleHostPixel(
            Ink_Canvas.Ink.Gpu.GpuInkCanvasHost host, byte[] pixels, double dipWidth, int x, int y)
        {
            int pixelWidth = host.Engine.PixelWidth;
            double scale = pixelWidth / dipWidth;
            return SamplePixel(pixels, pixelWidth,
                Math.Clamp((int)Math.Round(x * scale), 0, pixelWidth - 1),
                Math.Clamp((int)Math.Round(y * scale), 0, host.Engine.PixelHeight - 1));
        }

        private static (byte B, byte G, byte R, byte A) SampleHostPixel(
            Ink_Canvas.Ink.Gpu.GpuInkCanvasHost host, double dipWidth, int x, int y)
            => SampleHostPixel(host, host.ReadBackPixels(), dipWidth, x, y);

        private static void TestRoundCapsuleVariableWidth()
        {
            using var engine = GpuInkD3D11Engine.TryCreate();
            Check(engine != null && engine.IsHealthy, "D3D11 engine should initialize");
            Check(engine.EnsureSurfaceSize(400, 200), "EnsureSurfaceSize(400,200) should succeed");

            var pts = new StylusPointCollection
            {
                new StylusPoint(50, 100, 0.2f),
                new StylusPoint(200, 100, 0.9f),
                new StylusPoint(350, 100, 0.5f)
            };
            var da = new DrawingAttributes
            {
                Color = Colors.Red,
                Width = 20,
                Height = 20,
                IgnorePressure = false,
                FitToCurve = false,
                StylusTip = StylusTip.Ellipse
            };
            var stroke = new Stroke(pts, da);
            var entry = GpuStrokeCacheEntry.Build(stroke);
            engine.RenderFull(new[] { (stroke, entry) }, 1f, 1f);

            byte[] pixels = engine.ReadBackL2Pixels();
            Check(pixels != null, "ReadBackPixels should succeed");

            var center = SamplePixel(pixels, 400, 200, 100);
            var far = SamplePixel(pixels, 400, 10, 10);
            Check(center.A >= 250 && center.R >= 250 && center.G <= 5 && center.B <= 5,
                $"Expected premultiplied red at (200,100), got BGRA=({center.B},{center.G},{center.R},{center.A})");
            Check(far.A == 0 && far.R == 0 && far.G == 0 && far.B == 0,
                $"Expected transparent at (10,10), got BGRA=({far.B},{far.G},{far.R},{far.A})");

            bool expectSm4 = GpuInkD3D11Engine.FeatureLevelsOverride != null;
            bool expectTyped = GpuInkD3D11Engine.ForceTypedBuffers;
            Check(engine.UsingTypedBuffers == expectTyped,
                $"Unexpected UsingTypedBuffers: expected={expectTyped}, got={engine.UsingTypedBuffers}");
            string expectedSuffix = expectTyped ? "SM4.0(Typed)" : (expectSm4 ? "SM4.0" : "SM5.0");
            Check(engine.DeviceSummary.EndsWith(expectedSuffix),
                $"Unexpected shader variant: expected suffix {expectedSuffix}, got {engine.DeviceSummary}");
            if (expectTyped)
            {
                Check(engine.DescribeHudStatus(1, false).Contains("SM4.0(Typed)"),
                    $"HUD status should report SM4.0(Typed), got {engine.DescribeHudStatus(1, false)}");
            }

            Console.WriteLine($"  [PASS] TestRoundCapsuleVariableWidth (hw={engine.IsHardware}, d3dImg={engine.UsingD3DImage}, {engine.DeviceSummary})");
        }

        private static void TestHighlighterNoDoubleBlend()
        {
            using var engine = GpuInkD3D11Engine.TryCreate();
            Check(engine != null && engine.EnsureSurfaceSize(400, 300), "Engine setup for highlighter test");

            // Self-overlapping zig-zag stroke crossing (200,150) twice.
            var pts = new StylusPointCollection
            {
                new StylusPoint(100, 150, 0.5f),
                new StylusPoint(300, 150, 0.5f),
                new StylusPoint(100, 150, 0.5f),
                new StylusPoint(300, 150, 0.5f)
            };
            var da = new DrawingAttributes
            {
                Color = Color.FromRgb(0, 255, 0),
                Width = 24,
                Height = 48,
                IgnorePressure = true,
                FitToCurve = false,
                IsHighlighter = true,
                StylusTip = StylusTip.Rectangle
            };
            var stroke = new Stroke(pts, da);
            stroke.AddPropertyData(UInkConversion.ImportedOpacityGuid, 0.35f);

            var entry = GpuStrokeCacheEntry.Build(stroke);
            Check(entry.Kind == GpuStrokeKind.RectNib, $"Expected RectNib, got {entry.Kind}");
            engine.RenderFull(new[] { (stroke, entry) }, 1f, 1f);

            byte[] pixels = engine.ReadBackL2Pixels();
            var overlap = SamplePixel(pixels, 400, 200, 150);
            int expectedA = (int)Math.Round(0.35 * 255);
            Check(Math.Abs(overlap.A - expectedA) <= 4,
                $"Self-overlapping highlighter must not double-blend: expected A~{expectedA}, got A={overlap.A} (G={overlap.G})");
            Check(Math.Abs(overlap.G - expectedA) <= 4 && overlap.R <= 2 && overlap.B <= 2,
                $"Expected premultiplied green at overlap, got BGRA=({overlap.B},{overlap.G},{overlap.R},{overlap.A})");

            Console.WriteLine($"  [PASS] TestHighlighterNoDoubleBlend (A={overlap.A}, expected~{expectedA})");
        }

        private static void TestBatchedHighlighterPreviewBitmap()
        {
            using var engine = GpuInkD3D11Engine.TryCreate();
            Check(engine != null && engine.IsHealthy, "D3D11 engine should initialize for preview bitmap test");

            var items = new List<(Stroke, GpuStrokeCacheEntry)>();
            foreach (int pointCount in new[] { 20_002, 20_001 })
            {
                var points = new StylusPointCollection(pointCount);
                for (int i = 0; i < pointCount; i++)
                    points.Add(new StylusPoint(i * 299.0 / (pointCount - 1), 20 + Math.Sin(i * 0.01), 0.5f));
                var dense = new Stroke(points, new DrawingAttributes
                {
                    Color = Colors.Black, Width = 2, Height = 2, IgnorePressure = true, FitToCurve = false
                });
                items.Add((dense, GpuStrokeCacheEntry.Build(dense)));
            }

            var highlighterPoints = new StylusPointCollection();
            for (int x = 50; x <= 250; x += 2)
                highlighterPoints.Add(new StylusPoint(
                    x, 120 + Math.Sin((x - 50) * 0.12) * 15, 0.5f));
            var highlighter = new Stroke(
                highlighterPoints,
                new DrawingAttributes
                {
                    Color = Color.FromRgb(0, 255, 0),
                    Width = 24,
                    Height = 48,
                    IgnorePressure = true,
                    FitToCurve = false,
                    IsHighlighter = true,
                    StylusTip = StylusTip.Rectangle
                });
            highlighter.AddPropertyData(UInkConversion.ImportedOpacityGuid, 0.35f);
            items.Add((highlighter, GpuStrokeCacheEntry.Build(highlighter)));

            var bitmap = engine.RenderScenePreviewToBitmap(items, new Rect(0, 0, 300, 200), 300, sceneVersion: 1);
            Check(bitmap != null && bitmap.PixelWidth == 300 && bitmap.PixelHeight == 200,
                "Dense scene preview bitmap should be rendered");
            byte[] pixels = new byte[300 * 200 * 4];
            bitmap.CopyPixels(pixels, 300 * 4, 0);
            var overlap = SamplePixel(pixels, 300, 150, 120);
            Check(Math.Abs(overlap.A - 89) <= 6 && overlap.G >= 78 && overlap.R <= 4 && overlap.B <= 4,
                $"Batched highlighter preview must preserve green alpha, got BGRA=({overlap.B},{overlap.G},{overlap.R},{overlap.A})");
            for (int x = 70; x <= 230; x += 2)
            {
                var sample = SamplePixel(pixels, 300, x, 120);
                Check(Math.Abs(sample.A - 89) <= 7 && Math.Abs(sample.G - sample.A) <= 5,
                    $"Contiguous highlighter segments must not accumulate alpha at x={x}, " +
                    $"got BGRA=({sample.B},{sample.G},{sample.R},{sample.A})");
            }

            Console.WriteLine("  [PASS] TestBatchedHighlighterPreviewBitmap");
        }

        private static void TestFilledGlyphStrokeFallback()
        {
            using var engine = GpuInkD3D11Engine.TryCreate();
            Check(engine != null && engine.EnsureSurfaceSize(300, 300), "Engine setup for D2D fallback test");

            var rectGeom = new RectangleGeometry(new Rect(40, 40, 80, 80));
            var glyphDa = new DrawingAttributes { Color = Colors.Blue, Width = 2, Height = 2 };
            var glyph = FilledGlyphStroke.TryCreate(rectGeom, glyphDa);
            Check(glyph != null, "FilledGlyphStroke.TryCreate should succeed");

            var line = new Stroke(
                new StylusPointCollection { new StylusPoint(160, 200, 0.5f), new StylusPoint(260, 200, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 12, Height = 12, IgnorePressure = true });

            var items = new List<(Stroke, GpuStrokeCacheEntry)>
            {
                (glyph, GpuStrokeCacheEntry.Build(glyph)),
                (line, GpuStrokeCacheEntry.Build(line))
            };
            Check(items[0].Item2.Kind == GpuStrokeKind.D2DFallback, "FilledGlyphStroke should use D2DFallback");
            engine.RenderFull(items, 1f, 1f);

            byte[] pixels = engine.ReadBackL2Pixels();
            var pGlyph = SamplePixel(pixels, 300, 80, 80);
            var pLine = SamplePixel(pixels, 300, 210, 200);
            Check(pGlyph.A >= 250 && pGlyph.B >= 250 && pGlyph.R <= 5,
                $"Expected blue FilledGlyphStroke pixel at (80,80), got BGRA=({pGlyph.B},{pGlyph.G},{pGlyph.R},{pGlyph.A})");
            Check(pLine.A >= 250 && pLine.R >= 250 && pLine.B <= 5,
                $"Expected red normal stroke pixel at (210,200), got BGRA=({pLine.B},{pLine.G},{pLine.R},{pLine.A})");

            Console.WriteLine("  [PASS] TestFilledGlyphStrokeFallback");
        }

        private static void TestHostAttachAppendEraseDetach()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 640, Height = 480 };
            inkCanvas.Measure(new Size(640, 480));
            inkCanvas.Arrange(new Rect(0, 0, 640, 480));

            var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "GpuInkCanvasHost.TryAttach should succeed");

            var s1 = new Stroke(
                new StylusPointCollection { new StylusPoint(60, 100, 0.5f), new StylusPoint(260, 100, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 16, Height = 16, IgnorePressure = true });
            var s2 = new Stroke(
                new StylusPointCollection { new StylusPoint(60, 300, 0.5f), new StylusPoint(260, 300, 0.5f) },
                new DrawingAttributes { Color = Colors.Blue, Width = 16, Height = 16, IgnorePressure = true });

            inkCanvas.Strokes.Add(s1);
            host.FlushNow();
            byte[] after1 = host.ReadBackPixels();
            var p1 = SampleHostPixel(host, after1, 640, 150, 100);
            Check(p1.A >= 250 && p1.R >= 250,
                $"Stroke 1 should be rendered red, got A={p1.A}, R={p1.R}");

            // Tail append s2 (incremental path)
            inkCanvas.Strokes.Add(s2);
            host.FlushNow();
            byte[] after2 = host.ReadBackPixels();
            var p2 = SampleHostPixel(host, after2, 640, 150, 300);
            Check(p2.A >= 250 && p2.B >= 250, $"Stroke 2 should be appended blue, got A={p2.A}, B={p2.B}");

            // Remove s1 (dirty-rect erase path)
            inkCanvas.Strokes.Remove(s1);
            host.FlushNow();
            byte[] afterErase = host.ReadBackPixels();
            var p1Erased = SampleHostPixel(host, afterErase, 640, 150, 100);
            var p2Kept = SampleHostPixel(host, afterErase, 640, 150, 300);
            Check(p1Erased.A == 0, $"Stroke 1 region should be cleared after remove, got A={p1Erased.A}");
            Check(p2Kept.A >= 250 && p2Kept.B >= 250, $"Stroke 2 must remain intact, got A={p2Kept.A}, B={p2Kept.B}");

            // Dispose and verify InkPresenter._renderer.Strokes is restored.
            host.Dispose();
            var presenter = typeof(System.Windows.Controls.InkCanvas)
                .GetField("_inkPresenter", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(inkCanvas);
            var renderer = typeof(InkPresenter)
                .GetField("_renderer", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(presenter);
            var restoredStrokes = renderer?.GetType()
                .GetProperty("Strokes", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(renderer);
            Check(ReferenceEquals(restoredStrokes, inkCanvas.Strokes),
                "Disposing GpuInkCanvasHost must restore Renderer.Strokes to InkCanvas.Strokes");

            Console.WriteLine("  [PASS] TestHostAttachAppendEraseDetach");
        }

        private static void TestShrinkDrawZoomBackPreservesOriginalStrokeWidth()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 640, Height = 480 };
            inkCanvas.Measure(new Size(640, 480));
            inkCanvas.Arrange(new Rect(0, 0, 640, 480));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for shrink-draw-zoom test");

            var original = new Stroke(
                new StylusPointCollection { new StylusPoint(100, 200, 0.5f), new StylusPoint(300, 200, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 3.0, Height = 3.0, IgnorePressure = true });
            var reference = new Stroke(
                new StylusPointCollection { new StylusPoint(100, 300, 0.5f), new StylusPoint(300, 300, 0.5f) },
                new DrawingAttributes { Color = Colors.Blue, Width = 3.0, Height = 3.0, IgnorePressure = true });

            inkCanvas.Strokes.Add(original);
            host.FlushNow();

            // Shrink by 0.005x (width becomes 0.015, which previously got clamped to 0.1!).
            var mOut = Matrix.Identity;
            mOut.ScaleAt(0.005, 0.005, 320, 240);
            original.Transform(mOut, false);
            Ink_Canvas.MainWindow.ScaleStrokeDrawingAttributes(original, 0.005, 0.005);
            Check(Math.Abs(original.DrawingAttributes.Width - 0.015) < 1e-6,
                $"Shrunk width must not clamp to 0.1; expected 0.015, got {original.DrawingAttributes.Width}");

            // Draw a new stroke while zoomed out.
            var zoomedOutStroke = new Stroke(
                new StylusPointCollection { new StylusPoint(310, 240, 0.5f), new StylusPoint(330, 240, 0.5f) },
                new DrawingAttributes { Color = Colors.Green, Width = 3.0, Height = 3.0, IgnorePressure = true });
            inkCanvas.Strokes.Add(zoomedOutStroke);
            host.FlushNow();

            // Zoom back in by 200x (back to 1.0x for the original stroke).
            var mIn = Matrix.Identity;
            mIn.ScaleAt(200.0, 200.0, 320, 240);
            original.Transform(mIn, false);
            Ink_Canvas.MainWindow.ScaleStrokeDrawingAttributes(original, 200.0, 200.0);
            inkCanvas.Strokes.Remove(zoomedOutStroke);
            inkCanvas.Strokes.Add(reference);
            host.FlushNow();

            Check(Math.Abs(original.DrawingAttributes.Width - 3.0) < 1e-4,
                $"Round-tripped width should be 3.0, got {original.DrawingAttributes.Width}");
            Check(Math.Abs(original.StylusPoints[0].X - 100.0) < 0.1 && Math.Abs(original.StylusPoints[0].Y - 200.0) < 0.1,
                $"Round-tripped start point drifted: {original.StylusPoints[0].ToPoint()}");

            byte[] pixels = host.ReadBackPixels();
            int origLit = 0, refLit = 0;
            for (int y = 180; y <= 220; y++)
                if (SampleHostPixel(host, pixels, 640, 200, y).A > 0) origLit++;
            for (int y = 280; y <= 320; y++)
                if (SampleHostPixel(host, pixels, 640, 200, y).A > 0) refLit++;
            Check(origLit > 0 && Math.Abs(origLit - refLit) <= 1,
                $"Round-tripped stroke thickness mismatch: orig={origLit}px vs ref={refLit}px");

            Console.WriteLine($"  [PASS] TestShrinkDrawZoomBackPreservesOriginalStrokeWidth (orig={origLit}px, ref={refLit}px, width={original.DrawingAttributes.Width:F4})");
        }

        private static void TestExtremeStrokeWidthRoundTripPreservesHighlighter()
        {
            const double zoom = 50_000.0;
            var highlighter = new Stroke(
                new StylusPointCollection
                {
                    new StylusPoint(100, 100, 0.5f),
                    new StylusPoint(300, 100, 0.5f)
                },
                new DrawingAttributes
                {
                    Color = Colors.Yellow,
                    Width = 24,
                    Height = 8,
                    StylusTip = StylusTip.Rectangle,
                    IsHighlighter = true,
                    IgnorePressure = true
                });
            var pen = new Stroke(
                new StylusPointCollection
                {
                    new StylusPoint(100, 200, 0.5f),
                    new StylusPoint(300, 200, 0.5f)
                },
                new DrawingAttributes
                {
                    Color = Colors.Blue,
                    Width = 3,
                    Height = 3,
                    IgnorePressure = true
                });

            void Scale(Stroke stroke, double scale)
            {
                var matrix = Matrix.Identity;
                matrix.ScaleAt(scale, scale, 100, 100);
                stroke.Transform(matrix, false);
                MainWindow.ScaleStrokeDrawingAttributes(stroke, scale, scale);
            }

            Scale(highlighter, zoom);
            Scale(pen, zoom);
            Check(highlighter.DrawingAttributes.Width <= DrawingAttributes.MaxWidth
                  && highlighter.DrawingAttributes.Height <= DrawingAttributes.MaxHeight,
                "Extreme zoom exceeded WPF DrawingAttributes limits");

            Scale(highlighter, 1.0 / zoom);
            Scale(pen, 1.0 / zoom);
            Matrix highlighterTip = highlighter.DrawingAttributes.StylusTipTransform;
            Matrix penTip = pen.DrawingAttributes.StylusTipTransform;
            Check(Math.Abs(highlighter.DrawingAttributes.Width - 24) < 1e-5
                  && Math.Abs(highlighter.DrawingAttributes.Height - 8) < 1e-5
                  && Math.Abs(highlighterTip.M11 - 1) < 1e-5
                  && Math.Abs(highlighterTip.M22 - 1) < 1e-5,
                "Highlighter width did not round-trip after extreme zoom: " +
                $"width={highlighter.DrawingAttributes.Width} height={highlighter.DrawingAttributes.Height} " +
                $"tip=[{highlighterTip.M11:F6},{highlighterTip.M22:F6}]");
            Check(Math.Abs(pen.DrawingAttributes.Width - 3) < 1e-5
                  && Math.Abs(penTip.M11 - 1) < 1e-5
                  && Math.Abs(penTip.M22 - 1) < 1e-5,
                "Pen width did not round-trip after extreme zoom");
            Point restoredEnd = highlighter.StylusPoints[1].ToPoint();
            Check(Math.Abs(restoredEnd.X - 300) < 0.001
                  && Math.Abs(restoredEnd.Y - 100) < 0.001,
                "Highlighter geometry did not round-trip after extreme zoom");

            GpuStrokeCacheEntry highlighterEntry =
                GpuStrokeCacheEntry.Build(highlighter);
            Check(highlighterEntry.Kind == GpuStrokeKind.RectNib
                  && Math.Abs(highlighterEntry.Points[0].R1 - 12) < 1e-3
                  && Math.Abs(highlighterEntry.Points[0].R2 - 4) < 1e-3,
                "Highlighter nib dimensions were corrupted after extreme zoom: " +
                $"kind={highlighterEntry.Kind} r=({highlighterEntry.Points[0].R1}," +
                $"{highlighterEntry.Points[0].R2})");
            Console.WriteLine(
                "  [PASS] TestExtremeStrokeWidthRoundTripPreservesHighlighter");
        }

        private static void TestDoubleBufferedAtomicBatchFlush()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 640, Height = 480 };
            inkCanvas.Measure(new Size(640, 480));
            inkCanvas.Arrange(new Rect(0, 0, 640, 480));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for atomic batch flush test");

            var s = new Stroke(
                new StylusPointCollection { new StylusPoint(60, 100, 0.5f), new StylusPoint(200, 100, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 10, Height = 10, IgnorePressure = true });
            inkCanvas.Strokes.Add(s);
            host.FlushNow();

            var before = SampleHostPixel(host, 640, 130, 100);
            Check(before.A >= 250 && before.R >= 250, "Initial stroke pixel should be red");

            // Transform + width scale inside batch, flush synchronously without pumping Dispatcher.
            var m = Matrix.Identity;
            m.Translate(0, 150);
            host.BeginBatchUpdate();
            s.Transform(m, false);
            Ink_Canvas.MainWindow.ScaleStrokeDrawingAttributes(s, 2.0, 2.0);
            host.EndBatchUpdate(flushImmediately: true);

            byte[] after = host.ReadBackPixels();
            var oldPos = SampleHostPixel(host, after, 640, 130, 100);
            var newPos = SampleHostPixel(host, after, 640, 130, 250);
            Check(oldPos.A == 0, $"Old position must be cleared immediately after sync flush, got A={oldPos.A}");
            Check(newPos.A >= 250 && newPos.R >= 250, $"New position must be drawn immediately after sync flush, got A={newPos.A}, R={newPos.R}");

            Console.WriteLine("  [PASS] TestDoubleBufferedAtomicBatchFlush");
        }

        private static void TestSingleStrokeTailAppendFlushesSynchronously()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 400, Height = 300 };
            inkCanvas.Measure(new Size(400, 300));
            inkCanvas.Arrange(new Rect(0, 0, 400, 300));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for sync tail append test");
            host.FlushNow();

            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(50, 120, 0.5f), new StylusPoint(250, 120, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 12, Height = 12, IgnorePressure = true });

            // Add without calling FlushNow() or pumping the Dispatcher.
            inkCanvas.Strokes.Add(stroke);

            Check(!host.HasPendingWork, "Single tail-appended stroke must flush synchronously");
            byte[] pixels = host.ReadBackPixels();
            var px = SampleHostPixel(host, pixels, 400, 150, 120);
            Check(px.A >= 250 && px.R >= 250,
                $"Expected immediately rendered red pixel at (150,120), got BGRA=({px.B},{px.G},{px.R},{px.A})");

            Console.WriteLine("  [PASS] TestSingleStrokeTailAppendFlushesSynchronously");
        }

        private static void TestBatchedAddAndMutateUsesIncrementalSyncFlush()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 400, Height = 300 };
            inkCanvas.Measure(new Size(400, 300));
            inkCanvas.Arrange(new Rect(0, 0, 400, 300));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for batched add+mutate test");
            host.FlushNow();

            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(50, 60, 0.5f), new StylusPoint(250, 60, 0.5f) },
                new DrawingAttributes { Color = Colors.Green, Width = 12, Height = 12, IgnorePressure = true });

            host.BeginBatchUpdate();
            inkCanvas.Strokes.Add(stroke);
            // Simulate ProcessCommittedStroke mutating StylusPoints before the stroke has ever been drawn.
            stroke.StylusPoints = new StylusPointCollection
            {
                new StylusPoint(50, 180, 0.5f),
                new StylusPoint(250, 180, 0.5f)
            };
            Check(host.HasPendingWork, "Work must stay pending while inside BeginBatchUpdate");
            host.EndBatchUpdate(flushImmediately: true);

            Check(!host.HasPendingWork, "EndBatchUpdate(flushImmediately: true) must drain pending work");
            byte[] pixels = host.ReadBackPixels();
            var oldPos = SampleHostPixel(host, pixels, 400, 150, 60);
            var newPos = SampleHostPixel(host, pixels, 400, 150, 180);
            Check(oldPos.A == 0, $"Mutated-away position (150,60) must remain transparent, got A={oldPos.A}");
            Check(newPos.A >= 250 && newPos.G >= 120,
                $"Mutated target position (150,180) must be painted green immediately, got BGRA=({newPos.B},{newPos.G},{newPos.R},{newPos.A})");

            Console.WriteLine("  [PASS] TestBatchedAddAndMutateUsesIncrementalSyncFlush");
        }

        private static void TestOffCanvasStrokeAppearsDuringPreviewPanAndZoom()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 400, Height = 300 };
            inkCanvas.Measure(new Size(400, 300));
            inkCanvas.Arrange(new Rect(0, 0, 400, 300));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for off-canvas preview test");
            host.FlushNow();

            // Stroke completely off-canvas to the left.
            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(-200, 150, 0.5f), new StylusPoint(-100, 150, 0.5f) },
                new DrawingAttributes { Color = Colors.Red, Width = 14, Height = 14, IgnorePressure = true });
            inkCanvas.Strokes.Add(stroke);

            var before = SampleHostPixel(host, 400, 150, 150);
            Check(before.A == 0, $"Off-canvas stroke must not appear at (150,150) before pan, got A={before.A}");

            // Pan +300px in X via preview transform without mutating stroke points.
            var pan = new Matrix(1, 0, 0, 1, 300, 0);
            host.SetPreviewTransform(pan);
            host.FlushNow();

            Check(stroke.StylusPoints[0].X == -200, "Preview pan must not mutate stroke points");
            Check(host.HasPreviewTransform, "HasPreviewTransform must be true during preview");
            Check(host.VisualTransform == null,
                "Small off-canvas scenes must stay on the exact vector GPU preview without a bitmap transform");

            var afterPan = SampleHostPixel(host, host.RenderPreviewSnapshotPixels(400, 300), 400, 150, 150);
            Check(afterPan.A >= 250 && afterPan.R >= 250,
                $"Off-canvas stroke must appear at (150,150) during preview pan, got BGRA=({afterPan.B},{afterPan.G},{afterPan.R},{afterPan.A})");

            // Affine rotation (90 deg clockwise) + translate (300, 200): (-150, 150) -> (150, 50).
            var rotPan = Matrix.Identity;
            rotPan.Rotate(90);
            rotPan.Translate(300, 200);
            host.SetPreviewTransform(rotPan);
            host.FlushNow();

            var afterRot = SampleHostPixel(host, host.RenderPreviewSnapshotPixels(400, 300), 400, 150, 50);
            Check(afterRot.A >= 250 && afterRot.R >= 250,
                $"Off-canvas stroke must appear at (150,50) during affine rotation+pan preview, got BGRA=({afterRot.B},{afterRot.G},{afterRot.R},{afterRot.A})");

            // Commit final pan atomically.
            host.BeginBatchUpdate();
            stroke.Transform(pan, false);
            host.ClearPreviewTransform();
            host.EndBatchUpdate(flushImmediately: true);
            host.FlushNow();

            Check(!host.HasPreviewTransform, "HasPreviewTransform must be false after commit");
            Check(host.VisualTransform == null, "VisualTransform must reset to null after commit");
            var afterCommit = SampleHostPixel(host, 400, 150, 150);
            Check(afterCommit.A >= 250 && afterCommit.R >= 250,
                $"Committed stroke must remain red at (150,150), got BGRA=({afterCommit.B},{afterCommit.G},{afterCommit.R},{afterCommit.A})");

            Console.WriteLine("  [PASS] TestOffCanvasStrokeAppearsDuringPreviewPanAndZoom");
        }

        private static void TestHighlighterRotationRotatesNibAngle()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 400, Height = 300 };
            inkCanvas.Measure(new Size(400, 300));
            inkCanvas.Arrange(new Rect(0, 0, 400, 300));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for highlighter rotation test");
            host.FlushNow();

            // Horizontal highlighter stroke with narrow width (8) and tall vertical nib (40).
            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(150, 150, 0.5f), new StylusPoint(250, 150, 0.5f) },
                new DrawingAttributes
                {
                    Color = Color.FromRgb(0, 255, 0),
                    Width = 8,
                    Height = 40,
                    IgnorePressure = true,
                    FitToCurve = false,
                    IsHighlighter = true,
                    StylusTip = StylusTip.Rectangle
                });
            stroke.AddPropertyData(UInkConversion.ImportedOpacityGuid, 0.5f);
            inkCanvas.Strokes.Add(stroke);

            // Rotate 90° around (200, 150): stroke becomes vertical (200,100)-(200,200) and nib becomes 40px wide horizontally.
            var rot = Matrix.Identity;
            rot.RotateAt(90, 200, 150);
            host.SetPreviewTransform(rot);
            host.FlushNow();

            var previewSide = SampleHostPixel(host, host.RenderPreviewSnapshotPixels(400, 300), 400, 215, 150);
            Check(previewSide.A >= 100 && previewSide.G >= 100,
                $"Rotated highlighter nib must cover (215,150) during preview, got BGRA=({previewSide.B},{previewSide.G},{previewSide.R},{previewSide.A})");

            // Commit rotation to stroke points and StylusTipTransform atomically.
            host.BeginBatchUpdate();
            stroke.Transform(rot, false);
            Ink_Canvas.MainWindow.RotateStrokeTipIfNeeded(stroke, 90);
            host.ClearPreviewTransform();
            host.EndBatchUpdate(flushImmediately: true);
            host.FlushNow();

            var entryAfter = GpuStrokeCacheEntry.Build(stroke);
            Check(entryAfter.Kind == GpuStrokeKind.RectNib,
                $"90°-rotated highlighter should stay on RectNib fast path, got {entryAfter.Kind}");

            var commitSide = SampleHostPixel(host, 400, 215, 150);
            Check(commitSide.A >= 100 && commitSide.G >= 100,
                $"Rotated highlighter nib must cover (215,150) after commit, got BGRA=({commitSide.B},{commitSide.G},{commitSide.R},{commitSide.A})");

            Console.WriteLine("  [PASS] TestHighlighterRotationRotatesNibAngle");
        }

        private static void TestHighlighterArbitraryRotationMatchesPreview()
        {
            const int width = 400;
            const int height = 300;
            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = width, Height = height };
            inkCanvas.Measure(new Size(width, height));
            inkCanvas.Arrange(new Rect(0, 0, width, height));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "Host attach failed for arbitrary highlighter rotation test");
            host.FlushNow();

            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(150, 150, 0.5f), new StylusPoint(250, 150, 0.5f) },
                new DrawingAttributes
                {
                    Color = Color.FromRgb(0, 255, 0),
                    Width = 8,
                    Height = 40,
                    IgnorePressure = true,
                    FitToCurve = false,
                    IsHighlighter = true,
                    StylusTip = StylusTip.Rectangle
                });
            stroke.AddPropertyData(UInkConversion.ImportedOpacityGuid, 0.5f);
            inkCanvas.Strokes.Add(stroke);

            var rot = Matrix.Identity;
            rot.RotateAt(30, 200, 150);
            host.SetPreviewTransform(rot);
            host.FlushNow();
            byte[] preview = host.RenderPreviewSnapshotPixels(width, height);
            Check(preview != null, "Preview readback failed");

            host.BeginBatchUpdate();
            stroke.Transform(rot, false);
            Ink_Canvas.MainWindow.RotateStrokeTipIfNeeded(stroke, 30);
            host.ClearPreviewTransform();
            host.EndBatchUpdate(flushImmediately: true);
            host.FlushNow();

            var entryAfter = GpuStrokeCacheEntry.Build(stroke);
            Check(entryAfter.Kind == GpuStrokeKind.RectNib && entryAfter.HasLocalNibRotation,
                $"30°-rotated highlighter must use the rotated RectNib fast path, got Kind={entryAfter.Kind}, HasLocalNibRotation={entryAfter.HasLocalNibRotation}");
            byte[] committed = host.ReadBackPixels();
            Check(committed != null && committed.Length == preview.Length,
                $"Committed readback failed: committed={(committed?.Length ?? -1)}, preview={preview.Length}, " +
                $"active={host.IsActive}, px={host.Engine.PixelWidth}x{host.Engine.PixelHeight}, fallback={host.FallbackReason}");

            int litPreview = 0;
            int mismatches = 0;
            for (int i = 3; i < preview.Length; i += 4)
            {
                if (preview[i] > 0) litPreview++;
                if (Math.Abs(preview[i] - committed[i]) > 8) mismatches++;
            }
            Check(litPreview > 2000, $"Rotated highlighter preview unexpectedly sparse: lit={litPreview}");
            Check(mismatches <= litPreview / 20 + 32,
                $"Committed rotated nib diverges from transformed preview: mismatches={mismatches}, litPreview={litPreview}");

            Console.WriteLine($"  [PASS] TestHighlighterArbitraryRotationMatchesPreview (lit={litPreview}, mismatches={mismatches})");
        }

        private static void TestRealUInkBenchmark()
        {
            if (!File.Exists(SampleUInkPath))
            {
                Console.WriteLine($"  [SKIP] TestRealUInkBenchmark (sample file not found: {SampleUInkPath})");
                return;
            }

            var sw = Stopwatch.StartNew();
            var read = UInkReader.Read(SampleUInkPath, new UInkReadOptions { MaterializeContent = false });
            long tRead = sw.ElapsedMilliseconds;
            Check(read.Status != UInkReadStatus.Rejected, "UInkReader.Read failed on sample file");

            sw.Restart();
            var proj = UInkPageProjection.Build(read, 1.0, 1.0, null, UInkConversion.BlockToStroke);
            long tProj = sw.ElapsedMilliseconds;
            Check(proj.Pages.Count > 0, "Expected at least 1 page");
            var strokes = proj.Pages[0].FinalStrokes;
            Check(strokes.Count > 0, "Expected strokes on page 0");

            var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 1920, Height = 1080 };
            inkCanvas.Measure(new Size(1920, 1080));
            inkCanvas.Arrange(new Rect(0, 0, 1920, 1080));

            using var host = GpuInkCanvasHost.TryAttach(inkCanvas);
            Check(host != null && host.IsActive, "GpuInkCanvasHost.TryAttach failed on benchmark canvas");

            sw.Restart();
            inkCanvas.Strokes.Add(strokes);
            long tAdd = sw.ElapsedMilliseconds;
            host.FlushNow();
            long tFullGpu = sw.ElapsedMilliseconds;

            byte[] pixels = host.ReadBackPixels();
            int litPixels = 0;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] > 0) litPixels++;
            double coveragePct = 100.0 * litPixels / (pixels.Length / 4.0);

            // Incremental append 1 new stroke
            var extraStroke = new Stroke(
                new StylusPointCollection { new StylusPoint(100, 100, 0.5f), new StylusPoint(500, 200, 0.7f) },
                new DrawingAttributes { Color = Colors.Yellow, Width = 8, Height = 8, IgnorePressure = false });
            sw.Restart();
            inkCanvas.Strokes.Add(extraStroke);
            host.FlushNow();
            long tAppend = sw.ElapsedMilliseconds;

            // Dirty-rect erase 1 stroke
            sw.Restart();
            inkCanvas.Strokes.Remove(extraStroke);
            host.FlushNow();
            long tErase = sw.ElapsedMilliseconds;

            // Minimap preview render (352x198)
            var bounds = strokes.GetBounds();
            double scale = Math.Min(352.0 / Math.Max(1.0, bounds.Width), 198.0 / Math.Max(1.0, bounds.Height));
            sw.Restart();
            var preview = host.RenderPreviewBitmap(352, 198, scale, -bounds.X * scale, -bounds.Y * scale);
            long tPreview = sw.ElapsedMilliseconds;
            Check(preview != null, "RenderPreviewBitmap should return a valid bitmap");

            // Benchmark 10 consecutive GPU preview pan/zoom frames (persistent VRAM scene cache + LOD).
            // Warm up once to build the persistent scene buffer.
            var warmPan = Matrix.Identity;
            warmPan.ScaleAt(0.5, 0.5, 960, 540);
            warmPan.Translate(10, 5);
            host.SetPreviewTransform(warmPan);
            host.FlushNow();

            sw.Restart();
            for (int f = 1; f <= 10; f++)
            {
                var m = Matrix.Identity;
                double s = 0.45 + 0.05 * f;
                m.ScaleAt(s, s, 960, 540);
                m.Translate(f * 12, f * 6);
                host.SetPreviewTransform(m);
                host.FlushNow();
            }
            double avgPreviewMs = sw.Elapsed.TotalMilliseconds / 10.0;
            host.ClearPreviewTransform(flushIfNeeded: true);

            Console.WriteLine($"  [BENCH] Real .uink ({strokes.Count} strokes, hw={host.IsHardware}, d3dImg={host.UsingD3DImage}):");
            Console.WriteLine($"          UInkReader.Read:        {tRead} ms");
            Console.WriteLine($"          UInkPageProjection:     {tProj} ms");
            Console.WriteLine($"          Strokes.Add (detached): {tAdd} ms");
            Console.WriteLine($"          Add + GPU Full Render:  {tFullGpu} ms (lit={coveragePct:F2}% of 1920x1080)");
            Console.WriteLine($"          Incremental 1-stroke:   {tAppend} ms");
            Console.WriteLine($"          Dirty-rect 1-erase:     {tErase} ms");
            Console.WriteLine($"          Minimap 352x198:        {tPreview} ms");
            Console.WriteLine($"          Preview pan/zoom avg:   {avgPreviewMs:F2} ms/frame (10 frames)");

            double pixelBudgetScale = Math.Max(1.0,
                host.Engine.PixelWidth * (double)host.Engine.PixelHeight / (1920.0 * 1080.0));
            Check(coveragePct > 5.0, $"Expected >5% lit pixels on real .uink, got {coveragePct:F2}%");
            Check(tFullGpu < 250 * pixelBudgetScale,
                $"Full GPU render too slow: {tFullGpu}ms (limit {250 * pixelBudgetScale:F0}ms at {host.Engine.PixelWidth}x{host.Engine.PixelHeight})");
            Check(tAppend < 25 * pixelBudgetScale, $"Incremental append too slow: {tAppend}ms (limit {25 * pixelBudgetScale:F0}ms)");
            Check(tErase < 50 * pixelBudgetScale, $"Dirty-rect erase too slow: {tErase}ms (limit {50 * pixelBudgetScale:F0}ms)");
            Check(tPreview < 100 * pixelBudgetScale, $"Minimap preview too slow: {tPreview}ms (limit {100 * pixelBudgetScale:F0}ms)");
            Check(avgPreviewMs < 15.0, $"Preview pan/zoom too slow: {avgPreviewMs:F2}ms/frame (limit 15ms)");

            Console.WriteLine("  [PASS] TestRealUInkBenchmark");
        }

        private static void TestDirectCompositionHostPresent()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            Window window = null;
            GpuInkCanvasHost host = null;
            try
            {
                var inkCanvas = new System.Windows.Controls.InkCanvas
                {
                    Width = 480,
                    Height = 320,
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
                var chromeOverlay = new Border
                {
                    Width = 90,
                    Height = 70,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(135, 85, 0, 0),
                    Background = Brushes.Lime,
                    Visibility = Visibility.Collapsed
                };
                var root = new Grid();
                root.Children.Add(inkCanvas);
                root.Children.Add(chromeOverlay);
                window = new PerformanceTransparentWin
                {
                    Width = 520,
                    Height = 360,
                    Content = root,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Topmost = true,
                    Left = 40,
                    Top = 40
                };
                window.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Point firstScreenPoint = inkCanvas.PointToScreen(new Point(180, 120));
                bool verifyDesktopCompositing = ProbeDesktopCapture(window, firstScreenPoint);

                var first = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(80, 120, 0.5f),
                        new StylusPoint(280, 120, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Red,
                        Width = 12,
                        Height = 12,
                        IgnorePressure = true
                    });
                inkCanvas.Strokes.Add(first);
                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "DComp host attach failed");
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                Check(host.UsingDirectComposition,
                    $"Host did not activate DirectComposition (fallback={host.FallbackReason}, engine={host.Engine.LastFailureReason})");
                IntPtr mainWindowHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                Check(mainWindowHandle != IntPtr.Zero
                      && host.Engine.DirectCompositionTargetHandle == mainWindowHandle,
                    "DComp must present directly on the real application HWND");
                Check(FindWindow("InkCanvasForClass.GpuInkDCompOverlay.v1", null) == IntPtr.Zero,
                    "DComp presentation must not create a separate top-level overlay window");
                Check(host.Engine.DirectCompositionPresentCount >= 1,
                    "DComp path must call Present1 for the initial frame");
                Check(host.Engine.DirectCompositionTileCount == 1,
                    $"DComp without exclusions must stay on one full-screen tile, got {host.Engine.DirectCompositionTileCount}");
                Check(host.Engine.IsDirectCompositionVisible,
                    "DComp composition root must become visible after the first presented frame");
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                IntPtr hitWindow = WindowFromPoint(new NativePoint
                {
                    X = (int)Math.Round(firstScreenPoint.X),
                    Y = (int)Math.Round(firstScreenPoint.Y)
                });
                Check(GetAncestor(hitWindow, GaRoot) == mainWindowHandle,
                    "DComp ink must hit-test as the real application HWND, not a synthetic overlay");
                if (verifyDesktopCompositing)
                {
                    var firstScreen = SampleDesktopPixel(firstScreenPoint);
                    Check(firstScreen.R > 180 && firstScreen.R > firstScreen.G + 100
                          && firstScreen.R > firstScreen.B + 100,
                        $"DComp dry ink was not visible on the composited desktop at {firstScreenPoint}: " +
                        $"RGB=({firstScreen.R},{firstScreen.G},{firstScreen.B})");
                }
                chromeOverlay.Visibility = Visibility.Visible;
                root.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));
                Point chromePoint = chromeOverlay.PointToScreen(new Point(45, 35));
                IntPtr chromeHitWindow = WindowFromPoint(new NativePoint
                {
                    X = (int)Math.Round(chromePoint.X),
                    Y = (int)Math.Round(chromePoint.Y)
                });
                Check(GetAncestor(chromeHitWindow, GaRoot) == mainWindowHandle,
                    "DComp must not intercept toolbar/chrome hit testing with another HWND");
                host.SetOverlayExclusionProvider(() =>
                {
                    Point p0 = chromeOverlay.PointToScreen(new Point(0, 0));
                    Point p1 = chromeOverlay.PointToScreen(
                        new Point(chromeOverlay.ActualWidth, chromeOverlay.ActualHeight));
                    return new[]
                    {
                        new Int32Rect(
                            (int)Math.Round(p0.X),
                            (int)Math.Round(p0.Y),
                            Math.Max(1, (int)Math.Round(p1.X - p0.X)),
                            Math.Max(1, (int)Math.Round(p1.Y - p0.Y)))
                    };
                });
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(host.Engine.DirectCompositionTileCount > 1,
                    "DComp exclusions should split the surface into clipped tiles");
                if (verifyDesktopCompositing)
                {
                    var chromePixel = SampleDesktopPixel(firstScreenPoint);
                    Check(chromePixel.G > 180 && chromePixel.R < 80,
                        $"WPF chrome exclusion was not punched through the DComp tile clips: " +
                        $"RGB=({chromePixel.R},{chromePixel.G},{chromePixel.B})");
                }
                chromeOverlay.Visibility = Visibility.Collapsed;
                host.SetOverlayExclusionProvider(null);
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(host.Engine.DirectCompositionTileCount == 1,
                    "Removing DComp exclusions must restore a single full-screen tile");
                if (verifyDesktopCompositing)
                {
                    var restoredInk = SampleDesktopPixel(firstScreenPoint);
                    Check(restoredInk.R > 180 && restoredInk.R > restoredInk.G + 100,
                        "Removing the DComp tile exclusion did not restore ink visibility");
                }
                var smallPreview = Matrix.Identity;
                smallPreview.RotateAt(11, 180, 120);
                smallPreview.ScaleAt(1.12, 1.12, 180, 120);
                smallPreview.Translate(28, -16);
                host.SetPreviewTransform(smallPreview);
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Point movedSmall = smallPreview.Transform(new Point(180, 120));
                if (verifyDesktopCompositing)
                {
                    var smallAfter = SampleDesktopPixel(inkCanvas.PointToScreen(movedSmall));
                    var smallOld = SampleDesktopPixel(firstScreenPoint);
                    Check(smallAfter.R > 180 && smallAfter.R > smallAfter.G + 100,
                        $"Single-stroke dirty DComp preview did not paint the moved ink: " +
                        $"RGB=({smallAfter.R},{smallAfter.G},{smallAfter.B})");
                    bool oldStillRed = smallOld.R > 180
                        && smallOld.R > smallOld.G + 100
                        && smallOld.R > smallOld.B + 100;
                    Check(!oldStillRed,
                        $"Single-stroke dirty DComp preview left a trail at the old position: " +
                        $"RGB=({smallOld.R},{smallOld.G},{smallOld.B})");
                }
                host.ClearPreviewTransform(flushIfNeeded: true);
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                if (verifyDesktopCompositing)
                {
                    var restoredSmall = SampleDesktopPixel(firstScreenPoint);
                    Check(restoredSmall.R > 180 && restoredSmall.R > restoredSmall.G + 100,
                        "Clearing the single-stroke DComp preview did not restore the exact stroke position");
                    var topWindow = new Window
                    {
                        Owner = window,
                        Width = 90,
                        Height = 70,
                        Left = firstScreenPoint.X / VisualTreeHelper.GetDpi(window).DpiScaleX - 45,
                        Top = firstScreenPoint.Y / VisualTreeHelper.GetDpi(window).DpiScaleY - 35,
                        WindowStyle = WindowStyle.None,
                        ResizeMode = ResizeMode.NoResize,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Topmost = true,
                        Background = Brushes.Lime
                    };
                    topWindow.Show();
                    PumpDispatcher(TimeSpan.FromMilliseconds(80));
                    var topPixel = SampleDesktopPixel(firstScreenPoint);
                    Check(topPixel.G > 180 && topPixel.R < 80,
                        $"A later owned topmost window must stay above the DComp overlay: " +
                        $"RGB=({topPixel.R},{topPixel.G},{topPixel.B})");
                    topWindow.Close();
                    PumpDispatcher(TimeSpan.FromMilliseconds(80));
                }

                var liveStroke = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(300, 250, 0.5f),
                        new StylusPoint(400, 250, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Blue,
                        Width = 12,
                        Height = 12,
                        IgnorePressure = true
                    });
                Check(host.UpdateDirectCompositionLiveStrokes(new[] { liveStroke })
                      && Field<bool>(host, "_dcompLiveOverlayActive"),
                    "DComp live-stroke overlay failed to activate");
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                if (verifyDesktopCompositing)
                {
                    var livePixel = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(350, 250)));
                    Check(livePixel.B > 180 && livePixel.R < 80,
                        $"DComp live stroke was not composited: " +
                        $"RGB=({livePixel.R},{livePixel.G},{livePixel.B})");
                }
                liveStroke.StylusPoints = new StylusPointCollection
                {
                    new StylusPoint(300, 285, 0.5f),
                    new StylusPoint(400, 285, 0.5f)
                };
                Check(host.UpdateDirectCompositionLiveStrokes(new[] { liveStroke }),
                    "DComp live-stroke update failed");
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                if (verifyDesktopCompositing)
                {
                    var liveOld = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(350, 250)));
                    var liveMoved = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(350, 285)));
                    bool liveOldStillBlue = liveOld.B > 180 && liveOld.R < 80;
                    Check(!liveOldStillBlue && liveMoved.B > 180 && liveMoved.R < 80,
                        $"DComp live update left a trail or missed the new point: " +
                        $"old=({liveOld.R},{liveOld.G},{liveOld.B}) " +
                        $"new=({liveMoved.R},{liveMoved.G},{liveMoved.B})");
                }
                host.ClearDirectCompositionLiveOverlay();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(!Field<bool>(host, "_dcompLiveOverlayActive"),
                    "DComp live overlay did not clear");
                if (verifyDesktopCompositing)
                {
                    var liveCleared = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(350, 285)));
                    bool stillBlue = liveCleared.B > 180 && liveCleared.R < 80;
                    Check(!stillBlue, "Cleared DComp live stroke remained visible");
                }

                // Dense scenes use the DComp visual matrix for gesture previews instead
                // of allocating a WPF bitmap cache or re-presenting every frame.
                host.BeginBatchUpdate();
                for (int i = 0; i < 70; i++)
                {
                    inkCanvas.Strokes.Add(new Stroke(
                        new StylusPointCollection
                        {
                            new StylusPoint(40 + (i % 10) * 12, 180 + (i / 10) * 12, 0.5f),
                            new StylusPoint(55 + (i % 10) * 12, 180 + (i / 10) * 12, 0.5f)
                        },
                        new DrawingAttributes
                        {
                            Color = Colors.Black,
                            Width = 2,
                            Height = 2,
                            IgnorePressure = true
                        }));
                }
                host.EndBatchUpdate(flushImmediately: true);
                host.WarmPreviewCache();
                Check(Field<System.Windows.Media.Imaging.BitmapSource>(host, "_worldPreviewBitmap") == null,
                    "DComp preview must not allocate the WPF world bitmap cache");

                long presentsBeforePreview = host.Engine.DirectCompositionPresentCount;
                var pan = Matrix.Identity;
                pan.Translate(36, -18);
                host.SetPreviewTransform(pan);
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(host.HasPreviewTransform
                      && Field<bool>(host, "_dcompTexturePreviewActive")
                      && !Field<bool>(host, "_dcompVisualPreviewActive")
                      && host.VisualTransform == null
                      && host.Engine.DirectCompositionVisualTransform == System.Numerics.Matrix3x2.Identity,
                    "Dense DComp gesture must resample on the app GPU without a composition-visual transform");
                Check(host.Engine.DirectCompositionPresentCount > presentsBeforePreview,
                    "Dense DComp gesture must present GPU-resampled preview frames");
                if (verifyDesktopCompositing)
                {
                    var movedScreen = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(180 + 36, 120 - 18)));
                    Check(movedScreen.R > 180 && movedScreen.R > movedScreen.G + 100,
                        $"DComp visual pan was not composited at the moved position: " +
                        $"RGB=({movedScreen.R},{movedScreen.G},{movedScreen.B})");
                }

                host.BeginBatchUpdate();
                foreach (Stroke stroke in inkCanvas.Strokes)
                    stroke.Transform(pan, false);
                host.ClearPreviewTransform();
                host.EndBatchUpdate(flushImmediately: true);
                Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                      && !Field<bool>(host, "_dcompVisualPreviewActive")
                      && host.Engine.DirectCompositionPresentCount > presentsBeforePreview,
                    "DComp gesture settlement must replace the GPU preview with an exact frame");
                if (verifyDesktopCompositing)
                {
                    bool sawPreRoamFrame = false;
                    for (int sample = 0; sample < 40; sample++)
                    {
                        var stale = SampleDesktopPixel(firstScreenPoint);
                        if (stale.R > 180 && stale.R > stale.G + 100 && stale.R > stale.B + 100)
                        {
                            sawPreRoamFrame = true;
                            break;
                        }
                        System.Threading.Thread.Sleep(1);
                    }
                    Check(!sawPreRoamFrame,
                        "DComp roam settlement displayed the pre-roam frame at identity during handoff");
                    var exactAfterHandoff = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(180 + 36, 120 - 18)));
                    Check(exactAfterHandoff.R > 180 && exactAfterHandoff.R > exactAfterHandoff.G + 100,
                        $"DComp settle handoff did not show the exact moved frame: " +
                        $"RGB=({exactAfterHandoff.R},{exactAfterHandoff.G},{exactAfterHandoff.B})");
                }
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                var offscreenStroke = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(-180, 100, 0.5f),
                        new StylusPoint(-100, 100, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Blue,
                        Width = 16,
                        Height = 16,
                        IgnorePressure = true
                    });
                inkCanvas.Strokes.Add(offscreenStroke);
                host.FlushNow();

                var zoomIn = Matrix.Identity;
                zoomIn.ScaleAt(1.1, 1.1, 240, 160);
                host.SetPreviewTransform(zoomIn);
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));
                Check(Field<bool>(host, "_dcompTexturePreviewActive")
                      && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                      && host.Engine.DirectCompositionCoveredTileSkipCount > 0
                      && host.Engine.DirectCompositionResidentTileCount == 0,
                    "Dense zoom-in replaced the full-resolution viewport raster with a low-resolution world texture " +
                    $"or loaded unnecessary tiles: active={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                    $"world={Field<bool>(host, "_dcompTexturePreviewUsesWorld")} " +
                    $"coveredSkips={host.Engine.DirectCompositionCoveredTileSkipCount} " +
                    $"residents={host.Engine.DirectCompositionResidentTileCount} " +
                    $"dcomp={host.UsingDirectComposition} " +
                    $"reason={host.Engine.LastDirectCompositionFailure}");

                long buildsBeforeWorld = host.Engine.SceneCacheBuildCount;
                long worldBuildsBefore = host.Engine.DirectCompositionWorldPreviewBuildCount;
                byte[] viewportBitmapBeforeWorld = host.ReadBackPixels();
                var shrinkToReveal = Matrix.Identity;
                shrinkToReveal.ScaleAt(0.5, 0.5, 240, 160);
                host.SetPreviewTransform(shrinkToReveal);
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(260));
                Check(Field<bool>(host, "_dcompTexturePreviewActive")
                      && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                      && !Field<bool>(host, "_dcompExactPreviewActive"),
                    "Dense DComp zoom-out fell back to per-frame exact or world rendering: " +
                    $"texture={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                    $"world={Field<bool>(host, "_dcompTexturePreviewUsesWorld")} " +
                    $"exact={Field<bool>(host, "_dcompExactPreviewActive")} " +
                    $"dcomp={host.UsingDirectComposition} " +
                    $"presentSkipped={host.Engine.LastDirectCompositionPreviewMetrics.PresentSkipped} " +
                    $"reason={host.Engine.LastDirectCompositionFailure}");
                bool viewportLargerThanHalfScaleTile =
                    host.Engine.PixelWidth >= host.Engine.DirectCompositionTilePixelSize * 2
                    && host.Engine.PixelHeight >= host.Engine.DirectCompositionTilePixelSize * 2;
                Check(host.Engine.SceneCacheBuildCount == buildsBeforeWorld
                      && host.Engine.PreviewSceneSegmentCount == 0
                      && host.Engine.DirectCompositionWorldPreviewBuildCount == worldBuildsBefore
                      && (!viewportLargerThanHalfScaleTile
                          || host.Engine.DirectCompositionCoveredTileSkipCount > 0)
                      && host.Engine.DirectCompositionResidentTileCount > 0,
                    "Dense DComp zoom-out did not stay on cached LOD0 plus exterior tiles: " +
                    $"builds={host.Engine.SceneCacheBuildCount}/{buildsBeforeWorld} " +
                    $"previewSegs={host.Engine.PreviewSceneSegmentCount} " +
                    $"worldBuilds={host.Engine.DirectCompositionWorldPreviewBuildCount}/{worldBuildsBefore} " +
                    $"coveredSkips={host.Engine.DirectCompositionCoveredTileSkipCount} " +
                    $"residents={host.Engine.DirectCompositionResidentTileCount} " +
                    $"pending={host.Engine.DirectCompositionPendingTileCount} " +
                    $"size={host.Engine.PixelWidth}x{host.Engine.PixelHeight}");
                byte[] viewportBitmapAfterWorld = host.ReadBackPixels();
                Check(viewportBitmapBeforeWorld != null
                      && viewportBitmapAfterWorld != null
                      && viewportBitmapBeforeWorld.AsSpan().SequenceEqual(viewportBitmapAfterWorld),
                    "DComp exterior tile loading overwrote the current viewport bitmap generation");
                Point revealedPoint = shrinkToReveal.Transform(new Point(-140, 100));
                byte[] tilePixels = host.Engine.ReadBackDirectCompositionTilePixelsAt(
                    new Point(-140, 100), out Rect tileBounds);
                Check(tilePixels != null && !tileBounds.IsEmpty
                      && host.Engine.DirectCompositionResidentTileCount > 0,
                    "Dense zoom-out did not load the visible GPU tile containing off-screen ink");
                int tileSize = host.Engine.DirectCompositionTilePixelSize;
                float tileScale = tileSize / (float)tileBounds.Width;
                int tileX = (int)Math.Round((-140f - (float)tileBounds.Left) * tileScale);
                int tileY = (int)Math.Round((100f - (float)tileBounds.Top) * tileScale);
                var tilePixel = SamplePixel(tilePixels, tileSize, tileX, tileY);
                int tileAlphaPixels = 0;
                int tileMinX = tileSize, tileMinY = tileSize, tileMaxX = -1, tileMaxY = -1;
                for (int py = 0; py < tileSize; py++)
                {
                    for (int px = 0; px < tileSize; px++)
                    {
                        if (tilePixels[(py * tileSize + px) * 4 + 3] == 0) continue;
                        tileAlphaPixels++;
                        tileMinX = Math.Min(tileMinX, px);
                        tileMaxX = Math.Max(tileMaxX, px);
                        tileMinY = Math.Min(tileMinY, py);
                        tileMaxY = Math.Max(tileMaxY, py);
                    }
                }
                Check(tilePixel.A >= 200
                      && tilePixel.B >= 180
                      && tilePixel.B > tilePixel.R + 100,
                    "Loaded DComp GPU tile omitted off-screen ink: " +
                    $"local=({tileX},{tileY}) BGRA=({tilePixel.B},{tilePixel.G},{tilePixel.R},{tilePixel.A}) " +
                    $"alphaPixels={tileAlphaPixels} box=({tileMinX},{tileMinY})-({tileMaxX},{tileMaxY})");
                if (verifyDesktopCompositing)
                {
                    var revealedPixel = SampleDesktopPixel(
                        inkCanvas.PointToScreen(revealedPoint));
                    Check(revealedPixel.B >= 180
                          && revealedPixel.B > revealedPixel.R + 100,
                        "Zoom-out preview hid off-screen ink until pointer release: " +
                        $"at={revealedPoint} RGB=({revealedPixel.R},{revealedPixel.G},{revealedPixel.B})");
                }
                host.ClearPreviewTransform(flushIfNeeded: true);
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                var selection = new StrokeCollection { inkCanvas.Strokes[0], inkCanvas.Strokes[2] };
                Check(host.BeginSelectionPreview(selection),
                    "DComp host should prepare the existing selection preview bitmaps");
                Check(Field<bool>(host, "_dcompSelectionPreviewActive")
                      && host.Engine.IsDirectCompositionVisible
                      && host.VisualTransform == null,
                    "DComp selection preview must use temporary composition surfaces without hiding ink");
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                if (verifyDesktopCompositing)
                {
                    var selectionBefore = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(180 + 36, 120 - 18)));
                    Check(selectionBefore.R > 180 && selectionBefore.R > selectionBefore.G + 100,
                        $"DComp selection preview did not keep the selected stroke visible before dragging: " +
                        $"RGB=({selectionBefore.R},{selectionBefore.G},{selectionBefore.B})");
                }
                long presentsBeforeSelectionMove = host.Engine.DirectCompositionPresentCount;
                var selectionDelta = Matrix.Identity;
                selectionDelta.RotateAt(15, 240, 160);
                selectionDelta.ScaleAt(1.08, 1.08, 240, 160);
                selectionDelta.Translate(24, -12);
                // Exercise the exact BeginBatchUpdate/EndBatchUpdate wrapping used by
                // MoveCompositeSelection / ResizeCompositeSelectionByCorner / RotateCompositeSelection.
                host.BeginBatchUpdate();
                try
                {
                    host.UpdateSelectionPreview(selectionDelta);
                }
                finally
                {
                    host.EndBatchUpdate(flushImmediately: true);
                }
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(Field<bool>(host, "_dcompSelectionPreviewActive")
                      && host.Engine.DirectCompositionPresentCount > presentsBeforeSelectionMove
                      && host.Engine.DirectCompositionVisualTransform == System.Numerics.Matrix3x2.Identity
                      && host.Engine.DirectCompositionSelectionPreviewActive
                      && host.VisualTransform == null,
                    "DComp selection move/scale/rotate inside a batch must render live frames on the app GPU without stalling until pointer up");
                Point movedSelection = new Point(180 + 36, 120 - 18);
                movedSelection = selectionDelta.Transform(movedSelection);
                if (verifyDesktopCompositing)
                {
                    var selectionAfter = SampleDesktopPixel(
                        inkCanvas.PointToScreen(movedSelection));
                    Check(selectionAfter.R > 180 && selectionAfter.R > selectionAfter.G + 100,
                        $"DComp selection transform was not composited at {movedSelection}: " +
                        $"RGB=({selectionAfter.R},{selectionAfter.G},{selectionAfter.B})");
                }
                Check(host.CommitSelectionPreview(() =>
                {
                    foreach (Stroke selectedStroke in selection)
                        selectedStroke.Transform(selectionDelta, false);
                }), "DComp selection commit was rejected");
                long handoffsBeforeSelectionSettle = host.Engine.DirectCompositionHandoffCount;
                PumpDispatcher(TimeSpan.FromMilliseconds(760));
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(host.Engine.IsDirectCompositionVisible
                      && !Field<bool>(host, "_dcompSelectionPreviewActive")
                      && !host.IsSelectionPreviewHeld,
                    "Selection settlement must atomically restore the exact DComp swap chain");
                Check(host.Engine.DirectCompositionHandoffCount > handoffsBeforeSelectionSettle,
                    "Selection settlement must hand off to a fresh swap chain atomically");
                if (verifyDesktopCompositing)
                {
                    var settledSelection = SampleDesktopPixel(
                        inkCanvas.PointToScreen(movedSelection));
                    Check(settledSelection.R > 180 && settledSelection.R > settledSelection.G + 100,
                        "Committed selection stroke was not visible after DComp settlement");
                }

                Check(host.BeginSelectionPreview(new StrokeCollection { inkCanvas.Strokes[0] }),
                    "Second DComp selection preview failed to start");
                host.CancelSelectionPreview(restoreEngineVisual: true);
                Check(host.Engine.IsDirectCompositionVisible
                      && !Field<bool>(host, "_dcompSelectionPreviewActive"),
                    "Canceling selection preview must restore the main DComp swap chain");

                long oldPresenterInstance = host.Engine.DirectCompositionPresenterInstance;
                inkCanvas.Strokes.Clear();
                host.FlushNow();
                host.ReleaseEmptySurfaceNow();
                Check(!host.UsingDirectComposition
                      && host.Engine.DirectCompositionTargetHandle == IntPtr.Zero
                      && host.Engine.PixelWidth == 0,
                    "Clearing ink must release the DComp swap chain and composition target");

                inkCanvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(60, 60, 0.5f),
                        new StylusPoint(180, 60, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Blue,
                        Width = 10,
                        Height = 10,
                        IgnorePressure = true
                    }));
                host.FlushNow();
                Check(host.UsingDirectComposition
                      && host.Engine.DirectCompositionTargetHandle == mainWindowHandle
                      && host.Engine.DirectCompositionPresenterInstance != oldPresenterInstance,
                    "Drawing after clear must lazily recreate the DComp presenter");

                host.SetDirectCompositionPresenterKeepAlive(true);
                try
                {
                    long pinnedPresenterInstance =
                        host.Engine.DirectCompositionPresenterInstance;
                    IntPtr pinnedWetInkVisual =
                        host.Engine.DirectCompositionWetInkHost?.NativePointer
                        ?? IntPtr.Zero;
                    Check(!host.Engine.DirectCompositionCanvasContentCleared,
                        "Pinned presenter must still show its dry-ink content before clear");
                    inkCanvas.Strokes.Clear();
                    host.FlushNow();
                    host.ReleaseEmptySurfaceNow();
                    Check(host.UsingDirectComposition
                          && host.Engine.PixelWidth == 0
                          && host.Engine.DirectCompositionTargetHandle == mainWindowHandle
                          && host.Engine.DirectCompositionPresenterInstance
                              == pinnedPresenterInstance
                          && (host.Engine.DirectCompositionWetInkHost?.NativePointer
                              ?? IntPtr.Zero) == pinnedWetInkVisual,
                        "A pinned DComp presenter must survive clear so hosted WinRT keeps its shared visual host");
                    Check(host.Engine.DirectCompositionCanvasContentCleared,
                        "Clearing while the DComp presenter is pinned must detach the last dry-ink visual immediately");

                    inkCanvas.Strokes.Add(new Stroke(
                        new StylusPointCollection
                        {
                            new StylusPoint(60, 90, 0.5f),
                            new StylusPoint(180, 90, 0.5f)
                        },
                        new DrawingAttributes
                        {
                            Color = Colors.Red,
                            Width = 10,
                            Height = 10,
                            IgnorePressure = true
                        }));
                    host.FlushNow();
                    Check(host.UsingDirectComposition
                          && host.Engine.DirectCompositionTargetHandle == mainWindowHandle
                          && host.Engine.DirectCompositionPresenterInstance
                              == pinnedPresenterInstance
                          && !host.Engine.DirectCompositionCanvasContentCleared,
                        "Drawing after a pinned clear must reuse the existing DComp presenter");
                }
                finally
                {
                    host.SetDirectCompositionPresenterKeepAlive(false);
                }

                if (File.Exists(SampleUInkPath))
                {
                    var read = UInkReader.Read(SampleUInkPath,
                        new UInkReadOptions { MaterializeContent = false });
                    var proj = UInkPageProjection.Build(read, 1.0, 1.0, null, UInkConversion.BlockToStroke);
                    var page = proj.Pages[proj.CurrentPageDisplayIndex];
                    page.EnsureMaterialized();
                    window.Width = 1536;
                    window.Height = 864;
                    window.Left = 0;
                    window.Top = 0;
                    inkCanvas.Width = 1536;
                    inkCanvas.Height = 864;
                    PumpDispatcher(TimeSpan.FromMilliseconds(120));
                    inkCanvas.Strokes.Clear();
                    host.FlushNow();
                    inkCanvas.Strokes.Add(page.FinalStrokes);
                    host.FlushNow();
                    var warm = Matrix.Identity;
                    warm.Translate(0.01, 0.01);
                    host.SetPreviewTransform(warm);
                    host.FlushNow();
                    host.ClearPreviewTransform(flushIfNeeded: true);
                    PumpDispatcher(TimeSpan.FromMilliseconds(80));

                    double[] MeasurePreviewFrames(int count)
                    {
                        var times = new double[count];
                        for (int i = 0; i < count; i++)
                        {
                            var m = Matrix.Identity;
                            m.ScaleAt(
                                0.8 + i * 0.01,
                                0.8 + i * 0.01,
                                768,
                                432);
                            m.RotateAt(i * 0.5, 768, 432);
                            m.Translate(i * 2, -i);
                            long frameStart = Stopwatch.GetTimestamp();
                            host.SetPreviewTransform(m);
                            host.FlushNow();
                            times[i] = (Stopwatch.GetTimestamp() - frameStart)
                                * 1000.0 / Stopwatch.Frequency;
                        }
                        Array.Sort(times);
                        return times;
                    }

                    var previewTimes = MeasurePreviewFrames(20);
                    Console.WriteLine(
                        $"  [BENCH] DComp texture preview 4K: size={host.Engine.PixelWidth}x{host.Engine.PixelHeight} " +
                        $"p50={previewTimes[10]:F2}ms p95={previewTimes[19]:F2}ms " +
                        $"present={host.Engine.DirectCompositionPresentCount} " +
                        $"maxTilePlan={host.Engine.MaxDirectCompositionTilePlanMilliseconds:F2}ms " +
                        $"sceneIndex={host.Engine.LastDirectCompositionSceneIndexMilliseconds:F2}ms " +
                        $"textureActive={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                        $"exactActive={Field<bool>(host, "_dcompExactPreviewActive")} " +
                        $"dcomp={host.UsingDirectComposition} lastFail={host.Engine.LastFailureReason} " +
                        $"device={host.Engine.DeviceSummary}");
                    host.ClearPreviewTransform(flushIfNeeded: true);
                    host.SettleHeldPreviewNow();
                    host.FlushNow();
                    PumpDispatcher(TimeSpan.FromMilliseconds(100));

                    void PumpUntilTilesDrained()
                    {
                        for (int attempt = 0; attempt < 400; attempt++)
                        {
                            if (host.Engine.DirectCompositionPendingTileCount == 0)
                                break;
                            PumpDispatcher(TimeSpan.FromMilliseconds(40));
                        }
                    }

                    Matrix ZoomAtCenter(double scale)
                    {
                        var matrix = Matrix.Identity;
                        matrix.ScaleAt(scale, scale, 768, 432);
                        return matrix;
                    }

                    host.SetPreviewTransform(ZoomAtCenter(0.5));
                    host.FlushNow();
                    PumpUntilTilesDrained();
                    var firstShrinkKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    long firstShrinkBuilds = host.Engine.DirectCompositionTileBuildCount;
                    long firstShrinkUnloads = host.Engine.DirectCompositionTileUnloadCount;
                    Check(firstShrinkKeys.Count > 0
                          && host.Engine.DirectCompositionPendingTileCount == 0
                          && host.Engine.DirectCompositionTilePlanCount
                              == host.Engine.DirectCompositionResidentTileCount,
                        "Real UInk zoom-out did not finish its initial visible tile set");

                    host.SetPreviewTransform(ZoomAtCenter(0.3));
                    host.FlushNow();
                    PumpUntilTilesDrained();
                    var secondShrinkKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    long secondShrinkBuilds = host.Engine.DirectCompositionTileBuildCount;
                    Console.WriteLine(
                        $"  [BENCH] Real UInk DComp tiles: first={firstShrinkKeys.Count} " +
                        $"second={secondShrinkKeys.Count} maxPlan=" +
                        $"{host.Engine.MaxDirectCompositionTilePlanMilliseconds:F2}ms " +
                        $"sceneIndex={host.Engine.LastDirectCompositionSceneIndexMilliseconds:F2}ms " +
                        $"chunks={host.Engine.DirectCompositionSceneChunkCount} " +
                        $"chunkCells={host.Engine.DirectCompositionSceneChunkIndexCellCount} " +
                        $"chunkOverflow={host.Engine.DirectCompositionSceneChunkIndexOverflowCount}");
                    Check(host.Engine.DirectCompositionPendingTileCount == 0
                          && firstShrinkKeys.IsSubsetOf(secondShrinkKeys)
                          && host.Engine.DirectCompositionTileUnloadCount
                              == firstShrinkUnloads
                          && secondShrinkBuilds - firstShrinkBuilds
                              <= secondShrinkKeys.Count - firstShrinkKeys.Count,
                        "Real UInk continuous zoom-out recreated already-visible tiles");

                    host.SetPreviewTransform(ZoomAtCenter(0.15));
                    host.FlushNow();
                    PumpUntilTilesDrained();
                    var deepShrinkKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    long deepShrinkBuilds =
                        host.Engine.DirectCompositionTileBuildCount;
                    long deepCompacted =
                        host.Engine.DirectCompositionCompactedTileCount;
                    var deepMetrics =
                        host.Engine.LastDirectCompositionPreviewMetrics;
                    Console.WriteLine(
                        $"  [BENCH] Real UInk deep tiles: residents={deepShrinkKeys.Count} " +
                        $"visible={deepMetrics.VisibleTiles} compacted={deepCompacted} " +
                        $"compaction={deepMetrics.CompactionActive} " +
                        $"capacity={host.Engine.DirectCompositionTileCapacityReached} " +
                        $"unloads={host.Engine.DirectCompositionTileUnloadCount - firstShrinkUnloads}");
                    Check(host.Engine.DirectCompositionPendingTileCount == 0
                          && !host.Engine.DirectCompositionTileCapacityReached
                          && deepCompacted > 0
                          && host.Engine.DirectCompositionTileUnloadCount
                              > firstShrinkUnloads
                          && deepShrinkKeys.Count < secondShrinkKeys.Count,
                        "Deep real UInk zoom-out hit the resident cap, skipped compaction, " +
                        "or failed to reduce mixed-level tiles");

                    host.SetPreviewTransform(ZoomAtCenter(0.75));
                    host.FlushNow();
                    PumpDispatcher(TimeSpan.FromMilliseconds(80));
                    Check(host.Engine.DirectCompositionTileUnloadCount
                              > firstShrinkUnloads
                          && host.Engine.DirectCompositionTileBuildCount
                              == deepShrinkBuilds
                          && host.Engine.DirectCompositionResidentTileCount > 0,
                        "Real UInk zoom-in did not unload only the overflowed tiles");
                    host.ClearPreviewTransform(flushIfNeeded: true);
                    Console.WriteLine(
                        "  [BENCH] " +
                        host.FormatZoomDiagSessionSummary("real-uin-zoom"));
                    PumpDispatcher(TimeSpan.FromMilliseconds(80));
                }

                Console.WriteLine("  [PASS] TestDirectCompositionHostPresent");
            }
            finally
            {
                host?.Dispose();
                try { window?.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestPresentationPolicy()
        {
            var win7 = new Version(6, 1);
            foreach (string mode in new[] { null, "dcomp", "d3dimage", "bitmap" })
            {
                Check(GpuInkD3D11Engine.ResolvePreferWriteableBitmapPresentFor(win7, mode),
                    $"Windows 7 must always use WriteableBitmap (mode={mode ?? "auto"})");
                Check(!GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(win7, mode),
                    $"Windows 7 must never enable DirectComposition (mode={mode ?? "auto"})");
            }
            Check(GpuInkD3D11Engine.ResolvePreferNativeHwndPresentationFor(win7, null),
                "Windows 7 should use the native HWND D3D11 swap-chain path by default");
            Check(GpuInkD3D11Engine.ResolvePreferNativeHwndPresentationFor(win7, "hwnd"),
                "Explicit hwnd mode should enable the native HWND path on Windows 7");
            Check(!GpuInkD3D11Engine.ResolvePreferNativeHwndPresentationFor(win7, "bitmap"),
                "Explicit bitmap mode must keep the WPF fallback");
            Check(!GpuInkD3D11Engine.ResolvePreferNativeHwndPresentationFor(win7, "d3dimage"),
                "Explicit d3dimage mode must disable the native HWND path");

            var win8Plus = new Version(10, 0);
            Check(GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(win8Plus, null),
                "Windows 8+ should default to DirectComposition");
            Check(!GpuInkD3D11Engine.ResolvePreferWriteableBitmapPresentFor(win8Plus, null),
                "Windows 8+ auto mode should not bypass GPU presentation");
            Check(!GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(win8Plus, "d3dimage"),
                "Explicit d3dimage mode must disable DirectComposition");
            Check(!GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(win8Plus, "bitmap"),
                "Explicit bitmap mode must disable DirectComposition");
            Check(GpuInkD3D11Engine.ResolvePreferNativeHwndPresentationFor(win8Plus, null),
                "Windows 8+ should retain the native HWND fallback when DComp fails");
            Check(!GpuInkD3D11Engine.ResolvePreferDirectCompositionPresentFor(win8Plus, "hwnd"),
                "Explicit hwnd mode must bypass DirectComposition");
            long passThroughStyle =
                Ink_Canvas.Ink.Composition.NativeCompositionWindow.ResolveExStyleForHitTesting(
                    0x00200080, captureWholeClient: false, canvasHitTestEnabled: false);
            Check((passThroughStyle & 0x00080020) == 0x00080020,
                "Passive native composition window must carry both WS_EX_TRANSPARENT and WS_EX_LAYERED");
            long inputCaptureStyle =
                Ink_Canvas.Ink.Composition.NativeCompositionWindow.ResolveExStyleForHitTesting(
                    0x082800A8, captureWholeClient: true, canvasHitTestEnabled: false);
            Check((inputCaptureStyle & 0x00080020) == 0,
                "WinRT input capture must remove both transparent and layered styles");
            Console.WriteLine("  [PASS] TestPresentationPolicy");
        }

        private static void TestBackgroundPatternRasterizer()
        {
            const int width = 48;
            const int height = 48;
            byte[] solid = GpuInkBackgroundPattern.CreatePremultipliedBgra(
                width, height, new Vortice.Mathematics.Color4(0.1f, 0.2f, 0.3f, 1f),
                0, 1.0, 1.0);
            byte[] grid = GpuInkBackgroundPattern.CreatePremultipliedBgra(
                width, height, new Vortice.Mathematics.Color4(0.1f, 0.2f, 0.3f, 1f),
                2, 1.0, 1.0);
            Check(solid.Length == width * height * 4 && grid.Length == solid.Length,
                "Background rasterizer returned an unexpected buffer length");
            int differing = 0;
            for (int i = 0; i < solid.Length; i += 4)
            {
                if (solid[i] != grid[i] || solid[i + 1] != grid[i + 1]
                    || solid[i + 2] != grid[i + 2] || solid[i + 3] != grid[i + 3])
                {
                    differing++;
                }
                Check(solid[i + 3] == 255 && grid[i + 3] == 255,
                    "Opaque background rasterization must preserve alpha=255");
            }
            Check(differing > width,
                "Grid pattern must draw visible detail over the solid background");
            byte[] transparent = GpuInkBackgroundPattern.CreatePremultipliedBgra(
                8, 8, new Vortice.Mathematics.Color4(1f, 1f, 1f, 0f),
                0, 1.0, 1.0);
            for (int i = 0; i < transparent.Length; i++)
                Check(transparent[i] == 0,
                    "Transparent solid background must stay premultiplied-zero");
            Console.WriteLine("  [PASS] TestBackgroundPatternRasterizer");
        }

        private static T Field<T>(object target, string name) =>
            (T)target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .GetValue(target);

        private static void PumpDispatcher(TimeSpan duration)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = duration
            };
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static (byte R, byte G, byte B) SampleDesktopPixel(Point screenPoint)
        {
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero)
                throw new InvalidOperationException("GetDC(NULL) failed while sampling DComp output");
            try
            {
                uint color = GetPixel(hdc, (int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y));
                if (color == 0xFFFFFFFF)
                    throw new InvalidOperationException("GetPixel failed while sampling DComp output");
                return (
                    (byte)(color & 0xFF),
                    (byte)((color >> 8) & 0xFF),
                    (byte)((color >> 16) & 0xFF));
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, hdc);
            }
        }

        private static bool ProbeDesktopCapture(Window owner, Point screenPoint)
        {
            if (owner == null)
                return false;
            Window probe = null;
            try
            {
                var dpi = VisualTreeHelper.GetDpi(owner);
                probe = new Window
                {
                    Owner = owner,
                    Width = 36,
                    Height = 36,
                    Left = screenPoint.X / dpi.DpiScaleX - 18,
                    Top = screenPoint.Y / dpi.DpiScaleY - 18,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = true,
                    Background = Brushes.Lime
                };
                probe.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(60));
                var sample = SampleDesktopPixel(screenPoint);
                return sample.G > 180 && sample.R < 80;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { probe?.Close(); } catch { }
                PumpDispatcher(TimeSpan.FromMilliseconds(40));
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

        private const uint GaRoot = 2;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        private const uint GwHwndPrev = 3;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        private static bool IsWindowAbove(IntPtr upper, IntPtr lower)
        {
            IntPtr current = lower;
            for (int i = 0; i < 4096; i++)
            {
                current = GetWindow(current, GwHwndPrev);
                if (current == IntPtr.Zero)
                    return false;
                if (current == upper)
                    return true;
            }
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(NativePoint point);

        private static void TestClearAndRestoreInWriteableBitmapModeForcesVisualRedrawAndPixels()
        {
            bool savedPrefer = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = true;
            try
            {
                var inkCanvas = new System.Windows.Controls.InkCanvas { Width = 400, Height = 300 };
                inkCanvas.Measure(new Size(400, 300));
                inkCanvas.Arrange(new Rect(0, 0, 400, 300));

                var host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive && !host.UsingD3DImage,
                    "Host must attach using WriteableBitmap path when PreferWriteableBitmapPresent=true");

                var desktopStroke = new Stroke(
                    new StylusPointCollection { new StylusPoint(60, 120, 0.5f), new StylusPoint(260, 120, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 14, Height = 14, IgnorePressure = true });
                var boardStroke = new Stroke(
                    new StylusPointCollection { new StylusPoint(150, 40, 0.5f), new StylusPoint(150, 240, 0.5f) },
                    new DrawingAttributes { Color = Colors.Blue, Width = 14, Height = 14, IgnorePressure = true });

                // 1. Desktop annotation
                inkCanvas.Strokes.Add(desktopStroke);
                host.FlushNow();
                var wb = host.Engine.OutputImageSource as System.Windows.Media.Imaging.WriteableBitmap;
                Check(wb != null, "OutputImageSource must be a WriteableBitmap");
                var pDesk = SampleWriteableBitmap(wb, 400, 160, 120);
                Check(pDesk.A >= 250 && pDesk.R >= 240,
                    $"Desktop stroke must be painted red in WriteableBitmap, got BGRA=({pDesk.B},{pDesk.G},{pDesk.R},{pDesk.A})");

                // 2. Enter whiteboard (batched clear + board stroke)
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Clear();
                inkCanvas.Strokes.Add(boardStroke);
                host.EndBatchUpdate(flushImmediately: true);
                var pBoardDesk = SampleWriteableBitmap(wb, 400, 220, 120);
                var pBoard = SampleWriteableBitmap(wb, 400, 150, 200);
                Check(pBoardDesk.A == 0 && pBoard.A >= 250 && pBoard.B >= 240,
                    $"Whiteboard stroke must replace desktop stroke, desk=({pBoardDesk.A}), board=({pBoard.B},{pBoard.G},{pBoard.R},{pBoard.A})");

                // 3. Exit whiteboard (batched clear + restore desktop stroke)
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Clear();
                inkCanvas.Strokes.Add(desktopStroke);
                host.EndBatchUpdate(flushImmediately: true);

                Check(host.IsActive && !host.UsingD3DImage,
                    "Host must stay active on WriteableBitmap path after exiting whiteboard");
                var gpuBack = SampleHostPixel(host, 400, 160, 120);
                var wbAfter = host.Engine.OutputImageSource as System.Windows.Media.Imaging.WriteableBitmap;
                Check(wbAfter != null, "OutputImageSource must remain a WriteableBitmap after exiting whiteboard");
                var pWbAfter = SampleWriteableBitmap(wbAfter, 400, 160, 120);
                var pWbBoardCleared = SampleWriteableBitmap(wbAfter, 400, 150, 200);
                Check(gpuBack.A >= 250 && gpuBack.R >= 240,
                    $"Desktop stroke must be present in GPU target after whiteboard exit, got BGRA=({gpuBack.B},{gpuBack.G},{gpuBack.R},{gpuBack.A})");
                Check(pWbAfter.A >= 250 && pWbAfter.R >= 240 && pWbBoardCleared.A == 0,
                    $"Desktop stroke must be visibly present in WriteableBitmap after whiteboard exit, desk=({pWbAfter.B},{pWbAfter.G},{pWbAfter.R},{pWbAfter.A}), oldBoardA={pWbBoardCleared.A}");

                // 4. Verify Dispose/Detach restores InkPresenter.Renderer.Strokes and Opacity
                host.Dispose();
                var bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                var presenter = typeof(System.Windows.Controls.InkCanvas).GetField("_inkPresenter", bf)?.GetValue(inkCanvas) as InkPresenter;
                var renderer = typeof(InkPresenter).GetField("_renderer", bf)?.GetValue(presenter);
                var rendererStrokes = renderer?.GetType().GetProperty("Strokes", bf)?.GetValue(renderer) as StrokeCollection;
                Check(ReferenceEquals(rendererStrokes, inkCanvas.Strokes) && presenter?.Opacity == 1.0,
                    "Dispose/Detach must restore InkPresenter._renderer.Strokes and Opacity=1");

                Console.WriteLine($"  [PASS] TestClearAndRestoreInWriteableBitmapModeForcesVisualRedrawAndPixels ({(GpuInkD3D11Engine.FeatureLevelsOverride != null ? "SM4.0" : "SM5.0")})");
            }
            finally
            {
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedPrefer;
            }
        }

        private static (byte B, byte G, byte R, byte A) SampleWriteableBitmap(
            System.Windows.Media.Imaging.WriteableBitmap wb, int dipWidth, int x, int y)
        {
            byte[] px = new byte[4];
            double scale = wb.PixelWidth / (double)dipWidth;
            int pxX = Math.Clamp((int)Math.Round(x * scale), 0, wb.PixelWidth - 1);
            int pxY = Math.Clamp((int)Math.Round(y * scale), 0, wb.PixelHeight - 1);
            wb.CopyPixels(new Int32Rect(pxX, pxY, 1, 1), px, 4, 0);
            return (px[0], px[1], px[2], px[3]);
        }

        private static void TestRecoveryFlagsAndPreservedD3D9Failure()
        {
            using var engine = GpuInkD3D11Engine.TryCreate();
            Check(engine != null && engine.IsHealthy, "D3D11 engine should initialize");
            Check(engine.EnsureSurfaceSize(200, 120), "EnsureSurfaceSize(200,120) should succeed");

            var bf = BindingFlags.Instance | BindingFlags.NonPublic;
            var engineType = typeof(GpuInkD3D11Engine);
            var needsRedrawField = engineType.GetField("_needsFullRedrawAfterRecovery", bf);
            var d3d9FailedField = engineType.GetField("_d3d9BridgeFailed", bf);
            var d3d9BridgeField = engineType.GetField("_d3d9Bridge", bf);
            var releaseAllMethod = engineType.GetMethod("ReleaseAllResources", bf);
            var initMethod = engineType.GetMethod("Initialize", bf, null, new[] { typeof(bool) }, null);

            Check(needsRedrawField != null && d3d9FailedField != null && d3d9BridgeField != null
                && releaseAllMethod != null && initMethod != null,
                "Expected internal recovery members on GpuInkD3D11Engine");

            var stroke = new Stroke(
                new StylusPointCollection { new StylusPoint(20, 60, 0.5f), new StylusPoint(160, 60, 0.5f) },
                new DrawingAttributes { Color = Colors.Green, Width = 8, Height = 8, IgnorePressure = true });
            var entry = GpuStrokeCacheEntry.Build(stroke);

            needsRedrawField.SetValue(engine, true);
            engine.RenderFull(new[] { (stroke, entry) }, 1f, 1f);
            Check(!engine.ConsumeNeedsFullRedraw(),
                "RenderFull must clear _needsFullRedrawAfterRecovery after presenting");

            d3d9FailedField.SetValue(engine, true);
            releaseAllMethod.Invoke(engine, null);
            bool reinitOk = (bool)initMethod.Invoke(engine, new object[] { true });
            Check(reinitOk && engine.IsHealthy, "Initialize(preserveD3D9Failure: true) must succeed");
            Check(!engine.UsingD3DImage && d3d9BridgeField.GetValue(engine) == null,
                "Initialize(preserveD3D9Failure: true) must not recreate D3D9Ex bridge when _d3d9BridgeFailed is true");

            Console.WriteLine($"  [PASS] TestRecoveryFlagsAndPreservedD3D9Failure ({(GpuInkD3D11Engine.FeatureLevelsOverride != null ? "SM4.0" : "SM5.0")})");
        }

        private static void TestDirectCompositionVideoLayerBelowInkAndReadback()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            Window window = null;
            GpuInkCanvasHost host = null;
            ID3D11Device sourceDevice = null;
            try
            {
                var inkCanvas = new System.Windows.Controls.InkCanvas
                {
                    Width = 480,
                    Height = 320,
                    Background = Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
                var root = new Grid();
                root.Children.Add(inkCanvas);
                window = new PerformanceTransparentWin
                {
                    Width = 520,
                    Height = 360,
                    Content = root,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Topmost = true,
                    Left = 60,
                    Top = 60
                };
                inkCanvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(80, 120, 0.5f),
                        new StylusPoint(280, 120, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Red,
                        Width = 12,
                        Height = 12,
                        IgnorePressure = true
                    }));
                window.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "Video layer GPU host attach failed");
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                Check(host.UsingDirectComposition, "Video layer requires the DirectComposition host");
                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                int outputWidth = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
                int outputHeight = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));

                DriverType driver = host.IsHardware ? DriverType.Hardware : DriverType.Warp;
                sourceDevice = D3D11.D3D11CreateDevice(
                    driver,
                    DeviceCreationFlags.BgraSupport,
                    null);
                Check(sourceDevice != null, "Could not create camera test D3D11 device");
                using ID3D11Texture2D sharedTexture = sourceDevice.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = 64,
                        Height = 64,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                        MiscFlags = ResourceOptionFlags.Shared
                    });
                using (ID3D11RenderTargetView rtv = sourceDevice.CreateRenderTargetView(sharedTexture))
                {
                    ID3D11DeviceContext context = sourceDevice.ImmediateContext;
                    context.ClearRenderTargetView(
                        rtv, new Vortice.Mathematics.Color4(0f, 1f, 0f, 1f));
                    context.Flush();
                }
                using var dxgiResource = sharedTexture.QueryInterface<IDXGIResource>();
                IntPtr sharedHandle = dxgiResource.SharedHandle;
                Check(sharedHandle != IntPtr.Zero, "Shared video texture did not expose a DXGI handle");
                Check(host.SetDirectCompositionVideoTransform(
                        new System.Numerics.Matrix3x2(
                            (float)(inkCanvas.ActualWidth * dpi.DpiScaleX / outputWidth), 0,
                            0, (float)(inkCanvas.ActualHeight * dpi.DpiScaleY / outputHeight), 0, 0)),
                    "D3D11 video layer failed to apply its transform");
                Check(host.SetDirectCompositionVideoVisible(true),
                    "D3D11 video layer failed to become visible");
                Check(host.PresentDirectCompositionVideoFrame(
                        sharedHandle, 64, 64, outputWidth, outputHeight),
                    "D3D11 video layer failed to open/present the camera frame: "
                    + host.Engine.LastFailureReason);
                PumpDispatcher(TimeSpan.FromMilliseconds(80));

                var readback = host.CaptureDirectCompositionVideoFrame();
                Check(readback != null && readback.PixelWidth == 64 && readback.PixelHeight == 64,
                    "D3D11 camera readback did not return the presented frame");
                var converted = new FormatConvertedBitmap(
                    readback, PixelFormats.Bgra32, null, 0);
                byte[] pixels = new byte[64 * 64 * 4];
                converted.CopyPixels(pixels, 64 * 4, 0);
                int center = (32 * 64 + 32) * 4;
                Check(pixels[center + 1] > 200
                      && pixels[center] < 40
                      && pixels[center + 2] < 40,
                    $"D3D11 camera readback pixel mismatch: B={pixels[center]}, G={pixels[center + 1]}, R={pixels[center + 2]}");
                var outputReadback = host.CaptureDirectCompositionVideoOutputFrame();
                Check(outputReadback != null
                      && outputReadback.PixelWidth == outputWidth
                      && outputReadback.PixelHeight == outputHeight,
                    "D3D11 camera output readback did not match the full-window staging surface");
                byte[] outputPixels = new byte[outputWidth * outputHeight * 4];
                outputReadback.CopyPixels(outputPixels, outputWidth * 4, 0);
                int outputCenter = ((outputHeight / 2) * outputWidth + outputWidth / 2) * 4;
                Check(outputPixels[outputCenter + 1] > 200
                      && outputPixels[outputCenter] < 40
                      && outputPixels[outputCenter + 2] < 40,
                    $"D3D11 camera shader did not scale across the output surface: " +
                    $"B={outputPixels[outputCenter]}, G={outputPixels[outputCenter + 1]}, R={outputPixels[outputCenter + 2]}");

                Point cameraPoint = inkCanvas.PointToScreen(new Point(350, 240));
                Point inkPoint = inkCanvas.PointToScreen(new Point(180, 120));
                bool verifyDesktop = ProbeDesktopCapture(window, cameraPoint);
                if (verifyDesktop)
                {
                    var cameraPixel = SampleDesktopPixel(cameraPoint);
                    var topLeftPixel = SampleDesktopPixel(
                        inkCanvas.PointToScreen(new Point(12, 12)));
                    object presenter = typeof(GpuInkD3D11Engine)
                        .GetField("_dcompPresenter",
                            BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(host.Engine);
                    string presenterState = presenter == null
                        ? "null"
                        : $"videoVisible={Field<bool>(presenter, "_videoVisible")} " +
                          $"hasSwapChain={Field<IDXGISwapChain1>(presenter, "_videoSwapChain") != null} " +
                          $"rootAttached={Field<bool>(presenter, "_rootAttached")} " +
                          $"transform={Field<System.Numerics.Matrix3x2>(presenter, "_videoAppliedTransform")}";
                    Check(cameraPixel.G > 180 && cameraPixel.R < 80 && cameraPixel.B < 80,
                        $"D3D11 camera frame was not visible in the main window: " +
                        $"RGB=({cameraPixel.R},{cameraPixel.G},{cameraPixel.B}) " +
                        $"topLeft=({topLeftPixel.R},{topLeftPixel.G},{topLeftPixel.B}) {presenterState}");
                    var inkPixel = SampleDesktopPixel(inkPoint);
                    Check(inkPixel.R > 180 && inkPixel.G < 100 && inkPixel.B < 100,
                        $"Dry ink was not composited above the camera layer: RGB=({inkPixel.R},{inkPixel.G},{inkPixel.B})");
                }

                byte[] yuy2 = new byte[64 * 64 * 2];
                for (int i = 0; i < yuy2.Length; i++)
                    yuy2[i] = 128;
                GCHandle yuy2Handle = GCHandle.Alloc(yuy2, GCHandleType.Pinned);
                try
                {
                    Check(host.PresentNativeVideoFrame(
                            yuy2Handle.AddrOfPinnedObject(),
                            64,
                            64,
                            64 * 2,
                            GpuVideoPixelFormat.Yuy2,
                            topDown: true,
                            outputWidth,
                            outputHeight),
                        "D3D11 YUY2 camera frame upload failed: "
                        + host.Engine.LastFailureReason);
                    PumpDispatcher(TimeSpan.FromMilliseconds(40));
                    var yuy2Readback = host.CaptureDirectCompositionVideoFrame();
                    Check(yuy2Readback != null,
                        "D3D11 YUY2 camera source readback failed");
                    var yuy2Converted = new FormatConvertedBitmap(
                        yuy2Readback, PixelFormats.Bgra32, null, 0);
                    byte[] yuy2Pixels = new byte[64 * 64 * 4];
                    yuy2Converted.CopyPixels(yuy2Pixels, 64 * 4, 0);
                    int yuy2Center = (32 * 64 + 32) * 4;
                    Check(yuy2Pixels[yuy2Center] is > 100 and < 170
                          && yuy2Pixels[yuy2Center + 1] is > 100 and < 170
                          && yuy2Pixels[yuy2Center + 2] is > 100 and < 170,
                        "D3D11 YUY2 conversion returned an unexpected center pixel: " +
                        $"{yuy2Pixels[yuy2Center]},{yuy2Pixels[yuy2Center + 1]}," +
                        $"{yuy2Pixels[yuy2Center + 2]}");

                    var yuy2Output = host.CaptureDirectCompositionVideoOutputFrame();
                    Check(yuy2Output != null
                          && yuy2Output.PixelWidth == outputWidth
                          && yuy2Output.PixelHeight == outputHeight,
                        "D3D11 YUY2 output readback failed");
                    byte[] yuy2OutputPixels = new byte[outputWidth * outputHeight * 4];
                    yuy2Output.CopyPixels(
                        yuy2OutputPixels, outputWidth * 4, 0);
                    int yuy2OutputCenter =
                        ((outputHeight / 2) * outputWidth + outputWidth / 2) * 4;
                    Check(yuy2OutputPixels[yuy2OutputCenter] is > 100 and < 170
                          && yuy2OutputPixels[yuy2OutputCenter + 1] is > 100 and < 170
                          && yuy2OutputPixels[yuy2OutputCenter + 2] is > 100 and < 170,
                        "D3D11 YUY2 scaled output returned an unexpected center pixel");
                }
                finally
                {
                    yuy2Handle.Free();
                }

                // Exercise the actual VMR9 allocator shared-output path used by DirectShow.
                using (var allocator =
                       new WPFMediaKit.DirectShow.MediaPlayers.Vmr9Allocator())
                {
                    allocator.EnableSharedTextureOutput = true;
                    var ensure = typeof(WPFMediaKit.DirectShow.MediaPlayers.Vmr9Allocator)
                        .GetMethod("EnsureSharedOutputTexture",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                    Check(ensure != null && (bool)ensure.Invoke(allocator, new object[] { 64, 64 }),
                        "VMR9 allocator did not create its shared D3D9Ex output texture");
                    IntPtr vmrSharedHandle = (IntPtr)typeof(
                            WPFMediaKit.DirectShow.MediaPlayers.Vmr9Allocator)
                        .GetField("m_sharedOutputHandle",
                            BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(allocator);
                    Check(vmrSharedHandle != IntPtr.Zero
                          && host.PresentDirectCompositionVideoFrame(
                              vmrSharedHandle, 64, 64, outputWidth, outputHeight),
                        "D3D11/DComp could not open the VMR9 shared camera texture");
                }

                host.ClearDirectCompositionVideo();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));
            }
            finally
            {
                sourceDevice?.Dispose();
                host?.Dispose();
                try { window?.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestD3D11MultiMouseCursorOverlay()
        {
            byte[] straight = { 255, 128, 64, 128, 200, 100, 50, 0, 12, 34, 56, 255 };
            byte[] premul = D3D11MultiMouseCursorOverlay.PremultiplyBgra(straight);
            Check(premul[0] == 128 && premul[1] == 64 && premul[2] == 32 && premul[3] == 128,
                $"Unexpected half-alpha premultiply: ({premul[0]},{premul[1]},{premul[2]},{premul[3]})");
            Check(premul[4] == 0 && premul[5] == 0 && premul[6] == 0 && premul[7] == 0,
                $"Expected zero RGB for alpha=0: ({premul[4]},{premul[5]},{premul[6]},{premul[7]})");
            Check(premul[8] == 12 && premul[9] == 34 && premul[10] == 56 && premul[11] == 255,
                $"Expected unchanged RGB for alpha=255: ({premul[8]},{premul[9]},{premul[10]},{premul[11]})");

            using var overlay = D3D11MultiMouseCursorOverlay.TryCreate(CursorImage.Arrow);
            Check(overlay != null && overlay.IsActive, "D3D11MultiMouseCursorOverlay failed to initialize");
            Check(overlay.OverlayHandle != IntPtr.Zero, "Overlay HWND must be valid");
            Check(!overlay.IsVisible, "Overlay must start cloaked/hidden to prevent entry flash");

            overlay.SetCursorPosition(1, 300, 200);
            overlay.SetCursorPosition(2, 600, 400);
            Check(overlay.ActiveCursorCount == 2, $"Expected 2 active cursor visuals, got {overlay.ActiveCursorCount}");

            overlay.Flush();
            overlay.SetVisible(true);
            Check(overlay.IsVisible, "Overlay must become visible after SetVisible(true)");

            // Redundant same-position update must stay stable.
            overlay.SetCursorPosition(1, 300, 200);
            overlay.SetCursorPosition(1, 350, 220);
            overlay.Flush();
            Check(overlay.IsActive, "Overlay must remain healthy after position updates and Commit");

            overlay.SetVisible(false);
            Check(!overlay.IsVisible, "Overlay must hide after SetVisible(false)");

            overlay.ClearCursors();
            Check(overlay.ActiveCursorCount == 0 && !overlay.IsVisible,
                "ClearCursors must remove all visuals and hide overlay");

            Console.WriteLine($"  [PASS] TestD3D11MultiMouseCursorOverlay (hw={overlay.IsHardware})");
        }

        private static void TestNativeHwndYuy2VideoLayerReadback()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedNative = GpuInkD3D11Engine.PreferNativeHwndPresentation;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = false;
            GpuInkD3D11Engine.PreferNativeHwndPresentation = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            Window window = null;
            GpuInkCanvasHost host = null;
            GCHandle yuy2Handle = default;
            try
            {
                var inkCanvas = new System.Windows.Controls.InkCanvas
                {
                    Width = 320,
                    Height = 200,
                    Background = Brushes.Transparent
                };
                var root = new Grid();
                root.Children.Add(inkCanvas);
                window = new PerformanceTransparentWin
                {
                    Width = 340,
                    Height = 240,
                    Content = root,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 80,
                    Top = 80
                };
                window.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(80));
                host = GpuInkCanvasHost.TryAttach(
                    inkCanvas,
                    new System.Windows.Interop.WindowInteropHelper(window).Handle);
                Check(host != null && host.IsActive, "HWND video host attach failed");
                host.FlushNow();
                PumpDispatcher(TimeSpan.FromMilliseconds(50));
                Check(host.Engine.UsingNativeHwndPresentation,
                    "Expected native HWND presenter when DComp is disabled");

                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                int outputWidth = Math.Max(
                    1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
                int outputHeight = Math.Max(
                    1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
                byte[] yuy2 = new byte[64 * 64 * 2];
                Array.Fill(yuy2, (byte)128);
                yuy2Handle = GCHandle.Alloc(yuy2, GCHandleType.Pinned);

                Check(host.SetNativeVideoVisible(true),
                    "HWND video layer could not become visible");
                Check(host.SetNativeVideoTransform(System.Numerics.Matrix3x2.Identity),
                    "HWND video layer could not accept the identity transform");
                Check(host.PresentNativeVideoFrame(
                        yuy2Handle.AddrOfPinnedObject(),
                        64,
                        64,
                        64 * 2,
                        GpuVideoPixelFormat.Yuy2,
                        topDown: true,
                        outputWidth,
                        outputHeight),
                    "HWND YUY2 video upload failed: " + host.Engine.LastFailureReason);
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                var source = host.CaptureNativeVideoFrame();
                Check(source != null, "HWND YUY2 source readback failed");
                var sourceBgra = new FormatConvertedBitmap(
                    source, PixelFormats.Bgra32, null, 0);
                byte[] sourcePixels = new byte[64 * 64 * 4];
                sourceBgra.CopyPixels(sourcePixels, 64 * 4, 0);
                int sourceCenter = (32 * 64 + 32) * 4;
                Check(sourcePixels[sourceCenter] is > 100 and < 170
                      && sourcePixels[sourceCenter + 1] is > 100 and < 170
                      && sourcePixels[sourceCenter + 2] is > 100 and < 170,
                    "HWND YUY2 source conversion produced an unexpected color");

                var output = host.CaptureNativeVideoOutputFrame();
                Check(output != null
                      && output.PixelWidth == outputWidth
                      && output.PixelHeight == outputHeight,
                    "HWND YUY2 output readback failed");
                var outputBgra = new FormatConvertedBitmap(
                    output, PixelFormats.Bgra32, null, 0);
                byte[] outputPixels = new byte[outputWidth * outputHeight * 4];
                outputBgra.CopyPixels(outputPixels, outputWidth * 4, 0);
                int outputCenter =
                    ((outputHeight / 2) * outputWidth + outputWidth / 2) * 4;
                Check(outputPixels[outputCenter] is > 100 and < 170
                      && outputPixels[outputCenter + 1] is > 100 and < 170
                      && outputPixels[outputCenter + 2] is > 100 and < 170,
                    "HWND YUY2 scaled output produced an unexpected color");
                Console.WriteLine("  [PASS] TestNativeHwndYuy2VideoLayerReadback");
            }
            finally
            {
                if (yuy2Handle.IsAllocated)
                    yuy2Handle.Free();
                host?.Dispose();
                try { window?.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferNativeHwndPresentation = savedNative;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestWin32LayeredMultiMouseCursorOverlay()
        {
            using var overlay = Win32LayeredMultiMouseCursorOverlay.TryCreate(CursorImage.Arrow);
            Check(overlay != null && overlay.IsActive, "Win32LayeredMultiMouseCursorOverlay failed to initialize");
            Check(!overlay.IsVisible, "Layered cursor overlay must start hidden");

            overlay.SetCursorPosition(1, 200, 150);
            overlay.SetCursorPosition(2, 400, 250);
            Check(overlay.ActiveCursorCount == 2, $"Expected 2 layered cursor sprites, got {overlay.ActiveCursorCount}");

            overlay.Flush();
            overlay.SetVisible(true);
            Check(overlay.IsVisible, "Layered cursor overlay must become visible after SetVisible(true)");

            overlay.SetCursorPosition(1, 260, 180);
            overlay.SetCursorPosition(2, 460, 280);
            overlay.Flush();
            Check(overlay.IsActive, "Layered cursor overlay must remain active after deferred move batch");

            overlay.SetVisible(false);
            Check(!overlay.IsVisible, "Layered cursor overlay must hide after SetVisible(false)");

            overlay.ClearCursors();
            Check(overlay.ActiveCursorCount == 0 && !overlay.IsVisible,
                "ClearCursors must destroy all layered cursor sprites");

            Console.WriteLine("  [PASS] TestWin32LayeredMultiMouseCursorOverlay");
        }

        private static void TestParallelBuildWithUnfrozenFilledGlyphStroke()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 400,
                Height = 240,
                Background = Brushes.Transparent
            };
            var window = new Window
            {
                Width = 400,
                Height = 240,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(30));

                // Mix >= 64 strokes (crossing the Parallel.For threshold) with custom
                // FilledGlyphStroke subclasses created from unfrozen StreamGeometry.
                var batch = new StrokeCollection();
                for (int i = 0; i < 72; i++)
                {
                    if (i % 12 == 0)
                    {
                        var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
                        using (var ctx = sg.Open())
                        {
                            double x = 40 + (i / 12) * 45;
                            ctx.BeginFigure(new Point(x, 60), true, true);
                            ctx.LineTo(new Point(x + 28, 60), true, false);
                            ctx.LineTo(new Point(x + 28, 88), true, false);
                            ctx.LineTo(new Point(x, 88), true, false);
                        }
                        // Intentionally leave sg unfrozen before passing to FromPolygon.
                        var glyph = FilledGlyphStroke.FromPolygon(
                            sg,
                            new DrawingAttributes { Color = Colors.Red, Width = 6, Height = 6, IgnorePressure = true });
                        Check(glyph != null && glyph.GlyphGeometry != null && glyph.GlyphGeometry.IsFrozen,
                            "FilledGlyphStroke must freeze its Geometry on construction for thread-safe GPU fallback");
                        batch.Add(glyph);
                    }
                    else
                    {
                        batch.Add(new Stroke(
                            new StylusPointCollection
                            {
                                new StylusPoint(20, 140 + (i % 8) * 6, 0.5f),
                                new StylusPoint(360, 140 + (i % 8) * 6, 0.5f)
                            },
                            new DrawingAttributes { Color = Colors.Blue, Width = 4, Height = 4, IgnorePressure = true }));
                    }
                }
                inkCanvas.Strokes.Add(batch);

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "Parallel glyph test failed to attach GpuInkCanvasHost");
                host.FlushNow();

                byte[] pixels = host.ReadBackPixels();
                Check(pixels != null, "Parallel glyph test failed to read back pixels");
                int w = host.Engine.PixelWidth;
                double dpiX = w / 400.0;
                double dpiY = host.Engine.PixelHeight / 240.0;
                var glyphPx = SamplePixel(pixels, w, (int)Math.Round(54 * dpiX), (int)Math.Round(74 * dpiY));
                var strokePx = SamplePixel(pixels, w, (int)Math.Round(180 * dpiX), (int)Math.Round(140 * dpiY));
                Check(glyphPx.A >= 200 && glyphPx.R >= 180,
                    $"FilledGlyphStroke did not render after parallel cache build: BGRA=({glyphPx.B},{glyphPx.G},{glyphPx.R},{glyphPx.A})");
                Check(strokePx.A >= 200 && strokePx.B >= 180,
                    $"Plain stroke did not render after parallel cache build: BGRA=({strokePx.B},{strokePx.G},{strokePx.R},{strokePx.A})");

                Console.WriteLine("  [PASS] TestParallelBuildWithUnfrozenFilledGlyphStroke");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
            }
        }

        private static void TestPendingAppendNotDroppedOnUnrelatedRemovalOrInvalidation()
        {
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 400,
                Height = 200,
                Background = Brushes.Transparent
            };
            var window = new Window
            {
                Width = 400,
                Height = 200,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(30));

                var strokeA = new Stroke(
                    new StylusPointCollection { new StylusPoint(40, 60, 0.5f), new StylusPoint(120, 60, 0.5f) },
                    new DrawingAttributes { Color = Colors.Blue, Width = 10, Height = 10, IgnorePressure = true });
                var strokeC = new Stroke(
                    new StylusPointCollection { new StylusPoint(40, 140, 0.5f), new StylusPoint(120, 140, 0.5f) },
                    new DrawingAttributes { Color = Colors.Green, Width = 10, Height = 10, IgnorePressure = true });
                inkCanvas.Strokes.Add(strokeA);
                inkCanvas.Strokes.Add(strokeC);

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "PendingAppend test failed to attach host");
                host.FlushNow();

                // 1. Append strokeB then remove unrelated strokeA inside one batch.
                var strokeB = new Stroke(
                    new StylusPointCollection { new StylusPoint(220, 60, 0.5f), new StylusPoint(340, 60, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 10, Height = 10, IgnorePressure = true });
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Add(strokeB);
                inkCanvas.Strokes.Remove(strokeA);
                host.EndBatchUpdate(flushImmediately: true);

                byte[] pixels = host.ReadBackPixels();
                int w = host.Engine.PixelWidth;
                double dpiX = w / 400.0;
                double dpiY = host.Engine.PixelHeight / 200.0;
                var pxA = SamplePixel(pixels, w, (int)Math.Round(80 * dpiX), (int)Math.Round(60 * dpiY));
                var pxB = SamplePixel(pixels, w, (int)Math.Round(280 * dpiX), (int)Math.Round(60 * dpiY));
                Check(pxA.A == 0, $"Removed stroke A remained visible: A={pxA.A}");
                Check(pxB.A >= 200 && pxB.R >= 180,
                    $"Tail-appended stroke B was dropped when stroke A was removed: BGRA=({pxB.B},{pxB.G},{pxB.R},{pxB.A})");

                // 2. Append strokeD then invalidate unrelated strokeC inside one batch.
                var strokeD = new Stroke(
                    new StylusPointCollection { new StylusPoint(220, 140, 0.5f), new StylusPoint(340, 140, 0.5f) },
                    new DrawingAttributes { Color = Colors.Magenta, Width = 10, Height = 10, IgnorePressure = true });
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Add(strokeD);
                strokeC.DrawingAttributes.Color = Colors.Orange;
                host.EndBatchUpdate(flushImmediately: true);

                pixels = host.ReadBackPixels();
                var pxC = SamplePixel(pixels, w, (int)Math.Round(80 * dpiX), (int)Math.Round(140 * dpiY));
                var pxD = SamplePixel(pixels, w, (int)Math.Round(280 * dpiX), (int)Math.Round(140 * dpiY));
                Check(pxC.A >= 200 && pxC.R >= 180 && pxC.G >= 100,
                    $"Invalidated stroke C did not update color: BGRA=({pxC.B},{pxC.G},{pxC.R},{pxC.A})");
                Check(pxD.A >= 200 && pxD.R >= 180 && pxD.B >= 180,
                    $"Tail-appended stroke D was dropped when stroke C invalidated: BGRA=({pxD.B},{pxD.G},{pxD.R},{pxD.A})");

                Console.WriteLine("  [PASS] TestPendingAppendNotDroppedOnUnrelatedRemovalOrInvalidation");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
            }
        }

        private static void TestZoomedInPanLoadsOffscreenInkWithoutZoomOut()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 800,
                Height = 450,
                Background = Brushes.Transparent
            };
            var window = new PerformanceTransparentWin
            {
                Width = 800,
                Height = 450,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                // Dense anchor stroke (>= 5000 points) to activate DComp texture preview.
                var densePts = new StylusPointCollection();
                for (int i = 0; i < 5000; i++)
                    densePts.Add(new StylusPoint(120 + (i % 160), 180 + (i % 80), 0.5f));
                inkCanvas.Strokes.Add(new Stroke(densePts,
                    new DrawingAttributes { Color = Colors.Blue, Width = 4, Height = 4, IgnorePressure = true }));

                // Distinct red stroke that will move completely off-screen after 2x zoom-in.
                inkCanvas.Strokes.Add(new Stroke(
                    new StylusPointCollection { new StylusPoint(650, 225, 0.5f), new StylusPoint(760, 225, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 14, Height = 14, IgnorePressure = true }));

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive,
                    $"Zoomed-in pan test failed to attach GPU host: {GpuInkCanvasHost.LastAttachFailureReason}");
                host.FlushNow();
                Check(host.UsingDirectComposition,
                    "Zoomed-in pan test requires active DirectComposition host: " +
                    $"hw={host.Engine.IsHardware} layout={host.UsesDirectCompositionLayout} " +
                    $"d3dImg={host.UsingD3DImage} fallback={host.FallbackReason} " +
                    $"fail={host.Engine.LastFailureReason} dcompFail={host.Engine.LastDirectCompositionFailure} " +
                    $"hwnd=0x{new System.Windows.Interop.WindowInteropHelper(window).Handle.ToInt64():X} " +
                    $"chrome={window.IsUsingWindowChromeRendering} allowsTrans={window.AllowsTransparency}");

                // Step 1: Zoom in 2x around (160, 225) and settle — red stroke moves to x = [1140, 1360] (off-screen!).
                var zoomIn = Matrix.Identity;
                zoomIn.ScaleAt(2.0, 2.0, 160, 225);
                host.SetPreviewTransform(zoomIn);
                host.FlushNow();
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Transform(zoomIn, false);
                host.ClearPreviewTransform();
                host.EndBatchUpdate(flushImmediately: true);
                host.SettleHeldPreviewNow();
                host.FlushNow();

                // Step 2: Pure pan LEFT by -750 DIPs (NO zoom-out!) to bring red stroke to x = [390, 610].
                long buildsBeforePan = host.Engine.DirectCompositionTileBuildCount;
                var pan = Matrix.Identity;
                pan.Translate(-750, 0);
                host.SetPreviewTransform(pan);
                host.FlushNow();
                for (int attempt = 0; attempt < 60 && host.Engine.DirectCompositionPendingTileCount > 0; attempt++)
                    PumpDispatcher(TimeSpan.FromMilliseconds(40));

                Check(host.Engine.DirectCompositionTileBuildCount > buildsBeforePan
                      && host.Engine.DirectCompositionResidentTileCount > 0,
                    "Pure pan after zoom-in did not load off-screen DComp tiles without zooming out: " +
                    $"builds={buildsBeforePan}->{host.Engine.DirectCompositionTileBuildCount} " +
                    $"residents={host.Engine.DirectCompositionResidentTileCount}");

                // Verify the loaded tile actually contains the red off-screen stroke.
                byte[] tilePx = host.Engine.ReadBackDirectCompositionTilePixelsAt(new Point(1250, 225), out Rect tileBounds);
                Check(tilePx != null && !tileBounds.IsEmpty,
                    "Off-screen red stroke tile was not loaded during pure pan");

                // Step 3: Commit pan and verify it settles (does NOT stay stuck on translation-only snapshot).
                host.BeginBatchUpdate();
                inkCanvas.Strokes.Transform(pan, false);
                host.ClearPreviewTransform();
                host.EndBatchUpdate(flushImmediately: true);
                Check(Field<bool>(host, "_heldDcompPreviewNeedsSettlement"),
                    "Pure pan exposing off-screen ink must schedule exact settlement instead of keeping the cropped snapshot");

                TimeSpan settleDelay = host.GetAdaptiveHeldPreviewSettleDelay();
                PumpDispatcher(settleDelay + TimeSpan.FromMilliseconds(220));
                Check(!Field<bool>(host, "_heldDcompTexturePreview"),
                    "Off-screen pan did not settle into the fresh viewport bitmap");

                byte[] settledPixels = host.ReadBackPixels();
                int w = host.Engine.PixelWidth;
                double dpiX = w / 800.0;
                double dpiY = host.Engine.PixelHeight / 450.0;
                var redPx = SamplePixel(settledPixels, w, (int)Math.Round(500 * dpiX), (int)Math.Round(225 * dpiY));
                Check(redPx.A >= 200 && redPx.R >= 180 && redPx.R > redPx.B + 100,
                    $"Off-screen red stroke did not render after pure pan settle: BGRA=({redPx.B},{redPx.G},{redPx.R},{redPx.A})");

                Console.WriteLine("  [PASS] TestZoomedInPanLoadsOffscreenInkWithoutZoomOut");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestDestinationOutEraseAndLineEraseDimming()
        {
            // Verify persistent Z-order Erase Ink (Destination-Out), live non-destructive
            // eraser overlay, and GPU in-place semi-transparent line-erase dimming.
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = false;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = true;
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 400,
                Height = 280,
                Background = Brushes.Transparent
            };
            var window = new Window
            {
                Width = 400,
                Height = 280,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -2000,
                Top = -2000,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(40));

                var red = new Stroke(
                    new StylusPointCollection { new StylusPoint(40, 100, 0.5f), new StylusPoint(340, 100, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 20, Height = 20, IgnorePressure = true });
                var green = new Stroke(
                    new StylusPointCollection { new StylusPoint(40, 190, 0.5f), new StylusPoint(340, 190, 0.5f) },
                    new DrawingAttributes { Color = Colors.Lime, Width = 20, Height = 20, IgnorePressure = true });
                inkCanvas.Strokes.Add(red);
                inkCanvas.Strokes.Add(green);

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "Destination-Out test failed to attach GPU host");
                host.FlushNow();

                int w = host.Engine.PixelWidth;
                int h = host.Engine.PixelHeight;
                double scaleX = w / inkCanvas.Width;
                double scaleY = h / inkCanvas.Height;
                int PxX(double dip) => Math.Clamp((int)Math.Round(dip * scaleX), 0, w - 1);
                int PxY(double dip) => Math.Clamp((int)Math.Round(dip * scaleY), 0, h - 1);

                // 1. Live GPU eraser overlay (rectangle nib) punches transparent hole in presented
                //    WriteableBitmap while leaving dry _l2WorkTexture untouched.
                var liveErase = Ink_Canvas.Ink.StrokeEraseHelper.BuildLiveEraserStrokes(
                    new[]
                    {
                        new Ink_Canvas.Ink.EraserSample(new Point(190, 60), 36, 54),
                        new Ink_Canvas.Ink.EraserSample(new Point(190, 140), 36, 54)
                    },
                    isCircle: false);
                Check(host.UpdateLiveEraserStrokes(liveErase) && host.HasActiveLiveOverlay,
                    "UpdateLiveEraserStrokes must activate live Destination-Out overlay");

                var wb = host.Engine.OutputImageSource as System.Windows.Media.Imaging.WriteableBitmap;
                Check(wb != null, "Expected WriteableBitmap output for live overlay pixel inspection");
                byte[] wbPixels = new byte[wb.PixelWidth * wb.PixelHeight * 4];
                wb.CopyPixels(wbPixels, wb.PixelWidth * 4, 0);
                var liveErasedPx = SamplePixel(wbPixels, wb.PixelWidth, PxX(190), PxY(100));
                var liveUntouchedPx = SamplePixel(wbPixels, wb.PixelWidth, PxX(80), PxY(100));
                Check(liveErasedPx.A == 0,
                    $"Live Destination-Out eraser did not punch transparent hole: BGRA=({liveErasedPx.B},{liveErasedPx.G},{liveErasedPx.R},{liveErasedPx.A})");
                Check(liveUntouchedPx.A >= 245 && liveUntouchedPx.R >= 240,
                    $"Live eraser corrupted untouched red ink: BGRA=({liveUntouchedPx.B},{liveUntouchedPx.G},{liveUntouchedPx.R},{liveUntouchedPx.A})");

                byte[] l2Pixels = host.ReadBackPixels();
                var l2CenterPx = SamplePixel(l2Pixels, w, PxX(190), PxY(100));
                Check(l2CenterPx.A >= 245 && l2CenterPx.R >= 240,
                    "Live eraser overlay must NOT destructively mutate _l2WorkTexture before release");

                host.ClearLiveEraserStrokes(presentRestore: true);
                wb.CopyPixels(wbPixels, wb.PixelWidth * 4, 0);
                var restoredPx = SamplePixel(wbPixels, wb.PixelWidth, PxX(190), PxY(100));
                Check(restoredPx.A >= 245 && restoredPx.R >= 240,
                    "Clearing live eraser overlay must restore clean dry ink");

                // 2. Persistent Z-order Erase stroke: erases Red below it, does NOT erase Blue added after it.
                var circleErase = Ink_Canvas.Ink.StrokeEraseHelper.BuildLiveEraserStrokes(
                    new[]
                    {
                        new Ink_Canvas.Ink.EraserSample(new Point(190, 60), 40, 40),
                        new Ink_Canvas.Ink.EraserSample(new Point(190, 140), 40, 40)
                    },
                    isCircle: true)[0];
                var blueAfter = new Stroke(
                    new StylusPointCollection { new StylusPoint(190, 70, 0.5f), new StylusPoint(190, 130, 0.5f) },
                    new DrawingAttributes { Color = Colors.Blue, Width = 14, Height = 14, IgnorePressure = true });
                inkCanvas.Strokes.Add(circleErase);
                inkCanvas.Strokes.Add(blueAfter);
                host.FlushNow();

                l2Pixels = host.ReadBackPixels();
                var erasedGapPx = SamplePixel(l2Pixels, w, PxX(176), PxY(100));
                var afterBluePx = SamplePixel(l2Pixels, w, PxX(190), PxY(100));
                Check(erasedGapPx.A == 0,
                    $"Persistent circle Erase stroke must punch Z-order hole in Red: BGRA=({erasedGapPx.B},{erasedGapPx.G},{erasedGapPx.R},{erasedGapPx.A})");
                Check(afterBluePx.A >= 245 && afterBluePx.B >= 240,
                    $"Stroke drawn after Erase must stay opaque: BGRA=({afterBluePx.B},{afterBluePx.G},{afterBluePx.R},{afterBluePx.A})");
                inkCanvas.Strokes.Remove(blueAfter);
                inkCanvas.Strokes.Remove(circleErase);
                host.FlushNow();

                // 3. GPU in-place semi-transparent line-erase dimming (0.42f opacity).
                Check(host.SetLineErasePreviewStrokes(new[] { red }, 0.42f, flushImmediately: true),
                    "SetLineErasePreviewStrokes must succeed on active GPU host");
                l2Pixels = host.ReadBackPixels();
                var dimmedRedPx = SamplePixel(l2Pixels, w, PxX(80), PxY(100));
                var fullGreenPx = SamplePixel(l2Pixels, w, PxX(80), PxY(190));
                Check(dimmedRedPx.A >= 90 && dimmedRedPx.A <= 125,
                    $"Line-erase dimmed stroke expected alpha ~107 (42%), got A={dimmedRedPx.A}");
                Check(fullGreenPx.A >= 245 && fullGreenPx.G >= 240,
                    $"Unmarked stroke must remain opaque during line-erase preview: A={fullGreenPx.A}");

                host.ClearLineErasePreviewStrokes(flushImmediately: true);
                l2Pixels = host.ReadBackPixels();
                var restoredRedPx = SamplePixel(l2Pixels, w, PxX(80), PxY(100));
                Check(restoredRedPx.A >= 245 && restoredRedPx.R >= 240,
                    $"Clearing line-erase dimming must restore full alpha, got A={restoredRedPx.A}");

                Console.WriteLine("  [PASS] TestDestinationOutEraseAndLineEraseDimming");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestTileBoundaryHasNoSeamAlphaDrop()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 600,
                Height = 360,
                Background = Brushes.Transparent
            };
            var window = new PerformanceTransparentWin
            {
                Width = 600,
                Height = 360,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Topmost = true,
                Left = 100,
                Top = 100,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(60));

                var densePts = new StylusPointCollection();
                for (int i = 0; i < 5000; i++)
                    densePts.Add(new StylusPoint(200 + (i % 100), 260 + (i % 40), 0.5f));
                inkCanvas.Strokes.Add(new Stroke(densePts,
                    new DrawingAttributes { Color = Colors.Blue, Width = 4, Height = 4, IgnorePressure = true }));

                // Thick solid red horizontal band spanning x = -600..400 at y = 120,
                // crossing both the viewport boundary (x = 0) and interior tile boundaries.
                inkCanvas.Strokes.Add(new Stroke(
                    new StylusPointCollection { new StylusPoint(-600, 120, 0.5f), new StylusPoint(400, 120, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 28, Height = 28, IgnorePressure = true }));

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive,
                    $"Tile seam test failed to attach GPU host: {GpuInkCanvasHost.LastAttachFailureReason}");
                host.FlushNow();
                Check(host.UsingDirectComposition,
                    "Tile seam test requires active DirectComposition host: " +
                    $"hw={host.Engine.IsHardware} layout={host.UsesDirectCompositionLayout} " +
                    $"d3dImg={host.UsingD3DImage} fallback={host.FallbackReason} " +
                    $"fail={host.Engine.LastFailureReason} dcompFail={host.Engine.LastDirectCompositionFailure}");

                // Verify dedicated clamp sampler exists for tile / viewport quads.
                var clampSampler = Field<Vortice.Direct3D11.ID3D11SamplerState>(host.Engine, "_tileClampSampler");
                Check(clampSampler != null, "D3D11 engine must create a Clamp sampler for tile compositing");

                // Pan right by +420 DIPs at 1.0x so exterior tiles at x < 0 (including a tile-to-tile boundary
                // and the x = 0 viewport-to-tile seam) are loaded and composited on screen.
                var pan = Matrix.Identity;
                pan.Translate(420, 0);
                host.SetPreviewTransform(pan);
                host.FlushNow();
                byte[] rightTilePx = null;
                Rect rightTileBounds = Rect.Empty;
                for (int attempt = 0; attempt < 80; attempt++)
                {
                    rightTilePx = host.Engine.ReadBackDirectCompositionTilePixelsAt(
                        new Point(-10, 120), out rightTileBounds);
                    if (host.Engine.DirectCompositionPendingTileCount == 0
                        && rightTilePx != null && !rightTileBounds.IsEmpty)
                        break;
                    PumpDispatcher(TimeSpan.FromMilliseconds(40));
                    if (host.Engine.DirectCompositionResidentTileCount == 0)
                        host.FlushNow();
                }

                // Read back two adjacent tiles that share a vertical tile boundary inside [-420, 0].
                Check(rightTilePx != null && !rightTileBounds.IsEmpty,
                    $"Expected resident tile immediately left of x=0 (residents={host.Engine.DirectCompositionResidentTileCount}, pending={host.Engine.DirectCompositionPendingTileCount})");
                double seamWorldX = rightTileBounds.Left;
                byte[] leftTilePx = host.Engine.ReadBackDirectCompositionTilePixelsAt(
                    new Point(seamWorldX - 4, 120), out Rect leftTileBounds);
                Check(leftTilePx != null && !leftTileBounds.IsEmpty
                      && Math.Abs(leftTileBounds.Right - rightTileBounds.Left) < 1e-6,
                    $"Adjacent tiles must share an exact boundary: leftRight={leftTileBounds.Right}, rightLeft={rightTileBounds.Left}");

                int tileSize = host.Engine.DirectCompositionTilePixelSize;
                int localY = Math.Clamp(
                    (int)Math.Round((120.0 - rightTileBounds.Top) / rightTileBounds.Height * tileSize),
                    0, tileSize - 1);
                var leftEdgePx = SamplePixel(leftTilePx, tileSize, tileSize - 1, localY);
                var rightEdgePx = SamplePixel(rightTilePx, tileSize, 0, localY);
                Check(leftEdgePx.A >= 245 && leftEdgePx.R >= 240
                      && rightEdgePx.A >= 245 && rightEdgePx.R >= 240,
                    "Tile boundary pixels dropped alpha/color across seam: " +
                    $"leftEdge=({leftEdgePx.B},{leftEdgePx.G},{leftEdgePx.R},{leftEdgePx.A}) " +
                    $"rightEdge=({rightEdgePx.B},{rightEdgePx.G},{rightEdgePx.R},{rightEdgePx.A})");

                // Also verify composited desktop output across both seams when desktop capture works.
                bool verifyDesktop = ProbeDesktopCapture(window, inkCanvas.PointToScreen(new Point(420, 120)));
                if (verifyDesktop)
                {
                    foreach (double seamScreenX in new[] { seamWorldX + 420.0, 420.0 })
                    {
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            var px = SampleDesktopPixel(inkCanvas.PointToScreen(new Point(seamScreenX + dx, 120)));
                            Check(px.R >= 180 && px.R > px.G + 100,
                                $"Visible seam drop detected at screen x={seamScreenX + dx:F1}: RGB=({px.R},{px.G},{px.B})");
                        }
                    }
                }

                host.ClearPreviewTransform(flushIfNeeded: true);
                Console.WriteLine("  [PASS] TestTileBoundaryHasNoSeamAlphaDrop");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void TestIncrementalDirectCompositionLiveStrokesAndIdleHudStatus()
        {
            // 1. Unit-test incremental realtime cache state: 1 pt -> 2 pts (synthetic tail replaced)
            //    -> 2000 pts (delta-only appends without full rebuild).
            var liveStroke = new Stroke(
                new StylusPointCollection { new StylusPoint(40, 60, 0.5f) },
                new DrawingAttributes { Color = Colors.Blue, Width = 8, Height = 8, IgnorePressure = true });
            GpuLiveStrokeCacheState state = null;
            GpuLiveStrokeRenderItem first = GpuStrokeCacheEntry.UpdateRealtime(liveStroke, ref state);
            Check(state != null && first.Entry != null && first.FullRebuild && first.Entry.PointCount == 2
                  && state.HasSyntheticTailDuplicate,
                "First realtime live point should build a 2-point synthetic dot entry");

            liveStroke.StylusPoints.Add(new StylusPoint(60, 60, 0.5f));
            GpuLiveStrokeRenderItem second = GpuStrokeCacheEntry.UpdateRealtime(liveStroke, ref state);
            Check(!second.FullRebuild && second.ReplacedSyntheticTail && !state.HasSyntheticTailDuplicate
                  && second.Entry.PointCount == 2,
                "Second realtime point must replace synthetic tail without full rebuild");

            var refEntry = second.Entry;
            for (int i = 2; i < 2000; i++)
                liveStroke.StylusPoints.Add(new StylusPoint(60 + i * 0.25, 60 + (i % 10), 0.5f));
            GpuLiveStrokeRenderItem grown = GpuStrokeCacheEntry.UpdateRealtime(liveStroke, ref state);
            Check(!grown.FullRebuild && ReferenceEquals(grown.Entry, refEntry) && grown.Entry.PointCount == 2000,
                $"Realtime append must reuse cached entry in-place (fullRebuild={grown.FullRebuild}, count={grown.Entry?.PointCount})");
            Check(!grown.DeltaDipBounds.IsEmpty && grown.DeltaDipBounds.Left >= 50,
                $"Incremental delta bounds should stay tight around appended segment: {grown.DeltaDipBounds}");

            GpuLiveStrokeRenderItem unchanged = GpuStrokeCacheEntry.UpdateRealtime(liveStroke, ref state);
            Check(!unchanged.FullRebuild && unchanged.DeltaDipBounds.IsEmpty,
                "Unchanged live stroke must report empty delta bounds");

            // 2. Verify HUD status reports DirectComposition(待命) on empty surface rather than WriteableBitmap,
            //    and DComp incremental live overlay stays non-blocking & cleans up on clear.
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            var inkCanvas = new System.Windows.Controls.InkCanvas
            {
                Width = 640,
                Height = 360,
                Background = Brushes.Transparent
            };
            var window = new PerformanceTransparentWin
            {
                Width = 640,
                Height = 360,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Topmost = true,
                Left = 120,
                Top = 120,
                Content = inkCanvas
            };
            GpuInkCanvasHost host = null;
            try
            {
                window.Show();
                inkCanvas.UpdateLayout();
                PumpDispatcher(TimeSpan.FromMilliseconds(60));

                host = GpuInkCanvasHost.TryAttach(inkCanvas);
                Check(host != null && host.IsActive, "Incremental live test failed to attach GPU host");
                if (host.UsesDirectCompositionLayout && host.Engine.IsHardware)
                {
                    string idleHud = host.DescribeHudStatus();
                    Check(idleHud.Contains("DirectComposition(待命)"),
                        $"Idle DComp host HUD must report DirectComposition(待命), got: {idleHud}");
                }

                inkCanvas.Strokes.Add(new Stroke(
                    new StylusPointCollection { new StylusPoint(20, 20, 0.5f), new StylusPoint(120, 20, 0.5f) },
                    new DrawingAttributes { Color = Colors.Black, Width = 6, Height = 6, IgnorePressure = true }));
                host.FlushNow();

                if (host.UsingDirectComposition)
                {
                    Check(host.DescribeHudStatus().Contains("DirectComposition"),
                        $"Active DComp host HUD must report DirectComposition, got: {host.DescribeHudStatus()}");

                    var finger1 = new Stroke(
                        new StylusPointCollection { new StylusPoint(40, 120, 0.5f), new StylusPoint(80, 120, 0.5f) },
                        new DrawingAttributes { Color = Colors.Red, Width = 6, Height = 6, IgnorePressure = true });
                    var finger2 = new Stroke(
                        new StylusPointCollection { new StylusPoint(40, 220, 0.5f), new StylusPoint(80, 220, 0.5f) },
                        new DrawingAttributes { Color = Colors.Green, Width = 6, Height = 6, IgnorePressure = true });
                    var active = new List<Stroke> { finger1, finger2 };

                    Check(host.UpdateDirectCompositionLiveStrokes(active),
                        "Initial multi-touch DComp live overlay render failed");
                    Check(Field<bool>(host.Engine, "_dcompLiveAccumValid"),
                        "Opaque DComp live overlay should initialize incremental accumulation surface");

                    for (int step = 0; step < 8; step++)
                    {
                        for (int p = 0; p < 50; p++)
                        {
                            double x = 80 + (step * 50 + p) * 0.8;
                            finger1.StylusPoints.Add(new StylusPoint(x, 120 + (p % 6), 0.5f));
                            finger2.StylusPoints.Add(new StylusPoint(x, 220 + (p % 6), 0.5f));
                        }
                        Check(host.UpdateDirectCompositionLiveStrokes(active),
                            $"Incremental DComp live update failed at step {step}");
                        Check(host.UsingDirectComposition,
                            $"Incremental DComp live update unexpectedly fell back at step {step}");
                        Check(Field<bool>(host.Engine, "_dcompLiveAccumValid"),
                            $"Opaque incremental path unexpectedly lost accumulation at step {step}");
                    }

                    // Removing one finger while the other continues must stay clean without fallback.
                    active.Remove(finger2);
                    finger1.StylusPoints.Add(new StylusPoint(460, 125, 0.5f));
                    Check(host.UpdateDirectCompositionLiveStrokes(active) && host.UsingDirectComposition,
                        "Lifting one finger during DComp live ink must not fall back");

                    host.ClearDirectCompositionLiveOverlay();
                    Check(!Field<bool>(host.Engine, "_dcompLiveAccumValid"),
                        "Clearing DComp live overlay must invalidate live accumulation state");
                    Check(Field<Dictionary<Stroke, GpuLiveStrokeCacheState>>(host, "_dcompLiveStrokeCache").Count == 0,
                        "Clearing DComp live overlay must release per-stroke live cache");
                }

                Console.WriteLine("  [PASS] TestIncrementalDirectCompositionLiveStrokesAndIdleHudStatus");
            }
            finally
            {
                host?.Dispose();
                try { window.Close(); } catch { }
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }
    }
}
