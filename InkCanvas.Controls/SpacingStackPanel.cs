using System;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 简易堆叠面板（纯 WPF），支持 Orientation 与 Spacing，
    /// 用于替代旧 iNKORE 的 SimpleStackPanel。
    /// </summary>
    public class SpacingStackPanel : Panel
    {
        public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
            nameof(Orientation), typeof(Orientation), typeof(SpacingStackPanel),
            new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
            nameof(Spacing), typeof(double), typeof(SpacingStackPanel),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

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
            double spacing = Spacing;
            double width = 0;
            double height = 0;
            bool vertical = Orientation == Orientation.Vertical;
            bool hasVisibleChild = false;

            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                if (vertical)
                {
                    child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                    width = Math.Max(width, child.DesiredSize.Width);
                    height += child.DesiredSize.Height;
                }
                else
                {
                    child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                    width += child.DesiredSize.Width;
                    height = Math.Max(height, child.DesiredSize.Height);
                }

                if (hasVisibleChild)
                {
                    if (vertical) height += spacing;
                    else width += spacing;
                }

                hasVisibleChild = true;
            }

            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double spacing = Spacing;
            double offset = 0;
            bool vertical = Orientation == Orientation.Vertical;

            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                if (vertical)
                {
                    double childHeight = child.DesiredSize.Height;
                    child.Arrange(new Rect(0, offset, finalSize.Width, childHeight));
                    offset += childHeight + spacing;
                }
                else
                {
                    double childWidth = child.DesiredSize.Width;
                    child.Arrange(new Rect(offset, 0, childWidth, finalSize.Height));
                    offset += childWidth + spacing;
                }
            }

            return finalSize;
        }
    }
}
