using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 屏幕边缘 chrome（左右展开把手 + 快捷面板）的独立承载窗口。
    /// </summary>
    /// <remarks>
    /// 主窗口在光标模式下是整窗 WS_EX_TRANSPARENT。触摸/笔尖没有 hover，第一下接触
    /// 会被系统按穿透直接路由给桌面，表现为“把手要点两次才有反应”。
    /// 本窗口是 AllowsTransparency 分层窗：空白像素 alpha=0 由系统逐像素让给下层，
    /// 把手/面板像素第一下就能命中，且整窗不参与主窗口的穿透开关。
    ///
    /// 客户区与主窗口客户区逐像素重合，因此搬运过来的元素沿用原 Margin 坐标，
    /// 动画（AnimateSidePanelsAsync / MoveQuickPanelTo）不需要改坐标。
    /// </remarks>
    public partial class ScreenChromeWindow : Helpers.PerformanceTransparentWin
    {
        private readonly MainWindow _owner;

        internal ScreenChromeWindow(MainWindow owner) : base(preferChromeRendering: false)
        {
            _owner = owner;

            InitializeComponent();

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;

            // 与浮动工具栏一致：点在本窗口上时仍要能收起快捷面板、通知多鼠标模式
            // 系统指针状态。
            RootGrid.PreviewMouseDown += (s, e) => _owner.HandleAutoCollapseOnMouseDown(e);
            PreviewMouseMove += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();
            PreviewMouseUp += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();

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
        }

        #region 事件转发到主窗口（沿用原有业务逻辑）

        private void LeftHandle_Click(object sender, RoutedEventArgs e)
            => _owner.LeftUnFoldButtonDisplayQuickPanel_MouseUp(sender, e);

        private void RightHandle_Click(object sender, RoutedEventArgs e)
            => _owner.RightUnFoldButtonDisplayQuickPanel_MouseUp(sender, e);

        private void SingleDraw_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.SymbolIconRandOne_MouseUp(sender, e);

        private void RandomDraw_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.SymbolIconRand_MouseUp(sender, e);

        private void Timer_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.ImageCountdownTimer_MouseUp(sender, e);

        private void Whiteboard_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.ImageBlackboard_MouseUp(sender, e);

        private void ExitPpt_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.ExitPPTSlideShow_MouseUp(sender, e);

        private void UnFoldBar_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.UnFoldFloatingBar_MouseUp(sender, e);

        private void HideQuickPanel_MouseUp(object sender, MouseButtonEventArgs e)
            => _owner.HideQuickPanel_MouseUp(sender, e);

        #endregion
    }
}
