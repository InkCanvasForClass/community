using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace InkCanvas.Calibration.Tests.UInk
{
    using InkCanvas = System.Windows.Controls.InkCanvas;

    internal static class UInkLegacyReplayTests
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(RandomStrokeHistoriesMatchOriginal), RandomStrokeHistoriesMatchOriginal);
            suite.Test(nameof(ElementSequencesMatchOriginal), ElementSequencesMatchOriginal);
            suite.Test(nameof(NonMainElementLayoutIsRestored), NonMainElementLayoutIsRestored);
            suite.Test(nameof(UndoAndRedoResetCommitReason), UndoAndRedoResetCommitReason);
            suite.Test(nameof(PluginConversionReplaysStrokesAndState), PluginConversionReplaysStrokesAndState);
            suite.Test(nameof(EditableSceneReplayKeepsErasedGroupRemoved), EditableSceneReplayKeepsErasedGroupRemoved);
            suite.Test(nameof(AutomationExportsLiveVisitedAndUnvisitedPages), AutomationExportsLiveVisitedAndUnvisitedPages);
        }

        private static MainWindow HeadlessWindow(HighlighterInkCanvas canvas)
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            typeof(MainWindow).GetField("inkCanvas", Fields).SetValue(window, canvas);
            return window;
        }

        private static StrokeCollection Batch(params Stroke[] strokes) => new(strokes);

        private static void RandomStrokeHistoriesMatchOriginal(UInkChecks checks)
        {
            const int seed = 112711;
            var seeds = new Random(seed);
            var actual = new HighlighterInkCanvas();
            var expected = new InkCanvas();
            var window = HeadlessWindow(actual);
            for (int sample = 0; sample < 1024; sample++)
            {
                expected.Strokes.Clear();
                actual.Strokes.Clear();
                int historySeed = seeds.Next();
                // 每侧单独重建笔画和历史，避免共享可变的点集或 DA 掩盖回放偏差。
                var (expectedPool, expectedHistory) = MakeStrokeHistory(historySeed);
                var (actualPool, actualHistory) = MakeStrokeHistory(historySeed);
                var identities = new Dictionary<Stroke, Stroke>(ReferenceEqualityComparer.Instance);
                for (int i = 0; i < expectedPool.Length; i++) identities.Add(expectedPool[i], actualPool[i]);
                var expectedMachine = new TimeMachine();
                var actualMachine = new TimeMachine();
                expectedMachine.ImportTimeMachineHistory(expectedHistory);
                actualMachine.ImportTimeMachineHistory(actualHistory);
                string context = $"seed {seed}, sample {sample}, history seed {historySeed}";
                for (int i = 0; i < expectedHistory.Length; i++)
                {
                    if (!ReplayAndCompare(expectedHistory[i], actualHistory[i], $"forward {i}")) return;
                }

                // 强制撤销尾部的识别，再随机沿真实游标前后移动。
                if (!ReplayAndCompare(expectedMachine.Undo(), actualMachine.Undo(), "first undo")) return;
                if (!ReplayAndCompare(expectedMachine.Redo(), actualMachine.Redo(), "first redo")) return;
                var toggles = new Random(historySeed);
                for (int i = 0; i < 30; i++)
                {
                    bool undo = !expectedMachine.CanRedo || (expectedMachine.CanUndo && toggles.Next(2) == 0);
                    if (undo)
                    {
                        if (!ReplayAndCompare(expectedMachine.Undo(), actualMachine.Undo(), $"undo {i}")) return;
                    }
                    else if (!ReplayAndCompare(expectedMachine.Redo(), actualMachine.Redo(), $"redo {i}")) return;
                }

                bool ReplayAndCompare(TimeMachineHistory oldEntry, TimeMachineHistory newEntry, string step)
                {
                    LegacyApplyHistoryToCanvas(oldEntry, expected);
                    window.ApplyHistoryToCanvas(newEntry);
                    string label = $"{context}, {step}, {oldEntry.CommitType}, cleared={oldEntry.StrokeHasBeenCleared}";
                    checks.Equal(expected.Strokes.Count, actual.Strokes.Count, label + " count");
                    if (checks.Failures.Count != 0) return false;
                    for (int i = 0; i < expected.Strokes.Count; i++)
                    {
                        var oldStroke = expected.Strokes[i];
                        var newStroke = actual.Strokes[i];
                        checks.That(ReferenceEquals(identities[oldStroke], newStroke), $"{label}, stroke {i} identity/order");
                        checks.That(oldStroke.StylusPoints.SequenceEqual(newStroke.StylusPoints), $"{label}, stroke {i} points");
                        checks.That(oldStroke.DrawingAttributes.Equals(newStroke.DrawingAttributes), $"{label}, stroke {i} DA");
                        if (checks.Failures.Count != 0) return false;
                    }
                    return true;
                }
            }
        }

        private static (Stroke[] Strokes, TimeMachineHistory[] History) MakeStrokeHistory(int seed)
        {
            var random = new Random(seed);
            var strokes = new Stroke[8];
            for (int i = 0; i < strokes.Length; i++)
                strokes[i] = new Stroke(Points(random), Attributes(random));

            // 中间残段同时在擦除的两边。带重叠的尾部识别会显式走一遍 Undo 和 Redo。
            var history = new TimeMachineHistory[18];
            history[0] = new TimeMachineHistory(Batch(strokes[0], strokes[1], strokes[2]),
                TimeMachineHistoryType.UserInput, false);
            history[1] = StrokeEdit(random, strokes[0], strokes[1], manipulation: true);
            history[2] = StrokeEdit(random, strokes[2], strokes[0], manipulation: false);
            history[3] = new TimeMachineHistory(Batch(strokes[3], strokes[4]), TimeMachineHistoryType.Clear,
                false, Batch(strokes[2], strokes[3]));
            history[4] = new TimeMachineHistory(Batch(strokes[4], strokes[5]), TimeMachineHistoryType.Clear,
                true, Batch(strokes[5], strokes[6]));
            for (int i = 5; i < history.Length - 1; i++)
            {
                int index = random.Next(strokes.Length);
                var first = strokes[index];
                var second = strokes[(index + random.Next(1, strokes.Length)) % strokes.Length];
                var third = strokes[(index + 1) % strokes.Length];
                bool cleared = random.Next(2) == 0;
                history[i] = random.Next(5) switch
                {
                    0 => new TimeMachineHistory(Batch(first, second), TimeMachineHistoryType.UserInput, cleared),
                    1 => new TimeMachineHistory(Batch(first), TimeMachineHistoryType.ShapeRecognition, cleared, Batch(second)),
                    2 => new TimeMachineHistory(Batch(first, third), TimeMachineHistoryType.Clear, cleared, Batch(second)),
                    3 => StrokeEdit(random, first, second, manipulation: true),
                    _ => StrokeEdit(random, first, second, manipulation: false)
                };
                history[i].StrokeHasBeenCleared = cleared;
            }
            history[^1] = new TimeMachineHistory(Batch(strokes[6], strokes[5]), TimeMachineHistoryType.ShapeRecognition,
                false, Batch(strokes[5], strokes[7]));
            return (strokes, history);
        }

        private static TimeMachineHistory StrokeEdit(Random random, Stroke first, Stroke second, bool manipulation)
        {
            var attributes = new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>
            {
                [first] = Tuple.Create(Attributes(random), Attributes(random)),
                [second] = Tuple.Create(Attributes(random), Attributes(random))
            };
            if (!manipulation) return new TimeMachineHistory(attributes, TimeMachineHistoryType.DrawingAttributes);
            return new TimeMachineHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>
            {
                [first] = Tuple.Create(Points(random), Points(random)),
                [second] = Tuple.Create(Points(random), Points(random))
            }, TimeMachineHistoryType.Manipulation) { DrawingAttributes = attributes };
        }

        private static StylusPointCollection Points(Random random)
        {
            int count = random.Next(1, 5);
            var points = new StylusPointCollection(count);
            for (int i = 0; i < count; i++)
                points.Add(new StylusPoint(random.Next(100), random.Next(100), random.Next(1, 100) / 100f));
            return points;
        }

        private static DrawingAttributes Attributes(Random random) => new()
        {
            Color = Color.FromRgb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)),
            Width = random.Next(2, 16),
            Height = random.Next(2, 16),
            FitToCurve = random.Next(2) == 0,
            IgnorePressure = random.Next(2) == 0,
            IsHighlighter = random.Next(2) == 0,
            StylusTip = random.Next(2) == 0 ? StylusTip.Ellipse : StylusTip.Rectangle,
            StylusTipTransform = random.Next(2) == 0 ? Matrix.Identity : new Matrix(1.2, 0, 0, 1.4, 0, 0)
        };

        private static void ElementSequencesMatchOriginal(UInkChecks checks)
        {
            var expected = new InkCanvas();
            var actual = new HighlighterInkCanvas();
            var window = HeadlessWindow(actual);
            // 只覆盖旧元素语义与现实现重叠的部分，R3 的时间顺序另有重插测试。
            for (int removed = 0; removed < 2; removed++)
            {
                expected.Children.Clear();
                actual.Children.Clear();
                var oldElements = new[] { new Image(), new Image(), new Image() };
                var newElements = new[] { new Image(), new Image(), new Image() };
                var oldHistory = ElementHistory(oldElements, removed);
                var newHistory = ElementHistory(newElements, removed);
                for (int i = 0; i < oldHistory.Length; i++)
                {
                    LegacyApplyHistoryToCanvas(oldHistory[i], expected);
                    window.ApplyHistoryToCanvas(newHistory[i]);
                    string label = $"removed {removed}, element step {i}";
                    checks.Equal(expected.Children.Count, actual.Children.Count, label + " count");
                    if (checks.Failures.Count != 0) return;
                    for (int j = 0; j < expected.Children.Count; j++)
                    {
                        int identity = Array.IndexOf(oldElements, (Image)expected.Children[j]);
                        checks.That(ReferenceEquals(newElements[identity], actual.Children[j]), label + " identity/order");
                    }
                    for (int j = 0; j < oldElements.Length; j++)
                        checks.Equal(oldElements[j].RenderTransform.Value, newElements[j].RenderTransform.Value, label + " transform");
                }
            }
        }

        private static TimeMachineHistory[] ElementHistory(Image[] elements, int removed) => new[]
        {
            new TimeMachineHistory(elements[0], TimeMachineHistoryType.ElementInsert),
            new TimeMachineHistory(elements[1], TimeMachineHistoryType.ElementInsert),
            new TimeMachineHistory(elements[removed], TimeMachineHistoryType.ElementInsert) { StrokeHasBeenCleared = true },
            new TimeMachineHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>(),
                TimeMachineHistoryType.Manipulation)
            {
                ElementTransforms = new()
                {
                    [elements[removed]] = Tuple.Create<Transform, Transform>(Transform.Identity, new TranslateTransform(7, 11)),
                    [elements[1 - removed]] = Tuple.Create<Transform, Transform>(Transform.Identity, new TranslateTransform(3, 5))
                }
            },
            new TimeMachineHistory(elements[2], TimeMachineHistoryType.ElementInsert)
        };

        private static void NonMainElementLayoutIsRestored(UInkChecks checks)
        {
            var main = new HighlighterInkCanvas { Width = 200, Height = 100 };
            main.Measure(new Size(200, 100));
            main.Arrange(new Rect(0, 0, 200, 100));
            var target = new InkCanvas();
            var window = HeadlessWindow(main);
            // 无窗口构造跳过了 DispatcherObject 的初始化，补上 STA 调度器以运行 Loaded 回调。
            typeof(DispatcherObject).GetField("_dispatcher", Fields).SetValue(window, target.Dispatcher);
            var image = new Image { Width = 280, Height = 50 };
            var machine = new TimeMachine();
            machine.CommitElementRemoveHistory(image);
            window.ApplyHistoryToCanvas(machine.Undo(), target, includeElements: true);
            checks.That(target.Children.Contains(image), "unmeasured image is inserted");
            checks.That(double.IsNaN(InkCanvas.GetLeft(image)) && double.IsNaN(InkCanvas.GetTop(image)),
                "unmeasured image keeps its position until Loaded");

            // 用有实际尺寸的元素触发原 CenterAndScaleElement 分支，按主画布的 70% 上限计算居中。
            target.Measure(new Size(360, 240));
            target.Arrange(new Rect(0, 0, 360, 240));
            // 无 Source 的 Image 测量为 0，会走等待 Loaded 的分支；给出 280×50 的位图才能得到有效尺寸。
            var measured = new Image { Width = 280, Height = 50, Source = System.Windows.Media.Imaging.BitmapSource.Create(
                280, 50, 96, 96, PixelFormats.Bgra32, null, new byte[280 * 50 * 4], 280 * 4) };
            measured.Measure(new Size(280, 50));
            measured.Arrange(new Rect(0, 0, 280, 50));
            window.ApplyHistoryToCanvas(new TimeMachineHistory(measured, TimeMachineHistoryType.ElementInsert),
                target, includeElements: true);
            checks.Near(140, measured.Width, "legacy centering caps width at 70% of the main canvas");
            checks.Near(25, measured.Height, "legacy centering preserves aspect");
            checks.Near(30, InkCanvas.GetLeft(measured), "legacy computed left");
            checks.Near(37.5, InkCanvas.GetTop(measured), "legacy computed top");

            var control = new Border();
            InkCanvas.SetLeft(control, 15);
            InkCanvas.SetTop(control, 25);
            var controlInsertion = new TimeMachineHistory(control, TimeMachineHistoryType.ElementInsert);
            window.ApplyHistoryToCanvas(controlInsertion, target, includeElements: true);
            checks.That(control.RenderTransform is TransformGroup, "positioned generic element gets a transform group");
            checks.Near(15, InkCanvas.GetLeft(control), "existing left is preserved");
            checks.Near(25, InkCanvas.GetTop(control), "existing top is preserved");
        }

        private static void UndoAndRedoResetCommitReason(UInkChecks checks)
        {
            var canvas = new HighlighterInkCanvas();
            var window = HeadlessWindow(canvas);
            var reason = typeof(MainWindow).GetField("_currentCommitType", Fields);
            var shapeDrawing = Enum.Parse(reason.FieldType, "ShapeDrawing");
            var userInput = Enum.Parse(reason.FieldType, "UserInput");
            var machine = new TimeMachine();
            canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(1, 2) }));
            machine.CommitStrokeUserInputHistory(Batch(canvas.Strokes[0]));
            reason.SetValue(window, shapeDrawing);
            window.ApplyHistoryToCanvas(machine.Undo());
            checks.Equal(userInput, reason.GetValue(window), "undo resets commit reason");
            reason.SetValue(window, shapeDrawing);
            window.ApplyHistoryToCanvas(machine.Redo());
            checks.Equal(userInput, reason.GetValue(window), "redo resets commit reason");
        }

        private static void PluginConversionReplaysStrokesAndState(UInkChecks checks)
        {
            const string pluginId = "conversion-test";
            var canvas = new HighlighterInkCanvas();
            var window = HeadlessWindow(canvas);
            var states = new List<string>();
            typeof(MainWindow).GetField("_pluginWhiteboardStateStore", Fields).SetValue(window,
                new Ink_Canvas.Plugins.PluginWhiteboardStateStore());
            typeof(MainWindow).GetField("_pluginUndoStateHandlers", Fields).SetValue(window,
                new Dictionary<string, Action<string>> { [pluginId] = states.Add });
            var consumed = new Stroke(new StylusPointCollection { new StylusPoint(1, 2) });
            var retained = new Stroke(new StylusPointCollection { new StylusPoint(3, 4) });
            var machine = new TimeMachine();
            machine.CommitStrokeUserInputHistory(Batch(consumed, retained));
            machine.CommitPluginStateHistory(pluginId, "empty", "before");
            machine.CommitPluginInkConversionHistory(pluginId, "before", "converted", Batch(consumed));
            var history = machine.ExportTimeMachineHistory();

            var visible = new UInkHistorySnapshot(history).Visible<Stroke>().ToArray();
            checks.That(visible.SequenceEqual(new[] { retained }), "saved ink excludes consumed strokes");
            var flattened = (TimeMachineHistory[])typeof(MainWindow).GetMethod("FlattenPageHistory", Fields)
                .Invoke(window, new object[] { history });
            checks.Equal("converted", flattened.Last().PluginStateAfter, "flattening keeps the active plugin state");
            checks.Equal(0, states.Count, "flattening does not call the live plugin");

            typeof(MainWindow).GetMethod("RestorePageHistory", Fields).Invoke(window, new object[] { history });
            checks.That(canvas.Strokes.SequenceEqual(new[] { retained }), "page restore excludes consumed strokes");
            checks.That(states.SequenceEqual(new[] { "before", "converted" }), "page restore replays plugin state");
            window.ApplyHistoryToCanvas(machine.Undo());
            checks.That(canvas.Strokes.Contains(consumed), "undo restores the original stroke");
            checks.Equal("before", states.Last(), "undo restores pre-conversion plugin state");
            window.ApplyHistoryToCanvas(machine.Redo());
            checks.That(canvas.Strokes.SequenceEqual(new[] { retained }), "redo consumes the source stroke again");
            checks.Equal("converted", states.Last(), "redo restores converted plugin state");
        }

        private static void EditableSceneReplayKeepsErasedGroupRemoved(UInkChecks checks)
        {
            var canvas = new HighlighterInkCanvas();
            var window = HeadlessWindow(canvas);
            var group = new Border();
            var history = new[]
            {
                new TimeMachineHistory(group, TimeMachineHistoryType.ElementInsert),
                new TimeMachineHistory(group, "{\"elements\":[{}]}", "{\"elements\":[]}")
            };

            var elements = (List<UIElement>)typeof(MainWindow).GetMethod("RestorePageHistory", Fields)
                .Invoke(window, new object[] { history });
            checks.Equal(0, canvas.Children.Count, "an empty edited scene stays removed after restoring the page");
            checks.Equal(0, elements.Count, "removed groups are not passed to layout restoration");
        }

        private static void AutomationExportsLiveVisitedAndUnvisitedPages(UInkChecks checks)
        {
            using var bytes = new MemoryStream();
            var encoder = new UInkTestEncoder(bytes);
            encoder.Header(11, 3);
            encoder.HeaderExtension();
            for (uint i = 0; i < 3; i++)
            {
                encoder.Canvas(i, whiteboard: true);
                encoder.Ink(0, 0, 0x112233, new[] { new UInkTestPoint(10 + i, 20, 4) });
            }
            var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(bytes.ToArray(),
                new UInkReadOptions { MaterializeContent = false }), 1, 1);
            var pending = projection.Pages[2];
            var canvas = new HighlighterInkCanvas();
            var window = HeadlessWindow(canvas);
            var histories = new TimeMachineHistory[101][];
            var type = typeof(MainWindow);
            type.GetField("TimeMachineHistories", Fields).SetValue(window, histories);
            var board = type.GetField("_uinkBoard", Fields);
            board.SetValue(window, Array.CreateInstance(board.FieldType.GetElementType(), histories.Length));
            type.GetField("_uinkWorkspaceIds", Fields).SetValue(window, new string[3]);
            type.GetField("_currentMode", Fields).SetValue(window, 1);
            type.GetField("_currentWhiteboardIndex", Fields).SetValue(window, 1);
            type.GetField("_whiteboardTotalCount", Fields).SetValue(window, 3);
            window.IndexUInkWhiteboard(projection, 3);
            histories[1] = PageHistory(10);
            histories[2] = PageHistory(24);
            canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(42, 20) }));
            var pendingHistory = histories[3];
            checks.That(!pending.IsMaterialized && pendingHistory.Length == 0, "page 3 starts unvisited");

            // 使用实际 ICSTK 导出入口并读回文件，旧循环会漏掉第 3 页。
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                window.SaveStrokesForAutomation(directory, saveAsXml: false);
                var expectedX = new[] { 42d, 24d, 12d };
                for (int i = 0; i < expectedX.Length; i++)
                {
                    var paths = Directory.GetFiles(directory, $"*_Page-{i + 1}.icstk");
                    checks.Equal(1, paths.Length, $"automation ICSTK page {i + 1}");
                    if (paths.Length != 1) continue;
                    using var stream = File.OpenRead(paths[0]);
                    var saved = new StrokeCollection(stream);
                    checks.Equal(1, saved.Count, $"automation page {i + 1} stroke count");
                    // WPF ISF 使用 HIMETRIC 量化，坐标误差最多约半个单位（0.019 DIP）。
                    if (saved.Count == 1)
                        checks.Near(expectedX[i], saved[0].StylusPoints[0].X, $"automation page {i + 1} X", 0.02);
                }
                checks.That(!pending.IsMaterialized && ReferenceEquals(histories[3], pendingHistory),
                    "export preserves the pending page installation state");
            }
            finally { Directory.Delete(directory, recursive: true); }

            static TimeMachineHistory[] PageHistory(int x) => new[]
            {
                new TimeMachineHistory(Batch(new Stroke(new StylusPointCollection { new StylusPoint(x, 20) })),
                    TimeMachineHistoryType.UserInput, false)
            };
        }

        // 来自 mwtm-orig.cs。主画布与可选布局回调作参数，除此之外仅移除提交状态写入。
        private static void LegacyApplyHistoryToCanvas(TimeMachineHistory item, InkCanvas inkCanvas,
            InkCanvas applyCanvas = null, HashSet<UIElement> elementsRemovedInThisPage = null,
            Action<FrameworkElement> CenterAndScaleElement = null, Action<FrameworkElement> InitializeElementTransform = null)
        {
            var canvas = inkCanvas;
            if (applyCanvas != null && applyCanvas is InkCanvas)
            {
                canvas = applyCanvas;
            }

            if (item.CommitType == TimeMachineHistoryType.UserInput)
            {
                if (!item.StrokeHasBeenCleared)
                {
                    foreach (var strokes in item.CurrentStroke)
                        if (!canvas.Strokes.Contains(strokes))
                            canvas.Strokes.Add(strokes);
                }
                else
                {
                    foreach (var strokes in item.CurrentStroke)
                        if (canvas.Strokes.Contains(strokes))
                            canvas.Strokes.Remove(strokes);
                }
            }
            else if (item.CommitType == TimeMachineHistoryType.ShapeRecognition)
            {
                if (item.StrokeHasBeenCleared)
                {
                    if (item.CurrentStroke != null)
                    {
                        foreach (var strokes in item.CurrentStroke)
                            if (canvas.Strokes.Contains(strokes))
                                canvas.Strokes.Remove(strokes);
                    }

                    if (item.ReplacedStroke != null)
                    {
                        foreach (var strokes in item.ReplacedStroke)
                            if (!canvas.Strokes.Contains(strokes))
                                canvas.Strokes.Add(strokes);
                    }
                }
                else
                {
                    if (item.CurrentStroke != null)
                    {
                        foreach (var strokes in item.CurrentStroke)
                            if (!canvas.Strokes.Contains(strokes))
                                canvas.Strokes.Add(strokes);
                    }

                    if (item.ReplacedStroke != null)
                    {
                        foreach (var strokes in item.ReplacedStroke)
                            if (canvas.Strokes.Contains(strokes))
                                canvas.Strokes.Remove(strokes);
                    }
                }
            }
            else if (item.CommitType == TimeMachineHistoryType.Manipulation)
            {
                if (!item.StrokeHasBeenCleared)
                {
                    foreach (var currentStroke in item.StylusPointDictionary)
                    {
                        if (canvas.Strokes.Contains(currentStroke.Key))
                        {
                            currentStroke.Key.StylusPoints = currentStroke.Value.Item2;
                        }
                    }
                }
                else
                {
                    foreach (var currentStroke in item.StylusPointDictionary)
                    {
                        if (canvas.Strokes.Contains(currentStroke.Key))
                        {
                            currentStroke.Key.StylusPoints = currentStroke.Value.Item1;
                        }
                    }
                }
                if (item.DrawingAttributes != null)
                    foreach (var attributes in item.DrawingAttributes)
                        if (canvas.Strokes.Contains(attributes.Key))
                            attributes.Key.DrawingAttributes = (item.StrokeHasBeenCleared
                                ? attributes.Value.Item1 : attributes.Value.Item2).Clone();
                if (item.ElementTransforms != null)
                    foreach (var transform in item.ElementTransforms)
                        if (canvas.Children.Contains(transform.Key))
                            transform.Key.SetCurrentValue(UIElement.RenderTransformProperty,
                                (item.StrokeHasBeenCleared ? transform.Value.Item1 : transform.Value.Item2).CloneCurrentValue());
            }
            else if (item.CommitType == TimeMachineHistoryType.DrawingAttributes)
            {
                if (!item.StrokeHasBeenCleared)
                {
                    foreach (var currentStroke in item.DrawingAttributes)
                    {
                        if (canvas.Strokes.Contains(currentStroke.Key))
                        {
                            currentStroke.Key.DrawingAttributes = currentStroke.Value.Item2;
                        }
                    }
                }
                else
                {
                    foreach (var currentStroke in item.DrawingAttributes)
                    {
                        if (canvas.Strokes.Contains(currentStroke.Key))
                        {
                            currentStroke.Key.DrawingAttributes = currentStroke.Value.Item1;
                        }
                    }
                }
            }
            else if (item.CommitType == TimeMachineHistoryType.Clear)
            {
                if (!item.StrokeHasBeenCleared)
                {
                    if (item.CurrentStroke != null)
                        foreach (var currentStroke in item.CurrentStroke)
                            if (!canvas.Strokes.Contains(currentStroke))
                                canvas.Strokes.Add(currentStroke);

                    if (item.ReplacedStroke != null)
                        foreach (var replacedStroke in item.ReplacedStroke)
                            if (canvas.Strokes.Contains(replacedStroke))
                                canvas.Strokes.Remove(replacedStroke);
                }
                else
                {
                    if (item.ReplacedStroke != null)
                        foreach (var replacedStroke in item.ReplacedStroke)
                            if (!canvas.Strokes.Contains(replacedStroke))
                                canvas.Strokes.Add(replacedStroke);

                    if (item.CurrentStroke != null)
                        foreach (var currentStroke in item.CurrentStroke)
                            if (canvas.Strokes.Contains(currentStroke))
                                canvas.Strokes.Remove(currentStroke);
                }
            }
            else if (item.CommitType == TimeMachineHistoryType.ElementInsert)
            {
                var targetCanvas = canvas ?? inkCanvas;

                if (item.StrokeHasBeenCleared)
                {
                    if (elementsRemovedInThisPage != null)
                        return;
                    if (item.InsertedElement != null && targetCanvas.Children.Contains(item.InsertedElement))
                        targetCanvas.Children.Remove(item.InsertedElement);
                }
                else
                {
                    if (elementsRemovedInThisPage != null && item.InsertedElement != null && elementsRemovedInThisPage.Contains(item.InsertedElement))
                        return;
                    if (item.InsertedElement != null && !targetCanvas.Children.Contains(item.InsertedElement))
                    {
                        targetCanvas.Children.Add(item.InsertedElement);

                        if (targetCanvas != inkCanvas)
                        {
                            if (item.InsertedElement is Image img)
                            {
                                double left = InkCanvas.GetLeft(img);
                                double top = InkCanvas.GetTop(img);
                                if (double.IsNaN(left) || double.IsNaN(top))
                                {
                                    CenterAndScaleElement(img);
                                }
                            }
                            else if (item.InsertedElement is MediaElement media)
                            {
                                double left = InkCanvas.GetLeft(media);
                                double top = InkCanvas.GetTop(media);
                                if (double.IsNaN(left) || double.IsNaN(top))
                                {
                                    CenterAndScaleElement(media);
                                }
                            }
                            else if (item.InsertedElement is CanvasMediaControl mediaControl)
                            {
                                double left = InkCanvas.GetLeft(mediaControl);
                                double top = InkCanvas.GetTop(mediaControl);
                                if (double.IsNaN(left) || double.IsNaN(top))
                                {
                                    CenterAndScaleElement(mediaControl);
                                }
                            }
                            else if (item.InsertedElement is FrameworkElement genericElement
                                     && !(genericElement is Image)
                                     && !(genericElement is MediaElement))
                            {
                                // 插件插入的自定义控件（见 ICanvasElementService）：
                                // 撤销重做重插后若位置缺失则居中，并补齐 TransformGroup。
                                double left = InkCanvas.GetLeft(genericElement);
                                double top = InkCanvas.GetTop(genericElement);
                                if (double.IsNaN(left) || double.IsNaN(top))
                                {
                                    CenterAndScaleElement(genericElement);
                                }
                                if (genericElement.RenderTransform == null
                                    || genericElement.RenderTransform == Transform.Identity)
                                {
                                    InitializeElementTransform(genericElement);
                                }
                            }
                        }
                    }
                }
            }

        }
    }
}
