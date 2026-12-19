using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 给不透明的 WPF Popup 去掉 WS_EX_LAYERED 后用 Win32 窗口区域裁圆角。
    /// Windows 10 与 Windows 11 都可用；PopupRoot 尺寸/DPI 变化时重算区域。
    /// </summary>
    public static class PopupRoundedRegion
    {
        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(double),
            typeof(PopupRoundedRegion),
            new PropertyMetadata(0d, OnCornerRadiusChanged));

        public static double GetCornerRadius(DependencyObject element)
        {
            return (double)element.GetValue(CornerRadiusProperty);
        }

        public static void SetCornerRadius(DependencyObject element, double value)
        {
            element.SetValue(CornerRadiusProperty, value);
        }

        private sealed class State
        {
            public FrameworkElement Child;
            public SizeChangedEventHandler ChildSizeChanged;
            public RoutedEventHandler ChildLoaded;
            public HwndSource Source;
            public HwndSourceHook SourceHook;
            public IntPtr Hwnd;
            public int Width;
            public int Height;
            public int RadiusX;
            public int RadiusY;

            public void Invalidate()
            {
                Hwnd = IntPtr.Zero;
                Width = 0;
                Height = 0;
                RadiusX = 0;
                RadiusY = 0;
            }
        }

        private static readonly ConditionalWeakTable<Popup, State> States = new();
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
                    Attach(popup);
            }
            else if (States.TryGetValue(popup, out State state))
            {
                Detach(popup, state);
                States.Remove(popup);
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

        private static void Attach(Popup popup)
        {
            State state = States.GetOrCreateValue(popup);
            if (popup.Child is FrameworkElement child && !ReferenceEquals(state.Child, child))
            {
                DetachChild(state);
                state.Child = child;
                state.ChildSizeChanged = (_, _) => UpdateRegion(popup);
                state.ChildLoaded = (_, _) => UpdateRegion(popup);
                child.SizeChanged += state.ChildSizeChanged;
                child.Loaded += state.ChildLoaded;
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

        private static void UpdateRegion(Popup popup)
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement child) return;
            double radiusDip = GetCornerRadius(popup);
            if (!double.IsFinite(radiusDip) || radiusDip <= 0) return;
            if (PresentationSource.FromVisual(child) is not HwndSource source) return;
            if (source.Handle == IntPtr.Zero) return;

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
                state.Invalidate();
            }

            if (!GetClientRect(source.Handle, out NativeRect rect)) return;
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return;

            Matrix transform = source.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            int radiusX = Math.Max(1, (int)Math.Round(radiusDip * transform.M11));
            int radiusY = Math.Max(1, (int)Math.Round(radiusDip * transform.M22));
            if (state.Hwnd == source.Handle && state.Width == width && state.Height == height
                && state.RadiusX == radiusX && state.RadiusY == radiusY)
                return;

            IntPtr region = CreateRoundRectRgn(
                0, 0, width + 1, height + 1, radiusX * 2, radiusY * 2);
            if (region == IntPtr.Zero) return;
            if (SetWindowRgn(source.Handle, region, true) == 0)
            {
                DeleteObject(region);
                return;
            }

            state.Hwnd = source.Handle;
            state.Width = width;
            state.Height = height;
            state.RadiusX = radiusX;
            state.RadiusY = radiusY;
        }

        private static void Detach(Popup popup, State state)
        {
            DetachChild(state);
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

        private static void DetachChild(State state)
        {
            if (state.Child != null)
            {
                if (state.ChildSizeChanged != null)
                    state.Child.SizeChanged -= state.ChildSizeChanged;
                if (state.ChildLoaded != null)
                    state.Child.Loaded -= state.ChildLoaded;
            }
            state.Child = null;
            state.ChildSizeChanged = null;
            state.ChildLoaded = null;
        }
    }
}
