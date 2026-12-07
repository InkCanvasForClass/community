using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 统一菜单与工具栏控件的触摸 / 触控笔 / 鼠标轻点识别辅助类：
    /// <list type="bullet">
    /// <item>在目标控件及其所在的 <see cref="Popup"/> / <c>PopupRoot</c> 上关闭 PressAndHold、Flicks 与触摸反馈手势，避免首下轻点被手势识别器吞掉；</item>
    /// <item>在 Down 时即捕获 Stylus/Touch/Mouse，在允许的指尖容差内完成 Up 即刻触发点击，不再被 <c>MouseLeave</c> 或轻微抖动打断；</item>
    /// <item>自动去重 Stylus/Touch 提升生成的鼠标事件，同时保留自动化测试直接派发 <c>Mouse.MouseUpEvent</c> 的兼容路径。</item>
    /// </list>
    /// </summary>
    public static class TapClickHelper
    {
        private const double DefaultTapToleranceDip = 12.0;
        private const double MouseReleaseToleranceDip = 6.0;
        private const long PromotedMouseSuppressWindowMs = 800;

        private enum PointerKind
        {
            None = 0,
            Stylus = 1,
            Touch = 2,
            Mouse = 3
        }

        private sealed class TapSession
        {
            public PointerKind ActivePointer;
            public int ActiveStylusId = -1;
            public int ActiveTouchId = -1;
            public Point DownPoint;
            public long SuppressPromotedMouseUntilTick;
            public bool CancelOnMouseLeave;
            public double TapToleranceDip;
            /// <summary>本次触摸被提升出的 TouchDown 已被 Stylus 会话吞掉（同一根手指）。</summary>
            public bool TouchDownSeen;
            /// <summary>本次触摸被提升出的 StylusDown 已被 Touch 会话吞掉（同一根手指）。</summary>
            public bool StylusDownSeen;
            public Action<MouseButtonEventArgs> OnTap;
            public Action<MouseButtonEventArgs> OnPress;
            public Action OnCancel;
        }

        private static readonly ConditionalWeakTable<UIElement, TapSession> Sessions = new();
        private static readonly ConditionalWeakTable<Popup, object> ConfiguredPopups = new();

        private static WeakReference<UIElement> _activeMousePressElement;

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
        /// 为自定义按钮或可点击容器挂载统一的触摸 / 触控笔 / 鼠标点击处理（幂等：重复调用会更新回调）。
        /// </summary>
        public static void AttachTap(
            UIElement element,
            Action<MouseButtonEventArgs> onTap,
            Action<MouseButtonEventArgs> onPress = null,
            Action onCancel = null,
            double tapToleranceDip = DefaultTapToleranceDip,
            bool cancelOnMouseLeave = false)
        {
            if (element == null) return;

            DisableStylusGestures(element);

            if (Sessions.TryGetValue(element, out var existing))
            {
                existing.OnTap = onTap;
                existing.OnPress = onPress;
                existing.OnCancel = onCancel;
                existing.TapToleranceDip = Math.Max(0, tapToleranceDip);
                existing.CancelOnMouseLeave = cancelOnMouseLeave;
                return;
            }

            var session = new TapSession
            {
                OnTap = onTap,
                OnPress = onPress,
                OnCancel = onCancel,
                TapToleranceDip = Math.Max(0, tapToleranceDip),
                CancelOnMouseLeave = cancelOnMouseLeave
            };
            Sessions.Add(element, session);

            element.StylusDown += (_, e) => HandleStylusDown(element, session, e);
            element.StylusUp += (_, e) => HandleStylusUp(element, session, e);
            element.LostStylusCapture += (_, _) => HandleLostPointerCapture(element, session, PointerKind.Stylus);

            element.TouchDown += (_, e) => HandleTouchDown(element, session, e);
            element.TouchUp += (_, e) => HandleTouchUp(element, session, e);
            element.LostTouchCapture += (_, _) => HandleLostPointerCapture(element, session, PointerKind.Touch);

            element.MouseDown += (_, e) => HandleMouseDown(element, session, e);
            element.MouseUp += (_, e) => HandleMouseUp(element, session, e);
            element.MouseLeave += (_, _) => HandleMouseLeave(element, session);
            element.LostMouseCapture += (_, _) => HandleLostPointerCapture(element, session, PointerKind.Mouse);
            element.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is bool visible && !visible && session.ActivePointer != PointerKind.None)
                {
                    bool wasMouse = session.ActivePointer == PointerKind.Mouse;
                    ResetPointerState(element, session);
                    if (wasMouse) ClearActiveMousePress(element);
                    session.OnCancel?.Invoke();
                }
            };
        }

        private static void HandleStylusDown(UIElement element, TapSession session, StylusDownEventArgs e)
        {
            if (!element.IsEnabled) return;

            if (session.ActivePointer != PointerKind.None)
            {
                if (HasActiveCapture(element))
                {
                    // 同一根手指先以 Touch 建立会话，随后提升出的 StylusDown 被吞掉：
                    // 记住这一配对，后面只送达 StylusUp（没有 TouchUp）时仍能完成轻点。
                    if (session.ActivePointer == PointerKind.Touch) session.StylusDownSeen = true;
                    e.Handled = true;
                    return;
                }
                ResetPointerState(element, session);
            }

            session.ActivePointer = PointerKind.Stylus;
            session.ActiveStylusId = e.StylusDevice?.Id ?? -1;
            session.DownPoint = e.GetPosition(element);
            MarkPromotedMouseSuppressed(session);

            element.CaptureStylus();
            session.OnPress?.Invoke(CreateSyntheticMouseArgs(element, Mouse.MouseDownEvent, MouseButtonState.Pressed));
            e.Handled = true;
        }

        private static void HandleStylusUp(UIElement element, TapSession session, StylusEventArgs e)
        {
            // 同一根手指会同时提升出 Stylus 与 Touch 两套事件，但真机上经常只送达其中一套的 Up。
            // 会话由 Touch 建立、且确实吞过这根手指提升出的 StylusDown 时，允许 StylusUp 完成轻点，
            // 否则会出现“按下有反馈、抬起不生效，需要点两下”。
            bool stylusSession = session.ActivePointer == PointerKind.Stylus
                && (e.StylusDevice?.Id ?? -1) == session.ActiveStylusId;
            bool promotedTouchSession = session.ActivePointer == PointerKind.Touch && session.StylusDownSeen;
            if (!stylusSession && !promotedTouchSession) return;

            CompleteTap(element, session, e.GetPosition(element));
            e.Handled = true;
        }

        private static void HandleTouchDown(UIElement element, TapSession session, TouchEventArgs e)
        {
            if (!element.IsEnabled) return;

            // 真机下 StylusDown 先于 TouchDown 到达：同一根手指已由 Stylus 分支接管，这里仅阻止父级手势窃取。
            if (session.ActivePointer == PointerKind.Stylus
                && (element.IsStylusCaptured || IsPromotedMouseSuppressed(session)))
            {
                session.TouchDownSeen = true;
                MarkPromotedMouseSuppressed(session);
                e.Handled = true;
                return;
            }

            if (session.ActivePointer == PointerKind.Touch && element.AreAnyTouchesCaptured)
            {
                MarkPromotedMouseSuppressed(session);
                e.Handled = true;
                return;
            }

            if (session.ActivePointer != PointerKind.None)
            {
                if (HasActiveCapture(element)) return;
                ResetPointerState(element, session);
            }

            session.ActivePointer = PointerKind.Touch;
            session.ActiveTouchId = e.TouchDevice?.Id ?? -1;
            session.DownPoint = e.GetTouchPoint(element).Position;
            MarkPromotedMouseSuppressed(session);

            if (e.TouchDevice != null)
                element.CaptureTouch(e.TouchDevice);

            session.OnPress?.Invoke(CreateSyntheticMouseArgs(element, Mouse.MouseDownEvent, MouseButtonState.Pressed));
            e.Handled = true;
        }

        private static void HandleTouchUp(UIElement element, TapSession session, TouchEventArgs e)
        {
            if (session.ActivePointer == PointerKind.Stylus)
            {
                // 会话由 Stylus 建立、且确实吞过这根手指提升出的 TouchDown 时，
                // 即使只送达 TouchUp 也要完成轻点（见 HandleStylusUp 的说明）。
                if (session.TouchDownSeen)
                {
                    CompleteTap(element, session, e.GetTouchPoint(element).Position);
                }
                else
                {
                    MarkPromotedMouseSuppressed(session);
                }
                e.Handled = true;
                return;
            }

            if (session.ActivePointer != PointerKind.Touch || (e.TouchDevice?.Id ?? -1) != session.ActiveTouchId)
                return;

            CompleteTap(element, session, e.GetTouchPoint(element).Position);
            e.Handled = true;
        }

        /// <summary>按抬起点是否仍在容差内决定完成一次轻点或取消，并复位本次会话。</summary>
        private static void CompleteTap(UIElement element, TapSession session, Point upPoint)
        {
            var downPoint = session.DownPoint;
            ResetPointerState(element, session);
            MarkPromotedMouseSuppressed(session);

            if (IsWithinTapBounds(element, downPoint, upPoint, session.TapToleranceDip))
                session.OnTap?.Invoke(CreateSyntheticMouseArgs(element, Mouse.MouseUpEvent, MouseButtonState.Released));
            else
                session.OnCancel?.Invoke();
        }

        private static void HandleMouseDown(UIElement element, TapSession session, MouseButtonEventArgs e)
        {
            if (!element.IsEnabled) return;
            if (e.ChangedButton != MouseButton.Left) return;

            if (e.StylusDevice != null && (session.ActivePointer != PointerKind.None || IsPromotedMouseSuppressed(session)))
            {
                e.Handled = true;
                return;
            }

            session.ActivePointer = PointerKind.Mouse;
            session.DownPoint = e.GetPosition(element);
            _activeMousePressElement = new WeakReference<UIElement>(element);

            if (e.StylusDevice == null && e.ButtonState == MouseButtonState.Pressed)
                element.CaptureMouse();

            session.OnPress?.Invoke(e);
        }

        private static void HandleMouseUp(UIElement element, TapSession session, MouseButtonEventArgs e)
        {
            if (!element.IsEnabled) return;
            if (e.ChangedButton != MouseButton.Left) return;

            if (e.StylusDevice != null)
            {
                if (IsPromotedMouseSuppressed(session))
                {
                    e.Handled = true;
                    return;
                }

                // 若某次触控只走了鼠标提升而未经过 StylusDown/TouchDown，仍放行这一次点击。
                ResetPointerState(element, session);
                session.OnTap?.Invoke(e);
                return;
            }

            if (session.ActivePointer == PointerKind.Mouse)
            {
                var upPoint = e.GetPosition(element);
                var downPoint = session.DownPoint;
                ResetPointerState(element, session);
                ClearActiveMousePress(element);

                // 鼠标：松开点仍在控件容差范围内（含宽按钮内部小幅移动），
                // 或按下/松开位移在阈值内（兼容触控板/自动化合成事件拿不到真实悬停坐标），均视为有效点击。
                if (IsWithinTapBounds(element, downPoint, upPoint, MouseReleaseToleranceDip)
                    || (upPoint - downPoint).Length <= MouseReleaseToleranceDip)
                    session.OnTap?.Invoke(e);
                else
                    session.OnCancel?.Invoke();
                return;
            }

            // 兼容无先导 MouseDown 的直接事件派发（如 UI 自动化/单测直接 RaiseEvent(Mouse.MouseUpEvent)）；
            // 但若用户在其他控件上按下后拖入当前控件松开，则不得误触发当前控件。
            if (!TryGetOtherActiveMousePress(element))
            {
                ClearActiveMousePress();
                session.OnTap?.Invoke(e);
            }
            else
            {
                ClearActiveMousePress();
            }
        }

        private static void HandleMouseLeave(UIElement element, TapSession session)
        {
            if (session.ActivePointer != PointerKind.Mouse) return;
            if (!session.CancelOnMouseLeave) return;

            ResetPointerState(element, session);
            ClearActiveMousePress(element);
            session.OnCancel?.Invoke();
        }

        private static void HandleLostPointerCapture(UIElement element, TapSession session, PointerKind expectedKind)
        {
            if (session.ActivePointer != expectedKind) return;

            session.ActivePointer = PointerKind.None;
            session.ActiveStylusId = -1;
            session.ActiveTouchId = -1;
            session.TouchDownSeen = false;
            session.StylusDownSeen = false;
            if (expectedKind == PointerKind.Mouse)
                ClearActiveMousePress(element);

            session.OnCancel?.Invoke();
        }

        private static bool HasActiveCapture(UIElement element)
        {
            return element.IsStylusCaptured || element.AreAnyTouchesCaptured || element.IsMouseCaptured;
        }

        private static void ResetPointerState(UIElement element, TapSession session)
        {
            session.ActivePointer = PointerKind.None;
            session.ActiveStylusId = -1;
            session.ActiveTouchId = -1;
            session.TouchDownSeen = false;
            session.StylusDownSeen = false;

            if (element.IsStylusCaptured)
                element.ReleaseStylusCapture();
            if (element.AreAnyTouchesCaptured)
                element.ReleaseAllTouchCaptures();
            if (element.IsMouseCaptured)
                element.ReleaseMouseCapture();
        }

        private static void MarkPromotedMouseSuppressed(TapSession session)
        {
            session.SuppressPromotedMouseUntilTick = Environment.TickCount64 + PromotedMouseSuppressWindowMs;
        }

        private static bool IsPromotedMouseSuppressed(TapSession session)
        {
            return Environment.TickCount64 <= session.SuppressPromotedMouseUntilTick;
        }

        private static bool IsWithinTapBounds(UIElement element, Point downPoint, Point upPoint, double toleranceDip)
        {
            var size = element.RenderSize;
            if (size.Width > 0 && size.Height > 0)
            {
                var expanded = new Rect(
                    -toleranceDip,
                    -toleranceDip,
                    size.Width + toleranceDip * 2,
                    size.Height + toleranceDip * 2);
                return expanded.Contains(upPoint);
            }

            // 无布局尺寸（纯逻辑单测环境）：按相对移动距离容差判断
            return (upPoint - downPoint).Length <= Math.Max(toleranceDip, DefaultTapToleranceDip);
        }

        private static bool TryGetOtherActiveMousePress(UIElement current)
        {
            if (_activeMousePressElement == null) return false;
            return _activeMousePressElement.TryGetTarget(out var active) && !ReferenceEquals(active, current);
        }

        private static void ClearActiveMousePress(UIElement expected = null)
        {
            if (expected == null)
            {
                _activeMousePressElement = null;
                return;
            }

            if (_activeMousePressElement != null
                && _activeMousePressElement.TryGetTarget(out var active)
                && ReferenceEquals(active, expected))
            {
                _activeMousePressElement = null;
            }
        }

        private static MouseButtonEventArgs CreateSyntheticMouseArgs(UIElement source, RoutedEvent routedEvent, MouseButtonState _)
        {
            return new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = routedEvent,
                Source = source
            };
        }
    }
}
