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

            // 点在本窗口上时仍要能收起快捷面板、通知多鼠标模式系统指针状态。
            RootGrid.PreviewMouseDown += (s, e) => _owner.HandleAutoCollapseOnMouseDown(e);
            PreviewMouseMove += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();
            PreviewMouseUp += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();

            // 菜单/弹层在外部按下的一刻收起。
            PreviewMouseDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            PreviewTouchDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            PreviewStylusDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);

            Ink_Canvas.Controls.TapClickHelper.DisableStylusGestures(this);

            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var handle = new HWND(new WindowInteropHelper(this).Handle);
            int exStyle = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(handle,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE | (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);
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

            PInvoke.SetWindowPos(handle,
                _owner.Topmost ? new HWND(Helpers.NativeWindowHelper.HWND_TOPMOST) : ownerHandle,
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            _shadowHost?.SyncShadowZOrder();
        }
    }
}
