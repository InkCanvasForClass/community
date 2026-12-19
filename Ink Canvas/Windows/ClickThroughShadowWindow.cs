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

    internal readonly struct ClickThroughShadowRoundedRect
    {
        internal ClickThroughShadowRoundedRect(Rect bounds, double radiusX, double radiusY)
        {
            Bounds = bounds;
            RadiusX = radiusX;
            RadiusY = radiusY;
        }

        internal Rect Bounds { get; }
        internal double RadiusX { get; }
        internal double RadiusY { get; }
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
        private readonly ShadowVisualHost _shadowRoot;
        private readonly ContainerVisual _roundedContainer = new();
        private readonly DrawingVisual _roundedShadowVisual = new();
        private readonly GeometryGroup _roundedSourceGeometry = new() { FillRule = FillRule.Nonzero };
        private readonly GeometryGroup _roundedRenderGeometry = new() { FillRule = FillRule.Nonzero };
        private readonly List<RectangleGeometry> _roundedBoundsGeometries = new();
        private readonly List<RectangleGeometry> _roundedRenderGeometries = new();
        private IntPtr _hwnd;
        private bool _hasGeometry;
        private Geometry _sourceGeometry;
        private int _layerCount;
        private bool _roundedShadowCacheActive;
        private double _roundedShadowCacheBlurRadius = double.NaN;
        private int _roundedShadowProfileGeneration;
        private DropShadowEffect _roundedShadowEffect;
        private RectangleGeometry _roundedOutsideRect;
        private DrawingBrush _roundedMaskBrush;
        private Size _shadowCanvasSizeDip;
        private bool _hasBounds;
        private int _boundsX;
        private int _boundsY;
        private int _boundsWidth;
        private int _boundsHeight;

        private sealed class ShadowVisualHost : FrameworkElement
        {
            private readonly VisualCollection _visuals;
            private readonly WpfCanvas _layerCanvas;

            internal ShadowVisualHost(WpfCanvas layerCanvas, ContainerVisual roundedContainer)
            {
                _layerCanvas = layerCanvas;
                _visuals = new VisualCollection(this)
                {
                    layerCanvas,
                    roundedContainer
                };
                AddLogicalChild(layerCanvas);
                IsHitTestVisible = false;
            }

            protected override int VisualChildrenCount => _visuals.Count;

            protected override Visual GetVisualChild(int index) => _visuals[index];

            protected override Size MeasureOverride(Size availableSize)
            {
                _layerCanvas.Measure(availableSize);
                return new Size(
                    double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
                    double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                _layerCanvas.Arrange(new Rect(finalSize));
                return finalSize;
            }
        }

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
            _roundedContainer.Children.Add(_roundedShadowVisual);
            _shadowRoot = new ShadowVisualHost(_shadowCanvas, _roundedContainer);
            Content = _shadowRoot;

            SourceInitialized += OnSourceInitialized;
        }

        internal bool IsUsingWindowChromeRendering => _useWindowChromeRendering;

        internal IntPtr ShadowHandle => _hwnd;

        internal UIElement ShadowVisual => _shadowRoot;

        internal Geometry ShadowGeometry => _sourceGeometry;

        internal Size ShadowCanvasSizeDip => _shadowCanvasSizeDip;

        internal int LayerCount => _layerCount;

        internal int RoundedShadowProfileGeneration => _roundedShadowProfileGeneration;

        internal Visual RoundedShadowEffectOwner => _roundedShadowVisual;

        internal object RoundedShadowEffect => _roundedShadowEffect;

        internal bool HasPendingLayout =>
            !_shadowRoot.IsMeasureValid || !_shadowRoot.IsArrangeValid;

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

        /// <summary>
        /// 圆角矩形轮廓的增量更新路径。整条轮廓合并到单个 DrawingVisual，
        /// 复用 DropShadowEffect 与反选遮罩；重绘不经过 WPF 布局系统，
        /// 适合工具栏跨度动画的逐帧跟随。
        /// </summary>
        internal void UpdateRoundedRectShadow(
            IReadOnlyList<ClickThroughShadowRoundedRect> silhouettes,
            double widthDip,
            double heightDip,
            double blurRadius)
        {
            widthDip = Math.Max(1, widthDip);
            heightDip = Math.Max(1, heightDip);
            blurRadius = double.IsFinite(blurRadius) ? Math.Max(0, blurRadius) : 0;

            if (!_roundedShadowCacheActive
                || Math.Abs(_roundedShadowCacheBlurRadius - blurRadius) > 0.001)
            {
                ClearLayers();
                InitializeRoundedShadowProfile(blurRadius);
            }
            _shadowCanvasSizeDip = new Size(widthDip, heightDip);

            int count = silhouettes?.Count ?? 0;
            var windowRect = new Rect(0, 0, widthDip, heightDip);
            double padding = blurRadius * 2 + 8;
            Rect combinedBounds = Rect.Empty;
            int renderCount = 0;

            for (int i = 0; i < count; i++)
            {
                ClickThroughShadowRoundedRect silhouette = silhouettes[i];
                Rect sourceBounds = silhouette.Bounds;
                if (!IsUsableSilhouette(sourceBounds))
                    continue;

                Rect paddedBounds = Rect.Inflate(sourceBounds, padding, padding);
                if (!paddedBounds.IntersectsWith(windowRect))
                    continue;

                double radiusX = double.IsFinite(silhouette.RadiusX)
                    ? Math.Max(0, silhouette.RadiusX)
                    : 0;
                double radiusY = double.IsFinite(silhouette.RadiusY)
                    ? Math.Max(0, silhouette.RadiusY)
                    : 0;

                EnsureRoundedGeometrySlot(renderCount);
                RectangleGeometry boundsGeometry = _roundedBoundsGeometries[renderCount];
                boundsGeometry.Rect = sourceBounds;
                boundsGeometry.RadiusX = radiusX;
                boundsGeometry.RadiusY = radiusY;

                RectangleGeometry renderGeometry = _roundedRenderGeometries[renderCount];
                renderGeometry.Rect = sourceBounds;
                renderGeometry.RadiusX = radiusX;
                renderGeometry.RadiusY = radiusY;

                combinedBounds.Union(sourceBounds);
                renderCount++;
            }

            for (int i = renderCount; i < _roundedRenderGeometries.Count; i++)
            {
                _roundedRenderGeometries[i].Rect = Rect.Empty;
                _roundedBoundsGeometries[i].Rect = Rect.Empty;
            }

            if (renderCount == 0)
            {
                ClearRoundedRender();
                return;
            }

            Rect layerRect = Rect.Inflate(combinedBounds, padding, padding);
            layerRect.Intersect(windowRect);
            if (layerRect.IsEmpty
                || layerRect.Width <= 0.01 || layerRect.Height <= 0.01)
            {
                ClearRoundedRender();
                return;
            }

            for (int i = 0; i < renderCount; i++)
            {
                RectangleGeometry renderGeometry = _roundedRenderGeometries[i];
                Rect bounds = renderGeometry.Rect;
                renderGeometry.Rect = new Rect(
                    bounds.X - layerRect.X,
                    bounds.Y - layerRect.Y,
                    bounds.Width,
                    bounds.Height);
            }

            _roundedContainer.Offset = new Vector(layerRect.X, layerRect.Y);
            _roundedOutsideRect.Rect = new Rect(-1, -1, layerRect.Width + 2, layerRect.Height + 2);
            _roundedMaskBrush.Viewbox = new Rect(0, 0, layerRect.Width, layerRect.Height);
            _roundedMaskBrush.Viewport = new Rect(0, 0, layerRect.Width, layerRect.Height);
            _roundedContainer.OpacityMask = _roundedMaskBrush;

            using (DrawingContext drawing = _roundedShadowVisual.RenderOpen())
            {
                drawing.DrawGeometry(Brushes.Black, null, _roundedRenderGeometry);
            }

            _layerCount = 1;
            _hasGeometry = true;
            _sourceGeometry = _roundedSourceGeometry;
        }

        private void InitializeRoundedShadowProfile(double blurRadius)
        {
            _roundedShadowCacheActive = true;
            _roundedShadowCacheBlurRadius = blurRadius;
            _roundedShadowProfileGeneration++;

            _roundedShadowEffect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = blurRadius,
                ShadowDepth = 0,
                Direction = 315,
                Opacity = 0.6
            };
            if (_roundedShadowEffect.CanFreeze) _roundedShadowEffect.Freeze();

            _roundedOutsideRect = new RectangleGeometry();
            var outsideGeometry = new CombinedGeometry(
                GeometryCombineMode.Exclude, _roundedOutsideRect, _roundedRenderGeometry);
            var maskDrawing = new GeometryDrawing(Brushes.White, null, outsideGeometry);
            _roundedMaskBrush = new DrawingBrush(maskDrawing)
            {
                Stretch = Stretch.Fill,
                TileMode = TileMode.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                ViewportUnits = BrushMappingMode.Absolute
            };
            _roundedShadowVisual.Effect = _roundedShadowEffect;
        }

        private void EnsureRoundedGeometrySlot(int index)
        {
            while (_roundedBoundsGeometries.Count <= index)
            {
                var boundsGeometry = new RectangleGeometry();
                var renderGeometry = new RectangleGeometry();
                _roundedBoundsGeometries.Add(boundsGeometry);
                _roundedRenderGeometries.Add(renderGeometry);
                _roundedSourceGeometry.Children.Add(boundsGeometry);
                _roundedRenderGeometry.Children.Add(renderGeometry);
            }
        }

        private static bool IsUsableSilhouette(Rect bounds)
            => !bounds.IsEmpty
               && double.IsFinite(bounds.X) && double.IsFinite(bounds.Y)
               && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height)
               && bounds.Width > 0 && bounds.Height > 0;

        private void ClearRoundedRender()
        {
            _roundedContainer.OpacityMask = null;
            _roundedContainer.Offset = default;
            using (DrawingContext drawing = _roundedShadowVisual.RenderOpen())
            {
            }
            for (int i = 0; i < _roundedRenderGeometries.Count; i++)
            {
                _roundedRenderGeometries[i].Rect = Rect.Empty;
                _roundedBoundsGeometries[i].Rect = Rect.Empty;
            }
            _layerCount = 0;
            _hasGeometry = false;
            _sourceGeometry = null;
        }

        internal void UpdateShadows(
            IReadOnlyList<ClickThroughShadowSpec> specs,
            double widthDip,
            double heightDip)
        {
            widthDip = Math.Max(1, widthDip);
            heightDip = Math.Max(1, heightDip);
            ClearLayers();
            _shadowCanvas.Width = widthDip;
            _shadowCanvas.Height = heightDip;
            _shadowCanvasSizeDip = new Size(widthDip, heightDip);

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
            _roundedShadowCacheActive = false;
            _roundedShadowCacheBlurRadius = double.NaN;
            _roundedBoundsGeometries.Clear();
            _roundedRenderGeometries.Clear();
            _roundedSourceGeometry.Children.Clear();
            _roundedRenderGeometry.Children.Clear();
            _roundedContainer.OpacityMask = null;
            _roundedContainer.Offset = default;
            _roundedShadowVisual.Effect = null;
            using (DrawingContext drawing = _roundedShadowVisual.RenderOpen())
            {
            }
            _roundedShadowEffect = null;
            _roundedOutsideRect = null;
            _roundedMaskBrush = null;
            _shadowCanvas.Children.Clear();
            _shadowCanvasSizeDip = default;
        }

        internal void SetBoundsPx(int x, int y, int width, int height)
        {
            if (_hwnd == IntPtr.Zero) return;
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (_hasBounds
                && _boundsX == x && _boundsY == y
                && _boundsWidth == width && _boundsHeight == height)
                return;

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
            _hasBounds = true;
            _boundsX = x;
            _boundsY = y;
            _boundsWidth = width;
            _boundsHeight = height;
        }

        internal void PlaceBelow(IntPtr aboveHandle, bool topmost)
        {
            if (_hwnd == IntPtr.Zero || aboveHandle == IntPtr.Zero) return;
            bool changedTopmost = Topmost != topmost;
            if (changedTopmost) Topmost = topmost;
            if (!changedTopmost
                && PInvoke.GetWindow(new HWND(_hwnd), GET_WINDOW_CMD.GW_HWNDPREV) == aboveHandle)
                return;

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
            if (!IsVisible)
            {
                // Show() may restore WPF's stored Left/Top/Width/Height; force the next
                // bounds sync to issue SetWindowPos again instead of trusting old pixels.
                _hasBounds = false;
                Show();
            }
        }

        internal void HideShadow()
        {
            if (IsVisible) Hide();
        }
    }
}
