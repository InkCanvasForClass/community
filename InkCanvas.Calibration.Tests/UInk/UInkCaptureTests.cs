using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkCaptureTests
    {
        internal static void Register(UInkSuite suite)
        {
            UInkReplayAndSaveTests.Register(suite);
            suite.Test(nameof(HistoryEditsAreReadOnly), HistoryEditsAreReadOnly);
            suite.Test(nameof(CaptureSaveOpen), CaptureSaveOpen);
            suite.Test(nameof(WhiteboardCapacityFirstPage), WhiteboardCapacityFirstPage);
            suite.Test(nameof(InterleavedInsertionIntervals), InterleavedInsertionIntervals);
        }

        private static Stroke Dot(int x) => new(new StylusPointCollection { new StylusPoint(x, 10) });
        private static StrokeCollection Batch(params Stroke[] strokes) => new(strokes);
        private static UInkPageInput Page(uint index) => new()
        {
            Canvas = UInkIccMapper.BuildCanvas(UInkTestEncoder.WorkspaceGuid, "", UInkTestEncoder.PageGuid(index),
                index, index + 1, null, null)
        };

        private static void HistoryEditsAreReadOnly(UInkChecks c)
        {
            var machine = new TimeMachine();
            var original = Dot(1);
            var shape = Dot(2);
            var remnant = Dot(3);
            var extra = Dot(4);
            var changed = Dot(42).StylusPoints;
            var da = new DrawingAttributes { Width = 8 };
            machine.CommitStrokeUserInputHistory(Batch(original));
            machine.CommitStrokeShapeHistory(Batch(original), Batch(shape, extra));
            machine.CommitStrokeEraseHistory(Batch(shape), Batch(remnant));
            machine.CommitStrokeManipulationHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>
                { [extra] = Tuple.Create(extra.StylusPoints, changed) });
            machine.CommitStrokeDrawingAttributesHistory(new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>
                { [extra] = Tuple.Create(extra.DrawingAttributes, da) });
            machine.CommitStrokeEraseHistory(Batch(extra, remnant));
            machine.Undo();
            var entries = machine.GetAppliedHistorySnapshot();
            var page = Page(0);
            MainWindow.CaptureUInkPage(page, entries, null, null);
            c.That(machine.CanRedo && entries.Length == 5, "capture preserves the redo branch");
            c.Equal(2, page.Strokes.Count, "only surviving shape output and eraser remnant");
            c.Near(42, page.Strokes[0].StylusPoints[0].X, "fold final geometry");
            c.Near(8, page.Strokes[0].DrawingAttributes.Width, "fold final attributes");
            c.Near(4, extra.StylusPoints[0].X, "history source never mutated");
            c.That(!ReferenceEquals(changed, page.Strokes[0].StylusPoints) &&
                !ReferenceEquals(da, page.Strokes[0].DrawingAttributes), "background owns the copies");
            c.That(page.StrokeOwners.SequenceEqual(new[] { 1, 2 }), "shape and eraser own their outputs");
            machine.Redo();
            page = Page(0);
            MainWindow.CaptureUInkPage(page, machine.GetAppliedHistorySnapshot(), null, null);
            c.Equal(0, page.Strokes.Count, "fully erased inactive page stays empty");
        }

        private static void CaptureSaveOpen(UInkChecks c)
        {
            string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
            try
            {
                var hidden = new Image();
                var photo = new Image { Width = 12, Height = 14 };
                string file = Path.Combine(dir, "pixel.png");
                var encoder = new PngBitmapEncoder();
                var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(file)) encoder.Save(stream);
                var loaded = new BitmapImage();
                loaded.BeginInit();
                loaded.UriSource = new Uri(file);
                loaded.CacheOption = BitmapCacheOption.OnLoad;
                loaded.EndInit();
                photo.Source = loaded;

                var pen = Dot(11);
                var machine = new TimeMachine();
                machine.CommitStrokeUserInputHistory(Batch(pen));
                machine.CommitElementInsertHistory(photo);
                machine.CommitElementRemoveHistory(photo);
                machine.CommitElementInsertHistory(hidden);
                machine.CommitElementRemoveHistory(hidden);
                machine.CommitElementInsertHistory(photo);
                var applied = machine.GetAppliedHistorySnapshot();
                var other = Page(0);
                MainWindow.CaptureUInkPage(other, applied, null, null);
                c.Equal(1, other.Elements.Count, "last insertion wins, last removal stays absent");
                c.That(other.Elements[0].Bitmap.IsFrozen && other.Elements[0].Owner == 5, "frozen image and reinsertion owner");
                var live = Page(1);
                MainWindow.CaptureUInkPage(live, applied, new StrokeCollection(), Array.Empty<UIElement>());
                c.Equal(0, live.Elements.Count, "stale slot cannot restore removed current-page children");

                var context = new UInkCaptureContext
                {
                    DpiX = 1, DpiY = 1, Workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid,
                        WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 1 }
                };
                context.Pages.Add(other);
                context.Pages.Add(live);
                string target = Path.Combine(dir, "snapshot.uink");
                context.Save(target, true);
                var read = UInkReader.Read(target, new UInkReadOptions { MaterializeContent = false });
                var reopened = UInkIccMapper.BuildPageIndex(read, 1, 1);
                c.Equal(1, reopened.CurrentPageDisplayIndex, "restored active page");
                c.Equal(0, reopened.Pages[1].FinalStrokes.Count, "empty live page wins over stale history");
                c.That(!reopened.Pages[0].IsMaterialized, "sibling is lazy");
                // 未访问的页也必须能立即另存，且后台导出不能消费 UI 的首次安装。
                string copy = Path.Combine(dir, "copy.uink");
                using (var cache = UInkMediaRestoreCache.Open(target, Path.Combine(dir, "cache")))
                {
                    var deferred = new UInkCaptureContext { Workspace = context.Workspace, DpiX = 1, DpiY = 1, Resources = cache };
                    var pending = Page(0);
                    pending.DecodePending = reopened.Pages[0].Materialize;
                    deferred.Pages.Add(pending);
                    deferred.Pages.Add(live);
                    deferred.Save(copy, true);
                }
                c.That(!reopened.Pages[0].IsMaterialized, "export did not consume deferred install");
                var copied = UInkReader.Read(copy);
                c.Equal(2, copied.Document.Canvases[0].Blocks.Count, "unvisited page copied to another file");
                c.That(copied.Document.Canvases[0].Blocks[0] is UInkMedia, "deferred resource remains first");
                reopened.Pages[0].EnsureMaterialized();
                var items = reopened.Pages[0].Items;
                c.Equal(2, items.Count, "surviving media and ink");
                c.That(items[0].Block is UInkMedia && items[1].Block is UInkInk, "native layer order on wire");
                c.That(items[0].Group != items[1].Group, "independent insertions undo independently");
                using (var archive = new UInkExtraArchive(target + ".extra"))
                    c.Equal(1, archive.EntryCount, "inactive page resource committed");
                string guid = read.Document.Header.Guid;
                context.Save(target, false);
                c.That(UInkReader.Read(target).Document.Header.Guid != guid, "new snapshot identity for each save");
                c.Equal(UInkTestEncoder.PageGuid(0), reopened.Pages[0].Canvas.PageGuid, "retained page identity");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void WhiteboardCapacityFirstPage(UInkChecks c)
        {
            var workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid,
                WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 99 };
            var pages = new List<UInkPageInput>();
            for (uint i = 0; i < 100; i++) pages.Add(Page(i));
            var document = UInkIccMapper.BuildDocument(UInkTestEncoder.HeaderGuid, null, new[] { workspace }, pages, 0);
            using var stream = new MemoryStream();
            UInkWriter.Save(document, stream);
            var read = UInkReader.Read(stream.ToArray(), new UInkReadOptions { MaterializeContent = false });
            var projection = UInkPageProjection.Build(read, 1, 1, null, UInkConversion.BlockToStroke, whiteboardLimit: 99);
            c.Equal(100, projection.Pages.Count, "overflow page retained in index");
            c.Equal(0, projection.CurrentPageDisplayIndex, "overflow selection falls back to first visible page");
            c.That(projection.Pages[0].IsMaterialized && projection.Pages.Skip(1).All(p => !p.IsMaterialized),
                "only installed first page materialized");
        }

        private static void InterleavedInsertionIntervals(UInkChecks c)
        {
            var a = Dot(1); var b = Dot(2); var c1 = Dot(3); var d = Dot(4);
            var laser = Dot(5);
            laser.AddPropertyData(InkFadeManager.LaserRenderModeGuid, true);
            var history = new[] { new UInkGroupHistory(Batch(a, c1), 0) };
            var page = Page(0);
            MainWindow.CaptureUInkPage(page, history, Batch(a, b, laser, c1, d), Array.Empty<UIElement>());
            var doc = UInkIccMapper.BuildDocument(UInkTestEncoder.HeaderGuid, null, null, new[] { page }, 0);
            var blocks = doc.Canvases[0].Blocks;
            c.That(blocks.Select(x => x.UndoId).SequenceEqual(new uint[] { 0, 0, 0, 1 }), "A,B,A joins exactly the overlap");
            c.That(blocks.Select(x => x.ContentId).SequenceEqual(new uint[] { 0, 1, 2, 3 }), "laser consumes no ID");
            c.That(blocks.Cast<UInkInk>().Select(x => x.Points[0].X).SequenceEqual(new float[] { 1, 2, 3, 4 }),
                "merge only changes undo grouping, never drawing order");
        }
    }
}
