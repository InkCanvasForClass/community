using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 让模板内部自带 ScrollViewer 的控件（ListView / ListBox 等）也支持触摸平移。
    /// 元素加载后遍历可视树，仅设置内部 ScrollViewer 的 PanningMode，
    /// 不改动滚动条可见性与鼠标滚轮行为。
    /// </summary>
    public static class ScrollViewerPanningHelper
    {
        /// <summary>
        /// 目标元素可视树内 ScrollViewer 需要应用的平移模式。默认 None（不处理）。
        /// </summary>
        public static readonly DependencyProperty PanningModeProperty =
            DependencyProperty.RegisterAttached(
                "PanningMode",
                typeof(PanningMode),
                typeof(ScrollViewerPanningHelper),
                new PropertyMetadata(PanningMode.None, OnPanningModeChanged));

        public static void SetPanningMode(DependencyObject element, PanningMode value)
        {
            element.SetValue(PanningModeProperty, value);
        }

        public static PanningMode GetPanningMode(DependencyObject element)
        {
            return (PanningMode)element.GetValue(PanningModeProperty);
        }

        /// <summary>
        /// 让 ScrollViewer 统一处理鼠标滚轮。WPF 的嵌套 ListView 自带 ScrollViewer，
        /// 经常在自身无可滚动空间时仍把滚轮事件吃掉，导致外层页面滚不动。
        /// 开启后先找指针下真正可滚动的 ScrollViewer，没有则滚动当前外层容器。
        /// </summary>
        public static readonly DependencyProperty IsMouseWheelScrollEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsMouseWheelScrollEnabled",
                typeof(bool),
                typeof(ScrollViewerPanningHelper),
                new PropertyMetadata(false, OnMouseWheelScrollEnabledChanged));

        public static void SetIsMouseWheelScrollEnabled(DependencyObject element, bool value)
        {
            element.SetValue(IsMouseWheelScrollEnabledProperty, value);
        }

        public static bool GetIsMouseWheelScrollEnabled(DependencyObject element)
        {
            return (bool)element.GetValue(IsMouseWheelScrollEnabledProperty);
        }

        private static void OnMouseWheelScrollEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScrollViewer scrollViewer)
            {
                return;
            }

            scrollViewer.PreviewMouseWheel -= ScrollViewer_PreviewMouseWheel;
            if (e.NewValue is true)
            {
                scrollViewer.PreviewMouseWheel += ScrollViewer_PreviewMouseWheel;
            }
        }

        private static void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not ScrollViewer owner || e.Delta == 0)
            {
                return;
            }

            var target = FindScrollableTarget(e.OriginalSource as DependencyObject, owner);
            if (target == null || target.ScrollableHeight <= 0.5)
            {
                return;
            }

            double nextOffset = Math.Clamp(
                target.VerticalOffset - e.Delta * 0.5,
                0,
                target.ScrollableHeight);
            if (Math.Abs(nextOffset - target.VerticalOffset) < 0.01)
            {
                return;
            }

            target.ScrollToVerticalOffset(nextOffset);
            e.Handled = true;
        }

        private static ScrollViewer FindScrollableTarget(DependencyObject source, ScrollViewer owner)
        {
            DependencyObject current = source;
            while (current != null)
            {
                if (current is ScrollViewer scrollViewer
                    && scrollViewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
                    && scrollViewer.ScrollableHeight > 0.5)
                {
                    return scrollViewer;
                }

                if (ReferenceEquals(current, owner))
                {
                    break;
                }

                current = current is Visual || current is Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return owner.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
                   && owner.ScrollableHeight > 0.5
                ? owner
                : null;
        }

        private static void OnPanningModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
            {
                return;
            }

            element.Loaded -= Element_Loaded;
            if (e.NewValue is PanningMode mode && mode != PanningMode.None)
            {
                element.Loaded += Element_Loaded;
                // 属性在元素已加载后再设置时，立即应用一次。
                if (element.IsLoaded)
                {
                    Apply(element, mode);
                }
            }
        }

        private static void Element_Loaded(object sender, RoutedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            var mode = GetPanningMode(element);
            if (mode == PanningMode.None)
            {
                return;
            }

            Apply(element, mode);
            // 列表模板/容器可能晚于 Loaded 生成，等布局完成后再补一次。
            element.Dispatcher.InvokeAsync(() =>
            {
                if (element.IsLoaded)
                {
                    Apply(element, mode);
                }
            }, DispatcherPriority.Loaded);
        }

        private static void Apply(DependencyObject root, PanningMode mode)
        {
            if (root == null)
            {
                return;
            }

            if (root is ScrollViewer scrollViewer && scrollViewer.PanningMode != mode)
            {
                scrollViewer.PanningMode = mode;
            }

            if (root is not Visual && root is not Visual3D)
            {
                return;
            }

            var childCount = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < childCount; i++)
            {
                Apply(VisualTreeHelper.GetChild(root, i), mode);
            }
        }
    }
}
