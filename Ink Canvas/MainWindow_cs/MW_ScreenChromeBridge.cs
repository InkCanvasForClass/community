using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;

namespace Ink_Canvas
{
    /// <summary>
    /// 屏幕边缘 chrome 拆窗后的桥接层。
    /// </summary>
    /// <remarks>
    /// 侧边栏把手与快捷面板已经搬到 <see cref="ScreenChromeWindow"/>：
    /// 主窗口在光标模式下整窗 WS_EX_TRANSPARENT，触摸第一下会被系统路由给桌面，
    /// 只有独立的分层窗（alpha=0 逐像素穿透）才能第一下命中。
    /// 这里保持同名属性直通，外部代码（折叠状态机、设置、PPT 联动）无需改坐标。
    /// </remarks>
    public partial class MainWindow
    {
        private ScreenChromeWindow _screenChromeWindow;

        internal ScreenChromeWindow ScreenChromeWindowInstance => _screenChromeWindow;

        #region 视树直通

        internal SidePanelToggle LeftSidePanel => _screenChromeWindow?.LeftSidePanel;

        internal SidePanelToggle RightSidePanel => _screenChromeWindow?.RightSidePanel;

        internal Viewbox LeftUnFoldButtonQuickPanel => _screenChromeWindow?.LeftUnFoldButtonQuickPanel;

        internal Viewbox RightUnFoldButtonQuickPanel => _screenChromeWindow?.RightUnFoldButtonQuickPanel;

        internal Border LeftQuickPanelBorder => _screenChromeWindow?.LeftQuickPanelBorder;

        internal Border RightQuickPanelBorder => _screenChromeWindow?.RightQuickPanelBorder;

        internal DropShadowEffect LeftQuickPanelShadow => _screenChromeWindow?.LeftQuickPanelShadow;

        internal DropShadowEffect RightQuickPanelShadow => _screenChromeWindow?.RightQuickPanelShadow;

        internal QuickPanelButton BtnExitPPTFromSidebarLeft => _screenChromeWindow?.BtnExitPPTFromSidebarLeft;

        internal QuickPanelButton BtnExitPPTFromSidebarRight => _screenChromeWindow?.BtnExitPPTFromSidebarRight;

        #endregion

        /// <summary>创建边缘 chrome 窗口（不显示）。构造函数里调用，保证后续代码拿到的元素非空。</summary>
        internal void EnsureScreenChromeWindow()
        {
            if (_screenChromeWindow != null) return;

            _screenChromeWindow = new ScreenChromeWindow(this);
            WindowTopmostManager.ExcludeWindow(_screenChromeWindow);

            AttachScreenChromeWindowHooks();
        }

        /// <summary>显示边缘 chrome 窗口（不激活）。</summary>
        internal void ShowScreenChromeWindow()
        {
            EnsureScreenChromeWindow();
            if (_screenChromeWindow.Visibility != Visibility.Visible)
            {
                _screenChromeWindow.Owner = this;
                _screenChromeWindow.Topmost = Topmost;
                _screenChromeWindow.Show();
            }

            _screenChromeWindow.SyncToOwnerBounds();
            _screenChromeWindow.EnsureAboveOwner();
        }

        private void AttachScreenChromeWindowHooks()
        {
            if (_screenChromeWindow == null) return;

            LocationChanged += (s, e) => SyncScreenChromeWindowGeometry();
            SizeChanged += (s, e) => SyncScreenChromeWindowGeometry();
            DpiChanged += (s, e) => SyncScreenChromeWindowGeometry();

            IsVisibleChanged += (s, e) =>
            {
                if (_screenChromeWindow == null || !_floatingBarWindowShown) return;
                if (IsVisible)
                {
                    _screenChromeWindow.Show();
                    SyncScreenChromeWindowGeometry();
                }
                else
                {
                    _screenChromeWindow.Hide();
                }
            };

            Closed += (s, e) =>
            {
                try { _screenChromeWindow?.Close(); }
                catch { /* 退出期间忽略 */ }
                _screenChromeWindow = null;
            };
        }

        private void SyncScreenChromeWindowGeometry()
        {
            if (_screenChromeWindow == null) return;
            _screenChromeWindow.SyncToOwnerBounds();
            _screenChromeWindow.EnsureAboveOwner();
        }

        /// <summary>
        /// 把「在主窗口穿透态下仍可能可见」的独立 chrome 控件搬到 <see cref="ScreenChromeWindow"/>。
        /// </summary>
        /// <remarks>
        /// 用**搬同一个元素实例**而不是重新声明 XAML：x:Name 字段、XAML 事件绑定、动画代码
        /// 全部保持原对象引用，业务逻辑不需要改。两个窗口客户区逐像素重合，Alignment/Margin
        /// 坐标也不需要换算。
        /// 留在主窗口的是与画布坐标/命中强耦合的控件（选择框、橡皮反馈、边缘提示 Popup、
        /// 白板侧栏等），它们只在主窗口不穿透的批注/白板态出现。
        /// </remarks>
        internal void AdoptPassThroughChromeElements()
        {
            if (_screenChromeWindow == null) return;

            AdoptChromeElement(FloatingbarUIForInkReplay);
            AdoptChromeElement(LeftBottomPanelForPPTNavigation);
            AdoptChromeElement(RightBottomPanelForPPTNavigation);
            AdoptChromeElement(LeftSidePanelForPPTNavigation);
            AdoptChromeElement(RightSidePanelForPPTNavigation);
            AdoptChromeElement(PPTTimeCapsuleContainer);
            AdoptChromeElement(PPTQuickPanelContainer);
            AdoptChromeElement(DynamicNotification);
            AdoptChromeElement(PPTEnhancedPreviewLoadingOverlay);
            AdoptChromeElement(QuickDrawFloatingButton);
        }

        private void AdoptChromeElement(UIElement element)
        {
            if (element == null) return;

            try
            {
                if (element is FrameworkElement fe && fe.Parent is Panel logicalParent)
                {
                    logicalParent.Children.Remove(element);
                }
                else if (VisualTreeHelper.GetParent(element) is Panel visualParent)
                {
                    visualParent.Children.Remove(element);
                }
                else
                {
                    return;
                }

                _screenChromeWindow.RootGrid.Children.Add(element);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Chrome] 迁移控件 {element.GetType().Name} 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }
    }
}
