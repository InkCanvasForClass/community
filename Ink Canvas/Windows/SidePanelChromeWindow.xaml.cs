using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Ink_Canvas.Controls;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 左右侧边栏把手 + 快捷面板的专用小窗（每侧一个实例）。
    /// </summary>
    /// <remarks>
    /// 窗口只覆盖主窗口客户区的一条窄边（宽约 120 DIP、高与主窗口一致）。
    /// 分层窗的合成本钱跟窗口面积走：侧栏展开/收起动画只影响这条窄带，
    /// 不再每帧提交整块全屏位图（此前 ScreenChromeWindow 全屏承载侧栏，正是卡顿来源）。
    /// 垂直方向与主窗口逐像素对齐，元素沿用原 Margin（负值部分在屏幕外，由窗口自然裁剪）。
    /// </remarks>
    public partial class SidePanelChromeWindow : Helpers.PerformanceTransparentWin
    {
        /// <summary>窄边宽度（DIP）：容纳展开后的面板和阴影。</summary>
        private const double BandWidthDip = 120;

        private readonly MainWindow _owner;
        private readonly bool _isRightSide;
        private readonly ClickThroughShadowHost _shadowHost;

        internal ClickThroughShadowHost ShadowHost => _shadowHost;

        internal SidePanelChromeWindow(MainWindow owner, bool isRightSide) : base(preferChromeRendering: false)
        {
            _owner = owner;
            _isRightSide = isRightSide;

            InitializeComponent();
            _shadowHost = new ClickThroughShadowHost(owner, this);
            if (QuickPanelBorder.Effect is DropShadowEffect quickPanelShadow)
                _shadowHost.RegisterBorderShadow(QuickPanelBorder, quickPanelShadow);

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;

            if (isRightSide)
            {
                SidePanelToggleControl.IsRightSide = true;
                SidePanelToggleControl.HorizontalAlignment = HorizontalAlignment.Right;
                SidePanelToggleControl.Margin = new Thickness(0, 0, -60, -150);

                QuickPanelViewbox.HorizontalAlignment = HorizontalAlignment.Right;
                QuickPanelViewbox.Margin = new Thickness(0, 0, -60, -150);

                ChevronButton.RenderTransformOrigin = new Point(0.5, 0.5);
                ChevronButton.RenderTransform = new RotateTransform(180);
            }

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

        internal SidePanelToggle SidePanel => SidePanelToggleControl;
        internal Viewbox QuickPanel => QuickPanelViewbox;
        internal Border QuickPanelBorderControl => QuickPanelBorder;
        internal DropShadowEffect QuickPanelShadowEffect => QuickPanelShadow;
        internal QuickPanelButton ExitPptButton => BtnExitPPTFromSidebar;

        internal bool IsInteractiveAtScreen(Point screenPx)
        {
            if (!IsLoaded || !IsVisible || RootGrid == null) return false;
            try
            {
                Point local = RootGrid.PointFromScreen(screenPx);
                if (local.X < 0 || local.Y < 0 || local.X > RootGrid.ActualWidth || local.Y > RootGrid.ActualHeight)
                    return false;
                return RootGrid.InputHitTest(local) != null;
            }
            catch
            {
                return false;
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var handle = new HWND(new WindowInteropHelper(this).Handle);
            int exStyle = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(handle,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE | (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);
        }

        /// <summary>把窗口贴到主窗口客户区的一侧窄带（物理像素，不激活、不改 Z 序）。</summary>
        internal void SyncToOwnerBounds()
        {
            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;

            var ownerRawHandle = new WindowInteropHelper(_owner).Handle;
            if (ownerRawHandle == IntPtr.Zero) return;

            if (!PInvoke.GetWindowRect(new HWND(ownerRawHandle), out var rect)) return;

            double dpi = 1;
            try
            {
                var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice
                    ?? Matrix.Identity;
                if (transform.M11 > 0) dpi = transform.M11;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            int bandWidth = Math.Max(1, (int)Math.Ceiling(BandWidthDip * dpi));
            int x = _isRightSide ? rect.right - bandWidth : rect.left;

            PInvoke.SetWindowPos(new HWND(rawHandle), new HWND(IntPtr.Zero),
                x, rect.top,
                bandWidth, Math.Max(1, rect.bottom - rect.top),
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            _shadowHost?.SyncShadowBounds();
            _shadowHost?.SyncShadowZOrder();
        }

        /// <summary>把窗口排到主窗口正上方（Topmost 跟随主窗口）。</summary>
        internal void EnsureAboveOwner()
        {
            if (!IsVisible) return;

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
                insertAfter = new HWND(Helpers.NativeWindowHelper.HWND_TOPMOST);
            }
            else
            {
                // 非置顶时排到 ScreenChromeWindow（若有）或主窗口的正上方，避免被全屏橡皮层遮挡。
                HWND anchor = ownerHandle;
                var screenChrome = _owner.ScreenChromeWindowInstance;
                if (screenChrome != null && screenChrome.IsLoaded && screenChrome.IsVisible)
                {
                    IntPtr chromeHandle = new WindowInteropHelper(screenChrome).Handle;
                    if (chromeHandle != IntPtr.Zero) anchor = new HWND(chromeHandle);
                }
                HWND prev = PInvoke.GetWindow(anchor, GET_WINDOW_CMD.GW_HWNDPREV);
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

        #region 事件转发到主窗口（沿用原有业务逻辑）

        private void SidePanelToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isRightSide)
                _owner.RightUnFoldButtonDisplayQuickPanel_MouseUp(sender, e);
            else
                _owner.LeftUnFoldButtonDisplayQuickPanel_MouseUp(sender, e);
        }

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
