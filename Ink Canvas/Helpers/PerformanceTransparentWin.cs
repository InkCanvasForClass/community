using Ink_Canvas.Windows.SettingsViews.Helpers;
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
        private bool _nativeInkWholeWindowHitThrough;

        // 光标位置感知的穿透：WS_EX_TRANSPARENT 是整窗生效的，会把侧边栏、翻页按钮
        // 这些可见的半透明内容也一起穿透掉。这里用低级鼠标钩子跟踪光标，光标进入
        // 可交互区域时临时去掉 WS_EX_TRANSPARENT，移出后再恢复，做到"内容可点、
        // 空白和阴影照常穿透"。
        private IntPtr _mouseHook;
        private LowLevelMouseProc _mouseHookProc;
        private bool _cursorOverContent;
        private bool _mouseButtonDown;
        private bool _cursorAwareHitRegionsAvailable = true;
        private long _lastCursorAwareMoveTick;
        private static readonly long CursorAwareMoveIntervalTicks =
            Math.Max(1, System.Diagnostics.Stopwatch.Frequency / 120);

        /// <summary>
        /// 是否启用"光标在可交互内容上时不穿透"的细分命中。
        /// 只有主窗口这种既需要穿透又保留了可点 UI 的窗口才需要打开。
        /// </summary>
        protected virtual bool UseCursorAwareHitThrough => false;

        public bool IsUsingWindowChromeRendering => _useWindowChromeRendering && _dwmEnabled;

        public string TransparentHitTestState
            => $"chrome={IsUsingWindowChromeRendering} hwnd={_hwnd != IntPtr.Zero} "
               + $"passThrough={_transparentHitThrough} hook={_mouseHook != IntPtr.Zero} "
               + $"regions={_cursorAwareHitRegionsAvailable}";

        protected bool IsTransparentHitThrough => _transparentHitThrough;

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
            // 全屏主覆盖窗固定走 WindowChrome 硬件合成；旧设置只保留兼容读取，
            // 不再允许把主窗静默降级成全屏 AllowsTransparency 软件分层窗。
            _useWindowChromeRendering = preferChromeRendering && _dwmEnabled;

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
            // 分层窗（AllowsTransparency）也要能整窗穿透：墨迹是窗口内容里的不透明像素，
            // 光靠 WPF 的逐像素命中会让用户点不穿墨迹，必须同样走 WS_EX_TRANSPARENT。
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

            if (_transparentHitThrough)
            {
                EnsureMouseHook(!UseCursorAwareHitThrough || _cursorAwareHitRegionsAvailable);
                UpdateCursorAwareHitThrough(true);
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
                // WS_EX_TOOLWINDOW 让 Chromium 的原生遮挡跟踪把全屏批注窗口当作
                // 浮层忽略：批注态会去掉 WS_EX_TRANSPARENT，只剩分层位时下层
                // Chromium 窗口会被判定为已遮挡并停止重绘。
                var style = Marshal.PtrToStructure<StyleStruct>(lParam);
                style.StyleNew |= (int)(WsExLayered | WsExToolWindow);
                if (_transparentHitThrough
                    && (_nativeInkWholeWindowHitThrough
                        || !(UseCursorAwareHitThrough && _cursorOverContent)))
                {
                    style.StyleNew |= (int)WsExTransparent;
                }
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            // Dialogs now live in their own HWNDs, so this in-window hit-test path only
            // needs to decide whether the overlay itself is click-through.
            if (msg == (int)WindowMessage.NcHitTest && _transparentHitThrough)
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
            _transparentHitThrough = true;
            if (UseCursorAwareHitThrough && !_nativeInkWholeWindowHitThrough)
            {
                if (_cursorAwareHitRegionsAvailable)
                {
                    EnsureMouseHook(true);
                    UpdateCursorAwareHitThrough(true);
                }
                else
                {
                    _cursorOverContent = false;
                    EnsureMouseHook(false);
                }
            }
            ApplyHitThroughExStyle();
        }

        /// <summary>
        /// WinRT InkPresenter 宿主在原生下层窗时，主 WPF 窗必须整窗让出命中，
        /// 由原生窗统一接收 WM_POINTER 后再按画布/工具栏分类转发；这里临时关闭
        /// 光标感知的局部命中，避免鼠标位于工具栏上时又把整窗变成不可穿透。
        /// </summary>
        public void SetNativeInkWholeWindowHitThrough()
        {
            _nativeInkWholeWindowHitThrough = true;
            _transparentHitThrough = true;
            _cursorOverContent = false;
            EnsureMouseHook(false);
            ApplyHitThroughExStyle();
        }

        /// <summary>
        /// 退出 WinRT 整窗穿透，并恢复原本的光标感知穿透管理。
        /// </summary>
        public void ClearNativeInkWholeWindowHitThrough()
        {
            if (!_nativeInkWholeWindowHitThrough)
                return;
            _nativeInkWholeWindowHitThrough = false;
            if (_transparentHitThrough && UseCursorAwareHitThrough
                && _cursorAwareHitRegionsAvailable)
            {
                EnsureMouseHook(true);
                UpdateCursorAwareHitThrough(true);
            }
            else
            {
                ApplyHitThroughExStyle();
            }
        }

        /// <summary>
        /// 主窗口只有在存在可交互子区域时才需要安装全局 WH_MOUSE_LL。
        /// 这些区域全部隐藏时卸掉钩子，避免光标经过其它进程（尤其是管理员窗口）
        /// 时仍让系统经过一条全局低级钩子链。
        /// </summary>
        protected internal void SetCursorAwareHitRegionsAvailable(bool available)
        {
            if (_cursorAwareHitRegionsAvailable == available) return;
            _cursorAwareHitRegionsAvailable = available;
            if (!UseCursorAwareHitThrough || !_transparentHitThrough) return;

            if (!available)
            {
                _cursorOverContent = false;
                EnsureMouseHook(false);
                ApplyHitThroughExStyle();
                return;
            }

            if (_hwnd != IntPtr.Zero && IsLoaded)
            {
                EnsureMouseHook(true);
                UpdateCursorAwareHitThrough(true);
            }
        }

        public void SetTransparentNotHitThrough()
        {
            if (_nativeInkWholeWindowHitThrough)
            {
                // WinRT 宿主激活期间，普通 WPF 工具路由仍可能尝试收回穿透；
                // 此时主窗必须继续让指针落到原生宿主，由输入门控区分画布/工具栏。
                LogHelper.WriteLogToFile(
                    "[NativeInk] 已阻止 WPF 工具路由撤销 WinRT 整窗穿透",
                    LogHelper.LogType.Trace);
                return;
            }
            _nativeInkWholeWindowHitThrough = false;
            _transparentHitThrough = false;
            _cursorOverContent = false;
            EnsureMouseHook(false);
            ApplyHitThroughExStyle();
        }

        /// <summary>
        /// 给窗口加/去 WS_EX_TRANSPARENT。这是唯一能让点击/触摸穿透到**其它进程**
        /// 窗口的办法（HTTRANSPARENT 只对同线程窗口有效）。
        /// </summary>
        private void ApplyHitThroughExStyle()
        {
            if (_hwnd == IntPtr.Zero)
            {
                try { _hwnd = new WindowInteropHelper(this).Handle; }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            if (_hwnd == IntPtr.Zero) return;

            try
            {
                long exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
                bool wantTransparent = _transparentHitThrough
                    && (_nativeInkWholeWindowHitThrough
                        || !(UseCursorAwareHitThrough && _cursorOverContent));
                long target = wantTransparent
                    ? exStyle | WsExTransparent
                    : exStyle & ~WsExTransparent;
                // WS_EX_TRANSPARENT 只有和 WS_EX_LAYERED 同时存在才真正跨进程穿透；
                // WPF 会剥掉 LAYERED，这里补上，WindowChromeStyleHook 也会持续兜底。
                // WS_EX_TOOLWINDOW 始终保留，使批注态（无 WS_EX_TRANSPARENT）也不会被
                // Chromium 的遮挡跟踪判成不透明遮挡窗口。
                target |= WsExLayered | WsExToolWindow;
                if (target == exStyle) return;

                SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(target));
                // 改扩展样式后必须重新触发一次非客户区重算，系统才会刷新命中测试缓存。
                SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

                if (ShouldLogInputDiagnostics())
                {
                    LogHelper.WriteLogToFile(
                        $"[诊断] 穿透样式 passThrough={_transparentHitThrough} "
                        + $"ex=0x{exStyle:X}->0x{target:X}",
                        LogHelper.LogType.Trace);
                }
                if (_nativeInkWholeWindowHitThrough)
                {
                    LogHelper.WriteLogToFile(
                        $"[NativeInk] 主窗整窗穿透 ex=0x{target:X}",
                        LogHelper.LogType.Trace);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        protected virtual bool ShouldHandleWindowChromeHitTest(Point windowPoint)
        {
            return InputHitTest(windowPoint) != null;
        }

        /// <summary>
        /// 低层鼠标钩子的热路径入口。默认实现回到 WPF 坐标；派生类可以在这里用预先缓存的
        /// 屏幕像素矩形，避免每次物理鼠标报文都做 WPF 可视树变换。
        /// </summary>
        protected virtual bool ShouldHandleWindowChromeHitTestAtScreen(Point screenPoint)
        {
            try
            {
                Point windowPoint = PointFromScreen(screenPoint);
                return windowPoint.X >= 0 && windowPoint.Y >= 0
                    && windowPoint.X <= ActualWidth && windowPoint.Y <= ActualHeight
                    && ShouldHandleWindowChromeHitTest(windowPoint);
            }
            catch
            {
                return false;
            }
        }


        private void EnsureMouseHook(bool enable)
        {
            if (!UseCursorAwareHitThrough) return;

            try
            {
                if (enable)
                {
                    if (_mouseHook != IntPtr.Zero) return;
                    _mouseHookProc = MouseHookCallback;
                    _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseHookProc, GetModuleHandle(null), 0);
                    if (_mouseHook == IntPtr.Zero)
                    {
                        LogHelper.WriteLogToFile(
                            $"[诊断] 光标命中钩子安装失败 err={Marshal.GetLastWin32Error()}",
                            LogHelper.LogType.Warning);
                    }
                    else
                    {
                        if (ShouldLogInputDiagnostics())
                            LogHelper.WriteLogToFile("[诊断] 光标命中钩子已安装", LogHelper.LogType.Trace);
                    }
                }
                else
                {
                    if (_mouseHook == IntPtr.Zero) return;
                    UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                    _mouseHookProc = null;
                    _mouseButtonDown = false;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try { HandleMouseHookMessage(wParam.ToInt32(), lParam); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }


        private void HandleMouseHookMessage(int msg, IntPtr lParam)
        {
            if (!_transparentHitThrough || !UseCursorAwareHitThrough
                || _hwnd == IntPtr.Zero)
            {
                return;
            }

            bool isDown = msg == WmLButtonDown || msg == WmRButtonDown || msg == WmMButtonDown;
            bool isUp = msg == WmLButtonUp || msg == WmRButtonUp || msg == WmMButtonUp;
            if (!isDown && !isUp && msg != WmMouseMove) return;

            var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            var screenPoint = new Point(info.Pt.X, info.Pt.Y);

            if (isDown)
            {
                // 按下事件必须先把样式切好再返回，否则这次点击已经被判定为穿透。
                UpdateCursorAwareHitThrough(true, screenPoint);
                _lastCursorAwareMoveTick = System.Diagnostics.Stopwatch.GetTimestamp();
                _mouseButtonDown = true;
            }
            else if (isUp)
            {
                _mouseButtonDown = false;
            }
            else if (!_mouseButtonDown)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_lastCursorAwareMoveTick != 0
                    && now - _lastCursorAwareMoveTick < CursorAwareMoveIntervalTicks)
                    return;
                _lastCursorAwareMoveTick = now;
                UpdateCursorAwareHitThrough(false, screenPoint);
            }
        }

        private void UpdateCursorAwareHitThrough(bool force, Point? screenPoint = null)
        {
            if (!UseCursorAwareHitThrough || _nativeInkWholeWindowHitThrough
                || !IsLoaded || _hwnd == IntPtr.Zero)
                return;

            Point screen = screenPoint ?? GetCursorPosition();
            bool overContent = ShouldHandleWindowChromeHitTestAtScreen(screen);

            if (overContent != _cursorOverContent)
            {
                _cursorOverContent = overContent;
                ApplyHitThroughExStyle();
            }
            else if (force)
            {
                ApplyHitThroughExStyle();
            }
        }

        private static bool ShouldLogInputDiagnostics()
        {
            return SettingsManager.Settings?.Input?.ShowInputDebug == true
                || SettingsManager.Settings?.Advanced?.IsRealtimeInkDebugLogEnabled == true;
        }

        private static Point GetCursorPosition()
        {
            return GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : new Point(-1, -1);
        }

        private const int GwlExStyle = -20;
        private const long WsExLayered = 0x00080000L;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExToolWindow = 0x00000080L;
        private const int HtTransparent = -1;
        private const int WmStyleChanging = 0x007C;
        private const int WhMouseLl = 14;
        private const int WmMouseMove = 0x0200;
        private const int WmLButtonDown = 0x0201;
        private const int WmLButtonUp = 0x0202;
        private const int WmRButtonDown = 0x0204;
        private const int WmRButtonUp = 0x0205;
        private const int WmMButtonDown = 0x0207;
        private const int WmMButtonUp = 0x0208;

        [StructLayout(LayoutKind.Sequential)]
        private struct StyleStruct
        {
            public int StyleOld;
            public int StyleNew;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public NativePoint Pt;
            public int MouseData;
            public int Flags;
            public int Time;
            public IntPtr ExtraInfo;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            try
            {
                EnsureMouseHook(false);
                if (_hwnd != IntPtr.Zero && HwndSource.FromHwnd(_hwnd) is HwndSource source)
                {
                    source.RemoveHook(WindowChromeStyleHook);
                }
            }
            catch { }
            SourceInitialized -= PerformanceTransparentWin_SourceInitialized;
        }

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
