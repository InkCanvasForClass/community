using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Ink_Canvas.Ink.Composition
{
    /// <summary>
    /// Lower full-screen Win32 composition window. It owns no WPF visual tree and follows
    /// the WPF overlay client rectangle. Windows 8+ 可走 DComp，Windows 7 则由同一个
    /// Win32 窗口承载 D3D11 HWND swap chain；两种模式都不把干墨画在主 WPF 窗口里。
    /// </summary>
    internal sealed class NativeCompositionWindow : IDisposable
    {
        internal const string WindowClassName = "InkCanvasForClass.NativeCompositionWindow.v1";
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsClipSiblings = 0x04000000;
        private const int WsClipChildren = 0x02000000;
        private const int WsVisible = 0x10000000;

        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoRedirectionBitmap = 0x00200000;
        private const int WsExNoActivate = 0x08000000;

        private const int GwlExStyle = -20;
        private const int WmEraseBkgnd = 0x0014;
        private const int WmPaint = 0x000F;
        private const int WmNcHitTest = 0x0084;
        private const int WmMouseActivate = 0x0021;
        private const int WmWindowPosChanging = 0x0046;
        private const int HtClient = 1;
        private const int HtTransparent = -1;
        private const int MaNoActivate = 3;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint SwpFrameChanged = 0x0020;
        private static readonly object ClassSync = new object();
        private static bool _classRegistered;
        private static WndProcDelegate _classWndProc;
        private static readonly Dictionary<IntPtr, NativeCompositionWindow> Instances =
            new Dictionary<IntPtr, NativeCompositionWindow>();

        private readonly IntPtr _hwnd;
        private readonly int _baseExStyle;
        private readonly bool _useDirectComposition;
        private IntPtr _ownerHwnd;
        private Func<int, int, bool> _canvasHitTest;
        private bool _canvasHitTestEnabled;
        private bool _captureWholeClient;
        private bool _visible;
        private bool _disposed;

        internal IntPtr Handle => _hwnd;
        internal bool IsValid => !_disposed && _hwnd != IntPtr.Zero && IsWindow(_hwnd);

        internal static bool IsSupported =>
            Environment.OSVersion.Version >= new Version(6, 1)
            && GpuInkD3D11Engine.PreferNativeHwndPresentation;

        private NativeCompositionWindow(
            IntPtr hwnd,
            int baseExStyle,
            bool useDirectComposition)
        {
            _hwnd = hwnd;
            _baseExStyle = baseExStyle;
            _useDirectComposition = useDirectComposition;
        }

        internal static NativeCompositionWindow TryCreate()
        {
            if (!IsSupported)
                return null;

            EnsureWindowClassRegistered();
            bool useDirectComposition =
                Environment.OSVersion.Version >= new Version(6, 2)
                && GpuInkD3D11Engine.PreferDirectCompositionPresent;
            int exStyle = WsExNoActivate | WsExToolWindow;
            if (useDirectComposition)
                exStyle |= WsExNoRedirectionBitmap;
            IntPtr hwnd = CreateWindowEx(
                exStyle,
                WindowClassName,
                "InkCanvas Native Composition",
                WsPopup | WsClipSiblings | WsClipChildren,
                -32000,
                -32000,
                1,
                1,
                IntPtr.Zero,
                IntPtr.Zero,
                GetModuleHandle(null),
                IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var instance = new NativeCompositionWindow(
                hwnd,
                exStyle,
                useDirectComposition);
            Instances[hwnd] = instance;
            return instance;
        }

        internal static bool TryDescribePresentation(
            IntPtr hwnd,
            out string presentationType)
        {
            presentationType = null;
            if (hwnd == IntPtr.Zero || !Instances.TryGetValue(hwnd, out var instance))
                return false;
            presentationType = instance._useDirectComposition
                ? "原生 DComp"
                : "原生 D3D11 HWND";
            return true;
        }

        internal void SetCanvasHitTest(Func<int, int, bool> hitTest, bool enabled)
        {
            if (_disposed) return;
            _canvasHitTest = hitTest;
            _canvasHitTestEnabled = enabled && hitTest != null;
            ApplyHitThroughStyle();
        }

        /// <summary>
        /// WinRT 湿墨由系统 InkPresenter 接收 WM_POINTER。启用后整个原生客户区都进入
        /// WinRT 输入门控，再由门控区分画布与工具栏并转发界面点击，避免主窗口
        /// WS_EX_TRANSPARENT 时触摸工具栏直接落到桌面。
        /// </summary>
        internal void SetCaptureWholeClient(bool enabled)
        {
            if (_disposed) return;
            _captureWholeClient = enabled;
            ApplyHitThroughStyle();
        }

        internal void SyncToOwner(Window owner)
        {
            if (_disposed || !IsValid || owner == null)
                return;

            IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
            if (ownerHwnd == IntPtr.Zero)
                return;
            _ownerHwnd = ownerHwnd;

            if (!owner.IsVisible || owner.WindowState == WindowState.Minimized
                || !GetClientRect(ownerHwnd, out NativeRect client)
                || client.Right <= 0 || client.Bottom <= 0)
            {
                if (_visible)
                {
                    ShowWindow(_hwnd, 0);
                    _visible = false;
                }
                ApplyHitThroughStyle();
                return;
            }

            var origin = new NativePoint();
            if (!ClientToScreen(ownerHwnd, ref origin))
                return;

            int width = client.Right - client.Left;
            int height = client.Bottom - client.Top;

            // hWndInsertAfter=owner 会同时继承主窗的 Topmost 带并把原生层直接插到
            // 主窗下方。不要再先单独抬到 HWND_TOPMOST：那会在两次调用之间把原生
            // 干墨窗短暂放到工具栏上方，合成器可能先呈现一帧白板/展台遮住工具栏。
            SetWindowPos(
                _hwnd,
                ownerHwnd,
                origin.X,
                origin.Y,
                width,
                height,
                SwpNoActivate | SwpShowWindow);
            _visible = true;
            ApplyHitThroughStyle();
        }

        private void ApplyHitThroughStyle()
        {
            if (_disposed || !IsValid) return;
            long exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
            long target = ResolveExStyleForHitTesting(
                _baseExStyle, _captureWholeClient, _canvasHitTestEnabled);
            if (exStyle == target)
                return;
            SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(target));
            SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }

        internal static long ResolveExStyleForHitTesting(
            long baseExStyle,
            bool captureWholeClient,
            bool canvasHitTestEnabled)
        {
            if (!captureWholeClient && !canvasHitTestEnabled)
            {
                // WS_EX_TRANSPARENT 单独存在时只影响绘制顺序，跨进程命中仍可能落到
                // 这个全屏下层窗；必须同时带 WS_EX_LAYERED，WindowFromPoint 才会跳过它。
                return baseExStyle | WsExTransparent | WsExLayered;
            }
            return baseExStyle & ~(WsExTransparent | WsExLayered);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Instances.Remove(_hwnd);
            if (_hwnd != IntPtr.Zero)
                DestroyWindow(_hwnd);
        }

        private static void EnsureWindowClassRegistered()
        {
            lock (ClassSync)
            {
                if (_classRegistered) return;
                _classWndProc = StaticWndProc;
                var wndClass = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_classWndProc),
                    hInstance = GetModuleHandle(null),
                    hbrBackground = IntPtr.Zero,
                    lpszClassName = WindowClassName
                };
                ushort atom = RegisterClassEx(ref wndClass);
                if (atom == 0)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 1410)
                        throw new Win32Exception(error);
                }
                _classRegistered = true;
            }
        }

        private static IntPtr StaticWndProc(
            IntPtr hwnd,
            uint message,
            IntPtr wParam,
            IntPtr lParam)
        {
            Instances.TryGetValue(hwnd, out NativeCompositionWindow instance);
            if (message == WmNcHitTest)
            {
                if (instance?._captureWholeClient == true)
                    return new IntPtr(HtClient);
                if (instance?._canvasHitTestEnabled == true)
                {
                    int x = (short)((long)lParam & 0xffff);
                    int y = (short)(((long)lParam >> 16) & 0xffff);
                    try
                    {
                        if (instance._canvasHitTest(x, y))
                            return new IntPtr(HtClient);
                    }
                    catch
                    {
                    }
                }
                return new IntPtr(HtTransparent);
            }
            if (message == WmWindowPosChanging
                && instance?._ownerHwnd is IntPtr ownerHwnd
                && ownerHwnd != IntPtr.Zero
                && lParam != IntPtr.Zero)
            {
                var windowPos = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((windowPos.flags & SwpNoZOrder) == 0)
                {
                    // 点击/落笔时 USER32 会尝试把被命中的 TOPMOST 原生窗抬到最前；
                    // 这里在套用位置前把插入目标固定为主窗，保证原生干墨窗永远只位于
                    // 主窗下方，不会反手盖住主窗里的白板/展台工具栏。
                    windowPos.hwndInsertAfter = ownerHwnd;
                    Marshal.StructureToPtr(windowPos, lParam, false);
                    return IntPtr.Zero;
                }
            }
            if (message == WmMouseActivate)
                return new IntPtr(MaNoActivate);
            if (message == WmEraseBkgnd)
                return new IntPtr(1);
            if (message == WmPaint)
            {
                ValidateRect(hwnd, IntPtr.Zero);
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        private delegate IntPtr WndProcDelegate(
            IntPtr hwnd,
            uint message,
            IntPtr wParam,
            IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPos
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WndClassEx
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassEx(ref WndClassEx lpwcx);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(
            int dwExStyle,
            string lpClassName,
            string lpWindowName,
            int dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(
            IntPtr hwnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hwnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
