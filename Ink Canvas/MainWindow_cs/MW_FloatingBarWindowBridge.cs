using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏拆窗后的桥接层。
    /// </summary>
    /// <remarks>
    /// 拆分的原则是「只搬视树，不动坐标」：
    /// - <see cref="ViewboxFloatingBar"/>.Margin 仍然是唯一的位置真值，单位和原点都不变
    ///   （相对 MainWindow 客户区）。所有既有定位、居中、折叠代码继续往它写。
    /// - <see cref="FloatingToolbarWindow"/> 的客户区与主窗口客户区逐像素重合，
    ///   因此窗口内坐标天然就是主窗口客户区坐标，Margin 不需要换算；窗口只在
    ///   主窗口移动/缩放/DPI 变化时重新对齐。
    /// - 元素的同名属性直通到新窗口，外部代码（ToolbarRegistry / 高亮 / 弹窗）不用改。
    /// </remarks>
    public partial class MainWindow
    {
        private FloatingToolbarWindow _floatingToolbarWindow;
        private DependencyPropertyDescriptor _mainWindowTopmostDescriptor;
        private EventHandler _mainWindowTopmostChangedHandler;
        private bool _floatingBarWindowHooksAttached;

        private HwndSource _ownerHwndSource;
        private bool _floatingBarZOrderGuardInstalled;
        private bool _floatingBarZOrderSynchronizing;
        private ZOrderWatcher _floatingBarZOrderWatcher;

        private DependencyPropertyDescriptor _floatingBarScaleXDescriptor;
        private DependencyPropertyDescriptor _floatingBarScaleYDescriptor;
        private EventHandler _floatingBarScaleChangedHandler;

        /// <summary>桥接层是否已经主动显示过工具栏窗口（用于过滤启动早期的主窗口 IsVisibleChanged）。</summary>
        private bool _floatingBarWindowShown;

        #region 视树直通

        internal FloatingToolbarWindow FloatingToolbarWindowInstance => _floatingToolbarWindow;

        /// <summary>调试页开关：工具栏窗口四周细线 + 中心圆点。</summary>
        internal void SetFloatingBarWindowDebugOverlay(bool enabled)
            => _floatingToolbarWindow?.SetDebugOverlayEnabled(enabled);

        internal Viewbox ViewboxFloatingBar => _floatingToolbarWindow?.ViewboxFloatingBar;

        internal ScaleTransform ViewboxFloatingBarScaleTransform => _floatingToolbarWindow?.ViewboxFloatingBarScaleTransform;

        internal Grid GridFloatingBarContainer => _floatingToolbarWindow?.GridFloatingBarContainer;

        internal Ink_Canvas.Controls.SpacingStackPanel StackPanelFloatingBarRoot => _floatingToolbarWindow?.StackPanelFloatingBarRoot;

        internal Border BorderFloatingBarMoveControls => _floatingToolbarWindow?.BorderFloatingBarMoveControls;

        internal Image FloatingbarHeadIconImg => _floatingToolbarWindow?.FloatingbarHeadIconImg;

        internal Border SelectionBGFloatingBar =>
            _selectionTrackedButton?.SelectionBackgroundElement;

        internal Border IndicatorBarFloatingBar =>
            _selectionTrackedButton?.SelectionIndicatorElement;

        #endregion

        /// <summary>创建工具栏窗口（不显示）。构造函数里调用，保证后续代码拿到的元素非空。</summary>
        internal void EnsureFloatingToolbarWindow()
        {
            if (_floatingToolbarWindow != null) return;

            _floatingToolbarWindow = new FloatingToolbarWindow(this);
            Controls.TapClickHelper.DisableStylusGestures(_floatingToolbarWindow);
            _floatingToolbarWindow.SetDebugOverlayEnabled(
                Settings.Advanced.IsFloatingBarWindowDebugOverlayEnabled);

            // 工具栏窗口自己维护「紧贴主窗口上方」的层级。交给 WindowTopmostManager
            // 统一置顶的话，主窗口每次激活重新置顶时都会把它压到画布下面。
            WindowTopmostManager.ExcludeWindow(_floatingToolbarWindow);

            AttachFloatingBarWindowHooks();
            StartFloatingBarZOrderWatchdog();
        }

        /// <summary>显示工具栏窗口。不激活主窗口，也不抢焦点。</summary>
        internal void ShowFloatingToolbarWindow()
        {
            EnsureFloatingToolbarWindow();
            bool ownerChanged = false;
            if (_floatingToolbarWindow.Visibility != Visibility.Visible)
            {
                // 设为主窗口的从属窗口：主窗口最小化/隐藏时自动跟走，层级也天然在主窗口之上。
                _floatingToolbarWindow.Owner = this;
                _floatingToolbarWindow.Topmost = Topmost;
                _floatingToolbarWindow.Show();
                ownerChanged = true;
            }

            _floatingToolbarWindow.SyncToOwnerBounds();
            if (ownerChanged)
                WindowTopmostManager.RestoreMainWindowZOrder(ownershipChanged: true);
            _floatingToolbarWindow.EnsureAboveOwner();
            SyncFloatingBarHostState();
            // 设置可能晚于窗口创建才加载，这里再同步一次调试描边开关。
            SetFloatingBarWindowDebugOverlay(Settings.Advanced.IsFloatingBarWindowDebugOverlayEnabled);
            _floatingBarWindowShown = true;
        }

        private void AttachFloatingBarWindowHooks()
        {
            if (_floatingBarWindowHooksAttached) return;
            _floatingBarWindowHooksAttached = true;

            // 窗口客户区跟随主窗口客户区；主窗口移动 / 尺寸变化 / DPI 变化都要重新对齐。
            LocationChanged += (s, e) => _floatingToolbarWindow?.OnOwnerGeometryChanged();
            SizeChanged += (s, e) => _floatingToolbarWindow?.OnOwnerGeometryChanged();
            DpiChanged += (s, e) => _floatingToolbarWindow?.OnOwnerGeometryChanged();

            // 工具栏尺寸/缩放变化后重新计算小窗几何：
            // 动画与拖动期间禁止 SizeChanged 触发重测和重排窗口，避免逐帧与动画抢同一个 HWND。
            ViewboxFloatingBar.SizeChanged += (s, e) =>
            {
                if (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching
                    || isDragDropInEffect || IsFloatingBarWindowSpringRunning)
                {
                    return;
                }
                InvalidateFloatingBarWindowMetrics();
            };
            _floatingToolbarWindow.SizeChanged += (s, e) =>
            {
                if (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching
                    || isDragDropInEffect || IsFloatingBarWindowSpringRunning)
                {
                    return;
                }
                ScheduleFloatingBarWindowGeometryUpdate();
            };
            if (ViewboxFloatingBarScaleTransform != null)
            {
                _floatingBarScaleXDescriptor = DependencyPropertyDescriptor.FromProperty(
                    ScaleTransform.ScaleXProperty, typeof(ScaleTransform));
                _floatingBarScaleYDescriptor = DependencyPropertyDescriptor.FromProperty(
                    ScaleTransform.ScaleYProperty, typeof(ScaleTransform));
                _floatingBarScaleChangedHandler = (s, e) => InvalidateFloatingBarWindowMetrics();
                _floatingBarScaleXDescriptor?.AddValueChanged(
                    ViewboxFloatingBarScaleTransform, _floatingBarScaleChangedHandler);
                _floatingBarScaleYDescriptor?.AddValueChanged(
                    ViewboxFloatingBarScaleTransform, _floatingBarScaleChangedHandler);
            }

            // 顶层层级跟着主窗口：主窗口置顶时工具栏也必须置顶。
            _mainWindowTopmostDescriptor = DependencyPropertyDescriptor.FromProperty(
                Window.TopmostProperty, typeof(Window));
            _mainWindowTopmostChangedHandler = (s, e) => SyncFloatingBarTopmost();
            _mainWindowTopmostDescriptor?.AddValueChanged(this, _mainWindowTopmostChangedHandler);

            // 主窗口的 Z 序变化（激活、原生置顶）不会经过上面的 DP 通知，
            // 必须直接监听窗口消息，把工具栏重新排回主窗口正上方。
            if (PresentationSource.FromVisual(this) is HwndSource)
            {
                InstallFloatingBarZOrderGuard();
            }
            else
            {
                SourceInitialized += (s, e) => InstallFloatingBarZOrderGuard();
            }

            // FloatingbarUIForInkReplay 仍留在主窗口（闲置迷你栏在它下面），
            // 它只负责描述整个浮动栏体系是否应该显示；命中能力由分层窗口的
            // 逐像素 alpha 决定，不再跟 IsHitTestVisible 联动（否则书写/手势期间
            // 任何一次误设都会让工具栏整块变成点击穿透）。
            FloatingbarUIForInkReplay.IsVisibleChanged += (s, e) => SyncFloatingBarHostState();

            // 鼠标移到工具栏上方、但 WPF 仍被主窗口某次失败交互的捕获占着时，先释放捕获。
            // 否则 Win32 捕获会把后续按下强行送回主窗口，工具栏看起来就是“一直点不动”。
            PreviewMouseMove += (s, e) => ReleaseStaleMouseCaptureOverFloatingBar();
            PreviewMouseDown += (s, e) => ReleaseStaleMouseCaptureOverFloatingBar();

            IsVisibleChanged += (s, e) =>
            {
                // 启动阶段主窗口 Show() 会先触发一次 IsVisibleChanged，
                // 那时还没定过位，直接 Show 会在屏幕左上角闪一下，所以只跟随后续变化。
                if (_floatingToolbarWindow == null || !_floatingBarWindowShown) return;
                if (IsVisible)
                {
                    _floatingToolbarWindow.Show();
                    _floatingToolbarWindow.EnsureAboveOwner();
                }
                else
                {
                    _floatingToolbarWindow.Hide();
                }
            };

            Closed += (s, e) => DisposeFloatingToolbarWindow();
        }

        private void SyncFloatingBarHostState()
        {
            if (_floatingToolbarWindow == null) return;

            // 只同步显隐。隐藏后窗口内容 alpha=0，系统自然把点击/触摸让给画布；
            // 不能再额外整窗改成穿透，否则一旦某条恢复路径漏掉，工具栏会永久点不到。
            _floatingToolbarWindow.ContentHost.Visibility =
                FloatingbarUIForInkReplay.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 指针在工具栏上方、但没有真实按键按下时，释放 WPF 残留的鼠标捕获。
        /// <para>WPF 的 <see cref="Mouse"/> 捕获是进程级的：主窗口某次画布交互如果丢了 Up，
        /// 捕获会一直留在主窗口，之后所有按下（含工具栏上的）都被送回主窗口。
        /// 物理左键已松开就说明当前没有真实拖动，保留捕获只会让工具栏永久失灵。</para>
        /// </summary>
        internal void ReleaseStaleMouseCaptureOverFloatingBar()
        {
            bool hasMouseCapture = Mouse.Captured != null;
            bool hasStylusCapture = Stylus.Captured != null;
            if (!hasMouseCapture && !hasStylusCapture) return;

            const int VK_LBUTTON = 0x01;
            if ((RawGetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0) return;
            var currentStylus = Stylus.CurrentStylusDevice;
            if (currentStylus != null && !currentStylus.InAir) return;
            if (!RawGetCursorPos(out var cursor)) return;
            if (!IsRawScreenOverFloatingToolbarWindow(cursor.X, cursor.Y)) return;

            var captured = Mouse.Captured ?? (IInputElement)Stylus.Captured;
            LogHelper.WriteLogToFile(
                $"[工具栏] 悬停释放遗留捕获 captured={captured?.GetType().Name}",
                LogHelper.LogType.Trace);
            if (hasStylusCapture) Stylus.Capture(null);
            if (hasMouseCapture) Mouse.Capture(null);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
        private static extern short RawGetAsyncKeyState(int vKey);

        private void SyncFloatingBarTopmost()
        {
            if (_screenChromeWindow != null)
                _screenChromeWindow.Topmost = Topmost;
            if (_drawingCursorWindow != null)
                _drawingCursorWindow.Topmost = Topmost;
            if (_leftSidePanelChromeWindow != null)
                _leftSidePanelChromeWindow.Topmost = Topmost;
            if (_rightSidePanelChromeWindow != null)
                _rightSidePanelChromeWindow.Topmost = Topmost;
            if (_floatingToolbarWindow != null)
                _floatingToolbarWindow.Topmost = Topmost;

            EnsureChromeWindowZOrderStack();
        }

        /// <summary>监听主窗口的窗口消息，捕获激活 / 原生置顶导致的 Z 序变化。</summary>
        private void InstallFloatingBarZOrderGuard()
        {
            if (_floatingBarZOrderGuardInstalled) return;
            if (PresentationSource.FromVisual(this) is not HwndSource source) return;

            _ownerHwndSource = source;
            _ownerHwndSource.AddHook(FloatingBarOwnerZOrderHook);
            _floatingBarZOrderGuardInstalled = true;
        }

        private IntPtr FloatingBarOwnerZOrderHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_ACTIVATE = 0x0006;
            const int WM_WINDOWPOSCHANGED = 0x0047;

            bool activating = msg == WM_ACTIVATE && ((long)wParam & 0xFFFF) != 0;
            if (activating || msg == WM_WINDOWPOSCHANGED)
            {
                if (!_floatingBarZOrderSynchronizing
                    && _floatingToolbarWindow?.IsZOrderAboveOwner() != true)
                {
                    SynchronizeFloatingBarZOrderSynchronously();
                }
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// 必须在当前窗口消息内完成修复。排到 Dispatcher 下一轮会让错误的层序
        /// 被合成器先呈现一帧，再看到工具栏闪回主窗口上方。
        /// </summary>
        private void SynchronizeFloatingBarZOrderSynchronously()
        {
            _floatingBarZOrderSynchronizing = true;
            try
            {
                bool restoredByManager = WindowTopmostManager.RestoreMainWindowZOrder();
                if (!restoredByManager
                    && _floatingToolbarWindow?.IsZOrderAboveOwner() != true)
                {
                    EnsureChromeWindowZOrderStack();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[浮动工具栏] 同步修复 Z 序失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
            finally
            {
                _floatingBarZOrderSynchronizing = false;
            }
        }

        /// <summary>
        /// 低频兜底巡检：主窗口一旦真的把工具栏压回下面，就立刻修回并记一条日志。
        /// 平时只读 Z 序，不改变任何状态。
        /// </summary>
        private void StartFloatingBarZOrderWatchdog()
        {
            if (_floatingBarZOrderWatcher != null) return;

            // 事件驱动：前台窗口变化或 Z 序重排时立刻校验工具栏层级，
            // 不再用 400ms 定时器轮询。回调已在 UI 线程且同一轮事件会合并。
            _floatingBarZOrderWatcher = new ZOrderWatcher(Dispatcher,
                () => _floatingToolbarWindow?.VerifyZOrderAboveOwner());
            _floatingBarZOrderWatcher.Start();
        }

        private void DisposeFloatingToolbarWindow()
        {
            if (_floatingToolbarWindow == null) return;
            UnhookFloatingBarHighlightRefresh();

            if (_mainWindowTopmostDescriptor != null && _mainWindowTopmostChangedHandler != null)
            {
                _mainWindowTopmostDescriptor.RemoveValueChanged(this, _mainWindowTopmostChangedHandler);
            }
            _mainWindowTopmostDescriptor = null;
            _mainWindowTopmostChangedHandler = null;

            if (ViewboxFloatingBarScaleTransform != null && _floatingBarScaleChangedHandler != null)
            {
                _floatingBarScaleXDescriptor?.RemoveValueChanged(
                    ViewboxFloatingBarScaleTransform, _floatingBarScaleChangedHandler);
                _floatingBarScaleYDescriptor?.RemoveValueChanged(
                    ViewboxFloatingBarScaleTransform, _floatingBarScaleChangedHandler);
            }
            _floatingBarScaleXDescriptor = null;
            _floatingBarScaleYDescriptor = null;
            _floatingBarScaleChangedHandler = null;

            if (_floatingBarZOrderGuardInstalled && _ownerHwndSource != null)
            {
                _ownerHwndSource.RemoveHook(FloatingBarOwnerZOrderHook);
            }
            _floatingBarZOrderGuardInstalled = false;
            _ownerHwndSource = null;

            _floatingBarZOrderWatcher?.Dispose();
            _floatingBarZOrderWatcher = null;

            try
            {
                _floatingToolbarWindow.Close();
            }
            catch
            {
                // 关窗期间的异常不该影响主窗口退出流程
            }

            _floatingToolbarWindow = null;
            _floatingBarWindowHooksAttached = false;
        }

        /// <summary>
        /// 量出浮动栏在 MainWindow 客户区坐标系下的包围盒（DIP，与 Margin 同一坐标系）。
        /// </summary>
        /// <remarks>
        /// 小窗模式下工具栏的可视坐标不再等于主窗口坐标，位置真值改为
        /// <see cref="FloatingBarTargetMargin"/>；这里直接用目标位置 + 缩放后的尺寸，
        /// 不再通过屏幕坐标反算。
        /// </remarks>
        internal Rect GetFloatingBarBoundsInMainWindow()
        {
            var viewbox = ViewboxFloatingBar;
            if (viewbox == null) return Rect.Empty;

            var width = GetFloatingBarScaledWidth();
            var height = GetFloatingBarScaledHeight();
            if (width <= 0 || height <= 0) return Rect.Empty;

            var margin = FloatingBarTargetMargin;
            return new Rect(margin.Left, margin.Top, width, height);
        }

        #region 拖动转发（子窗口事件 → 主窗口既有拖动逻辑）

        /// <summary>
        /// 工具栏窗口内的鼠标坐标 → 主窗口客户区坐标（DIP）。
        /// 小窗模式下两者不再重合，拖动/落位逻辑仍统一使用主窗口坐标系。
        /// </summary>
        internal Point ToOwnerPoint(MouseEventArgs e)
        {
            var local = e.GetPosition(null);
            if (_floatingToolbarWindow == null) return local;

            try
            {
                var windowOrigin = _floatingToolbarWindow.PointToScreen(new Point(0, 0));
                var ownerOrigin = PointToScreen(new Point(0, 0));
                var dpi = VisualTreeHelper.GetDpi(this);
                return new Point(
                    local.X + (windowOrigin.X - ownerOrigin.X) / dpi.DpiScaleX,
                    local.Y + (windowOrigin.Y - ownerOrigin.Y) / dpi.DpiScaleY);
            }
            catch
            {
                return local;
            }
        }

        /// <summary>
        /// 工具栏窗口内的指针位置 → 屏幕物理像素。
        /// 拖动只按这个坐标的增量平移窗口，和布局坐标系（DIP）彻底解耦，换 DPI/缩放都不会漂。
        /// </summary>
        internal Point? ToScreenPixels(MouseEventArgs e)
        {
            if (_floatingToolbarWindow == null) return null;

            try { return _floatingToolbarWindow.PointToScreen(e.GetPosition(_floatingToolbarWindow)); }
            catch { return null; }
        }

        internal Point ToOwnerPoint(TouchEventArgs e)
        {
            var local = e.GetTouchPoint(null).Position;
            if (_floatingToolbarWindow == null) return local;

            try
            {
                var windowOrigin = _floatingToolbarWindow.PointToScreen(new Point(0, 0));
                var ownerOrigin = PointToScreen(new Point(0, 0));
                var dpi = VisualTreeHelper.GetDpi(this);
                return new Point(
                    local.X + (windowOrigin.X - ownerOrigin.X) / dpi.DpiScaleX,
                    local.Y + (windowOrigin.Y - ownerOrigin.Y) / dpi.DpiScaleY);
            }
            catch
            {
                return local;
            }
        }

        internal bool TryToOwnerPointFromScreenPixels(Point screenPixel, out Point ownerPoint)
        {
            ownerPoint = default;
            try
            {
                var ownerOrigin = PointToScreen(new Point(0, 0));
                var dpi = VisualTreeHelper.GetDpi(this);
                ownerPoint = new Point(
                    (screenPixel.X - ownerOrigin.X) / dpi.DpiScaleX,
                    (screenPixel.Y - ownerOrigin.Y) / dpi.DpiScaleY);
                return double.IsFinite(ownerPoint.X) && double.IsFinite(ownerPoint.Y);
            }
            catch
            {
                return false;
            }
        }

        internal Point? ToScreenPixels(TouchEventArgs e)
        {
            if (_floatingToolbarWindow == null) return null;

            try
            {
                var local = e.GetTouchPoint(_floatingToolbarWindow).Position;
                return _floatingToolbarWindow.PointToScreen(local);
            }
            catch
            {
                return null;
            }
        }

        internal void HandleFloatingBarHeadMouseDown(Point pointer, Point? screenPx)
            => BeginFloatingBarDrag(pointer, screenPx);

        internal void HandleFloatingBarHeadMouseMove(MouseEventArgs e)
            => HandleFloatingBarHeadPointerMove(ToOwnerPoint(e), ToScreenPixels(e));

        internal void HandleFloatingBarHeadPointerMove(Point pointer, Point? screenPx)
            => DragFloatingBarTo(pointer, screenPx);

        internal void HandleFloatingBarHeadMouseUp(MouseButtonEventArgs e)
            => HandleFloatingBarHeadPointerUp(ToOwnerPoint(e));

        internal void HandleFloatingBarHeadPointerUp(Point pointer)
            => EndFloatingBarDrag(pointer);

        internal void HandleFloatingBarHeadClick()
            => EndFloatingBarDrag(null);

        /// <summary>拖动被系统打断时的收尾：只复位状态，不触发点击语义。</summary>
        internal void CancelFloatingBarHeadDrag()
        {
            isDragDropInEffect = false;
            GridForFloatingBarDraging.Visibility = Visibility.Collapsed;
            EndFloatingBarWindowDragTracking();
        }

        #endregion
    }
}
