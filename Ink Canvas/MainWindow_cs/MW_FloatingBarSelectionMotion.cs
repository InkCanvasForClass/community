using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏选中态。选中框和高光条现在属于按钮自身的视觉树，
    /// 因此按钮参与展开、换边、缩放或平移时，高光会在同一布局帧内一起移动。
    /// </summary>
    public partial class MainWindow
    {
        private const double SelectionIndicatorEnterSeconds = 0.36;

        private ToolbarImageButton _selectionTrackedButton;

        internal bool IsSelectionIndicatorTracking =>
            _selectionTrackedButton?.IsSelectionVisualAnimating == true;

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
            if (TargetButtonCannotShowHighlight(targetButton))
            {
                ResetFloatingBarSelectionTrackingState();
                return;
            }

            var backgroundBrush = InkResourceCache.GetBrush(highlightBackgroundColor);
            var indicatorBrush = InkResourceCache.GetBrush(highlightBarColor);
            if (sameTool && ReferenceEquals(_selectionTrackedButton, targetButton))
            {
                targetButton.SelectionBackgroundElement.Background = backgroundBrush;
                targetButton.SelectionIndicatorElement.Background = indicatorBrush;
                return;
            }

            bool animate = previousButton != null && !sameTool;
            double initialAxisOffset = animate
                ? ResolveSelectionIndicatorOffset(container, previousButton, targetButton, isVertical)
                : 0.0;

            if (previousButton != null && !ReferenceEquals(previousButton, targetButton))
            {
                previousButton.HideSelectionVisuals(animate: false, durationSeconds: 0);
            }

            targetButton.ShowSelectionVisuals(
                backgroundBrush,
                indicatorBrush,
                animate,
                AnimationSpeed.Scale(SelectionIndicatorEnterSeconds),
                initialAxisOffset);

            _selectionTrackedButton = targetButton;

            ToolbarRegistry.MotionTrace(
                $"选中态附着到按钮 mode={mode} vertical={isVertical} " +
                $"animate={animate} offset={initialAxisOffset:F2} " +
                $"speed={AnimationSpeed.Multiplier:0.##}x");
        }

        private static bool TargetButtonCannotShowHighlight(ToolbarImageButton targetButton)
        {
            return targetButton == null
                || targetButton.Visibility != Visibility.Visible
                || !targetButton.IsVisible
                || ToolbarRegistry.IsElementHiding(targetButton);
        }

        private static double ResolveSelectionIndicatorOffset(
            FrameworkElement container,
            ToolbarImageButton previousButton,
            ToolbarImageButton targetButton,
            bool isVertical)
        {
            try
            {
                var previousIndicator = previousButton.SelectionIndicatorElement;
                var targetIndicator = targetButton.SelectionIndicatorElement;
                if (previousIndicator == null || targetIndicator == null || container == null)
                    return 0.0;

                Point oldCenter = previousIndicator
                    .TransformToAncestor(container)
                    .Transform(new Point(previousIndicator.ActualWidth * 0.5, previousIndicator.ActualHeight * 0.5));
                Point oldInTarget = container.TransformToDescendant(targetButton).Transform(oldCenter);
                Point targetCenter = targetIndicator
                    .TransformToAncestor(targetButton)
                    .Transform(new Point(targetIndicator.ActualWidth * 0.5, targetIndicator.ActualHeight * 0.5));
                double offset = isVertical
                    ? oldInTarget.Y - targetCenter.Y
                    : oldInTarget.X - targetCenter.X;
                return double.IsFinite(offset) ? offset : 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        internal void SyncFloatingBarSelectionOnLayoutFrame()
        {
            // 选中视觉是按钮子元素，不再需要逐帧换算屏幕坐标。
        }

        internal void ClearFloatingBarSelectionClipIfSettled()
        {
            // 选中视觉不再通过外部 Canvas 裁剪。
        }

        internal void ResetFloatingBarSelectionTrackingState()
        {
            var tracked = _selectionTrackedButton;
            _selectionTrackedButton = null;
            if (tracked != null)
                tracked.HideSelectionVisuals(animate: false, durationSeconds: 0);

            if (_lastHighlightButton != null && !ReferenceEquals(_lastHighlightButton, tracked))
                _lastHighlightButton.HideSelectionVisuals(animate: false, durationSeconds: 0);
        }

        internal void StopFloatingBarSelectionTracker()
        {
            // 动画由按钮自己的 Opacity/TranslateTransform 完成，切换按钮时会自然重定向。
        }
    }
}
