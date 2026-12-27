using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Ink_Canvas.Helpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 承载非命中视觉光标（如数位板笔尖圆点 <c>DrawingCursorLayer</c>）的独立点击穿透窗口。
    /// </summary>
    /// <remarks>
    /// 普通 <c>AllowsTransparency</c> 分层窗（如 <see cref="ScreenChromeWindow"/>）只要像素 alpha &gt; 0，
    /// 即使 WPF 控件设了 <c>IsHitTestVisible="False"</c>，跨进程输入服务（如 WISP/wisptis.exe）
    /// 与 Win32 窗口命中仍会把笔尖圆点判成命中该窗口，导致主窗口收到 <c>StylusLeave</c> 并隐藏圆点，
    /// 下一帧 alpha 归零后又回到主窗口，形成「圆点 ↔ 系统指针」高频闪烁。
    /// 本窗口始终钉住 <c>WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c>
    /// 并在 <c>WM_NCHITTEST</c> 返回 <c>HTTRANSPARENT</c>，保证内核/DWM/WISP 与同进程命中完全跳过它。
    /// </remarks>
    internal sealed class ClickThroughCursorWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WmGetMinMaxInfo = 0x0024;
        private const int WmStyleChanging = 0x007C;
        private const int WmNcHitTest = 0x0084;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;
        private const uint LwaAlpha = 0x00000002;
        private static readonly IntPtr HtTransparent = new IntPtr(-1);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetLayeredWindowAttributes(
            IntPtr hwnd, uint colorKey, byte alpha, uint flags);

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

        private readonly MainWindow _owner;
        private readonly bool _useWindowChromeRendering;
        private IntPtr _hwnd;

        internal Grid RootGrid { get; }

        internal ClickThroughCursorWindow(MainWindow owner)
        {
            _owner = owner;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Topmost = true;
            Left = -10000;
            Top = -10000;
            Title = "DrawingCursorOverlay";

            _useWindowChromeRendering = DwmCompositionHelper.IsCompositionEnabled();
            if (_useWindowChromeRendering)
            {
                ConfigureWindowChromeRendering();
            }
            else
            {
                AllowsTransparency = true;
                Background = Brushes.Transparent;
            }

            RootGrid = new Grid
            {
                Background = null,
                IsHitTestVisible = false
            };
            Content = RootGrid;

            SourceInitialized += OnSourceInitialized;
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
            presenter.SetValue(UIElement.ClipToBoundsProperty, true);
            decorator.AppendChild(presenter);
            root.AppendChild(decorator);

            Template = new ControlTemplate
            {
                TargetType = typeof(Window),
                VisualTree = root
            };
            Background = Brushes.Transparent;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;

            if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
                source.AddHook(CursorWindowProc);

            var hwnd = new HWND(_hwnd);
            int exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(
                hwnd,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow);
            PInvoke.SetWindowPos(
                hwnd,
                new HWND(IntPtr.Zero),
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOZORDER
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER
                | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);

            if (_useWindowChromeRendering)
            {
                SetLayeredWindowAttributes(_hwnd, 0, 255, LwaAlpha);
            }
        }

        private IntPtr CursorWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmStyleChanging && (int)wParam == GwlExStyle)
            {
                var style = Marshal.PtrToStructure<StyleStruct>(lParam);
                style.StyleNew |= WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow;
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WmNcHitTest)
            {
                handled = true;
                return HtTransparent;
            }

            if (msg == WmGetMinMaxInfo)
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                info.MaxSize.X = 30000;
                info.MaxSize.Y = 30000;
                info.MaxTrackSize.X = 30000;
                info.MaxTrackSize.Y = 30000;
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            return IntPtr.Zero;
        }

        internal void SyncToOwnerBounds()
        {
            if (!IsLoaded || _owner == null) return;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;

            var ownerRawHandle = new WindowInteropHelper(_owner).Handle;
            if (ownerRawHandle == IntPtr.Zero) return;

            if (!PInvoke.GetWindowRect(new HWND(ownerRawHandle), out var rect)) return;

            PInvoke.SetWindowPos(new HWND(rawHandle), new HWND(IntPtr.Zero),
                rect.left, rect.top,
                Math.Max(1, rect.right - rect.left),
                Math.Max(1, rect.bottom - rect.top),
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
        }

        internal void EnsureAboveOwner()
        {
            if (!IsLoaded || !IsVisible || _owner == null) return;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;

            var ownerRawHandle = new WindowInteropHelper(_owner).Handle;
            if (ownerRawHandle == IntPtr.Zero) return;

            var handle = new HWND(rawHandle);
            var ownerHandle = new HWND(ownerRawHandle);

            if (Topmost != _owner.Topmost)
                Topmost = _owner.Topmost;

            HWND insertAfter;
            if (_owner.Topmost)
            {
                insertAfter = new HWND(NativeWindowHelper.HWND_TOPMOST);
            }
            else
            {
                HWND prev = PInvoke.GetWindow(ownerHandle, GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == handle) return;
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
                {
                    prev = HWND.Null; // HWND_TOP in non-topmost band
                }
                insertAfter = prev;
            }

            PInvoke.SetWindowPos(handle, insertAfter,
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
        }
    }
}
