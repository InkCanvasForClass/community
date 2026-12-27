using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Plugins;
using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using InkCanvasPPTAgent.Contracts;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private FrameworkElement View(string id) => _window.ToolbarHost.FindView("builtin." + id)
            ?? throw new InvalidOperationException($"fixture missing component {id}");

        private Border SurroundingSegment(FrameworkElement view) => _window.FloatingBarRootPanel.Children
            .OfType<Border>().Single(border => border.IsAncestorOf(view));

        private double Axis(Rect bounds) => Vertical ? bounds.Top : bounds.Left;
        private double Span(Rect bounds) => Vertical ? bounds.Height : bounds.Width;
        private double Center(Rect bounds) => Axis(bounds) + Span(bounds) / 2;
        private bool Vertical => _window.StackPanelFloatingBarRoot.Orientation == Orientation.Vertical;
        private double ScreenCenter => Span(Viewport) / 2;

        private static Task PluginReplacementCase()
        {
            var item = new PluginToolbarItemInfo
            {
                Id = "test.draw", DisplayName = "Draw", ViewFactory = () => new Button(),
                ReplacesBuiltinItemIds = { "builtin.randomDraw", "builtin.singleDraw" },
                ReplacementViewFactory = surface => surface == PluginToolbarReplacementSurface.ToolsMenu
                    ? new Button { Content = "menu" } : null
            };
            var board = new PluginToolbarItemInfo
            {
                Id = "test.board", DisplayName = "Board", Surface = PluginToolbarSurface.Whiteboard,
                ViewFactory = () => new Button(), ReplacesBuiltinItemIds = { "board.randomDraw" }
            };
            try
            {
                if (!ToolbarRegistry.RegisterPluginItem(item) || !BoardToolbarRegistry.RegisterPluginItem(board))
                    throw new InvalidOperationException("Cannot register toolbar replacements");
                if (ToolbarRegistry.GetPluginReplacementItemId("builtin.singleDraw") != item.Id ||
                    ToolbarRegistry.GetPluginReplacementItemId("builtin.randomDraw") != item.Id ||
                    BoardToolbarRegistry.GetPluginReplacementItemId("board.randomDraw") != board.Id)
                    throw new InvalidOperationException("Incorrect replacement mapping");
                if (ToolbarRegistry.RegisterPluginItem(new PluginToolbarItemInfo
                    { Id = "test.duplicate", ViewFactory = () => new Button(), ReplacesBuiltinItemIds = { "builtin.SINGLEDRAW" } }))
                    throw new InvalidOperationException("Accepted duplicate replacement");
                if (ToolbarRegistry.CreatePluginReplacementView("builtin.randomDraw", PluginToolbarReplacementSurface.ToolsMenu)
                    is not Button { Content: "menu" } || ToolbarRegistry.CreatePluginReplacementView("builtin.randomDraw",
                        PluginToolbarReplacementSurface.CollapsedQuickPanel) != null)
                    throw new InvalidOperationException("Incorrect replacement factory fallback");
            }
            finally
            {
                ToolbarRegistry.UnregisterPluginItem(item.Id);
                ToolbarRegistry.UnregisterPluginItem("test.duplicate");
                BoardToolbarRegistry.UnregisterPluginItem(board.Id);
            }
            if (ToolbarRegistry.GetPluginReplacementItemId("builtin.singleDraw") != null ||
                BoardToolbarRegistry.GetPluginReplacementItemId("board.randomDraw") != null)
                throw new InvalidOperationException("Replacement survived plugin unload");
            return Task.CompletedTask;
        }

        private async Task ComponentCases()
        {
            await Case("plugin toolbar replacement registration and cleanup", PluginReplacementCase);
            await Case("plugin toolbar replacement keeps board visibility rules", ReplacementBoardRules);
            await Case("plugin toolbar replacement accepts only built-in targets", ReplacementTargets);
            await Case("plugin toolbar replacement follows both tools menus", ReplacementMenus);
            await Case("plugin toolbar replacement releases unloaded menu popups", ReplacementPopups);
            foreach (var position in new[] { ToolbarPosition.Right, ToolbarPosition.Top })
            {
                await Case($"{position}: head collapse and capsule re-entry stay centered", () => HeadToggle(position));
                await Case($"{position}: annotation group, sibling FLIP, separate capsule", () => VisibilityRoundTrip(position, true));
                await Case($"{position}: PPT-only capsule", () => VisibilityRoundTrip(position, false));
            }
            foreach (var position in new[] { ToolbarPosition.Left, ToolbarPosition.Top })
            {
                await Case($"{position}: every rapid head click toggles without moving the head", () => HeadRapidClicks(position));
            }
            await Case("visibility changes interrupted in both directions", ReverseVisibility);
            await Case("animation disabled during visibility change", DisableVisibilityMotion);
            await Case("rebuild during motion releases old components", RebuildDuringMotion);
            await Case("WPS page-number click during slide navigation does not replay annotation toolbar motion",
                WpsPageClickDuringNavigationDoesNotReplayToolbarMotion);
        }

        private void ToggleHead()
        {
            _window.SymbolIconEmoji_MouseUp(_window.BorderFloatingBarMoveControls, null);
        }

        private async Task HeadToggle(ToolbarPosition position)
        {
            await Prepare(position);
            var item = View("pen");
            var segment = SurroundingSegment(item);
            var home = Bar;
            double wide = Span(home);
            Near(ScreenCenter, Center(home), "starting center", 2);

            var drift = new List<(bool show, double distance)>();
            foreach (bool show in new[] { false, true })
            {
                var samples = await Record(
                    "head toggle",
                    () => Do(ToggleHead),
                    () => (
                        bounds: Bar,
                        bar: ExpectedShadowBounds(_window.StackPanelFloatingBarRoot, _window.FloatingToolbarWindowInstance),
                        opacity: VisualOpacity(item),
                        shadow: _window.FloatingToolbarWindowInstance.IsFloatingBarShadowActive,
                        shadowBounds: _window.FloatingToolbarWindowInstance.FloatingBarShadowBoundsDip),
                    () => Idle);
                Travel(samples.Select(f => Span(f.bounds)), Span(samples[0].bounds), Span(Bar), true, "capsule extent", 1);
                Travel(samples.Select(f => f.opacity), show ? 0 : 1, show ? 1 : 0, true, "content opacity", 0.005);
                for (int frame = 0; frame < samples.Count; frame++)
                {
                    Check(samples[frame].shadow, $"{position} head toggle frame {frame}: shadow was not active");
                    CheckShadowFollows(
                        samples[frame].bar,
                        samples[frame].shadowBounds,
                        $"{position} head toggle frame {frame}");
                }
                drift.Add((show, samples.Max(s => Math.Abs(Center(s.bounds) - ScreenCenter))));
                await Hold("head toggle final state", () =>
                {
                    Check(ToolbarRegistry.IsContentCollapsedByUser == !show, "wrong user collapse state");
                    Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "bar head lost hit testing");
                    Check(item.IsVisible == show && segment.IsVisible == show, "capsule and child visibility disagree");
                    Check(CanHit(item, Root) == show, "collapsed component still clickable, or restored component lost hit testing");
                    var head = Bounds(_window.BorderFloatingBarMoveControls, Root);
                    if (show) Near(wide, Span(Bar), "restored extent", 1);
                    else Check(Span(Bar) >= Span(head) - 1 && Span(Bar) <= Span(head) + 4, "collapsed content left layout space");
                    Near(ScreenCenter, Center(Bar), "settled center", 2);
                    Check(!segment.ClipToBounds && segment.RenderTransform.Value.IsIdentity, "capsule clip/transform left behind");
                    Check(_window.GridFloatingBarContainer.RenderTransform.Value.IsIdentity, "center compensation left behind");
                    Check(_window.FloatingToolbarWindowInstance.IsFloatingBarShadowActive, "shadow did not remain active");
                });
            }
            foreach (var sample in drift)
                Near(0, sample.distance, sample.show ? "center drift while expanding" : "center drift while collapsing", 3);
        }

        private async Task HeadRapidClicks(ToolbarPosition position)
        {
            await Prepare(position);
            var item = View("pen");
            await Until("expanded before rapid clicks", () => Idle && item.IsVisible);

            Point HeadCenter()
            {
                var head = ScreenHeadRectDip();
                return new Point(head.Left + head.Width / 2.0, head.Top + head.Height / 2.0);
            }

            var before = HeadCenter();
            bool collapsed = false;
            for (int click = 1; click <= 6; click++)
            {
                _window.HandleFloatingBarHeadClick();
                collapsed = !collapsed;
                Check(ToolbarRegistry.IsContentCollapsedByUser == collapsed,
                    $"click {click} was swallowed or applied more than once");
                AtPoint(before, HeadCenter(), $"head center after rapid click {click}");

                await Until($"render frame after rapid click {click}", () => true);
                AtPoint(before, HeadCenter(), $"head center on the frame after rapid click {click}");
            }

            Check(!collapsed, "six rapid clicks should finish in the expanded state");
            await Until("rapid click sequence settled", () => Idle && item.IsVisible);
            await Hold("rapid clicks never moved the head", () =>
            {
                Check(!ToolbarRegistry.IsContentCollapsedByUser, "final rapid-click state is collapsed");
                AtPoint(before, HeadCenter(), "head after rapid-click sequence");
            });
        }

        private static double VisualOpacity(FrameworkElement item) => item.IsVisible ? item.Opacity : 0;
        private static double Scale(FrameworkElement item) => item.RenderTransform.Value.M11;
        private static bool NoNegativeMargin(Thickness margin) => margin.Left >= 0 && margin.Top >= 0 && margin.Right >= 0 && margin.Bottom >= 0;

        private async Task VisibilityRoundTrip(ToolbarPosition position, bool annotation)
        {
            await Prepare(position, scale: 0.8);
            var independent = View(annotation ? "gesture" : "exit");
            var square = SurroundingSegment(independent);
            var groupChild = View("eraser");
            // 白板按钮在批注条件组后面；条件组占位改变后它必须沿排布轴平滑补位。
            var neighbor = View("whiteboard");
            var capsule = SurroundingSegment(neighbor);
            var original = Bar;

            void SetMode(bool enabled)
            {
                if (annotation) _window.SetAnnotationModeFromAutomation(enabled);
                else { _window.IsInPPTPresentationMode = enabled; _window.UpdateToolbarComponentVisibility(); }
            }

            foreach (bool show in new[] { true, false })
            {
                var samples = await Record("mode visibility", () => Do(() => SetMode(show)), () =>
                    (opacity: VisualOpacity(square), icon: VisualOpacity(independent), scale: Scale(square),
                     group: VisualOpacity(groupChild), groupScale: Scale(groupChild), extent: Span(new Rect(capsule.RenderSize)),
                     neighbor: Axis(Bounds(neighbor, _window.GridFloatingBarContainer)), width: square.ActualWidth, height: square.ActualHeight),
                    () => Idle && (!show || independent.Opacity >= 0.999));
                double from = show ? 0 : 1, to = show ? 1 : 0;
                Travel(samples.Select(f => f.opacity), from, to, true, "independent capsule opacity", 0.005);
                Travel(samples.Select(f => f.icon), from, to, true, "independent button opacity", 0.005);
                Check(samples.Any(s => s.opacity > 0.01 && s.opacity < 0.98 && s.scale < 0.99), "independent capsule did not scale while fading");
                foreach (var sample in samples.Where(s => s.opacity > 0.01 && s.opacity < 0.98))
                    Near(sample.width, sample.height, "independent capsule layout stays square", 1);
                if (annotation)
                {
                    Travel(samples.Select(f => f.group), from, to, true, "group button opacity", 0.005);
                    Check(samples.Any(s => s.group > 0.01 && s.group < 0.98 && s.groupScale < 0.99), "group button did not scale while fading");
                    Travel(samples.Select(f => f.extent), samples[0].extent, samples[^1].extent, true, "capsule changing span", 1);
                    Travel(samples.Select(f => f.neighbor), samples[0].neighbor, samples[^1].neighbor, true, "neighbor slides into its slot", 1);
                }
                await Hold("mode visibility final state", () =>
                {
                    Check(square.IsVisible == show && independent.IsVisible == show, "independent capsule and button visibility disagree");
                    Check(CanHit(independent, Root) == show, "wrong independent button hit state");
                    Check(groupChild.IsVisible == (annotation && show), "wrong annotation group visibility");
                    if (show) { Near(58, square.ActualWidth, "square width", 1); Near(58, square.ActualHeight, "square height", 1); }
                    Check(NoNegativeMargin(square.Margin), $"independent capsule left in exit layout: {square.Margin}");
                    Check(NoNegativeMargin(groupChild.Margin), $"group child left in exit layout: {groupChild.Margin}");
                    Check(CanHit(groupChild, Root) == (annotation && show), "group child has the wrong hit state");
                    foreach (var view in new FrameworkElement[] { square, groupChild, capsule, neighbor, independent })
                    {
                        Near(1, view.Opacity, $"{view.Name} final opacity");
                        Check(view.RenderTransform.Value.IsIdentity && !view.ClipToBounds, $"{view.Name} residual transform/clip");
                    }
                    Near(ScreenCenter, Center(Bar), "settled center", 2);
                    if (!show) Near(Span(original), Span(Bar), "no leftover footprint", 1);
                    else Check(Span(Bar) > Span(original) + 40, "visible components did not get layout space");
                });
            }
        }

        private async Task ReverseVisibility()
        {
            await Prepare();
            var square = SurroundingSegment(View("exit"));
            var home = Bar;
            void SetPpt(bool enabled) { _window.IsInPPTPresentationMode = enabled; _window.UpdateToolbarComponentVisibility(); }
            SetPpt(true);
            await Until("PPT capsule entering", () => VisualOpacity(square) > 0.1 && VisualOpacity(square) < 0.75);
            var entering = square.Opacity;
            SetPpt(false);
            Near(entering, square.Opacity, "fade reversed from current opacity", 0.08);
            await Until("PPT capsule exiting", () => square.IsVisible && square.Opacity < entering - 0.02);
            var exiting = square.Opacity;
            SetPpt(true);
            Near(exiting, square.Opacity, "re-entry resumed current opacity", 0.08);
            await Until("PPT capsule settled", () => Idle && square.Opacity >= 0.999);
            await Hold("reopened state retained", () =>
            {
                Check(square.IsVisible && CanHit(View("exit"), Root), "stale close hid the reopened capsule");
                Check(square.RenderTransform.Value.IsIdentity, "reopened capsule still transformed");
                Near(ScreenCenter, Center(Bar), "reopened bar center", 2);
            });
            SetPpt(false);
            await Until("PPT capsule closed", () => Idle && !square.IsVisible);
            Near(Span(home), Span(Bar), "closed footprint", 1);
        }

        private async Task DisableVisibilityMotion()
        {
            await Prepare();
            _window.SetAnnotationModeFromAutomation(true);
            await Until("in-flight group entry", () => View("eraser").IsVisible && View("eraser").Opacity > 0.05 && View("eraser").Opacity < 0.9);
            MainWindow.Settings.Appearance.DisableToolbarAnimation = true;
            _window.SetAnnotationModeFromAutomation(false);
            await Hold("disabled visibility", () =>
            {
                Check(Idle && !View("eraser").IsVisible && !View("gesture").IsVisible, "disabling animations did not settle visibility immediately");
                Near(1, View("eraser").Opacity, "opacity reset");
                Check(View("eraser").RenderTransform.Value.IsIdentity, "group button residual transform");
            });
        }

        private async Task RebuildDuringMotion()
        {
            await Prepare();
            AnimationSpeed.Set(0.5);
            var old = View("eraser");
            _window.SetAnnotationModeFromAutomation(true);
            await Until("actively showing old group", () => old.IsVisible && old.Opacity > 0.05 && old.Opacity < 0.9);
            _window.RebuildToolbar();
            await Until("rebuilt toolbar settled", () => Idle && View("eraser").IsVisible);
            await Hold("rebuilt group stable", () =>
            {
                Check(!old.IsVisible && !ReferenceEquals(old, View("eraser")), "old component survived rebuild");
                Check(CanHit(View("eraser"), Root), "new component does not receive clicks");
                Near(1, View("eraser").Opacity, "rebuilt opacity");
                Check(View("eraser").RenderTransform.Value.IsIdentity, "new grouping retains old motion");
            });
        }

        private Task FlipPptSlide(int position, int slideId)
        {
            var method = typeof(MainWindow).GetMethod(
                "OnPPTSlideShowNextSlide",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var task = (Task)method.Invoke(_window, new object[]
            {
                new PPTState
                {
                    SlideIndex = position,
                    SlideId = slideId,
                    SlideIds = new[] { 101, 102, 103 },
                    TotalSlides = 3,
                    IsRunning = true
                }
            });
            return task ?? Task.CompletedTask;
        }

        private async Task WpsPageClickDuringNavigationDoesNotReplayToolbarMotion()
        {
            await Prepare();
            _window.IsInPPTPresentationMode = true;
            var pptLink = DispatchProxy.Create<IPPTLinkManager, PptLinkProxy>();
            var pptProxy = (PptLinkProxy)(object)pptLink;
            typeof(MainWindow).GetField("_pptManager", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_window, pptLink);
            var pptUi = new PPTUIManager(_window);
            typeof(MainWindow).GetField("_pptUIManager", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_window, pptUi);
            MainWindow.Settings.PowerPointSettings.EnablePPTButtonPageClickable = true;
            MainWindow.Settings.PowerPointSettings.EnablePPTButtonEnhancedPreview = false;
            pptUi.UpdateSlideShowStatus(true, 1, 3);
            _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded, skipAnimation: true);
            await Until("PPT cursor layout settled", () => Idle);
            typeof(MainWindow).GetField("drawingAttributes", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_window, _window.inkCanvas.DefaultDrawingAttributes);

            var eraser = View("eraser");
            var pageClick = typeof(MainWindow).GetMethod(
                "OnPPTNavBarPageClickAsync",
                BindingFlags.Instance | BindingFlags.NonPublic);

            // WPS accepts Visible=true but reports SlideNavigation.Visible=false on the
            // immediate state readback. The restoration timer therefore restores the
            // annotation tool ~500 ms later, after the user has already flipped slides.
            pptProxy.NavigationOpen = false;
            _window.SetAnnotationModeFromAutomation(true);
            await Until("annotation entry in flight before page-number click", () =>
                eraser.IsVisible && eraser.Opacity > 0.05 && eraser.Opacity < 0.8);

            var navigationTask = (Task)pageClick.Invoke(_window, new object[] { null });
            await navigationTask.WaitAsync(Deadline);
            await FlipPptSlide(2, 102);
            await Until("annotation restored after WPS page-number navigation", () => _window.IsAnnotating);

            Check(!_window.IsFloatingBarMotionActive,
                "restoring annotation after WPS page-number click replayed toolbar motion " +
                $"(extent={ToolbarRegistry.IsExtentAnimating}, registry={ToolbarRegistry.IsMotionActive})");
            Check(eraser.IsVisible && eraser.Opacity >= 0.999,
                "annotation controls were not restored immediately after WPS page-number click");

            await FlipPptSlide(3, 103);
            await Until("later page flip settled", () => Idle && _window.IsAnnotating);
            Check(!_window.IsFloatingBarMotionActive,
                "later page flip unexpectedly restarted toolbar motion");
        }

        private class PptLinkProxy : DispatchProxy
        {
            internal bool NavigationOpen { get; set; }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                switch (targetMethod.Name)
                {
                    case "get_IsConnected":
                    case "get_IsInSlideShow":
                        return true;
                    case "get_SlidesCount":
                        return 3;
                    case "get_PresentationName":
                        return "Regression";
                    case "get_PresentationPath":
                        return @"C:\Presentations\Regression.pptx";
                    case "GetCurrentSlideNumber":
                        return 1;
                    case "TryNavigateNext":
                        return true;
                    case "TryShowSlideNavigation":
                        return true;
                    case "TryShowSlideNavigationState":
                        return NavigationOpen;
                    case "ExportSlideThumbnails":
                        return new List<PPTSlideThumbnail>();
                    default:
                        return targetMethod.ReturnType.IsValueType
                            ? Activator.CreateInstance(targetMethod.ReturnType)
                            : null;
                }
            }
        }
    }
}
