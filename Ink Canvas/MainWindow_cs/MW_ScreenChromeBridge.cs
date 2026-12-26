using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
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
    /// 三块独立窗口：
    /// <list type="bullet">
    /// <item><see cref="ScreenChromeWindow"/>：全屏，承载 PPT 翻页条/时间胶囊/通知/快抽按钮等搬运元素；</item>
    /// <item><see cref="SidePanelChromeWindow"/> ×2：左右窄带，承载侧边栏把手与快捷面板的高频动画。</item>
    /// </list>
    /// 主窗口在光标模式下整窗 WS_EX_TRANSPARENT，触摸第一下会被系统路由给桌面，
    /// 只有独立的分层窗（alpha=0 逐像素穿透）才能第一下命中。
    /// 这里保持同名属性直通，外部代码（折叠状态机、设置、PPT 联动）无需改坐标。
    /// </remarks>
    public partial class MainWindow
    {
        private ScreenChromeWindow _screenChromeWindow;
        private SidePanelChromeWindow _leftSidePanelChromeWindow;
        private SidePanelChromeWindow _rightSidePanelChromeWindow;
        private bool _chromeWindowHooksAttached;
        private bool _popupShadowHostsAttached;
        private readonly Dictionary<Popup, ClickThroughShadowHost> _popupShadowHosts = new();

        internal ScreenChromeWindow ScreenChromeWindowInstance => _screenChromeWindow;

        internal SidePanelChromeWindow LeftSidePanelChromeWindowInstance => _leftSidePanelChromeWindow;

        internal SidePanelChromeWindow RightSidePanelChromeWindowInstance => _rightSidePanelChromeWindow;

        internal ClickThroughShadowHost GetPopupShadowHost(Popup popup)
        {
            if (popup == null) return null;
            return _popupShadowHosts.TryGetValue(popup, out var host) ? host : null;
        }

        #region 视树直通

        internal SidePanelToggle LeftSidePanel => _leftSidePanelChromeWindow?.SidePanel;

        internal SidePanelToggle RightSidePanel => _rightSidePanelChromeWindow?.SidePanel;

        internal Viewbox LeftUnFoldButtonQuickPanel => _leftSidePanelChromeWindow?.QuickPanel;

        internal Viewbox RightUnFoldButtonQuickPanel => _rightSidePanelChromeWindow?.QuickPanel;

        internal Border LeftQuickPanelBorder => _leftSidePanelChromeWindow?.QuickPanelBorderControl;

        internal Border RightQuickPanelBorder => _rightSidePanelChromeWindow?.QuickPanelBorderControl;

        internal DropShadowEffect LeftQuickPanelShadow => _leftSidePanelChromeWindow?.QuickPanelShadowEffect;

        internal DropShadowEffect RightQuickPanelShadow => _rightSidePanelChromeWindow?.QuickPanelShadowEffect;

        internal QuickPanelButton BtnExitPPTFromSidebarLeft => _leftSidePanelChromeWindow?.ExitPptButton;

        internal QuickPanelButton BtnExitPPTFromSidebarRight => _rightSidePanelChromeWindow?.ExitPptButton;

        #endregion

        /// <summary>创建边缘 chrome 窗口（不显示）。构造函数里调用，保证后续代码拿到的元素非空。</summary>
        internal void EnsureScreenChromeWindow()
        {
            if (_screenChromeWindow == null)
            {
                _screenChromeWindow = new ScreenChromeWindow(this);
                WindowTopmostManager.ExcludeWindow(_screenChromeWindow);
            }

            if (_leftSidePanelChromeWindow == null)
            {
                _leftSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: false);
                WindowTopmostManager.ExcludeWindow(_leftSidePanelChromeWindow);
                _leftSidePanelChromeWindow.RefreshQuickDrawReplacement();
            }

            if (_rightSidePanelChromeWindow == null)
            {
                _rightSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: true);
                WindowTopmostManager.ExcludeWindow(_rightSidePanelChromeWindow);
                _rightSidePanelChromeWindow.RefreshQuickDrawReplacement();
            }

            if (!_chromeWindowHooksAttached)
            {
                _chromeWindowHooksAttached = true;
                AttachScreenChromeWindowHooks();
            }

            if (!_popupShadowHostsAttached)
            {
                _popupShadowHostsAttached = true;
                AttachPopupShadowHost(WhiteboardModeSelectionPopup, WhiteboardModeSelectionContent);
                AttachPopupShadowHost(InsertToWhiteboardPopup, InsertToWhiteboardContent);
            }
        }

        /// <summary>显示边缘 chrome 窗口（不激活）。</summary>
        internal void ShowScreenChromeWindow()
        {
            EnsureScreenChromeWindow();

            ShowOwnedChromeWindow(_screenChromeWindow);
            ShowOwnedChromeWindow(_leftSidePanelChromeWindow);
            ShowOwnedChromeWindow(_rightSidePanelChromeWindow);

            SyncScreenChromeWindowGeometry();
        }

        private void ShowOwnedChromeWindow(Window window)
        {
            if (window == null || window.Visibility == Visibility.Visible) return;

            window.Owner = this;
            window.Topmost = Topmost;
            window.Show();
        }

        private void AttachScreenChromeWindowHooks()
        {
            LocationChanged += (s, e) => SyncScreenChromeWindowGeometry();
            SizeChanged += (s, e) => SyncScreenChromeWindowGeometry();
            DpiChanged += (s, e) => SyncScreenChromeWindowGeometry();

            IsVisibleChanged += (s, e) =>
            {
                if (!_floatingBarWindowShown) return;

                if (IsVisible)
                {
                    _screenChromeWindow?.Show();
                    _leftSidePanelChromeWindow?.Show();
                    _rightSidePanelChromeWindow?.Show();
                    SyncScreenChromeWindowGeometry();
                }
                else
                {
                    _screenChromeWindow?.Hide();
                    _leftSidePanelChromeWindow?.Hide();
                    _rightSidePanelChromeWindow?.Hide();
                }
            };

            Closed += (s, e) =>
            {
                try { _screenChromeWindow?.Close(); }
                catch { /* 退出期间忽略 */ }
                try { _leftSidePanelChromeWindow?.Close(); }
                catch { /* 退出期间忽略 */ }
                try { _rightSidePanelChromeWindow?.Close(); }
                catch { /* 退出期间忽略 */ }
                foreach (ClickThroughShadowHost host in _popupShadowHosts.Values)
                {
                    try { host.Dispose(); }
                    catch { /* 退出期间忽略 */ }
                }
                _popupShadowHosts.Clear();

                _screenChromeWindow = null;
                _leftSidePanelChromeWindow = null;
                _rightSidePanelChromeWindow = null;
            };
        }

        private void SyncScreenChromeWindowGeometry()
        {
            _screenChromeWindow?.SyncToOwnerBounds();
            _screenChromeWindow?.EnsureAboveOwner();

            _leftSidePanelChromeWindow?.SyncToOwnerBounds();
            _leftSidePanelChromeWindow?.EnsureAboveOwner();

            _rightSidePanelChromeWindow?.SyncToOwnerBounds();
            _rightSidePanelChromeWindow?.EnsureAboveOwner();
        }

        /// <summary>
        /// 把「在主窗口穿透态下仍可能可见」的独立 chrome 控件搬到 <see cref="ScreenChromeWindow"/>。
        /// </summary>
        /// <remarks>
        /// 用**搬同一个元素实例**而不是重新声明 XAML：x:Name 字段、XAML 事件绑定、动画代码
        /// 全部保持原对象引用，业务逻辑不需要改。两个窗口客户区逐像素重合，Alignment/Margin
        /// 坐标也不需要换算。
        /// 半透明的白板/展台工具栏与选择工具栏也搬到这里：DComp 墨迹直接附着在主窗口上，
        /// 这些控件必须在独立分层窗口中用逐像素 alpha 盖在墨迹上方，不能靠主窗口矩形挖洞。
        /// 留在主窗口的只有图片选择叠加层和回放工具条；选择/橡皮反馈层也
        /// 一并搬到分层窗口，保证白板 HWND 翻转链上方仍能正常显示。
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

            // 这些控件会显示在墨迹上方，并带有半透明/投影。放在主窗口里只能靠
            // DComp 瓦片矩形挖洞，既会切断画布，也会增加 DWM 合成层数；迁到
            // 分层窗口后按逐像素 alpha 合成，DComp 保持整张单瓦片即可。
            AdoptChromeElement(ViewboxBlackboardLeftSide, _screenChromeWindow.BoardToolbarOverlayContentHost);
            AdoptChromeElement(ViewboxBlackboardCenterSide, _screenChromeWindow.BoardToolbarOverlayContentHost);
            AdoptChromeElement(ViewboxBlackboardRightSide, _screenChromeWindow.BoardToolbarOverlayContentHost);
            AdoptChromeElement(RectangleSelectionInputLayer, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(SelectedInkHighlightLayer, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(StrokeErasePreviewLayer, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(EraserOverlayCanvas, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(BorderStrokeSelectionControl, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(BorderStrokeSelectionPropertiesFlyout, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(BorderImageSelectionControl, _screenChromeWindow.SelectionChromeHost);
            AdoptChromeElement(BorderPdfPageSidebar, _screenChromeWindow.SelectionChromeHost);
            BindAdoptedChromeOverlayState();

            ClickThroughShadowHost shadowHost = _screenChromeWindow.ShadowHost;
            if (shadowHost == null) return;
            LeftBottomPanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            RightBottomPanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            LeftSidePanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            RightSidePanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            PPTTimeCapsule?.AttachExternalShadow(shadowHost);
            PPTQuickPanel?.AttachExternalShadow(shadowHost);
            DynamicNotification?.AttachExternalShadow(shadowHost);
            QuickDrawFloatingButton?.AttachExternalShadow(shadowHost);
        }

        private void AttachPopupShadowHost(
            Popup popup,
            WhiteboardModeSelectionPopupContent content)
        {
            if (popup == null || content == null) return;

            popup.Opened += (s, e) =>
            {
                DisposePopupShadowHost(popup);
                if (PresentationSource.FromVisual(content) is not HwndSource source
                    || source.Handle == IntPtr.Zero)
                    return;

                var host = new ClickThroughShadowHost(this, source, content);
                content.AttachExternalShadow(host);
                _popupShadowHosts[popup] = host;
                host.Invalidate();
            };
            popup.Closed += (s, e) => DisposePopupShadowHost(popup);
        }

        private void DisposePopupShadowHost(Popup popup)
        {
            if (popup == null || !_popupShadowHosts.TryGetValue(popup, out var host))
                return;
            _popupShadowHosts.Remove(popup);
            host.Dispose();
        }

        private void BindAdoptedChromeOverlayState()
        {
            if (_screenChromeWindow == null) return;

            if (BlackboardUIGridForInkReplay != null)
            {
                BindingOperations.SetBinding(
                    _screenChromeWindow.BoardToolbarOverlayHost,
                    UIElement.VisibilityProperty,
                    new Binding(nameof(UIElement.Visibility))
                    {
                        Source = BlackboardUIGridForInkReplay,
                        Mode = BindingMode.OneWay
                    });
                BindingOperations.SetBinding(
                    _screenChromeWindow.BoardToolbarOverlayHost,
                    UIElement.IsHitTestVisibleProperty,
                    new Binding(nameof(UIElement.IsHitTestVisible))
                    {
                        Source = BlackboardUIGridForInkReplay,
                        Mode = BindingMode.OneWay
                    });
            }

            if (GridBackgroundCoverHolder != null)
            {
                BindingOperations.SetBinding(
                    _screenChromeWindow.BoardToolbarOverlayContentHost,
                    UIElement.VisibilityProperty,
                    new Binding(nameof(UIElement.Visibility))
                    {
                        Source = GridBackgroundCoverHolder,
                        Mode = BindingMode.OneWay
                    });
            }

            if (inkCanvas != null)
            {
                BindingOperations.SetBinding(
                    _screenChromeWindow.SelectionChromeHost,
                    UIElement.VisibilityProperty,
                    new Binding(nameof(UIElement.Visibility))
                    {
                        Source = inkCanvas,
                        Mode = BindingMode.OneWay
                    });
            }
        }

        private void AdoptChromeElement(UIElement element, Panel target = null)
        {
            if (element == null) return;
            Panel destination = target ?? _screenChromeWindow?.RootGrid;
            if (destination == null) return;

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

                destination.Children.Add(element);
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
