using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 屏幕边缘 chrome 的独立承载窗口，只负责搬运元素的宿主与窗口几何/Z 序。
    /// </summary>
    /// <remarks>
    /// 侧边栏把手与快捷面板在 <see cref="SidePanelChromeWindow"/>（左右窄带小窗）；
    /// 本窗口保持全屏，承载 PPT 翻页条/时间胶囊/通知/快抽按钮等分散在屏幕各处的元素。
    /// 这些元素动画频率低，全屏面积可以用；侧栏的高频动画不在这里。
    ///
    /// 主窗口在光标模式下是整窗 WS_EX_TRANSPARENT，触摸/笔尖没有 hover，第一下接触
    /// 会被系统按穿透直接路由给桌面，表现为“要点两次”。本窗口是 AllowsTransparency
    /// 分层窗：空白像素 alpha=0 由系统逐像素让给下层，控件像素第一下就能命中。
    /// </remarks>
    public partial class ScreenChromeWindow : Helpers.PerformanceTransparentWin
    {
        private readonly MainWindow _owner;
        private readonly ClickThroughShadowHost _shadowHost;

        internal ClickThroughShadowHost ShadowHost => _shadowHost;
        internal System.Windows.Controls.Canvas LaserOverlayHost => LaserOverlayLayer;
        internal Grid BoothInkWetOverlayHost => BoothInkWetOverlayLayer;
        internal Grid SelectionChromeHost => SelectionChromeLayer;
        internal Grid BoardToolbarOverlayHost => BoardToolbarOverlayLayer;
        internal Grid BoardToolbarOverlayContentHost => BoardToolbarOverlayContentLayer;
        internal MainWindow OwnerWindow => _owner;

        internal ScreenChromeWindow(MainWindow owner) : base(preferChromeRendering: false)
        {
            _owner = owner;

            InitializeComponent();
            _shadowHost = new ClickThroughShadowHost(owner, this);

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;

            // 点在本窗口上时仍要能收起快捷面板、通知多鼠标模式系统指针状态、释放遗留捕获。
            RootGrid.PreviewMouseDown += (s, e) => _owner.HandleAutoCollapseOnMouseDown(e);
            PreviewMouseMove += (s, e) =>
            {
                _owner.ReleaseStaleMouseCaptureOverFloatingBar();
                _owner.NotifyRawChromeMouseIdleOrMoved();
            };
            PreviewMouseUp += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();
            PreviewStylusInAirMove += (s, e) => _owner.ReleaseStaleMouseCaptureOverFloatingBar();

            // 菜单/弹层在外部按下的一刻收起，同时立即提交未落地的选区滚轮变换。
            PreviewMouseDown += (s, e) =>
            {
                _owner.CommitSelectionWheelGesture();
                _owner.ReleaseStaleMouseCaptureOverFloatingBar();
                _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            };
            PreviewTouchDown += (s, e) =>
            {
                _owner.CommitSelectionWheelGesture();
                _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            };
            PreviewStylusDown += (s, e) =>
            {
                _owner.CommitSelectionWheelGesture();
                _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            };

            Ink_Canvas.Controls.TapClickHelper.DisableStylusGestures(this);

            SourceInitialized += OnSourceInitialized;
        }

        private const int WmNcHitTest = 0x0084;
        private const int WmMouseWheel = 0x020A;
        private const int WmMouseHWheel = 0x020E;
        private static readonly IntPtr HtTransparent = new IntPtr(-1);

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var rawHandle = new WindowInteropHelper(this).Handle;
            var handle = new HWND(rawHandle);
            int exStyle = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(handle,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE | (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);

            if (HwndSource.FromHwnd(rawHandle) is HwndSource source)
                source.AddHook(ScreenChromeWndProc);
        }

        private IntPtr ScreenChromeWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmNcHitTest)
            {
                int x = unchecked((short)((long)lParam & 0xFFFF));
                int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
                if (ShouldPassThroughNcHitTest(new Point(x, y)))
                {
                    handled = true;
                    return HtTransparent;
                }
            }
            else if (msg == WmMouseWheel || msg == WmMouseHWheel)
            {
                int x = unchecked((short)((long)lParam & 0xFFFF));
                int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
                if (TryForwardCanvasMouseWheel(msg, wParam, lParam, new Point(x, y)))
                {
                    handled = true;
                    return IntPtr.Zero;
                }
            }
            return IntPtr.Zero;
        }

        private bool TryForwardCanvasMouseWheel(int msg, IntPtr wParam, IntPtr lParam, Point screenPx)
        {
            if (!IsLoaded || RootGrid == null || _owner == null) return false;
            try
            {
                Point local = RootGrid.PointFromScreen(screenPx);
                if (local.X < 0 || local.Y < 0 || local.X > RootGrid.ActualWidth || local.Y > RootGrid.ActualHeight)
                    return false;
                var hit = RootGrid.InputHitTest(local) as DependencyObject;
                return _owner.TryHandleForwardedChromeMouseWheel(msg, wParam, lParam, hit);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 仅在像素虽非全透明（如 IsHitTestVisible=False 的视觉反馈层），
        /// 但 WPF 命中树无任何可交互元素时返回 true，让同线程命中直接穿透回主窗口。
        /// alpha=0 像素在进入 WM_NCHITTEST 前已由系统分层窗口直接跨进程穿透，不受影响。
        /// </summary>
        internal bool ShouldPassThroughNcHitTest(Point screenPx)
        {
            if (!IsLoaded || RootGrid == null) return false;
            try
            {
                Point local = RootGrid.PointFromScreen(screenPx);
                if (local.X < 0 || local.Y < 0 || local.X > RootGrid.ActualWidth || local.Y > RootGrid.ActualHeight)
                    return false;
                // Window.Background="#00000000" 本身是非空画刷，直接调 Window.InputHitTest 会命中最外层 Border；
                // 对 Background="{x:Null}" 的 RootGrid 做命中测试，才能精确区分可交互子控件与 IsHitTestVisible=False 的纯视觉层。
                IInputElement hit = RootGrid.InputHitTest(local);
                if (hit == null) return true;

                // 面积擦/线擦启用全屏 #01000000 覆盖层时，若命中仅落在橡皮覆盖层（而非白板栏/选择栏/PPT 控件）
                // 且当前点位于已打开的菜单 Popup、ComboBox 下拉、浮动工具栏、侧边栏可交互控件或其他应用窗口内，
                // 返回 HTTRANSPARENT 让下层/同级窗口正常接收点击，避免菜单点击穿透到画布并触发擦除。
                if (_owner != null
                    && _owner.IsEraserOverlayHitElement(hit as DependencyObject)
                    && _owner.ShouldEraserOverlayPassThroughAtScreen(screenPx))
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>让本窗口客户区与主窗口客户区逐像素重合（物理像素，不激活、不改 Z 序）。</summary>
        internal void SyncToOwnerBounds()
        {
            if (!IsLoaded) return;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;

            var ownerRawHandle = new WindowInteropHelper(_owner).Handle;
            if (ownerRawHandle == IntPtr.Zero) return;

            var ownerHandle = new HWND(ownerRawHandle);
            if (!PInvoke.GetWindowRect(ownerHandle, out var rect)) return;

            PInvoke.SetWindowPos(new HWND(rawHandle), new HWND(IntPtr.Zero),
                rect.left, rect.top,
                Math.Max(1, rect.right - rect.left),
                Math.Max(1, rect.bottom - rect.top),
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            _shadowHost?.SyncShadowBounds();
            _shadowHost?.SyncShadowZOrder();
        }

        /// <summary>把本窗口排到主窗口正上方（Topmost 跟随主窗口）。</summary>
        internal void EnsureAboveOwner()
        {
            if (!IsLoaded || !IsVisible) return;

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
                // 优先插在主窗口正上方，不无条件顶到 HWND_TOPMOST 压过已打开的 Popup 菜单或浮动工具栏。
                HWND prev = PInvoke.GetWindow(ownerHandle, GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == handle)
                {
                    _shadowHost?.SyncShadowZOrder();
                    return;
                }
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
                {
                    insertAfter = prev;
                }
                else
                {
                    insertAfter = new HWND(Helpers.NativeWindowHelper.HWND_TOPMOST);
                }
            }
            else
            {
                HWND prev = PInvoke.GetWindow(ownerHandle, GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == handle)
                {
                    _shadowHost?.SyncShadowZOrder();
                    return;
                }
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
                {
                    prev = HWND.Null;
                }
                insertAfter = prev;
            }

            PInvoke.SetWindowPos(handle,
                insertAfter,
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            _shadowHost?.SyncShadowZOrder();
        }
    }
}
