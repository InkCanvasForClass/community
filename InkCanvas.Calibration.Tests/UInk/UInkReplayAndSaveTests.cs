using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Controls;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkReplayAndSaveTests
    {
        internal static void Register(UInkSuite suite)
        {
            UInkLegacyReplayTests.Register(suite);
            suite.Test(nameof(OverlappingReplacements), OverlappingReplacements);
            suite.Test(nameof(ReinsertAndIgnoreAbsentEdits), ReinsertAndIgnoreAbsentEdits);
            suite.Test(nameof(RandomHistoriesMatchCanvas), RandomHistoriesMatchCanvas);
            suite.Test(nameof(LegacyExportWithoutVisiting), LegacyExportWithoutVisiting);
            suite.Test(nameof(DrainAndCoalesce), DrainAndCoalesce);
            suite.Test(nameof(OpenedSourceIsPreserved), OpenedSourceIsPreserved);
            suite.Test(nameof(PdfCompletionChecksOwnership), PdfCompletionChecksOwnership);
            suite.Test(nameof(RecognitionInheritsPenKind), RecognitionInheritsPenKind);
        }

        // 与现有手势测试相同，绕过 MainWindow 构造，仅给实际回放方法传入未显示的画布。
        private static MainWindow HeadlessWindow() => (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));

        private static Stroke Dot(int x) => new(new StylusPointCollection { new StylusPoint(x, 10) });
        private static StrokeCollection Batch(params Stroke[] strokes) => new(strokes);

        private static void OverlappingReplacements(UInkChecks c)
        {
            var s = Dot(1);
            var r = Dot(2);
            var t = Dot(3);
            var machine = new TimeMachine();
            machine.CommitStrokeUserInputHistory(Batch(s));
            machine.CommitStrokeEraseHistory(Batch(s, r), Batch(r, t));
            var history = machine.GetAppliedHistorySnapshot();
            var page = new UInkPageInput();
            var canvas = new WpfInkCanvas();
            MainWindow.CaptureUInkPage(page, history, null, null);
            var window = HeadlessWindow();
            foreach (var entry in history) window.ApplyHistoryToCanvas(entry, canvas, true);
            c.That(canvas.Strokes.SequenceEqual(new[] { t }), "S → R → T leaves only T on canvas");
            c.That(page.Strokes.Select(x => x.StylusPoints[0].X).SequenceEqual(new[] { 3d }) &&
                page.StrokeOwners.SequenceEqual(new[] { 1 }), "only T belongs to the eraser group");

            // 撤销识别恰好相反，先删生成内容再恢复源；两个集合中相同的引用必须存活。
            var undoShape = new TimeMachineHistory(Batch(t, r), TimeMachineHistoryType.ShapeRecognition, true, Batch(r, s));
            var undone = history.Concat(new[] { undoShape }).ToArray();
            c.That(new UInkHistorySnapshot(undone).Visible<Stroke>().SequenceEqual(new[] { r, s }),
                "undone recognition restores shared member at its new position");
            window.ApplyHistoryToCanvas(undoShape, canvas, true);
            c.That(canvas.Strokes.SequenceEqual(new[] { r, s }), "undone recognition canvas order");
        }

        private static void ReinsertAndIgnoreAbsentEdits(UInkChecks c)
        {
            var e = new Image();
            var other = new Image();
            var stroke = Dot(4);
            var machine = new TimeMachine();
            machine.CommitElementInsertHistory(e);
            machine.CommitElementRemoveHistory(e);
            machine.CommitElementInsertHistory(other);
            machine.CommitStrokeManipulationHistory(null, null, new() { [other] =
                Tuple.Create<Transform, Transform>(Transform.Identity, new TranslateTransform(7, 8)) });
            machine.CommitStrokeManipulationHistory(new() { [stroke] = Tuple.Create(stroke.StylusPoints, Dot(99).StylusPoints) },
                new() { [stroke] = Tuple.Create(stroke.DrawingAttributes, new DrawingAttributes { Width = 12 }) },
                new() { [e] = Tuple.Create<Transform, Transform>(Transform.Identity, new TranslateTransform(30, 40)) });
            machine.CommitElementInsertHistory(e);
            machine.CommitStrokeUserInputHistory(Batch(stroke));
            var history = machine.GetAppliedHistorySnapshot();
            var page = new UInkPageInput();
            MainWindow.CaptureUInkPage(page, history, null, null);
            c.That(page.Elements.Select(x => x.Owner).SequenceEqual(new[] { 2, 5 }), "last insert moves E to end");
            c.Near(7, page.Elements[0].Transform.OffsetX, "present element uses its recorded transform");
            c.Equal(Matrix.Identity, page.Elements[1].Transform, "absent element ignores transform");
            c.Near(4, page.Strokes[0].StylusPoints[0].X, "absent stroke ignores points");
            c.Near(stroke.DrawingAttributes.Width, page.Strokes[0].DrawingAttributes.Width, "absent stroke ignores DA");
            var canvas = new WpfInkCanvas();
            MainWindow.InstallPageHistory(history, canvas);
            c.That(canvas.Children.Cast<UIElement>().SequenceEqual(new UIElement[] { other, e }),
                "page switch restores same reinserted element at the end");
            c.Equal(Matrix.Identity, e.RenderTransform.Value, "page switch ignores absent transform");
            c.Near(8, other.RenderTransform.Value.OffsetY, "page switch applies present transform");

            var removed = new UInkGroupHistory(Batch(stroke, Dot(99)), 2) { StrokeHasBeenCleared = true };
            removed.Elements[0] = other;
            removed.Elements[1] = new Image();
            var reinsert = new TimeMachineHistory(other, TimeMachineHistoryType.ElementInsert);
            var after = new UInkHistorySnapshot(history.Concat(new TimeMachineHistory[] { removed, reinsert }).ToArray());
            c.That(!after.Visible<Stroke>().Any() && after.Visible<UIElement>().SequenceEqual(new UIElement[] { e, other }),
                "cleared imported group removes present members only, later insert wins");
            c.Equal(history.Length + 1, after.Owner(other), "reinserted media belongs to last insertion");
        }

        private static void RandomHistoriesMatchCanvas(UInkChecks c)
        {
            var random = new Random(110327);
            var window = HeadlessWindow();
            for (int sample = 0; sample < 600; sample++)
            {
                var pool = Enumerable.Range(1, 8).Select(Dot).ToArray();
                var elements = Enumerable.Range(0, 4).Select(_ => new Image()).ToArray();
                var entries = new List<TimeMachineHistory>();
                Stroke Pick() => pool[random.Next(pool.Length)];
                for (int step = 0; step < 30; step++)
                {
                    var a = Pick();
                    var b = Pick();
                    var e = elements[random.Next(elements.Length)];
                    var kind = step < 7 ? step : random.Next(7);
                    var da = Tuple.Create(new DrawingAttributes { Width = 1 + step },
                        new DrawingAttributes { Height = 2 + step, Color = Colors.Red });
                    TimeMachineHistory entry;
                    switch (kind)
                    {
                        case 0:
                            entry = new TimeMachineHistory(Batch(a), TimeMachineHistoryType.UserInput, false);
                            break;
                        case 1:
                        case 2:
                            entry = new TimeMachineHistory(Batch(a), kind == 1 ? TimeMachineHistoryType.ShapeRecognition :
                                TimeMachineHistoryType.Clear, false, Batch(b));
                            break;
                        case 3:
                            var changed = new StylusPointCollection { new StylusPoint(step, sample, 0.3f), new StylusPoint(step + 1, 5) };
                            entry = new TimeMachineHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>
                                { [a] = Tuple.Create(a.StylusPoints, changed) }, TimeMachineHistoryType.Manipulation)
                            {
                                DrawingAttributes = new() { [b] = da },
                                ElementTransforms = new() { [e] = Tuple.Create<Transform, Transform>(
                                    new TranslateTransform(step, 1), new TranslateTransform(1, sample)) }
                            };
                            break;
                        case 4:
                            entry = new TimeMachineHistory(new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>
                                { [a] = da }, TimeMachineHistoryType.DrawingAttributes);
                            break;
                        case 5:
                            entry = new TimeMachineHistory(e, TimeMachineHistoryType.ElementInsert);
                            break;
                        default:
                            var group = new UInkGroupHistory(a == b ? Batch(a) : Batch(a, b), 2);
                            group.Elements[0] = e; // 第二槽模拟缺失资源
                            entry = group;
                            break;
                    }
                    entry.StrokeHasBeenCleared = random.Next(2) == 0;
                    entries.Add(entry);
                }

                var machine = new TimeMachine();
                var all = entries.ToArray();
                machine.ImportTimeMachineHistory(all);
                int tail = 1 + random.Next(6);
                for (int i = 0; i < tail; i++) machine.Undo();
                // 交替覆盖游标前的保存视图，以及包含已翻转尾项的整页回放。
                var history = sample % 2 == 0 ? all : machine.GetAppliedHistorySnapshot();
                var snapshot = new UInkHistorySnapshot(history);
                var copies = new UInkPageInput();
                snapshot.CaptureStrokes(copies, null);
                var children = snapshot.Visible<UIElement>().ToArray();
                var transforms = children.Select(e =>
                    (snapshot.ElementTransforms.GetValueOrDefault(e) ?? e.RenderTransform).Value).ToArray();
                var canvas = new WpfInkCanvas();
                foreach (var entry in history) window.ApplyHistoryToCanvas(entry, canvas, true);
                string label = $"seed 110327, sample {sample}";
                c.That(canvas.Strokes.SequenceEqual(snapshot.Visible<Stroke>()), label + " stroke identity/order");
                c.Equal(canvas.Strokes.Count, copies.Strokes.Count, label + " copied count");
                for (int i = 0; i < canvas.Strokes.Count; i++)
                {
                    c.That(canvas.Strokes[i].StylusPoints.SequenceEqual(copies.Strokes[i].StylusPoints), label + " all points");
                    c.That(canvas.Strokes[i].DrawingAttributes.Equals(copies.Strokes[i].DrawingAttributes), label + " final DA");
                }
                c.That(canvas.Children.Cast<UIElement>().SequenceEqual(children), label + " element identity/order");
                c.That(canvas.Children.Cast<UIElement>().Select(e => e.RenderTransform.Value).SequenceEqual(transforms),
                    label + " final transforms");
                if (c.Failures.Count != 0) return;
            }
        }

        private static byte[] TwoPageBoard()
        {
            using var stream = new MemoryStream();
            var encoder = new UInkTestEncoder(stream);
            encoder.Header(11, 2);
            encoder.HeaderExtension();
            for (uint i = 0; i < 2; i++)
            {
                encoder.Canvas(i, whiteboard: true);
                encoder.Ink(0, 0, 0x112233, new[] { new UInkTestPoint(10 + i, 20, 4) });
            }
            return stream.ToArray();
        }

        private static void LegacyExportWithoutVisiting(UInkChecks c)
        {
            var index = UInkIccMapper.BuildPageIndex(UInkReader.Read(TwoPageBoard(),
                new UInkReadOptions { MaterializeContent = false }), 1, 1);
            var second = index.Pages[1];
            var window = HeadlessWindow();
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var type = typeof(MainWindow);
            var canvas = new Ink_Canvas.Controls.HighlighterInkCanvas();
            var slots = new TimeMachineHistory[101][];
            type.GetField("inkCanvas", fields).SetValue(window, canvas);
            type.GetField("TimeMachineHistories", fields).SetValue(window, slots);
            var board = type.GetField("_uinkBoard", fields);
            board.SetValue(window, Array.CreateInstance(board.FieldType.GetElementType(), slots.Length));
            type.GetField("_uinkWorkspaceIds", fields).SetValue(window, new string[3]);
            type.GetField("_currentMode", fields).SetValue(window, 1);
            type.GetField("_currentWhiteboardIndex", fields).SetValue(window, 1);
            type.GetField("_whiteboardTotalCount", fields).SetValue(window, 2);
            window.IndexUInkWhiteboard(index, 2);
            c.That(!second.IsMaterialized && slots[2].Length == 0, "second page starts with a pending slot");
            c.That(window.HasSavableDocumentContent(), "timed trigger sees unvisited ink with empty live page");
            canvas.Strokes.Add(Dot(42));
            var exported = window.CollectLegacyWhiteboardStrokes();
            c.Near(42, exported[0][0].StylusPoints[0].X, "current page uses live strokes");
            c.Equal(1, exported[1].Count, "legacy exporter keeps unvisited page");
            c.Near(11, exported[1][0].StylusPoints[0].X, "unvisited geometry");
            c.That(!second.IsMaterialized && slots[2].Length == 0, "export leaves installation pending");
            canvas.Strokes.Clear();
            slots[2] = new[] { new TimeMachineHistory(new Image(), TimeMachineHistoryType.ElementInsert) };
            c.That(window.HasSavableDocumentContent(), "timed trigger sees media-only history");
            slots[2] = Array.Empty<TimeMachineHistory>();
            c.That(!window.HasSavableDocumentContent(), "empty document after clearing media");
        }

        private static void DrainAndCoalesce(UInkChecks c)
        {
            var queue = new UInkSaveQueue();
            using var release = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();
            var written = new List<int>();
            var a = new object();
            var b = new object();
            var first = queue.Enqueue(a, "a.uink", false, () =>
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                written.Add(0);
            }, null);
            c.That(started.Wait(TimeSpan.FromSeconds(5)), "worker started without a dispatcher pump");
            int released = 0;
            Task Add(object doc, string path, bool timed, int id) => queue.Enqueue(doc, path, timed,
                () => written.Add(id), () => Interlocked.Increment(ref released));
            var accepted = new[] { first, Add(a, "a.uink", true, 1), Add(b, "a.uink", true, 2),
                Add(a, "b.uink", true, 3), Add(a, "a.uink", false, 4), Add(a, "A.uink", true, 5),
                Add(a, "a.uink", false, 6) };
            var drain = queue.DrainAsync();
            c.That(!drain.IsCompleted && released == 2, "accepted writes pending, only superseded snapshot released");
            release.Set();
            c.That(drain.Wait(TimeSpan.FromSeconds(5)), "drains while caller thread is blocked");
            c.That(accepted.All(t => t.IsCompletedSuccessfully), "all accepted requests resolved");
            c.That(written.SequenceEqual(new[] { 0, 2, 4, 5, 6 }), "FIFO across documents, targets and manual saves");
            c.Equal(6, released, "every queued snapshot released exactly once");
        }

        private static void OpenedSourceIsPreserved(UInkChecks c)
        {
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
            try
            {
                string original = Path.Combine(dir, "fixed.uink");
                var bytes = TwoPageBoard();
                File.WriteAllBytes(original, bytes);
                var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(original), 1, 1);
                var session = new MainWindow.UInkSession(original, projection);
                var ctx = new UInkCaptureContext { Workspace = projection.Workspace, DpiX = 1, DpiY = 1 };
                ctx.Pages.Add(new UInkPageInput { Canvas = projection.Pages[0].Canvas, Strokes = Batch(Dot(88)) });
                var occupied = Path.Combine(dir, "fixed (1).uink.extra");
                File.WriteAllBytes(occupied, bytes);
                string alias = Path.Combine(dir, ".", "FIXED.uink");
                string copy = session.Save(ctx, alias, false);
                c.That(string.Equals(Path.Combine(dir, "fixed (2).uink"), copy, StringComparison.OrdinalIgnoreCase),
                    "external source and occupied companion require a new target");
                projection.ReadResult.Note("whiteboardCapacity");
                c.That(session.Projection.RequiresSaveAs, "session retains late degradation");
                string next = session.Save(ctx, alias, false);
                c.That(string.Equals(Path.Combine(dir, "fixed (3).uink"), next, StringComparison.OrdinalIgnoreCase),
                    "degraded save skips the earlier copy");
                c.That(File.ReadAllBytes(original).SequenceEqual(bytes) && File.ReadAllBytes(occupied).SequenceEqual(bytes),
                    "source bytes and pre-existing companion untouched");
                c.Equal(1, UInkReader.Read(next).Document.Canvases.Count, "new path contains saved snapshot");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void PdfCompletionChecksOwnership(UInkChecks c)
        {
            var window = HeadlessWindow();
            var canvas = new Ink_Canvas.Controls.HighlighterInkCanvas();
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            typeof(MainWindow).GetField("inkCanvas", fields).SetValue(window, canvas);
            typeof(MainWindow).GetField("frozenPages", fields).SetValue(window, new bool[101]);
            // 与文件关联共用真正的单文件入口；新请求读取失败，原文档的 PDF 回调仍能完成。
            try { window.OpenSingleStrokeFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".icstk")); }
            catch (FileNotFoundException) { }
            var stale = new PdfEmbeddedView();
            canvas.Children.Add(stale);
            window.CompleteRestoredPdf(stale, -1);
            c.That(stale.CaptureStrokes == null, "stale generation cannot wire callbacks even on canvas");
            var returning = new PdfEmbeddedView();
            window.CompleteRestoredPdf(returning, 0);
            c.That(returning.CaptureStrokes == null, "detached page cannot bind main canvas");
            canvas.Children.Add(returning);
            returning.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            c.That(returning.CaptureStrokes != null, "same-generation page can finish on return");
        }

        private static void RecognitionInheritsPenKind(UInkChecks c)
        {
            var source = Dot(1);
            source.DrawingAttributes.StylusTip = StylusTip.Rectangle;
            var machine = new TimeMachine();
            var pen = Dot(3);
            MainWindow.CommitDrawnShape(machine, Batch(source, pen));
            c.Equal(1, machine.GetAppliedHistorySnapshot().Length, "one final shape batch");
            c.Equal((int)UInkInkType.Pen, (int)pen.GetPropertyData(UInkConversion.LogicalPenKindGuid), "normal part");
            c.Equal((int)UInkInkType.Highlighter, (int)source.GetPropertyData(UInkConversion.LogicalPenKindGuid),
                "rectangular overdraw highlighter retains creating style");
            var replacement = Dot(2);
            MainWindow.InheritRecognitionPenKind(source, replacement);
            c.Equal((int)UInkInkType.Highlighter, UInkConversion.StrokeToInk(replacement).InkType,
                "non-WPF-highlighter source keeps its logical kind after replacement");
        }
    }
}
