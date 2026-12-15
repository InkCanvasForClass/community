using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏的“单一几何锚点 + GPU 逐帧位移补偿”：
    /// 整个跨度/换边动画期间不改 <c>ViewboxFloatingBar.HorizontalAlignment/VerticalAlignment</c>、
    /// 不改 <c>ViewboxFloatingBar.Margin</c>、不挪动 HWND，仅在合成线程的
    /// <c>GridFloatingBarContainer.RenderTransform</c> 上施加精确亚像素位移，
    /// 落定时在同一 UI 帧内原子提交 <c>FloatingBarTargetMargin</c> + <c>bar.Margin</c> + <c>shift=0</c>。
    /// </summary>
    public partial class MainWindow
    {
        private const double FloatingBarCenterFollowEpsilon = 1e-4;
        private const double FloatingBarCenterFollowCenterTolerance = 24.0;
        private const double FloatingBarCenterSnapCrossTolerance = 90.0;
        private const double FloatingBarCenterSnapAlongTolerance = 120.0;

        private TranslateTransform _floatingBarCenterFollowTransform;

        /// <summary>动画开始前对应的稳定跨度（未乘缩放的局部 DIP）。</summary>
        private double _floatingBarCenterFollowAlignedExtent = double.NaN;

        /// <summary>动画开始前对应的稳定 Margin 分量（横排 Left / 竖排 Top，owner DIP）。</summary>
        private double _floatingBarCenterFollowAlignedMargin = double.NaN;

        private bool _floatingBarCenterFollowHooked;
        private bool _floatingBarCenterFollowUpdating;
        private double _floatingBarCenterFollowAppliedShift;

        /// <summary>把手中心在 owner 局部的长轴锚点（DIP），供换边/收起/展开追踪与诊断。</summary>
        private double _floatingBarCenterFollowHeadAnchor = double.NaN;

        /// <summary>点击把手收起/展开时钉住把手的显式标志，落定后自动清除。</summary>
        private bool _floatingBarAnimationPinnedHeadActive;
        private double _floatingBarAnimationPinnedHeadCenter = double.NaN;

        /// <summary>是否处于居中模式：启动进入，拖动退出，吸附回中重新进入。</summary>
        internal bool _floatingBarCenteredMode = true;

        /// <summary>居中态点击把手收起时暂离居中模式，再次点击展开落定后自动恢复居中模式（对齐 Inkeys ClearBottomDockCenterForFold）。</summary>
        internal bool _floatingBarRestoreCenteredAfterExpand;

        private double _floatingBarCenterLineTarget = double.NaN;
        private double _floatingBarCenterTopTarget = double.NaN;
        private double _floatingBarCenterLeftTarget = double.NaN;
        private bool _floatingBarCenterTargetIsVertical;

        private double _floatingBarLastHeadScreen = double.NaN;
        private int _floatingBarHeadJumpLogs;
        private int _floatingBarGripDriftLogs;
        private int _floatingBarCenterFollowCommitLogs;
        private int _floatingBarCenterFollowBaselineLogs;

        /// <summary>挂上逐帧跟随（幂等）。</summary>
        internal void HookFloatingBarCenterFollow()
        {
            if (_floatingBarCenterFollowHooked) return;
            _floatingBarCenterFollowHooked = true;
            ToolbarRegistry.ExtentFrame += OnFloatingBarExtentFrame;
            ToolbarRegistry.ExtentSettled += OnFloatingBarExtentSettled;
        }

        internal void UnhookFloatingBarCenterFollow()
        {
            if (!_floatingBarCenterFollowHooked) return;
            _floatingBarCenterFollowHooked = false;
            ToolbarRegistry.ExtentFrame -= OnFloatingBarExtentFrame;
            ToolbarRegistry.ExtentSettled -= OnFloatingBarExtentSettled;
            ResetFloatingBarCenterFollow();
        }

        /// <summary>点击把手折叠/展开前钉住把手中心，确保该轮动画期间把手原地不动。</summary>
        internal void SetFloatingBarAnimationPinnedHead(double headCenterOwnerDip)
        {
            if (double.IsFinite(headCenterOwnerDip))
            {
                _floatingBarAnimationPinnedHeadActive = true;
                _floatingBarAnimationPinnedHeadCenter = headCenterOwnerDip;
                _floatingBarCenterFollowHeadAnchor = headCenterOwnerDip;
            }
        }

        /// <summary>居中态点击把手收起时暂离居中模式（保持把手原地收拢），展开完成后恢复居中态。</summary>
        internal void SuspendCenteredModeForHeadCollapse()
        {
            if (_floatingBarCenteredMode)
            {
                _floatingBarRestoreCenteredAfterExpand = true;
                _floatingBarCenteredMode = false;
            }
        }

        private void ClearFloatingBarAnimationPinnedHead()
        {
            _floatingBarAnimationPinnedHeadActive = false;
            _floatingBarAnimationPinnedHeadCenter = double.NaN;
        }

        /// <summary>
        /// 单次关键帧换边到达精确中点（全部内容 Extent=0、Opacity=0，只剩 58×58 拖动把手可见）时调用。
        /// 在同帧内把前半程位移原子落入 Margin 并重置基准到 58px 把手态，保证后半程向另一侧展开零跳变。
        /// </summary>
        internal void OnFloatingBarSideSwitchMidpoint(bool nextHeadAtEnd)
        {
            bool vertical = IsVerticalToolbar;
            double scale = vertical ? GetFloatingBarScaleY() : GetFloatingBarScaleX();
            if (!(scale > 0) || !double.IsFinite(scale)) scale = 1.0;

            double midExtent = MeasureFloatingBarExtent(vertical);
            if (!(midExtent > 0.5)) midExtent = 58.0;

            double prevMargin = vertical ? FloatingBarTargetMargin.Top : FloatingBarTargetMargin.Left;
            // 不能读上一帧残留的 _floatingBarCenterFollowAppliedShift（中点帧刚把跨度写到 58px、
            // 尚未发 ExtentFrame，旧值会滞后一帧导致几像素漂移）；直接用基准跨度精确求解中点位移。
            double alignedExtent = double.IsFinite(_floatingBarCenterFollowAlignedExtent) && _floatingBarCenterFollowAlignedExtent > 0.5
                ? _floatingBarCenterFollowAlignedExtent
                : midExtent;
            double shiftAtMid = FloatingBarHeadAtEnd ? (alignedExtent - midExtent) : 0.0;
            double newMargin = prevMargin + shiftAtMid * scale;
            if (!double.IsFinite(newMargin)) newMargin = prevMargin;

            var margin = FloatingBarTargetMargin;
            var midTarget = vertical
                ? new Thickness(margin.Left, newMargin, margin.Right, margin.Bottom)
                : new Thickness(newMargin, margin.Top, margin.Right, margin.Bottom);

            // 同帧原子切换：Margin → bar.Margin (keepWindow 命中，零 HWND 挪动) → shift=0
            if (_floatingBarWindowSpring.IsRunning)
            {
                _floatingBarWindowSpring.Rebase(
                    midTarget.Left - margin.Left,
                    midTarget.Top - margin.Top);
            }
            FloatingBarTargetMargin = midTarget;
            UpdateFloatingBarWindowGeometry(force: true);
            SetFloatingBarCenterFollowShift(0.0);

            _floatingBarCenterFollowAlignedExtent = midExtent;
            _floatingBarCenterFollowAlignedMargin = newMargin;
            _floatingBarWindowMetricsValid = false;

            FloatingBarTrace(
                $"side-switch-mid nextAtEnd={nextHeadAtEnd} midExtent={midExtent:F1} "
                + $"prevMargin={prevMargin:F1} shift={shiftAtMid:F1} newMargin={newMargin:F1} "
                + FloatingBarGeoSnapshot());
        }

        private void OnFloatingBarExtentFrame()
        {
            UpdateFloatingBarCenterFollow(commit: false);
            SyncFloatingBarSelectionOnLayoutFrame();
            if (_floatingBarHighlightRefreshPending)
                RefreshFloatingBarHighlightPosition();
            FloatingBarTraceSnapshot("extent-frame");
            CheckFloatingBarHeadJump("extent-frame");
            CheckFloatingBarGripDrift("extent-frame");
        }

        private void OnFloatingBarExtentSettled()
        {
            if (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching)
            {
                return;
            }

            FloatingBarTraceSnapshot("center-settle");
            CheckFloatingBarHeadJump("center-settle");
            CheckFloatingBarGripDrift("center-settle");
            UpdateFloatingBarCenterFollow(commit: true);
            CheckFloatingBarGripDrift("center-commit");
            ClearFloatingBarSelectionClipIfSettled();
            RefreshFloatingBarHighlightPosition();

            ClearFloatingBarAnimationPinnedHead();

            // 居中态经把手收起后再次点击展开落定：自动恢复居中跟随模式
            if (_floatingBarRestoreCenteredAfterExpand && !ToolbarRegistry.IsContentCollapsedByUser)
            {
                _floatingBarCenteredMode = true;
                _floatingBarRestoreCenteredAfterExpand = false;
                SaveFloatingBarHeadPosition(NoFloatingBarHeadPosition);
            }
        }

        /// <summary>直接量取工具栏根面板本帧跨度（未缩放局部 DIP），不触发布局整窗重排。</summary>
        private double MeasureFloatingBarExtent(bool vertical)
        {
            var panel = StackPanelFloatingBarRoot;
            if (panel == null) return 0;
            try
            {
                panel.InvalidateMeasure();
                panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return vertical ? panel.DesiredSize.Height : panel.DesiredSize.Width;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>落位代码改写 Margin 之前，先把挂在 Transform 上的未提交偏移并入 Margin。</summary>
        private void FlushFloatingBarCenterFollow()
        {
            UpdateFloatingBarCenterFollow(commit: true);
        }

        /// <summary>落位代码写完 Margin 之后，把基准重新对齐到当前稳定跨度与 Margin。</summary>
        private void SyncFloatingBarCenterFollowBaseline()
        {
            try
            {
                if (!TryGetFloatingBarCenterFollowMetrics(
                        out var vertical, out var scale, out var extent, out var marginNow, ensureLayout: true))
                {
                    return;
                }

                double previousExtent = _floatingBarCenterFollowAlignedExtent;
                double previousMargin = _floatingBarCenterFollowAlignedMargin;

                SetFloatingBarCenterFollowShift(0.0);
                _floatingBarCenterFollowAlignedExtent = extent;
                _floatingBarCenterFollowAlignedMargin = marginNow;
                UpdateFloatingBarCenterFollowHeadAnchor(vertical, scale, extent, marginNow);

                if (_floatingBarCenterFollowBaselineLogs < 40)
                {
                    _floatingBarCenterFollowBaselineLogs++;
                    ToolbarRegistry.MotionTrace(
                        $"居中跟随 基准同步 跨度={previousExtent:F1}→{extent:F1} margin={previousMargin:F1}→{marginNow:F1}");
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"居中跟随基准同步失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void UpdateFloatingBarCenterFollowHeadAnchor(bool vertical, double scale, double extent, double marginNow)
        {
            if (!(scale > 0) || !double.IsFinite(scale) || !(extent > 0) || !double.IsFinite(marginNow)) return;

            double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
            if (!(headExtent > 0)) headExtent = 58.0 * scale;

            double anchor;
            if (TryGetFloatingBarHeadOwnerAxis(vertical, out double renderedAxis))
            {
                anchor = renderedAxis;
            }
            else
            {
                anchor = marginNow + (FloatingBarHeadAtEnd
                    ? extent * scale - headExtent / 2.0
                    : headExtent / 2.0);
            }

            if (double.IsFinite(anchor))
            {
                _floatingBarCenterFollowHeadAnchor = anchor;
            }
        }

        private bool TryGetFloatingBarHeadOwnerAxis(bool vertical, out double axis)
        {
            axis = 0;
            if (!TryGetFloatingBarHeadScreenPoint(out Point screenPoint)) return false;
            try
            {
                Point ownerPoint = PointFromScreen(screenPoint);
                axis = vertical ? ownerPoint.Y : ownerPoint.X;
                return double.IsFinite(axis);
            }
            catch
            {
                return false;
            }
        }

        private void UpdateFloatingBarCenterFollow(bool commit)
        {
            if (_floatingBarCenterFollowUpdating) return;
            _floatingBarCenterFollowUpdating = true;
            try
            {
                if (isDragDropInEffect) return;

                if (!TryGetFloatingBarCenterFollowMetrics(
                        out var vertical, out var scale, out var extent, out var marginNow, ensureLayout: commit))
                {
                    ResetFloatingBarCenterFollow();
                    return;
                }

                // 检测外部落位改写 Margin：重置基准与补偿
                if (double.IsFinite(_floatingBarCenterFollowAlignedMargin) &&
                    Math.Abs(marginNow - _floatingBarCenterFollowAlignedMargin) > 0.5)
                {
                    SetFloatingBarCenterFollowShift(0.0);
                    _floatingBarCenterFollowAlignedExtent = extent;
                    _floatingBarCenterFollowAlignedMargin = marginNow;
                    _floatingBarCenterFollowHeadAnchor = double.NaN;
                }

                if (!double.IsFinite(_floatingBarCenterFollowAlignedExtent) ||
                    !double.IsFinite(_floatingBarCenterFollowAlignedMargin) ||
                    _floatingBarCenterFollowAlignedExtent <= 0.5)
                {
                    _floatingBarCenterFollowAlignedExtent = extent;
                    _floatingBarCenterFollowAlignedMargin = marginNow;
                }

                double alignedExtent = _floatingBarCenterFollowAlignedExtent;
                double alignedMargin = _floatingBarCenterFollowAlignedMargin;

                // 计算本帧唯一数学精确偏移（未缩放局部 DIP，由 GridFloatingBarContainer.RenderTransform 承载）：
                // 1) 居中态（且非把手钉住、非换边）：shift = (E_0 - E(t)) / 2 → 栏中心 0.00px 漂移
                // 2) 把手在末端（或换边中把手在末端）：shift = E_0 - E(t) → 右/下端把手 0.00px 漂移
                // 3) 把手在起点（自由态 / 把手钉住）：shift = 0 → 左/上端把手 0.00px 漂移
                bool holdCenter = _floatingBarCenteredMode
                    && !_floatingBarAnimationPinnedHeadActive
                    && !ToolbarRegistry.IsSideSwitching;

                double shift;
                if (holdCenter)
                {
                    shift = (alignedExtent - extent) / 2.0;
                }
                else if (FloatingBarHeadAtEnd)
                {
                    shift = alignedExtent - extent;
                }
                else
                {
                    shift = 0.0;
                }

                if (!double.IsFinite(shift)) shift = 0.0;

                if (!commit)
                {
                    SetFloatingBarCenterFollowShift(shift);
                    return;
                }

                // ── 原子提交（单 UI 帧，keepWindow 命中，零 HWND 挪动/缩放） ──
                double newMargin = alignedMargin + shift * scale;
                if (!double.IsFinite(newMargin) || Math.Abs(newMargin - marginNow) <= 0.05)
                {
                    SetFloatingBarCenterFollowShift(0.0);
                    _floatingBarCenterFollowAlignedExtent = extent;
                    _floatingBarCenterFollowAlignedMargin = marginNow;
                    RefreshFloatingBarSizeCache(true);
                    return;
                }

                var currentTarget = FloatingBarTargetMargin;
                var nextTarget = vertical
                    ? new Thickness(currentTarget.Left, newMargin, currentTarget.Right, currentTarget.Bottom)
                    : new Thickness(newMargin, currentTarget.Top, currentTarget.Right, currentTarget.Bottom);

                ViewboxFloatingBar.BeginAnimation(FrameworkElement.MarginProperty, null);
                // 最终居中把补偿并入布局 Margin。若窗口弹簧仍在飞，它的坐标也以旧 Margin 为基准；
                // 同步平移坐标系，避免下一帧把窗口拉回旧宽度对应的位置。
                if (_floatingBarWindowSpring.IsRunning)
                {
                    _floatingBarWindowSpring.Rebase(
                        nextTarget.Left - currentTarget.Left,
                        nextTarget.Top - currentTarget.Top);
                }
                FloatingBarTargetMargin = nextTarget;
                // 先更新 bar.Margin（命中 keepWindow，不动 HWND），紧接着同帧清零 RenderTransform，
                // 视觉位置 margin_0 + shift*scale == newMargin + 0 逐像素恒等。
                UpdateFloatingBarWindowGeometry(force: true);
                SetFloatingBarCenterFollowShift(0.0);

                _floatingBarCenterFollowAlignedExtent = extent;
                _floatingBarCenterFollowAlignedMargin = newMargin;
                UpdateFloatingBarCenterFollowHeadAnchor(vertical, scale, extent, newMargin);
                RefreshFloatingBarSizeCache(true);

                if (_floatingBarCenterFollowCommitLogs < 80)
                {
                    _floatingBarCenterFollowCommitLogs++;
                    ToolbarRegistry.MotionTrace(
                        $"居中跟随 原子提交 mode={(holdCenter ? "center" : (FloatingBarHeadAtEnd ? "end-head" : "start-head"))} "
                        + $"extent={alignedExtent:F1}→{extent:F1} margin={marginNow:F1}→{newMargin:F1} shift={shift:F2}");
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"居中跟随失败: {ex.Message}", LogHelper.LogType.Warning);
                ResetFloatingBarCenterFollow();
            }
            finally
            {
                _floatingBarCenterFollowUpdating = false;
            }
        }

        private bool TryGetFloatingBarCenterFollowMetrics(
            out bool vertical, out double scale, out double extent, out double marginNow,
            bool ensureLayout = false)
        {
            vertical = IsVerticalToolbar;
            scale = vertical ? GetFloatingBarScaleY() : GetFloatingBarScaleX();
            extent = 0;
            marginNow = 0;

            if (!IsLoaded) return false;
            if (ViewboxFloatingBar == null || GridFloatingBarContainer == null) return false;
            if (ViewboxFloatingBar.Visibility != Visibility.Visible) return false;
            if (!ViewboxFloatingBar.IsVisible) return false;
            if (isFloatingBarFolded) return false;
            if (!(scale > 0) || !double.IsFinite(scale)) return false;

            if (ensureLayout)
            {
                ViewboxFloatingBar.UpdateLayout();
                extent = StackPanelFloatingBarRoot != null
                    ? (vertical ? StackPanelFloatingBarRoot.ActualHeight : StackPanelFloatingBarRoot.ActualWidth)
                    : (vertical ? ViewboxFloatingBar.ActualHeight : ViewboxFloatingBar.ActualWidth);
                if (extent <= 0.5) extent = MeasureFloatingBarExtent(vertical);
            }
            else
            {
                extent = MeasureFloatingBarExtent(vertical);
            }

            if (extent <= 0.5 || !double.IsFinite(extent)) return false;

            var margin = FloatingBarTargetMargin;
            marginNow = vertical ? margin.Top : margin.Left;
            return double.IsFinite(marginNow);
        }

        private void SetFloatingBarCenterFollowShift(double shift)
        {
            var host = GridFloatingBarContainer;
            if (host == null) return;

            if (_floatingBarCenterFollowTransform == null)
            {
                _floatingBarCenterFollowTransform = new TranslateTransform();
            }

            if (!ReferenceEquals(host.RenderTransform, _floatingBarCenterFollowTransform))
            {
                host.RenderTransform = _floatingBarCenterFollowTransform;
            }

            var transform = _floatingBarCenterFollowTransform;
            if (IsVerticalToolbar)
            {
                if (Math.Abs(transform.X) > FloatingBarCenterFollowEpsilon) transform.X = 0;
                if (Math.Abs(transform.Y - shift) > FloatingBarCenterFollowEpsilon) transform.Y = shift;
            }
            else
            {
                if (Math.Abs(transform.X - shift) > FloatingBarCenterFollowEpsilon) transform.X = shift;
                if (Math.Abs(transform.Y) > FloatingBarCenterFollowEpsilon) transform.Y = 0;
            }

            _floatingBarCenterFollowAppliedShift = shift;
        }

        private void ResetFloatingBarCenterFollow()
        {
            _floatingBarCenterFollowHeadAnchor = double.NaN;
            ClearFloatingBarAnimationPinnedHead();

            if (_floatingBarCenterFollowTransform != null)
            {
                if (Math.Abs(_floatingBarCenterFollowTransform.X) > FloatingBarCenterFollowEpsilon)
                    _floatingBarCenterFollowTransform.X = 0;
                if (Math.Abs(_floatingBarCenterFollowTransform.Y) > FloatingBarCenterFollowEpsilon)
                    _floatingBarCenterFollowTransform.Y = 0;
            }

            _floatingBarCenterFollowAppliedShift = 0;
            _floatingBarCenterFollowAlignedExtent = double.NaN;
            _floatingBarCenterFollowAlignedMargin = double.NaN;
        }

        private void CheckFloatingBarHeadJump(string tag)
        {
            if (isDragDropInEffect || !IsFloatingBarTraceEnabled) return;
            if (!TryGetFloatingBarHeadScreenPoint(out var point)) return;
            double now = IsVerticalToolbar ? point.Y : point.X;
            if (!double.IsFinite(now)) return;
            if (double.IsFinite(_floatingBarLastHeadScreen) &&
                Math.Abs(now - _floatingBarLastHeadScreen) > 4.0 && _floatingBarHeadJumpLogs < 60)
            {
                _floatingBarHeadJumpLogs++;
                FloatingBarTrace(
                    $"head-jump tag={tag} Δ={now - _floatingBarLastHeadScreen:F1} "
                    + $"prev={_floatingBarLastHeadScreen:F1} now={now:F1} " + FloatingBarGeoSnapshot());
                TraceFloatingBarFlipProbe($"head-jump:{tag}", _floatingBarCenterFollowAppliedShift);
            }
            _floatingBarLastHeadScreen = now;
        }

        private void CheckFloatingBarGripDrift(string tag)
        {
            if (isDragDropInEffect || !IsFloatingBarTraceEnabled) return;
            if (_floatingBarCenteredMode && !_floatingBarAnimationPinnedHeadActive) return;
            if (!double.IsFinite(_floatingBarCenterFollowHeadAnchor)) return;
            if (_floatingBarGripDriftLogs >= 300) return;

            bool vertical = IsVerticalToolbar;
            if (!TryGetFloatingBarHeadScreenAxis(vertical, out double gripAxis)) return;

            double dpi = GetFloatingBarDpiScale(vertical);
            if (!(dpi > 0)) return;

            double anchorAxis;
            try
            {
                Point origin = PointToScreen(new Point(0, 0));
                anchorAxis = (vertical ? origin.Y : origin.X) + _floatingBarCenterFollowHeadAnchor * dpi;
            }
            catch
            {
                return;
            }

            double drift = gripAxis - anchorAxis;
            if (Math.Abs(drift) <= 0.75) return;

            _floatingBarGripDriftLogs++;
            FloatingBarTrace(
                $"grip-drift tag={tag} Δ={drift:F2} grip={gripAxis:F1} anchorPx={anchorAxis:F1} "
                + $"anchor={_floatingBarCenterFollowHeadAnchor:F1} dpi={dpi:F3} {FloatingBarGeoSnapshot()}");
        }

        private void RecordFloatingBarCenterTarget(
            bool vertical, Point pos, double floatingBarWidth, double floatingBarHeight)
        {
            if (vertical)
            {
                _floatingBarCenterLineTarget = pos.Y + floatingBarHeight / 2.0;
                _floatingBarCenterLeftTarget = pos.X;
            }
            else
            {
                _floatingBarCenterLineTarget = pos.X + floatingBarWidth / 2.0;
                _floatingBarCenterTopTarget = pos.Y;
            }
            _floatingBarCenterTargetIsVertical = vertical;
        }

        private void TrySnapFloatingBarToCenteredPosition()
        {
            try
            {
                bool vertical = IsVerticalToolbar;
                if (isFloatingBarFolded) return;
                if (ViewboxFloatingBar == null) return;
                if (double.IsNaN(_floatingBarCenterLineTarget)) return;
                if (_floatingBarCenterTargetIsVertical != vertical) return;
                if (vertical ? double.IsNaN(_floatingBarCenterLeftTarget) : double.IsNaN(_floatingBarCenterTopTarget))
                    return;

                var margin = FloatingBarTargetMargin;
                if (margin.Left < -1 || margin.Top < -1) return;

                double barExtent = vertical ? GetFloatingBarScaledHeight() : GetFloatingBarScaledWidth();
                if (!(barExtent > 0) || !double.IsFinite(barExtent)) return;

                double screenWidth = GetFloatingBarScreenWidth(UseWorkingAreaForFloatingBar);
                double screenHeight = GetFloatingBarScreenHeight(UseWorkingAreaForFloatingBar);
                double screenExtent = vertical ? screenHeight : screenWidth;

                // 自动翻转后仍处于非预设方向时：
                // - 若开启「空间充足时自动翻回」，说明此时依然贴边受限、不得误吸回居中；
                // - 若关闭「空间充足时自动翻回」（默认），只要当前把手并不处于贴边受限区
                //   （排除超宽/超高栏被贴边挤在中央附近的误吸），即可保持翻转方向正常吸附进入居中模式。
                if (Settings.Appearance.AutoFlipWhenSpaceInsufficient && FloatingBarHeadAtEnd != PreferredFloatingBarHeadAtEnd)
                {
                    if (Settings.Appearance.AutoFlipBackWhenSpaceSufficient) return;

                    double headPos = vertical ? GetCurrentFloatingBarHeadTop() : GetCurrentFloatingBarHeadLeft();
                    double headExtent = vertical ? GetFloatingBarHeadScaledHeight() : GetFloatingBarHeadScaledWidth();
                    if (screenExtent > 0 && double.IsFinite(screenExtent) && double.IsFinite(headPos) && headExtent > 0)
                    {
                        // 居中吸附是用户显式落位，不借用换边动画的 20px 防抖。
                        // 只要求翻回预设把手方向的一侧能容纳工具内容；贴边放不下时仍拒绝误吸。
                        double oppositeSpace = FloatingBarHeadAtEnd
                            ? screenExtent - headPos - headExtent
                            : headPos;
                        bool wouldFitPreferred = oppositeSpace >= Math.Max(0, barExtent - headExtent);
                        if (!wouldFitPreferred) return;
                    }
                }

                double targetLeft;
                double targetTop;
                if (vertical)
                {
                    targetLeft = _floatingBarCenterLeftTarget;
                    targetTop = _floatingBarCenterLineTarget - barExtent / 2.0;
                    if (screenHeight > 0 && double.IsFinite(screenHeight))
                    {
                        targetTop = ClampFloatingBarLeft(targetTop, barExtent, screenHeight);
                    }

                    if (Math.Abs(margin.Left - targetLeft) > FloatingBarCenterSnapCrossTolerance) return;
                    if (Math.Abs(margin.Top - targetTop) > FloatingBarCenterSnapAlongTolerance) return;
                }
                else
                {
                    targetLeft = _floatingBarCenterLineTarget - barExtent / 2.0;
                    if (screenWidth > 0 && double.IsFinite(screenWidth))
                    {
                        targetLeft = ClampFloatingBarLeft(targetLeft, barExtent, screenWidth);
                    }
                    targetTop = _floatingBarCenterTopTarget;

                    if (Math.Abs(margin.Left - targetLeft) > FloatingBarCenterSnapAlongTolerance) return;
                    if (Math.Abs(margin.Top - targetTop) > FloatingBarCenterSnapCrossTolerance) return;
                }

                _floatingBarCenteredMode = true;
                _floatingBarRestoreCenteredAfterExpand = false;
                SaveFloatingBarHeadPosition(NoFloatingBarHeadPosition);

                ToolbarRegistry.MotionTrace(
                    $"居中吸附 命中 vertical={vertical} margin=({margin.Left:F1},{margin.Top:F1})→目标=({targetLeft:F1},{targetTop:F1})");

                ViewboxFloatingBar.BeginAnimation(MarginProperty, null);
                ResetFloatingBarCenterFollow();
                FloatingBarTraceSnapshot($"center-snap target=({targetLeft:F1},{targetTop:F1}) line={_floatingBarCenterLineTarget:F1}");
                MoveFloatingBarTo(new Thickness(targetLeft, targetTop, -2000, -200), animate: true);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"居中吸附失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private double GetFloatingBarScaleY()
        {
            var scale = ViewboxFloatingBarScaleTransform?.ScaleY ?? 1;
            return scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale) ? scale : 1;
        }
    }
}
