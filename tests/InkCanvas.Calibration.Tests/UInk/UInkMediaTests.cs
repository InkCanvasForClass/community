using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests.UInk
{
    using InkCanvas = System.Windows.Controls.InkCanvas;

    internal static class UInkMediaTests
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(AffineLayoutAt150Percent), AffineLayoutAt150Percent);
            suite.Test(nameof(FitMapsToNativeStretch), FitMapsToNativeStretch);
            suite.Test(nameof(DeferredBitmapPngRoundTrip), DeferredBitmapPngRoundTrip);
            suite.Test(nameof(MediaResourcesAcrossPages), MediaResourcesAcrossPages);
            suite.Test(nameof(WorkSetKeepsSnapshotBytes), WorkSetKeepsSnapshotBytes);
            suite.Test(nameof(UnvisitedMediaBakesViewport), UnvisitedMediaBakesViewport);
            suite.Test(nameof(MissingMediaSharesUndoGroup), MissingMediaSharesUndoGroup);
            suite.Test(nameof(PlaybackStartIsClamped), PlaybackStartIsClamped);
            UInkSuites.RunIsolated(suite, nameof(ImportedPdfFlipKeepsWhiteboardHistory), ImportedPdfFlipKeepsWhiteboardHistory);
            suite.Test(nameof(PdfRasterLimits), PdfRasterLimits);
            suite.Test(nameof(NativeBitmapDpiRoundTripPixels), NativeBitmapDpiRoundTripPixels);
            suite.Test(nameof(ImportedVideoKeepsNativeLayout), ImportedVideoKeepsNativeLayout);
            suite.Test(nameof(NativeVideoUsesPublicPreviewBox), NativeVideoUsesPublicPreviewBox);
            suite.Test(nameof(ForeignMediaFitRequiresSaveAs), ForeignMediaFitRequiresSaveAs);
            suite.Test(nameof(RestoredBitmapIsCollectedForLegacySidecar), RestoredBitmapIsCollectedForLegacySidecar);
            suite.Test(nameof(ReplacedValidPngKeepsDisplayedPixels), ReplacedValidPngKeepsDisplayedPixels);
            suite.Test(nameof(SaveAsReportsDroppedMediaAndReencodesBitmap), SaveAsReportsDroppedMediaAndReencodesBitmap);
            suite.Test(nameof(VideoMimeSignaturesAndSuffixes), VideoMimeSignaturesAndSuffixes);
            suite.Test(nameof(OverlappingOpensKeepOrReplaceRestoringDocument), OverlappingOpensKeepOrReplaceRestoringDocument);
            suite.Test(nameof(DeferredMediaUsesOriginalSlotAndRejectsStaleResults), DeferredMediaUsesOriginalSlotAndRejectsStaleResults);
            suite.Test(nameof(LayoutTransformCaptureUsesActualAffineMap), LayoutTransformCaptureUsesActualAffineMap);
        }

        private static void AffineLayoutAt150Percent(UInkChecks c)
        {
            var image = new Image
            {
                Width = 40, Height = 20, RenderTransformOrigin = new Point(0.25, 0.75), Opacity = 0.6,
                Source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, new byte[8], 8),
                Stretch = Stretch.UniformToFill
            };
            var transform = Matrix.Identity;
            transform.Scale(2, 3);
            transform.Rotate(90);
            transform.Skew(0, 45);
            transform.Translate(4, 6);
            image.RenderTransform = new MatrixTransform(transform);
            InkCanvas.SetLeft(image, 80);
            InkCanvas.SetTop(image, 25);
            var page = Page(0);
            MainWindow.CaptureUInkPage(page, null, new StrokeCollection(), new[] { image });
            var coordinates = new UInkCoordinateMap(1.5, 1.5);
            var media = UInkMediaMapper.Capture(page.Elements.Single(), coordinates, "image/png");
            c.Near(60, media.Width, "pre-transform width in device pixels");
            c.Near(30, media.Height, "pre-transform height in device pixels");
            c.Near(0.6, media.Opacity, "opacity");
            c.Equal<int?>(2, media.Fit, "cover fit");

            // 局部中心 (10,15)：平移后 (94,46)。局部基向量再验证旋转、缩放与错切的次序。
            var wire = new Matrix(media.Transform[0], media.Transform[1], media.Transform[2], media.Transform[3],
                media.Transform[4], media.Transform[5]);
            PointNear(c, new Point(141, 69), wire.Transform(new Point(15, 22.5)), "Device pivot");
            PointNear(c, new Point(141, 72), wire.Transform(new Point(16.5, 22.5)), "Device X basis");
            PointNear(c, new Point(136.5, 64.5), wire.Transform(new Point(15, 24)), "Device Y basis");

            var restored = new Image();
            UInkMediaMapper.ApplyLayout(restored, media, coordinates);
            c.Near(40, restored.Width, "roundtrip local width");
            c.Near(20, restored.Height, "roundtrip local height");
            c.That(restored.RenderTransform is MatrixTransform, "restored affine transform");
            c.Near(0, InkCanvas.GetLeft(restored), "embedded translation leaves Left=0");
            c.Near(0, InkCanvas.GetTop(restored), "embedded translation leaves Top=0");
            PointNear(c, new Point(94, 46), restored.RenderTransform.Value.Transform(new Point(10, 15)), "DIP pivot");

            // 不等 DPI 的剪切系数会改变，等比 DPI 的回环不足以发现 S 与 S⁻¹ 写反。
            var anisotropic = new UInkCoordinateMap(1.5, 2);
            var nonuniform = UInkMediaMapper.Capture(page.Elements[0], anisotropic, "image/png");
            c.Near(8.0 / 3, nonuniform.Transform[1], "Device x-to-y linear coefficient");
            c.Near(-2.25, nonuniform.Transform[2], "Device y-to-x linear coefficient");
            UInkMediaMapper.ApplyLayout(restored, nonuniform, anisotropic);
            PointNear(c, new Point(91, 43), restored.RenderTransform.Value.Transform(new Point(10, 16)), "nonuniform DPI roundtrip");

            var auto = new Image { Source = Bitmap(), Stretch = Stretch.Fill };
            auto.Measure(new Size(27, 19));
            auto.Arrange(new Rect(0, 0, 27, 19));
            var autoPage = Page(0);
            MainWindow.CaptureUInkPage(autoPage, null, new StrokeCollection(), new[] { auto });
            var autoMedia = UInkMediaMapper.Capture(autoPage.Elements.Single(), coordinates, "image/png");
            c.Near(40.5, autoMedia.Width, "Auto width falls back to ActualWidth");
            c.Near(28.5, autoMedia.Height, "Auto height falls back to ActualHeight");
        }

        private static void FitMapsToNativeStretch(UInkChecks c)
        {
            var modes = new[] { Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill, Stretch.None };
            for (int i = 0; i < modes.Length; i++)
            {
                c.Equal(i, UInkMediaMapper.FitFromStretch(modes[i]), "Stretch to fit");
                c.Equal(modes[i], UInkMediaMapper.StretchFromFit(i), "fit to Stretch");
            }
            c.Equal(Stretch.Fill, UInkMediaMapper.StretchFromFit(128), "unknown fit");
            c.Equal(Stretch.Fill, UInkMediaMapper.StretchFromFit(null), "missing fit");

        }

        internal static void AssertStandardMediaCropIgnored(UInkChecks c, string path)
        {
            using var tmp = new TempDirectory();
            var read = UInkReader.Read(path);
            // 直接用夹具中的裁剪块，单独安装，避开同页无关的 PDF 和音频。
            var blocks = read.Document.Canvases.Single().Blocks;
            blocks.RemoveAll(block => block is not UInkMedia { Crop: not null });
            var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages.Single();
            using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache"));
            var canvas = new InkCanvas { Background = Brushes.Transparent };
            WaitForUi(HeadlessWindow(canvas, new TimeMachine()).InstallUInkPage(page, cache, UInkMediaMapper.PageCoordinates(page.Canvas, 1, 1)));
            c.Equal(1, read.DiagnosticCounts.GetValueOrDefault("mediaCropIgnored"), "foreign bitmap crop is diagnosed once");
            c.That(read.RequiresSaveAs, "bitmap crop fallback requires Save As");
            var image = (Image)canvas.Children[0];
            c.Equal(Stretch.Fill, image.Stretch, "fixture file fit maps to native Stretch");

            var media = page.Media.Single();
            var full = UInkMediaMapper.DecodeBitmap(cache.GetVerifiedPath(media.Path, media.MimeType));
            var reference = new InkCanvas { Background = Brushes.Transparent };
            reference.Children.Add(new Image { Width = 160, Height = 160, Source = full, Stretch = Stretch.Fill,
                RenderTransform = new MatrixTransform(0, 1.5, -1.5, 0, 1170, 75) });
            byte[] expected = Render(reference);
            c.That(expected[(255 * 1200 + 960) * 4 + 3] == 255, "full fixture image is visible in its last quadrant");
            c.That(expected.SequenceEqual(Render(canvas)), "crop is ignored on display and all four fixture quadrants are rendered");

            static byte[] Render(InkCanvas surface)
            {
                var size = new Size(1200, 340);
                surface.Measure(size);
                surface.Arrange(new Rect(size));
                var target = new RenderTargetBitmap(1200, 340, 96, 96, PixelFormats.Pbgra32);
                target.Render(surface);
                return Pixels(target);
            }
        }

        private static void DeferredBitmapPngRoundTrip(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            var source = new TransformedBitmap(Bitmap(), new RotateTransform(90));
            var image = new Image { Width = 15, Height = 25, Source = source };
            var page = Page(0);
            MainWindow.CaptureUInkPage(page, null, new StrokeCollection(), new[] { image });
            var capture = page.Elements.Single();
            c.That(capture.Bitmap.IsFrozen && !source.IsFrozen, "freeze a snapshot without freezing the live bitmap");
            byte[] expected = Pixels(source);

            string file = Path.Combine(tmp.Root, "bitmap.png");
            Task.Run(() =>
            {
                using var stream = File.Create(file);
                UInkMediaMapper.EncodePng(capture.Bitmap, stream);
            }).GetAwaiter().GetResult();
            var restored = UInkMediaMapper.DecodeBitmap(file);
            c.Equal(source.PixelWidth, restored.PixelWidth, "PNG reloaded width");
            c.Equal(source.PixelHeight, restored.PixelHeight, "PNG reloaded height");
            c.That(expected.SequenceEqual(Pixels(restored)), "PNG pixels round trip exactly");
        }

        private static void MediaResourcesAcrossPages(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string file = Path.Combine(tmp.Root, "source.png"), secondFile = Path.Combine(tmp.Root, "same.png");
            using (var stream = File.Create(file)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            File.Copy(file, secondFile);
            string expectedEntry = UInkExtraArchive.ContentHashPath(File.ReadAllBytes(file), ".png");

            var live = new InkCanvas();
            var first = new Image { Width = 20, Height = 30, Source = FileBitmap(file), Stretch = Stretch.Uniform };
            InkCanvas.SetLeft(first, 12);
            live.Children.Add(first);
            var second = new Image { Width = 20, Height = 10, Source = FileBitmap(secondFile), Stretch = Stretch.None, Opacity = 0.4 };
            InkCanvas.SetTop(second, 20);
            var extra = new Image { Width = 10, Height = 10, Source = new TransformedBitmap(Bitmap(), new RotateTransform(90)) };
            var history = new TimeMachine();
            history.CommitElementInsertHistory(second);
            history.CommitElementInsertHistory(extra);
            var p0 = Page(0);
            var p1 = Page(1);
            MainWindow.CaptureUInkPage(p0, null, live.Strokes, live.Children.Cast<UIElement>());
            MainWindow.CaptureUInkPage(p1, history.GetAppliedHistorySnapshot(), null, null);

            var context = new UInkCaptureContext { Workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid,
                WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 0 }, DpiX = 1.5, DpiY = 1.5 };
            context.Pages.Add(p0);
            context.Pages.Add(p1);
            string target = Path.Combine(tmp.Root, "all-pages.uink");
            Task.Run(() => context.Save(target, false)).GetAwaiter().GetResult();
            using (var pack = ZipFile.OpenRead(target + ".extra"))
            {
                var original = pack.GetEntry(expectedEntry);
                c.That(original != null, "original PNG entry uses its exact byte digest");
                if (original != null)
                {
                    using var copied = original.Open();
                    using var bytes = new MemoryStream();
                    copied.CopyTo(bytes);
                    c.That(File.ReadAllBytes(file).SequenceEqual(bytes.ToArray()), "original file bytes survive");
                }
                c.Equal(2, pack.Entries.Count, "two original file paths share one entry and memory PNG has its own");
            }

            var read = UInkReader.Read(target, new UInkReadOptions { MaterializeContent = false });
            var canvas = new InkCanvas();
            var dpi = VisualTreeHelper.GetDpi(canvas);
            var board = UInkIccMapper.BuildPageIndex(read, dpi.DpiScaleX, dpi.DpiScaleY);
            c.Equal(2, board.Pages.Count, "two saved pages");
            c.That(!board.Pages[1].IsMaterialized, "second page deferred until installation");
            using var cache = UInkMediaRestoreCache.Open(target, Path.Combine(tmp.Root, "cache"));
            var machine = new TimeMachine();
            var window = HeadlessWindow(canvas, machine);
            WaitForUi(window.InstallUInkPage(board.Pages[0], cache));
            c.Equal(1, canvas.Children.Count, "first page media only");
            c.Equal(expectedEntry, board.Pages[0].Media.Single().Path, "first file resource");
            var firstBitmap = ((Image)canvas.Children[0]).Source;
            c.Near(18 / dpi.DpiScaleX, ((FrameworkElement)canvas.Children[0]).RenderTransform.Value.OffsetX, "first page Device translation");

            canvas.Children.Clear();
            WaitForUi(window.InstallUInkPage(board.Pages[1], cache));
            c.That(board.Pages[1].IsMaterialized, "second page materialized by install");
            c.Equal(2, canvas.Children.Count, "second page restores file and PNG");
            c.Equal(expectedEntry, board.Pages[1].Media[0].Path, "identical original resources share a path");
            var restored = (Image)canvas.Children[0];
            c.That(ReferenceEquals(firstBitmap, restored.Source), "content cache shares the frozen bitmap");
            c.Equal(Stretch.Fill, restored.Stretch, "second page stores the native None picture as its visible frame");
            c.Near(0.4, restored.Opacity, "second page retains opacity");
            c.Near((20 + (10 - second.Source.Height) / 2) * 1.5 / dpi.DpiScaleY,
                restored.RenderTransform.Value.OffsetY, "second page includes native None alignment");
            c.That(board.Pages[1].Media[1].Path.StartsWith("media/", StringComparison.Ordinal) &&
                board.Pages[1].Media[1].MimeType == "image/png", "memory bitmap has a hashed PNG resource");
            window.ApplyHistoryToCanvas(machine.Undo());
            c.Equal(1, canvas.Children.Count, "undo last insertion on second page");
            window.ApplyHistoryToCanvas(machine.Redo());
            c.Equal(2, canvas.Children.Count, "redo last insertion on second page");
        }

        private static void WorkSetKeepsSnapshotBytes(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            using var work = new UInkMediaWorkSet();
            string source = Path.Combine(tmp.Root, "mutable.png");
            using (var stream = File.Create(source)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            byte[] original = File.ReadAllBytes(source);
            string entryPath = work.Add(source, null, "image/png");
            File.WriteAllBytes(source, new byte[] { 4, 5, 6 });
            c.Equal(entryPath, work.Add(source, null, "image/png"), "each source is captured once per save");
            c.Equal(UInkExtraArchive.ContentHashPath(original, ".png"), entryPath, "hash uses captured bytes");
            string path = Path.Combine(tmp.Root, "snapshot.extra");
            UInkExtraArchive.WriteArchive(path, work.Resources);
            using var archive = ZipFile.OpenRead(path);
            using var entry = archive.Entries.Single().Open();
            using var bytes = new MemoryStream();
            entry.CopyTo(bytes);
            c.That(original.SequenceEqual(bytes.ToArray()), "archive bytes are independent of subsequent source edits");
        }

        private static void UnvisitedMediaBakesViewport(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string file = Path.Combine(tmp.Root, "source.png");
            using (var stream = File.Create(file)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            string entry = UInkExtraArchive.ContentHashPath(file, ".png");
            var workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid,
                WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 0 };
            var first = Page(0);
            var imported = Page(1);
            imported.Canvas.Viewport = new UInkViewport { X = 100, Y = 50, Scale = 1.5f };
            imported.Media.Add(new UInkMedia { Path = entry, MimeType = "image/png", Width = 250, Height = 180, Fit = 3,
                Crop = new UInkCrop { X = 0, Y = 1, Width = 1, Height = 2 },
                Transform = new[] { 0f, 2f, -3f, 0f, 140f, 80f } });
            var doc = UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null, new[] { workspace }, new[] { first, imported }, 0);
            string original = Path.Combine(tmp.Root, "imported.uink");
            UInkSaveService.SaveFull(doc, original, new[] { (entry, file) });
            var read = UInkReader.Read(original, new UInkReadOptions { MaterializeContent = false });
            var pending = UInkIccMapper.BuildPageIndex(read, 1.5, 1.5).Pages[1];
            c.That(!pending.IsMaterialized, "source page starts deferred");

            using var cache = UInkMediaRestoreCache.Open(original, Path.Combine(tmp.Root, "cache"));
            var snapshot = new UInkCaptureContext { Workspace = workspace, DpiX = 1, DpiY = 1, Resources = cache };
            snapshot.Pages.Add(Page(0));
            var captured = Page(1);
            snapshot.CapturePendingPage(captured, pending, UInkMediaMapper.PageCoordinates(pending.Canvas, 1.5, 1.5));
            snapshot.Pages.Add(captured);
            string target = Path.Combine(tmp.Root, "copy.uink");
            snapshot.Save(target, false);
            c.That(!pending.IsMaterialized, "save does not install the deferred source page");
            var saved = UInkReader.Read(target).Document.Canvases[1];
            c.That(saved.Canvas.Viewport == null, "new snapshot uses the identity viewport");
            var media = (UInkMedia)saved.Blocks.Single();
            c.Floats(new[] { 0f, 2f, -3f, 0f, 40f, 30f }, media.Transform, "viewport and target DPI baked into unvisited media");
            c.Near(250, media.Width, "local width unchanged by viewport");
            c.Near(180, media.Height, "local height unchanged by viewport");
            c.Equal<int?>(3, media.Fit, "deferred fit");
            c.Near(1, media.Crop?.Y, "deferred resource crop");
        }

        private static void MissingMediaSharesUndoGroup(UInkChecks c)
        {
            using var bytes = new MemoryStream();
            var encoder = new UInkTestEncoder(bytes);
            encoder.Header(11, 1);
            encoder.HeaderExtension();
            encoder.Canvas(0, whiteboard: true);
            encoder.Media(0, 0, "images/missing.png");
            encoder.Media(1, 0, "../outside.png");
            encoder.Ink(2, 0, 0x112233, new[] { new UInkTestPoint(5, 6, 4) });
            var read = UInkReader.Read(bytes.ToArray(), new UInkReadOptions { MaterializeContent = false });
            var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages.Single();
            var canvas = new InkCanvas();
            var history = new TimeMachine();
            var window = HeadlessWindow(canvas, history);
            using var cache = new UInkMediaRestoreCache(null, null, null);
            Task.Run(() => MainWindow.PrepareUInkMediaFiles(page, cache)).GetAwaiter().GetResult();
            WaitForUi(window.InstallUInkPage(page, cache));
            c.That(read.RequiresSaveAs, "missing resources require Save As");
            c.Equal(2, canvas.Children.Count, "both resource failures keep their layout");
            c.Equal(1, canvas.Strokes.Count, "other contents remain");
            c.Equal(1, page.History.Length, "missing media and stroke retain a single undo group");
            var first = (UInkMissingMedia)canvas.Children[0];
            var second = (UInkMissingMedia)canvas.Children[1];
            var dpi = VisualTreeHelper.GetDpi(canvas);
            c.Near(512 / dpi.DpiScaleX, first.Width, "placeholder uses original frame");
            c.Near(0, InkCanvas.GetLeft(first), "placeholder uses matrix positioning");
            c.Near(100 / dpi.DpiScaleX, first.RenderTransform.Value.OffsetX, "placeholder preserves horizontal translation");
            c.Near(50 / dpi.DpiScaleY, first.RenderTransform.Value.OffsetY, "placeholder preserves vertical translation");
            c.That(ReferenceEquals(((UInkGroupHistory)page.History[0]).Elements[1], second), "second slot preserves order");
            window.ApplyHistoryToCanvas(history.Undo());
            c.Equal(0, canvas.Children.Count, "single undo removes both placeholders");
            c.Equal(0, canvas.Strokes.Count, "same undo removes the stroke");
            window.ApplyHistoryToCanvas(history.Redo());
            c.That(ReferenceEquals(first, canvas.Children[0]) && ReferenceEquals(second, canvas.Children[1]), "redo restores original order");
            c.Equal(1, canvas.Strokes.Count, "same redo restores the stroke");
        }

        private static void PlaybackStartIsClamped(UInkChecks c)
        {
            var duration = new Duration(TimeSpan.FromSeconds(3));
            c.Equal(TimeSpan.Zero, UInkPlayback.StartPosition(-2, duration), "negative start clamps to zero");
            c.Equal(TimeSpan.FromSeconds(1.25), UInkPlayback.StartPosition(1.25, duration), "in-range start");
            c.Equal(TimeSpan.FromSeconds(3), UInkPlayback.StartPosition(double.MaxValue, duration), "seek is bounded before conversion");
        }

        private static void ImportedPdfFlipKeepsWhiteboardHistory(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string pdfFile = Path.Combine(tmp.Root, "two-pages.pdf");
            WriteTwoPagePdf(pdfFile);
            string entry = UInkExtraArchive.ContentHashPath(pdfFile, ".pdf");
            var first = Page(0);
            var second = Page(1);
            first.Canvas.Background = second.Canvas.Background = new UInkBackground { Color = new UInkColor { Fallback = 0xffffff } };
            first.Media.Add(new UInkMedia { Path = entry, MimeType = "application/pdf", Width = 90, Height = 55,
                Fit = 0, Crop = new UInkCrop { X = 75, Width = 75, Height = 75 }, PageCount = 3 });
            first.MediaOwners.Add(0);
            first.Strokes = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(10, 20) }) };
            first.StrokeOwners.Add(0);
            string path = Path.Combine(tmp.Root, "pdf-board.uink");
            UInkSaveService.SaveFull(UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null,
                new[] { Whiteboard() }, new[] { first, second }, 0), path, new[] { (entry, pdfFile) });

            var projection = Project(path);
            using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache"));
            var machine = new TimeMachine();
            var canvas = new InkCanvas();
            var window = HeadlessWindow(canvas, machine);
            var histories = ConfigureBoard(window, projection, cache);
            var originalContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(canvas.Dispatcher));
            try
            {
                RestoreBoardPage(window);
                var pdf = (PdfEmbeddedView)canvas.Children[0];
                PumpUiUntil(() => pdf.Content is UInkMissingMedia ||
                    pdf.Content is Grid grid && grid.Children.Count == 1 && grid.Children[0] is Image { Source: BitmapSource });
                c.Equal((uint)2, pdf.PageCount, "actual WinRT page count takes precedence");
                c.That(pdf.Content is Grid && !pdf.EnableStrokesPersistence && pdf.ClearAllStrokes == null,
                    "imported PDF initializes without canvas ink persistence");
                var firstPageImage = (Image)((Grid)pdf.Content).Children[0];
                var firstRaster = (BitmapSource)firstPageImage.Source;
                c.Equal(Stretch.Fill, firstPageImage.Stretch, "PDF fit maps onto the existing native image");
                c.Near(90, pdf.Width, "first page keeps the mapped DIP width");
                c.Near(55, pdf.Height, "first page keeps the mapped DIP height");
                AssertRaster(firstRaster, Colors.Red, Colors.Blue, "first page");
                c.Equal(1, projection.ReadResult.DiagnosticCounts.GetValueOrDefault("mediaCropIgnored"), "PDF crop fallback is diagnosed");
                c.That(projection.ReadResult.DiagnosticCounts.ContainsKey("MEDIA-9"), "wrong declared PDF page count is reported");
                c.Equal(1, machine.GetAppliedHistorySnapshot().Length, "PDF and stroke form one group");

                WaitForUi(MainWindow.NavigateRestoredPdfAsync(pdf, previous: false));
                c.Equal((uint)1, pdf.CurrentPageIndex, "PDF actually flips to the second page");
                c.That(pdf.Content is Grid && pdf.CanGoPrevious, "bounded rendering updates the PDF navigation state");
                var secondPageImage = (Image)((Grid)pdf.Content).Children[0];
                c.That(ReferenceEquals(firstPageImage, secondPageImage) && !ReferenceEquals(firstRaster, secondPageImage.Source),
                    "page navigation updates the existing native image");
                c.Near(90, pdf.Width, "second page keeps the mapped DIP width");
                c.Near(55, pdf.Height, "second page keeps the mapped DIP height");
                AssertRaster((BitmapSource)secondPageImage.Source, Colors.Green, Colors.Yellow, "second page");
                c.Equal(1, canvas.Strokes.Count, "flipping the PDF preserves canvas ink");
                c.That(machine.CanUndo, "flipping the PDF preserves the undo cursor");
                window.ApplyHistoryToCanvas(machine.Undo());
                c.Equal(0, canvas.Strokes.Count, "one undo removes the ink");
                c.Equal(0, canvas.Children.Count, "same undo removes the PDF");
                window.ApplyHistoryToCanvas(machine.Redo());
                c.Equal(1, canvas.Strokes.Count, "redo restores the ink");
                c.That(canvas.Children.Count == 1 && ReferenceEquals(pdf, canvas.Children[0]), "redo restores the same PDF");

                MoveBoardPage(window, 2);
                c.Equal(0, canvas.Children.Count, "the next whiteboard page has no PDF");
                MoveBoardPage(window, 1);
                c.That(canvas.Children.Count == 1 && ReferenceEquals(pdf, canvas.Children[0]), "board round-trip retains the PDF");
                c.Equal((uint)1, pdf.CurrentPageIndex, "board round-trip retains the PDF page");
                c.Equal(1, canvas.Strokes.Count, "board round-trip retains ink");
                c.That(machine.CanUndo && histories[1].Length == 1, "board round-trip retains the composite history");
            }
            finally { SynchronizationContext.SetSynchronizationContext(originalContext); }

            void AssertRaster(BitmapSource source, Color left, Color right, string label)
            {
                int width = source.PixelWidth, height = source.PixelHeight;
                c.That(width > 0 && height > 0 && width <= PdfWinRtHelper.UInkMaxSide && height <= PdfWinRtHelper.UInkMaxSide &&
                    (long)width * height <= PdfWinRtHelper.UInkMaxPixels, label + " output pixel budget");
                c.Near(width / 2d, height, label + " raster aspect ratio", 1);

                // 取两侧色块内部的小样本。裁掉任一半，或翻页后仍显示上一页，都无法满足这两个断言。
                var pixels = source.Format == PixelFormats.Bgra32 ? source :
                    new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                CheckBand(width / 4, left, "left");
                CheckBand(width * 3 / 4, right, "right");

                void CheckBand(int x, Color expected, string side)
                {
                    var pixel = new byte[4];
                    pixels.CopyPixels(new Int32Rect(x, height / 2, 1, 1), pixel, 4, 0);
                    c.Near(expected.R, pixel[2], label + " " + side + " red", 8);
                    c.Near(expected.G, pixel[1], label + " " + side + " green", 8);
                    c.Near(expected.B, pixel[0], label + " " + side + " blue", 8);
                }
            }
        }

        private static void PdfRasterLimits(UInkChecks c)
        {
            c.Equal(new Size(612, 792), PdfWinRtHelper.UInkRenderSize(612, 792), "ordinary page raster dimensions");
            foreach (double scale in new[] { 1d, 1.5, 1.8, 2.0 })
            {
                var wide = PdfWinRtHelper.UInkRenderSize(9000, 100, scale);
                var square = PdfWinRtHelper.UInkRenderSize(4096, 4096, scale);
                c.Near(Math.Floor(PdfWinRtHelper.UInkMaxSide / scale), wide.Width, $"DIP side at scale {scale}");
                c.Near(Math.Floor(Math.Sqrt(PdfWinRtHelper.UInkMaxPixels) / scale), square.Width, $"DIP area at scale {scale}");
                c.Equal(square.Width, square.Height, "square page retains its aspect");
                foreach (var size in new[] { wide, square })
                    c.That(size.Width * scale <= PdfWinRtHelper.UInkMaxSide &&
                        size.Height * scale <= PdfWinRtHelper.UInkMaxSide &&
                        Math.Ceiling(size.Width * scale) * Math.Ceiling(size.Height * scale) <= PdfWinRtHelper.UInkMaxPixels,
                        $"expected output obeys side and pixel limits at {scale}");
            }

            var rounded = PdfWinRtHelper.UInkRenderSize(2718, 2830, 1.5);
            c.That(Math.Ceiling(rounded.Width * 1.5) * Math.Ceiling(rounded.Height * 1.5) <= PdfWinRtHelper.UInkMaxPixels,
                "per-axis output rounding cannot exceed the pixel area limit");

            using var stream = new PdfWinRtHelper.UInkPdfOutputStream(8);
            stream.Write(new byte[8], 0, 8);
            Reject(() => stream.WriteByte(0));
            Reject(() => stream.SetLength(9));
            Reject(() => stream.Write(new byte[1].AsSpan()));
            Reject(() => stream.WriteAsync(new byte[1], 0, 1).GetAwaiter().GetResult());
            c.Equal(8L, stream.Length, "writes beyond the PDF byte limit leave stream length unchanged");

            void Reject(Action write)
            {
                try { write(); c.That(false, "oversized PDF output must fail"); }
                catch (InvalidDataException) { }
            }
        }

        private static void NativeBitmapDpiRoundTripPixels(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            var coordinates = new UInkCoordinateMap(1.5, 1.5);
            var sz = new Size(220, 120);
            foreach (var stretch in new[] { Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill, Stretch.None })
            foreach (var (dpiX, dpiY) in new[] { (96d, 96d), (120d, 120d), (96d, 192d) })
                Verify(stretch, dpiX, dpiY, 100, 50, 80, stretch == Stretch.UniformToFill ? 50 : 40);
            Verify(Stretch.None, 96, 96, 100, 40, 140, 64);

            void Verify(Stretch stretch, double dpiX, double dpiY, int pixelsX, int pixelsY, double width, double height)
            {
                var pixels = new byte[pixelsX * pixelsY * 4];
                for (int y = 0; y < pixelsY; y++)
                for (int x = 0; x < pixelsX; x++)
                {
                    int offset = (y * pixelsX + x) * 4;
                    pixels[offset + (y < pixelsY / 2 ? 2 : 0)] = 255;
                    pixels[offset + 1] = (byte)(x >= pixelsX / 4 && x < pixelsX * 3 / 4 ? 255 : 0);
                    pixels[offset + 3] = 255;
                }
                var image = new Image { Width = width, Height = height, Stretch = stretch,
                    Source = BitmapSource.Create(pixelsX, pixelsY, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, pixelsX * 4) };
                InkCanvas.SetLeft(image, 20);
                InkCanvas.SetTop(image, 16);
                var live = new InkCanvas { Background = Brushes.Transparent };
                VisualTreeHelper.SetRootDpi(live, new DpiScale(1.5, 1.5));
                live.Children.Add(image);
                byte[] before = Render(live);
                int ColoredOnRow(byte[] bytes, int y) => Enumerable.Range(0, 330).Count(x =>
                {
                    int i = (y * 330 + x) * 4;
                    return bytes[i + 3] == 255 && (bytes[i] != 0 || bytes[i + 2] != 0);
                });
                int footprint = Enumerable.Range(0, 180).Max(y => ColoredOnRow(before, y));
                c.That(footprint > 0 && footprint < 330, "transparent canvas measures only the colored bitmap");
                if (stretch == Stretch.None && width == 140)
                    c.Equal(150, footprint, "100 px at 96 DPI renders 150 screen pixels");

                var input = Page(0);
                MainWindow.CaptureUInkPage(input, null, live.Strokes, live.Children.Cast<UIElement>());
                var context = new UInkCaptureContext { Workspace = Whiteboard(), DpiX = 1.5, DpiY = 1.5 };
                context.Pages.Add(input);
                string path = Path.Combine(tmp.Root, FormattableString.Invariant($"{stretch}-{dpiX}-{dpiY}-{width}.uink"));
                Task.Run(() => context.Save(path, false)).GetAwaiter().GetResult();
                var restored = new InkCanvas { Background = Brushes.Transparent };
                VisualTreeHelper.SetRootDpi(restored, new DpiScale(1.5, 1.5));
                using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache"));
                var page = Project(path).Pages.Single();
                page.EnsureMaterialized();
                Task.Run(() => MainWindow.PrepareUInkMediaFiles(page, cache)).GetAwaiter().GetResult();
                WaitForUi(HeadlessWindow(restored, new TimeMachine()).InstallUInkPage(page, cache, coordinates));
                var media = page.Media.Single();
                var picture = (Image)restored.Children[0];
                c.That(media.Crop == null, "native image clipping is already reflected in the saved resource");
                c.Equal(UInkMediaMapper.StretchFromFit(media.Fit), picture.Stretch, "import uses the recorded native Stretch");
                c.That(!page.ReadResult.RequiresSaveAs, "ICC bitmap can be reopened without a compatibility fallback");
                c.That(picture.Source is BitmapSource, "saved bitmap installs without fallback");
                // ICC 不创建 None/Cover；这两种布局验证公共可见框及可打开，Fill/Uniform 仍要求逐像素相同。
                if (stretch is Stretch.None or Stretch.UniformToFill)
                {
                    double naturalWidth = pixelsX * 96 / dpiX, naturalHeight = pixelsY * 96 / dpiY;
                    double visibleWidth = stretch == Stretch.None ? Math.Min(width, naturalWidth) : width;
                    double visibleHeight = stretch == Stretch.None ? Math.Min(height, naturalHeight) : height;
                    double left = (20 + (width - visibleWidth) / 2) * 1.5;
                    double top = (16 + (height - visibleHeight) / 2) * 1.5;
                    c.Equal<int?>(0, media.Fit, "public fit describes the visible bitmap");
                    c.Near(left, media.Transform[4], "public left in Device pixels", 0.5);
                    c.Near(top, media.Transform[5], "public top in Device pixels", 0.5);
                    c.Near(left + visibleWidth * 1.5, media.Transform[4] + media.Width, "public right in Device pixels", 0.5);
                    c.Near(top + visibleHeight * 1.5, media.Transform[5] + media.Height, "public bottom in Device pixels", 0.5);
                    return;
                }
                if (stretch == Stretch.Uniform && dpiX != dpiY)
                {
                    c.Equal<int?>(0, media.Fit, "non-square bitmap DPI stores the actual native DIP aspect");
                    c.Near(120, media.Width, "non-square Uniform width on disk");
                    c.Near(30, media.Height, "non-square Uniform height on disk");
                }
                c.That(before.SequenceEqual(Render(restored)),
                    FormattableString.Invariant($"{stretch} at {dpiX}×{dpiY} bitmap DPI preserves the raster at 150% display DPI"));

            }

            byte[] Render(InkCanvas canvas)
            {
                canvas.Measure(sz);
                canvas.Arrange(new Rect(sz));
                var target = new RenderTargetBitmap(330, 180, 144, 144, PixelFormats.Pbgra32);
                target.Render(canvas);
                return Pixels(target);
            }
        }

        private static void ImportedVideoKeepsNativeLayout(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string video = Path.Combine(tmp.Root, "clip.wmv");
            // 仅验证资源准备和原生控件布局；没有挂载媒体，也无需系统解码器。
            File.WriteAllBytes(video, Convert.FromHexString("3026B2758E66CF11A6D900AA0062CE6C"));
            string entry = UInkExtraArchive.ContentHashPath(video, ".wmv");
            var input = Page(0);
            input.Media.Add(new UInkMedia { MimeType = "video/x-ms-wmv", Path = entry, Width = 220, Height = 160,
                Fit = 2, Crop = new UInkCrop { X = 1, Y = 1, Width = 20, Height = 20 } });
            string file = Path.Combine(tmp.Root, "video.uink");
            UInkSaveService.SaveFull(UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null,
                new[] { Whiteboard() }, new[] { input }, 0), file, new[] { (entry, video) });
            var page = Project(file).Pages.Single();
            using var cache = UInkMediaRestoreCache.Open(file, Path.Combine(tmp.Root, "cache"));
            var canvas = new InkCanvas();
            var window = HeadlessWindow(canvas, new TimeMachine());
            WaitForUi(window.InstallUInkPage(page, cache, UInkCoordinateMap.Identity));
            var control = (CanvasMediaControl)canvas.Children[0];
            try
            {
                var box = new Size(220, 160);
                control.Measure(box);
                control.Arrange(new Rect(box));
                c.That(((Grid)control.FindName("PreviewHost")).ActualHeight < box.Height, "native control retains its own control row");
                c.Equal(Stretch.Uniform, control.MediaPlayer.Stretch, "video uses the native preview stretch");
                c.That(control.MediaPlayer.Clip == null, "video crop leaves the complete native preview");
                c.Equal(1, page.ReadResult.DiagnosticCounts.GetValueOrDefault("mediaVideoFitIgnored"), "foreign video fit is diagnosed");
                c.Equal(1, page.ReadResult.DiagnosticCounts.GetValueOrDefault("mediaCropIgnored"), "foreign video crop is diagnosed");
                c.That(page.ReadResult.RequiresSaveAs, "video layout fallback requires Save As");
            }
            finally
            {
                control.Shutdown();
                canvas.Children.Clear();
            }
        }

        private static void NativeVideoUsesPublicPreviewBox(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string video = Path.Combine(tmp.Root, "native.wmv");
            File.WriteAllBytes(video, Convert.FromHexString("3026B2758E66CF11A6D900AA0062CE6C"));
            var control = new CanvasMediaControl { Width = 300, Height = 220, RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new MatrixTransform(1.1, 0.2, -0.15, 0.9, 8, 9) };
            control.Initialize(video);
            InkCanvas.SetLeft(control, 23);
            InkCanvas.SetTop(control, 31);
            var canvas = new InkCanvas { Width = 500, Height = 400 };
            canvas.Children.Add(control);
            try
            {
                canvas.Measure(new Size(500, 400));
                canvas.Arrange(new Rect(0, 0, 500, 400));
                var preview = (Grid)control.FindName("PreviewHost");
                c.That(preview.ActualHeight > 0 && preview.ActualHeight < control.Height, "native video has a separate preview");
                var previewMap = preview.TransformToAncestor(canvas);
                var outerMap = control.TransformToAncestor(canvas);
                var coordinates = new UInkCoordinateMap(1.5, 2);
                string path = SaveCanvas(tmp.Root, "native-video", canvas, 1.5, 2);
                var media = UInkReader.Read(path).Document.Canvases.Single().Blocks.OfType<UInkMedia>().Single();
                c.Equal<int?>(1, media.Fit, "video public fit is Contain");
                c.Near(preview.ActualWidth * 1.5, media.Width, "public preview width in Device pixels");
                c.Near(preview.ActualHeight * 2, media.Height, "public preview height in Device pixels");
                var matrix = coordinates.MapMediaMatrix(media.Transform);
                var points = new[] { new Point(), new Point(100, 0), new Point(0, 100) };
                foreach (var point in points)
                    PointNear(c, previewMap.Transform(point), matrix.Transform(point), "public preview placement");
                c.That(media.Extra?.ContainsKey("icc:mediaControl/v1") == true, "outer control box is in the versioned extra");

                using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache"));
                var restored = new InkCanvas();
                var page = Project(path).Pages.Single();
                WaitForUi(HeadlessWindow(restored, new TimeMachine()).InstallUInkPage(page, cache, coordinates));
                var reopened = (CanvasMediaControl)restored.Children[0];
                try
                {
                    c.Near(300, reopened.Width, "outer width on reopen");
                    c.Near(220, reopened.Height, "outer height on reopen");
                    foreach (var point in points)
                        PointNear(c, outerMap.Transform(point), reopened.RenderTransform.Value.Transform(point), "reopened outer placement");
                    c.That(!page.ReadResult.RequiresSaveAs, "ICC native video has no layout fallback");
                }
                finally { reopened.Shutdown(); restored.Children.Clear(); }
            }
            finally { control.Shutdown(); canvas.Children.Clear(); }
        }

        private static void ForeignMediaFitRequiresSaveAs(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string png = Path.Combine(tmp.Root, "foreign.png");
            using (var stream = File.Create(png)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            string pdf = Path.Combine(tmp.Root, "foreign.pdf");
            WriteTwoPagePdf(pdf);
            string video = Path.Combine(tmp.Root, "foreign.wmv");
            File.WriteAllBytes(video, Convert.FromHexString("3026B2758E66CF11A6D900AA0062CE6C"));

            Verify(png, "image/png", 0, null);
            Verify(png, "image/png", 1, null);
            Verify(png, "image/png", 2, "mediaVisualFitApproximation");
            Verify(png, "image/png", 3, "mediaVisualFitApproximation");
            Verify(pdf, "application/pdf", 2, "mediaVisualFitApproximation");
            Verify(pdf, "application/pdf", 3, "mediaVisualFitApproximation");
            Verify(video, "video/x-ms-wmv", null, "mediaVideoFitIgnored");
            Verify(video, "video/x-ms-wmv", 1, "mediaVideoFitIgnored");

            void Verify(string source, string mime, int? fit, string expected)
            {
                string entry = UInkExtraArchive.ContentHashPath(source, Path.GetExtension(source));
                var input = Page(0);
                input.Media.Add(new UInkMedia { MimeType = mime, Path = entry, Width = 220, Height = 160, Fit = fit });
                string file = Path.Combine(tmp.Root, Path.GetFileName(source) + "-" + fit + ".uink");
                UInkSaveService.SaveFull(UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null,
                    new[] { Whiteboard() }, new[] { input }, 0), file, new[] { (entry, source) });
                var page = Project(file).Pages.Single();
                page.EnsureMaterialized();
                using var cache = UInkMediaRestoreCache.Open(file, Path.Combine(tmp.Root, "cache"));
                MainWindow.PrepareUInkMediaFiles(page, cache);
                string label = mime + " fit=" + fit;
                c.That(File.Exists(page.MediaFiles.Single()), label + " resource remains usable");
                c.Equal(expected != null, page.ReadResult.RequiresSaveAs, label + " Save As");
                if (expected != null)
                    c.Equal(1, page.ReadResult.DiagnosticCounts.GetValueOrDefault(expected), label + " layout diagnostic");
                var notice = typeof(MainWindow).GetMethod("TakeUInkMediaNotice", BindingFlags.Static | BindingFlags.NonPublic);
                c.Equal(expected != null, notice.Invoke(null, new object[] { page.ReadResult, cache }) is string, label + " aggregate notice");
            }
        }

        private static void RestoredBitmapIsCollectedForLegacySidecar(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            var image = new Image { Width = 35, Height = 22, Stretch = Stretch.Fill, Source = Bitmap() };
            InkCanvas.SetLeft(image, 27);
            InkCanvas.SetTop(image, 44);
            var canvas = new InkCanvas();
            canvas.Children.Add(image);
            string path = SaveCanvas(tmp.Root, "legacy-source", canvas);

            using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache"));
            var restored = new InkCanvas();
            var window = HeadlessWindow(restored, new TimeMachine());
            WaitForUi(window.InstallUInkPage(Project(path).Pages.Single(), cache, UInkCoordinateMap.Identity));
            var entries = new List<CanvasElementInfo>();
            typeof(MainWindow).GetMethod("CollectCanvasElementsMetadata", Fields).Invoke(window, new object[] { entries });
            c.Equal(1, entries.Count, "legacy collector includes one restored image");
            var entry = entries.Single();
            c.Equal("Image", entry.Type, "legacy element type");
            c.That(File.Exists(entry.SourcePath), "legacy source path points at the persistent restore cache");
            c.That(Pixels(Bitmap()).SequenceEqual(Pixels(UInkMediaMapper.DecodeBitmap(entry.SourcePath))), "legacy source contains the restored image");
            c.Near(27, entry.Left, "legacy left");
            c.Near(44, entry.Top, "legacy top");
            c.Near(35, entry.Width, "legacy width");
            c.Near(22, entry.Height, "legacy height");
            c.Equal("Fill", entry.Stretch, "legacy stretch");
        }

        private static void ReplacedValidPngKeepsDisplayedPixels(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string source = Path.Combine(tmp.Root, "mutable.png");
            using (var stream = File.Create(source)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            var canvas = new InkCanvas();
            var image = new Image { Width = 25, Height = 30, Stretch = Stretch.Fill, Source = FileBitmap(source) };
            canvas.Children.Add(image);
            byte[] expected = Pixels((BitmapSource)image.Source);
            string original = SaveCanvas(tmp.Root, "before-replacement", canvas);

            ReplacePng(source);
            VerifySavedPixels(SaveCanvas(tmp.Root, "replaced-original", canvas), "ordinary file bitmap");

            using var cache = UInkMediaRestoreCache.Open(original, Path.Combine(tmp.Root, "restored-cache"));
            var restored = new InkCanvas();
            var page = Project(original).Pages.Single();
            WaitForUi(HeadlessWindow(restored, new TimeMachine()).InstallUInkPage(page, cache, UInkCoordinateMap.Identity));
            var mapped = (UInkBitmapImage)restored.Children[0];
            ReplacePng(mapped.SourcePath);
            VerifySavedPixels(SaveCanvas(tmp.Root, "replaced-cache", restored), "UInk restored bitmap");

            void ReplacePng(string path)
            {
                var changed = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgra32, null, new byte[24], 8);
                var lastWrite = File.GetLastWriteTimeUtc(path);
                using (var stream = File.Create(path)) UInkMediaMapper.EncodePng(changed, stream);
                File.SetLastWriteTimeUtc(path, lastWrite.AddSeconds(5));
                c.That(!expected.SequenceEqual(Pixels(UInkMediaMapper.DecodeBitmap(path))), "replacement is a valid different PNG");
            }

            void VerifySavedPixels(string path, string label)
            {
                var media = UInkReader.Read(path).Document.Canvases.Single().Blocks.OfType<UInkMedia>().Single();
                using var savedCache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "verify-cache"));
                var bitmap = savedCache.GetBitmap(savedCache.GetVerifiedPath(media.Path, media.MimeType));
                c.That(expected.SequenceEqual(Pixels(bitmap)), label + " saves the originally displayed pixels");
            }
        }

        private static string SaveCanvas(string directory, string name, InkCanvas canvas, double dpiX = 1, double dpiY = 1)
        {
            var input = Page(0);
            MainWindow.CaptureUInkPage(input, null, canvas.Strokes, canvas.Children.Cast<UIElement>());
            var context = new UInkCaptureContext { Workspace = Whiteboard(), DpiX = dpiX, DpiY = dpiY };
            context.Pages.Add(input);
            return Task.Run(() => context.Save(Path.Combine(directory, name + ".uink"), false)).GetAwaiter().GetResult();
        }

        private static void SaveAsReportsDroppedMediaAndReencodesBitmap(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string original = Path.Combine(tmp.Root, "source.uink");
            using (var bytes = new MemoryStream())
            {
                var encoder = new UInkTestEncoder(bytes);
                encoder.Header(11, 2);
                encoder.HeaderExtension();
                encoder.Canvas(0, whiteboard: true);
                encoder.Media(0, 0, "visited/missing.png");
                encoder.Media(1, 0, "icons/unsupported.svg", "image/svg+xml");
                encoder.Canvas(1, whiteboard: true);
                encoder.Media(0, 0, "unvisited/missing.png");
                encoder.Media(1, 0, "icons/unsupported.svg", "image/svg+xml");
                File.WriteAllBytes(original, bytes.ToArray());
            }
            string svg = Path.Combine(tmp.Root, "safe.svg");
            File.WriteAllText(svg, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><rect width=\"8\" height=\"8\"/></svg>");
            UInkExtraArchive.WriteArchive(original + ".extra", new[] { ("icons/unsupported.svg", svg) });
            string imagePath = Path.Combine(tmp.Root, "was.png");
            using (var stream = File.Create(imagePath)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            var fileBitmap = new BitmapImage();
            fileBitmap.BeginInit();
            fileBitmap.UriSource = new Uri(imagePath);
            fileBitmap.CacheOption = BitmapCacheOption.OnLoad;
            fileBitmap.SourceRect = new Int32Rect(0, 1, 2, 2);
            fileBitmap.EndInit();
            byte[] expected = Pixels(fileBitmap);
            var sourceBitmap = FileBitmap(imagePath);
            byte[] expectedFull = Pixels(sourceBitmap);
            File.WriteAllText(imagePath, "These bytes are no longer PNG.");

            var board = Project(original);
            var canvas = new InkCanvas();
            var snapshot = new UInkCaptureContext { Workspace = Whiteboard(), DpiX = 1, DpiY = 1 };
            using var resources = UInkMediaRestoreCache.Open(original, Path.Combine(tmp.Root, "cache"));
            snapshot.Resources = resources;
            Task.Run(() => MainWindow.PrepareUInkMediaFiles(board.Pages[0], resources)).GetAwaiter().GetResult();
            WaitForUi(HeadlessWindow(canvas, new TimeMachine()).InstallUInkPage(board.Pages[0], resources));
            c.That(canvas.Children[1] is UInkMissingMedia, "a safe SVG still uses the missing-resource placeholder");
            canvas.Children.Add(new Image { Source = fileBitmap, Width = 20, Height = 20, Stretch = Stretch.Fill });
            canvas.Children.Add(new Image { Source = sourceBitmap, Width = 20, Height = 20, Stretch = Stretch.Fill });
            string wrongVideo = Path.Combine(tmp.Root, "wrong.flv");
            File.WriteAllText(wrongVideo, "Not Flash video.");
            canvas.Children.Add(new MediaElement { Source = new Uri(wrongVideo), Width = 40, Height = 30 });
            var visited = Page(0);
            MainWindow.CaptureUInkPage(visited, null, canvas.Strokes, canvas.Children.Cast<UIElement>());
            var unvisited = Page(1);
            snapshot.CapturePendingPage(unvisited, board.Pages[1], new UInkCoordinateMap(1, 1));
            snapshot.Pages.Add(visited);
            snapshot.Pages.Add(unvisited);

            string copy = Task.Run(() => snapshot.Save(original, false, UInkSaveService.NormalizeTarget(original))).GetAwaiter().GetResult();
            c.That(copy != original, "imported source is preserved by Save As");
            c.Equal(5, snapshot.DroppedMediaCount, "missing files, unsupported SVGs and invalid video are counted");
            var saved = UInkReader.Read(copy).Document.Canvases.SelectMany(page => page.Blocks).OfType<UInkMedia>().ToArray();
            c.Equal(2, saved.Length, "only the recovered bitmaps are referenced");
            using var restored = UInkMediaRestoreCache.Open(copy, Path.Combine(tmp.Root, "copy-cache"));
            for (int i = 0; i < saved.Length; i++)
            {
                var image = saved[i];
                c.That(image.MimeType == "image/png" && image.Crop == null, "PNG contains the actual bitmap without a separate crop");
                var bitmap = restored.GetBitmap(restored.GetVerifiedPath(image.Path, image.MimeType));
                c.That((i == 0 ? expected : expectedFull).SequenceEqual(Pixels(bitmap)), "PNG archives the frozen display pixels");
            }
            using var savedPack = ZipFile.OpenRead(copy + ".extra");
            c.That(savedPack.Entries.All(entry => entry.FullName.EndsWith(".png", StringComparison.Ordinal)), "Save As archives no SVG");
        }

        private static void VideoMimeSignaturesAndSuffixes(UInkChecks c)
        {
            Verify(".wmv", "video/x-ms-wmv", Convert.FromHexString("3026B2758E66CF11A6D900AA0062CE6C"));
            Verify(".flv", "video/x-flv", new byte[] { 0x46, 0x4c, 0x56, 1, 5, 0, 0, 0, 9 });
            c.Equal("application/octet-stream", UInkExtraArchive.MimeForPath("movie.mkw"), "mkw is not registered");

            void Verify(string ext, string mime, byte[] header)
            {
                c.Equal(mime, UInkExtraArchive.MimeForPath("movie" + ext), "writer MIME");
                c.Equal(ext, UInkMediaRestoreCache.CanonicalExtension(mime), "cache extension");
                c.That(UInkExtraArchive.IsMimeConsistent(mime, header), "valid container signature");
                header[0] = 0;
                c.That(!UInkExtraArchive.IsMimeConsistent(mime, header), "wrong container signature rejected");
            }
        }

        private static void DeferredMediaUsesOriginalSlotAndRejectsStaleResults(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string path = SaveDeferredBoard(tmp.Root);

            foreach (int invalidate in new[] { 0, 1, 2, 3 })
            {
                using var cache = UInkMediaRestoreCache.Open(path, Path.Combine(tmp.Root, "cache-" + invalidate));
                var projection = Project(path);
                var page = projection.Pages[1];
                var canvas = new InkCanvas();
                var machine = new TimeMachine();
                var window = HeadlessWindow(canvas, machine);
                var histories = ConfigureBoard(window, projection, cache);
                window.CurrentWhiteboardIndex = 2;
                // 占用提取锁，确保返回的占位和历史在任何后台资源完成前即可检查。
                object gate = typeof(UInkMediaRestoreCache).GetField("extracted", Fields).GetValue(cache);
                using var locked = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var holding = Task.Run(() =>
                {
                    lock (gate)
                    {
                        locked.Set();
                        release.Wait(TimeSpan.FromSeconds(10));
                    }
                });
                if (!locked.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test resource lock did not become available.");
                Image image;
                Task preparing;
                try
                {
                    preparing = window.InstallUInkPage(page, cache, new UInkCoordinateMap(1, 1));
                    image = (Image)canvas.Children[0];
                    c.That(!preparing.IsCompleted && image.Source == null, "first visit installs a placeholder without waiting for extraction");
                    c.Near(40, image.Width, "first-visit placeholder width");
                    c.Near(10, image.RenderTransform.Value.OffsetX, "first-visit placeholder transform");
                    c.That(ReferenceEquals(image, ((UInkGroupHistory)page.History[0]).Elements[0]), "placeholder occupies the history slot");
                    if (invalidate == 3)
                    {
                        string invalid = Path.Combine(tmp.Root, "invalid.uink");
                        File.WriteAllBytes(invalid, new byte[] { 0xff });
                        var opening = window.OpenUInkFileAsync(invalid);
                        WaitForUi(opening);
                        c.Equal(Ink_Canvas.Properties.MainWindowStrings.Main_Strokes_UInkInvalid, opening.Result,
                            "invalid UInk open finishes before releasing the original media");
                    }
                    if (invalidate == 1) SetWindowField(window, "_uinkOpenGeneration", 1);
                    if (invalidate == 2) histories[2] = Array.Empty<TimeMachineHistory>();
                    window.ApplyHistoryToCanvas(machine.Undo());
                    c.Equal(0, canvas.Children.Count, "pending placeholder can be undone");
                }
                finally { release.Set(); holding.GetAwaiter().GetResult(); }
                WaitForUi(preparing);
                c.Equal(0, canvas.Children.Count, "completion does not reinsert an undone element");
                c.That(invalidate is 0 or 3 ? image.Source is BitmapSource { IsFrozen: true } : image.Source == null,
                    "only the surviving open generation and slot receive the frozen bitmap");
                window.ApplyHistoryToCanvas(machine.Redo());
                c.That(ReferenceEquals(image, canvas.Children[0]), "redo uses the original element");
            }
        }

        private static string SaveDeferredBoard(string directory)
        {
            string source = Path.Combine(directory, "picture.png");
            using (var stream = File.Create(source)) UInkMediaMapper.EncodePng(Bitmap(), stream);
            string key = UInkExtraArchive.ContentHashPath(source, ".png");
            var p0 = Page(0);
            var p1 = Page(1);
            p1.Media.Add(new UInkMedia { MimeType = "image/png", Path = key, Width = 40, Height = 30,
                Transform = new[] { 1f, 0f, 0f, 1f, 10f, 20f } });
            string path = Path.Combine(directory, "deferred.uink");
            UInkSaveService.SaveFull(UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null,
                new[] { Whiteboard() }, new[] { p0, p1 }, 0), path, new[] { (key, source) });
            return path;
        }

        private static void OverlappingOpensKeepOrReplaceRestoringDocument(UInkChecks c)
        {
            using var tmp = new TempDirectory();
            string original = SaveDeferredBoard(tmp.Root);
            string invalid = Path.Combine(tmp.Root, "invalid.uink");
            File.WriteAllBytes(invalid, new byte[] { 0xff });
            string valid = Path.Combine(tmp.Root, "replacement.uink");
            UInkSaveService.SaveFull(UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), null,
                new[] { Whiteboard() }, new[] { Page(0) }, 0), valid, null);

            var canvas = new InkCanvas();
            var window = HeadlessWindow(canvas, new TimeMachine());
            ConfigureBoard(window, null, null);
            var sessions = new MainWindow.UInkSession[3];
            SetWindowField(window, "_uinkSessions", sessions);
            SetWindowField(window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
            SetWindowField(window, "TextBlockWhiteBoardIndexInfo", new TextBlock());
            foreach (string name in new[] { "BtnWhiteBoardSwitchNext", "BtnWhiteBoardSwitchPrevious", "BtnWhiteBoardDelete" })
                SetWindowField(window, name, new Button());

            var appResources = Application.Current.Resources;
            var oldBrush = appResources["IconForeground"];
            var oldSettings = MainWindow.Settings;
            var oldContext = SynchronizationContext.Current;
            var cacheField = typeof(MainWindow).GetField("_boardResources", Fields);
            try
            {
                appResources["IconForeground"] = Brushes.Black;
                MainWindow.Settings = new Settings();
                MainWindow.Settings.Automation.AutoSavedStrokesLocation = tmp.Root;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(canvas.Dispatcher));
                foreach (bool replace in new[] { false, true })
                {
                    var first = window.OpenUInkFileAsync(original);
                    WaitForUi(first);
                    var session = sessions[(int)UInkWorkspaceType.Whiteboard];
                    var boardSlots = (Array)typeof(MainWindow).GetField("_uinkBoard", Fields).GetValue(window);
                    var secondSlot = boardSlots.GetValue(2);
                    var page = (UInkPageData)secondSlot?.GetType().GetField("Pending", Fields).GetValue(secondSlot);
                    c.That(session != null && window.WhiteboardTotalCount == 2 && page != null, "opened the original two-page document");
                    var cache = (UInkMediaRestoreCache)cacheField.GetValue(window);
                    var generationField = typeof(MainWindow).GetField("_uinkOpenGeneration", Fields);
                    int installedGeneration = (int)generationField.GetValue(window);
                    window.CurrentWhiteboardIndex = 2;
                    Image image;
                    Task restoring;
                    Task<string> superseded = null;
                    // 固定离页资源准备与较早的打开请求，分别控制媒体回调和两个请求的完成顺序。
                    lock (typeof(UInkMediaRestoreCache).GetField("extracted", Fields).GetValue(cache))
                    {
                        restoring = window.InstallUInkPage(page, cache);
                        image = (Image)canvas.Children[0];
                        c.That(!restoring.IsCompleted && image.Source == null, "original image is loading");
                        UInkSaveService.WithTargetLock(original, () =>
                        {
                            superseded = window.OpenUInkFileAsync(original);
                            var latest = window.OpenUInkFileAsync(replace ? valid : invalid);
                            WaitForUi(latest);
                            c.That(!superseded.IsCompleted, "older open still waits for its pair");
                            if (replace)
                                c.That(sessions[(int)UInkWorkspaceType.Whiteboard] != session && window.WhiteboardTotalCount == 1,
                                    "valid winner installed the replacement");
                            else
                                c.Equal(Ink_Canvas.Properties.MainWindowStrings.Main_Strokes_UInkInvalid, latest.Result,
                                    "invalid winner reported rejection");
                            return true;
                        });
                    }
                    WaitForUi(Task.WhenAll(restoring, superseded));
                    c.Equal<string>(null, superseded.Result, "late valid request cannot install");
                    c.Equal(replace, installedGeneration != (int)generationField.GetValue(window),
                        "only an installed replacement invalidates original callbacks");
                    if (replace)
                        c.That(image.Source == null && canvas.Children.Count == 0 && window.WhiteboardTotalCount == 1,
                            "late callbacks and older opens leave the replacement untouched");
                    else
                        c.That(sessions[(int)UInkWorkspaceType.Whiteboard] == session && canvas.Children.Contains(image) &&
                            image.Source is BitmapSource bitmap && Pixels(bitmap).SequenceEqual(Pixels(Bitmap())),
                            "failed open keeps the original document and installs its decoded pixels");
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(oldContext);
                MainWindow.Settings = oldSettings;
                if (oldBrush == null) appResources.Remove("IconForeground");
                else appResources["IconForeground"] = oldBrush;
                ((UInkMediaRestoreCache)cacheField.GetValue(window))?.Dispose();
                // 生产租约随进程退出；这里释放仅属于本用例临时目录的那一个。
                var leases = (Dictionary<string, FileStream>)typeof(MainWindow)
                    .GetField("UInkMediaCacheLeases", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                lock (leases)
                    if (leases.Remove(Path.Combine(tmp.Root, UInkMediaRestoreCache.CacheDirectoryName), out var lease))
                        lease.Dispose();
            }
        }

        private static void LayoutTransformCaptureUsesActualAffineMap(UInkChecks c)
        {
            var canvas = new InkCanvas();
            var image = new Image { Width = 42, Height = 30, Stretch = Stretch.Fill, Source = Bitmap(),
                LayoutTransform = new RotateTransform(90), RenderTransform = new TranslateTransform(4, 9) };
            InkCanvas.SetLeft(image, 11);
            InkCanvas.SetTop(image, 17);
            canvas.Children.Add(image);
            canvas.Measure(new Size(200, 180));
            canvas.Arrange(new Rect(0, 0, 200, 180));
            var page = Page(0);
            MainWindow.CaptureUInkPage(page, null, canvas.Strokes, canvas.Children.Cast<UIElement>());
            var coordinates = new UInkCoordinateMap(1.5, 1.5);
            var captured = page.Elements.Single();
            var mapped = coordinates.MapMediaMatrix(UInkMediaMapper.Capture(captured, coordinates, "image/png").Transform);
            var expected = image.TransformToAncestor(canvas);
            foreach (var point in new[] { new Point(), new Point(42, 0), new Point(0, 30) })
                PointNear(c, expected.Transform(point), mapped.Transform(point), "layout-aware affine map");
            c.That(!captured.LayoutDegraded, "arranged canvas element has a measured mapping");
            canvas.Children.Clear();
            var offscreen = Page(1);
            MainWindow.CaptureUInkPage(offscreen, null, canvas.Strokes, new[] { image });
            c.That(offscreen.Elements.Single().LayoutDegraded, "detached element signals layout degradation");
        }

        private static UInkWorkspace Whiteboard() => new()
        {
            Guid = UInkTestEncoder.WorkspaceGuid, WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 0
        };

        private static UInkPageProjection Project(string path) =>
            UInkIccMapper.BuildPageIndex(UInkReader.Read(path, new UInkReadOptions { MaterializeContent = false }), 1, 1);

        private static TimeMachineHistory[][] ConfigureBoard(MainWindow window, UInkPageProjection projection, UInkMediaRestoreCache cache)
        {
            var histories = new TimeMachineHistory[101][];
            SetWindowField(window, "TimeMachineHistories", histories);
            var board = typeof(MainWindow).GetField("_uinkBoard", Fields);
            board.SetValue(window, Array.CreateInstance(board.FieldType.GetElementType(), histories.Length));
            SetWindowField(window, "_uinkWorkspaceIds", new string[3]);
            SetWindowField(window, "_currentMode", 1);
            SetWindowField(window, "_currentWhiteboardIndex", 1);
            SetWindowField(window, "_whiteboardTotalCount", projection?.Pages.Count ?? 1);
            SetWindowField(window, "savedMultiTouchModeStates", new bool[101]);
            SetWindowField(window, "frozenPages", new bool[101]);
            SetWindowField(window, "GridBackgroundCover", new Grid());
            SetWindowField(window, "_boardResources", cache);
            if (projection != null) window.IndexUInkWhiteboard(projection, projection.Pages.Count, new DpiScale(1, 1));
            return histories;
        }

        private static void SetWindowField(MainWindow window, string name, object value) =>
            typeof(MainWindow).GetField(name, Fields).SetValue(window, value);

        private static void RestoreBoardPage(MainWindow window) =>
            typeof(MainWindow).GetMethod("RestoreStrokes", Fields).Invoke(window, new object[] { false, true });

        private static void MoveBoardPage(MainWindow window, int index)
        {
            typeof(MainWindow).GetMethod("SaveStrokes", Fields).Invoke(window, new object[] { false });
            window.CurrentWhiteboardIndex = index;
            RestoreBoardPage(window);
        }

        private static void WaitForUi(Task task)
        {
            PumpUiUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }

        private static void PumpUiUntil(Func<bool> complete)
        {
            if (complete()) return;
            var watch = Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                if (complete() || watch.Elapsed > TimeSpan.FromSeconds(30)) frame.Continue = false;
            };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            if (!complete()) throw new TimeoutException("Timed out waiting for UInk media on the test dispatcher.");
        }

        private static void WriteTwoPagePdf(string path)
        {
            const string first = "1 0 0 rg\n0 0 75 75 re f\n0 0 1 rg\n75 0 75 75 re f\n";
            const string second = "0 .5 0 rg\n0 0 1800 1800 re f\n1 1 0 rg\n1800 0 1800 1800 re f\n";
            string[] objects =
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 150 75] /Resources << >> /Contents 5 0 R >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 3600 1800] /Resources << >> /Contents 6 0 R >>",
                $"<< /Length {first.Length} >>\nstream\n{first}endstream",
                $"<< /Length {second.Length} >>\nstream\n{second}endstream"
            };
            var source = new StringBuilder("%PDF-1.4\n");
            var offsets = new int[objects.Length];
            for (int i = 0; i < objects.Length; i++)
            {
                offsets[i] = source.Length;
                source.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            int crossReference = source.Length;
            source.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
            foreach (int offset in offsets) source.Append($"{offset:D10} 00000 n \n");
            source.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{crossReference}\n%%EOF\n");
            File.WriteAllText(path, source.ToString(), Encoding.ASCII);
        }

        private static UInkPageInput Page(uint index) => new()
        {
            Canvas = UInkIccMapper.BuildCanvas(UInkTestEncoder.WorkspaceGuid, "", UInkTestEncoder.PageGuid(index), index,
                index + 1, null, null)
        };

        private static MainWindow HeadlessWindow(InkCanvas canvas, TimeMachine history)
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            typeof(MainWindow).GetField("inkCanvas", Fields).SetValue(window, canvas);
            typeof(MainWindow).GetField("timeMachine", Fields).SetValue(window, history);
            typeof(DispatcherObject).GetField("_dispatcher", Fields).SetValue(window, canvas.Dispatcher);
            // 未初始化对象不会运行字段初始化器；补上生产代码中由初始化器保证非空的 PPT 逐页集合。
            foreach (var name in new[] { "_pptPageResources", "_quickPanelOwners", "_memoryStreams" })
            {
                var field = typeof(MainWindow).GetField(name, Fields);
                if (field != null && field.GetValue(window) == null)
                    field.SetValue(window, Activator.CreateInstance(field.FieldType, true));
            }
            return window;
        }

        private static BitmapSource Bitmap() => BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 100, 100, 100, 255,
                1, 2, 3, 128, 7, 8, 9, 255 }, 8);

        private static BitmapImage FileBitmap(string path)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            return bitmap;
        }

        private static byte[] Pixels(BitmapSource source)
        {
            if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = source.PixelWidth * 4;
            var bytes = new byte[source.PixelHeight * stride];
            source.CopyPixels(bytes, stride, 0);
            return bytes;
        }

        private static void PointNear(UInkChecks c, Point expected, Point actual, string label)
        {
            c.Near(expected.X, actual.X, label + " X");
            c.Near(expected.Y, actual.Y, label + " Y");
        }

        private sealed class TempDirectory : IDisposable
        {
            internal readonly string Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "UInkMediaTest_" + Guid.NewGuid().ToString("N"))).FullName;

            public void Dispose() => Directory.Delete(Root, true);
        }
    }
}
