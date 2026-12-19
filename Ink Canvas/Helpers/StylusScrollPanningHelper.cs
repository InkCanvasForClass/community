using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 让物理数位板笔/手写笔在所有可滚动 WPF <see cref="ScrollViewer"/>（设置页、侧边栏、弹层等）上
    /// 像浏览器和带悬停的触摸屏一样拖拽滑动并带惯性。
    /// <para>轻点不拦截，滑块、滚动条、文本框、画布与拖动把手保持原有交互；
    /// 在 <see cref="UIElement.PreviewStylusUpEvent"/> 上绝不置 <c>e.Handled = true</c>，
    /// 避免破坏 WPF <c>WispLogic.PostProcessInput</c> 的状态复位。</para>
    /// </summary>
    public static class StylusScrollPanningHelper
    {
        internal const double DragThresholdDip = 8.0;
        internal const double MinInertiaStartVelocityDipPerSec = 120.0;
        internal const double MaxInertiaVelocityDipPerSec = 4000.0;
        internal const double MinInertiaStopVelocityDipPerSec = 18.0;
        internal const double InertiaDecayRatePerSec = 5.5;
        private const long VelocityPauseResetMs = 80;
        private const long SuppressedClickWindowMs = 150;

        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsEnabled",
                typeof(bool),
                typeof(StylusScrollPanningHelper),
                new PropertyMetadata(true));

        public static bool GetIsEnabled(DependencyObject element)
            => element != null && (bool)element.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject element, bool value)
            => element?.SetValue(IsEnabledProperty, value);

        private sealed class PenPanSession
        {
            public ScrollViewer Viewer;
            public int StylusId;
            public bool AllowVertical;
            public bool AllowHorizontal;
            public Point DownPoint;
            public Point AnchorPoint;
            public double AnchorVerticalOffset;
            public double AnchorHorizontalOffset;
            public Point LastPoint;
            public long LastMoveTimestamp;
            public double VelocityX;
            public double VelocityY;
            public bool IsDragging;
        }

        private sealed class InertiaState
        {
            public ScrollViewer Viewer;
            public bool AllowVertical;
            public bool AllowHorizontal;
            public double VelocityX;
            public double VelocityY;
            public long LastFrameTimestamp;
            public RoutedEventHandler UnloadedHandler;
        }

        private static bool _initialized;
        private static PenPanSession _activeSession;
        private static InertiaState _activeInertia;
        private static int _suppressClickStylusId = int.MinValue;
        private static long _suppressClickUntilTick;

        internal static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewStylusDownEvent,
                new StylusDownEventHandler(OnScrollViewerPreviewStylusDown),
                handledEventsToo: false);
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewStylusMoveEvent,
                new StylusEventHandler(OnScrollViewerPreviewStylusMove),
                handledEventsToo: false);
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewStylusUpEvent,
                new StylusEventHandler(OnScrollViewerPreviewStylusUp),
                handledEventsToo: false);
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.LostStylusCaptureEvent,
                new StylusEventHandler(OnScrollViewerLostStylusCapture),
                handledEventsToo: false);
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewMouseLeftButtonUpEvent,
                new MouseButtonEventHandler(OnScrollViewerPreviewMouseLeftButtonUp),
                handledEventsToo: true);
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewMouseWheelEvent,
                new MouseWheelEventHandler(OnScrollViewerPreviewMouseWheel),
                handledEventsToo: true);
        }

        internal static bool ResolveAllowedPanAxes(
            PanningMode mode,
            ScrollBarVisibility verticalVisibility,
            ScrollBarVisibility horizontalVisibility,
            double scrollableHeight,
            double scrollableWidth,
            out bool allowVertical,
            out bool allowHorizontal)
        {
            bool hasVertical = verticalVisibility != ScrollBarVisibility.Disabled && scrollableHeight > 0.5;
            bool hasHorizontal = horizontalVisibility != ScrollBarVisibility.Disabled && scrollableWidth > 0.5;

            switch (mode)
            {
                case PanningMode.VerticalOnly:
                    allowVertical = hasVertical;
                    allowHorizontal = false;
                    break;
                case PanningMode.HorizontalOnly:
                    allowVertical = false;
                    allowHorizontal = hasHorizontal;
                    break;
                default:
                    allowVertical = hasVertical;
                    allowHorizontal = hasHorizontal;
                    break;
            }

            return allowVertical || allowHorizontal;
        }

        internal static bool ShouldStartPenPan(
            double deltaX,
            double deltaY,
            bool allowVertical,
            bool allowHorizontal)
        {
            if (allowVertical && Math.Abs(deltaY) >= DragThresholdDip)
                return true;
            if (allowHorizontal && Math.Abs(deltaX) >= DragThresholdDip)
                return true;
            return false;
        }

        internal static double ComputeNextScrollOffset(
            double anchorOffset,
            double dragDeltaDip,
            double scrollableExtent,
            bool canContentScroll,
            double viewportSize,
            double actualSize)
        {
            double maxOffset = Math.Max(0.0, scrollableExtent);
            double scale = canContentScroll
                ? (viewportSize > 0.0 && actualSize > 1.0 ? viewportSize / actualSize : 1.0 / 36.0)
                : 1.0;
            return Math.Clamp(anchorOffset - dragDeltaDip * scale, 0.0, maxOffset);
        }

        internal static double DecayInertiaVelocity(double velocityDipPerSecond, double dtSeconds)
        {
            if (dtSeconds <= 0.0) return velocityDipPerSecond;
            double decayed = velocityDipPerSecond * Math.Exp(-InertiaDecayRatePerSec * dtSeconds);
            return Math.Abs(decayed) < MinInertiaStopVelocityDipPerSec ? 0.0 : decayed;
        }

        internal static bool IsExcludedInteractiveControl(DependencyObject element)
        {
            return element is ScrollBar
                || element is Thumb
                || element is RangeBase
                || element is TextBoxBase
                || element is PasswordBox
                || element is InkCanvas
                || (element != null && TouchAwareDragDropHelper.GetIsGripHandle(element));
        }

        private static bool IsEligiblePhysicalPen(StylusEventArgs e)
        {
            var device = e?.StylusDevice;
            if (device?.TabletDevice?.Type != TabletDeviceType.Stylus)
                return false;
            if (device.Inverted)
                return false;
            return !IsBarrelButtonDown(device);
        }

        private static bool IsBarrelButtonDown(StylusDevice device)
        {
            try
            {
                var buttons = device.StylusButtons;
                if (buttons == null) return false;
                var barrelId = StylusPointProperties.BarrelButton.Id;
                foreach (StylusButton button in buttons)
                {
                    if (button != null
                        && button.Guid == barrelId
                        && button.StylusButtonState == StylusButtonState.Down)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            return false;
        }

        private static bool CanScrollViewerOwnPenSource(ScrollViewer owner, DependencyObject source)
        {
            if (owner == null || !owner.IsVisible || !GetIsEnabled(owner))
                return false;

            DependencyObject current = source;
            int guard = 0;
            while (current != null && guard++ < 256)
            {
                if (ReferenceEquals(current, owner))
                    return true;

                if (IsExcludedInteractiveControl(current))
                    return false;

                if (current is ScrollViewer inner
                    && GetIsEnabled(inner)
                    && ResolveAllowedPanAxes(
                        inner.PanningMode,
                        inner.VerticalScrollBarVisibility,
                        inner.HorizontalScrollBarVisibility,
                        inner.ScrollableHeight,
                        inner.ScrollableWidth,
                        out _,
                        out _))
                {
                    return false;
                }

                current = GetParent(current);
            }

            return true;
        }

        private static DependencyObject GetParent(DependencyObject element)
        {
            if (element == null) return null;
            if (element is Visual || element is Visual3D)
            {
                var visualParent = VisualTreeHelper.GetParent(element);
                if (visualParent != null) return visualParent;
            }
            return LogicalTreeHelper.GetParent(element);
        }

        private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
        {
            int guard = 0;
            while (element != null && guard++ < 256)
            {
                if (ReferenceEquals(element, ancestor)) return true;
                element = GetParent(element);
            }
            return false;
        }

        private static void OnScrollViewerPreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            CancelActiveInertia();

            if (sender is not ScrollViewer scrollViewer) return;
            if (!IsEligiblePhysicalPen(e)) return;
            if (!GetIsEnabled(scrollViewer)) return;

            if (!ResolveAllowedPanAxes(
                scrollViewer.PanningMode,
                scrollViewer.VerticalScrollBarVisibility,
                scrollViewer.HorizontalScrollBarVisibility,
                scrollViewer.ScrollableHeight,
                scrollViewer.ScrollableWidth,
                out bool allowVertical,
                out bool allowHorizontal))
            {
                return;
            }

            if (!CanScrollViewerOwnPenSource(scrollViewer, e.OriginalSource as DependencyObject))
                return;

            // 外层 ScrollViewer 路由先于内层；若内层已在这次 Down 里建了会话则让给内层。
            if (_activeSession != null && _activeSession.StylusId == e.StylusDevice.Id
                && IsDescendantOf(_activeSession.Viewer, scrollViewer)
                && !ReferenceEquals(_activeSession.Viewer, scrollViewer))
            {
                return;
            }

            Point pos = e.GetPosition(scrollViewer);
            _activeSession = new PenPanSession
            {
                Viewer = scrollViewer,
                StylusId = e.StylusDevice.Id,
                AllowVertical = allowVertical,
                AllowHorizontal = allowHorizontal,
                DownPoint = pos,
                AnchorPoint = pos,
                AnchorVerticalOffset = scrollViewer.VerticalOffset,
                AnchorHorizontalOffset = scrollViewer.HorizontalOffset,
                LastPoint = pos,
                LastMoveTimestamp = Stopwatch.GetTimestamp()
            };
        }

        private static void OnScrollViewerPreviewStylusMove(object sender, StylusEventArgs e)
        {
            var session = _activeSession;
            if (session == null || sender is not ScrollViewer scrollViewer) return;
            if (!ReferenceEquals(session.Viewer, scrollViewer)) return;
            if (e.StylusDevice == null || e.StylusDevice.Id != session.StylusId) return;

            if (e.StylusDevice.InAir || e.StylusDevice.Inverted || IsBarrelButtonDown(e.StylusDevice))
            {
                EndSession(releaseCapture: true);
                return;
            }

            Point pos = e.GetPosition(scrollViewer);
            long now = Stopwatch.GetTimestamp();

            if (!session.IsDragging)
            {
                if (!ShouldStartPenPan(
                    pos.X - session.DownPoint.X,
                    pos.Y - session.DownPoint.Y,
                    session.AllowVertical,
                    session.AllowHorizontal))
                {
                    return;
                }

                // 以越过阈值的当前点作为锚点，避免首帧突跳。
                session.IsDragging = true;
                session.AnchorPoint = pos;
                session.AnchorVerticalOffset = scrollViewer.VerticalOffset;
                session.AnchorHorizontalOffset = scrollViewer.HorizontalOffset;
                session.LastPoint = pos;
                session.LastMoveTimestamp = now;
                session.VelocityX = 0.0;
                session.VelocityY = 0.0;

                if (Mouse.Captured is DependencyObject mouseCaptured
                    && IsDescendantOf(mouseCaptured, scrollViewer))
                {
                    Mouse.Capture(null);
                }

                scrollViewer.CaptureStylus();
                e.Handled = true;
                return;
            }

            double dtSeconds = Math.Max(0.0, (now - session.LastMoveTimestamp) / (double)Stopwatch.Frequency);
            if (dtSeconds > 0.001)
            {
                double instVx = (pos.X - session.LastPoint.X) / dtSeconds;
                double instVy = (pos.Y - session.LastPoint.Y) / dtSeconds;
                const double blend = 0.35;
                session.VelocityX = session.VelocityX * (1.0 - blend) + instVx * blend;
                session.VelocityY = session.VelocityY * (1.0 - blend) + instVy * blend;
            }
            session.LastPoint = pos;
            session.LastMoveTimestamp = now;

            if (session.AllowVertical)
            {
                double nextV = ComputeNextScrollOffset(
                    session.AnchorVerticalOffset,
                    pos.Y - session.AnchorPoint.Y,
                    scrollViewer.ScrollableHeight,
                    scrollViewer.CanContentScroll,
                    scrollViewer.ViewportHeight,
                    scrollViewer.ActualHeight);
                scrollViewer.ScrollToVerticalOffset(nextV);
            }

            if (session.AllowHorizontal)
            {
                double nextH = ComputeNextScrollOffset(
                    session.AnchorHorizontalOffset,
                    pos.X - session.AnchorPoint.X,
                    scrollViewer.ScrollableWidth,
                    scrollViewer.CanContentScroll,
                    scrollViewer.ViewportWidth,
                    scrollViewer.ActualWidth);
                scrollViewer.ScrollToHorizontalOffset(nextH);
            }

            e.Handled = true;
        }

        private static void OnScrollViewerPreviewStylusUp(object sender, StylusEventArgs e)
        {
            var session = _activeSession;
            if (session == null || sender is not ScrollViewer scrollViewer) return;
            if (!ReferenceEquals(session.Viewer, scrollViewer)) return;
            if (e.StylusDevice == null || e.StylusDevice.Id != session.StylusId) return;

            bool wasDragging = session.IsDragging;
            double vx = session.AllowHorizontal ? session.VelocityX : 0.0;
            double vy = session.AllowVertical ? session.VelocityY : 0.0;
            long lastMoveTs = session.LastMoveTimestamp;
            bool allowV = session.AllowVertical;
            bool allowH = session.AllowHorizontal;
            int stylusId = session.StylusId;

            EndSession(releaseCapture: wasDragging);

            if (!wasDragging)
                return;

            // 绝不在 PreviewStylusUp 上置 e.Handled = true：让 WPF WispLogic 完整复位；
            // 提升出来的鼠标抬起由 OnScrollViewerPreviewMouseLeftButtonUp 吞掉以防误触点击。
            _suppressClickStylusId = stylusId;
            _suppressClickUntilTick = Environment.TickCount64 + SuppressedClickWindowMs;

            double pauseMs = (Stopwatch.GetTimestamp() - lastMoveTs) * 1000.0 / Stopwatch.Frequency;
            if (pauseMs > VelocityPauseResetMs)
                return;

            vx = Math.Clamp(vx, -MaxInertiaVelocityDipPerSec, MaxInertiaVelocityDipPerSec);
            vy = Math.Clamp(vy, -MaxInertiaVelocityDipPerSec, MaxInertiaVelocityDipPerSec);
            double speed = Math.Sqrt(vx * vx + vy * vy);
            if (speed >= MinInertiaStartVelocityDipPerSec)
                StartInertia(scrollViewer, allowV, allowH, vx, vy);
        }

        private static void OnScrollViewerLostStylusCapture(object sender, StylusEventArgs e)
        {
            var session = _activeSession;
            if (session == null || sender is not ScrollViewer scrollViewer) return;
            if (!ReferenceEquals(session.Viewer, scrollViewer)) return;
            if (session.IsDragging)
                EndSession(releaseCapture: false);
        }

        private static void OnScrollViewerPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.StylusDevice == null) return;
            if (e.StylusDevice.Id != _suppressClickStylusId) return;
            if (Environment.TickCount64 > _suppressClickUntilTick)
            {
                _suppressClickStylusId = int.MinValue;
                return;
            }

            _suppressClickStylusId = int.MinValue;
            e.Handled = true;
        }

        private static void OnScrollViewerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            CancelActiveInertia();
        }

        private static void EndSession(bool releaseCapture)
        {
            var session = _activeSession;
            _activeSession = null;
            if (releaseCapture && session?.Viewer != null && session.Viewer.IsStylusCaptured)
            {
                try { session.Viewer.ReleaseStylusCapture(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
        }

        private static void StartInertia(
            ScrollViewer viewer,
            bool allowVertical,
            bool allowHorizontal,
            double velocityX,
            double velocityY)
        {
            CancelActiveInertia();
            if (viewer == null || !viewer.IsLoaded) return;

            var state = new InertiaState
            {
                Viewer = viewer,
                AllowVertical = allowVertical,
                AllowHorizontal = allowHorizontal,
                VelocityX = velocityX,
                VelocityY = velocityY,
                LastFrameTimestamp = Stopwatch.GetTimestamp()
            };
            state.UnloadedHandler = (_, _) =>
            {
                if (ReferenceEquals(_activeInertia, state))
                    CancelActiveInertia();
            };
            viewer.Unloaded += state.UnloadedHandler;

            _activeInertia = state;
            CompositionTarget.Rendering += OnInertiaRendering;
        }

        private static void OnInertiaRendering(object sender, EventArgs e)
        {
            var state = _activeInertia;
            if (state == null || state.Viewer == null || !state.Viewer.IsLoaded || !state.Viewer.IsVisible)
            {
                CancelActiveInertia();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            double dt = Math.Clamp((now - state.LastFrameTimestamp) / (double)Stopwatch.Frequency, 0.0, 0.05);
            state.LastFrameTimestamp = now;
            if (dt <= 0.0) return;

            var viewer = state.Viewer;

            if (state.AllowVertical && Math.Abs(state.VelocityY) > 0.0)
            {
                double prev = viewer.VerticalOffset;
                double next = ComputeNextScrollOffset(
                    prev,
                    state.VelocityY * dt,
                    viewer.ScrollableHeight,
                    viewer.CanContentScroll,
                    viewer.ViewportHeight,
                    viewer.ActualHeight);
                if (Math.Abs(next - prev) > 0.001)
                    viewer.ScrollToVerticalOffset(next);
                else
                    state.VelocityY = 0.0;
                state.VelocityY = DecayInertiaVelocity(state.VelocityY, dt);
            }

            if (state.AllowHorizontal && Math.Abs(state.VelocityX) > 0.0)
            {
                double prev = viewer.HorizontalOffset;
                double next = ComputeNextScrollOffset(
                    prev,
                    state.VelocityX * dt,
                    viewer.ScrollableWidth,
                    viewer.CanContentScroll,
                    viewer.ViewportWidth,
                    viewer.ActualWidth);
                if (Math.Abs(next - prev) > 0.001)
                    viewer.ScrollToHorizontalOffset(next);
                else
                    state.VelocityX = 0.0;
                state.VelocityX = DecayInertiaVelocity(state.VelocityX, dt);
            }

            if (Math.Abs(state.VelocityX) <= 0.0 && Math.Abs(state.VelocityY) <= 0.0)
                CancelActiveInertia();
        }

        private static void CancelActiveInertia()
        {
            var state = _activeInertia;
            if (state == null) return;
            _activeInertia = null;
            CompositionTarget.Rendering -= OnInertiaRendering;
            if (state.Viewer != null && state.UnloadedHandler != null)
            {
                try { state.Viewer.Unloaded -= state.UnloadedHandler; }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
        }
    }
}
