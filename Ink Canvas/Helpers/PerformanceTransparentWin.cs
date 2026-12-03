using Ink_Canvas.Windows.SettingsViews.Helpers;
using iNKORE.UI.WPF.Modern.Controls;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Main-window base that can use WindowChrome for DWM-backed transparent rendering.
    /// </summary>
    public partial class PerformanceTransparentWin : Window
    {
        private readonly bool _useWindowChromeRendering;
        private readonly bool _dwmEnabled;

        private IntPtr _hwnd;
        private bool _transparentHitThrough;

        public bool IsUsingWindowChromeRendering => _useWindowChromeRendering && _dwmEnabled;

        public string TransparentHitTestState
            => $"chrome={IsUsingWindowChromeRendering} hwnd={_hwnd != IntPtr.Zero} passThrough={_transparentHitThrough}";

        public PerformanceTransparentWin() : this(preferChromeRendering: true)
        {
        }

        /// <param name="preferChromeRendering">
        /// 是否允许走 WindowChrome 硬件合成。工具栏这类"整屏透明覆盖层"必须保持
        /// AllowsTransparency 分层窗口：分层窗口的 alpha=0 像素由系统做逐像素命中，
        /// 空白处的点击才能穿透到别的进程；普通窗口只能靠 WS_EX_TRANSPARENT 整窗穿透，
        /// 而工具栏需要保留自己按钮的可点击性，不能整窗穿透。
        /// </param>
        protected PerformanceTransparentWin(bool preferChromeRendering)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

            // DWM 合成可用时默认走 WindowChrome 玻璃窗口（硬件合成，墨迹帧率约翻倍）。
            // 透明窗口的"逐像素命中"在普通窗口上不存在，跨进程穿透改由
            // SetTransparentHitThrough() 动态加 WS_EX_TRANSPARENT 实现，见 ApplyHitThroughExStyle。
            _dwmEnabled = DwmCompositionHelper.IsCompositionEnabled();
            _useWindowChromeRendering = preferChromeRendering
                && (_dwmEnabled || SettingsManager.ReadEnableWindowChromeRendering());

            if (IsUsingWindowChromeRendering)
            {
                ConfigureWindowChromeRendering();
            }
            else
            {
                AllowsTransparency = true;
                Background = Brushes.Transparent;
            }

            try
            {
                LogHelper.WriteLogToFile(
                    $"[诊断] 窗口渲染 chrome={IsUsingWindowChromeRendering} dwm={_dwmEnabled}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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
            SourceInitialized += PerformanceTransparentWin_SourceInitialized;
        }

        private void PerformanceTransparentWin_SourceInitialized(object sender, EventArgs e)
        {
            if (!IsUsingWindowChromeRendering) return;

            _hwnd = new WindowInteropHelper(this).Handle;
            // 穿透状态可能在 SourceInitialized 之前就被设置过，句柄出来后再落一次样式。
            ApplyHitThroughExStyle();
            try
            {
                long exStyleNow = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
                LogHelper.WriteLogToFile(
                    $"[诊断] 渲染 Tier={RenderCapability.Tier >> 16} "
                    + $"RenderMode={RenderOptions.ProcessRenderMode} "
                    + $"hwnd=0x{_hwnd.ToInt64():X} layered={((exStyleNow & WsExLayered) != 0)} "
                    + $"passThrough={_transparentHitThrough}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
            {
                source.AddHook(WindowChromeStyleHook);
            }
        }

        private IntPtr WindowChromeStyleHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmStyleChanging && (int)wParam == GwlExStyle)
            {
                // WPF 的 HwndTarget 会在未设置 AllowsTransparency=true 时主动剥掉
                // WS_EX_LAYERED。而 WS_EX_TRANSPARENT 必须和 WS_EX_LAYERED 同时存在
                // 才能让点击/触摸穿透到其它进程（否则样式在、命中测试仍归本窗口）。
                // 我们的 Hook 注册在 WPF 内部处理之后，这里再写回一次即可覆盖它的结果。
                var style = Marshal.PtrToStructure<StyleStruct>(lParam);
                style.StyleNew |= (int)WsExLayered;
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == (int)WindowMessage.NcHitTest && _transparentHitThrough
                && ContentDialog.GetOpenDialog(this) == null)
            {
                var point = PointFromScreen(GetPointFromLParam(lParam));
                if (!ShouldHandleWindowChromeHitTest(point))
                {
                    handled = true;
                    return new IntPtr(HtTransparent);
                }
            }

            return IntPtr.Zero;
        }

        public void SetTransparentHitThrough()
        {
            if (!IsUsingWindowChromeRendering) return;
            _transparentHitThrough = true;
            ApplyHitThroughExStyle();
        }

        public void SetTransparentNotHitThrough()
        {
            if (!IsUsingWindowChromeRendering) return;
            _transparentHitThrough = false;
            ApplyHitThroughExStyle();
        }

        /// <summary>
        /// 给窗口加/去 WS_EX_TRANSPARENT。这是唯一能让点击/触摸穿透到**其它进程**
        /// 窗口的办法（HTTRANSPARENT 只对同线程窗口有效）。
        /// </summary>
        private void ApplyHitThroughExStyle()
        {
            if (!IsUsingWindowChromeRendering || _hwnd == IntPtr.Zero) return;

            try
            {
                long exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
                long target = _transparentHitThrough
                    ? exStyle | WsExTransparent
                    : exStyle & ~WsExTransparent;
                // WS_EX_TRANSPARENT 只有和 WS_EX_LAYERED 同时存在才真正跨进程穿透；
                // WPF 会剥掉 LAYERED，这里补上，WindowChromeStyleHook 也会持续兜底。
                target |= WsExLayered;
                if (target == exStyle) return;

                SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(target));
                // 改扩展样式后必须重新触发一次非客户区重算，系统才会刷新命中测试缓存。
                SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

                LogHelper.WriteLogToFile(
                    $"[诊断] 穿透样式 passThrough={_transparentHitThrough} "
                    + $"ex=0x{exStyle:X}->0x{target:X}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        protected virtual bool ShouldHandleWindowChromeHitTest(Point windowPoint)
        {
            return InputHitTest(windowPoint) != null;
        }

        private const int GwlExStyle = -20;
        private const long WsExLayered = 0x00080000L;
        private const long WsExTransparent = 0x00000020L;
        private const int HtTransparent = -1;
        private const int WmStyleChanging = 0x007C;

        [StructLayout(LayoutKind.Sequential)]
        private struct StyleStruct
        {
            public int StyleOld;
            public int StyleNew;
        }

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private enum WindowMessage
        {
            NcHitTest = 0x0084
        }

        private static Point GetPointFromLParam(IntPtr lParam)
        {
            var value = lParam.ToInt64();
            var x = unchecked((short)(value & 0xffff));
            var y = unchecked((short)((value >> 16) & 0xffff));
            return new Point(x, y);
        }

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        {
            return new IntPtr(PInvoke.GetWindowLong(new HWND(hWnd), (WINDOW_LONG_PTR_INDEX)nIndex));
        }

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        {
            return new IntPtr(PInvoke.SetWindowLong(new HWND(hWnd), (WINDOW_LONG_PTR_INDEX)nIndex, dwNewLong.ToInt32()));
        }

        //[DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
        //private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        //[DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
        //private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        //[DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        //private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        //[DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        //private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    }
}
