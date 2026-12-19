using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using Ink_Canvas.Helpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WpfCanvas = System.Windows.Controls.Canvas;

namespace Ink_Canvas.Windows
{
    internal readonly struct ClickThroughShadowSpec
    {
        internal ClickThroughShadowSpec(
            Geometry geometry,
            Color color,
            double blurRadius,
            double shadowDepth,
            double direction,
            double shadowOpacity,
            double elementOpacity)
        {
            Geometry = geometry;
            Color = color;
            BlurRadius = blurRadius;
            ShadowDepth = shadowDepth;
            Direction = direction;
            ShadowOpacity = shadowOpacity;
            ElementOpacity = elementOpacity;
        }

        internal Geometry Geometry { get; }
        internal Color Color { get; }
        internal double BlurRadius { get; }
        internal double ShadowDepth { get; }
        internal double Direction { get; }
        internal double ShadowOpacity { get; }
        internal double ElementOpacity { get; }
    }

    /// <summary>
    /// 独立承载投影的点击穿透窗口。
    /// </summary>
    /// <remarks>
    /// WPF 的 IsHitTestVisible 只作用于窗口内部可视树，无法把 DropShadowEffect 的半透明像素
    /// 从 Win32 顶层窗口命中里剔除；即使下方是本进程窗口，点击也会先落到承载阴影的 HWND。
    /// 因此阴影必须拆到独立窗口，并使用 WS_EX_TRANSPARENT + WS_EX_LAYERED 让系统直接跳过它，
    /// 这样同进程主窗口与其他进程窗口都能收到鼠标。
    /// 内容区域通过外部反选遮罩挖空，只保留轮廓外的柔和阴影，不遮挡、也不染黑半透明主体。
    /// </remarks>
    internal sealed class ClickThroughShadowWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WmStyleChanging = 0x007C;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;
        private const uint LwaAlpha = 0x00000002;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetLayeredWindowAttributes(
            IntPtr hwnd, uint colorKey, byte alpha, uint flags);

        private readonly bool _useWindowChromeRendering;
        private readonly WpfCanvas _shadowCanvas;
        private IntPtr _hwnd;
        private bool _hasGeometry;
        private Geometry _sourceGeometry;
        private int _layerCount;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public WinPoint Reserved;
            public WinPoint MaxSize;
            public WinPoint MaxPosition;
            public WinPoint MinTrackSize;
            public WinPoint MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StyleStruct
        {
            public int StyleOld;
            public int StyleNew;
        }

        internal ClickThroughShadowWindow(Window owner = null, bool forceLayeredFallback = false)
        {
            if (owner != null)
                Owner = owner;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Left = -10000;
            Top = -10000;

            _useWindowChromeRendering = !forceLayeredFallback
                && DwmCompositionHelper.IsCompositionEnabled();
            if (_useWindowChromeRendering)
            {
                ConfigureWindowChromeRendering();
            }
            else
            {
                AllowsTransparency = true;
                Background = Brushes.Transparent;
            }

            _shadowCanvas = new WpfCanvas
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            Content = _shadowCanvas;

            SourceInitialized += OnSourceInitialized;
        }

        internal bool IsUsingWindowChromeRendering => _useWindowChromeRendering;

        internal IntPtr ShadowHandle => _hwnd;

        internal UIElement ShadowVisual => _shadowCanvas;

        internal Geometry ShadowGeometry => _sourceGeometry;

        internal Size ShadowCanvasSizeDip =>
            new Size(_shadowCanvas.Width, _shadowCanvas.Height);

        internal int LayerCount => _layerCount;

        internal bool IsShadowActive =>
            IsVisible && _hasGeometry && _layerCount > 0;

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;

            // 先挂 Hook，再改扩展样式；自身 SetWindowLong 触发的 WM_STYLECHANGING
            // 也能立刻把 HwndTarget 清掉的 WS_EX_LAYERED 补回来。
            if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
                source.AddHook(ShadowWindowProc);

            var hwnd = new HWND(_hwnd);
            int exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(
                hwnd,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow);
            PInvoke.SetWindowPos(
                hwnd,
                new HWND(IntPtr.Zero),
                0,
                0,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOZORDER
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER
                | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);

            if (_useWindowChromeRendering)
            {
                // WindowChrome 路径没有走 WPF 的 UpdateLayeredWindow；补回 WS_EX_LAYERED 后
                // 必须设置一次分层属性，窗口才会被合成显示。
                SetLayeredWindowAttributes(_hwnd, 0, 255, LwaAlpha);
            }
        }

        private IntPtr ShadowWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmStyleChanging && (int)wParam == GwlExStyle)
            {
                // HwndTarget 在 AllowsTransparency=false 时会主动清掉 WS_EX_LAYERED；
                // 在 WPF 处理之后补回。WS_EX_TRANSPARENT 负责点击穿透；
                // WS_EX_TRANSPARENT / WS_EX_TOOLWINDOW 也避免下层窗口的遮挡跟踪
                // 把透明阴影当作不透明窗口而停止渲染。
                var style = Marshal.PtrToStructure<StyleStruct>(lParam);
                style.StyleNew |= WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow;
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            const int WmGetMinMaxInfo = 0x0024;
            if (msg != WmGetMinMaxInfo) return IntPtr.Zero;

            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            info.MaxSize.X = 30000;
            info.MaxSize.Y = 30000;
            info.MaxTrackSize.X = 30000;
            info.MaxTrackSize.Y = 30000;
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
            return IntPtr.Zero;
        }

        private void ConfigureWindowChromeRendering()
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(0)
            });

            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));

            var decorator = new FrameworkElementFactory(typeof(AdornerDecorator));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(UIElement.ClipToBoundsProperty, false);
            decorator.AppendChild(presenter);
            root.AppendChild(decorator);

            Template = new ControlTemplate
            {
                TargetType = typeof(Window),
                VisualTree = root
            };
            Background = Brushes.Transparent;
        }

        internal void UpdateShadow(
            IReadOnlyList<Geometry> silhouettes,
            double widthDip,
            double heightDip,
            double blurRadius)
        {
            var specs = new List<ClickThroughShadowSpec>();
            if (silhouettes != null)
            {
                foreach (Geometry silhouette in silhouettes)
                {
                    if (silhouette == null || silhouette.IsEmpty()) continue;
                    specs.Add(new ClickThroughShadowSpec(
                        silhouette,
                        Colors.Black,
                        blurRadius,
                        shadowDepth: 0,
                        direction: 315,
                        shadowOpacity: 0.6,
                        elementOpacity: 1));
                }
            }
            UpdateShadows(specs, widthDip, heightDip);
        }

        internal void UpdateShadows(
            IReadOnlyList<ClickThroughShadowSpec> specs,
            double widthDip,
            double heightDip)
        {
            widthDip = Math.Max(1, widthDip);
            heightDip = Math.Max(1, heightDip);
            _shadowCanvas.Width = widthDip;
            _shadowCanvas.Height = heightDip;
            ClearLayers();

            if (specs == null || specs.Count == 0)
                return;

            var windowRect = new Rect(0, 0, widthDip, heightDip);
            var combinedSource = new GeometryGroup { FillRule = FillRule.Nonzero };

            foreach (ClickThroughShadowSpec spec in specs)
            {
                Geometry geometry = spec.Geometry;
                if (geometry == null || geometry.IsEmpty()) continue;

                Rect sourceBounds = geometry.Bounds;
                if (sourceBounds.IsEmpty
                    || !double.IsFinite(sourceBounds.X) || !double.IsFinite(sourceBounds.Y)
                    || !double.IsFinite(sourceBounds.Width) || !double.IsFinite(sourceBounds.Height)
                    || sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
                    continue;

                double blur = double.IsFinite(spec.BlurRadius)
                    ? Math.Max(0, spec.BlurRadius)
                    : 0;
                double depth = double.IsFinite(spec.ShadowDepth)
                    ? Math.Max(0, spec.ShadowDepth)
                    : 0;
                double direction = double.IsFinite(spec.Direction) ? spec.Direction : 315;
                double shadowOpacity = double.IsFinite(spec.ShadowOpacity)
                    ? Math.Clamp(spec.ShadowOpacity, 0, 1)
                    : 1;
                double elementOpacity = double.IsFinite(spec.ElementOpacity)
                    ? Math.Clamp(spec.ElementOpacity, 0, 1)
                    : 1;
                if (elementOpacity <= 0.001) continue;

                // 每层只保留目标附近的紧凑画布，避免整屏遮罩按层数重复分配离屏表面。
                double padding = blur * 2 + depth + 8;
                Rect layerRect = Rect.Inflate(sourceBounds, padding, padding);
                layerRect.Intersect(windowRect);
                if (layerRect.IsEmpty || layerRect.Width <= 0.01 || layerRect.Height <= 0.01)
                    continue;

                var translate = new TranslateTransform(-layerRect.X, -layerRect.Y);
                var localSource = new GeometryGroup
                {
                    FillRule = FillRule.Nonzero,
                    Transform = translate
                };
                localSource.Children.Add(geometry);
                if (localSource.CanFreeze) localSource.Freeze();

                Geometry outsideGeometry = new RectangleGeometry(
                    new Rect(-1, -1, layerRect.Width + 2, layerRect.Height + 2));
                outsideGeometry = new CombinedGeometry(
                    GeometryCombineMode.Exclude, outsideGeometry, localSource);
                if (outsideGeometry.CanFreeze) outsideGeometry.Freeze();

                var effect = new DropShadowEffect
                {
                    Color = spec.Color,
                    BlurRadius = blur,
                    ShadowDepth = depth,
                    Direction = direction,
                    Opacity = shadowOpacity
                };
                if (effect.CanFreeze) effect.Freeze();

                var path = new Path
                {
                    Fill = Brushes.Black,
                    Data = localSource,
                    Effect = effect,
                    IsHitTestVisible = false
                };

                var maskDrawing = new GeometryDrawing(Brushes.White, null, outsideGeometry);
                if (maskDrawing.CanFreeze) maskDrawing.Freeze();
                var maskBrush = new DrawingBrush(maskDrawing)
                {
                    Stretch = Stretch.Fill,
                    TileMode = TileMode.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                    Viewbox = new Rect(0, 0, layerRect.Width, layerRect.Height),
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(0, 0, layerRect.Width, layerRect.Height),
                    ViewportUnits = BrushMappingMode.Absolute
                };
                if (maskBrush.CanFreeze) maskBrush.Freeze();

                var layer = new WpfCanvas
                {
                    Width = layerRect.Width,
                    Height = layerRect.Height,
                    Opacity = elementOpacity,
                    OpacityMask = maskBrush,
                    IsHitTestVisible = false
                };
                WpfCanvas.SetLeft(layer, layerRect.X);
                WpfCanvas.SetTop(layer, layerRect.Y);
                layer.Children.Add(path);

                _shadowCanvas.Children.Add(layer);
                _layerCount++;
                combinedSource.Children.Add(geometry);
            }

            if (_layerCount == 0)
                return;

            if (combinedSource.CanFreeze) combinedSource.Freeze();
            _sourceGeometry = combinedSource;
            _hasGeometry = true;
        }

        internal void ClearShadow()
        {
            ClearLayers();
        }

        private void ClearLayers()
        {
            _hasGeometry = false;
            _sourceGeometry = null;
            _layerCount = 0;
            _shadowCanvas.Children.Clear();
        }

        internal void SetBoundsPx(int x, int y, int width, int height)
        {
            if (_hwnd == IntPtr.Zero) return;
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            PInvoke.SetWindowPos(
                new HWND(_hwnd),
                new HWND(IntPtr.Zero),
                x,
                y,
                width,
                height,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
        }

        internal void PlaceBelow(IntPtr aboveHandle, bool topmost)
        {
            if (_hwnd == IntPtr.Zero || aboveHandle == IntPtr.Zero) return;
            if (Topmost != topmost) Topmost = topmost;
            PInvoke.SetWindowPos(
                new HWND(_hwnd),
                new HWND(aboveHandle),
                0,
                0,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
        }

        internal void ShowShadow()
        {
            if (!IsVisible) Show();
        }

        internal void HideShadow()
        {
            if (IsVisible) Hide();
        }
    }
}
