using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkReviewFixTests
    {
        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(UndoThenSaveWhiteboard), UndoThenSaveWhiteboard);
            suite.Test(nameof(Replay5000Groups), Replay5000Groups);
            suite.Test(nameof(ReplayKeepsOrderAndEdits), ReplayKeepsOrderAndEdits);
            suite.Test(nameof(PptBindingWithNoResolver), PptBindingWithNoResolver);
            suite.Test(nameof(HighlighterOpacityOnWire), HighlighterOpacityOnWire);
            suite.Test(nameof(PressureBasisAtWpfLimit), PressureBasisAtWpfLimit);
            suite.Test(nameof(CoordinateRangeDiagnostics), CoordinateRangeDiagnostics);
            suite.Test(nameof(FirstReferencesBeforeReplacement), FirstReferencesBeforeReplacement);
            suite.Test(nameof(PhysicalGroupsSurviveBadFrames), PhysicalGroupsSurviveBadFrames);
        }

        private static void UndoThenSaveWhiteboard(UInkChecks c)
        {
            using var input = new MemoryStream();
            var encoder = new UInkTestEncoder(input);
            encoder.Header(11, 2);
            encoder.HeaderExtension();
            encoder.Canvas(0, whiteboard: true);
            encoder.Ink(0, 0, 0x112233, new[] { new UInkTestPoint(10, 20, 4) });
            encoder.Canvas(1, whiteboard: true);
            encoder.Ink(0, 0, 0x223344, new[] { new UInkTestPoint(30, 40, 5) });

            var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(input.ToArray()), 1, 1);
            c.Equal((int)UInkWorkspaceType.Whiteboard, projection.Workspace.WorkspaceType, "imported whiteboard");
            c.Equal(2, projection.Pages.Count, "two pages imported");
            int current = projection.CurrentPageDisplayIndex;
            var currentPage = projection.Pages[current];
            var pageSlot = currentPage.History;
            var machine = new TimeMachine();
            machine.ImportTimeMachineHistory(pageSlot);
            c.That(ReferenceEquals(pageSlot[0], machine.Undo()), "undo marks the shared page-slot group");
            c.That(pageSlot[0].StrokeHasBeenCleared && machine.CanRedo, "original undo granularity");

            var live = new StrokeCollection();
            MainWindow.InstallReplayedStrokes(pageSlot, live);
            c.Equal(0, live.Count, "rebuilding an undone insert from empty succeeds");
            var pages = new List<UInkPageInput>();
            foreach (var page in projection.Pages)
            {
                page.EnsureMaterialized();
                pages.Add(new UInkPageInput
                {
                    Canvas = page.Canvas,
                    Strokes = MainWindow.SnapshotWhiteboardPageStrokes(page.DisplayIndex + 1, current + 1, live, page.History),
                });
            }
            var saved = UInkIccMapper.BuildDocument(UInkTestEncoder.HeaderGuid, null, new[] { projection.Workspace }, pages, 0);
            var reopened = UInkIccMapper.BuildPageIndex(UInkReader.Read(Write(saved)), 1, 1);
            c.Equal(2, reopened.Pages.Count, "saved whiteboard still has both pages");
            c.Equal(0, reopened.Pages[0].FinalStrokes.Count, "immediate save preserves the undone blank page");
            reopened.Pages[1].EnsureMaterialized();
            c.Equal(1, reopened.Pages[1].FinalStrokes.Count, "other page was replayed for save");
            c.Near(30, reopened.Pages[1].FinalStrokes[0].StylusPoints[0].X, "other page's original stroke");

            machine.Redo();
            c.Equal(0, MainWindow.SnapshotWhiteboardPageStrokes(1, 1, live, pageSlot).Count,
                "nonempty stale slot cannot revive a blank live page");
            var newLive = new StrokeCollection { PointStroke(99) };
            c.Near(99, MainWindow.SnapshotWhiteboardPageStrokes(1, 1, newLive, pageSlot)[0].StylusPoints[0].X,
                "live edits win over a stale slot");
        }

        private static void Replay5000Groups(UInkChecks c)
        {
            const int count = 5000;
            var history = new TimeMachineHistory[count];
            for (int i = 0; i < history.Length; i++)
                history[i] = new UInkGroupHistory(new StrokeCollection { PointStroke(i) }, 0);
            var target = new StrokeCollection();
            int events = 0, added = 0;
            target.StrokesChanged += (_, args) =>
            {
                events++;
                added += args.Added.Count;
            };

            var watch = Stopwatch.StartNew();
            MainWindow.InstallReplayedStrokes(history, target);
            watch.Stop();

            c.That(watch.ElapsedMilliseconds < 1000, $"5,000 groups replayed in {watch.Elapsed.TotalMilliseconds:F1} ms");
            c.Equal(1, events, "single WPF Add event");
            c.Equal(count, added, "entire batch installed");
            c.Equal(count, target.Count, "visible stroke count");
            for (int i = 0; i < target.Count; i++)
                c.That(ReferenceEquals(history[i].CurrentStroke[0], target[i]), $"reference/order at {i}");
        }

        private static void ReplayKeepsOrderAndEdits(UInkChecks c)
        {
            var first = PointStroke(10);
            var second = PointStroke(20);
            var firstSet = new StrokeCollection { first };
            var secondSet = new StrokeCollection { second };
            var survivor = PointStroke(25);
            var changed = new StylusPointCollection { new StylusPoint(30, 40, 0.6f) };
            var attributes = new DrawingAttributes { Width = 8, Height = 8 };
            var history = new TimeMachineHistory[]
            {
                new UInkGroupHistory(firstSet, 0),
                new UInkGroupHistory(secondSet, 0),
                new UInkGroupHistory(new StrokeCollection { survivor }, 0),
                new UInkGroupHistory(secondSet, 0) { StrokeHasBeenCleared = true },
                new TimeMachineHistory(null, TimeMachineHistoryType.Clear, false, firstSet),
                new TimeMachineHistory(firstSet, TimeMachineHistoryType.UserInput, false),
                new TimeMachineHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>
                    { [first] = Tuple.Create(first.StylusPoints, changed) }, TimeMachineHistoryType.Manipulation),
                new TimeMachineHistory(new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>
                    { [first] = Tuple.Create(first.DrawingAttributes, attributes) }, TimeMachineHistoryType.DrawingAttributes),
            };

            var rebuilt = new StrokeCollection();
            MainWindow.InstallReplayedStrokes(history, rebuilt);
            c.That(!rebuilt.Contains(second), "cleared group removes its still-present stroke");
            c.Equal(2, rebuilt.Count, "untouched and reinserted strokes survive");
            c.That(ReferenceEquals(survivor, rebuilt[0]) && ReferenceEquals(first, rebuilt[1]), "reinsertion moves to end");
            c.Near(30, rebuilt[1].StylusPoints[0].X, "manipulation replay");
            c.Near(8, rebuilt[1].DrawingAttributes.Width, "drawing attributes replay");
        }

        private static void PptBindingWithNoResolver(UInkChecks c)
        {
            var workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid, WorkspaceType = (int)UInkWorkspaceType.Presentation };
            var unbound = UInkIccMapper.BuildPptCanvas(workspace.Guid, "", UInkTestEncoder.PageGuid(0), 0, 256);
            var byIndex = UInkIccMapper.BuildPptCanvas(workspace.Guid, "", UInkTestEncoder.PageGuid(1), 1, null);
            var invalidId = UInkIccMapper.BuildPptCanvas(workspace.Guid, "", UInkTestEncoder.PageGuid(2), 2, 0);
            var doc = UInkIccMapper.BuildDocument(UInkTestEncoder.HeaderGuid, null, new[] { workspace }, new[]
            {
                new UInkPageInput { Canvas = unbound, Strokes = new StrokeCollection { PointStroke(10) } },
                new UInkPageInput { Canvas = byIndex, Strokes = new StrokeCollection { PointStroke(20) } },
                new UInkPageInput { Canvas = invalidId, Strokes = new StrokeCollection { PointStroke(30) } },
            }, 0);
            var read = UInkReader.Read(Write(doc));
            c.Equal<int?>(1, read.Document.Canvases[1].Canvas.Binding, "CANVAS-13 explicit page-index binding on wire");
            c.Equal<int?>(1, read.Document.Canvases[2].Canvas.Binding, "invalid SlideID falls back to page index");
            c.Equal<int?>(null, read.Document.Canvases[2].Canvas.SlideId, "invalid SlideID omitted");
            var pages = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages;
            c.That(pages[0].IsUnbound && pages[0].SlideIndex == null, "SlideID page has no fallback attachment");
            c.Equal<int?>(256, pages[0].SlideId, "original SlideID preserved");
            c.Equal<int?>(2, pages[1].SlideIndex, "explicit page-index binding restored");
            c.Equal<int?>(3, pages[2].SlideIndex, "other explicit page-index binding restored");
            var targets = MainWindow.SelectPptRestorePages(pages, 3, out int keptUnbound);
            c.Equal(1, keptUnbound, "PPT notification unbound count");
            c.Equal(2, targets.Count, "PPT notification restore target count");
            c.That(ReferenceEquals(pages[1], targets[0]) && ReferenceEquals(pages[2], targets[1]),
                "production restore targets exclude the unresolved SlideID");
            targets = MainWindow.SelectPptRestorePages(pages, 2, out keptUnbound);
            c.Equal(2, keptUnbound, "out-of-range index also has no restore target");
            c.Equal(1, targets.Count, "only existing slides can be restored");
        }

        private static void HighlighterOpacityOnWire(UInkChecks c)
        {
            var legacy = PointStroke(10);
            legacy.DrawingAttributes.Color = Colors.Gold;
            legacy.DrawingAttributes.IsHighlighter = true;
            var (_, bytes) = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { legacy }, 1);
            c.Near(0.5, UInkWireInspection.Read(bytes, c).Find(b => b.Type == 3).Opacity, "opaque legacy DA exports 0.5", 1e-7);

            var canvas = UInkIccMapper.BuildCanvas("", "", UInkTestEncoder.PageGuid(0), 0, 1, null, null);
            var record = new UInkCanvasRecord { Canvas = canvas };
            record.Blocks.Add(new UInkInk
            {
                InkType = (int)UInkInkType.Highlighter, Opacity = 0.25f,
                Color = new UInkColor { Fallback = 0xffdd00 }, Points = new[] { new UInkPoint(5, 6, 8) }
            });
            var foreign = new UInkDocument
                { Header = new UInkHeader { Guid = UInkTestEncoder.HeaderGuid }, Canvases = new() { record } };
            var strokes = UInkIccMapper.BuildPageIndex(UInkReader.Read(Write(foreign)), 1, 1).Pages[0].FinalStrokes;
            c.That(strokes[0].DrawingAttributes.IsHighlighter, "import uses existing WPF highlighter rendering");
            c.Equal((byte)64, strokes[0].DrawingAttributes.Color.A, "DA alpha remains quantized");
            var (_, resaved) = UInkTestApi.SaveStrokesAndReload(strokes.Clone(), 1);
            c.Near(0.25, UInkWireInspection.Read(resaved, c).Find(b => b.Type == 3).Opacity,
                "imported opacity survives cloning and re-save", 1e-7);
        }

        private static void PressureBasisAtWpfLimit(UInkChecks c)
        {
            const float aspect = 4e-6f;
            var narrow = new UInkInk
            {
                InkType = (int)UInkInkType.Pen, Points = new[] { new UInkPoint(10, 10, 2.5f), new UInkPoint(5, 0, 10) },
                Nib = new UInkNib { Shape = 1, Aspect = aspect }
            };
            var notes = new List<string>();
            var stroke = UInkConversion.InkToStroke(narrow, note: notes.Add);
            c.That(notes.Count == 0, "legal common DA basis needs no approximation");
            var da = stroke.DrawingAttributes;
            c.Near(aspect, da.Width / da.Height, "aspect retained at DA minimum width", 1e-11);
            for (int i = 0; i < stroke.StylusPoints.Count; i++)
                c.Near(narrow.Points[i].Width, da.Height * (0.25 + 1.5 * stroke.StylusPoints[i].PressureFactor),
                    $"pressure-expressed height {i}", 1e-5);

            var extreme = new Stroke(new StylusPointCollection { new StylusPoint(10, 20, 0), new StylusPoint(25, 35, 1) },
                new DrawingAttributes { Width = 7.3, Height = 7.3 });
            var (_, bytes) = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { extreme }, 1.5);
            var read = UInkReader.Read(bytes);
            var widths = ((UInkInk)read.Document.Canvases[0].Blocks[0]).Points;
            c.That((double)widths[1].Width / widths[0].Width > 7, "fixture exercises float32 rounding at 7:1");
            var projected = UInkIccMapper.BuildPageIndex(read, 1.5, 1.5).Pages[0].FinalStrokes[0];
            c.Near(0, projected.StylusPoints[0].PressureFactor, "minimum pressure retained");
            c.Near(1, projected.StylusPoints[1].PressureFactor, "maximum pressure retained");
            c.That(!read.DiagnosticCounts.ContainsKey("widthRangeApprox") && !read.RequiresSaveAs,
                "float32 round-trip is lossless for Save As policy");
        }

        private static void CoordinateRangeDiagnostics(UInkChecks c)
        {
            using var stream = new MemoryStream();
            var encoder = new UInkTestEncoder(stream);
            encoder.Header(11, 1);
            encoder.Canvas(0);
            long inkOffset = stream.Position;
            encoder.Ink(0, 0, 0x123456, new[] { new UInkTestPoint(80000000, 0, 4), new UInkTestPoint(100000000, 0, 4) });
            long shapeOffset = stream.Position;
            encoder.Shape(1, 1, 0x234567, endX: -100000000);
            encoder.Ink(2, 2, 0x345678, new[] { new UInkTestPoint(15, 25, 4) });

            var read = UInkReader.Read(stream.ToArray(), new UInkReadOptions { MaterializeContent = false });
            var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages[0];
            c.Equal(1, page.FinalStrokes.Count, "out-of-range Ink and Shape skipped; subsequent Ink survives");
            c.Near(15, page.FinalStrokes[0].StylusPoints[0].X, "surviving coordinate");
            c.That(read.Diagnostics.Contains($"coordinateRange @ {inkOffset}"), "located Ink rejection");
            c.That(read.Diagnostics.Contains($"coordinateRange @ {shapeOffset}"), "located Shape rejection");
            c.That(read.RequiresSaveAs, "coordinate loss requires Save As");
        }

        private static void FirstReferencesBeforeReplacement(UInkChecks c)
        {
            var a = UInkTestEncoder.PageGuid(80);
            var b = UInkTestEncoder.PageGuid(81);
            var knownDevice = UInkTestEncoder.PageGuid(90);
            var point = new[] { new UInkTestPoint(10, 20, 5) };
            using var workspaceStream = new MemoryStream();
            var encoder = new UInkTestEncoder(workspaceStream);
            encoder.Header(11, 2);
            encoder.HeaderExtension(knownDevice);
            encoder.Canvas(0, workspaceGuid: a, deviceGuid: knownDevice);
            encoder.Ink(0, 0, 0, point);
            encoder.Canvas(1, workspaceGuid: b, deviceGuid: knownDevice);
            encoder.Canvas(0, workspaceGuid: a, deviceGuid: knownDevice);
            var read = UInkReader.Read(workspaceStream.ToArray());
            c.Equal(2, read.FirstWorkspaceReference[a], "temporary A first appears at physical object 2");
            var projection = UInkIccMapper.BuildPageIndex(read, 1, 1);
            c.Equal(a, projection.Workspace.Guid, "temporary A precedes B despite later replacement");
            c.Equal(b, projection.UndisplayedWorkspaces[1].Guid, "undisplayed B follows the registered workspace");
            c.Equal(0, projection.Pages[0].FinalStrokes.Count, "previous A version was replaced");

            using var deviceStream = new MemoryStream();
            encoder = new UInkTestEncoder(deviceStream);
            encoder.Header(11, 1);
            encoder.HeaderExtension(knownDevice);
            encoder.Canvas(0, whiteboard: true, deviceGuid: a);
            encoder.Ink(0, 0, 0, point);
            encoder.Canvas(0, whiteboard: true, deviceGuid: b);
            encoder.Ink(0, 0, 0, point);
            encoder.Canvas(0, whiteboard: true, deviceGuid: a);
            read = UInkReader.Read(deviceStream.ToArray());
            c.Equal(2, read.FirstDeviceReference[a], "temporary device A first reference retained");
            projection = UInkIccMapper.BuildPageIndex(read, 1, 1);
            c.Equal(a, projection.Pages[0].Canvas.DeviceGuid, "FILE-9 chooses first originally referenced device");
            c.Equal(0, projection.Pages[0].FinalStrokes.Count, "only replacement version of first device shown");
        }

        private static void PhysicalGroupsSurviveBadFrames(UInkChecks c)
        {
            var point = new[] { new UInkTestPoint(10, 20, 4) };
            void Check(Action<UInkTestEncoder> badFrame, int lastOrdinal, int groups, string label)
            {
                using var stream = new MemoryStream();
                var encoder = new UInkTestEncoder(stream);
                encoder.Header(11, 1);
                encoder.Canvas(0);
                encoder.Ink(0, 7, 0, point);
                badFrame(encoder);
                encoder.Ink(2, 7, 0, point);
                var read = UInkReader.Read(stream.ToArray());
                var record = read.Document.Canvases[0];
                c.Equal(2, record.Blocks.Count, label + " valid blocks");
                c.Equal<int?>(0, ((UInkContentBlock)record.Blocks[0]).PhysicalUndoGroupOrdinal, label + " first ordinal");
                c.Equal<int?>(lastOrdinal, ((UInkContentBlock)record.Blocks[1]).PhysicalUndoGroupOrdinal, label + " last ordinal");
                var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages[0];
                c.Equal(2, page.FinalStrokes.Count, label + " visible strokes");
                c.Equal(groups, page.History.Length, label + " undo groups");
            }

            Check(e => e.Ink(1, 8, 0, point, UInkTestInkFault.InvalidWidth), 2, 2, "readable different undoId");
            Check(e => e.InkWithUnreadableField(1, unreadableType: false), 2, 2, "unreadable undoId");
            Check(e => e.InkWithUnreadableField(1, unreadableType: true), 2, 2, "type rejected during framing");
            Check(e => e.Clear(1, 8), 2, 2, "invalid Clear stays a boundary");
            Check(e => e.Ink(1, 7, 0, point, UInkTestInkFault.InvalidWidth), 0, 1, "readable same undoId");
        }

        private static Stroke PointStroke(int x) =>
            new(new StylusPointCollection { new StylusPoint(x, 20, 0.5f) });

        private static byte[] Write(UInkDocument document)
        {
            using var stream = new MemoryStream();
            UInkWriter.Save(document, stream);
            return stream.ToArray();
        }
    }
}
