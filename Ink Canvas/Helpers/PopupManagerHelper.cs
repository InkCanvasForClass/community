using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    public class PopupManagerHelper : IDisposable
    {
        #region 状态管理

        private static readonly List<PopupManagerHelper> _activeInstances = new List<PopupManagerHelper>();

        private readonly List<Popup> _registeredPopups = new List<Popup>();
        private readonly Dictionary<Popup, IntPtr> _hwndCache = new Dictionary<Popup, IntPtr>();
        private readonly HashSet<Popup> _openPopups = new HashSet<Popup>();
        private Window _ownerWindow;
        private IntPtr _ownerHwnd = IntPtr.Zero;
        private bool _isInitialized = false;
        private bool _positionUpdatePending = false;
        private bool _lastTopmostState = false;

        #endregion

        #region 条件置顶回调

        public Func<bool> ShouldBeTopmost { get; set; }

        /// <summary>
        /// 非置顶模式下返回当前最高伴随透明窗（浮动工具栏 / 侧栏 / ScreenChromeWindow）的 HWND，
        /// 让 Popup 直接插在它上方，避免把主窗口拉上来或被全屏橡皮层压住。
        /// </summary>
        public Func<IntPtr> GetHighestChromeHwnd { get; set; }

        private bool CheckShouldBeTopmost()
        {
            return ShouldBeTopmost == null || ShouldBeTopmost();
        }

        #endregion

        #region 初始化与注册

        public void Initialize(Window ownerWindow)
        {
            if (_isInitialized) return;

            _ownerWindow = ownerWindow;
            if (_ownerWindow != null)
            {
                _ownerHwnd = new WindowInteropHelper(_ownerWindow).Handle;
            }

            try
            {
                // 不再挂 CompositionTarget.Rendering 周期性修 Z 序：
                // 菜单打开期间每 25 帧对 Popup 和主窗口各 SetWindowPos 一次，
                // 会和工具栏/置顶管理器互相重排，表现为菜单层级闪烁。
                _activeInstances.Add(this);
                _isInitialized = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] Initialize error: {ex.Message}");
            }
        }

        public void RegisterPopup(Popup popup)
        {
            if (popup == null || _registeredPopups.Contains(popup)) return;

            _registeredPopups.Add(popup);
            Controls.TapClickHelper.ConfigurePopupForTouch(popup);
            if (popup.Child != null)
            {
                SliderTouchHelper.AddTouchSupportToAllSliders(popup.Child);
            }
            popup.Opened += OnPopupOpened;
            popup.Closed += OnPopupClosed;

            if (popup.Child is FrameworkElement child && !popup.IsOpen)
            {
                child.Visibility = Visibility.Collapsed;
            }

            System.Diagnostics.Debug.WriteLine($"[PopupManager] Registered popup: {popup.Name ?? "unnamed"}");
        }

        public void UnregisterPopup(Popup popup)
        {
            if (popup == null) return;

            popup.Opened -= OnPopupOpened;
            popup.Closed -= OnPopupClosed;
            _registeredPopups.Remove(popup);
            _hwndCache.Remove(popup);
            if (_openPopups.Remove(popup))
                HudDiagnosticsRuntime.NotifyPopupClosed(popup);
        }

        private void OnPopupOpened(object sender, EventArgs e)
        {
            var popup = sender as Popup;
            if (popup == null) return;

            Controls.TapClickHelper.ConfigurePopupForTouch(popup);
            AnimationsHelper.TrackPopupTouchContacts(popup);
            if (popup.Child is FrameworkElement child)
            {
                child.Visibility = Visibility.Visible;
                SliderTouchHelper.AddTouchSupportToAllSliders(child);
            }

            _openPopups.Add(popup);
            _hwndCache.Remove(popup);
            HudDiagnosticsRuntime.NotifyPopupOpened(popup);

            FixPopupZOrder(popup);

            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                FixPopupZOrder(popup);
                if (popup.Child is FrameworkElement child)
                    FixChildPopups(child);
            }), DispatcherPriority.Loaded);
        }

        private void OnPopupClosed(object sender, EventArgs e)
        {
            var popup = sender as Popup;
            if (popup == null) return;

            if (popup.Child is FrameworkElement child)
            {
                child.Visibility = Visibility.Collapsed;
            }

            _openPopups.Remove(popup);
            _hwndCache.Remove(popup);
            HudDiagnosticsRuntime.NotifyPopupClosed(popup);
        }

        #endregion

        #region 公共 API

        public void MarkNeedsUpdate()
        {
            if (_openPopups.Count == 0 || _positionUpdatePending) return;

            // 只在下一次布局完成后刷新一次位置，不再靠渲染帧轮询。
            _positionUpdatePending = true;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                _positionUpdatePending = false;
                foreach (var popup in _openPopups)
                    UpdatePosition(popup);
            }), DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 关闭所有已注册的 Popup。
        /// <para>
        /// 供 <c>HideSubPanels</c> / <c>HideSubPanelsImmediately</c> 兜底调用：宿主自带面板是按名字逐个关闭的，
        /// 插件通过 <see cref="RegisterPopup"/> 注册的弹窗不在那份硬编码列表里，
        /// 需要在此统一关闭，否则点击画布空白处时插件弹窗不会收起。
        /// </para>
        /// </summary>
        /// <param name="skip">
        /// 需要跳过的 Popup（调用方已自行处理，例如正在播放关闭动画）。
        /// 传 <c>null</c> 表示不跳过任何一个。
        /// </param>
        /// <param name="animate">
        /// true = 播放收起动画（用户点了画布空白处这类"看得见"的关闭）；
        /// false = 直接置 <see cref="Popup.IsOpen"/> 为 false（窗口即将隐藏、自动折叠这类"要立刻消失"的关闭）。
        /// 默认 true：调用方若没想清楚就调用，至少不会出现画面瞬消。
        /// </param>
        public void CloseAllRegisteredPopups(ICollection<Popup> skip = null, bool animate = true)
        {
            // 关闭过程会触发 Closed 事件并修改 _openPopups，遍历注册表的副本避免集合被修改。
            var snapshot = _registeredPopups.ToArray();
            foreach (var popup in snapshot)
            {
                if (popup == null || !popup.IsOpen) continue;
                if (skip != null && skip.Contains(popup)) continue;

                try
                {
                    if (animate)
                    {
                        // 统一走收起动画：插件弹窗与宿主自带菜单用同一套开合表现，
                        // 直接置 IsOpen=false 会让画面瞬间消失（其余菜单是缩放淡出的）。
                        AnimationsHelper.HidePopupWithSlideAndFade(popup);
                    }
                    else
                    {
                        // 立刻消失的路径：硬关会触发 Closed，逐帧回调随之解绑，不会留下仍在推进的时钟。
                        popup.IsOpen = false;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PopupManager] CloseAllRegisteredPopups error: {ex.Message}");
                }
            }
        }

        public void BringToFront(Popup popup)
        {
            if (popup?.Child == null) return;

            FixPopupZOrder(popup);

            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                FixPopupZOrder(popup);
                if (popup.Child is FrameworkElement child)
                    FixChildPopups(child);
            }), DispatcherPriority.Render);
        }

        public void BringToFrontLight(Popup popup)
        {
            if (popup?.Child == null) return;
            FixPopupZOrder(popup);
        }

        public void UpdatePosition(Popup popup)
        {
            if (popup == null || !popup.IsOpen || popup.PlacementTarget == null) return;

            try
            {
                var hOffset = popup.HorizontalOffset;
                var vOffset = popup.VerticalOffset;

                popup.HorizontalOffset = hOffset + 0.001;
                popup.VerticalOffset = vOffset + 0.001;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] UpdatePosition error: {ex.Message}");
            }
        }

        public void OnOwnerActivated()
        {
            EnsureOpenPopupsAboveChrome();
        }

        /// <summary>
        /// 在伴随透明窗口（ScreenChromeWindow / 侧栏 / 浮动工具栏）重排 Z 序后，
        /// 把所有已打开的 Popup 及其子 Popup（如 ComboBox 下拉）重新置回最上层，
        /// 且绝不反向搬动主窗口 HWND，避免再次触发主窗口 WM_WINDOWPOSCHANGED 形成互相盖住的死循环。
        /// </summary>
        public void EnsureOpenPopupsAboveChrome()
        {
            if (_openPopups.Count == 0) return;

            var snapshot = new List<Popup>(_openPopups);
            for (int i = 0; i < snapshot.Count; i++)
            {
                var popup = snapshot[i];
                if (popup == null || !popup.IsOpen)
                {
                    _openPopups.Remove(popup);
                    _hwndCache.Remove(popup);
                    continue;
                }

                FixPopupZOrder(popup);
                if (popup.Child is FrameworkElement child)
                    FixChildPopups(child);
            }
        }

        /// <summary>
        /// 检查给定屏幕物理像素点是否落在任意已打开的注册 Popup 或其子 Popup（如 ComboBox 下拉）窗口矩形内。
        /// 供 ScreenChromeWindow 在面积擦全屏覆盖层启用时做 WM_NCHITTEST 穿透兜底。
        /// </summary>
        public bool IsScreenPointOverOpenPopup(Point screenPx)
        {
            if (_openPopups.Count == 0) return false;

            foreach (var popup in _openPopups)
            {
                if (popup == null || !popup.IsOpen) continue;
                var popupHwnd = GetPopupHwnd(popup);
                if (IsScreenPointInVisibleHwnd(popupHwnd, screenPx))
                    return true;

                if (popup.Child is FrameworkElement child && IsScreenPointInOpenChildPopup(child, screenPx))
                    return true;
            }
            return false;
        }

        internal static bool IsScreenPointInOpenPopupTree(Popup popup, Point screenPx)
        {
            if (popup == null || !popup.IsOpen || popup.Child == null) return false;
            if (PresentationSource.FromVisual(popup.Child) is HwndSource source
                && IsScreenPointInVisibleHwnd(source.Handle, screenPx))
            {
                return true;
            }
            return popup.Child is FrameworkElement child && IsScreenPointInOpenChildPopup(child, screenPx);
        }

        private static bool IsScreenPointInOpenChildPopup(FrameworkElement root, Point screenPx)
        {
            foreach (var childPopup in FindVisualChildren<Popup>(root))
            {
                if (!childPopup.IsOpen || childPopup.Child == null) continue;
                if (PresentationSource.FromVisual(childPopup.Child) is HwndSource source
                    && IsScreenPointInVisibleHwnd(source.Handle, screenPx))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsScreenPointInVisibleHwnd(IntPtr hwnd, Point screenPx)
        {
            if (hwnd == IntPtr.Zero) return false;
            var h = new HWND(hwnd);
            if (!PInvoke.IsWindow(h) || !PInvoke.IsWindowVisible(h)) return false;
            if (!PInvoke.GetWindowRect(h, out RECT rect)) return false;
            if (rect.right <= rect.left || rect.bottom <= rect.top) return false;
            return screenPx.X >= rect.left && screenPx.X < rect.right
                && screenPx.Y >= rect.top && screenPx.Y < rect.bottom;
        }

        public static void NotifyTopmostMaintained()
        {
            for (int i = 0; i < _activeInstances.Count; i++)
            {
                _activeInstances[i].OnOwnerActivated();
            }
        }

        public void OnTopmostSettingChanged()
        {
            var shouldBeTopmost = CheckShouldBeTopmost();

            if (_lastTopmostState != shouldBeTopmost)
            {
                _lastTopmostState = shouldBeTopmost;

                foreach (var popup in _openPopups)
                {
                    _hwndCache.Remove(popup);
                    FixPopupZOrder(popup);
                    if (popup.Child is FrameworkElement child)
                        FixChildPopups(child);
                }
            }
        }

        #endregion

        #region 核心：修复 Popup Z-Order

        private IntPtr GetPopupHwnd(Popup popup)
        {
            if (_hwndCache.TryGetValue(popup, out IntPtr cached) && PInvoke.IsWindow(new HWND(cached)))
            {
                return cached;
            }

            var source = PresentationSource.FromVisual(popup.Child) as HwndSource;
            if (source?.Handle == IntPtr.Zero || !PInvoke.IsWindow(new HWND(source.Handle)))
            {
                _hwndCache.Remove(popup);
                return IntPtr.Zero;
            }

            var hwnd = source.Handle;
            _hwndCache[popup] = hwnd;
            return hwnd;
        }

        private void FixPopupZOrder(Popup popup)
        {
            if (popup?.Child == null) return;

            try
            {
                var popupHwnd = GetPopupHwnd(popup);
                if (popupHwnd == IntPtr.Zero) return;

                var shouldBeTopmost = CheckShouldBeTopmost();
                ApplyPopupHwndZOrder(popupHwnd, shouldBeTopmost);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] FixPopupZOrder failed: {ex.Message}");
            }
        }

        internal void ApplyExternalPopupZOrder(Popup popup)
        {
            if (popup == null || !popup.IsOpen || popup.Child == null) return;
            try
            {
                if (PresentationSource.FromVisual(popup.Child) is HwndSource source
                    && source.Handle != IntPtr.Zero
                    && PInvoke.IsWindow(new HWND(source.Handle)))
                {
                    ApplyPopupHwndZOrder(source.Handle, CheckShouldBeTopmost());
                    if (popup.Child is FrameworkElement child)
                        FixChildPopups(child);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] ApplyExternalPopupZOrder failed: {ex.Message}");
            }
        }

        private void ApplyPopupHwndZOrder(IntPtr popupHwnd, bool shouldBeTopmost)
        {
            var hwnd = new HWND(popupHwnd);
            if (shouldBeTopmost)
            {
                // 只把 Popup 自己提升到 HWND_TOPMOST，绝不能再用 SetWindowPos(_ownerHwnd, popupHwnd)
                // 把主窗口拉上来——那样会立刻触发主窗口 WM_WINDOWPOSCHANGED → EnsureChromeWindowZOrderStack，
                // 导致 ScreenChromeWindow（及其全屏 #01000000 橡皮覆盖层）反手盖到刚刚打开的 Popup 上方。
                PInvoke.SetWindowPos(hwnd, new HWND(NativeWindowHelper.HWND_TOPMOST), 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                return;
            }

            int exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            if ((exStyle & NativeWindowHelper.WS_EX_TOPMOST) != 0)
            {
                PInvoke.SetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle & ~NativeWindowHelper.WS_EX_TOPMOST);
                PInvoke.SetWindowPos(hwnd, new HWND(NativeWindowHelper.HWND_NOTOPMOST), 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            }

            IntPtr anchorRaw = IntPtr.Zero;
            try { anchorRaw = GetHighestChromeHwnd?.Invoke() ?? IntPtr.Zero; }
            catch { anchorRaw = IntPtr.Zero; }
            if (anchorRaw == IntPtr.Zero || anchorRaw == popupHwnd || !PInvoke.IsWindow(new HWND(anchorRaw)))
                anchorRaw = _ownerHwnd;

            HWND insertAfter = HWND.Null; // HWND_TOP in non-topmost band
            if (anchorRaw != IntPtr.Zero && anchorRaw != popupHwnd && PInvoke.IsWindow(new HWND(anchorRaw)))
            {
                HWND prev = PInvoke.GetWindow(new HWND(anchorRaw), GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == hwnd) return;
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) == 0)
                {
                    insertAfter = prev;
                }
            }

            PInvoke.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
        }

        private void FixChildPopups(FrameworkElement root)
        {
            if (root == null) return;
            bool shouldBeTopmost = CheckShouldBeTopmost();

            try
            {
                foreach (var childPopup in FindVisualChildren<Popup>(root))
                {
                    if (childPopup.IsOpen && childPopup.Child != null)
                    {
                        var source = PresentationSource.FromVisual(childPopup.Child) as HwndSource;
                        if (source?.Handle != IntPtr.Zero && PInvoke.IsWindow(new HWND(source.Handle)))
                        {
                            ApplyPopupHwndZOrder(source.Handle, shouldBeTopmost);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] FixChildPopups failed: {ex.Message}");
            }
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) yield break;
            int childrenCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childrenCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T result) yield return result;
                foreach (var descendant in FindVisualChildren<T>(child))
                    yield return descendant;
            }
        }

        #endregion

        #region 清理

        public void Cleanup()
        {
            if (!_isInitialized) return;

            try
            {
                foreach (var popup in _registeredPopups)
                {
                    popup.Opened -= OnPopupOpened;
                    popup.Closed -= OnPopupClosed;
                }
                _registeredPopups.Clear();
                lock (_activeInstances)
                {
                    _activeInstances.Remove(this);
                }
                _hwndCache.Clear();
                foreach (var popup in _openPopups)
                    HudDiagnosticsRuntime.NotifyPopupClosed(popup);
                _openPopups.Clear();
                _activeInstances.Remove(this);
                _isInitialized = false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] Cleanup error: {ex.Message}");
            }
        }

        private bool _disposed = false;

        /// <summary>
        /// 释放资源，防止内存泄漏
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                Cleanup();
                _disposed = true;
            }
        }

        #endregion
    }
}
