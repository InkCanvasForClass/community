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
using Windows.Win32;
using Windows.Win32.Foundation;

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
        private ClickThroughCursorWindow _drawingCursorWindow;
        private SidePanelChromeWindow _leftSidePanelChromeWindow;
        private SidePanelChromeWindow _rightSidePanelChromeWindow;
        private bool _chromeWindowHooksAttached;
        private bool _popupShadowHostsAttached;
        private Action _companionZOrderSynchronizer;
        private readonly Dictionary<Popup, ClickThroughShadowHost> _popupShadowHosts = new();

        internal ScreenChromeWindow ScreenChromeWindowInstance => _screenChromeWindow;

        internal ClickThroughCursorWindow DrawingCursorWindowInstance => _drawingCursorWindow;

        internal SidePanelChromeWindow LeftSidePanelChromeWindowInstance => _leftSidePanelChromeWindow;

        internal SidePanelChromeWindow RightSidePanelChromeWindowInstance => _rightSidePanelChromeWindow;

        internal ClickThroughShadowHost GetPopupShadowHost(Popup popup)
        {
            if (popup == null) return null;
            return _popupShadowHosts.TryGetValue(popup, out var host) ? host : null;
        }

        /// <summary>
        /// 返回激光笔与渐隐墨迹的视觉宿主面板。
        /// 优先使用位于主窗口 topMost DComp 干墨迹之上的 ScreenChromeWindow.LaserOverlayHost，
        /// 避免激光笔被 D3D11 干墨迹遮挡；测试或伴随窗未显示时回退到 inkCanvas.Parent。
        /// </summary>
        internal Panel GetFadeOverlayHostPanel(out Point inkCanvasOriginInHost)
        {
            inkCanvasOriginInHost = new Point(0, 0);
            if (_screenChromeWindow?.LaserOverlayHost is System.Windows.Controls.Canvas laserLayer
                && _screenChromeWindow.IsLoaded
                && _screenChromeWindow.IsVisible)
            {
                if (inkCanvas != null)
                {
                    try
                    {
                        inkCanvasOriginInHost = inkCanvas.TransformToAncestor(this).Transform(new Point(0, 0));
                    }
                    catch
                    {
                        inkCanvasOriginInHost = new Point(0, 0);
                    }
                }
                return laserLayer;
            }

            return inkCanvas?.Parent as Panel;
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

            if (_drawingCursorWindow == null)
            {
                _drawingCursorWindow = new ClickThroughCursorWindow(this);
                WindowTopmostManager.ExcludeWindow(_drawingCursorWindow);
            }

            EnsureSidePanelChromeWindows();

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

        internal void EnsureSidePanelChromeWindows()
        {
            if (_leftSidePanelChromeWindow == null)
            {
                _leftSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: false);
                WindowTopmostManager.ExcludeWindow(_leftSidePanelChromeWindow);
            }

            if (_rightSidePanelChromeWindow == null)
            {
                _rightSidePanelChromeWindow = new SidePanelChromeWindow(this, isRightSide: true);
                WindowTopmostManager.ExcludeWindow(_rightSidePanelChromeWindow);
            }

            if (!_chromeWindowHooksAttached)
            {
                _chromeWindowHooksAttached = true;
                AttachScreenChromeWindowHooks();
            }
        }

        /// <summary>显示边缘 chrome 窗口（不激活）。</summary>
        internal void ShowScreenChromeWindow()
        {
            if (_nativeCompositionActive)
            {
                EnsureSidePanelChromeWindows();
                bool ownersChanged = ShowOwnedChromeWindow(_leftSidePanelChromeWindow);
                ownersChanged |= ShowOwnedChromeWindow(_rightSidePanelChromeWindow);
                SyncScreenChromeWindowGeometry();
                if (ownersChanged)
                    WindowTopmostManager.RestoreMainWindowZOrder(ownershipChanged: true);
                return;
            }

            EnsureScreenChromeWindow();

            bool allOwnersChanged = ShowOwnedChromeWindow(_screenChromeWindow);
            allOwnersChanged |= ShowOwnedChromeWindow(_drawingCursorWindow);
            allOwnersChanged |= ShowOwnedChromeWindow(_leftSidePanelChromeWindow);
            allOwnersChanged |= ShowOwnedChromeWindow(_rightSidePanelChromeWindow);

            SyncScreenChromeWindowGeometry();
            if (allOwnersChanged)
                WindowTopmostManager.RestoreMainWindowZOrder(ownershipChanged: true);
        }

        private bool ShowOwnedChromeWindow(Window window)
        {
            if (window == null || window.Visibility == Visibility.Visible) return false;

            window.Owner = this;
            window.Topmost = Topmost;
            window.Show();
            return true;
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
                    _drawingCursorWindow?.Show();
                    _leftSidePanelChromeWindow?.Show();
                    _rightSidePanelChromeWindow?.Show();
                    SyncScreenChromeWindowGeometry();
                }
                else
                {
                    _screenChromeWindow?.Hide();
                    _drawingCursorWindow?.Hide();
                    _leftSidePanelChromeWindow?.Hide();
                    _rightSidePanelChromeWindow?.Hide();
                }
            };

            Closed += (s, e) =>
            {
                try { _dynamicNotificationHostWindow?.DisposeHost(); } catch { }
                try { _quickDrawHostWindow?.DisposeHost(); } catch { }
                try { _screenChromeWindow?.Close(); }
                catch { /* 退出期间忽略 */ }
                try { _drawingCursorWindow?.Close(); }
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
                _drawingCursorWindow = null;
                _leftSidePanelChromeWindow = null;
                _rightSidePanelChromeWindow = null;
                _dynamicNotificationHostWindow = null;
                _quickDrawHostWindow = null;
            };
        }

        private void SyncScreenChromeWindowGeometry()
        {
            _screenChromeWindow?.SyncToOwnerBounds();
            _drawingCursorWindow?.SyncToOwnerBounds();
            _leftSidePanelChromeWindow?.SyncToOwnerBounds();
            _rightSidePanelChromeWindow?.SyncToOwnerBounds();
            SyncFloatingChromeHostGeometry();

            EnsureChromeWindowZOrderStack();
        }

        /// <summary>
        /// 按严格的自底向上层级重排所有伴随透明窗口：
        /// 主窗口 → ScreenChromeWindow（橡皮覆盖层/选择栏/白板栏） → 笔尖圆点点击穿透窗 → 侧边栏 → 浮动工具栏 → 已打开的 Popup 菜单。
        /// 保证启用全屏 #01000000 橡皮覆盖层后，浮动工具栏、侧边栏与所有已打开的菜单始终位于 ScreenChromeWindow 之上且可点击。
        /// </summary>
        internal void EnsureChromeWindowZOrderStack()
        {
            _screenChromeWindow?.EnsureAboveOwner();
            _dynamicNotificationHostWindow?.EnsureAboveOwner();
            _quickDrawHostWindow?.EnsureAboveOwner();
            _drawingCursorWindow?.EnsureAboveOwner();
            _leftSidePanelChromeWindow?.EnsureAboveOwner();
            _rightSidePanelChromeWindow?.EnsureAboveOwner();
            _floatingToolbarWindow?.EnsureAboveOwner();
            ReassertOpenPopupsAboveChrome();
        }

        /// <summary>返回当前最高可见伴随 chrome 窗口（或主窗口）的 HWND，供非置顶 Popup 定位 Z 序。</summary>
        internal IntPtr GetHighestVisibleChromeWindowHwnd()
        {
            IntPtr TryGetVisibleHwnd(Window win)
            {
                if (win == null || !win.IsLoaded || !win.IsVisible) return IntPtr.Zero;
                var h = new WindowInteropHelper(win).Handle;
                return h != IntPtr.Zero && PInvoke.IsWindow(new HWND(h)) ? h : IntPtr.Zero;
            }

            IntPtr hwnd = TryGetVisibleHwnd(_floatingToolbarWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_rightSidePanelChromeWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_leftSidePanelChromeWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_quickDrawHostWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_dynamicNotificationHostWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_drawingCursorWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            hwnd = TryGetVisibleHwnd(_screenChromeWindow);
            if (hwnd != IntPtr.Zero) return hwnd;
            return new WindowInteropHelper(this).Handle;
        }

        internal void InitializeCompanionZOrderSynchronizer()
        {
            if (_companionZOrderSynchronizer != null)
                return;
            _companionZOrderSynchronizer = SynchronizeCompanionWindowOrder;
            WindowTopmostManager.RegisterCompanionZOrderSynchronizer(
                _companionZOrderSynchronizer);
        }

        internal void ShutdownCompanionZOrderSynchronizer()
        {
            var synchronizer = _companionZOrderSynchronizer;
            _companionZOrderSynchronizer = null;
            WindowTopmostManager.UnregisterCompanionZOrderSynchronizer(synchronizer);
        }

        private void SynchronizeCompanionWindowOrder()
        {
            // 置顶管理器在同一个 UI 回调里完成主窗/子窗排序后，
            // 立即把排除窗（工具栏、侧栏、光标层等）同步到同一层级，避免下一帧才修复造成闪动。
            EnsureChromeWindowZOrderStack();
        }

        /// <summary>把所有已打开的菜单 Popup（含未注册的展台/白板选择弹窗）重新排回伴随 chrome 窗口之上。</summary>
        internal void ReassertOpenPopupsAboveChrome()
        {
            _popupManager?.EnsureOpenPopupsAboveChrome();
            _popupManager?.ApplyExternalPopupZOrder(BoothPopup);
            _popupManager?.ApplyExternalPopupZOrder(WhiteboardModeSelectionPopup);
            _popupManager?.ApplyExternalPopupZOrder(InsertToWhiteboardPopup);
        }

        /// <summary>判断 ScreenChromeWindow 的命中节点是否属于全屏橡皮覆盖层（而非白板栏/选择栏/PPT 控件）。</summary>
        internal bool IsEraserOverlayHitElement(DependencyObject hit)
        {
            if (hit == null) return false;
            var overlay = eraserOverlayCanvas ?? EraserOverlayCanvas;
            if (overlay == null) return false;

            DependencyObject current = hit;
            int guard = 0;
            while (current != null && guard++ < 64)
            {
                if (ReferenceEquals(current, overlay)) return true;
                current = current is Visual
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        /// <summary>
        /// 面积擦/线擦全屏覆盖层启用时，若屏幕物理像素落在任意已打开的菜单 Popup（含 ComboBox 下拉）、
        /// 浮动工具栏、侧边栏可交互控件或其他可见应用窗口内，返回 true 让 WM_NCHITTEST 返回 HTTRANSPARENT。
        /// </summary>
        internal bool ShouldEraserOverlayPassThroughAtScreen(Point screenPx)
        {
            if (_popupManager?.IsScreenPointOverOpenPopup(screenPx) == true)
                return true;

            foreach (var popup in EnumerateSubPanelPopups())
            {
                if (PopupManagerHelper.IsScreenPointInOpenPopupTree(popup, screenPx))
                    return true;
            }
            if (PopupManagerHelper.IsScreenPointInOpenPopupTree(WhiteboardModeSelectionPopup, screenPx))
                return true;
            if (PopupManagerHelper.IsScreenPointInOpenPopupTree(InsertToWhiteboardPopup, screenPx))
                return true;

            if (_floatingToolbarWindow?.IsInteractiveAtScreen(screenPx) == true)
                return true;
            if (_leftSidePanelChromeWindow?.IsInteractiveAtScreen(screenPx) == true)
                return true;
            if (_rightSidePanelChromeWindow?.IsInteractiveAtScreen(screenPx) == true)
                return true;

            var app = Application.Current;
            if (app != null)
            {
                foreach (Window win in app.Windows)
                {
                    if (win == null || !win.IsLoaded || !win.IsVisible) continue;
                    if (ReferenceEquals(win, this)
                        || ReferenceEquals(win, _screenChromeWindow)
                        || ReferenceEquals(win, _drawingCursorWindow)
                        || ReferenceEquals(win, _leftSidePanelChromeWindow)
                        || ReferenceEquals(win, _rightSidePanelChromeWindow)
                        || ReferenceEquals(win, _floatingToolbarWindow)
                        || win is ClickThroughShadowWindow)
                    {
                        continue;
                    }

                    IntPtr hwnd = new WindowInteropHelper(win).Handle;
                    if (hwnd == IntPtr.Zero) continue;
                    var h = new HWND(hwnd);
                    if (!PInvoke.IsWindow(h) || !PInvoke.IsWindowVisible(h)) continue;
                    if (PInvoke.GetWindowRect(h, out RECT rect)
                        && rect.right > rect.left && rect.bottom > rect.top
                        && screenPx.X >= rect.left && screenPx.X < rect.right
                        && screenPx.Y >= rect.top && screenPx.Y < rect.bottom)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 仅在浮动工具栏或侧边栏掉到 ScreenChromeWindow 下方时再修复层级，
        /// 并保证已打开的 Popup 菜单始终位于伴随窗口最上方。
        /// </summary>
        internal void EnsureToolbarAboveScreenChrome()
        {
            if (_floatingToolbarWindow != null && _floatingToolbarWindow.IsVisible)
            {
                if (!_floatingToolbarWindow.VerifyZOrderAboveOwner())
                {
                    ReassertOpenPopupsAboveChrome();
                    return;
                }
            }
            else
            {
                _leftSidePanelChromeWindow?.EnsureAboveOwner();
                _rightSidePanelChromeWindow?.EnsureAboveOwner();
            }
            ReassertOpenPopupsAboveChrome();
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
            if (_nativeCompositionActive)
                return;
            if (_screenChromeWindow == null) return;

            AdoptChromeElement(FloatingbarUIForInkReplay);
            AdoptChromeElement(LeftBottomPanelForPPTNavigation);
            AdoptChromeElement(RightBottomPanelForPPTNavigation);
            AdoptChromeElement(LeftSidePanelForPPTNavigation);
            AdoptChromeElement(RightSidePanelForPPTNavigation);
            AdoptChromeElement(PPTTimeCapsuleContainer);
            AdoptChromeElement(PPTQuickPanelContainer);
            AdoptChromeElement(PPTEnhancedPreviewLoadingOverlay);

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
            // 笔尖圆点层放入独立的 WS_EX_TRANSPARENT 点击穿透窗口，避免 WISP/Win32 把非零 alpha 圆点
            // 判成命中 ScreenChromeWindow 导致主窗口高频 StylusLeave 闪烁。
            AdoptChromeElement(DrawingCursorLayer, _drawingCursorWindow?.RootGrid ?? _screenChromeWindow.SelectionChromeHost);
            BindAdoptedChromeOverlayState();

            ClickThroughShadowHost shadowHost = _screenChromeWindow.ShadowHost;
            if (shadowHost == null) return;
            LeftBottomPanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            RightBottomPanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            LeftSidePanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            RightSidePanelForPPTNavigation?.AttachExternalShadow(shadowHost);
            PPTTimeCapsule?.AttachExternalShadow(shadowHost);
            PPTQuickPanel?.AttachExternalShadow(shadowHost);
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
