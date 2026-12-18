using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WpfCanvas = System.Windows.Controls.Canvas;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 独立承载投影的点击穿透窗口。
    /// </summary>
    /// <remarks>
    /// WPF 的 IsHitTestVisible 只作用于窗口内部可视树，无法把 DropShadowEffect 的半透明像素
    /// 从 Win32 顶层窗口命中里剔除；即使下方是本进程窗口，点击也会先落到承载阴影的 HWND。
    /// 因此阴影必须拆到独立窗口，并使用 WS_EX_TRANSPARENT + WS_EX_LAYERED 让系统直接跳过它，
    /// 这样同进程主窗口与其他进程窗口都能收到鼠标。
    /// 内容区域通过外部反选遮罩挖空，只保留轮廓外的柔和阴影，不遮挡、也不染黑半透明工具栏本体。
    /// </remarks>
    internal sealed class ClickThroughShadowWindow : Window
    {
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;

        private readonly WpfCanvas _shadowCanvas;
        private readonly WpfCanvas _maskedCanvas;
        private readonly Path _shadowSource;
        private readonly DropShadowEffect _shadowEffect;
        private IntPtr _hwnd;
        private bool _hasGeometry;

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

        internal ClickThroughShadowWindow(Window owner)
        {
            Owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Left = -10000;
            Top = -10000;

            _shadowEffect = new DropShadowEffect
            {
                Color = Colors.Black,
                ShadowDepth = 0,
                BlurRadius = 16,
                Opacity = 0.6
            };
            _shadowSource = new Path
            {
                Fill = Brushes.Black,
                Effect = _shadowEffect,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _maskedCanvas = new WpfCanvas { IsHitTestVisible = false };
            _maskedCanvas.Children.Add(_shadowSource);
            _shadowCanvas = new WpfCanvas { IsHitTestVisible = false };
            _shadowCanvas.Children.Add(_maskedCanvas);
            Content = _shadowCanvas;

            SourceInitialized += OnSourceInitialized;
        }

        internal IntPtr ShadowHandle => _hwnd;

        internal UIElement ShadowVisual => _shadowCanvas;

        internal Geometry ShadowGeometry => _shadowSource.Data;

        internal Size ShadowCanvasSizeDip =>
            new Size(_shadowCanvas.Width, _shadowCanvas.Height);

        internal bool IsShadowActive =>
            IsVisible && _hasGeometry && _shadowSource.Visibility == Visibility.Visible;

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;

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

            if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
                source.AddHook(ShadowWindowProc);
        }

        private IntPtr ShadowWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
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

        internal void UpdateShadow(
            IReadOnlyList<Geometry> silhouettes,
            double widthDip,
            double heightDip,
            double blurRadius)
        {
            widthDip = Math.Max(1, widthDip);
            heightDip = Math.Max(1, heightDip);
            _shadowCanvas.Width = widthDip;
            _shadowCanvas.Height = heightDip;
            _maskedCanvas.Width = widthDip;
            _maskedCanvas.Height = heightDip;

            if (silhouettes == null || silhouettes.Count == 0)
            {
                ClearShadow();
                return;
            }

            var sourceGeometry = new GeometryGroup { FillRule = FillRule.Nonzero };
            Geometry outsideGeometry = new RectangleGeometry(
                new Rect(-1, -1, widthDip + 2, heightDip + 2));
            foreach (Geometry silhouette in silhouettes)
            {
                if (silhouette == null || silhouette.IsEmpty()) continue;
                sourceGeometry.Children.Add(silhouette);
                outsideGeometry = new CombinedGeometry(
                    GeometryCombineMode.Exclude, outsideGeometry, silhouette);
            }

            if (sourceGeometry.Children.Count == 0)
            {
                ClearShadow();
                return;
            }

            if (sourceGeometry.CanFreeze) sourceGeometry.Freeze();
            if (outsideGeometry.CanFreeze) outsideGeometry.Freeze();

            _shadowSource.Data = sourceGeometry;
            var maskDrawing = new GeometryDrawing(Brushes.White, null, outsideGeometry);
            if (maskDrawing.CanFreeze) maskDrawing.Freeze();
            var maskBrush = new DrawingBrush(maskDrawing)
            {
                Stretch = Stretch.Fill,
                TileMode = TileMode.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                Viewbox = new Rect(0, 0, widthDip, heightDip),
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, widthDip, heightDip),
                ViewportUnits = BrushMappingMode.Absolute
            };
            if (maskBrush.CanFreeze) maskBrush.Freeze();
            _maskedCanvas.OpacityMask = maskBrush;
            _shadowEffect.BlurRadius = Math.Max(0, blurRadius);
            _shadowSource.Visibility = Visibility.Visible;
            _hasGeometry = true;
        }

        internal void ClearShadow()
        {
            _hasGeometry = false;
            _shadowSource.Visibility = Visibility.Collapsed;
            _shadowSource.Data = null;
            _maskedCanvas.OpacityMask = null;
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
