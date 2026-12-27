using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Ink_Canvas;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task DockingCases()
        {
            await Case("drag release near default position snaps back to center", SnapAfterDrag);
            await Case("direct pointer drag moves real HWND 1:1 without overshoot and preserves tap toggle", DirectPointerDragTracksRealHwndWithoutOvershoot);
            foreach (var position in new[] { ToolbarPosition.Right, ToolbarPosition.Left })
            foreach (var dockEdge in new[] { HorizontalToolbarDockEdge.Top, HorizontalToolbarDockEdge.Bottom })
                await Case($"dock: {position} horizontal {dockEdge} placement and center snap",
                    () => HorizontalDockAndCenterSnap(position, dockEdge));
            foreach (var position in new[] { ToolbarPosition.Top, ToolbarPosition.Bottom })
            foreach (var dockEdge in new[] { VerticalToolbarDockEdge.Left, VerticalToolbarDockEdge.Right })
                await Case($"dock: {position} vertical {dockEdge} placement and vertical center snap",
                    () => VerticalDockAndCenterSnap(position, dockEdge));
            await Case("dock: vertical flipped bar can still center-snap when flip-back disabled",
                VerticalFlippedCenterSnap);
            await Case("dock: sub-popup placement follows dock edge", DockPopupPlacementFollowsEdge);
            foreach (var orientation in new[] { ToolbarPosition.Right, ToolbarPosition.Bottom })
                await Case($"{orientation}: edge flip and unfold preserve the dragged head", () => FlipAtEdge(orientation));
            await Case("disabling animation during placement applies the new position immediately", DisablePlacementMotion);
            foreach (bool right in new[] { false, true })
                await Case($"{(right ? "right" : "left")} thin handle hover storyboard and terminal opacity", () => HandleHover(right));
        }

        private async Task DirectPointerDragTracksRealHwndWithoutOvershoot()
        {
            await Prepare();
            var toolbarWindow = _window.FloatingToolbarWindowInstance;
            var head = _window.BorderFloatingBarMoveControls;
            Point headCenterPx = head.PointToScreen(new Point(head.ActualWidth / 2.0, head.ActualHeight / 2.0));
            Point outsideHandlePx = head.PointToScreen(new Point(head.ActualWidth + 40.0, head.ActualHeight / 2.0));

            Check(!toolbarWindow.TryBeginDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.Win32Pointer, 100, outsideHandlePx),
                "Direct pointer drag must ignore touches outside the drag handle");

            Check(toolbarWindow.TryGetBarWindowRectPx(out int startWinX, out int startWinY, out _, out _),
                "Failed to read initial FloatingToolbarWindow HWND rect");
            Check(toolbarWindow.TryBeginDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.Win32Pointer, 101, headCenterPx),
                "Direct pointer drag did not accept touch on drag handle");
            Check(toolbarWindow.IsDirectHeadDragActive,
                "IsDirectHeadDragActive should be true while direct pointer drag is active");

            var deltas = new[]
            {
                new Vector(45, -18),
                new Vector(120, -42),
                new Vector(210, -76),
                new Vector(210, -76),
                new Vector(210, -76)
            };

            foreach (var delta in deltas)
            {
                var pt = headCenterPx + delta;
                Check(toolbarWindow.UpdateDirectPointerDrag(
                        Ink_Canvas.Helpers.FloatingBarDirectDragSource.Win32Pointer, 101, pt),
                    "Direct pointer drag update failed");
                Check(toolbarWindow.TryGetBarWindowRectPx(out int wx, out int wy, out _, out _),
                    "Failed to read HWND rect during drag");
                int expectedX = startWinX + (int)Math.Round(delta.X);
                int expectedY = startWinY + (int)Math.Round(delta.Y);
                Check(Math.Abs(wx - expectedX) <= 1 && Math.Abs(wy - expectedY) <= 1,
                    $"HWND drifted/overshot during fast swipe: expected ({expectedX},{expectedY}), actual ({wx},{wy})");
            }

            var liftPt = headCenterPx + new Vector(216, -80);
            Check(toolbarWindow.EndDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.Win32Pointer, 101, liftPt),
                "Direct pointer drag end failed");
            Check(!toolbarWindow.IsDirectHeadDragActive,
                "IsDirectHeadDragActive should reset after drag end");
            await Until("direct pointer drag settled", () => Idle);

            Check(toolbarWindow.TryGetBarWindowRectPx(out int finalWinX, out int finalWinY, out _, out _),
                "Failed to read final HWND rect");
            Check(Math.Abs(finalWinX - (startWinX + 216)) <= 2 && Math.Abs(finalWinY - (startWinY - 80)) <= 2,
                $"Final HWND position missed lift-off pixel: expected ({startWinX + 216},{startWinY - 80}), actual ({finalWinX},{finalWinY})");

            // Sub-threshold tap via Win7 RawInput source toggles collapse without moving the handle.
            Point tapCenterPx = head.PointToScreen(new Point(head.ActualWidth / 2.0, head.ActualHeight / 2.0));
            Check(toolbarWindow.TryBeginDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.RawInput, 201, tapCenterPx),
                "Win7 RawInput source did not accept tap on drag handle");
            Check(toolbarWindow.UpdateDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.RawInput, 201, tapCenterPx + new Vector(2, 1)),
                "Sub-threshold RawInput update failed");
            Check(toolbarWindow.EndDirectPointerDrag(
                    Ink_Canvas.Helpers.FloatingBarDirectDragSource.RawInput, 201, tapCenterPx + new Vector(1, 1)),
                "Sub-threshold RawInput end failed");
            await Until("head tap collapse settled", () => Idle && !View("pen").IsVisible);
            Check(!View("pen").IsVisible, "Sub-threshold direct pointer tap did not collapse toolbar");
        }

        private async Task SnapAfterDrag()
        {
            await Prepare();
            var home = Head.TopLeft;
            var grab = Head.TopLeft + new Vector(12, 12);
            var release = grab + new Vector(65, -35);
            _window.BeginFloatingBarDrag(grab);
            _window.DragFloatingBarTo(release);
            _window.FloatingToolbarWindowInstance.UpdateLayout();
            Near(home.X + 65, Head.X, "drag tracks pointer X", 1);
            Near(home.Y - 35, Head.Y, "drag tracks pointer Y", 1);
            var samples = await Record("snap to center", () => Do(() => _window.EndFloatingBarDrag(release)), () => Head.Y, () => Idle);
            Travel(samples, home.Y - 35, home.Y, true, "center snap", 1);
            await Hold("snapped position", () =>
            {
                AtPoint(home, Head.TopLeft, "head at default");
                Check(!_window.GridForFloatingBarDraging.IsVisible, "drag cover still intercepts input");
                Check(_window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity, "snap left a transform");
            });
        }

        private async Task FlipAtEdge(ToolbarPosition position)
        {
            await Prepare(position);
            var grab = Head.TopLeft + new Vector(12, 12);
            // Move near the far edge, so the content can only fit on the other side of the dragged head.
            var headAnchor = Vertical
                ? new Point(Head.X, Viewport.Height - Head.Height - 12)
                : new Point(Viewport.Width - Head.Width - 12, Head.Y);
            var release = headAnchor + new Vector(12, 12);
            _window.BeginFloatingBarDrag(grab);
            _window.DragFloatingBarTo(release);
            _window.EndFloatingBarDrag(release);
            var expected = Vertical ? headAnchor.Y : headAnchor.X;
            await Until("flipped after drag", () => Idle && Math.Abs(Axis(Head) - expected) < 2);
            void VerifyAnchor()
            {
                Near(expected, Axis(Head), "head kept its drag anchor", 2);
                Check(Axis(Bar) >= -1 && Axis(Bar) + Span(Bar) <= Span(Viewport) + 1, "content pushed outside screen");
                Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "flipped head no longer accepts input");
            }
            await Hold("head flipped to far edge", () =>
            {
                VerifyAnchor();
                Check(Axis(Head) - Axis(Bar) > 35, "content stayed on the side with no space");
            });
            var drift = new System.Collections.Generic.List<(bool show, double distance)>();
            foreach (bool show in new[] { false, true })
            {
                var samples = await Record("toggle anchored toolbar", () => Do(ToggleHead), () => (head: Axis(Head), extent: Span(Bar)), () => Idle);
                Travel(samples.Select(s => s.extent), samples[0].extent, samples[^1].extent, true, "anchored capsule extent", 1);
                drift.Add((show, samples.Max(s => Math.Abs(s.head - expected))));
                await Hold("anchored toolbar final state", () =>
                {
                    VerifyAnchor();
                    Check(View("pen").IsVisible == show, "toolbar visibility did not settle");
                });
            }
            foreach (var sample in drift)
                Near(0, sample.distance, sample.show ? "expansion moves anchored head" : "collapse moves anchored head", 3);
        }

        private async Task DisablePlacementMotion()
        {
            await Prepare();
            _window.pointDesktop = new Point(100, 100);
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
            await Until("bar moving", () => !_window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity);
            MainWindow.Settings.Appearance.DisableToolbarAnimation = true;
            var target = new Point(180, 170);
            _window.pointDesktop = target;
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Hold("direct placement after interrupt", () =>
            {
                AtPoint(target, Head.TopLeft, "new placement");
                Check(Idle && _window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity, "previous placement motion survived");
            });
        }

        private async Task HandleHover(bool right)
        {
            await Prepare();
            var settings = MainWindow.Settings.Appearance;
            var original = settings.UnFoldButtonImageType;
            var side = right ? _window.RightSidePanel : _window.LeftSidePanel;
            try
            {
                settings.UnFoldButtonImageType = 2;
                side.ApplySettings();
                await _window.FoldFloatingBar(null, instant: true).WaitAsync(Deadline);
                var stripe = (FrameworkElement)((Border)side.FindName("InnerStripe")).Child;
                var trigger = stripe.Style.Triggers.OfType<DataTrigger>().Single();
                var enter = trigger.EnterActions.OfType<BeginStoryboard>().Single().Storyboard;
                var leave = trigger.ExitActions.OfType<BeginStoryboard>().Single().Storyboard;
                // Drive the shipped timelines on the real stripe; no movement of the user's OS mouse.
                foreach (var transition in new[] { (timeline: enter, from: 0.4, to: 0.85), (timeline: leave, from: 0.85, to: 0.4) })
                {
                    var samples = await Record("animate thin handle", () => Do(() => transition.timeline.Begin(stripe)),
                        () => stripe.Opacity, () => Math.Abs(stripe.Opacity - transition.to) <= 1e-6);
                    Travel(samples, transition.from, transition.to, true, "hover opacity", 0.01);
                    await Hold("final hover opacity", () => Near(transition.to, stripe.Opacity, "final opacity"));
                }
            }
            finally { settings.UnFoldButtonImageType = original; side.ApplySettings(); }
        }

        private Rect ScreenBarRectDip()
        {
            var grid = _window.GridFloatingBarContainer;
            var tl = _window.PointFromScreen(grid.PointToScreen(new Point(0, 0)));
            var br = _window.PointFromScreen(grid.PointToScreen(new Point(grid.ActualWidth, grid.ActualHeight)));
            return new Rect(
                Math.Min(tl.X, br.X), Math.Min(tl.Y, br.Y),
                Math.Abs(br.X - tl.X), Math.Abs(br.Y - tl.Y));
        }

        private Rect ScreenHeadRectDip()
        {
            var head = _window.BorderFloatingBarMoveControls;
            var tl = _window.PointFromScreen(head.PointToScreen(new Point(0, 0)));
            var br = _window.PointFromScreen(head.PointToScreen(new Point(head.ActualWidth, head.ActualHeight)));
            return new Rect(
                Math.Min(tl.X, br.X), Math.Min(tl.Y, br.Y),
                Math.Abs(br.X - tl.X), Math.Abs(br.Y - tl.Y));
        }

        private async Task HorizontalDockAndCenterSnap(ToolbarPosition position, HorizontalToolbarDockEdge dockEdge)
        {
            await Prepare(position);
            var appearance = MainWindow.Settings.Appearance;
            try
            {
                appearance.HorizontalToolbarDockEdge = dockEdge;
                _window.UpdateToolbarDockEdge();
                await Until("horizontal dock settled", () => Idle);

                var homeScreenBar = ScreenBarRectDip();
                var homeScreenHead = ScreenHeadRectDip().TopLeft;
                double screenW = _window.ActualWidth;
                double screenH = _window.ActualHeight;
                if (dockEdge == HorizontalToolbarDockEdge.Top)
                    Check(homeScreenBar.Top < 25, $"{position}/{dockEdge}: expected near top edge, got Bar.Top={homeScreenBar.Top:F1}");
                else
                    Check(homeScreenBar.Bottom > screenH - 120, $"{position}/{dockEdge}: expected near bottom edge, got Bar.Bottom={homeScreenBar.Bottom:F1}");
                Near(screenW / 2.0, homeScreenBar.Left + homeScreenBar.Width / 2.0, $"{position}/{dockEdge}: centered horizontally", 3.0);

                // Drag outside snap zone -> stays at dropped spot and leaves centered mode
                var grab = ScreenHeadRectDip().TopLeft + new Vector(12, 12);
                var farRelease = grab + new Vector(200, dockEdge == HorizontalToolbarDockEdge.Top ? 160 : -160);
                _window.BeginFloatingBarDrag(grab);
                _window.DragFloatingBarTo(farRelease);
                _window.EndFloatingBarDrag(farRelease);
                await Until("horizontal far drag settled", () => Idle);
                Check(!_window._floatingBarCenteredMode, $"{position}/{dockEdge}: far drag stayed in centered mode");

                // Drag back within snap zone -> snaps to configured Top/Bottom center and re-enters centered mode
                var snapGrab = ScreenHeadRectDip().TopLeft + new Vector(12, 12);
                var deltaBack = (homeScreenHead + new Vector(12, 12)) - snapGrab + new Vector(-40, dockEdge == HorizontalToolbarDockEdge.Top ? 35 : -35);
                var snapRelease = snapGrab + deltaBack;
                _window.BeginFloatingBarDrag(snapGrab);
                _window.DragFloatingBarTo(snapRelease);
                _window.EndFloatingBarDrag(snapRelease);
                await Until("horizontal center snap settled", () => Idle);

                AtPoint(homeScreenHead, ScreenHeadRectDip().TopLeft, $"{position}/{dockEdge}: snapped head back to dock center");
                Check(_window._floatingBarCenteredMode, $"{position}/{dockEdge}: did not re-enter centered mode");
            }
            finally
            {
                appearance.HorizontalToolbarDockEdge = HorizontalToolbarDockEdge.Bottom;
            }
        }

        private async Task VerticalDockAndCenterSnap(ToolbarPosition position, VerticalToolbarDockEdge dockEdge)
        {
            await Prepare(position);
            var appearance = MainWindow.Settings.Appearance;
            try
            {
                appearance.VerticalToolbarDockEdge = dockEdge;
                _window.UpdateToolbarDockEdge();
                await Until("vertical dock settled", () => Idle);

                var homeScreenBar = ScreenBarRectDip();
                var homeScreenHead = ScreenHeadRectDip().TopLeft;
                double screenW = _window.ActualWidth;
                double screenH = _window.ActualHeight;
                if (dockEdge == VerticalToolbarDockEdge.Left)
                    Check(homeScreenBar.Left < 25, $"{position}/{dockEdge}: expected near left edge, got Bar.Left={homeScreenBar.Left:F1}");
                else
                    Check(homeScreenBar.Right > screenW - 25, $"{position}/{dockEdge}: expected near right edge, got Bar.Right={homeScreenBar.Right:F1}");
                Near(screenH / 2.0, homeScreenBar.Top + homeScreenBar.Height / 2.0, $"{position}/{dockEdge}: centered vertically", 3.0);

                // Drag outside snap zone -> stays outside centered mode
                var grab = ScreenHeadRectDip().TopLeft + new Vector(12, 12);
                var farRelease = grab + new Vector(dockEdge == VerticalToolbarDockEdge.Left ? 180 : -180, 180);
                _window.BeginFloatingBarDrag(grab);
                _window.DragFloatingBarTo(farRelease);
                _window.EndFloatingBarDrag(farRelease);
                await Until("vertical far drag settled", () => Idle);
                Check(!_window._floatingBarCenteredMode, $"{position}/{dockEdge}: far drag stayed in centered mode");

                // Drag back near vertical center & docked Left/Right edge -> snaps to vertical center
                var snapGrab = ScreenHeadRectDip().TopLeft + new Vector(12, 12);
                var deltaBack = (homeScreenHead + new Vector(12, 12)) - snapGrab + new Vector(dockEdge == VerticalToolbarDockEdge.Left ? 35 : -35, -50);
                var snapRelease = snapGrab + deltaBack;
                _window.BeginFloatingBarDrag(snapGrab);
                _window.DragFloatingBarTo(snapRelease);
                _window.EndFloatingBarDrag(snapRelease);
                await Until("vertical center snap settled", () => Idle);

                AtPoint(homeScreenHead, ScreenHeadRectDip().TopLeft, $"{position}/{dockEdge}: snapped head back to vertical center");
                Check(_window._floatingBarCenteredMode, $"{position}/{dockEdge}: did not re-enter centered mode");

                // Mode switch in snapped vertical centered mode preserves vertical center
                double expectedCenterY = ScreenBarRectDip().Top + ScreenBarRectDip().Height / 2.0;
                _window.SetAnnotationModeFromAutomation(true);
                await Until("vertical pen expand settled", () => Idle);
                var expandedBar = ScreenBarRectDip();
                Near(expectedCenterY, expandedBar.Top + expandedBar.Height / 2.0, $"{position}/{dockEdge}: Pen mode drifted vertical center", 2.5);
            }
            finally
            {
                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Right;
            }
        }

        private async Task VerticalFlippedCenterSnap()
        {
            await Prepare(ToolbarPosition.Top);
            var appearance = MainWindow.Settings.Appearance;
            bool prevAutoFlip = appearance.AutoFlipWhenSpaceInsufficient;
            bool prevFlipBack = appearance.AutoFlipBackWhenSpaceSufficient;
            try
            {
                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Left;
                appearance.AutoFlipWhenSpaceInsufficient = true;
                appearance.AutoFlipBackWhenSpaceSufficient = false;
                _window.UpdateToolbarDockEdge();
                await Until("vertical flipped setup settled", () => Idle);

                double screenH = _window.ActualHeight;
                var homeBar = ScreenBarRectDip();

                // Drag to top edge so handle flips from bottom to top (headAtEnd: true -> false)
                var headNow = ScreenHeadRectDip().TopLeft;
                var grab = headNow + new Vector(12, 12);
                var topEdgeRelease = grab + new Vector(0, 12 - headNow.Y);
                _window.BeginFloatingBarDrag(grab);
                _window.DragFloatingBarTo(topEdgeRelease);
                _window.EndFloatingBarDrag(topEdgeRelease);
                await Until("vertical flip settled", () => Idle);

                // Drag back near Left vertical center; keep flipped head at top while re-entering centered mode
                var backHeadNow = ScreenHeadRectDip().TopLeft;
                var backGrab = backHeadNow + new Vector(12, 12);
                double targetCenterTop = (screenH - homeBar.Height) / 2.0;
                var backRelease = backGrab + new Vector(20 - backHeadNow.X, (targetCenterTop + 30) - backHeadNow.Y);
                _window.BeginFloatingBarDrag(backGrab);
                _window.DragFloatingBarTo(backRelease);
                _window.EndFloatingBarDrag(backRelease);
                await Until("vertical flipped center snap settled", () => Idle);

                var snappedBar = ScreenBarRectDip();
                Check(_window._floatingBarCenteredMode, "flipped vertical toolbar failed to re-enter centered mode");
                Near(screenH / 2.0, snappedBar.Top + snappedBar.Height / 2.0, "flipped vertical toolbar center Y", 2.5);
                Check(snappedBar.Left < 25, $"flipped vertical toolbar did not snap to Left dock: Bar.Left={snappedBar.Left:F1}");
            }
            finally
            {
                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Right;
                appearance.AutoFlipWhenSpaceInsufficient = prevAutoFlip;
                appearance.AutoFlipBackWhenSpaceSufficient = prevFlipBack;
            }
        }

        private async Task DockPopupPlacementFollowsEdge()
        {
            await Prepare(ToolbarPosition.Right);
            var appearance = MainWindow.Settings.Appearance;
            try
            {
                var callback = _window.BorderTools.CustomPopupPlacementCallback;
                Check(callback != null, "BorderTools CustomPopupPlacementCallback is null");
                var popupSize = new Size(200, 120);
                var targetSize = new Size(44, 44);

                appearance.HorizontalToolbarDockEdge = HorizontalToolbarDockEdge.Bottom;
                var bottomFirst = callback(popupSize, targetSize, default)[0];
                Check(bottomFirst.Point.Y < 0, $"Bottom dock primary popup should open above: Y={bottomFirst.Point.Y}");

                appearance.HorizontalToolbarDockEdge = HorizontalToolbarDockEdge.Top;
                var topFirst = callback(popupSize, targetSize, default)[0];
                Check(topFirst.Point.Y >= targetSize.Height, $"Top dock primary popup should open below: Y={topFirst.Point.Y}");

                appearance.ToolbarPosition = ToolbarPosition.Top;
                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Right;
                var rightFirst = callback(popupSize, targetSize, default)[0];
                Check(rightFirst.Point.X < 0, $"Right dock primary popup should open left: X={rightFirst.Point.X}");

                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Left;
                var leftFirst = callback(popupSize, targetSize, default)[0];
                Check(leftFirst.Point.X >= targetSize.Width, $"Left dock primary popup should open right: X={leftFirst.Point.X}");
            }
            finally
            {
                appearance.ToolbarPosition = ToolbarPosition.Right;
                appearance.HorizontalToolbarDockEdge = HorizontalToolbarDockEdge.Bottom;
                appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Right;
            }
        }
    }
}
