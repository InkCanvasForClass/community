using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GongDragDrop = GongSolutions.Wpf.DragDrop.DragDrop;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 触屏感知拖拽辅助类。
    /// <para>根据窗口与控件层级处理触屏拖拽：</para>
    /// <para>- 窗口/控件级检测输入设备类型（鼠标/触屏）</para>
    /// <para>- 触屏模式下显示拖动按钮（grip handle），鼠标模式下隐藏</para>
    /// <para>- 触屏模式下只有从 grip handle 发起的按下才能触发拖动，否则事件交给 ScrollViewer 处理滑动</para>
    /// <para>- 一旦检测到触屏输入，grip handle 将持续显示直到应用重启（不因鼠标输入而恢复隐藏）</para>
    /// <para>用法：</para>
    /// <para>1. 在 ItemsControl 上设置 touch:TouchAwareDragDropHelper.IsEnabled="True"</para>
    /// <para>2. 在 ItemTemplate 中的拖动图标上设置 touch:TouchAwareDragDropHelper.IsGripHandle="True"</para>
    /// </summary>
    public static class TouchAwareDragDropHelper
    {
        // 全局触屏模式标记：一旦检测到触屏输入，所有注册的 ItemsControl 都进入触屏模式且不恢复
        private static bool _globalTouchModeActivated;

        // 跟踪所有已注册的 ItemsControl
        private static readonly List<WeakReference<ItemsControl>> _registeredControls = new();
        // 当前按在拖动把手上的元素；抬手/丢捕获时统一恢复滚动容器状态。
        private static readonly List<WeakReference<FrameworkElement>> _activeGripHandles = new();
        private static readonly List<WeakReference<ScrollViewer>> _suspendedScrollViewers = new();
        private static readonly List<WeakReference<Window>> _subscribedWindows = new();

        private static readonly StylusDownEventHandler ItemsControlStylusDownHandler =
            ItemsControl_PreviewStylusDown;
        private static readonly StylusEventHandler ItemsControlStylusUpHandler =
            ItemsControl_PreviewStylusUp;
        private static readonly EventHandler<TouchEventArgs> ItemsControlTouchDownHandler =
            ItemsControl_PreviewTouchDown;
        private static readonly EventHandler<TouchEventArgs> ItemsControlTouchUpHandler =
            ItemsControl_PreviewTouchUp;
        private static readonly StylusDownEventHandler WindowStylusDownHandler =
            Window_PreviewStylusDown;
        private static readonly EventHandler<TouchEventArgs> WindowTouchDownHandler =
            Window_PreviewTouchDown;
        private static readonly EventHandler<TouchEventArgs> WindowTouchUpHandler =
            (sender, e) => RestoreActiveGripInteractions();
        private static readonly StylusEventHandler WindowStylusUpHandler =
            (sender, e) => RestoreActiveGripInteractions();
        private static readonly EventHandler<TouchEventArgs> WindowLostTouchCaptureHandler =
            (sender, e) => RestoreActiveGripInteractions();
        private static readonly StylusEventHandler WindowLostStylusCaptureHandler =
            (sender, e) => RestoreActiveGripInteractions();
        private static readonly MouseEventHandler WindowLostMouseCaptureHandler =
            (sender, e) => RestoreActiveGripInteractions();
        private static readonly EventHandler<TouchEventArgs> GripTouchDownHandler =
            GripHandle_PreviewTouchDown;
        private static readonly EventHandler<TouchEventArgs> GripTouchUpHandler =
            GripHandle_PreviewTouchUp;
        private static readonly StylusDownEventHandler GripStylusDownHandler =
            GripHandle_PreviewStylusDown;
        private static readonly StylusEventHandler GripStylusUpHandler =
            GripHandle_PreviewStylusUp;
        private static readonly MouseButtonEventHandler GripMouseDownHandler =
            GripHandle_PreviewMouseLeftButtonDown;
        private static readonly MouseButtonEventHandler GripMouseUpHandler =
            GripHandle_PreviewMouseLeftButtonUp;
        private static readonly EventHandler<TouchEventArgs> GripLostTouchCaptureHandler =
            (sender, e) => EndGripHandleInteraction(sender as FrameworkElement);
        private static readonly StylusEventHandler GripLostStylusCaptureHandler =
            (sender, e) => EndGripHandleInteraction(sender as FrameworkElement);
        private static readonly MouseEventHandler GripLostMouseCaptureHandler =
            (sender, e) => EndGripHandleInteraction(sender as FrameworkElement);

        private static readonly DependencyProperty IsEventsSubscribedProperty =
            DependencyProperty.RegisterAttached(
                "IsEventsSubscribed",
                typeof(bool),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(false));

        private static bool GetIsEventsSubscribed(DependencyObject obj)
            => (bool)obj.GetValue(IsEventsSubscribedProperty);

        private static void SetIsEventsSubscribed(DependencyObject obj, bool value)
            => obj.SetValue(IsEventsSubscribedProperty, value);

        private static readonly DependencyProperty SubscribedWindowProperty =
            DependencyProperty.RegisterAttached(
                "SubscribedWindow",
                typeof(Window),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(null));

        private static Window GetSubscribedWindow(DependencyObject obj)
            => (Window)obj.GetValue(SubscribedWindowProperty);

        private static void SetSubscribedWindow(DependencyObject obj, Window value)
            => obj.SetValue(SubscribedWindowProperty, value);

        #region IsEnabled 附加属性

        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsEnabled",
                typeof(bool),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject obj)
            => (bool)obj.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject obj, bool value)
            => obj.SetValue(IsEnabledProperty, value);

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is ItemsControl itemsControl)) return;

            if ((bool)e.NewValue)
            {
                SubscribeItemsControlEvents(itemsControl);
            }
            else
            {
                UnsubscribeItemsControlEvents(itemsControl);
            }
        }

        private static void SubscribeItemsControlEvents(ItemsControl itemsControl)
        {
            if (GetIsEventsSubscribed(itemsControl)) return;
            SetIsEventsSubscribed(itemsControl, true);

            // 列表/滚动容器经常先把触摸事件标成 Handled，必须用 handledEventsToo 才收得到。
            itemsControl.AddHandler(UIElement.PreviewStylusDownEvent,
                ItemsControlStylusDownHandler, true);
            itemsControl.AddHandler(UIElement.PreviewStylusUpEvent,
                ItemsControlStylusUpHandler, true);
            itemsControl.AddHandler(UIElement.PreviewTouchDownEvent,
                ItemsControlTouchDownHandler, true);
            itemsControl.AddHandler(UIElement.PreviewTouchUpEvent,
                ItemsControlTouchUpHandler, true);
            itemsControl.Unloaded += ItemsControl_Unloaded;

            // 注册到全局列表
            _registeredControls.Add(new WeakReference<ItemsControl>(itemsControl));

            // 如果全局触屏模式已激活，立即显示 grip handle
            if (_globalTouchModeActivated)
            {
                SetIsTouchMode(itemsControl, true);
                UpdateGripHandleVisualState(itemsControl, true);
            }

            // 订阅窗口级触摸事件，实现"点击窗口任意位置即显示"。
            itemsControl.Loaded += ItemsControl_Loaded;
            if (itemsControl.IsLoaded)
            {
                SubscribeWindowEvents(itemsControl, Window.GetWindow(itemsControl));
            }
        }

        private static void UnsubscribeItemsControlEvents(ItemsControl itemsControl)
        {
            if (GetIsEventsSubscribed(itemsControl))
            {
                itemsControl.RemoveHandler(UIElement.PreviewStylusDownEvent,
                    ItemsControlStylusDownHandler);
                itemsControl.RemoveHandler(UIElement.PreviewStylusUpEvent,
                    ItemsControlStylusUpHandler);
                itemsControl.RemoveHandler(UIElement.PreviewTouchDownEvent,
                    ItemsControlTouchDownHandler);
                itemsControl.RemoveHandler(UIElement.PreviewTouchUpEvent,
                    ItemsControlTouchUpHandler);
                SetIsEventsSubscribed(itemsControl, false);
            }

            itemsControl.Unloaded -= ItemsControl_Unloaded;
            itemsControl.Loaded -= ItemsControl_Loaded;
            UnsubscribeWindowEvents(itemsControl);
            RestoreScrollViewerManipulation(itemsControl);

            // 从全局列表移除
            _registeredControls.RemoveAll(wr => !wr.TryGetTarget(out var target) || target == itemsControl);
        }

        private static void ItemsControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (!(sender is ItemsControl itemsControl)) return;
            SubscribeWindowEvents(itemsControl, Window.GetWindow(itemsControl));
        }

        private static void ItemsControl_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is ItemsControl itemsControl)
            {
                RestoreActiveGripInteractions();
                UnsubscribeWindowEvents(itemsControl);
            }
        }

        private static void SubscribeWindowEvents(ItemsControl itemsControl, Window window)
        {
            var previous = GetSubscribedWindow(itemsControl);
            if (ReferenceEquals(previous, window)) return;
            UnsubscribeWindowEvents(itemsControl);
            if (window == null) return;

            bool alreadySubscribed = false;
            lock (_subscribedWindows)
            {
                _subscribedWindows.RemoveAll(reference => !reference.TryGetTarget(out _));
                foreach (var reference in _subscribedWindows)
                {
                    if (reference.TryGetTarget(out var subscribed) && ReferenceEquals(subscribed, window))
                    {
                        alreadySubscribed = true;
                        break;
                    }
                }

                if (!alreadySubscribed)
                {
                    _subscribedWindows.Add(new WeakReference<Window>(window));
                }
            }

            if (!alreadySubscribed)
            {
                window.AddHandler(UIElement.PreviewTouchDownEvent,
                    WindowTouchDownHandler, true);
                window.AddHandler(UIElement.PreviewStylusDownEvent,
                    WindowStylusDownHandler, true);
                window.AddHandler(UIElement.PreviewTouchUpEvent,
                    WindowTouchUpHandler, true);
                window.AddHandler(UIElement.PreviewStylusUpEvent,
                    WindowStylusUpHandler, true);
                window.AddHandler(UIElement.LostTouchCaptureEvent,
                    WindowLostTouchCaptureHandler, true);
                window.AddHandler(UIElement.LostStylusCaptureEvent,
                    WindowLostStylusCaptureHandler, true);
                window.AddHandler(UIElement.LostMouseCaptureEvent,
                    WindowLostMouseCaptureHandler, true);
            }

            SetSubscribedWindow(itemsControl, window);
        }

        private static void UnsubscribeWindowEvents(ItemsControl itemsControl)
        {
            var window = GetSubscribedWindow(itemsControl);
            if (window == null) return;
            SetSubscribedWindow(itemsControl, null);

            bool stillUsedByAnotherControl = false;
            foreach (var reference in _registeredControls)
            {
                if (reference.TryGetTarget(out var control)
                    && !ReferenceEquals(control, itemsControl)
                    && ReferenceEquals(Window.GetWindow(control) ?? GetSubscribedWindow(control), window))
                {
                    stillUsedByAnotherControl = true;
                    break;
                }
            }

            if (stillUsedByAnotherControl) return;

            lock (_subscribedWindows)
            {
                _subscribedWindows.RemoveAll(reference => !reference.TryGetTarget(out var target)
                    || ReferenceEquals(target, window));
            }

            window.RemoveHandler(UIElement.PreviewTouchDownEvent,
                WindowTouchDownHandler);
            window.RemoveHandler(UIElement.PreviewStylusDownEvent,
                WindowStylusDownHandler);
            window.RemoveHandler(UIElement.PreviewTouchUpEvent,
                WindowTouchUpHandler);
            window.RemoveHandler(UIElement.PreviewStylusUpEvent,
                WindowStylusUpHandler);
            window.RemoveHandler(UIElement.LostTouchCaptureEvent,
                WindowLostTouchCaptureHandler);
            window.RemoveHandler(UIElement.LostStylusCaptureEvent,
                WindowLostStylusCaptureHandler);
            window.RemoveHandler(UIElement.LostMouseCaptureEvent,
                WindowLostMouseCaptureHandler);
        }

        /// <summary>
        /// 窗口级触屏按下处理：一旦检测到触屏输入，激活所有已注册 ItemsControl 的触屏模式且不恢复。
        /// </summary>
        private static void Window_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            ActivateGlobalTouchMode();
        }

        private static void Window_PreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            ActivateGlobalTouchMode();
        }

        private static void ActivateGlobalTouchMode()
        {
            if (_globalTouchModeActivated) return;

            _globalTouchModeActivated = true;

            // 激活所有已注册的 ItemsControl
            foreach (var wr in _registeredControls)
            {
                if (wr.TryGetTarget(out var itemsControl) && itemsControl != null)
                {
                    if (!GetIsTouchMode(itemsControl))
                    {
                        if (!GetOriginalIsDragSource(itemsControl).HasValue)
                        {
                            SetOriginalIsDragSource(itemsControl, GongDragDrop.GetIsDragSource(itemsControl));
                        }
                        SetIsTouchMode(itemsControl, true);
                        UpdateGripHandleVisualState(itemsControl, true);
                    }
                }
            }
        }

        #endregion

        #region IsGripHandle 附加属性

        public static readonly DependencyProperty IsGripHandleProperty =
            DependencyProperty.RegisterAttached(
                "IsGripHandle",
                typeof(bool),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(false, OnIsGripHandleChanged));

        public static bool GetIsGripHandle(DependencyObject obj)
            => (bool)obj.GetValue(IsGripHandleProperty);

        public static void SetIsGripHandle(DependencyObject obj, bool value)
            => obj.SetValue(IsGripHandleProperty, value);

        /// <summary>
        /// 是否强制始终显示 grip handle（不依赖触摸模式）。
        /// </summary>
        public static readonly DependencyProperty IsExplicitVisibleProperty =
            DependencyProperty.RegisterAttached(
                "IsExplicitVisible",
                typeof(bool),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(false, OnIsExplicitVisibleChanged));

        public static bool GetIsExplicitVisible(DependencyObject obj)
            => (bool)obj.GetValue(IsExplicitVisibleProperty);

        public static void SetIsExplicitVisible(DependencyObject obj, bool value)
            => obj.SetValue(IsExplicitVisibleProperty, value);

        private static void OnIsExplicitVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FrameworkElement element)) return;
            if (!GetIsGripHandle(element)) return;
            // 重新计算可见性
            var itemsControl = FindParent<ItemsControl>(element);
            bool isTouchMode = itemsControl != null && GetIsTouchMode(itemsControl);
            UpdateGripHandleElementVisualState(element, isTouchMode);
        }

        private static void OnIsGripHandleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FrameworkElement element)) return;

            if ((bool)e.NewValue)
            {
                element.AddHandler(UIElement.PreviewTouchDownEvent,
                    GripTouchDownHandler, true);
                element.AddHandler(UIElement.PreviewTouchUpEvent,
                    GripTouchUpHandler, true);
                element.AddHandler(UIElement.PreviewStylusDownEvent,
                    GripStylusDownHandler, true);
                element.AddHandler(UIElement.PreviewStylusUpEvent,
                    GripStylusUpHandler, true);
                element.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                    GripMouseDownHandler, true);
                element.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                    GripMouseUpHandler, true);
                element.AddHandler(UIElement.LostTouchCaptureEvent,
                    GripLostTouchCaptureHandler, true);
                element.AddHandler(UIElement.LostStylusCaptureEvent,
                    GripLostStylusCaptureHandler, true);
                element.AddHandler(UIElement.LostMouseCaptureEvent,
                    GripLostMouseCaptureHandler, true);
                // 默认鼠标模式：IsExplicitVisible=false 时不参与 hit testing 且隐藏
                bool explicitVisible = GetIsExplicitVisible(element);
                element.IsHitTestVisible = explicitVisible;
                element.Visibility = explicitVisible ? Visibility.Visible : Visibility.Collapsed;
                element.Loaded += GripHandle_Loaded;
            }
            else
            {
                element.RemoveHandler(UIElement.PreviewTouchDownEvent,
                    GripTouchDownHandler);
                element.RemoveHandler(UIElement.PreviewTouchUpEvent,
                    GripTouchUpHandler);
                element.RemoveHandler(UIElement.PreviewStylusDownEvent,
                    GripStylusDownHandler);
                element.RemoveHandler(UIElement.PreviewStylusUpEvent,
                    GripStylusUpHandler);
                element.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                    GripMouseDownHandler);
                element.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                    GripMouseUpHandler);
                element.RemoveHandler(UIElement.LostTouchCaptureEvent,
                    GripLostTouchCaptureHandler);
                element.RemoveHandler(UIElement.LostStylusCaptureEvent,
                    GripLostStylusCaptureHandler);
                element.RemoveHandler(UIElement.LostMouseCaptureEvent,
                    GripLostMouseCaptureHandler);
                RestoreGripHandleScrollViewers(element);
                element.IsHitTestVisible = true;
                element.Loaded -= GripHandle_Loaded;
            }
        }

        private static void GripHandle_Loaded(object sender, RoutedEventArgs e)
        {
            if (!(sender is FrameworkElement element)) return;
            var itemsControl = FindParent<ItemsControl>(element);
            if (itemsControl != null)
            {
                bool isTouchMode = GetIsTouchMode(itemsControl);
                element.IsHitTestVisible = isTouchMode || GetIsExplicitVisible(element);
                UpdateGripHandleElementVisualState(element, isTouchMode);
            }
        }

        #endregion

        #region IsTouchMode 附加属性（只读，可继承模拟）

        private static readonly DependencyPropertyKey IsTouchModePropertyKey =
            DependencyProperty.RegisterAttachedReadOnly(
                "IsTouchMode",
                typeof(bool),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(false));

        public static readonly DependencyProperty IsTouchModeProperty =
            IsTouchModePropertyKey.DependencyProperty;

        public static bool GetIsTouchMode(DependencyObject obj)
            => (bool)obj.GetValue(IsTouchModeProperty);

        private static void SetIsTouchMode(DependencyObject obj, bool value)
            => obj.SetValue(IsTouchModePropertyKey, value);

        #endregion

        #region 私有状态属性

        // 保存 ScrollViewer 原始的 IsManipulationEnabled 值，用于恢复
        private static readonly DependencyProperty OriginalIsManipulationEnabledProperty =
            DependencyProperty.RegisterAttached(
                "OriginalIsManipulationEnabled",
                typeof(bool?),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(null));

        private static bool? GetOriginalIsManipulationEnabled(DependencyObject obj)
            => (bool?)obj.GetValue(OriginalIsManipulationEnabledProperty);

        private static void SetOriginalIsManipulationEnabled(DependencyObject obj, bool? value)
            => obj.SetValue(OriginalIsManipulationEnabledProperty, value);

        private static readonly DependencyProperty OriginalPanningModeProperty =
            DependencyProperty.RegisterAttached(
                "OriginalPanningMode",
                typeof(PanningMode?),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(null));

        private static PanningMode? GetOriginalPanningMode(DependencyObject obj)
            => (PanningMode?)obj.GetValue(OriginalPanningModeProperty);

        private static void SetOriginalPanningMode(DependencyObject obj, PanningMode? value)
            => obj.SetValue(OriginalPanningModeProperty, value);

        // 保存 ItemsControl 原始的 IsDragSource 值，用于恢复
        private static readonly DependencyProperty OriginalIsDragSourceProperty =
            DependencyProperty.RegisterAttached(
                "OriginalIsDragSource",
                typeof(bool?),
                typeof(TouchAwareDragDropHelper),
                new PropertyMetadata(null));

        private static bool? GetOriginalIsDragSource(DependencyObject obj)
            => (bool?)obj.GetValue(OriginalIsDragSourceProperty);

        private static void SetOriginalIsDragSource(DependencyObject obj, bool? value)
            => obj.SetValue(OriginalIsDragSourceProperty, value);

        #endregion

        #region 输入设备检测与模式切换

        /// <summary>
        /// 触屏按下时：切换到触屏模式，禁用 IsDragSource（阻止非 grip handle 区域触发拖动）。
        /// 触屏模式下如果不是从 grip handle 发起则不触发拖动。
        /// 一旦激活触屏模式，不会因鼠标输入而恢复（重启软件可恢复）。
        /// </summary>
        private static void ItemsControl_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            if (sender is not ItemsControl itemsControl) return;

            ActivateGlobalTouchMode();
            if (!IsWithinGripHandle(e.OriginalSource as DependencyObject, itemsControl))
            {
                GongDragDrop.SetIsDragSource(itemsControl, false);
            }
        }

        private static void ItemsControl_PreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            if (!(sender is ItemsControl itemsControl)) return;

            ActivateGlobalTouchMode();

            // 触屏模式下禁用 IsDragSource，只有 grip handle 按下时才临时启用
            if (!IsWithinGripHandle(e.OriginalSource as DependencyObject, itemsControl))
                GongDragDrop.SetIsDragSource(itemsControl, false);
        }

        private static void ItemsControl_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            FinishItemsControlPointer(sender as ItemsControl);
        }

        private static void ItemsControl_PreviewStylusUp(object sender, StylusEventArgs e)
        {
            FinishItemsControlPointer(sender as ItemsControl);
        }

        private static void FinishItemsControlPointer(ItemsControl itemsControl)
        {
            RestoreActiveGripInteractions();
            if (itemsControl != null && GetIsTouchMode(itemsControl))
            {
                GongDragDrop.SetIsDragSource(itemsControl, false);
            }
        }

        private static bool IsWithinGripHandle(DependencyObject source, DependencyObject stopAt)
        {
            DependencyObject current = source;
            while (current != null)
            {
                if (GetIsGripHandle(current)) return true;
                if (ReferenceEquals(current, stopAt)) return false;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        #endregion

        #region Grip Handle 视觉状态更新

        private static void UpdateGripHandleVisualState(ItemsControl itemsControl, bool isTouchMode)
        {
            for (int i = 0; i < itemsControl.Items.Count; i++)
            {
                var container = itemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                if (container != null)
                {
                    UpdateGripHandleVisualStateInContainer(container, isTouchMode);
                }
            }
        }

        private static void UpdateGripHandleVisualStateInContainer(DependencyObject root, bool isTouchMode)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current == null) continue;

                if (GetIsGripHandle(current) && current is UIElement element)
                {
                    bool explicitVisible = GetIsExplicitVisible(element);
                    element.IsHitTestVisible = isTouchMode || explicitVisible;
                    UpdateGripHandleElementVisualState(element, isTouchMode);
                }

                if (current is Visual)
                {
                    int childCount = VisualTreeHelper.GetChildrenCount(current);
                    for (int i = 0; i < childCount; i++)
                    {
                        queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                    }
                }
            }
        }

        /// <summary>
        /// 触屏模式下显示 grip handle（Visibility=Visible），鼠标模式下隐藏（Visibility=Collapsed）。
        /// 但 IsExplicitVisible=True 时始终显示。
        /// </summary>
        private static void UpdateGripHandleElementVisualState(UIElement element, bool isTouchMode)
        {
            bool explicitVisible = GetIsExplicitVisible(element);
            element.Visibility = (isTouchMode || explicitVisible) ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region Grip Handle 事件处理

        /// <summary>
        /// 按住 grip handle 时：
        /// 1. 临时启用 IsDragSource，让即将提升的 MouseDown 触发 gong-wpf-dragdrop 拖动
        /// 2. 临时关闭所有父级 ScrollViewer 的 PanningMode / IsManipulationEnabled，
        ///    防止触屏移动被处理为滚动，把手拖动与列表滑动不再互相抢事件
        /// 不捕获 Stylus，让触笔事件自然提升为鼠标事件，gong-wpf-dragdrop 才能正常启动拖拽。
        /// </summary>
        private static void GripHandle_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            BeginGripHandleInteraction(sender as FrameworkElement, disablePanning: true);
        }

        private static void GripHandle_PreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            BeginGripHandleInteraction(sender as FrameworkElement, disablePanning: true);
        }

        private static void GripHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            BeginGripHandleInteraction(sender as FrameworkElement, disablePanning: false);
        }

        private static void GripHandle_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            EndGripHandleInteraction(sender as FrameworkElement);
        }

        private static void GripHandle_PreviewStylusUp(object sender, StylusEventArgs e)
        {
            EndGripHandleInteraction(sender as FrameworkElement);
        }

        private static void GripHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            EndGripHandleInteraction(sender as FrameworkElement);
        }

        private static void BeginGripHandleInteraction(FrameworkElement gripHandle, bool disablePanning)
        {
            if (gripHandle == null) return;

            var itemsControl = FindParent<ItemsControl>(gripHandle);
            if (itemsControl != null)
            {
                ActivateGlobalTouchMode();
                var original = GetOriginalIsDragSource(itemsControl)
                    ?? GongDragDrop.GetIsDragSource(itemsControl);
                GongDragDrop.SetIsDragSource(itemsControl, original);
            }

            if (disablePanning)
            {
                DisableAncestorScrollViewerPanning(gripHandle);
            }

            lock (_activeGripHandles)
            {
                _activeGripHandles.RemoveAll(reference => !reference.TryGetTarget(out var target)
                    || target == null || ReferenceEquals(target, gripHandle));
                _activeGripHandles.Add(new WeakReference<FrameworkElement>(gripHandle));
            }
        }

        private static void EndGripHandleInteraction(FrameworkElement gripHandle)
        {
            if (gripHandle == null) return;
            RemoveActiveGripHandle(gripHandle);
            RestoreGripHandleScrollViewers(gripHandle);
            RestoreSuspendedScrollViewers();

            var itemsControl = FindParent<ItemsControl>(gripHandle);
            if (itemsControl != null && GetIsTouchMode(itemsControl))
            {
                GongDragDrop.SetIsDragSource(itemsControl, false);
            }
        }

        private static void DisableAncestorScrollViewerPanning(FrameworkElement gripHandle)
        {
            var parent = VisualTreeHelper.GetParent(gripHandle);
            while (parent != null)
            {
                if (parent is ScrollViewer sv)
                {
                    bool newlySuspended = !GetOriginalIsManipulationEnabled(sv).HasValue
                        && !GetOriginalPanningMode(sv).HasValue;
                    if (!GetOriginalIsManipulationEnabled(sv).HasValue)
                        SetOriginalIsManipulationEnabled(sv, sv.IsManipulationEnabled);
                    if (!GetOriginalPanningMode(sv).HasValue)
                        SetOriginalPanningMode(sv, sv.PanningMode);

                    sv.IsManipulationEnabled = false;
                    sv.PanningMode = PanningMode.None;
                    if (newlySuspended)
                    {
                        lock (_suspendedScrollViewers)
                        {
                            _suspendedScrollViewers.RemoveAll(reference =>
                                !reference.TryGetTarget(out var target)
                                || target == null
                                || ReferenceEquals(target, sv));
                            _suspendedScrollViewers.Add(new WeakReference<ScrollViewer>(sv));
                        }
                    }
                }
                parent = VisualTreeHelper.GetParent(parent);
            }
        }

        private static void RestoreGripHandleScrollViewers(FrameworkElement gripHandle)
        {
            if (gripHandle == null) return;

            var parent = VisualTreeHelper.GetParent(gripHandle);
            while (parent != null)
            {
                if (parent is ScrollViewer sv)
                {
                    RestoreScrollViewerPanning(sv);
                }
                parent = VisualTreeHelper.GetParent(parent);
            }

            RestoreScrollViewerManipulation(FindParent<ItemsControl>(gripHandle));
        }

        private static void RestoreScrollViewerPanning(ScrollViewer sv)
        {
            var originalManipulation = GetOriginalIsManipulationEnabled(sv);
            if (originalManipulation.HasValue)
            {
                sv.IsManipulationEnabled = originalManipulation.Value;
                SetOriginalIsManipulationEnabled(sv, null);
            }

            var originalPanningMode = GetOriginalPanningMode(sv);
            if (originalPanningMode.HasValue)
            {
                sv.PanningMode = originalPanningMode.Value;
                SetOriginalPanningMode(sv, null);
            }
        }

        private static void RestoreActiveGripInteractions()
        {
            RestoreSuspendedScrollViewers();

            List<FrameworkElement> grips = new();
            lock (_activeGripHandles)
            {
                for (int i = _activeGripHandles.Count - 1; i >= 0; i--)
                {
                    if (_activeGripHandles[i].TryGetTarget(out var grip) && grip != null)
                    {
                        grips.Add(grip);
                    }
                }

                _activeGripHandles.Clear();
            }

            foreach (var grip in grips)
            {
                RestoreGripHandleScrollViewers(grip);
            }
        }

        private static void RestoreSuspendedScrollViewers()
        {
            List<ScrollViewer> scrollViewers = new();
            lock (_suspendedScrollViewers)
            {
                for (int i = _suspendedScrollViewers.Count - 1; i >= 0; i--)
                {
                    if (_suspendedScrollViewers[i].TryGetTarget(out var scrollViewer)
                        && scrollViewer != null)
                    {
                        scrollViewers.Add(scrollViewer);
                    }
                }

                _suspendedScrollViewers.Clear();
            }

            foreach (var scrollViewer in scrollViewers)
            {
                RestoreScrollViewerPanning(scrollViewer);
            }
        }

        private static void RemoveActiveGripHandle(FrameworkElement gripHandle)
        {
            lock (_activeGripHandles)
            {
                _activeGripHandles.RemoveAll(reference =>
                    !reference.TryGetTarget(out var target)
                    || target == null
                    || ReferenceEquals(target, gripHandle));
            }
        }

        #endregion

        #region 辅助方法

        /// <summary>
        /// 恢复 ItemsControl 及其父级中所有被禁用的 ScrollViewer 的 IsManipulationEnabled。
        /// 在没有 Stylus capture 的情况下，GripHandle_PreviewStylusUp 可能不会触发，
        /// 所以在 ItemsControl_PreviewStylusUp 中统一恢复。
        /// </summary>
        private static void RestoreScrollViewerManipulation(ItemsControl itemsControl)
        {
            if (itemsControl == null) return;

            // 检查 ItemsControl 的父级 ScrollViewer（外层 ScrollViewer）
            var parent = VisualTreeHelper.GetParent(itemsControl);
            while (parent != null)
            {
                if (parent is ScrollViewer sv)
                {
                    RestoreScrollViewerPanning(sv);
                }
                parent = VisualTreeHelper.GetParent(parent);
            }

            // 检查 ItemsControl 内部的 ScrollViewer（ListView 模板内的）
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(itemsControl);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current is ScrollViewer sv2)
                {
                    RestoreScrollViewerPanning(sv2);
                }
                if (current is Visual)
                {
                    int childCount = VisualTreeHelper.GetChildrenCount(current);
                    for (int i = 0; i < childCount; i++)
                    {
                        queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                    }
                }
            }
        }

        private static T FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            var parent = VisualTreeHelper.GetParent(child);
            while (parent != null && !(parent is T))
            {
                parent = VisualTreeHelper.GetParent(parent);
            }
            return parent as T;
        }

        #endregion
    }
}
