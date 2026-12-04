using System;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// OOBE 使用的带间距 StackPanel，替代 iNKORE 的 SimpleStackPanel。
    /// WPF 原生 StackPanel 与 HandyControls 的 SimpleStackPanel 都没有 Spacing。
    /// </summary>
    public class OobeStackPanel : Panel
    {
        public static readonly DependencyProperty OrientationProperty =
            StackPanel.OrientationProperty.AddOwner(typeof(OobeStackPanel),
                new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty SpacingProperty =
            DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(OobeStackPanel),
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

        protected override Size MeasureOverride(Size constraint)
        {
            var desired = new Size();
            var slot = constraint;
            if (Orientation == Orientation.Horizontal) slot.Width = double.PositiveInfinity;
            else slot.Height = double.PositiveInfinity;

            int visible = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                child.Measure(slot);
                var size = child.DesiredSize;
                if (Orientation == Orientation.Horizontal)
                {
                    if (visible > 0) desired.Width += Spacing;
                    desired.Width += size.Width;
                    desired.Height = Math.Max(desired.Height, size.Height);
                }
                else
                {
                    if (visible > 0) desired.Height += Spacing;
                    desired.Height += size.Height;
                    desired.Width = Math.Max(desired.Width, size.Width);
                }
                visible++;
            }
            return desired;
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            double offset = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child.Visibility == Visibility.Collapsed) continue;

                if (Orientation == Orientation.Horizontal)
                {
                    var width = child.DesiredSize.Width;
                    child.Arrange(new Rect(offset, 0, width, arrangeSize.Height));
                    offset += width + Spacing;
                }
                else
                {
                    var height = child.DesiredSize.Height;
                    child.Arrange(new Rect(0, offset, arrangeSize.Width, height));
                    offset += height + Spacing;
                }
            }
            return arrangeSize;
        }
    }
}