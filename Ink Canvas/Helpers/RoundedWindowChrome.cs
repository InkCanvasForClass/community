using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 为不透明圆角窗口启用原生形状：Windows 11 走 DWM 抗锯齿圆角，
    /// 不支持原生圆角的系统才回退到 Win32 区域裁剪。窗口不启用
    /// AllowsTransparency，也不扩展 DWM 玻璃框。
    /// </summary>
    internal static class RoundedWindowChrome
    {
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmcpDoNotRound = 1;
        private const int DwmcpRound = 2;
        private const int WmSize = 0x0005;
        private const int WmDpiChanged = 0x02E0;
        private const int WmDwmCompositionChanged = 0x031E;

        private sealed class State
        {
            public double CornerRadiusDip;
            public HwndSource Source;
            public HwndSourceHook SourceHook;
            public EventHandler SourceInitializedHandler;
            public RoutedEventHandler LoadedHandler;
            public SizeChangedEventHandler WindowSizeChangedHandler;
            public EventHandler ClosedHandler;
            public bool UpdateScheduled;
            public bool Closed;
            public bool UseNativeRounding;
        }

        private static readonly ConditionalWeakTable<Window, State> States = new();

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attribute, ref int value, int size);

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

        public static void Apply(Window window, double cornerRadiusDip)
        {
            ApplyCore(window, cornerRadiusDip, useNativeRounding: true);
        }

        internal static void ApplyLegacyRegion(Window window, double cornerRadiusDip)
        {
            ApplyCore(window, cornerRadiusDip, useNativeRounding: false);
        }

        private static void ApplyCore(Window window, double cornerRadiusDip, bool useNativeRounding)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));
            if (!double.IsFinite(cornerRadiusDip) || cornerRadiusDip <= 0)
                throw new ArgumentOutOfRangeException(nameof(cornerRadiusDip));
            if (window.Content is not FrameworkElement content)
                throw new InvalidOperationException("A rounded window must have a FrameworkElement content root.");
            if (content.Margin != default(Thickness))
                throw new InvalidOperationException(
                    "A rounded window content root must fill the HWND; bake the outer margin into the window size.");

            var chrome = new WindowChrome
            {
                // 只保留无边框命中模型，不把客户区交给 DWM 玻璃。
                GlassFrameThickness = default(Thickness),
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(window, chrome);

            // 默认 Window 模板会按 WindowChrome 保留标题区域，导致客户区整体下移。
            // 压平模板后，圆角卡片与实际 HWND 完全重合。
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var decorator = new FrameworkElementFactory(typeof(AdornerDecorator));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(UIElement.ClipToBoundsProperty, true);
            decorator.AppendChild(presenter);
            root.AppendChild(decorator);
            window.Template = new ControlTemplate
            {
                TargetType = typeof(Window),
                VisualTree = root
            };

            // 根背景跟随卡片背景：DWM 抗锯齿切角时，缝隙里不会露出透明表面的黑色。
            BindContentBackground(window, content);

            State state = States.GetOrCreateValue(window);
            Detach(window, state);
            state.CornerRadiusDip = cornerRadiusDip;
            state.Closed = false;
            state.UseNativeRounding = useNativeRounding;

            state.SourceInitializedHandler = (_, _) =>
            {
                AttachSource(window, state);
                UpdateWindowShape(window, state);
                ScheduleUpdate(window, state, DispatcherPriority.Loaded);
            };
            state.LoadedHandler = (_, _) =>
            {
                UpdateWindowShape(window, state);
                ScheduleUpdate(window, state, DispatcherPriority.ContextIdle);
            };
            state.WindowSizeChangedHandler = (_, _) => ScheduleUpdate(window, state, DispatcherPriority.Loaded);
            state.ClosedHandler = (_, _) =>
            {
                Detach(window, state);
                state.Closed = true;
                States.Remove(window);
            };

            window.SourceInitialized += state.SourceInitializedHandler;
            window.Loaded += state.LoadedHandler;
            window.SizeChanged += state.WindowSizeChangedHandler;
            window.Closed += state.ClosedHandler;

            if (window.IsLoaded)
            {
                AttachSource(window, state);
                UpdateWindowShape(window, state);
            }
        }

        private static void BindContentBackground(Window window, FrameworkElement content)
        {
            DependencyProperty backgroundProperty;
            switch (content)
            {
                case Border border:
                    backgroundProperty = Border.BackgroundProperty;
                    break;
                case Panel panel:
                    backgroundProperty = Panel.BackgroundProperty;
                    break;
                case Control control:
                    backgroundProperty = Control.BackgroundProperty;
                    break;
                default:
                    window.Background = Brushes.Transparent;
                    return;
            }

            window.SetBinding(Window.BackgroundProperty, new Binding
            {
                Source = content,
                Path = new PropertyPath(backgroundProperty),
                Mode = BindingMode.OneWay
            });
        }

        private static void AttachSource(Window window, State state)
        {
            if (state.Closed || PresentationSource.FromVisual(window) is not HwndSource source)
                return;
            if (ReferenceEquals(state.Source, source))
                return;

            if (state.Source != null && state.SourceHook != null)
                state.Source.RemoveHook(state.SourceHook);

            state.Source = source;
            state.SourceHook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WmSize)
                {
                    ScheduleUpdate(window, state, DispatcherPriority.Loaded);
                }
                else if (msg == WmDpiChanged || msg == WmDwmCompositionChanged)
                {
                    ScheduleUpdate(window, state, DispatcherPriority.Loaded);
                }
                return IntPtr.Zero;
            };
            source.AddHook(state.SourceHook);
        }

        private static void ScheduleUpdate(Window window, State state, DispatcherPriority priority)
        {
            if (state.Closed || state.UpdateScheduled) return;
            state.UpdateScheduled = true;
            window.Dispatcher.BeginInvoke(priority, new Action(() =>
            {
                state.UpdateScheduled = false;
                if (!state.Closed) UpdateWindowShape(window, state);
            }));
        }

        private static void UpdateWindowShape(Window window, State state)
        {
            if (state.Closed) return;
            if (PresentationSource.FromVisual(window) is not HwndSource source)
                return;
            if (source.Handle == IntPtr.Zero)
                return;

            IntPtr hwnd = source.Handle;
            if (state.UseNativeRounding && TryApplyNativeRounding(hwnd))
            {
                // 原生 DWM 圆角与 HWND region 互斥；WindowChrome 在部分
                // WM_SIZE 路径会重写窗口区域，因此每次尺寸落定后都清一次。
                SetWindowRgn(hwnd, IntPtr.Zero, true);
                return;
            }

            TrySetCornerPreference(hwnd, DwmcpDoNotRound);

            if (!GetClientRect(hwnd, out NativeRect rect))
                return;
            int clientWidth = rect.Right - rect.Left;
            int clientHeight = rect.Bottom - rect.Top;
            if (clientWidth <= 0 || clientHeight <= 0)
                return;

            Matrix device = source.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            int radiusX = Math.Min(
                Math.Max(1, (int)Math.Round(state.CornerRadiusDip * device.M11)),
                Math.Max(1, clientWidth / 2));
            int radiusY = Math.Min(
                Math.Max(1, (int)Math.Round(state.CornerRadiusDip * device.M22)),
                Math.Max(1, clientHeight / 2));

            IntPtr region = CreateRoundRectRgn(
                0, 0, clientWidth + 1, clientHeight + 1,
                radiusX * 2, radiusY * 2);
            if (region == IntPtr.Zero) return;
            if (SetWindowRgn(hwnd, region, true) == 0)
            {
                DeleteObject(region);
                return;
            }
        }

        private static bool TryApplyNativeRounding(IntPtr hwnd)
        {
            if (!DwmCompositionHelper.IsCompositionEnabled())
                return false;

            return TrySetCornerPreference(hwnd, DwmcpRound);
        }

        private static bool TrySetCornerPreference(IntPtr hwnd, int preference)
        {
            try
            {
                return DwmSetWindowAttribute(
                    hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int)) == 0;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        private static void Detach(Window window, State state)
        {
            if (state.Source != null && state.SourceHook != null)
            {
                state.Source.RemoveHook(state.SourceHook);
                state.SourceHook = null;
            }
            state.Source = null;

            if (state.SourceInitializedHandler != null)
                window.SourceInitialized -= state.SourceInitializedHandler;
            if (state.LoadedHandler != null)
                window.Loaded -= state.LoadedHandler;
            if (state.WindowSizeChangedHandler != null)
                window.SizeChanged -= state.WindowSizeChangedHandler;
            if (state.ClosedHandler != null)
                window.Closed -= state.ClosedHandler;

            state.SourceInitializedHandler = null;
            state.LoadedHandler = null;
            state.WindowSizeChangedHandler = null;
            state.ClosedHandler = null;
        }
    }
}
