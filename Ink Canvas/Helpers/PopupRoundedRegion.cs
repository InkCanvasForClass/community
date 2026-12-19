using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 给不透明的 WPF Popup 去掉 WS_EX_LAYERED 后用 Win32 窗口区域裁圆角。
    /// Windows 10 与 Windows 11 都可用；区域跟随真实内容（排除 PopupOverflowRoom
    /// 的透明留白）以及缩放/位移动画，PopupRoot 尺寸或 DPI 变化时自动重算。
    /// </summary>
    public static class PopupRoundedRegion
    {
        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(double),
            typeof(PopupRoundedRegion),
            new PropertyMetadata(0d, OnCornerRadiusChanged));

        public static readonly DependencyProperty BackdropBrushProperty = DependencyProperty.RegisterAttached(
            "BackdropBrush",
            typeof(Brush),
            typeof(PopupRoundedRegion),
            new PropertyMetadata(null, OnBackdropBrushChanged));

        public static double GetCornerRadius(DependencyObject element)
        {
            return (double)element.GetValue(CornerRadiusProperty);
        }

        public static void SetCornerRadius(DependencyObject element, double value)
        {
            element.SetValue(CornerRadiusProperty, value);
        }

        public static Brush GetBackdropBrush(DependencyObject element)
        {
            return (Brush)element.GetValue(BackdropBrushProperty);
        }

        public static void SetBackdropBrush(DependencyObject element, Brush value)
        {
            element.SetValue(BackdropBrushProperty, value);
        }

        private sealed class State
        {
            public FrameworkElement Host;
            public FrameworkElement Content;
            public SizeChangedEventHandler HostSizeChanged;
            public RoutedEventHandler HostLoaded;
            public SizeChangedEventHandler ContentSizeChanged;
            public RoutedEventHandler ContentLoaded;
            public HwndSource Source;
            public HwndSourceHook SourceHook;
            public IntPtr Hwnd;
            public int ClientWidth;
            public int ClientHeight;
            public int RegionLeft;
            public int RegionTop;
            public int RegionRight;
            public int RegionBottom;
            public int RadiusX;
            public int RadiusY;
            public bool HasBackdropColor;
            public Color BackdropColor;

            public void Invalidate()
            {
                Hwnd = IntPtr.Zero;
                ClientWidth = 0;
                ClientHeight = 0;
                RegionLeft = 0;
                RegionTop = 0;
                RegionRight = 0;
                RegionBottom = 0;
                RadiusX = 0;
                RadiusY = 0;
            }

            public void InvalidateBackdropColor()
            {
                HasBackdropColor = false;
            }
        }

        private static readonly ConditionalWeakTable<Popup, State> States = new();
        private const string OverflowRoomHostTag = "PopupOverflowRoomHost";
        private const int WmSize = 0x0005;
        private const int WmDpiChanged = 0x02E0;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateRoundRectRgn(
            int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowRgn(
            IntPtr hwnd, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hwnd);

        private static void OnCornerRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Popup popup) return;

            popup.Opened -= Popup_Opened;
            popup.Closed -= Popup_Closed;

            if (e.NewValue is double radius && radius > 0)
            {
                popup.Opened += Popup_Opened;
                popup.Closed += Popup_Closed;
                if (popup.IsOpen)
                {
                    if (States.TryGetValue(popup, out State state))
                        state.Invalidate();
                    Attach(popup);
                }
            }
            else if (States.TryGetValue(popup, out State state))
            {
                Detach(popup, state);
                States.Remove(popup);
            }
        }

        private static void OnBackdropBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Popup popup && popup.IsOpen && States.TryGetValue(popup, out State state))
            {
                state.InvalidateBackdropColor();
                UpdateRegion(popup);
            }
        }

        private static void Popup_Opened(object sender, EventArgs e)
        {
            if (sender is Popup popup) Attach(popup);
        }

        private static void Popup_Closed(object sender, EventArgs e)
        {
            if (sender is Popup popup && States.TryGetValue(popup, out State state))
                Detach(popup, state);
        }

        internal static void Refresh(Popup popup)
        {
            if (popup != null && popup.IsOpen && GetCornerRadius(popup) > 0)
                UpdateRegion(popup);
        }

        private static void Attach(Popup popup)
        {
            State state = States.GetOrCreateValue(popup);
            FrameworkElement host = popup.Child as FrameworkElement;
            FrameworkElement content = host != null ? ResolveContent(host) : null;

            if (!ReferenceEquals(state.Host, host) || !ReferenceEquals(state.Content, content))
            {
                DetachVisualEvents(state);
                state.Host = host;
                state.Content = content;
                if (host != null)
                {
                    state.HostSizeChanged = (_, _) => UpdateRegion(popup);
                    state.HostLoaded = (_, _) => UpdateRegion(popup);
                    host.SizeChanged += state.HostSizeChanged;
                    host.Loaded += state.HostLoaded;
                }
                if (content != null && !ReferenceEquals(content, host))
                {
                    state.ContentSizeChanged = (_, _) => UpdateRegion(popup);
                    state.ContentLoaded = (_, _) => UpdateRegion(popup);
                    content.SizeChanged += state.ContentSizeChanged;
                    content.Loaded += state.ContentLoaded;
                }
                state.Invalidate();
            }

            UpdateRegion(popup);
            ScheduleUpdate(popup, DispatcherPriority.Loaded);
            ScheduleUpdate(popup, DispatcherPriority.ContextIdle);
        }

        private static void ScheduleUpdate(Popup popup, DispatcherPriority priority)
        {
            popup.Dispatcher.BeginInvoke(priority, new Action(() => UpdateRegion(popup)));
        }

        private static FrameworkElement ResolveContent(FrameworkElement host)
        {
            // PopupOverflowRoom 用一层带 Padding 的 Border 包装内容供缩放动画溢出；
            // 那圈 Padding 在非分层窗口里会渲染成黑色，不能算进可见区域。
            if (host is Border border
                && string.Equals(border.Tag as string, OverflowRoomHostTag, StringComparison.Ordinal)
                && border.Child is FrameworkElement inner)
            {
                return inner;
            }
            return host;
        }

        private static void UpdateRegion(Popup popup)
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement host) return;
            double radiusDip = GetCornerRadius(popup);
            if (!double.IsFinite(radiusDip) || radiusDip <= 0) return;
            if (PresentationSource.FromVisual(host) is not HwndSource source) return;
            if (source.Handle == IntPtr.Zero || source.RootVisual is not Visual rootVisual) return;

            FrameworkElement content = ResolveContent(host);
            if (content == null || !content.IsVisible
                || content.ActualWidth <= 0 || content.ActualHeight <= 0)
                return;

            State state = States.GetOrCreateValue(popup);
            if (!ReferenceEquals(state.Source, source))
            {
                if (state.Source != null && state.SourceHook != null)
                    state.Source.RemoveHook(state.SourceHook);
                state.Source = source;
                state.SourceHook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    // PopupRoot 尺寸变化时会先发 WM_SIZE，再完成 WPF 布局；延后一拍重算区域。
                    if (msg == WmSize || msg == WmDpiChanged)
                    {
                        state.Invalidate();
                        ScheduleUpdate(popup, DispatcherPriority.Loaded);
                    }
                    return IntPtr.Zero;
                };
                source.AddHook(state.SourceHook);
                state.InvalidateBackdropColor();
                state.Invalidate();
            }

            ApplyBackdropColor(popup, source, state);

            if (!GetClientRect(source.Handle, out NativeRect rect)) return;
            int clientWidth = rect.Right - rect.Left;
            int clientHeight = rect.Bottom - rect.Top;
            if (clientWidth <= 0 || clientHeight <= 0) return;

            Point p0, p1, p2, p3;
            try
            {
                GeneralTransform toRoot = content.TransformToAncestor(rootVisual);
                p0 = toRoot.Transform(new Point(0, 0));
                p1 = toRoot.Transform(new Point(content.ActualWidth, content.ActualHeight));
                p2 = toRoot.Transform(new Point(0, content.ActualHeight));
                p3 = toRoot.Transform(new Point(content.ActualWidth, 0));
            }
            catch (InvalidOperationException)
            {
                return;
            }

            double leftDip = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double topDip = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double rightDip = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double bottomDip = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            if (!double.IsFinite(leftDip) || !double.IsFinite(topDip)
                || !double.IsFinite(rightDip) || !double.IsFinite(bottomDip)
                || rightDip <= leftDip || bottomDip <= topDip)
                return;

            Matrix device = source.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            int regionLeft = Math.Clamp((int)Math.Floor(leftDip * device.M11), 0, clientWidth);
            int regionTop = Math.Clamp((int)Math.Floor(topDip * device.M22), 0, clientHeight);
            int regionRight = Math.Clamp((int)Math.Ceiling(rightDip * device.M11), 0, clientWidth);
            int regionBottom = Math.Clamp((int)Math.Ceiling(bottomDip * device.M22), 0, clientHeight);
            if (regionRight <= regionLeft || regionBottom <= regionTop) return;

            // 缩放动画期间圆角半径也按内容当前缩放比例同步，避免过冲时被区域削平。
            double renderedWidth = rightDip - leftDip;
            double renderedHeight = bottomDip - topDip;
            double scaleX = renderedWidth / content.ActualWidth;
            double scaleY = renderedHeight / content.ActualHeight;
            double scale = Math.Max(0.25, Math.Min(4.0, (scaleX + scaleY) / 2.0));
            int regionWidth = regionRight - regionLeft;
            int regionHeight = regionBottom - regionTop;
            int radiusX = Math.Min(
                Math.Max(1, (int)Math.Round(radiusDip * scale * device.M11)),
                Math.Max(1, regionWidth / 2));
            int radiusY = Math.Min(
                Math.Max(1, (int)Math.Round(radiusDip * scale * device.M22)),
                Math.Max(1, regionHeight / 2));

            if (state.Hwnd == source.Handle
                && state.ClientWidth == clientWidth && state.ClientHeight == clientHeight
                && state.RegionLeft == regionLeft && state.RegionTop == regionTop
                && state.RegionRight == regionRight && state.RegionBottom == regionBottom
                && state.RadiusX == radiusX && state.RadiusY == radiusY)
                return;

            IntPtr region = CreateRoundRectRgn(
                regionLeft, regionTop, regionRight + 1, regionBottom + 1,
                radiusX * 2, radiusY * 2);
            if (region == IntPtr.Zero) return;
            if (SetWindowRgn(source.Handle, region, true) == 0)
            {
                DeleteObject(region);
                return;
            }

            state.Hwnd = source.Handle;
            state.ClientWidth = clientWidth;
            state.ClientHeight = clientHeight;
            state.RegionLeft = regionLeft;
            state.RegionTop = regionTop;
            state.RegionRight = regionRight;
            state.RegionBottom = regionBottom;
            state.RadiusX = radiusX;
            state.RadiusY = radiusY;
        }

        private static void ApplyBackdropColor(Popup popup, HwndSource source, State state)
        {
            if (source.CompositionTarget == null) return;

            Brush brush = GetBackdropBrush(popup)
                          ?? popup.TryFindResource("FloatingBarAccentBrush") as Brush
                          ?? popup.TryFindResource("FloatingBarBorderBrush") as Brush;
            Color color = Color.FromRgb(0, 0, 0);
            if (brush is SolidColorBrush solid)
            {
                color = solid.Color;
            }
            else if (brush is GradientBrush gradient && gradient.GradientStops.Count > 0)
            {
                color = gradient.GradientStops[0].Color;
            }
            color = Color.FromArgb(255, color.R, color.G, color.B);

            if (state.HasBackdropColor && state.BackdropColor == color) return;
            source.CompositionTarget.BackgroundColor = color;
            state.BackdropColor = color;
            state.HasBackdropColor = true;
        }

        private static void Detach(Popup popup, State state)
        {
            DetachVisualEvents(state);
            if (state.Source != null && state.SourceHook != null)
            {
                state.Source.RemoveHook(state.SourceHook);
                state.SourceHook = null;
            }
            if (state.Hwnd != IntPtr.Zero && IsWindow(state.Hwnd))
                SetWindowRgn(state.Hwnd, IntPtr.Zero, true);
            state.Source = null;
            state.Invalidate();
        }

        private static void DetachVisualEvents(State state)
        {
            if (state.Host != null)
            {
                if (state.HostSizeChanged != null)
                    state.Host.SizeChanged -= state.HostSizeChanged;
                if (state.HostLoaded != null)
                    state.Host.Loaded -= state.HostLoaded;
            }
            if (state.Content != null && !ReferenceEquals(state.Content, state.Host))
            {
                if (state.ContentSizeChanged != null)
                    state.Content.SizeChanged -= state.ContentSizeChanged;
                if (state.ContentLoaded != null)
                    state.Content.Loaded -= state.ContentLoaded;
            }
            state.Host = null;
            state.Content = null;
            state.HostSizeChanged = null;
            state.HostLoaded = null;
            state.ContentSizeChanged = null;
            state.ContentLoaded = null;
        }
    }
}
