using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 统一菜单与工具栏控件的轻点识别。
    /// <para>只做两件事：关闭目标控件及其 Popup 的 PressAndHold、Flicks 与触摸反馈，
    /// 避免首下轻点被系统手势识别器吞掉；把 WPF 原生的 MouseDown / MouseUp / MouseLeave
    /// 转发给业务回调。</para>
    /// <para>不再自行捕获 Touch/Stylus，也不再合成鼠标事件：工具栏与菜单完全交给 WPF
    /// 内置的触摸提升管线处理，避免自管捕获在真机上出现的丢 Up、双击、首击失效等问题。</para>
    /// </summary>
    public static class TapClickHelper
    {
        private sealed class TapSession
        {
            public Action<MouseButtonEventArgs> OnTap;
            public Action<MouseButtonEventArgs> OnPress;
            public Action OnCancel;
        }

        private static readonly ConditionalWeakTable<UIElement, TapSession> Sessions = new();
        private static readonly ConditionalWeakTable<Popup, object> ConfiguredPopups = new();

        /// <summary>最近一次在挂载了轻点处理的元素上按下的那个元素。</summary>
        private static WeakReference<UIElement> _activeMousePressElement;

        /// <summary>本次按下发生在哪里：无记录 / 别处 / 某个挂载了轻点处理的元素。</summary>
        private enum PressOwner
        {
            None = 0,
            Other = 1,
            TapElement = 2
        }

        private static PressOwner _pressOwner;
        private static bool _globalMouseHookInstalled;

        /// <summary>
        /// 在元素上禁用 WPF PressAndHold / Flicks / 触摸反馈，防止弹窗（独立 PopupRoot）内首下点击被拖延或吞噬。
        /// </summary>
        public static void DisableStylusGestures(DependencyObject element)
        {
            if (element == null) return;

            Stylus.SetIsPressAndHoldEnabled(element, false);
            Stylus.SetIsFlicksEnabled(element, false);
            Stylus.SetIsTapFeedbackEnabled(element, false);
            Stylus.SetIsTouchFeedbackEnabled(element, false);
        }

        /// <summary>
        /// 为 <see cref="Popup"/> 及其当前/后续展开的 <c>PopupRoot</c> 配置触摸可靠性属性。
        /// </summary>
        public static void ConfigurePopupForTouch(Popup popup)
        {
            if (popup == null) return;

            DisableStylusGestures(popup);
            DisableStylusGestures(popup.Child);

            if (ConfiguredPopups.TryGetValue(popup, out _)) return;
            ConfiguredPopups.Add(popup, new object());

            popup.Opened += (_, _) =>
            {
                DisableStylusGestures(popup);
                if (popup.Child != null)
                {
                    DisableStylusGestures(popup.Child);
                    var source = PresentationSource.FromVisual(popup.Child);
                    if (source?.RootVisual != null)
                        DisableStylusGestures(source.RootVisual);
                }
            };
        }

        /// <summary>
        /// 为自定义按钮或可点击容器挂载统一的鼠标轻点处理（幂等：重复调用会更新回调）。
        /// 触摸与手写笔由 WPF 原生提升为鼠标事件后走同一路径。
        /// </summary>
        public static void AttachTap(
            UIElement element,
            Action<MouseButtonEventArgs> onTap,
            Action<MouseButtonEventArgs> onPress = null,
            Action onCancel = null)
        {
            if (element == null) return;

            DisableStylusGestures(element);
            EnsureGlobalMouseHook();

            if (Sessions.TryGetValue(element, out var existing))
            {
                existing.OnTap = onTap;
                existing.OnPress = onPress;
                existing.OnCancel = onCancel;
                return;
            }

            var session = new TapSession
            {
                OnTap = onTap,
                OnPress = onPress,
                OnCancel = onCancel
            };
            Sessions.Add(element, session);

            element.MouseDown += (_, e) => HandleMouseDown(element, session, e);
            element.MouseUp += (_, e) => HandleMouseUp(element, session, e);
            element.MouseLeave += (_, _) => session.OnCancel?.Invoke();
        }

        private static void HandleMouseDown(UIElement element, TapSession session, MouseButtonEventArgs e)
        {
            if (!element.IsEnabled) return;
            if (e.ChangedButton != MouseButton.Left) return;

            _pressOwner = PressOwner.TapElement;
            _activeMousePressElement = new WeakReference<UIElement>(element);
            session.OnPress?.Invoke(e);
        }

        private static void HandleMouseUp(UIElement element, TapSession session, MouseButtonEventArgs e)
        {
            if (!element.IsEnabled) return;
            if (e.ChangedButton != MouseButton.Left) return;

            // 只有“按下”也发生在本元素上才算一次点击：
            // 从画布按下、一路书写到工具栏再抬起时，按钮只会收到 MouseUp，不能因此触发点击。
            bool pressedHere = _pressOwner == PressOwner.TapElement
                && _activeMousePressElement != null
                && _activeMousePressElement.TryGetTarget(out var pressed)
                && ReferenceEquals(pressed, element);
            // 完全没有按下记录时保持兼容：UI 自动化/单测会直接派发 MouseUp。
            bool noPressRecorded = _pressOwner == PressOwner.None;

            _pressOwner = PressOwner.None;
            _activeMousePressElement = null;

            if (pressedHere || noPressRecorded)
                session.OnTap?.Invoke(e);
        }

        /// <summary>任意窗口的新按下都会覆盖上一次的按下记录，避免其残留后误触发下一次抬起。</summary>
        private static void EnsureGlobalMouseHook()
        {
            if (_globalMouseHookInstalled) return;
            _globalMouseHookInstalled = true;
            InputManager.Current.PreProcessInput += OnGlobalPreProcessInput;
        }

        private static void OnGlobalPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem?.Input;
            if (input == null) return;

            bool isPress =
                input is MouseButtonEventArgs && input.RoutedEvent == Mouse.PreviewMouseDownEvent
                || input is TouchEventArgs && input.RoutedEvent == UIElement.PreviewTouchDownEvent
                || input is StylusEventArgs && input.RoutedEvent == Stylus.PreviewStylusDownEvent;

            if (isPress)
            {
                // 先记成“按下发生在别处”，若命中的是挂了轻点处理的元素，其 MouseDown 会改写为 TapElement。
                _pressOwner = PressOwner.Other;
                _activeMousePressElement = null;
            }
        }
    }
}
