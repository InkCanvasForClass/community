using System;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 带间距的堆叠面板，替代 iNKORE 的 <c>ikw:SimpleStackPanel</c>。
    /// 纯 WPF 实现（Panel + Measure/Arrange 重写），不依赖任何主题资源。
    /// </summary>
    public class SimpleStackPanel : Panel
    {
        public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
            nameof(Orientation), typeof(Orientation), typeof(SimpleStackPanel),
            new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
            nameof(Spacing), typeof(double), typeof(SimpleStackPanel),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public Orientation Orientation
        {
            get => (Orientation)GetValue(OrientationProperty);
            set => SetValue(OrientationProperty, value);
        }

        public double Spacing
        {
            get => (double)GetValue(SpacingProperty);
            set => SetValue(SpacingProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var vertical = Orientation == Orientation.Vertical;
            double total = 0;
            double max = 0;
            var count = 0;

            foreach (UIElement child in InternalChildren)
            {
                if (child == null) continue;
                if (child.Visibility == Visibility.Collapsed) continue;
                if (vertical)
                {
                    child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                    total += child.DesiredSize.Height;
                    max = Math.Max(max, child.DesiredSize.Width);
                }
                else
                {
                    child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                    total += child.DesiredSize.Width;
                    max = Math.Max(max, child.DesiredSize.Height);
                }
                count++;
            }

            if (count > 1) total += Spacing * (count - 1);
            return vertical ? new Size(max, total) : new Size(total, max);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var vertical = Orientation == Orientation.Vertical;
            double offset = 0;

            foreach (UIElement child in InternalChildren)
            {
                if (child == null) continue;
                if (child.Visibility == Visibility.Collapsed) continue;
                if (vertical)
                {
                    child.Arrange(new Rect(0, offset, finalSize.Width, child.DesiredSize.Height));
                    offset += child.DesiredSize.Height + Spacing;
                }
                else
                {
                    child.Arrange(new Rect(offset, 0, child.DesiredSize.Width, finalSize.Height));
                    offset += child.DesiredSize.Width + Spacing;
                }
            }

            return finalSize;
        }
    }
}
