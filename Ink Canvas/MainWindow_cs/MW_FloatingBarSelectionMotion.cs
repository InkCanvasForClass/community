using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏选中指示栏（<c>SelectionBGFloatingBar</c> &amp; <c>IndicatorBarFloatingBar</c>）的
    /// 实时几何对齐与连续动画协调器：
    /// <list type="bullet">
    /// <item>消除 <c>IsElementMoving</c> 直接 return 导致的指示器滞留/瞬移，在左侧/上方/下方/右侧展开、收拢、PPT 切换、折叠等所有动画帧上持续跟随目标按钮；</item>
    /// <item>统一清除 XAML 残留的 <c>Canvas.Bottom/Right</c> 锚点并兼容缩放/紧凑/折叠透明度；</item>
    /// <item>在动画过程中将指示层裁剪到活动胶囊与拖动把手之外，杜绝高亮浮出胶囊或压过把手；</item>
    /// <item>用与按钮位移同拍的 <see cref="CompositionTarget.Rendering"/> 连续首尾插值取代固定 Storyboard 关键帧，打断/反向零跳变。</item>
    /// </list>
    /// </summary>
    public partial class MainWindow
    {
        private const double IndicatorStretchDurationSeconds = 0.26;
        private const double IndicatorStretchLeadFraction = 0.55;
        private const double IndicatorStretchTrailDelayFraction = 0.25;
        private const double IndicatorMaxFrameDeltaSeconds = 0.04;
        private const double IndicatorNominalLengthDip = 16.0;
        private const double IndicatorNominalThicknessDip = 3.0;
        private const double SelectionBoxCrossExtentDip = 43.0;
        private const double SelectionInnerOffsetDip = 2.0;
        private const double IndicatorCrossOffsetDip = 47.0;

        private readonly struct FloatingBarSelectionGeometry
        {
            public readonly bool IsValid;
            public readonly bool IsVertical;
            public readonly double SelectionLeft;
            public readonly double SelectionTop;
            public readonly double SelectionWidth;
            public readonly double SelectionHeight;
            public readonly double IndicatorLeft;
            public readonly double IndicatorTop;
            public readonly double IndicatorWidth;
            public readonly double IndicatorHeight;
            public readonly double Opacity;
            public readonly Geometry ClipGeometry;

            public FloatingBarSelectionGeometry(
                bool isValid,
                bool isVertical,
                double selectionLeft,
                double selectionTop,
                double selectionWidth,
                double selectionHeight,
                double indicatorLeft,
                double indicatorTop,
                double indicatorWidth,
                double indicatorHeight,
                double opacity,
                Geometry clipGeometry)
            {
                IsValid = isValid;
                IsVertical = isVertical;
                SelectionLeft = selectionLeft;
                SelectionTop = selectionTop;
                SelectionWidth = selectionWidth;
                SelectionHeight = selectionHeight;
                IndicatorLeft = indicatorLeft;
                IndicatorTop = indicatorTop;
                IndicatorWidth = indicatorWidth;
                IndicatorHeight = indicatorHeight;
                Opacity = opacity;
                ClipGeometry = clipGeometry;
            }
        }

        private bool _indicatorTrackerHooked;
        private bool _selectionFollowHooked;
        private bool _indicatorTrackerActive;
        private bool _indicatorTrackerVertical;
        private double _indicatorFromStart;
        private double _indicatorFromEnd;
        private readonly Stopwatch _indicatorTrackerClock = new();
        private double _indicatorTrackerElapsed;
        private ToolbarImageButton _selectionTrackedButton;
        private bool _selectionLastVertical;
        private Rect _deferredIndicatorSourceRect = Rect.Empty;

        private bool IsSelectionIndicatorTracking => _indicatorTrackerActive;

        internal void ApplyFloatingBarSelectionVisuals(
            FrameworkElement container,
            ToolbarImageButton targetButton,
            Border selectionBG,
            Border indicatorBar,
            ToolbarImageButton previousButton,
            bool sameTool,
            string mode,
            bool isVertical,
            Color highlightBackgroundColor,
            Color highlightBarColor)
        {
            if (container == null || selectionBG == null || indicatorBar == null)
                return;

            if (ToolbarRegistry.IsSideSwitching || targetButton == null || targetButton.Visibility != Visibility.Visible)
            {
                StopFloatingBarSelectionTracker();
                HideAllSelectionHighlights();
                return;
            }

            if (!TryComputeSelectionTargetGeometry(container, targetButton, isVertical, out var geo))
            {
                if (indicatorBar.IsVisible && _selectionLastVertical == isVertical)
                {
                    try
                    {
                        _deferredIndicatorSourceRect = indicatorBar.TransformToAncestor(container)
                            .TransformBounds(new Rect(indicatorBar.RenderSize));
                    }
                    catch
                    {
                        _deferredIndicatorSourceRect = Rect.Empty;
                    }
                }
                StopFloatingBarSelectionTracker();
                DeferFloatingBarHighlightIfLayoutPending(mode);
                return;
            }

            if (ToolbarRegistry.IsElementHiding(targetButton) && geo.Opacity <= 0.02)
            {
                StopFloatingBarSelectionTracker();
                HideAllSelectionHighlights();
                return;
            }

            selectionBG.Background = InkResourceCache.GetBrush(highlightBackgroundColor);
            indicatorBar.Background = InkResourceCache.GetBrush(highlightBarColor);

            ApplySelectionBackgroundGeometry(selectionBG, geo);
            ApplySelectionCanvasClip(geo.ClipGeometry);

            if (ToolbarRegistry.IsMotionActive || ToolbarRegistry.IsExtentAnimating)
                EnsureSelectionFollowRendering();

            bool sameTrackedButton = ReferenceEquals(_selectionTrackedButton, targetButton);
            bool continuingStretch = _indicatorTrackerActive
                && indicatorBar.IsVisible
                && sameTrackedButton
                && _selectionLastVertical == isVertical;

            Rect source = Rect.Empty;
            if (!continuingStretch && _selectionLastVertical == isVertical)
            {
                if (previousButton != null && indicatorBar.IsVisible && !sameTool)
                {
                    try
                    {
                        source = indicatorBar.TransformToAncestor(container).TransformBounds(new Rect(indicatorBar.RenderSize));
                    }
                    catch
                    {
                        source = Rect.Empty;
                    }
                }
                else if (!_deferredIndicatorSourceRect.IsEmpty)
                {
                    source = _deferredIndicatorSourceRect;
                }
            }
            _deferredIndicatorSourceRect = Rect.Empty;

            _selectionTrackedButton = targetButton;
            _selectionLastVertical = isVertical;

            if (continuingStretch)
            {
                RenderSelectionIndicatorStretchFrame(indicatorBar, geo, advanceClock: false);
                return;
            }

            StopFloatingBarIndicatorMotion(indicatorBar);

            if (!source.IsEmpty)
            {
                double span = isVertical ? source.Height : source.Width;
                if (span > 0)
                {
                    StartFloatingBarIndicatorTracker(
                        indicatorBar,
                        isVertical,
                        isVertical ? source.Top : source.Left,
                        isVertical ? source.Bottom : source.Right,
                        geo);
                    return;
                }
            }

            StopFloatingBarSelectionTracker();
            ApplyRestingSelectionIndicatorGeometry(indicatorBar, geo);
        }

        internal void SyncFloatingBarSelectionOnLayoutFrame()
        {
            if (ToolbarRegistry.IsSideSwitching)
            {
                StopFloatingBarSelectionTracker();
                HideAllSelectionHighlights();
                return;
            }

            // 逐帧只做几何对齐：不碰按钮选中弹簧、不重新发起高光请求、不排延迟重试，
            // 避免与居中跟随/折叠落位抢同一批布局写值。
            var container = GridFloatingBarContainer;
            var selectionBG = SelectionBGFloatingBar;
            var indicatorBar = IndicatorBarFloatingBar;
            var target = _selectionTrackedButton;

            if (container == null || selectionBG == null || indicatorBar == null
                || !indicatorBar.IsVisible || target == null
                || target.Visibility != Visibility.Visible)
            {
                return;
            }

            if (!TryComputeSelectionTargetGeometry(container, target, _selectionLastVertical, out var geo))
                return;

            ApplySelectionBackgroundGeometry(selectionBG, geo);
            ApplySelectionCanvasClip(geo.ClipGeometry);

            if (_indicatorTrackerActive)
                RenderSelectionIndicatorStretchFrame(indicatorBar, geo, advanceClock: false);
            else
                ApplyRestingSelectionIndicatorGeometry(indicatorBar, geo);
        }

        internal void ClearFloatingBarSelectionClipIfSettled()
        {
            if (IndicatorBarFloatingBar == null || !IndicatorBarFloatingBar.IsVisible)
            {
                StopFloatingBarSelectionTracker();
            }

            if (!ToolbarRegistry.IsMotionActive && !ToolbarRegistry.IsSideSwitching)
            {
                StopSelectionFollowRendering();
                SyncFloatingBarSelectionOnLayoutFrame();
                CanvasFloatingBarSelection?.ClearValue(UIElement.ClipProperty);
            }
        }

        /// <summary>
        /// 选中框/指示条逐帧跟随时机：必须在布局与合成帧之后读取按钮几何，
        /// 否则胶囊跨度（Border.Width）刚写入、布局尚未提交时读到的还是上一帧位置，
        /// 会看到高光落后按钮十几像素。
        /// </summary>
        private void EnsureSelectionFollowRendering()
        {
            if (_selectionFollowHooked) return;
            _selectionFollowHooked = true;
            CompositionTarget.Rendering += OnSelectionFollowRendering;
        }

        private void StopSelectionFollowRendering()
        {
            if (!_selectionFollowHooked) return;
            _selectionFollowHooked = false;
            CompositionTarget.Rendering -= OnSelectionFollowRendering;
        }

        private void OnSelectionFollowRendering(object sender, EventArgs e)
        {
            if (!ToolbarRegistry.IsMotionActive && !ToolbarRegistry.IsSideSwitching)
            {
                StopSelectionFollowRendering();
                SyncFloatingBarSelectionOnLayoutFrame();
                CanvasFloatingBarSelection?.ClearValue(UIElement.ClipProperty);
                return;
            }

            SyncFloatingBarSelectionOnLayoutFrame();
        }

        private void StartFloatingBarIndicatorTracker(
            Border indicatorBar,
            bool isVertical,
            double fromStart,
            double fromEnd,
            FloatingBarSelectionGeometry geo)
        {
            _indicatorTrackerActive = true;
            _indicatorTrackerVertical = isVertical;
            _indicatorFromStart = fromStart;
            _indicatorFromEnd = fromEnd;
            _indicatorTrackerElapsed = 0.0;
            _indicatorTrackerClock.Restart();

            if (!_indicatorTrackerHooked)
            {
                _indicatorTrackerHooked = true;
                CompositionTarget.Rendering += OnIndicatorTrackerRendering;
            }

            RenderSelectionIndicatorStretchFrame(indicatorBar, geo, advanceClock: false);
        }

        internal void ResetFloatingBarSelectionTrackingState()
        {
            StopFloatingBarSelectionTracker();
            StopSelectionFollowRendering();
            CanvasFloatingBarSelection?.ClearValue(UIElement.ClipProperty);
            _selectionTrackedButton = null;
            _deferredIndicatorSourceRect = Rect.Empty;
        }

        internal void StopFloatingBarSelectionTracker()
        {
            _indicatorTrackerActive = false;
            _indicatorTrackerClock.Reset();
            _indicatorTrackerElapsed = 0.0;
            if (_indicatorTrackerHooked)
            {
                _indicatorTrackerHooked = false;
                CompositionTarget.Rendering -= OnIndicatorTrackerRendering;
            }
        }

        private void OnIndicatorTrackerRendering(object sender, EventArgs e)
        {
            if (!_indicatorTrackerActive)
            {
                StopFloatingBarSelectionTracker();
                return;
            }

            var container = GridFloatingBarContainer;
            var indicatorBar = IndicatorBarFloatingBar;
            var selectionBG = SelectionBGFloatingBar;
            var targetButton = _selectionTrackedButton;

            if (container == null || indicatorBar == null || selectionBG == null
                || !indicatorBar.IsVisible || targetButton == null || targetButton.Visibility != Visibility.Visible
                || ToolbarRegistry.IsSideSwitching)
            {
                StopFloatingBarSelectionTracker();
                if (indicatorBar != null) indicatorBar.RenderTransform = Transform.Identity;
                return;
            }

            if (!TryComputeSelectionTargetGeometry(container, targetButton, _indicatorTrackerVertical, out var geo))
                return;

            ApplySelectionBackgroundGeometry(selectionBG, geo);
            ApplySelectionCanvasClip(geo.ClipGeometry);
            RenderSelectionIndicatorStretchFrame(indicatorBar, geo, advanceClock: true);
        }

        private void RenderSelectionIndicatorStretchFrame(
            Border indicatorBar,
            FloatingBarSelectionGeometry geo,
            bool advanceClock)
        {
            if (advanceClock)
            {
                double dt = _indicatorTrackerClock.Elapsed.TotalSeconds;
                _indicatorTrackerClock.Restart();
                if (dt > IndicatorMaxFrameDeltaSeconds) dt = IndicatorMaxFrameDeltaSeconds;
                if (dt > 0) _indicatorTrackerElapsed += dt;
            }

            double duration = AnimationSpeed.Scale(IndicatorStretchDurationSeconds);
            if (duration < 1e-4) duration = 1e-4;
            double t = InkeysCurveMath.Clamp01(_indicatorTrackerElapsed / duration);

            if (t >= 1.0)
            {
                StopFloatingBarSelectionTracker();
                ApplyRestingSelectionIndicatorGeometry(indicatorBar, geo);
                return;
            }

            double targetStart = geo.IsVertical ? geo.IndicatorTop : geo.IndicatorLeft;
            double targetSpan = geo.IsVertical ? geo.IndicatorHeight : geo.IndicatorWidth;
            double targetEnd = targetStart + targetSpan;

            double fromCenter = (_indicatorFromStart + _indicatorFromEnd) * 0.5;
            double targetCenter = (targetStart + targetEnd) * 0.5;
            bool movingForward = targetCenter >= fromCenter;

            double leadProgress = EaseOutCubic(Math.Min(1.0, t / IndicatorStretchLeadFraction));
            double trailT = t <= IndicatorStretchTrailDelayFraction
                ? 0.0
                : (t - IndicatorStretchTrailDelayFraction) / (1.0 - IndicatorStretchTrailDelayFraction);
            double trailProgress = EaseOutCubic(trailT);

            double curStart = _indicatorFromStart + (targetStart - _indicatorFromStart) * (movingForward ? trailProgress : leadProgress);
            double curEnd = _indicatorFromEnd + (targetEnd - _indicatorFromEnd) * (movingForward ? leadProgress : trailProgress);
            if (curEnd < curStart)
            {
                double mid = (curStart + curEnd) * 0.5;
                curStart = mid;
                curEnd = mid;
            }
            double curSpan = Math.Max(1.0, curEnd - curStart);

            ClearConflictingCanvasAttachments(indicatorBar);
            System.Windows.Controls.Canvas.SetLeft(indicatorBar, geo.IndicatorLeft);
            System.Windows.Controls.Canvas.SetTop(indicatorBar, geo.IndicatorTop);
            indicatorBar.Width = geo.IsVertical ? geo.IndicatorWidth : curSpan;
            indicatorBar.Height = geo.IsVertical ? curSpan : geo.IndicatorHeight;
            indicatorBar.Opacity = geo.Opacity;
            indicatorBar.Visibility = Visibility.Visible;

            double offset = curStart - targetStart;
            // 在倒向收缩阶段（头端已先到达 targetStart、尾端还在收缩），Translate(0,0) 的 Value.IsIdentity
            // 会提前变 true 让外部误判指示条已静止；保留 0.001 DIP 微量偏移直至整段收缩完再归零 Identity。
            if (Math.Abs(offset) < 1e-3)
            {
                offset = 1e-3;
            }
            indicatorBar.RenderTransform = geo.IsVertical
                ? new TranslateTransform(0.0, offset)
                : new TranslateTransform(offset, 0.0);
        }

        private static void ApplySelectionBackgroundGeometry(Border selectionBG, FloatingBarSelectionGeometry geo)
        {
            ClearConflictingCanvasAttachments(selectionBG);
            selectionBG.Width = geo.SelectionWidth;
            selectionBG.Height = geo.SelectionHeight;
            System.Windows.Controls.Canvas.SetLeft(selectionBG, geo.SelectionLeft);
            System.Windows.Controls.Canvas.SetTop(selectionBG, geo.SelectionTop);
            selectionBG.Opacity = geo.Opacity;
            selectionBG.Visibility = Visibility.Visible;
        }

        private static void ApplyRestingSelectionIndicatorGeometry(Border indicatorBar, FloatingBarSelectionGeometry geo)
        {
            ClearConflictingCanvasAttachments(indicatorBar);
            System.Windows.Controls.Canvas.SetLeft(indicatorBar, geo.IndicatorLeft);
            System.Windows.Controls.Canvas.SetTop(indicatorBar, geo.IndicatorTop);
            indicatorBar.Width = geo.IndicatorWidth;
            indicatorBar.Height = geo.IndicatorHeight;
            indicatorBar.Opacity = geo.Opacity;
            indicatorBar.RenderTransform = Transform.Identity;
            indicatorBar.Visibility = Visibility.Visible;
        }

        private void ApplySelectionCanvasClip(Geometry clipGeometry)
        {
            var canvas = CanvasFloatingBarSelection;
            if (canvas == null) return;
            if (clipGeometry == null)
                canvas.ClearValue(UIElement.ClipProperty);
            else
                canvas.Clip = clipGeometry;
        }

        private static void ClearConflictingCanvasAttachments(UIElement element)
        {
            element.ClearValue(System.Windows.Controls.Canvas.BottomProperty);
            element.ClearValue(System.Windows.Controls.Canvas.RightProperty);
        }

        private bool TryComputeSelectionTargetGeometry(
            FrameworkElement container,
            ToolbarImageButton targetButton,
            bool isVertical,
            out FloatingBarSelectionGeometry geometry)
        {
            geometry = default;
            if (container == null || targetButton == null) return false;

            Size renderSize = targetButton.RenderSize;
            if (!targetButton.IsMeasureValid || !targetButton.IsArrangeValid || renderSize.Width < 8 || renderSize.Height < 8)
                return false;

            Rect visualBounds;
            try
            {
                visualBounds = targetButton.TransformToAncestor(container).TransformBounds(new Rect(renderSize));
            }
            catch
            {
                return false;
            }

            if (visualBounds.Width < 4 || visualBounds.Height < 4
                || !double.IsFinite(visualBounds.Left) || !double.IsFinite(visualBounds.Top))
            {
                return false;
            }

            double scaleX = renderSize.Width > 0.5 ? visualBounds.Width / renderSize.Width : 1.0;
            double scaleY = renderSize.Height > 0.5 ? visualBounds.Height / renderSize.Height : 1.0;
            if (!double.IsFinite(scaleX) || scaleX <= 0.05) scaleX = 1.0;
            if (!double.IsFinite(scaleY) || scaleY <= 0.05) scaleY = 1.0;

            double selectionWidth, selectionHeight, selectionLeft, selectionTop;
            double indicatorWidth, indicatorHeight, indicatorLeft, indicatorTop;

            if (isVertical)
            {
                selectionWidth = SelectionBoxCrossExtentDip * scaleX;
                selectionHeight = visualBounds.Height;
                selectionLeft = visualBounds.Left + SelectionInnerOffsetDip * scaleX;
                selectionTop = visualBounds.Top;

                indicatorWidth = IndicatorNominalThicknessDip * scaleX;
                indicatorHeight = IndicatorNominalLengthDip * scaleY;
                indicatorLeft = visualBounds.Left + IndicatorCrossOffsetDip * scaleX;
                indicatorTop = visualBounds.Top + Math.Max(0.0, (visualBounds.Height - indicatorHeight) / 2.0);
            }
            else
            {
                selectionWidth = visualBounds.Width;
                selectionHeight = SelectionBoxCrossExtentDip * scaleY;
                selectionLeft = visualBounds.Left;
                selectionTop = visualBounds.Top + SelectionInnerOffsetDip * scaleY;

                indicatorWidth = IndicatorNominalLengthDip * scaleX;
                indicatorHeight = IndicatorNominalThicknessDip * scaleY;
                indicatorLeft = visualBounds.Left + Math.Max(0.0, (visualBounds.Width - indicatorWidth) / 2.0);
                indicatorTop = visualBounds.Top + IndicatorCrossOffsetDip * scaleY;
            }

            Border owningSegment = FindOwningRootSegmentBorder(targetButton);
            double opacity = Math.Clamp(targetButton.Opacity, 0.0, 1.0);
            if (owningSegment != null && owningSegment.Opacity < 0.999)
            {
                // 独立胶囊按 √p 拆分表面与子项透明度；多组件胶囊在 Border 上始终为 1.0。
                opacity = Math.Clamp(opacity * owningSegment.Opacity, 0.0, 1.0);
            }

            Geometry clipGeometry = ComputeSelectionMotionClipGeometry(
                container,
                owningSegment,
                new Rect(selectionLeft, selectionTop, selectionWidth, selectionHeight),
                new Rect(indicatorLeft, indicatorTop, indicatorWidth, indicatorHeight));

            geometry = new FloatingBarSelectionGeometry(
                isValid: true,
                isVertical: isVertical,
                selectionLeft: selectionLeft,
                selectionTop: selectionTop,
                selectionWidth: selectionWidth,
                selectionHeight: selectionHeight,
                indicatorLeft: indicatorLeft,
                indicatorTop: indicatorTop,
                indicatorWidth: indicatorWidth,
                indicatorHeight: indicatorHeight,
                opacity: opacity,
                clipGeometry: clipGeometry);
            return true;
        }

        private Border FindOwningRootSegmentBorder(DependencyObject element)
        {
            var rootPanel = StackPanelFloatingBarRoot;
            if (rootPanel == null || element == null) return null;

            DependencyObject current = element;
            while (current != null)
            {
                var parent = VisualTreeHelper.GetParent(current);
                if (ReferenceEquals(parent, rootPanel))
                {
                    return current as Border;
                }
                current = parent;
            }
            return null;
        }

        private Geometry ComputeSelectionMotionClipGeometry(
            FrameworkElement container,
            Border owningSegment,
            Rect selectionRect,
            Rect indicatorRect)
        {
            if (!ToolbarRegistry.IsMotionActive && !ToolbarRegistry.IsSideSwitching)
                return null;

            Rect? segmentClipRect = null;
            if (owningSegment != null && owningSegment.ClipToBounds)
            {
                try
                {
                    segmentClipRect = owningSegment.TransformToAncestor(container)
                        .TransformBounds(new Rect(owningSegment.RenderSize));
                }
                catch
                {
                    segmentClipRect = null;
                }
            }

            Rect? dragHandleRect = null;
            var dragHandle = FindDragHandleInRoot();
            if (dragHandle != null && dragHandle.IsVisible)
            {
                try
                {
                    var rect = dragHandle.TransformToAncestor(container)
                        .TransformBounds(new Rect(dragHandle.RenderSize));
                    if (rect.IntersectsWith(selectionRect) || rect.IntersectsWith(indicatorRect))
                        dragHandleRect = rect;
                }
                catch
                {
                    dragHandleRect = null;
                }
            }

            if (segmentClipRect == null && dragHandleRect == null)
                return null;

            Rect outerRect = segmentClipRect ?? new Rect(-64.0, -64.0,
                Math.Max(2048.0, container.ActualWidth + 128.0),
                Math.Max(2048.0, container.ActualHeight + 128.0));

            Geometry baseClip = new RectangleGeometry(outerRect);
            if (dragHandleRect == null)
                return baseClip;

            return new CombinedGeometry(GeometryCombineMode.Exclude, baseClip, new RectangleGeometry(dragHandleRect.Value));
        }

        private static double EaseOutCubic(double t)
        {
            double u = 1.0 - InkeysCurveMath.Clamp01(t);
            return 1.0 - u * u * u;
        }
    }
}
