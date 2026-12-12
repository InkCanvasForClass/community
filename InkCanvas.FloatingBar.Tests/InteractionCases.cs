using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Ink;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Newtonsoft.Json;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task InteractionCases()
        {
            await Case("desktop/PPT placement retargets without a jump", PlacementRetarget);
            await Case("PPT entry centers the final toolbar span", EnterPpt);
            await Case("PPT keeps a manually opened toolbar above a background booth", () => BackgroundBoothAutoFold(true, "{}", false));
            await Case("PPT permits background booth auto-fold when protection is off", () =>
                BackgroundBoothAutoFold(true, "{\"ignoreBackgroundAutoFoldDuringPpt\":false}", true));
            await Case("desktop still auto-folds for a background booth", () => BackgroundBoothAutoFold(false, "{}", true));
            await Case("PPT still auto-folds after switching to the foreground booth", () =>
                BackgroundBoothAutoFold(true, "{}", true, boothInForeground: true));
            foreach (bool annotate in new[] { false, true })
                await Case($"PPT booth round trip restores toolbar and ink / annotate={annotate}", () => BoothRoundTrip(annotate));
            foreach (bool fold in new[] { true, false })
                await Case($"PPT exit: {(fold ? "fold" : "expand in desktop scene")}", () => ExitPpt(fold));
            await Case("whiteboard exit preserves dragged placement or restores folded state", ExitBoard);
            foreach (bool right in new[] { false, true })
                await Case($"{(right ? "right" : "left")} quick panel: open and close", () => QuickPanelRoundTrip(right, true));
            await Case("quick panel with animations disabled", () => QuickPanelRoundTrip(false, false));
            await Case("quick panel auto-hide restores both handles", QuickPanelAutoClose);
            foreach (bool right in new[] { false, true })
                await Case($"quick panel hide interrupted by reopen at {(right ? "right" : "left")}", () => QuickPanelReopen(right));
            foreach (var edge in Enum.GetValues<Edge>())
                await Case($"idle mini bar: dock and collapse at {edge}", () => MiniBarDock(edge));
            foreach (var edge in new[] { Edge.Left, Edge.Right })
                await Case($"idle mini bar auto-restore after deep docking at {edge}", () => MiniBarAutoRestore(edge));
            await Case("idle mini bar snaps with animations disabled", MiniBarMotionDisabled);
        }

        private Rect Head => Bounds(_window.BorderFloatingBarMoveControls, Root);

        private async Task BoothRoundTrip(bool annotate)
        {
            await Prepare(animated: false);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var model = _window.WindowOverviewModel;
            var windows = typeof(WindowOverviewModel).GetField("_windows", flags);
            var previousWindows = windows.GetValue(model);
            var showWindow = typeof(MainWindow).GetField("_pptSlideShowHwnd", flags);
            var showGeneration = typeof(MainWindow).GetField("_showGeneration", flags);
            var drawingAttributes = typeof(MainWindow).GetField("drawingAttributes", flags);
            var previousDrawingAttributes = drawingAttributes.GetValue(_window);
            drawingAttributes.SetValue(_window, _window.inkCanvas.DefaultDrawingAttributes);
            int previousGeneration = (int)showGeneration.GetValue(_window);
            var history = (TimeMachine)typeof(MainWindow).GetField("timeMachine", flags).GetValue(_window);
            var tick = typeof(MainWindow).GetMethod("timerCheckAutoFold_Elapsed", flags);
            var foreground = ForegroundWindowInfo.GetForegroundWindowHandle();
            Check(foreground != IntPtr.Zero, "the fixture needs a foreground window");
            var background = foreground == new IntPtr(1) ? new IntPtr(2) : new IntPtr(1);
            var previousAutomation = MainWindow.Settings.Automation;
            var penStroke = new Stroke(new StylusPointCollection { new StylusPoint(20, 20), new StylusPoint(50, 40) });
            var selectedElement = new System.Windows.Shapes.Rectangle { Width = 20, Height = 20 };
            var previousHistory = history.ExportTimeMachineHistory();
            MainWindow.Settings.Automation = new Automation
            {
                IsAutoFoldInEasiCamera = true,
                IsAutoEnterAnnotationModeWhenExitFoldMode = annotate
            };
            _window.IsInPPTPresentationMode = true;
            try
            {
                await _window.FoldFloatingBarByUser(instant: true).WaitAsync(Deadline);
                await _window.UnFoldFloatingBarByUser().WaitAsync(Deadline);
                _window.SetAnnotationModeFromAutomation(true);
                _window.inkCanvas.Strokes.Add(penStroke);
                _window.inkCanvas.Children.Add(selectedElement);
                _window.inkCanvas.Select(new StrokeCollection { penStroke }, new UIElement[] { selectedElement });
                if (!history.CanUndo) history.CommitStrokeUserInputHistory(new StrokeCollection { penStroke });
                var showHistory = history.ExportTimeMachineHistory();
                showWindow.SetValue(_window, foreground);

                async Task TickBooth(IntPtr handle)
                {
                    windows.SetValue(model, new List<WindowInfo>
                    {
                        new WindowInfo { Handle = handle, ProcessName = "EasiCamera", IsVisible = true, IsFullScreen = true }
                    });
                    tick.Invoke(_window, new object[] { null, null });
                    await Until("auto-fold transition settles", () => Idle);
                }

                await TickBooth(foreground);
                Check(_window.isFloatingBarFolded && !_window.IsAnnotating, "foreground booth must fold and release pointer input");
                showWindow.SetValue(_window, IntPtr.Zero);
                await TickBooth(background);
                Check(_window.isFloatingBarFolded, "restore requires a confirmed foreground show window");
                showWindow.SetValue(_window, foreground);
                await TickBooth(background);
                Check(!_window.isFloatingBarFolded, "same show must recover the toolbar after the temporary booth fold");
                Check(_window.inkCanvas.Strokes.Contains(penStroke) && _window.inkCanvas.Children.Contains(selectedElement) &&
                    history.ExportTimeMachineHistory().SequenceEqual(showHistory),
                    "temporary fold must preserve strokes, selected content and undo history");
                Check(_window.IsAnnotating == annotate, "restore must honor the existing auto-annotation setting");

                await TickBooth(foreground);
                await _window.FoldFloatingBarByUser(instant: true).WaitAsync(Deadline);
                await TickBooth(background);
                Check(_window.isFloatingBarFolded, "manual fold cancels the pending restore");

                await _window.UnFoldFloatingBarByUser().WaitAsync(Deadline);
                await TickBooth(foreground);
                showGeneration.SetValue(_window, previousGeneration + 1);
                await TickBooth(background);
                Check(_window.isFloatingBarFolded, "a new show cannot inherit the old show's pending restore");

                await _window.UnFoldFloatingBarByUser().WaitAsync(Deadline);
                await TickBooth(foreground);
                MainWindow.Settings.Automation.IsAutoFoldInPPTSlideShow = true;
                await TickBooth(background);
                Check(_window.isFloatingBarFolded, "PPT's own auto-fold setting cancels the pending restore");
            }
            finally
            {
                windows.SetValue(model, previousWindows);
                showWindow.SetValue(_window, IntPtr.Zero);
                showGeneration.SetValue(_window, previousGeneration);
                drawingAttributes.SetValue(_window, previousDrawingAttributes);
                _window.IsInPPTPresentationMode = false;
                MainWindow.Settings.Automation = previousAutomation;
                _window.inkCanvas.Strokes.Remove(penStroke);
                _window.inkCanvas.Children.Remove(selectedElement);
                history.ImportTimeMachineHistory(previousHistory);
            }
        }

        private async Task BackgroundBoothAutoFold(bool inPpt, string automationJson, bool expectedFolded, bool boothInForeground = false)
        {
            await Prepare(animated: false);
            var previousAutomation = MainWindow.Settings.Automation;
            var automation = JsonConvert.DeserializeObject<Automation>(automationJson);
            automation.IsAutoFoldInEasiCamera = true;
            MainWindow.Settings.Automation = automation;
            _window.IsInPPTPresentationMode = inPpt;
            try
            {
                await _window.FoldFloatingBarByUser(instant: true).WaitAsync(Deadline);
                await _window.UnFoldFloatingBarByUser().WaitAsync(Deadline);
                Check(!_window.isFloatingBarFolded, "manual unfold must complete before the timer runs");

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var model = _window.WindowOverviewModel;
                var windows = typeof(WindowOverviewModel).GetField("_windows", flags);
                var previousWindows = windows.GetValue(model);
                try
                {
                    // Supply the window snapshot used by the auto-fold timer.
                    var foreground = ForegroundWindowInfo.GetForegroundWindowHandle();
                    var background = foreground == new IntPtr(1) ? new IntPtr(2) : new IntPtr(1);
                    windows.SetValue(model, new List<WindowInfo>
                    {
                        new WindowInfo
                        {
                            Handle = boothInForeground ? foreground : background,
                            ProcessName = "EasiCamera", IsVisible = true, IsFullScreen = true
                        }
                    });
                    typeof(MainWindow).GetMethod("timerCheckAutoFold_Elapsed", flags).Invoke(_window, new object[] { null, null });
                }
                finally
                {
                    windows.SetValue(model, previousWindows);
                }

                await Until("auto-fold settled", () => Idle);
                Check(_window.isFloatingBarFolded == expectedFolded,
                    expectedFolded ? "background booth should auto-fold the toolbar" : "background booth re-folded the toolbar during PPT");
            }
            finally
            {
                _window.IsInPPTPresentationMode = false;
                MainWindow.Settings.Automation = previousAutomation;
            }
        }

        private async Task PlacementRetarget()
        {
            await Prepare();
            var initial = Head.TopLeft;
            var ppt = new Point(60, Viewport.Height * 0.23);
            var desktop = new Point(130, Viewport.Height * 0.45);
            _window.pointPPT = ppt;
            _window.pointDesktop = desktop;
            _window.IsInPPTPresentationMode = true;
            _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded);
            await Until("movement towards PPT", () => Head.Y < initial.Y - 12 && Head.Y > ppt.Y + 60);
            var beforeRetarget = Head.TopLeft;
            _window.IsInPPTPresentationMode = false;
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
            await Until("desktop retarget queued", () => Math.Abs(_window.ViewboxFloatingBar.Margin.Top - desktop.Y) < 1);
            Check((Head.TopLeft - beforeRetarget).Length < 80, $"jump when retargeting: {beforeRetarget} -> {Head.TopLeft}");
            await Until("desktop placement settled", () => Idle);
            await Hold("saved desktop position", () => AtPoint(desktop, Head.TopLeft, "desktop head"));
            _window.IsInPPTPresentationMode = true;
            var frames = await Record("PPT placement", () => Do(() => _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded)), () => Head.Y, () => Idle);
            Travel(frames, desktop.Y, ppt.Y, true, "PPT saved position", 1);
            await Hold("saved PPT position", () => AtPoint(ppt, Head.TopLeft, "PPT head"));
        }

        private async Task EnterPpt()
        {
            await Prepare();
            _window.IsInPPTPresentationMode = true;
            _window.UpdateToolbarComponentVisibility();
            await Until("PPT-only components settled", () => Idle && View("exit").IsVisible);
            var trace = await Record("PPT centers the final toolbar", () => Do(() => _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded)),
                () => Bar.Y, () => Idle);
            Travel(trace, trace[0], trace[^1], true, "PPT bottom placement", 0.2);
            await Hold("settled PPT toolbar", () =>
            {
                Expanded();
                Near(ScreenCenter, Center(Bar), "PPT center after exit button appears", 1);
                Near(Viewport.Bottom + 2, Bar.Bottom, "PPT bottom alignment", 1);
                Check(CanHit(View("exit"), Root), "PPT exit button does not receive input");
            });
        }

        private async Task ExitPpt(bool fold)
        {
            await Prepare();
            var desktop = Head.TopLeft;
            _window.pointPPT = new Point(100, 140);
            _window.IsInPPTPresentationMode = true;
            _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded, skipAnimation: true);
            await Until("placed for slides", () => Idle && Math.Abs(Head.Y - 140) < 1);
            // 同步窗口期：放映结束回调可能先于 PPT 模式标志清除。
            var frames = await Record("PPT exit", () => _window.SettleFloatingBarAfterExitAsync(fold, true, "animation tests"), () => Bar.Y, () => Idle);
            Travel(frames, frames[0], frames[^1], true, "PPT exit position", 1);
            await Hold("PPT exit end state", () =>
            {
                if (fold) Folded();
                else { Expanded(); AtPoint(desktop, Head.TopLeft, "restored desktop head"); }
            });
        }

        private async Task ExitBoard()
        {
            await Prepare();
            var dragged = new Point(120, 150);
            _window.pointDesktop = dragged;
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded, skipAnimation: true);
            await Until("saved desktop position", () => Idle && Math.Abs(Head.Y - dragged.Y) < 1);
            _window.currentMode = 1;
            _window.ShowFloatingBar(FloatingBarPlacement.FullScreenExpanded);
            await Hold("whiteboard does not move the desktop bar", () => AtPoint(dragged, Head.TopLeft, "board entry"));
            _window.currentMode = 0;
            await _window.RestoreFloatingBarAfterBoardExitAsync(false).WaitAsync(Deadline);
            await Hold("expanded board exit", () => { Expanded(); AtPoint(dragged, Head.TopLeft, "board exit stays put"); });
            await _window.RestoreFloatingBarAfterBoardExitAsync(true).WaitAsync(Deadline);
            await Hold("folded board exit", Folded);
            var frames = await Record("expand on board exit", () => _window.RestoreFloatingBarAfterBoardExitAsync(false), () => Bar.Y, () => Idle);
            Travel(frames, frames[0], dragged.Y, true, "board exit expand", 1);
            await Hold("restored from fold on board exit", () => { Expanded(); AtPoint(dragged, Head.TopLeft, "board exit restored saved head"); });
        }

        private static void AtPoint(Point expected, Point actual, string label)
        {
            Near(expected.X, actual.X, label + " X", 1);
            Near(expected.Y, actual.Y, label + " Y", 1);
        }

        private FrameworkElement QuickPanel(bool right) => right ? _window.RightUnFoldButtonQuickPanel : _window.LeftUnFoldButtonQuickPanel;
        private static double VisualEdge(FrameworkElement element, bool right) => right
            ? element.Margin.Right - element.RenderTransform.Value.OffsetX
            : element.Margin.Left + element.RenderTransform.Value.OffsetX;

        private void OpenQuickPanel(bool right) => MouseUp(right ? _window.RightSidePanel : _window.LeftSidePanel, Mouse.PreviewMouseUpEvent);
        private void CloseQuickPanel(bool right)
        {
            var hideButton = Descendants<QuickPanelButton>(QuickPanel(right)).Last();
            MouseUp((FrameworkElement)hideButton.FindName("ButtonPanel"));
        }

        private static void MouseUp(FrameworkElement element, RoutedEvent routedEvent = null)
            => element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = routedEvent ?? Mouse.MouseUpEvent });

        private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T value) yield return value;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }

        private bool QuickPanelOpen(bool right) => QuickPanel(right).IsVisible && QuickPanel(right).RenderTransform.Value.IsIdentity &&
            Math.Abs(VisualEdge(QuickPanel(right), right) - _window.QuickPanelUnfoldedMargin) < 0.01 && !_window.LeftSidePanel.IsVisible;

        private async Task QuickPanelRoundTrip(bool right, bool animate)
        {
            await Prepare(animated: animate);
            await _window.FoldFloatingBar(null, instant: true).WaitAsync(Deadline);
            var panel = QuickPanel(right);
            var show = await Record("open quick panel", () => Do(() => OpenQuickPanel(right)), () => VisualEdge(panel, right), () => Idle && QuickPanelOpen(right));
            Travel(show, -60, 8, animate, "quick panel opens");
            await Hold("open quick panel final state", () =>
            {
                Check(_window.isFloatingBarFolded && QuickPanelOpen(right) && !QuickPanel(!right).IsVisible && !_window.RightSidePanel.IsVisible,
                    "opening a quick panel must not unfold the bar or leave an opposite panel/handle");
                Check(Descendants<QuickPanelButton>(panel).Any(button => CanHit(button, _window)), "quick panel has no clickable buttons");
            });
            var hide = await Record("close quick panel", () => Do(() => CloseQuickPanel(right)), () => VisualEdge(panel, right), () => Idle && !panel.IsVisible);
            Travel(hide, 8, -60, animate, "quick panel closes");
            await Hold("closed quick panel final state", () =>
            {
                Folded();
                Check(!panel.IsVisible && panel.RenderTransform.Value.IsIdentity, "quick panel left a visible or displaced remnant");
                Near(-60, VisualEdge(panel, right), "closed panel edge");
            });
        }

        private async Task QuickPanelAutoClose()
        {
            await Prepare();
            MainWindow.Settings.Appearance.IsAutoCollapseQuickPanel = true;
            MainWindow.Settings.Appearance.AutoCollapseQuickPanelDelay = 0.2;
            await _window.FoldFloatingBar(null, instant: true).WaitAsync(Deadline);
            OpenQuickPanel(false);
            await Until("opened before timer fires", () => QuickPanelOpen(false));
            var close = await Record("auto close quick panel", () => Task.CompletedTask, () => VisualEdge(QuickPanel(false), false), () => Idle && !QuickPanel(false).IsVisible);
            Travel(close, 8, -60, true, "timer plays close motion");
            await Hold("timer restores both handles", Folded);
        }

        private async Task QuickPanelReopen(bool right)
        {
            await Prepare();
            await _window.FoldFloatingBar(null, instant: true).WaitAsync(Deadline);
            var panel = QuickPanel(right);
            var handle = right ? _window.RightSidePanel : _window.LeftSidePanel;
            OpenQuickPanel(right);
            await Until("quick panel shown", () => QuickPanelOpen(right));
            CloseQuickPanel(right);
            await Until("quick panel hiding and handle clickable", () => panel.IsVisible &&
                VisualEdge(panel, right) < 4 && !panel.RenderTransform.Value.IsIdentity && CanHit(handle, _window));
            double beforeReopen = VisualEdge(panel, right);
            OpenQuickPanel(right);
            Near(beforeReopen, VisualEdge(panel, right), "panel reverses without jumping to the hidden target");
            await Until("quick panel motion stopped", () => Idle && panel.RenderTransform.Value.IsIdentity);
            await Hold("close callback does not hide reopened panel", () => Check(QuickPanelOpen(right),
                $"last click should reopen the quick panel, but visibility is {panel.Visibility} (edge {VisualEdge(panel, right):F1})"));
        }

        private enum Edge { Left, Right, Top, Bottom }

        private async Task StartMiniBar(bool animated = true)
        {
            await Prepare(animated: animated);
            MainWindow.Settings.Appearance.EnableIdleMiniBar = true;
            _window.ApplyIdleMiniBarEnabled(true);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Until("mini bar visible instead of toolbar", () => _window.IdleMiniBar.IsVisible && !_window.ViewboxFloatingBar.IsVisible && _window.IdleMiniBar.Margin.Left >= 0);
            Check(CanHit(_window.IdleMiniBarAnnotateButton, _window), "mini bar annotate button does not receive clicks");
        }

        private double MiniEdgeGap(Edge edge)
        {
            var bounds = Bounds(_window.IdleMiniBar, _window);
            return edge switch
            {
                Edge.Left => bounds.Left,
                Edge.Right => _window.ActualWidth - bounds.Right,
                Edge.Top => bounds.Top,
                _ => _window.ActualHeight - bounds.Bottom
            };
        }

        private void SimulateMiniBarDrop(Edge edge, bool deep)
        {
            var bar = _window.IdleMiniBar;
            double x = (_window.ActualWidth - bar.ActualWidth) / 2;
            double y = (_window.ActualHeight - bar.ActualHeight) / 2;
            // Dropped by the drag into the nearest-edge zone; do not write the snap destination.
            switch (edge)
            {
                case Edge.Left: x = deep ? 24 - bar.ActualWidth : 34; break;
                case Edge.Right: x = _window.ActualWidth - (deep ? 24 : bar.ActualWidth + 34); break;
                case Edge.Top: y = deep ? 24 - bar.ActualHeight : 34; break;
                case Edge.Bottom: y = _window.ActualHeight - (deep ? 24 : bar.ActualHeight + 34); break;
            }
            bar.Margin = new Thickness(x, y, 0, 0);
            _window.UpdateLayout();
        }

        private async Task MiniBarDock(Edge edge)
        {
            await StartMiniBar();
            SimulateMiniBarDrop(edge, deep: false);
            var frames = await Record("mini bar dock", () => Do(_window.SnapIdleMiniBarToEdge), () => MiniEdgeGap(edge), () => Idle);
            Travel(frames, 34, 8, true, "mini bar moves toward edge", 0.3);
            await Hold("mini bar dock final state", () =>
            {
                Near(8, MiniEdgeGap(edge), "distance from edge", 1);
                Check(_window.IdleMiniBar.RenderTransform.Value.IsIdentity && !_window.IdleMiniBarExpandButton.IsVisible, "normal dock kept a transform or collapsed the buttons");
            });
            SimulateMiniBarDrop(edge, deep: true);
            double Coordinate() => edge is Edge.Left or Edge.Right ? Bounds(_window.IdleMiniBar, _window).Left : Bounds(_window.IdleMiniBar, _window).Top;
            var collapse = await Record("mini bar deep dock", () => Do(_window.SnapIdleMiniBarToEdge), Coordinate, () => Idle && _window.IdleMiniBarExpandButton.IsVisible);
            Travel(collapse, collapse[0], collapse[^1], true, "mini bar shrink-to-edge slide", 0.3);
            await Hold("deep dock final state", () =>
            {
                Check(!_window.IdleMiniBarButtons.IsVisible && CanHit(_window.IdleMiniBarExpandButton, _window), "collapsed mini bar must keep just a clickable expand button");
                var bounds = Bounds(_window.IdleMiniBar, _window);
                var visible = Rect.Intersect(bounds, new Rect(_window.RenderSize));
                Near(40, edge is Edge.Left or Edge.Right ? visible.Width : visible.Height, "collapsed peek size", 1);
                Check(_window.IdleMiniBar.RenderTransform.Value.IsIdentity, "deep dock leaves a visual offset");
            });
            _window.IdleMiniBarExpandButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Hold("manual mini restore", () =>
            {
                Check(_window.IdleMiniBarButtons.IsVisible && !_window.IdleMiniBarExpandButton.IsVisible, "mini bar did not expand");
                var restored = Bounds(_window.IdleMiniBar, _window);
                Near(_window.ActualWidth / 2, restored.X + restored.Width / 2, "restored mini bar horizontally centered", 1);
                Check(new Rect(_window.RenderSize).Contains(restored), "restored mini bar outside window");
            });
            MainWindow.Settings.Appearance.EnableIdleMiniBar = false;
            _window.ApplyIdleMiniBarEnabled(false);
            await Hold("full bar replaces mini", () => { Expanded(); Check(!_window.IdleMiniBar.IsVisible, "mini bar still visible"); });
        }

        private async Task MiniBarAutoRestore(Edge edge)
        {
            await StartMiniBar();
            MainWindow.Settings.Appearance.IdleMiniBarAutoRestoreSeconds = 1;
            var bottom = Bounds(_window.IdleMiniBar, _window).Bottom;
            SimulateMiniBarDrop(edge, deep: true);
            _window.SnapIdleMiniBarToEdge();
            await Until("collapsed before restore timer", () => Idle && _window.IdleMiniBarExpandButton.IsVisible);
            await Until("mini bar timer restored buttons", () => _window.IdleMiniBarButtons.IsVisible && !_window.IdleMiniBarExpandButton.IsVisible);
            await Hold("timer restored exact placement", () =>
            {
                var restored = Bounds(_window.IdleMiniBar, _window);
                Near(_window.ActualWidth / 2, restored.X + restored.Width / 2, "timer restored center", 1);
                Near(bottom, restored.Bottom, "timer restored bottom alignment", 1);
                Check(_window.IdleMiniBar.RenderTransform.Value.IsIdentity, "timer restore left a docking offset");
            });
        }

        private async Task MiniBarMotionDisabled()
        {
            await StartMiniBar(animated: false);
            SimulateMiniBarDrop(Edge.Right, deep: false);
            var trace = await Record("instant mini bar snap", () => Do(_window.SnapIdleMiniBarToEdge), () => MiniEdgeGap(Edge.Right), () => Idle);
            Travel(trace, 34, 8, false, "no mini bar animation", 1);
            await Hold("instant mini bar end", () => Near(8, MiniEdgeGap(Edge.Right), "end gap", 1));
        }
    }
}
