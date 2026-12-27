using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private readonly struct ScreenFrameSample
        {
            public readonly Rect BarScreenPx;
            public readonly Point HeadCenterPx;
            public readonly int WinX, WinY, WinW, WinH;
            public readonly double ShiftX, ShiftY;
            public readonly bool ViewboxTransformIdentity;
            public readonly double BarLocalTop;
            public readonly double SquareW, SquareH, SquareOpacity;

            public ScreenFrameSample(
                Rect barScreenPx, Point headCenterPx,
                int winX, int winY, int winW, int winH,
                double shiftX, double shiftY,
                bool viewboxTransformIdentity, double barLocalTop,
                double squareW, double squareH, double squareOpacity)
            {
                BarScreenPx = barScreenPx;
                HeadCenterPx = headCenterPx;
                WinX = winX;
                WinY = winY;
                WinW = winW;
                WinH = winH;
                ShiftX = shiftX;
                ShiftY = shiftY;
                ViewboxTransformIdentity = viewboxTransformIdentity;
                BarLocalTop = barLocalTop;
                SquareW = squareW;
                SquareH = squareH;
                SquareOpacity = squareOpacity;
            }
        }

        private ScreenFrameSample SampleScreen(Border optionalSquare = null)
        {
            var win = _window.FloatingToolbarWindowInstance;
            win.TryGetBarWindowRectPx(out int wx, out int wy, out int ww, out int wh);

            var grid = _window.GridFloatingBarContainer;
            var tl = grid.PointToScreen(new Point(0, 0));
            var br = grid.PointToScreen(new Point(grid.ActualWidth, grid.ActualHeight));
            var barRect = new Rect(
                Math.Min(tl.X, br.X), Math.Min(tl.Y, br.Y),
                Math.Abs(br.X - tl.X), Math.Abs(br.Y - tl.Y));

            var head = _window.BorderFloatingBarMoveControls;
            var headCenter = head.PointToScreen(new Point(head.ActualWidth / 2.0, head.ActualHeight / 2.0));

            double sx = 0, sy = 0;
            if (grid.RenderTransform is TranslateTransform tt)
            {
                sx = tt.X;
                sy = tt.Y;
            }

            bool vbIdentity = _window.ViewboxFloatingBar.RenderTransform == null
                || _window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity;

            double sqW = optionalSquare?.ActualWidth ?? 0;
            double sqH = optionalSquare?.ActualHeight ?? 0;
            double sqOp = optionalSquare != null && optionalSquare.IsVisible ? optionalSquare.Opacity : 0;

            return new ScreenFrameSample(
                barRect, headCenter, wx, wy, ww, wh,
                sx, sy, vbIdentity, _window.ViewboxFloatingBar.Margin.Top,
                sqW, sqH, sqOp);
        }

        private static void AssertZeroHwndChanges(IReadOnlyList<ScreenFrameSample> samples, string label)
        {
            var first = samples[0];
            int moves = 0, resizes = 0;
            foreach (var s in samples)
            {
                if (s.WinX != first.WinX || s.WinY != first.WinY) moves++;
                if (s.WinW != first.WinW || s.WinH != first.WinH) resizes++;
            }
            Check(moves == 0 && resizes == 0,
                $"{label}: HWND changed during animation! moves={moves} resizes={resizes} " +
                $"start=({first.WinX},{first.WinY} {first.WinW}x{first.WinH}) " +
                $"end=({samples[^1].WinX},{samples[^1].WinY} {samples[^1].WinW}x{samples[^1].WinH})");
        }

        private async Task FlickerAuditCases()
        {
            await Case("flicker: centered Mouse <-> Pen (scale 1.0) zero HWND churn and <=2px center drift", () => FlickerCenteredModeSwitch(1.0));
            await Case("flicker: centered Mouse <-> Pen (scale 0.8) zero HWND churn and <=2px center drift", () => FlickerCenteredModeSwitch(0.8));
            await Case("flicker: vertical (Top) centered Mouse <-> Pen zero HWND churn and <=2px vertical drift", FlickerVerticalCenteredModeSwitch);
            await Case("flicker: centered head collapse and expand zero HWND churn and pinned handle", FlickerCenteredHeadToggle);
            await Case("flicker: flipped (head at end) Mouse <-> Pen zero HWND churn and pinned handle", FlickerFlippedModeSwitch);
            await Case("flicker: flipped (head at end) head collapse and expand pinned handle", FlickerFlippedHeadToggle);
            await Case("flicker: head collapse/expand moves components into and out of drag handle (left, right, custom reversed)", FlickerHeadFoldComponentTrajectory);
            await Case("flicker: mode switch moves annotation components out of and back to Clear neighbor", FlickerModeSwitchNeighborTrajectory);
            await Case("flicker: opacity fade matches single-power Inkeys curves without nested squaring", FlickerInkeysOpacityCurves);
            await Case("flicker: Left and Top animations have zero layout-rounding sawtooth and use Animated text hinting", FlickerLeftTopTextStability);
            await Case("flicker: AutoFlipBackWhenSpaceSufficient defaults false and controls flip-back on real toolbar", FlickerAutoFlipBackSettingBehavior);
            await Case("flicker: drag-to-edge flip while collapsed, mid-expand, or after Pen expand has zero flash and full animation", FlickerDragFlipWhileCollapsedOrAnimating);
            await Case("flicker: continuous keyframe side-switch zero HWND churn and pinned handle", FlickerKeyframeSideSwitch);
            await Case("flicker: rigid HWND spring fold and unfold without RenderTransform clipping", FlickerRigidWindowSpringFold);
            await Case("flicker: mid-flight reversal Mouse -> Pen -> Mouse continuous and clean", FlickerMidFlightReversal);
        }

        private async Task FlickerVerticalCenteredModeSwitch()
        {
            await Prepare(ToolbarPosition.Top, animated: true, scale: 1.0);
            var gestureSquare = SurroundingSegment(View("gesture"));
            var start = SampleScreen(gestureSquare);
            double expectedCenterY = start.BarScreenPx.Top + start.BarScreenPx.Height / 2.0;

            foreach (bool enterPen in new[] { true, false })
            {
                var samples = await Record("flicker-vertical-mode",
                    () => Do(() => _window.SetAnnotationModeFromAutomation(enterPen)),
                    () => SampleScreen(gestureSquare),
                    () => Idle);

                AssertZeroHwndChanges(samples, $"vertical Top pen={enterPen}");
                double maxDrift = samples.Max(s => Math.Abs((s.BarScreenPx.Top + s.BarScreenPx.Height / 2.0) - expectedCenterY));
                Check(maxDrift <= 2.5, $"vertical Top pen={enterPen}: screen Y center drifted {maxDrift:F2}px");
                Near(0, samples[^1].ShiftY, "terminal vertical shiftY", 0.05);
            }
        }

        private async Task FlickerCenteredModeSwitch(double scale)
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: scale);
            var gestureSquare = SurroundingSegment(View("gesture"));
            var start = SampleScreen(gestureSquare);
            double expectedCenterX = start.BarScreenPx.Left + start.BarScreenPx.Width / 2.0;

            foreach (bool enterPen in new[] { true, false })
            {
                var samples = await Record("flicker-centered-mode",
                    () => Do(() => _window.SetAnnotationModeFromAutomation(enterPen)),
                    () => SampleScreen(gestureSquare),
                    () => Idle);

                AssertZeroHwndChanges(samples, $"centered scale={scale} pen={enterPen}");

                double maxDrift = samples.Max(s => Math.Abs((s.BarScreenPx.Left + s.BarScreenPx.Width / 2.0) - expectedCenterX));
                Check(maxDrift <= 2.5,
                    $"centered scale={scale} pen={enterPen}: screen center drifted {maxDrift:F2}px (expected <= 2.5px)");

                // 方形胶囊在淡入/淡出中途必须保持正方形，不得被压扁
                foreach (var s in samples.Where(x => x.SquareOpacity > 0.05 && x.SquareOpacity < 0.95))
                {
                    Near(s.SquareW, s.SquareH, "square stays square during fade", 1.0);
                }

                // 落定后整栏完全落在 HWND 内、无残余 Transform、无负边距
                var end = samples[^1];
                Check(end.BarScreenPx.Left >= end.WinX - 1 && end.BarScreenPx.Right <= end.WinX + end.WinW + 1,
                    $"bar clipped by HWND: bar=[{end.BarScreenPx.Left:F1},{end.BarScreenPx.Right:F1}] win=[{end.WinX},{end.WinX + end.WinW}]");
                Near(0, end.ShiftX, "terminal GridFloatingBarContainer shiftX", 0.05);
                Check(NoNegativeMargin(gestureSquare.Margin), $"negative margin left on gesture square: {gestureSquare.Margin}");
            }
        }

        private async Task FlickerCenteredHeadToggle()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            var start = SampleScreen();
            double pinnedHeadX = start.HeadCenterPx.X;

            // 居中态点击把手收起：把手原地不动，内容折入把手
            var collapseSamples = await Record("flicker-head-collapse",
                () => Do(ToggleHead),
                () => SampleScreen(),
                () => Idle);

            AssertZeroHwndChanges(collapseSamples, "centered head collapse");
            double collapseDrift = collapseSamples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedHeadX));
            Check(collapseDrift <= 2.5, $"centered head collapse drifted handle by {collapseDrift:F2}px");
            Check(ToolbarRegistry.IsContentCollapsedByUser, "content should be collapsed");

            // 再次点击把手展开：把手原地不动，展开落定后自动恢复居中模式
            var expandSamples = await Record("flicker-head-expand",
                () => Do(ToggleHead),
                () => SampleScreen(),
                () => Idle);

            AssertZeroHwndChanges(expandSamples, "centered head expand");
            double expandDrift = expandSamples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedHeadX));
            Check(expandDrift <= 2.5, $"centered head expand drifted handle by {expandDrift:F2}px");
            Check(!ToolbarRegistry.IsContentCollapsedByUser, "content should be expanded");
            Check(_window._floatingBarCenteredMode, "centered mode should be restored after head re-expand");
        }

        private async Task FlickerFlippedModeSwitch()
        {
            // Left 预设：把手在最右端（headAtEnd = true），退出居中态模拟停靠右侧边缘
            await Prepare(ToolbarPosition.Left, animated: true, scale: 1.0);
            _window._floatingBarCenteredMode = false;
            var start = SampleScreen();
            double pinnedHeadX = start.HeadCenterPx.X;

            foreach (bool enterPen in new[] { true, false })
            {
                var samples = await Record("flicker-flipped-mode",
                    () => Do(() => _window.SetAnnotationModeFromAutomation(enterPen)),
                    () => SampleScreen(),
                    () => Idle);

                AssertZeroHwndChanges(samples, $"flipped pen={enterPen}");
                double maxDrift = samples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedHeadX));
                Check(maxDrift <= 2.5, $"flipped pen={enterPen}: handle drifted {maxDrift:F2}px");
                Near(0, samples[^1].ShiftX, "terminal shiftX", 0.05);
            }
        }

        private async Task FlickerFlippedHeadToggle()
        {
            await Prepare(ToolbarPosition.Left, animated: true, scale: 1.0);
            _window._floatingBarCenteredMode = false;
            var start = SampleScreen();
            double pinnedHeadX = start.HeadCenterPx.X;

            foreach (string phase in new[] { "collapse", "expand" })
            {
                var samples = await Record("flicker-flipped-head-" + phase,
                    () => Do(ToggleHead),
                    () => SampleScreen(),
                    () => Idle);

                AssertZeroHwndChanges(samples, $"flipped head {phase}");
                double maxDrift = samples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedHeadX));
                Check(maxDrift <= 2.5, $"flipped head {phase}: handle drifted {maxDrift:F2}px");
                Near(0, samples[^1].ShiftX, "terminal shiftX", 0.05);
            }
        }

        private async Task FlickerHeadFoldComponentTrajectory()
        {
            var prevReverse = MainWindow.Settings.Appearance.ReverseToolbarContent;
            try
            {
                // 验证左把手默认排序、右把手镜像排序、以及自定义反转排序下：
                // 点击拖拽图标收起时组件都向拖拽图标移动并消失，展开时都从拖拽图标飞出到各自槽位。
                foreach (var cfg in new[]
                {
                    (pos: ToolbarPosition.Right, reverse: false, name: "Right-default"),
                    (pos: ToolbarPosition.Left, reverse: false, name: "Left-flipped"),
                    (pos: ToolbarPosition.Right, reverse: true, name: "Right-custom-reversed")
                })
                {
                    MainWindow.Settings.Appearance.ReverseToolbarContent = cfg.reverse;
                    await Prepare(cfg.pos, animated: true, scale: 1.0);
                    if (cfg.pos == ToolbarPosition.Left) _window._floatingBarCenteredMode = false;

                    var head = _window.BorderFloatingBarMoveControls;
                    var tracked = new[] { View("pen"), View("clear"), View("whiteboard"), View("fold") };
                    double HeadCenterX() => head.PointToScreen(new Point(head.ActualWidth / 2.0, head.ActualHeight / 2.0)).X;
                    double ItemDist(FrameworkElement el)
                    {
                        var c = el.PointToScreen(new Point(el.ActualWidth / 2.0, el.ActualHeight / 2.0));
                        return Math.Abs(c.X - HeadCenterX());
                    }

                    // 找一个离把手足够远的组件（自定义反转后 pen/fold 位置会互换，取距离最大的那一个；忽略因 HasInkOnly 等规则隐藏的组件）
                    var farItem = tracked.Where(el => el.IsVisible && el.ActualWidth > 0 && el.ActualHeight > 0).OrderByDescending(ItemDist).First();
                    double startDist = ItemDist(farItem);
                    Check(startDist > 150.0, $"{cfg.name}: expected a far item >150px from handle, got {startDist:F1}");

                    // 1) 点击拖拽把手收起：采样组件在可见退场帧中到把手的屏幕距离
                    var collapseDists = new List<double>();
                    void SampleCollapse()
                    {
                        if (farItem.IsVisible && farItem.Opacity > 0.02)
                            collapseDists.Add(ItemDist(farItem));
                    }
                    ToolbarRegistry.ExtentFrame += SampleCollapse;
                    try
                    {
                        await Record($"traj-collapse-{cfg.name}",
                            () => Do(ToggleHead),
                            () => { SampleCollapse(); return SampleScreen(); },
                            () => Idle);
                    }
                    finally
                    {
                        ToolbarRegistry.ExtentFrame -= SampleCollapse;
                    }

                    Check(collapseDists.Count >= 3, $"{cfg.name}: collapse captured too few visible frames ({collapseDists.Count})");
                    double minCollapseDist = collapseDists.Min();
                    Check(minCollapseDist < startDist * 0.45,
                        $"{cfg.name}: collapsing component did not move toward drag handle! startDist={startDist:F1}, minDist={minCollapseDist:F1}");

                    // 2) 再次点击拖拽把手展开：组件必须从靠近把手处飞出到最终槽位
                    var expandDists = new List<double>();
                    void SampleExpand()
                    {
                        if (farItem.IsVisible && farItem.Opacity > 0.01)
                            expandDists.Add(ItemDist(farItem));
                    }
                    ToolbarRegistry.ExtentFrame += SampleExpand;
                    try
                    {
                        await Record($"traj-expand-{cfg.name}",
                            () => Do(ToggleHead),
                            () => { SampleExpand(); return SampleScreen(); },
                            () => Idle);
                    }
                    finally
                    {
                        ToolbarRegistry.ExtentFrame -= SampleExpand;
                    }

                    Check(expandDists.Count >= 3, $"{cfg.name}: expand captured too few visible frames ({expandDists.Count})");
                    double firstExpandDist = expandDists.Take(3).Min();
                    double finalDist = ItemDist(farItem);
                    Check(firstExpandDist < finalDist * 0.55,
                        $"{cfg.name}: expanding component did not emerge from drag handle! firstDist={firstExpandDist:F1}, finalDist={finalDist:F1}");
                    Near(startDist, finalDist, $"{cfg.name}: restored item distance", 2.0);
                }
            }
            finally
            {
                MainWindow.Settings.Appearance.ReverseToolbarContent = prevReverse;
            }
        }

        private async Task FlickerModeSwitchNeighborTrajectory()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            // builtin.clear 默认带 HasInkOnly 规则，画布有墨迹时才显示为真实邻位。
            var dummyStroke = new System.Windows.Ink.Stroke(new System.Windows.Input.StylusPointCollection
            {
                new System.Windows.Input.StylusPoint(100, 100),
                new System.Windows.Input.StylusPoint(140, 120)
            });
            _window.inkCanvas.Strokes.Add(dummyStroke);
            _window.UpdateToolbarComponentVisibility();
            try
            {
                var clear = View("clear");
                var eraser = View("eraser");
                await Until("clear visible with ink", () => Idle && clear.IsVisible);

                double CenterX(FrameworkElement el) => el.PointToScreen(new Point(el.ActualWidth / 2.0, el.ActualHeight / 2.0)).X;

                // 鼠标 → 批注：面积擦应从“清空”附近冒出，而不是从最左侧拖动把手冒出
                var enterDistsToClear = new List<double>();
                void SampleEnter()
                {
                    if (eraser.IsVisible && eraser.Opacity > 0.01)
                        enterDistsToClear.Add(Math.Abs(CenterX(eraser) - CenterX(clear)));
                }
                ToolbarRegistry.ExtentFrame += SampleEnter;
                try
                {
                    await Record("traj-mode-enter",
                        () => Do(() => _window.SetAnnotationModeFromAutomation(true)),
                        () => { SampleEnter(); return SampleScreen(); },
                        () => Idle);
                }
                finally
                {
                    ToolbarRegistry.ExtentFrame -= SampleEnter;
                }

                double finalDistToClear = Math.Abs(CenterX(eraser) - CenterX(clear));
                Check(enterDistsToClear.Count >= 2, $"mode enter captured too few frames ({enterDistsToClear.Count})");
                Check(enterDistsToClear[0] < finalDistToClear * 0.75,
                    $"eraser did not emerge from Clear neighbor: firstDist={enterDistsToClear[0]:F1}, finalDist={finalDistToClear:F1}");

                // 批注 → 鼠标：面积擦应退回“清空”附近后消失
                var exitDistsToClear = new List<double>();
                void SampleExit()
                {
                    if (eraser.IsVisible && eraser.Opacity > 0.02)
                        exitDistsToClear.Add(Math.Abs(CenterX(eraser) - CenterX(clear)));
                }
                ToolbarRegistry.ExtentFrame += SampleExit;
                try
                {
                    await Record("traj-mode-exit",
                        () => Do(() => _window.SetAnnotationModeFromAutomation(false)),
                        () => { SampleExit(); return SampleScreen(); },
                        () => Idle);
                }
                finally
                {
                    ToolbarRegistry.ExtentFrame -= SampleExit;
                }

                Check(exitDistsToClear.Count >= 2, $"mode exit captured too few frames ({exitDistsToClear.Count})");
                Check(exitDistsToClear.Min() < finalDistToClear * 0.45,
                    $"eraser did not return to Clear neighbor on exit: startDist={finalDistToClear:F1}, minDist={exitDistsToClear.Min():F1}");
            }
            finally
            {
                _window.inkCanvas.Strokes.Remove(dummyStroke);
                _window.UpdateToolbarComponentVisibility();
            }
        }

        private async Task FlickerInkeysOpacityCurves()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            var pen = View("pen");
            var mainCapsule = SurroundingSegment(pen);
            var gesture = View("gesture");
            var gestureSquare = SurroundingSegment(gesture);

            double baseCapsuleBgOp = mainCapsule.Background?.Opacity ?? 1.0;
            double baseSquareBgOp = gestureSquare.Background?.Opacity ?? 1.0;

            // 1) 点击拖拽把手收纳：多组件胶囊 Border.Opacity 必须保持 1.0（只淡化背景画刷与按钮自身，杜绝 pct² 双重乘法）
            bool sawMidFade = false;
            double minBorderOpacityDuringFold = 1.0;
            double minBgBrushOpacityDuringFold = 1.0;
            void SampleFoldOpacity()
            {
                if (mainCapsule.IsVisible)
                {
                    if (mainCapsule.Opacity < minBorderOpacityDuringFold) minBorderOpacityDuringFold = mainCapsule.Opacity;
                    double bgFactor = baseCapsuleBgOp > 0.001
                        ? (mainCapsule.Background?.Opacity ?? baseCapsuleBgOp) / baseCapsuleBgOp
                        : 1.0;
                    if (bgFactor < minBgBrushOpacityDuringFold) minBgBrushOpacityDuringFold = bgFactor;

                    if (pen.IsVisible && pen.Opacity > 0.15 && pen.Opacity < 0.85)
                    {
                        Near(bgFactor, pen.Opacity, "capsule surface and inner button share single-power fold curve", 0.05);
                        sawMidFade = true;
                    }
                }
            }
            ToolbarRegistry.ExtentFrame += SampleFoldOpacity;
            try
            {
                await Record("opacity-fold", () => Do(ToggleHead), () => { SampleFoldOpacity(); return SampleScreen(); }, () => Idle);
            }
            finally
            {
                ToolbarRegistry.ExtentFrame -= SampleFoldOpacity;
            }
            Check(sawMidFade, "fold did not sample mid-fade button opacity");
            Near(1.0, minBorderOpacityDuringFold, "multi-item capsule Border.Opacity must stay 1.0 to avoid pct^2 squaring", 0.001);
            Check(minBgBrushOpacityDuringFold < 0.85, $"capsule surface brush did not fade during fold: min={minBgBrushOpacityDuringFold:F3}");

            // 展开复原并确认画刷透明度完整恢复
            await Record("opacity-unfold", () => Do(ToggleHead), () => SampleScreen(), () => Idle);
            Near(1.0, mainCapsule.Opacity, "restored capsule opacity", 0.001);
            Near(baseCapsuleBgOp, mainCapsule.Background?.Opacity ?? baseCapsuleBgOp, "restored capsule background opacity", 0.001);

            // 2) 模式切换（鼠标 ↔ 批注）：独立方形的背景、边框与图标渲染透明度保持一致（√p × √p = p）
            bool sawSquareSplit = false;
            void SampleSquareSplit()
            {
                if (gestureSquare.IsVisible && gestureSquare.Opacity > 0.15 && gestureSquare.Opacity < 0.90)
                {
                    double bgFactor = baseSquareBgOp > 0.001
                        ? (gestureSquare.Background?.Opacity ?? baseSquareBgOp) / baseSquareBgOp
                        : 1.0;
                    Near(gestureSquare.Opacity, gesture.Opacity, "square border and inner icon share sqrt(p)", 0.05);
                    Near(gestureSquare.Opacity, bgFactor, "square background brush shares sqrt(p)", 0.05);
                    sawSquareSplit = true;
                }
            }
            ToolbarRegistry.ExtentFrame += SampleSquareSplit;
            try
            {
                await Record("opacity-pen-enter", () => Do(() => _window.SetAnnotationModeFromAutomation(true)),
                    () => { SampleSquareSplit(); return SampleScreen(); }, () => Idle);
                await Record("opacity-pen-exit", () => Do(() => _window.SetAnnotationModeFromAutomation(false)),
                    () => { SampleSquareSplit(); return SampleScreen(); }, () => Idle);
            }
            finally
            {
                ToolbarRegistry.ExtentFrame -= SampleSquareSplit;
            }
            Check(sawSquareSplit, "separate square did not sample mid-fade sqrt(p) split");
            Near(1.0, gestureSquare.Opacity, "restored square opacity", 0.001);
            Near(baseSquareBgOp, gestureSquare.Background?.Opacity ?? baseSquareBgOp, "restored square background opacity", 0.001);
        }

        private async Task FlickerLeftTopTextStability()
        {
            foreach (var pos in new[] { ToolbarPosition.Left, ToolbarPosition.Top })
            {
                bool vertical = pos == ToolbarPosition.Top;
                await Prepare(pos, animated: true, scale: 1.0);
                Check(!_window.ViewboxFloatingBar.UseLayoutRounding && !_window.GridFloatingBarContainer.UseLayoutRounding,
                    $"{pos}: ViewboxFloatingBar/GridFloatingBarContainer UseLayoutRounding must be false to prevent layout-rounding sawtooth");

                // 1) 非居中态（把手钉死在右/下端）：鼠标 ↔ 批注切换期间，靠近把手的“鼠标”按钮文字在窗口内必须纹丝不动（精确亚像素）
                _window._floatingBarCenteredMode = false;
                var win = _window.FloatingToolbarWindowInstance;
                var cursorBtn = (Ink_Canvas.Controls.ToolbarImageButton)View("cursor");
                var label = cursorBtn.LabelTextBlockControl;
                Check(label != null, $"{pos}: cursor LabelTextBlock missing");

                // 用 TransformToAncestor 读取真实浮点亚像素坐标（PointToScreen 会经 Win32 POINT 截断为整数）
                double ReadLabelAxisDip()
                {
                    var pt = label.TransformToAncestor(win)
                        .Transform(new Point(label.ActualWidth / 2.0, label.ActualHeight / 2.0));
                    return vertical ? pt.Y : pt.X;
                }

                double pinnedLabelAxis = ReadLabelAxisDip();
                bool sawAnimatedHinting = false;
                void TrackHinting()
                {
                    if (TextOptions.GetTextHintingMode(label) == TextHintingMode.Animated)
                        sawAnimatedHinting = true;
                }

                foreach (bool enterPen in new[] { true, false })
                {
                    ToolbarRegistry.ExtentFrame += TrackHinting;
                    List<double> uncenteredAxes;
                    try
                    {
                        uncenteredAxes = await Record($"text-uncentered-{pos}-pen{enterPen}",
                            () => Do(() => _window.SetAnnotationModeFromAutomation(enterPen)),
                            () => ReadLabelAxisDip(),
                            () => Idle);
                    }
                    finally
                    {
                        ToolbarRegistry.ExtentFrame -= TrackHinting;
                    }

                    double maxTextDrift = uncenteredAxes.Max(v => Math.Abs(v - pinnedLabelAxis));
                    Check(maxTextDrift <= 0.15,
                        $"{pos} uncentered pen={enterPen}: stationary cursor text drifted {maxTextDrift:F3} DIP "
                        + $"(pinned={pinnedLabelAxis:F3}, range={uncenteredAxes.Min():F3}..{uncenteredAxes.Max():F3})");
                }

                Check(sawAnimatedHinting, $"{pos}: TextHintingMode.Animated did not inherit onto LabelTextBlock during animation");
                Check(TextOptions.GetTextHintingMode(label) == TextHintingMode.Auto,
                    $"{pos}: TextHintingMode on LabelTextBlock was not restored to Auto after settle");

                // 2) 居中态：鼠标 → 批注与批注 → 鼠标过程中“鼠标”按钮文字在到峰值前严格单调（零锯齿反转）
                await Prepare(pos, animated: true, scale: 1.0);
                cursorBtn = (Ink_Canvas.Controls.ToolbarImageButton)View("cursor");
                label = cursorBtn.LabelTextBlockControl;
                foreach (bool enterPen in new[] { true, false })
                {
                    var centeredAxes = await Record($"text-centered-{pos}-pen{enterPen}",
                        () => Do(() => _window.SetAnnotationModeFromAutomation(enterPen)),
                        () => ReadLabelAxisDip(),
                        () => Idle);

                    double overallSign = Math.Sign(centeredAxes[^1] - centeredAxes[0]);
                    if (overallSign != 0)
                    {
                        int peakIdx = 0;
                        double bestProj = double.NegativeInfinity;
                        for (int i = 0; i < centeredAxes.Count; i++)
                        {
                            double proj = (centeredAxes[i] - centeredAxes[0]) * overallSign;
                            if (proj > bestProj)
                            {
                                bestProj = proj;
                                peakIdx = i;
                            }
                        }

                        double maxReversal = 0.0;
                        int revIdx = -1;
                        for (int i = 1; i <= peakIdx; i++)
                        {
                            double step = (centeredAxes[i] - centeredAxes[i - 1]) * overallSign;
                            if (step < -maxReversal)
                            {
                                maxReversal = -step;
                                revIdx = i;
                            }
                        }
                        Check(maxReversal <= 0.05,
                            $"{pos} centered pen={enterPen}: cursor text had backward sawtooth reversal {maxReversal:F3} DIP at frame {revIdx}/{peakIdx}");
                    }
                }
            }
        }

        private async Task FlickerAutoFlipBackSettingBehavior()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            var appearance = MainWindow.Settings.Appearance;
            bool prevAutoFlip = appearance.AutoFlipWhenSpaceInsufficient;
            bool prevFlipBack = appearance.AutoFlipBackWhenSpaceSufficient;
            try
            {
                appearance.AutoFlipWhenSpaceInsufficient = true;
                appearance.AutoFlipBackWhenSpaceSufficient = false;
                _window._floatingBarCenteredMode = false;

                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var shouldFlip = typeof(MainWindow).GetMethod("ShouldFlipFloatingBarHead", flags);
                var setPlacement = typeof(MainWindow).GetMethod("SetFloatingBarHeadPlacement", flags);
                var refreshCache = typeof(MainWindow).GetMethod("RefreshFloatingBarSizeCache", flags);
                var screenWidth = (double)typeof(MainWindow).GetMethod("GetFloatingBarScreenWidth", flags)
                    .Invoke(_window, new object[] { true });
                refreshCache.Invoke(_window, new object[] { true });

                // 右边缘空间不足 -> 触发翻转
                Check((bool)shouldFlip.Invoke(_window, new object[] { screenWidth - 60, false }),
                    "must flip when right edge space is insufficient");

                // 模拟已翻到把手在右端（headAtEnd=true），拖回屏幕中央（空间充足）：默认关闭自动翻回时不应翻回
                setPlacement.Invoke(_window, new object[] { true, true });
                refreshCache.Invoke(_window, new object[] { true });
                Check(!(bool)shouldFlip.Invoke(_window, new object[] { screenWidth / 2.0, false }),
                    "must NOT flip back in center when AutoFlipBackWhenSpaceSufficient is false");

                // 拖到左边缘空间不足 -> 仍必须翻转
                Check((bool)shouldFlip.Invoke(_window, new object[] { 10.0, false }),
                    "must still flip when opposite edge lacks space");

                // 翻转状态且关闭自动翻回时，把工具栏拖回底部中央附近必须能正常吸附进入居中模式，同时保持已翻转方向
                var dragBegin = typeof(MainWindow).GetMethod("BeginFloatingBarDrag", flags);
                var dragMove = typeof(MainWindow).GetMethod("DragFloatingBarTo", flags);
                var getHeadLeft = typeof(MainWindow).GetMethod("GetCurrentFloatingBarHeadLeft", flags);
                var getHeadAtEndProp = typeof(MainWindow).GetProperty("FloatingBarHeadAtEnd", flags);
                double barWidth = _window.ViewboxFloatingBar.ActualWidth;
                double centerBarLeft = (screenWidth - barWidth) / 2.0;
                double targetHeadLeft = centerBarLeft + Math.Max(0, barWidth - 58.0);
                double curHeadLeft = (double)getHeadLeft.Invoke(_window, null);
                var dragStartPt = new Point(curHeadLeft + 29, _window.FloatingBarTargetMargin.Top + 29);
                dragBegin.Invoke(_window, new object[] { dragStartPt, (Point?)_window.PointToScreen(dragStartPt) });
                var dragCenterPt = new Point(targetHeadLeft + 29 + 20, dragStartPt.Y);
                dragMove.Invoke(_window, new object[] { dragCenterPt, (Point?)_window.PointToScreen(dragCenterPt) });
                await Record("flipped-center-snap",
                    () => Do(() => _window.EndFloatingBarDrag(dragCenterPt)),
                    () => SampleScreen(),
                    () => Idle);

                Check(_window._floatingBarCenteredMode,
                    "flipped toolbar dragged back to bottom-center must snap into centered mode when AutoFlipBackWhenSpaceSufficient is false");
                Check((bool)getHeadAtEndProp.GetValue(_window),
                    "flipped toolbar must keep its flipped direction after snapping to center");

                // 开启「空间充足时自动翻回」后，在屏幕中央应自动翻回预设方向
                appearance.AutoFlipBackWhenSpaceSufficient = true;
                Check((bool)shouldFlip.Invoke(_window, new object[] { screenWidth / 2.0, false }),
                    "must flip back in center when AutoFlipBackWhenSpaceSufficient is true");
            }
            finally
            {
                appearance.AutoFlipWhenSpaceInsufficient = prevAutoFlip;
                appearance.AutoFlipBackWhenSpaceSufficient = prevFlipBack;
            }
        }

        private async Task FlickerDragFlipWhileCollapsedOrAnimating()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var tryStartFlip = typeof(MainWindow).GetMethod("TryStartFloatingBarHeadFlipAnimation", flags);
            var placeAfterToggle = typeof(MainWindow).GetMethod("PlaceFloatingBarAfterHeadToggle", flags);
            var getScreenWidth = typeof(MainWindow).GetMethod("GetFloatingBarScreenWidth", flags);
            var getHeadLeft = typeof(MainWindow).GetMethod("GetCurrentFloatingBarHeadLeft", flags);
            var getHeadAtEndProp = typeof(MainWindow).GetProperty("FloatingBarHeadAtEnd", flags);

            var appearance = MainWindow.Settings.Appearance;
            bool prevAutoFlip = appearance.AutoFlipWhenSpaceInsufficient;
            bool prevFlipBack = appearance.AutoFlipBackWhenSpaceSufficient;
            try
            {
                appearance.AutoFlipWhenSpaceInsufficient = true;
                appearance.AutoFlipBackWhenSpaceSufficient = false;

                // 场景 1：居中态切到批注（把手向左平移 0.5×Δ），再模拟拖到右边缘触发换边：
                // 3× 预算窗口必须全程 keepWindow 命中、零 HWND 搬动闪动、把手零漂移、换边动画完整播放。
                await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
                await Record("pre-pen", () => Do(() => _window.SetAnnotationModeFromAutomation(true)), () => SampleScreen(), () => Idle);

                double screenWidth = (double)getScreenWidth.Invoke(_window, new object[] { true });
                double rightEdgeHead = screenWidth - 70;
                double leftEdgeHead = 20;

                // 模拟拖到右边缘（平移窗口 + 目标边距，保持拖动中的状态）
                _window._floatingBarCenteredMode = false;
                var dragBegin = typeof(MainWindow).GetMethod("BeginFloatingBarDrag", flags);
                var dragMove = typeof(MainWindow).GetMethod("DragFloatingBarTo", flags);
                double curHead = (double)getHeadLeft.Invoke(_window, null);
                var startPt = new Point(curHead + 29, _window.FloatingBarTargetMargin.Top + 29);
                var win = _window.FloatingToolbarWindowInstance;
                var startScreen = _window.PointToScreen(startPt);
                dragBegin.Invoke(_window, new object[] { startPt, (Point?)startScreen });
                var rightPt = new Point(rightEdgeHead + 29, startPt.Y);
                var rightScreen = _window.PointToScreen(rightPt);
                dragMove.Invoke(_window, new object[] { rightPt, (Point?)rightScreen });

                var beforeRightFlip = SampleScreen();
                double pinnedRightX = beforeRightFlip.HeadCenterPx.X;
                bool flipStarted = false;
                var rightFlipSamples = await Record("drag-right-flip",
                    () => Do(() =>
                    {
                        _window.EndFloatingBarDrag(rightPt);
                        flipStarted = ToolbarRegistry.IsSideSwitching || _window.IsFloatingBarHeadFlipAnimating;
                    }),
                    () => SampleScreen(),
                    () => Idle && !_window.IsFloatingBarHeadFlipAnimating);

                Check(flipStarted, "dragging Pen toolbar to right edge did not start side-switch animation");
                Check((bool)getHeadAtEndProp.GetValue(_window), "toolbar did not flip to head-at-end at right edge");
                AssertZeroHwndChanges(rightFlipSamples, "drag-to-right-edge flip after Pen expand");
                double rightDrift = rightFlipSamples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedRightX));
                Check(rightDrift <= 2.5, $"right-edge flip drifted handle by {rightDrift:F2}px");

                // 场景 2：收起态（仅剩 58×58 把手）拖到左边缘再点击展开：
                // 拖到左边缘时按未来展开宽度静默翻回 headAtEnd=false（把手 0px 跳动），点击展开直接朝屏内向右扇出不越界。
                await Record("collapse-at-right", () => Do(ToggleHead), () => SampleScreen(), () => Idle);
                Check(ToolbarRegistry.IsContentCollapsedByUser, "toolbar should be collapsed");

                double collapsedHeadNow = (double)getHeadLeft.Invoke(_window, null);
                var colStartPt = new Point(collapsedHeadNow + 29, _window.FloatingBarTargetMargin.Top + 29);
                dragBegin.Invoke(_window, new object[] { colStartPt, (Point?)_window.PointToScreen(colStartPt) });
                var colLeftPt = new Point(leftEdgeHead + 29, colStartPt.Y);
                dragMove.Invoke(_window, new object[] { colLeftPt, (Point?)_window.PointToScreen(colLeftPt) });
                double headBeforeReleasePx = SampleScreen().HeadCenterPx.X;
                _window.EndFloatingBarDrag(colLeftPt);
                await Until("collapsed-settled", () => Idle);
                double headAfterReleasePx = SampleScreen().HeadCenterPx.X;
                Near(headBeforeReleasePx, headAfterReleasePx, "collapsed silent flip at left edge must not jump handle", 2.0);
                Check(!(bool)getHeadAtEndProp.GetValue(_window),
                    "collapsed toolbar dragged to left edge must silently flip to open right (inward)");

                var expandInwardSamples = await Record("expand-inward-from-left",
                    () => Do(ToggleHead),
                    () => SampleScreen(),
                    () => Idle);
                AssertZeroHwndChanges(expandInwardSamples, "expand inward from left edge after collapsed drag");
                double expandDrift = expandInwardSamples.Max(s => Math.Abs(s.HeadCenterPx.X - headAfterReleasePx));
                Check(expandDrift <= 2.5, $"inward expand at left edge drifted handle by {expandDrift:F2}px");

                // 场景 3：展开/切换动画进行中途（IsExtentAnimating == true）直接拖到右边缘松手：
                // 不得因 IsExtentAnimating 跳过换边动画，必须完整播放换边动画且最终翻到 headAtEnd=true。
                _window.SetAnnotationModeFromAutomation(false);
                await Until("mid-shrink", () => ToolbarRegistry.IsExtentAnimating);
                double midHead = (double)getHeadLeft.Invoke(_window, null);
                var midStartPt = new Point(midHead + 29, _window.FloatingBarTargetMargin.Top + 29);
                dragBegin.Invoke(_window, new object[] { midStartPt, (Point?)_window.PointToScreen(midStartPt) });
                var midRightPt = new Point(rightEdgeHead + 29, midStartPt.Y);
                dragMove.Invoke(_window, new object[] { midRightPt, (Point?)_window.PointToScreen(midRightPt) });
                bool midFlipStarted = false;
                await Record("mid-anim-drag-flip",
                    () => Do(() =>
                    {
                        _window.EndFloatingBarDrag(midRightPt);
                        midFlipStarted = ToolbarRegistry.IsSideSwitching || _window.IsFloatingBarHeadFlipAnimating;
                    }),
                    () => SampleScreen(),
                    () => Idle && !_window.IsFloatingBarHeadFlipAnimating);

                Check(midFlipStarted, "dragging mid-animation to right edge skipped side-switch animation!");
                Check((bool)getHeadAtEndProp.GetValue(_window), "mid-animation drag to right edge did not flip to head-at-end");
            }
            finally
            {
                appearance.AutoFlipWhenSpaceInsufficient = prevAutoFlip;
                appearance.AutoFlipBackWhenSpaceSufficient = prevFlipBack;
            }
        }

        private async Task FlickerKeyframeSideSwitch()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            _window._floatingBarCenteredMode = false;
            var start = SampleScreen();
            double pinnedHeadX = start.HeadCenterPx.X;

            // 先由左把手单关键帧翻到右把手，再翻回左把手
            foreach (bool nextAtEnd in new[] { true, false })
            {
                bool midpointCalled = false;
                bool completedCalled = false;
                double minExtentOnFrame = double.PositiveInfinity;
                void TrackFrame()
                {
                    var p = _window.StackPanelFloatingBarRoot;
                    p.InvalidateMeasure();
                    p.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (p.DesiredSize.Width < minExtentOnFrame) minExtentOnFrame = p.DesiredSize.Width;
                }
                ToolbarRegistry.ExtentFrame += TrackFrame;
                IReadOnlyList<ScreenFrameSample> samples;
                try
                {
                    samples = await Record("flicker-keyframe-flip",
                        () => Do(() =>
                        {
                            bool ok = ToolbarRegistry.StartSideSwitch(
                                _window.FloatingBarRootPanel,
                                nextAtEnd,
                                mirrorContent: true,
                                onMidpointFlip: () =>
                                {
                                    midpointCalled = true;
                                    TrackFrame();
                                    _window.OnFloatingBarSideSwitchMidpoint(nextAtEnd);
                                    typeof(MainWindow)
                                        .GetMethod("SetFloatingBarHeadPlacement",
                                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                                        .Invoke(_window, new object[] { nextAtEnd, true });
                                },
                                onCompleted: () => completedCalled = true);
                            Check(ok, "StartSideSwitch returned false");
                        }),
                        () => SampleScreen(),
                        () => Idle && completedCalled);
                }
                finally
                {
                    ToolbarRegistry.ExtentFrame -= TrackFrame;
                }

                Check(midpointCalled && completedCalled, "keyframe side-switch did not run both midpoint and completion");
                AssertZeroHwndChanges(samples, $"keyframe flip nextAtEnd={nextAtEnd}");
                double maxDrift = samples.Max(s => Math.Abs(s.HeadCenterPx.X - pinnedHeadX));
                Check(maxDrift <= 2.5, $"keyframe flip nextAtEnd={nextAtEnd}: handle drifted {maxDrift:F2}px");
                // 验证跨度在渲染帧中点确实收拢到仅剩 58px 拖动把手
                Check(minExtentOnFrame < 65.0, $"keyframe flip did not collapse to handle at midpoint: minExtentOnFrame={minExtentOnFrame:F1}");
                Near(start.BarScreenPx.Width, samples[^1].BarScreenPx.Width, "restored width after flip", 2.0);
                Near(0, samples[^1].ShiftX, "terminal shiftX after flip", 0.05);
            }
        }

        private async Task FlickerRigidWindowSpringFold()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            var start = SampleScreen();

            var renderWinYs = new List<int>();
            void OnRender(object s, EventArgs e)
            {
                if (_window.FloatingToolbarWindowInstance.TryGetBarWindowRectPx(out _, out int wy, out _, out _))
                    renderWinYs.Add(wy);
            }
            CompositionTarget.Rendering += OnRender;
            IReadOnlyList<ScreenFrameSample> foldSamples;
            try
            {
                foldSamples = await Record("flicker-rigid-fold",
                    () => _window.FoldFloatingBar(null),
                    () => SampleScreen(),
                    () => Idle);
            }
            finally
            {
                CompositionTarget.Rendering -= OnRender;
            }

            Check(foldSamples.All(s => s.ViewboxTransformIdentity),
                "ViewboxFloatingBar.RenderTransform became non-identity during rigid window fold (would clip inside compact HWND)");
            Check(foldSamples.All(s => Math.Abs(s.BarLocalTop - start.BarLocalTop) <= 0.5),
                "bar.Margin.Top changed during rigid window fold");
            Travel(renderWinYs.Select(y => (double)y), start.WinY, foldSamples[^1].WinY, true, "rigid HWND Y fold", 1.0);

            var unfoldRenderWinYs = new List<int>();
            void OnUnfoldRender(object s, EventArgs e)
            {
                if (_window.FloatingToolbarWindowInstance.TryGetBarWindowRectPx(out _, out int wy, out _, out _))
                    unfoldRenderWinYs.Add(wy);
            }
            CompositionTarget.Rendering += OnUnfoldRender;
            IReadOnlyList<ScreenFrameSample> unfoldSamples;
            try
            {
                unfoldSamples = await Record("flicker-rigid-unfold",
                    () => _window.UnFoldFloatingBar(null),
                    () => SampleScreen(),
                    () => Idle);
            }
            finally
            {
                CompositionTarget.Rendering -= OnUnfoldRender;
            }

            Check(unfoldSamples.All(s => s.ViewboxTransformIdentity),
                "ViewboxFloatingBar.RenderTransform became non-identity during rigid window unfold");
            Travel(unfoldRenderWinYs.Select(y => (double)y), unfoldSamples[0].WinY, unfoldSamples[^1].WinY, true, "rigid HWND Y unfold", 1.0);
            Near(start.WinY, unfoldSamples[^1].WinY, "restored HWND Y after unfold", 2.0);
        }

        private async Task FlickerMidFlightReversal()
        {
            await Prepare(ToolbarPosition.Right, animated: true, scale: 1.0);
            var gesture = SurroundingSegment(View("gesture"));
            var start = SampleScreen(gesture);
            double expectedCenterX = start.BarScreenPx.Left + start.BarScreenPx.Width / 2.0;

            // 开始进入批注，刚过 15% 立刻打断切回鼠标
            _window.SetAnnotationModeFromAutomation(true);
            await Until("mid-enter", () => gesture.IsVisible && gesture.Opacity > 0.15 && gesture.Opacity < 0.85);
            double opBefore = gesture.Opacity;
            double widthBefore = SampleScreen(gesture).BarScreenPx.Width;

            var reversalSamples = await Record("flicker-reversal",
                () => Do(() => _window.SetAnnotationModeFromAutomation(false)),
                () => SampleScreen(gesture),
                () => Idle);

            Near(opBefore, gesture.IsVisible ? reversalSamples[0].SquareOpacity : opBefore, "reversal starts from live opacity", 0.15);
            Near(widthBefore, reversalSamples[0].BarScreenPx.Width, "reversal starts from live width", 20.0);
            AssertZeroHwndChanges(reversalSamples, "mid-flight reversal");
            double maxDrift = reversalSamples.Max(s => Math.Abs((s.BarScreenPx.Left + s.BarScreenPx.Width / 2.0) - expectedCenterX));
            Check(maxDrift <= 2.5, $"mid-flight reversal center drifted {maxDrift:F2}px");
            Near(start.BarScreenPx.Width, reversalSamples[^1].BarScreenPx.Width, "returned to mouse width", 1.5);
            Check(!gesture.IsVisible && NoNegativeMargin(gesture.Margin), "gesture left dirty after reversal");
        }
    }
}
