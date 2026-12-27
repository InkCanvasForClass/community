using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// 借鉴 Inkeys 刚体窗口平移思路的 HWND 弹簧驱动器：
        /// 浮动工具栏改用紧凑小窗后，任何垂直/长距离位移如果继续用 <c>ViewboxFloatingBar.RenderTransform</c>
        /// 会立刻移出 90px 高的小窗边界被裁剪闪动；改由本驱动器直接按 <see cref="SpringSolver"/> 逐帧平移 HWND，
        /// 窗口内内容 Margin 与 RenderTransform 全程纹丝不动，零布局、零重绘、零裁剪。
        /// </summary>
        private sealed class FloatingBarWindowSpringDriver
        {
            private static readonly TimeSpan MaxMotionDuration = TimeSpan.FromSeconds(2.5);
            private const double MaxSpringFrameSeconds = 1.0 / 30.0;

            private SpringSolver _solverX;
            private SpringSolver _solverY;
            private double _targetX;
            private double _targetY;
            private readonly Stopwatch _clock = new();
            private TimeSpan _lastRenderTime = TimeSpan.MinValue;
            private bool _firstFrame;
            private TaskCompletionSource<bool> _completion;
            private DispatcherTimer _watchdog;
            private Action<double, double> _applyPosition;
            private Action _onSettled;

            public bool IsRunning => _completion != null;
            public Point CurrentPosition => new Point(_solverX.Position, _solverY.Position);
            public Vector CurrentVelocity => new Vector(_solverX.Velocity, _solverY.Velocity);

            /// <summary>
            /// 平移弹簧坐标系但不移动窗口。布局原点改变而窗口应保持不动时，同步平移当前位置和目标，
            /// 避免下一帧仍按旧目标把窗口拉回。
            /// </summary>
            public void Rebase(double deltaX, double deltaY)
            {
                if (!IsRunning) return;
                if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY)) return;

                _solverX.Position += deltaX;
                _solverY.Position += deltaY;
                _targetX += deltaX;
                _targetY += deltaY;
            }

            public void Stop(bool snapToTarget = false)
            {
                CompositionTarget.Rendering -= OnRendering;
                _clock.Stop();
                _watchdog?.Stop();
                _watchdog = null;

                if (snapToTarget)
                {
                    _solverX.Settle(_targetX);
                    _solverY.Settle(_targetY);
                    _applyPosition?.Invoke(_targetX, _targetY);
                }

                var completion = _completion;
                _completion = null;
                _applyPosition = null;
                _onSettled = null;
                completion?.TrySetResult(true);
            }

            public Task RunAsync(
                Dispatcher dispatcher,
                Point from,
                Point to,
                Vector initialVelocity,
                SpringSpec spec,
                Action<double, double> applyPosition,
                Action onSettled)
            {
                Stop(snapToTarget: false);

                _solverX = new SpringSolver(spec, from.X, initialVelocity.X);
                _solverY = new SpringSolver(spec, from.Y, initialVelocity.Y);
                _targetX = to.X;
                _targetY = to.Y;
                _applyPosition = applyPosition;
                _onSettled = onSettled;

                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _completion = completion;

                _applyPosition?.Invoke(from.X, from.Y);

                _clock.Restart();
                _lastRenderTime = TimeSpan.MinValue;
                _firstFrame = true;
                CompositionTarget.Rendering += OnRendering;

                _watchdog = new DispatcherTimer(DispatcherPriority.Send, dispatcher)
                {
                    Interval = MaxMotionDuration
                };
                _watchdog.Tick += (_, _) =>
                {
                    _watchdog?.Stop();
                    if (_completion != null) ForceSettle();
                };
                _watchdog.Start();

                return completion.Task;
            }

            private void ForceSettle()
            {
                var apply = _applyPosition;
                var settled = _onSettled;
                var completion = _completion;

                _solverX.Settle(_targetX);
                _solverY.Settle(_targetY);
                apply?.Invoke(_targetX, _targetY);

                CompositionTarget.Rendering -= OnRendering;
                _clock.Stop();
                _watchdog?.Stop();
                _watchdog = null;
                _completion = null;
                _applyPosition = null;
                _onSettled = null;

                settled?.Invoke();
                completion?.TrySetResult(false);
            }

            private void OnRendering(object sender, EventArgs e)
            {
                var completion = _completion;
                if (completion == null)
                {
                    CompositionTarget.Rendering -= OnRendering;
                    return;
                }

                if (e is RenderingEventArgs rea)
                {
                    if (rea.RenderingTime == _lastRenderTime) return;
                    _lastRenderTime = rea.RenderingTime;
                }

                double frameSeconds = _clock.Elapsed.TotalSeconds;
                _clock.Restart();
                if (frameSeconds <= 0) return;
                if (_firstFrame)
                {
                    _firstFrame = false;
                    if (frameSeconds > 1.0 / 60.0) frameSeconds = 1.0 / 60.0;
                }
                else if (frameSeconds > MaxSpringFrameSeconds)
                {
                    frameSeconds = MaxSpringFrameSeconds;
                }

                double speed = AnimationSpeed.Multiplier;
                if (!double.IsFinite(speed) || speed <= 0) speed = 1.0;

                _solverX.Advance(_targetX, frameSeconds * speed);
                _solverY.Advance(_targetY, frameSeconds * speed);

                if (_solverX.IsDiverged() || _solverY.IsDiverged())
                {
                    ForceSettle();
                    return;
                }

                _applyPosition?.Invoke(_solverX.Position, _solverY.Position);

                if (!_solverX.IsSettled(_targetX) || !_solverY.IsSettled(_targetY)) return;

                var apply = _applyPosition;
                var settled = _onSettled;

                _solverX.Settle(_targetX);
                _solverY.Settle(_targetY);
                apply?.Invoke(_targetX, _targetY);

                CompositionTarget.Rendering -= OnRendering;
                _clock.Stop();
                _watchdog?.Stop();
                _watchdog = null;
                _completion = null;
                _applyPosition = null;
                _onSettled = null;

                settled?.Invoke();
                completion.TrySetResult(true);
            }
        }

        private readonly FloatingBarWindowSpringDriver _floatingBarWindowSpring = new();
        private SpringTranslateAnimator _floatingBarSpring;
        private SpringTranslateAnimator _leftSidePanelSpring;
        private SpringTranslateAnimator _rightSidePanelSpring;
        private SpringTranslateAnimator _leftQuickPanelSpring;
        private SpringTranslateAnimator _rightQuickPanelSpring;
        private SpringTranslateAnimator _idleMiniBarSpring;

        /// <summary>刚体窗口弹簧是否正在运行（供 Placement 与 Bridge 屏蔽重排）。</summary>
        internal bool IsFloatingBarWindowSpringRunning => _floatingBarWindowSpring.IsRunning;

        /// <summary>当前浮动栏视觉相对目标布局位置的偏移（诊断/拖动冻结用）。</summary>
        internal Vector CurrentFloatingBarSpringOffset
        {
            get
            {
                if (_floatingBarWindowSpring.IsRunning)
                {
                    var pos = _floatingBarWindowSpring.CurrentPosition;
                    var target = FloatingBarTargetMargin;
                    return new Vector(pos.X - target.Left, pos.Y - target.Top);
                }
                return _floatingBarSpring != null ? _floatingBarSpring.CurrentOffset : default;
            }
        }

        private SpringTranslateAnimator FloatingBarSpring =>
            _floatingBarSpring ??= SpringTranslateAnimator.For(ViewboxFloatingBar);

        private SpringTranslateAnimator LeftSidePanelSpring =>
            _leftSidePanelSpring ??= SpringTranslateAnimator.For(LeftSidePanel);

        private SpringTranslateAnimator RightSidePanelSpring =>
            _rightSidePanelSpring ??= SpringTranslateAnimator.For(RightSidePanel);

        /// <summary>当前手感预设对应的弹簧参数。</summary>
        private static SpringSpec ToolbarSpringSpec =>
            SpringSpec.FromPreset(Settings.Appearance.ToolbarMotionPreset);

        /// <summary>是否应该播放位移动画（设置里关掉动画时一律直接到位）。</summary>
        private static bool IsFloatingBarMotionEnabled => !Settings.Appearance.DisableToolbarAnimation;

        /// <summary>直接改写布局位置前清掉所有弹簧偏移。</summary>
        internal void SnapFloatingBarMotionToLayout()
        {
            _floatingBarWindowSpring.Stop(snapToTarget: false);
            _floatingBarSpring?.SnapToLayout();
            _leftSidePanelSpring?.SnapToLayout();
            _rightSidePanelSpring?.SnapToLayout();
            _leftQuickPanelSpring?.SnapToLayout();
            _rightQuickPanelSpring?.SnapToLayout();
            _idleMiniBarSpring?.SnapToLayout();
        }

        /// <summary>
        /// 拖动把手按下前，若刚体弹簧还在飞，把当前视觉坐标就地冻结为布局真值，
        /// 屏幕上纹丝不动，拖动直接从指针看到的位置起步。
        /// </summary>
        private void FreezeFloatingBarSpringIntoLayout()
        {
            if (_floatingBarWindowSpring.IsRunning)
            {
                var pos = _floatingBarWindowSpring.CurrentPosition;
                _floatingBarWindowSpring.Stop(snapToTarget: false);
                try
                {
                    var before = FloatingBarTargetMargin;
                    FloatingBarTargetMargin = new Thickness(pos.X, pos.Y, before.Right, before.Bottom);
                    UpdateFloatingBarWindowGeometry(force: true);
                    SyncFloatingBarCenterFollowBaseline();
                    FloatingBarTrace(
                        $"drag-freeze-win pos=({pos.X:F1},{pos.Y:F1}) " +
                        $"margin=({before.Left:F1},{before.Top:F1})->({FloatingBarTargetMargin.Left:F1},{FloatingBarTargetMargin.Top:F1}) " +
                        FloatingBarGeoSnapshot());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"FreezeFloatingBarSpringIntoLayout: {ex.Message}");
                }
                return;
            }

            var spring = _floatingBarSpring;
            if (spring == null) return;

            var offset = spring.CurrentOffset;
            bool flying = spring.IsRunning || Math.Abs(offset.X) > 0.5 || Math.Abs(offset.Y) > 0.5;
            spring.SnapToLayout();
            if (!flying) return;

            try
            {
                var before = FloatingBarTargetMargin;
                FloatingBarTargetMargin = new Thickness(
                    before.Left + offset.X, before.Top + offset.Y, before.Right, before.Bottom);
                UpdateFloatingBarWindowGeometry(force: true);
                SyncFloatingBarCenterFollowBaseline();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"FreezeFloatingBarSpringIntoLayout: {ex.Message}");
            }
        }

        /// <summary>
        /// 把浮动栏落到 <paramref name="targetMargin"/>：
        /// 小窗就绪时走刚体 HWND 弹簧（全程零裁剪、零布局重绘、零闪动），不改 ViewboxFloatingBar.RenderTransform。
        /// </summary>
        private Task MoveFloatingBarTo(Thickness targetMargin, bool animate, [CallerMemberName] string caller = null)
        {
            bool followAxisVertical = IsVerticalToolbar;
            bool extentOrFlipActive = ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching;

            // 跨度/换边动画进行中，若是无垂直移动的纯沿轴落位，由居中跟随独占（绝不在动画中途强行 Flush 改写 bar.Margin）。
            bool savedHeadAnchored = !_floatingBarCenteredMode && !isFloatingBarFolded &&
                                     Settings.Appearance.AutoFlipWhenSpaceInsufficient &&
                                     (IsPptPlacementScene ? pointPPT : pointDesktop) != NoFloatingBarHeadPosition;
            if (extentOrFlipActive &&
                ((_floatingBarCenteredMode && !isFloatingBarFolded) || savedHeadAnchored))
            {
                var cur = FloatingBarTargetMargin;
                double crossDelta = followAxisVertical
                    ? Math.Abs(targetMargin.Left - cur.Left)
                    : Math.Abs(targetMargin.Top - cur.Top);
                if (crossDelta <= 0.5)
                {
                    return Task.CompletedTask;
                }
                targetMargin = followAxisVertical
                    ? new Thickness(targetMargin.Left, cur.Top, targetMargin.Right, targetMargin.Bottom)
                    : new Thickness(cur.Left, targetMargin.Top, targetMargin.Right, targetMargin.Bottom);
            }

            double alongBeforeFlush = followAxisVertical ? FloatingBarTargetMargin.Top : FloatingBarTargetMargin.Left;

            // 先把挂着的居中跟随偏移提交掉
            if (!extentOrFlipActive)
            {
                FlushFloatingBarCenterFollow();
            }

            double alongAfterFlush = followAxisVertical ? FloatingBarTargetMargin.Top : FloatingBarTargetMargin.Left;
            double flushedAlong = alongAfterFlush - alongBeforeFlush;
            double targetAlong = followAxisVertical ? targetMargin.Top : targetMargin.Left;
            if (!_floatingBarCenteredMode && Math.Abs(flushedAlong) > 0.5 &&
                Math.Abs(targetAlong - alongBeforeFlush) <= 2.0)
            {
                targetMargin = followAxisVertical
                    ? new Thickness(targetMargin.Left, alongAfterFlush, targetMargin.Right, targetMargin.Bottom)
                    : new Thickness(alongAfterFlush, targetMargin.Top, targetMargin.Right, targetMargin.Bottom);
            }

            // 视觉连续起点：若刚体弹簧正在飞，接手当前屏幕位置与速度
            var currentMargin = FloatingBarTargetMargin;
            Point visualStart;
            Vector velocity;
            if (_floatingBarWindowSpring.IsRunning)
            {
                visualStart = _floatingBarWindowSpring.CurrentPosition;
                velocity = _floatingBarWindowSpring.CurrentVelocity;
            }
            else
            {
                visualStart = new Point(currentMargin.Left, currentMargin.Top);
                velocity = default;
            }

            // 跨度/换边动画进行中，横向居中/把手锚定归居中跟随独占，不允许外部落位横拽
            if (extentOrFlipActive &&
                ((_floatingBarCenteredMode && !isFloatingBarFolded) || savedHeadAnchored))
            {
                targetMargin = followAxisVertical
                    ? new Thickness(targetMargin.Left, currentMargin.Top, targetMargin.Right, targetMargin.Bottom)
                    : new Thickness(currentMargin.Left, targetMargin.Top, targetMargin.Right, targetMargin.Bottom);
            }

            FloatingBarTrace(
                $"move-to caller={caller} animate={animate} enabled={IsFloatingBarMotionEnabled} " +
                $"start=({visualStart.X:F1},{visualStart.Y:F1}) target=({targetMargin.Left:F1},{targetMargin.Top:F1}) " +
                $"centered={_floatingBarCenteredMode} {FloatingBarGeoSnapshot()}");

            // 始终保证 ViewboxFloatingBar.RenderTransform 干净，不产生小窗越界裁剪
            _floatingBarSpring?.SnapToLayout();
            if (ViewboxFloatingBar != null &&
                !ReferenceEquals(ViewboxFloatingBar.RenderTransform, Transform.Identity))
            {
                ViewboxFloatingBar.RenderTransform = Transform.Identity;
            }

            double dist = Math.Abs(visualStart.X - targetMargin.Left) + Math.Abs(visualStart.Y - targetMargin.Top);
            bool canRunRigidWindowSpring = animate
                && IsFloatingBarMotionEnabled
                && dist > 0.25
                && _floatingToolbarWindow != null
                && _floatingToolbarWindow.IsLoaded
                && _floatingToolbarWindow.IsVisible
                && ViewboxFloatingBar?.IsVisible == true
                && _floatingBarCachedGeometryValid;

            if (!canRunRigidWindowSpring)
            {
                _floatingBarWindowSpring.Stop(snapToTarget: false);
                FloatingBarTargetMargin = targetMargin;
                UpdateFloatingBarWindowGeometry(force: true);
                if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching)
                {
                    SyncFloatingBarCenterFollowBaseline();
                }
                return Task.CompletedTask;
            }

            // 如果之前还没在跑刚体弹簧，确保当前 HWND 与 bar.Margin 正好对应 visualStart
            if (!_floatingBarWindowSpring.IsRunning)
            {
                UpdateFloatingBarWindowGeometry(force: true);
            }

            var targetPt = new Point(targetMargin.Left, targetMargin.Top);

            // 启动刚体窗口弹簧（启动后 IsFloatingBarWindowSpringRunning == true，写入 TargetMargin 不会触发布局重排）
            var task = _floatingBarWindowSpring.RunAsync(
                Dispatcher,
                visualStart,
                targetPt,
                velocity,
                ToolbarSpringSpec,
                applyPosition: (x, y) => TryTranslateFloatingBarWindowForSpring(x, y),
                onSettled: () =>
                {
                    if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching)
                    {
                        SyncFloatingBarCenterFollowBaseline();
                    }
                });

            FloatingBarTargetMargin = targetMargin;
            return task;
        }

        private Task MoveSidePanelTo(FrameworkElement panel, SpringTranslateAnimator spring,
            double edge, bool isRightSide, double top, bool animate)
        {
            var target = isRightSide ? new Thickness(0, 0, edge, top) : new Thickness(edge, 0, 0, top);

            if (!animate || !IsFloatingBarMotionEnabled)
            {
                spring.SnapToLayout();
                panel.BeginAnimation(MarginProperty, null);
                panel.Margin = target;
                return Task.CompletedTask;
            }

            var currentMargin = panel.Margin;
            var offset = spring.CurrentOffset;
            var velocity = spring.CurrentVelocity;

            double currentEdgeDistance = isRightSide ? currentMargin.Right : currentMargin.Left;

            panel.BeginAnimation(MarginProperty, null);
            panel.Margin = target;

            double startHorizontal = currentEdgeDistance - edge;
            if (isRightSide) startHorizontal = -startHorizontal;

            return spring.RunAsync(
                new Vector(startHorizontal + offset.X, 0), default, velocity, ToolbarSpringSpec);
        }

        private Task MoveLeftSidePanelTo(double edge, double top, bool animate)
            => MoveSidePanelTo(LeftSidePanel, LeftSidePanelSpring, edge, false, top, animate);

        private Task MoveRightSidePanelTo(double edge, double top, bool animate)
            => MoveSidePanelTo(RightSidePanel, RightSidePanelSpring, edge, true, top, animate);

        private void MoveIdleMiniBarTo(double left, double top)
        {
            if (IdleMiniBar == null) return;

            var spring = _idleMiniBarSpring ??= SpringTranslateAnimator.For(IdleMiniBar);
            var target = new Thickness(left, top, 0, 0);

            if (!IsFloatingBarMotionEnabled)
            {
                spring.SnapToLayout();
                IdleMiniBar.BeginAnimation(MarginProperty, null);
                IdleMiniBar.Margin = target;
                return;
            }

            var offset = spring.CurrentOffset;
            var velocity = spring.CurrentVelocity;
            double visualLeft = IdleMiniBar.Margin.Left + offset.X;
            double visualTop = IdleMiniBar.Margin.Top + offset.Y;

            IdleMiniBar.BeginAnimation(MarginProperty, null);
            IdleMiniBar.Margin = target;

            _ = spring.RunAsync(
                new Vector(visualLeft - left, visualTop - top), default, velocity, ToolbarSpringSpec);
        }

        private Task MoveQuickPanelTo(FrameworkElement panel, double edge, bool isRightSide)
        {
            var spring = isRightSide
                ? (_rightQuickPanelSpring ??= SpringTranslateAnimator.For(panel))
                : (_leftQuickPanelSpring ??= SpringTranslateAnimator.For(panel));
            var top = Settings.Appearance.QuickPanelBottomOffset;
            var target = isRightSide ? new Thickness(0, 0, edge, top) : new Thickness(edge, 0, 0, top);

            if (!IsFloatingBarMotionEnabled)
            {
                spring.SnapToLayout();
                panel.BeginAnimation(MarginProperty, null);
                panel.Margin = target;
                return Task.CompletedTask;
            }

            var offset = spring.CurrentOffset;
            var velocity = spring.CurrentVelocity;
            double currentEdgeDistance = isRightSide ? panel.Margin.Right : panel.Margin.Left;

            panel.BeginAnimation(MarginProperty, null);
            panel.Margin = target;

            double delta = currentEdgeDistance - edge;
            double startHorizontal = (isRightSide ? -delta : delta) + offset.X;

            return spring.RunAsync(new Vector(startHorizontal, 0), default, velocity, ToolbarSpringSpec);
        }

        // ─────────────────── 点击"打开菜单/窗口"时给动画让路 ───────────────────

        private const double ToolbarUiActionMaxWaitMs = 500.0;
        private CancellationTokenSource _toolbarUiActionWait;

        internal bool IsFloatingBarMotionActive =>
            _foldTransitionRunning
            || ToolbarRegistry.IsMotionActive
            || _floatingBarWindowSpring.IsRunning
            || (_floatingBarSpring?.IsRunning ?? false)
            || (_leftSidePanelSpring?.IsRunning ?? false)
            || (_rightSidePanelSpring?.IsRunning ?? false)
            || (_leftQuickPanelSpring?.IsRunning ?? false)
            || (_rightQuickPanelSpring?.IsRunning ?? false)
            || (_idleMiniBarSpring?.IsRunning ?? false);

        internal void RunToolbarUiAction(string label, Action action)
        {
            if (action == null) return;

            if (!IsFloatingBarMotionActive)
            {
                RunToolbarUiActionNow(label, action);
                return;
            }

            _toolbarUiActionWait?.Cancel();
            var cts = new CancellationTokenSource();
            _toolbarUiActionWait = cts;

            ToolbarRegistry.MotionTrace($"点击延后 等动画落定 id={label}");
            _ = WaitThenRunToolbarUiActionAsync(label, action, cts);
        }

        private async Task WaitThenRunToolbarUiActionAsync(string label, Action action, CancellationTokenSource cts)
        {
            try
            {
                var wait = Stopwatch.StartNew();
                while (!cts.IsCancellationRequested
                       && wait.Elapsed.TotalMilliseconds < ToolbarUiActionMaxWaitMs
                       && IsFloatingBarMotionActive)
                {
                    await Task.Delay(16);
                }

                if (cts.IsCancellationRequested) return;

                ToolbarRegistry.MotionTrace(
                    $"点击放行 id={label} 等待={wait.Elapsed.TotalMilliseconds:F0}ms"
                    + (IsFloatingBarMotionActive ? "（已达等待上限，动画仍在跑）" : ""));

                RunToolbarUiActionNow(label, action);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"工具栏点击动作失败（{label}）: {ex}", LogHelper.LogType.Error);
            }
        }

        private static void RunToolbarUiActionNow(string label, Action action)
        {
            var cost = Stopwatch.StartNew();
            action();
            ToolbarRegistry.MotionTrace($"点击完成 id={label} 处理={cost.Elapsed.TotalMilliseconds:F1}ms");
        }
    }
}
