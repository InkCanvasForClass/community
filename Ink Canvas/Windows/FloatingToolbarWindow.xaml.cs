using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.Pointer;
using Windows.Win32.UI.WindowsAndMessaging;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 浮动工具栏的承载窗口（小窗）。
    /// </summary>
    /// <remarks>
    /// 这个窗口做四件事：
    /// 1. 把工具栏可视树从 MainWindow 里搬出来，让它不再参与主窗口布局；
    /// 2. 窗口只覆盖工具栏附近的区域（长边 = 2 倍工具栏、短边 = 工具栏厚度，垂直工具栏宽高互换），
    ///    以拖动把手为中心跟随目标位置移动；
    /// 3. 窗口内 Viewbox 的 Margin 是固定锚点，真正的位置真值在主窗口的
    ///    <c>FloatingBarTargetMargin</c>（主窗口客户区 DIP），由它换算窗口屏幕矩形；
    /// 4. 空白像素的穿透完全交给分层窗口的逐像素 alpha：本窗口是 AllowsTransparency
    ///    分层窗，alpha=0 的像素由系统直接判给下层窗口，和 Inkeys 的做法一致。
    ///    这里**不能**再自绘 WM_NCHITTEST 返回 HTTRANSPARENT —— 那是按逻辑视树判定，
    ///    和真正上屏的像素不是同一份真值，动画/脏区期间会出现"看得见却点不到、
    ///    看不见却挡住书写"的错位。
    ///
    /// 长边取历史最大值：展开动作先有足够的窗口空间再播动画，避免动画过程中被窗口边界裁掉。
    /// 弹菜单走独立的 Popup 窗口，不受本窗口高度限制。
    /// </remarks>
    public partial class FloatingToolbarWindow : Helpers.PerformanceTransparentWin
    {
        /// <summary>
        /// 鼠标 / 回退触摸移动的合并调度优先级：必须严格低于 <see cref="DispatcherPriority.Input"/>，
        /// 确保同一轮已排队的输入事件先合并完再执行 <c>SetWindowPos</c>，避免在排队的 WISP 触控包之间
        /// 插队移窗导致后续包用新窗口位置做 <c>ClientToScreen</c> 产生反馈振荡。
        /// </summary>
        internal const DispatcherPriority HeadPointerMoveCoalescePriority = DispatcherPriority.Background;

        /// <summary>
        /// Win8+（含 Win10/11）才具备 <c>WM_POINTER*</c> 与 <c>GetPointerInfo</c>；
        /// Win7 上保持 false，避免调用不存在的 user32 导出，由 RawInput / 回退路径接管。
        /// </summary>
        internal static bool IsPointerInputSupported { get; } = ProbePointerInputSupport();

        private readonly MainWindow _owner;

        /// <summary>头部已按下、正在等 MouseUp 的拖动会话。</summary>
        private bool _dragSession;
        private bool _headDragStarted;
        private Point _headPointerDownOwner;
        private Point? _headPointerDownScreen;
        private bool _touchDragSession;
        private bool _touchDragStarted;
        private int _activeTouchId = -1;
        private TouchDevice _activeTouchDevice;
        private long _suppressPromotedMouseUntil;

        private bool _pointerMoveDispatchQueued;
        private bool _pointerMovePending;
        private Point _pendingPointerOwner;
        private Point? _pendingPointerScreen;
        private readonly FloatingBarPointerDragTracker _directDragTracker = new();

        /// <summary>拖动把手是否正由本窗口直接驱动（供主窗口旧鼠标兜底事件屏蔽干扰）。</summary>
        internal bool IsDirectHeadDragActive =>
            _directDragTracker.IsActive || _touchDragSession || _dragSession;

        /// <summary>Z 序丢失日志的节流，避免巡检每 400ms 刷一条。</summary>
        private const long ZOrderWarningIntervalMs = 5000;
        private long _lastZOrderWarningTick;

        private ClickThroughShadowWindow _floatingBarShadowWindow;
        private bool _floatingBarShadowEnabled;
        private double _floatingBarShadowSize = 16;
        private bool _floatingBarShadowUpdatePending;
        private bool _floatingBarShadowLayoutSynced;
        private ulong _floatingBarShadowLayoutHash;
        private readonly List<ClickThroughShadowRoundedRect> _floatingBarShadowSilhouettes = new();
        private DependencyPropertyDescriptor _floatingBarOpacityDescriptor;
        private EventHandler _floatingBarOpacityChangedHandler;

        internal FloatingToolbarWindow(MainWindow owner) : base(preferChromeRendering: false)
        {
            _owner = owner;

            InitializeComponent();

            // 首帧由主窗口按落位结果摆放，先把窗口藏到屏幕外，避免在左上角闪一下。
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;

            // 拆分前，点在工具栏上的按下事件会冒泡到主窗口的 PreviewMouseDown，
            // 用来收起快捷面板。现在工具栏在别的窗口里，显式转发一次保持原语义。
            RootGrid.PreviewMouseDown += (s, e) => _owner.HandleAutoCollapseOnMouseDown(e);
            RootGrid.MouseMove += RootGrid_MouseMove;
            RootGrid.MouseUp += RootGrid_MouseUp;
            PreviewMouseMove += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();
            PreviewMouseUp += (s, e) => _owner.NotifyRawChromeMouseIdleOrMoved();
            RootGrid.LostMouseCapture += RootGrid_LostMouseCapture;

            BorderFloatingBarMoveControls.TouchDown += SymbolIconEmoji_TouchDown;
            RootGrid.TouchMove += RootGrid_TouchMove;
            RootGrid.TouchUp += RootGrid_TouchUp;
            RootGrid.LostTouchCapture += RootGrid_LostTouchCapture;

            // 新的接触落在工具栏上时，先清掉别的窗口遗留的鼠标捕获。
            // 否则 WPF 的全局 MouseDevice 仍被旧捕获占着，触摸提升出来的鼠标事件
            // 会被路由到那个元素，表现就是“点几次之后工具栏彻底没反应”。
            PreviewTouchDown += (s, e) => ReleaseForeignMouseCapture();
            PreviewStylusDown += (s, e) => ReleaseForeignMouseCapture();
            PreviewMouseDown += (s, e) => ReleaseForeignMouseCapture();

            // 菜单/弹层在外部按下的一刻收起。
            PreviewTouchDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            PreviewStylusDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);
            PreviewMouseDown += (s, e) => _owner.DismissSubPanelsOnOutsidePress(e.OriginalSource);

            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) CancelActiveDirectDrag();
                UpdateFloatingBarShadowVisibility();
            };
            LocationChanged += (s, e) => SyncFloatingBarShadowBounds();
            SizeChanged += (s, e) =>
            {
                SyncFloatingBarShadowBounds();
                ScheduleFloatingBarShadowVisualUpdate();
            };
            DpiChanged += (s, e) =>
            {
                SyncFloatingBarShadowBounds();
                ScheduleFloatingBarShadowVisualUpdate();
            };
            ContentHost.IsVisibleChanged += (s, e) => UpdateFloatingBarShadowVisibility();
            ViewboxFloatingBar.IsVisibleChanged += (s, e) => UpdateFloatingBarShadowVisibility();
            StackPanelFloatingBarRoot.IsVisibleChanged += (s, e) => UpdateFloatingBarShadowVisibility();
            StackPanelFloatingBarRoot.LayoutUpdated += OnFloatingBarShadowLayoutUpdated;
            Closed += (s, e) =>
            {
                CancelActiveDirectDrag();
                DisposeFloatingBarShadowWindow();
            };

            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var handle = new HWND(new WindowInteropHelper(this).Handle);

            // 不抢焦点、不进 Alt+Tab。Inkeys 的同款做法：没有 WM_MOUSEACTIVATE，
            // 完全靠窗口样式把激活这件事排除掉。
            int exStyle = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(handle,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE | (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);

            if (HwndSource.FromHwnd(handle) is HwndSource source)
            {
                source.AddHook(WindowProc);
            }

            AttachFloatingBarShadowOpacityHooks();
            EnsureFloatingBarShadowWindow();
            SyncFloatingBarShadowBounds();
            UpdateFloatingBarShadowVisibility();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public WinPoint Reserved;
            public WinPoint MaxSize;
            public WinPoint MaxPosition;
            public WinPoint MinTrackSize;
            public WinPoint MaxTrackSize;
        }

        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_CANCELMODE = 0x001F;
            const int WM_GETMINMAXINFO = 0x0024;
            const int WM_LBUTTONDOWN = 0x0201;
            const int WM_TOUCH = 0x0240;
            const int WM_POINTERUPDATE = 0x0245;
            const int WM_POINTERDOWN = 0x0246;
            const int WM_POINTERUP = 0x0247;
            const int WM_POINTERCAPTURECHANGED = 0x024C;

            // 其它窗口（通常是主窗口的画布）遗留了 Win32 鼠标捕获时，触摸/笔虽然
            // 仍会按像素命中送到本窗口，但 WPF 提升出来的鼠标会被旧捕获劫走。
            // 新接触到达本窗口即说明旧交互已经结束，直接释放，和 Inkeys 的
            // “新主接触取消旧路由”一致。只释放不属于本窗口的捕获。
            if (msg == WM_LBUTTONDOWN || msg == WM_TOUCH || msg == WM_POINTERDOWN)
            {
                var capture = GetCapture();
                if (capture != IntPtr.Zero && capture != hwnd)
                {
                    ReleaseCapture();
                }
            }

            if (msg == WM_CANCELMODE)
            {
                CancelActiveDirectDrag();
                return IntPtr.Zero;
            }

            if (IsPointerInputSupported
                && (msg == WM_POINTERDOWN
                    || msg == WM_POINTERUPDATE
                    || msg == WM_POINTERUP
                    || msg == WM_POINTERCAPTURECHANGED))
            {
                if (TryHandleWin32PointerMessage(msg, wParam, lParam))
                {
                    handled = true;
                    return IntPtr.Zero;
                }
            }

            // 解除 Win32 对窗口尺寸的单屏限制（物理像素），否则 SetWindowPos 会被系统夹回一屏。
            // 注意这不会解除 WPF 自身的布局宽度上限：窗口比「最大化屏幕宽度 + 边框」更宽时，
            // 超出部分的内容仍会被布局裁剪，所以调用方的窗口长边必须限制在该上限以内。
            if (msg == WM_GETMINMAXINFO)
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                info.MaxSize.X = 30000;
                info.MaxSize.Y = 30000;
                info.MaxTrackSize.X = 30000;
                info.MaxTrackSize.Y = 30000;
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            // 命中/穿透不在这里处理：分层窗口由系统按上屏像素的 alpha 逐像素判定，
            // alpha=0 处自动穿透给下层窗口（含其它进程）。自绘 WM_NCHITTEST 会引入
            // "逻辑视树"和"已上屏像素"两份真值的偏差，正是脏区触摸错位的来源。
            return IntPtr.Zero;
        }

        private static bool ProbePointerInputSupport()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2))
                return false;

            try
            {
                if (NativeLibrary.TryLoad("user32.dll", out IntPtr user32))
                {
                    try
                    {
                        return NativeLibrary.TryGetExport(user32, "GetPointerInfo", out _);
                    }
                    finally
                    {
                        NativeLibrary.Free(user32);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }

            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryGetWin32PointerInfo(uint pointerId, out POINTER_INFO info)
        {
            info = default;
            return PInvoke.GetPointerInfo(pointerId, out info);
        }

        private bool TryHandleWin32PointerMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            const int WM_POINTERUPDATE = 0x0245;
            const int WM_POINTERDOWN = 0x0246;
            const int WM_POINTERUP = 0x0247;
            const int WM_POINTERCAPTURECHANGED = 0x024C;

            uint pointerId = (uint)(wParam.ToInt64() & 0xFFFF);

            if (msg == WM_POINTERDOWN)
            {
                if (!TryGetWin32PointerInfo(pointerId, out var info))
                    return false;

                if (info.pointerType != POINTER_INPUT_TYPE.PT_TOUCH
                    && info.pointerType != POINTER_INPUT_TYPE.PT_PEN)
                {
                    return false;
                }

                if ((info.pointerFlags & POINTER_FLAGS.POINTER_FLAG_INCONTACT) == 0)
                    return false;

                if (info.pointerType == POINTER_INPUT_TYPE.PT_PEN
                    && (info.pointerFlags & POINTER_FLAGS.POINTER_FLAG_FIRSTBUTTON) == 0)
                {
                    return false;
                }

                Point screenPx = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                    info.ptPixelLocationRaw.X,
                    info.ptPixelLocationRaw.Y,
                    info.ptPixelLocation.X,
                    info.ptPixelLocation.Y,
                    lParam,
                    hasPointerInfo: true);

                return TryBeginDirectPointerDrag(
                    FloatingBarDirectDragSource.Win32Pointer,
                    pointerId,
                    screenPx);
            }

            if (!_directDragTracker.IsActive
                || _directDragTracker.Source != FloatingBarDirectDragSource.Win32Pointer
                || _directDragTracker.ContactId != pointerId)
            {
                return false;
            }

            if (msg == WM_POINTERCAPTURECHANGED)
            {
                EndDirectPointerDrag(
                    FloatingBarDirectDragSource.Win32Pointer,
                    pointerId,
                    screenPx: null,
                    canceled: true);
                return true;
            }

            bool hasInfo = TryGetWin32PointerInfo(pointerId, out var updateInfo);
            bool canceled = hasInfo && (updateInfo.pointerFlags & POINTER_FLAGS.POINTER_FLAG_CANCELED) != 0;

            if (msg == WM_POINTERUPDATE)
            {
                if (canceled)
                {
                    EndDirectPointerDrag(
                        FloatingBarDirectDragSource.Win32Pointer,
                        pointerId,
                        screenPx: null,
                        canceled: true);
                    return true;
                }

                // 悬停帧（未接触）不驱动拖动
                if (hasInfo && (updateInfo.pointerFlags & POINTER_FLAGS.POINTER_FLAG_INCONTACT) == 0)
                    return true;

                Point screenPx = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                    hasInfo ? updateInfo.ptPixelLocationRaw.X : 0,
                    hasInfo ? updateInfo.ptPixelLocationRaw.Y : 0,
                    hasInfo ? updateInfo.ptPixelLocation.X : 0,
                    hasInfo ? updateInfo.ptPixelLocation.Y : 0,
                    lParam,
                    hasPointerInfo: hasInfo);

                UpdateDirectPointerDrag(
                    FloatingBarDirectDragSource.Win32Pointer,
                    pointerId,
                    screenPx);
                return true;
            }

            if (msg == WM_POINTERUP)
            {
                Point screenPx = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                    hasInfo ? updateInfo.ptPixelLocationRaw.X : 0,
                    hasInfo ? updateInfo.ptPixelLocationRaw.Y : 0,
                    hasInfo ? updateInfo.ptPixelLocation.X : 0,
                    hasInfo ? updateInfo.ptPixelLocation.Y : 0,
                    lParam,
                    hasPointerInfo: hasInfo);

                EndDirectPointerDrag(
                    FloatingBarDirectDragSource.Win32Pointer,
                    pointerId,
                    screenPx,
                    canceled);
                return true;
            }

            return false;
        }

        internal bool TryBeginDirectPointerDrag(
            FloatingBarDirectDragSource source,
            long contactId,
            Point screenPx)
        {
            if (_directDragTracker.IsActive) return false;
            if (!IsScreenPointOnDragHandle(screenPx)) return false;
            if (!_owner.TryToOwnerPointFromScreenPixels(screenPx, out Point ownerDip)) return false;

            // 若极少数情况下 WPF WISP TouchDown 抢先于 WM_POINTERDOWN / RawInput 到达，
            // 在此接管并清理旧 WISP 会话，确保整段拖动只走绝对屏幕像素路径。
            if (_touchDragSession)
            {
                AbortFallbackTouchSessionForDirectTakeover();
            }

            ReleaseForeignMouseCapture();
            _owner.DismissSubPanelsOnOutsidePress(BorderFloatingBarMoveControls);

            if (!_directDragTracker.TryBegin(source, contactId, screenPx, ownerDip, Environment.TickCount64))
                return false;

            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.MotionTrace(
                $"把手指针按下 source={source} id={contactId} drag=false " +
                $"speed={Ink_Canvas.Helpers.AnimationSpeed.Multiplier:0.##}x");
            return true;
        }

        internal bool UpdateDirectPointerDrag(
            FloatingBarDirectDragSource source,
            long contactId,
            Point screenPx)
        {
            if (!_directDragTracker.IsActive
                || _directDragTracker.Source != source
                || _directDragTracker.ContactId != contactId)
            {
                return false;
            }

            if (!_owner.TryToOwnerPointFromScreenPixels(screenPx, out Point ownerDip))
                return true;

            if (!_directDragTracker.TryUpdate(
                    source,
                    contactId,
                    screenPx,
                    ownerDip,
                    SystemParameters.MinimumHorizontalDragDistance,
                    SystemParameters.MinimumVerticalDragDistance,
                    Environment.TickCount64,
                    out bool startedNow,
                    out Point beginOwnerDip,
                    out Point beginScreenPx,
                    out bool shouldMove))
            {
                return false;
            }

            if (startedNow)
            {
                _owner.HandleFloatingBarHeadMouseDown(beginOwnerDip, beginScreenPx);
            }

            if (shouldMove)
            {
                _owner.HandleFloatingBarHeadPointerMove(ownerDip, screenPx);
            }

            return true;
        }

        internal bool EndDirectPointerDrag(
            FloatingBarDirectDragSource source,
            long contactId,
            Point? screenPx,
            bool canceled = false)
        {
            Point? ownerDip = null;
            if (screenPx.HasValue && _owner.TryToOwnerPointFromScreenPixels(screenPx.Value, out Point mapped))
            {
                ownerDip = mapped;
            }

            if (!_directDragTracker.TryEnd(
                    source,
                    contactId,
                    screenPx,
                    ownerDip,
                    canceled,
                    Environment.TickCount64,
                    out bool wasDragStarted,
                    out Point finalOwnerDip,
                    out Point finalScreenPx))
            {
                return false;
            }

            if (canceled)
            {
                if (wasDragStarted)
                    _owner.CancelFloatingBarHeadDrag();
                return true;
            }

            if (wasDragStarted)
            {
                _owner.HandleFloatingBarHeadPointerMove(finalOwnerDip, finalScreenPx);
                _owner.HandleFloatingBarHeadPointerUp(finalOwnerDip);
            }
            else
            {
                _owner.HandleFloatingBarHeadClick();
            }

            return true;
        }

        internal void CancelActiveDirectDrag()
        {
            if (_directDragTracker.Cancel(Environment.TickCount64, out bool wasDragStarted)
                && wasDragStarted)
            {
                _owner.CancelFloatingBarHeadDrag();
            }
        }

        private bool IsScreenPointOnDragHandle(Point screenPx)
        {
            if (!IsLoaded || !IsVisible || RootGrid == null
                || BorderFloatingBarMoveControls == null || !BorderFloatingBarMoveControls.IsVisible)
            {
                return false;
            }

            try
            {
                Point localPoint = RootGrid.PointFromScreen(screenPx);
                HitTestResult hit = VisualTreeHelper.HitTest(RootGrid, localPoint);
                return hit?.VisualHit != null
                    && IsDescendantOrSelf(hit.VisualHit, BorderFloatingBarMoveControls);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsDescendantOrSelf(DependencyObject element, DependencyObject ancestor)
        {
            int guard = 0;
            while (element != null && guard++ < 256)
            {
                if (ReferenceEquals(element, ancestor)) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private void AbortFallbackTouchSessionForDirectTakeover()
        {
            int previousTouchId = _activeTouchId;
            bool wasStarted = _touchDragStarted;
            var device = _activeTouchDevice;

            _touchDragSession = false;
            _touchDragStarted = false;
            _activeTouchId = -1;
            _activeTouchDevice = null;
            ClearPendingHeadPointerMove();

            if (previousTouchId >= 0)
            {
                _directDragTracker.MarkSuppressedWpfTouchDevice(previousTouchId);
            }

            if (device != null)
            {
                try { RootGrid.ReleaseTouchCapture(device); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }

            if (wasStarted)
            {
                _owner.CancelFloatingBarHeadDrag();
            }
        }


        /// <summary>调试描边开关：窗口四周细线 + 中心圆点。</summary>
        private bool _debugOverlayEnabled;

        internal void SetDebugOverlayEnabled(bool enabled)
        {
            if (_debugOverlayEnabled == enabled
                && DebugWindowBorder != null
                && DebugWindowBorder.Visibility == (enabled ? Visibility.Visible : Visibility.Collapsed))
            {
                return;
            }

            _debugOverlayEnabled = enabled;
            var visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (DebugWindowBorder != null) DebugWindowBorder.Visibility = visibility;
            if (DebugCenterMarker != null) DebugCenterMarker.Visibility = visibility;
            Helpers.LogHelper.WriteLogToFile(
                $"[BarGeo] overlay enabled={enabled} border={DebugWindowBorder?.Visibility} marker={DebugCenterMarker?.Visibility}",
                Helpers.LogHelper.LogType.Trace);
        }

        /// <summary>调试圆点的位置（窗口坐标 DIP），标在拖动把手的锚点上。</summary>
        internal void SetDebugAnchor(double x, double y)
        {
            if (DebugCenterMarker == null) return;
            const double radius = 12; // 与 XAML 里 Width/Height=24 对应
            DebugCenterMarker.Margin = new Thickness(x - radius, y - radius, 0, 0);
        }

        /// <summary>当前客户区宽度（DIP）。WPF/系统可能把窗口截到上限，调用方要按它算锚点。</summary>
        internal double ClientWidth => ActualWidth > 0 && !double.IsNaN(ActualWidth) ? ActualWidth : Width;

        internal double ClientHeight => ActualHeight > 0 && !double.IsNaN(ActualHeight) ? ActualHeight : Height;

        private double _lastDipWidth = double.NaN;
        private double _lastDipHeight = double.NaN;

        /// <summary>申请窗口尺寸（DIP）。返回值表示尺寸是否真的发生了变化。</summary>
        internal bool SetBarWindowSize(double width, double height)
        {
            bool changed = false;
            if (width > 0 && !double.IsNaN(width) && !double.IsInfinity(width)
                && (double.IsNaN(_lastDipWidth) || Math.Abs(_lastDipWidth - width) > 0.01))
            {
                _lastDipWidth = width;
                Width = width;
                changed = true;
            }

            if (height > 0 && !double.IsNaN(height) && !double.IsInfinity(height)
                && (double.IsNaN(_lastDipHeight) || Math.Abs(_lastDipHeight - height) > 0.01))
            {
                _lastDipHeight = height;
                Height = height;
                changed = true;
            }

            if (changed)
                ScheduleFloatingBarShadowVisualUpdate();
            return changed;
        }

        private int _lastWindowX = int.MinValue;
        private int _lastWindowY;

        /// <summary>
        /// 显式指定内容尺寸（DIP），让工具栏摆放区铺满整个窗口。
        /// RootGrid 是 Canvas（不裁剪子元素），真正承载布局的是 ContentHost；
        /// 两者都按申请的窗口尺寸设置，内容就能越过 WPF 的布局槽上限正常渲染。
        /// </summary>
        internal void SetBarContentSize(double width, double height)
        {
            if (RootGrid == null) return;
            if (width > 0 && !double.IsNaN(width)) RootGrid.Width = width;
            if (height > 0 && !double.IsNaN(height)) RootGrid.Height = height;
            if (ContentHost == null) return;
            if (width > 0 && !double.IsNaN(width)) ContentHost.Width = width;
            if (height > 0 && !double.IsNaN(height)) ContentHost.Height = height;
            ScheduleFloatingBarShadowVisualUpdate();
        }

        /// <summary>按主窗口算好的屏幕位置摆放自己（物理像素），尺寸不变、不改 Z 序、不激活。</summary>
        internal bool SetBarWindowPosition(int x, int y)
        {
            if (!IsLoaded) return false;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return false;

            var hwnd = new HWND(rawHandle);
            // 与真实 HWND 矩形比对，避免陈旧缓存误跳过或触发多余 SetWindowPos
            if (PInvoke.GetWindowRect(hwnd, out var rect))
            {
                _lastWindowX = rect.left;
                _lastWindowY = rect.top;
                if (rect.left == x && rect.top == y) return false;
            }
            else if (x == _lastWindowX && y == _lastWindowY)
            {
                return false;
            }

            PInvoke.SetWindowPos(hwnd, new HWND(IntPtr.Zero), x, y, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

            _lastWindowX = x;
            _lastWindowY = y;
            SyncFloatingBarShadowBounds();
            return true;
        }

        /// <summary>
        /// 取窗口当前所在的屏幕物理像素位置（拖动/刚体弹簧锚点）：优先直接读 Win32 实测矩形，
        /// 拿不到才退回缓存。
        /// </summary>
        internal bool TryGetBarWindowPositionPx(out int x, out int y)
        {
            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle != IntPtr.Zero && PInvoke.GetWindowRect(new HWND(rawHandle), out var rect))
            {
                _lastWindowX = rect.left;
                _lastWindowY = rect.top;
                x = rect.left;
                y = rect.top;
                return true;
            }

            if (_lastWindowX != int.MinValue)
            {
                x = _lastWindowX;
                y = _lastWindowY;
                return true;
            }

            x = 0;
            y = 0;
            return false;
        }

        /// <summary>
        /// 取窗口此刻真实的屏幕矩形（物理像素，直接问 Win32，不吃任何缓存）。
        /// 排障用：和主窗口算出来的目标位置、工具栏真实渲染位置对照，才能分清是"窗口挪偏了"
        /// 还是"内容在窗口里滑了"。
        /// </summary>
        internal bool TryGetBarWindowRectPx(out int x, out int y, out int width, out int height)
        {
            x = 0;
            y = 0;
            width = 0;
            height = 0;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return false;
            if (!PInvoke.GetWindowRect(new HWND(rawHandle), out var rect)) return false;

            x = rect.left;
            y = rect.top;
            width = rect.right - rect.left;
            height = rect.bottom - rect.top;
            return true;
        }

        /// <summary>主窗口位置/尺寸/DPI 变化后重新计算窗口几何（小窗不再整屏跟随）。</summary>
        internal void SyncToOwnerBounds()
        {
            _owner.UpdateFloatingBarWindowGeometry();
        }

        /// <summary>MainWindow 的 Margin / 位置 / 尺寸 / DPI 变化后重新对齐窗口。</summary>
        internal void OnOwnerGeometryChanged()
        {
            SyncToOwnerBounds();
        }

        /// <summary>把自己的 Z 序重新排到主窗口（以及它的透明覆盖层）的正上方。</summary>
        /// <remarks>
        /// 主窗口每次被激活（在画布上落笔批注就会激活它）或被原生置顶时，
        /// 会把自己提到同层窗口的最前面，工具栏窗口只镜像了 Topmost 标志、
        /// 没有再次断言自己的相对位置，就会掉到画布下面。
        ///
        /// 另外批注时主窗口会冒出湿墨覆盖层（owner 也是主窗口，创建时间比工具栏晚），
        /// 它天然排在工具栏上面；WindowTopmostManager 还会把这类未纳管窗口提成 TOPMOST。
        /// 所以修复不能只插到主窗口后面，而要排到「主窗口的透明覆盖层」之上。
        /// </remarks>
        internal void EnsureAboveOwner()
        {
            if (!IsLoaded || !IsVisible) return;

            var rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;

            var ownerHandle = new WindowInteropHelper(_owner).Handle;
            if (ownerHandle == IntPtr.Zero) return;

            var toolbar = new HWND(rawHandle);
            var owner = new HWND(ownerHandle);

            // Topmost 必须和主窗口一致，否则非 TOPMOST 的窗口永远插不到 TOPMOST 窗口上面。
            if (Topmost != _owner.Topmost)
            {
                Topmost = _owner.Topmost;
            }

            if (_owner.Topmost)
            {
                // 主窗口处于 TOPMOST 层时，WindowTopmostManager.BoostPopupWindowsAboveChildren
                // 会把湿墨覆盖层等未纳管窗口提成 HWND_TOPMOST，工具栏被排除在那套管理外，
                // 只能自己顶到该层最前面，否则批注落笔后就被覆盖层压住。
                PInvoke.SetWindowPos(toolbar, new HWND(Helpers.NativeWindowHelper.HWND_TOPMOST), 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                SyncFloatingBarShadowZOrder();
                return;
            }

            // 非置顶时不能用 HWND_TOPMOST（会压住其他应用），把工具栏放到主窗口、透明覆盖层
            // 与所有伴随 chrome 窗口（ScreenChromeWindow / 侧边栏 / 光标层）中最高者的正上方。
            HWND highestBelow = FindHighestChromePeerBelowToolbar(owner, toolbar);
            HWND prev = PInvoke.GetWindow(highestBelow, GET_WINDOW_CMD.GW_HWNDPREV);
            if (prev == toolbar)
            {
                SyncFloatingBarShadowZOrder();
                return;
            }
            if (prev != IntPtr.Zero
                && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                    & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
            {
                prev = HWND.Null; // HWND_TOP in non-topmost band
            }

            PInvoke.SetWindowPos(toolbar, prev, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            SyncFloatingBarShadowZOrder();
        }

        internal bool IsFloatingBarShadowActive =>
            _floatingBarShadowWindow?.IsShadowActive == true;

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

        internal IntPtr FloatingBarShadowHandle =>
            _floatingBarShadowWindow?.ShadowHandle ?? IntPtr.Zero;

        internal Rect FloatingBarShadowBoundsDip =>
            _floatingBarShadowWindow?.ShadowGeometry?.Bounds ?? Rect.Empty;

        internal Size FloatingBarShadowCanvasSizeDip =>
            _floatingBarShadowWindow?.ShadowCanvasSizeDip ?? Size.Empty;

        internal UIElement FloatingBarShadowVisual =>
            _floatingBarShadowWindow?.ShadowVisual;

        internal int FloatingBarShadowProfileGeneration =>
            _floatingBarShadowWindow?.RoundedShadowProfileGeneration ?? 0;

        internal void SetFloatingBarShadow(bool enabled, double blurRadius)
        {
            double size = Math.Max(0, Math.Min(60, blurRadius));
            if (_floatingBarShadowEnabled == enabled
                && Math.Abs(_floatingBarShadowSize - size) < 0.001
                && _floatingBarShadowLayoutSynced)
                return;

            _floatingBarShadowEnabled = enabled;
            _floatingBarShadowSize = size;
            _floatingBarShadowLayoutSynced = false;
            UpdateFloatingBarShadowVisibility();
        }

        private void AttachFloatingBarShadowOpacityHooks()
        {
            if (_floatingBarOpacityDescriptor != null) return;
            _floatingBarOpacityDescriptor = DependencyPropertyDescriptor.FromProperty(
                UIElement.OpacityProperty, typeof(UIElement));
            if (_floatingBarOpacityDescriptor == null) return;
            _floatingBarOpacityChangedHandler = (s, e) => UpdateFloatingBarShadowOpacity();
            _floatingBarOpacityDescriptor.AddValueChanged(this, _floatingBarOpacityChangedHandler);
            if (ContentHost != null)
                _floatingBarOpacityDescriptor.AddValueChanged(ContentHost, _floatingBarOpacityChangedHandler);
            if (GridFloatingBarContainer != null)
                _floatingBarOpacityDescriptor.AddValueChanged(GridFloatingBarContainer, _floatingBarOpacityChangedHandler);
            if (ViewboxFloatingBar != null)
                _floatingBarOpacityDescriptor.AddValueChanged(ViewboxFloatingBar, _floatingBarOpacityChangedHandler);
            if (StackPanelFloatingBarRoot != null)
                _floatingBarOpacityDescriptor.AddValueChanged(StackPanelFloatingBarRoot, _floatingBarOpacityChangedHandler);
        }

        private void EnsureFloatingBarShadowWindow()
        {
            if (_floatingBarShadowWindow != null || _owner == null || !_owner.IsLoaded) return;
            _floatingBarShadowWindow = new ClickThroughShadowWindow(_owner)
            {
                Topmost = Topmost
            };
            Helpers.WindowTopmostManager.ExcludeWindow(_floatingBarShadowWindow);
        }

        private void DisposeFloatingBarShadowWindow()
        {
            if (StackPanelFloatingBarRoot != null)
                StackPanelFloatingBarRoot.LayoutUpdated -= OnFloatingBarShadowLayoutUpdated;

            if (_floatingBarOpacityDescriptor != null && _floatingBarOpacityChangedHandler != null)
            {
                _floatingBarOpacityDescriptor.RemoveValueChanged(this, _floatingBarOpacityChangedHandler);
                if (ContentHost != null)
                    _floatingBarOpacityDescriptor.RemoveValueChanged(ContentHost, _floatingBarOpacityChangedHandler);
                if (GridFloatingBarContainer != null)
                    _floatingBarOpacityDescriptor.RemoveValueChanged(GridFloatingBarContainer, _floatingBarOpacityChangedHandler);
                if (ViewboxFloatingBar != null)
                    _floatingBarOpacityDescriptor.RemoveValueChanged(ViewboxFloatingBar, _floatingBarOpacityChangedHandler);
                if (StackPanelFloatingBarRoot != null)
                    _floatingBarOpacityDescriptor.RemoveValueChanged(StackPanelFloatingBarRoot, _floatingBarOpacityChangedHandler);
            }
            _floatingBarOpacityDescriptor = null;
            _floatingBarOpacityChangedHandler = null;

            try { _floatingBarShadowWindow?.Close(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _floatingBarShadowWindow = null;
        }

        private void UpdateFloatingBarShadowVisibility()
        {
            EnsureFloatingBarShadowWindow();
            if (_floatingBarShadowWindow == null) return;

            bool visible = _floatingBarShadowEnabled
                && IsVisible
                && IsLoaded
                && ContentHost != null && ContentHost.IsVisible
                && ViewboxFloatingBar != null && ViewboxFloatingBar.IsVisible
                && StackPanelFloatingBarRoot != null && StackPanelFloatingBarRoot.IsVisible;

            if (!visible)
            {
                _floatingBarShadowWindow.HideShadow();
                _floatingBarShadowLayoutSynced = false;
                return;
            }

            UpdateFloatingBarShadowVisual();
        }

        private void ScheduleFloatingBarShadowVisualUpdate()
        {
            if (_floatingBarShadowUpdatePending || !IsLoaded
                || !_floatingBarShadowEnabled || !IsVisible)
                return;

            _floatingBarShadowUpdatePending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _floatingBarShadowUpdatePending = false;
                UpdateFloatingBarShadowVisual();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void OnFloatingBarShadowLayoutUpdated(object sender, EventArgs e)
        {
            if (!_floatingBarShadowEnabled || !IsVisible || !IsLoaded)
                return;

            // LayoutUpdated 发生在 WPF 完成本帧测量/排列之后；直接同步阴影几何，
            // 让独立阴影窗口与工具栏落在同一合成帧，而不是再等下一轮 Dispatcher。
            UpdateFloatingBarShadowVisual();
        }

        private void UpdateFloatingBarShadowVisual()
        {
            if (_floatingBarShadowWindow == null) return;
            if (!_floatingBarShadowEnabled || !IsVisible || !IsLoaded
                || ContentHost == null || !ContentHost.IsVisible
                || ViewboxFloatingBar == null || !ViewboxFloatingBar.IsVisible
                || StackPanelFloatingBarRoot == null || !StackPanelFloatingBarRoot.IsVisible
                || !TryGetFloatingBarClientSizeDip(out double widthDip, out double heightDip))
            {
                _floatingBarShadowWindow.HideShadow();
                _floatingBarShadowLayoutSynced = false;
                return;
            }

            double opacity = ResolveFloatingBarShadowOpacity();
            BuildFloatingBarShadowSilhouettes();
            ulong layoutHash = ComputeFloatingBarShadowLayoutHash(
                widthDip, heightDip, _floatingBarShadowSize);
            if (_floatingBarShadowLayoutSynced && layoutHash == _floatingBarShadowLayoutHash)
                return;

            if (_floatingBarShadowSilhouettes.Count == 0)
            {
                _floatingBarShadowWindow.HideShadow();
                _floatingBarShadowLayoutSynced = false;
                return;
            }

            _floatingBarShadowWindow.Opacity = opacity;
            _floatingBarShadowWindow.UpdateRoundedRectShadow(
                _floatingBarShadowSilhouettes, widthDip, heightDip, _floatingBarShadowSize);
            SyncFloatingBarShadowBounds();
            _floatingBarShadowWindow.ShowShadow();
            SyncFloatingBarShadowBounds();
            SyncFloatingBarShadowZOrder();
            _floatingBarShadowLayoutHash = layoutHash;
            _floatingBarShadowLayoutSynced = true;
        }

        private bool TryGetFloatingBarClientSizeDip(out double width, out double height)
        {
            width = 0;
            height = 0;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero
                || !PInvoke.GetClientRect(new HWND(hwnd), out RECT rect))
                return false;

            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            width = rect.right / dpi.DpiScaleX;
            height = rect.bottom / dpi.DpiScaleY;
            return double.IsFinite(width) && double.IsFinite(height)
                && width > 0 && height > 0;
        }

        private void UpdateFloatingBarShadowOpacity()
        {
            if (_floatingBarShadowWindow == null || !_floatingBarShadowWindow.IsShadowActive)
                return;
            _floatingBarShadowWindow.Opacity = ResolveFloatingBarShadowOpacity();
        }

        /// <summary>
        /// 居中跟随在落定帧会先改写 Margin、触发中间布局，再清零 RenderTransform。
        /// 后者不会再次触发布局，因此动画回调结束后需要按最终变换补一次同步。
        /// 尺寸仍待布局时跳过，由随后到达的 LayoutUpdated 一次刷新到位。
        /// </summary>
        internal void RefreshFloatingBarShadowAfterMotion()
        {
            if (StackPanelFloatingBarRoot == null
                || !StackPanelFloatingBarRoot.IsMeasureValid
                || !StackPanelFloatingBarRoot.IsArrangeValid)
                return;

            UpdateFloatingBarShadowVisual();
        }

        private double ResolveFloatingBarShadowOpacity()
        {
            double opacity = Opacity;
            DependencyObject current = StackPanelFloatingBarRoot;
            while (current != null && !ReferenceEquals(current, this))
            {
                if (current is UIElement element)
                    opacity *= element.Opacity;
                current = VisualTreeHelper.GetParent(current);
            }
            return Math.Max(0, Math.Min(1, opacity));
        }

        private ulong ComputeFloatingBarShadowLayoutHash(
            double widthDip, double heightDip, double blurRadius)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;

            void Mix(long value)
            {
                unchecked
                {
                    hash ^= (ulong)value;
                    hash *= prime;
                }
            }

            long Bits(double value)
                => BitConverter.DoubleToInt64Bits(double.IsFinite(value) ? value : 0);

            Mix(Bits(widthDip));
            Mix(Bits(heightDip));
            Mix(Bits(blurRadius));
            Mix(_floatingBarShadowSilhouettes.Count);
            foreach (ClickThroughShadowRoundedRect silhouette in _floatingBarShadowSilhouettes)
            {
                Mix(Bits(silhouette.Bounds.X));
                Mix(Bits(silhouette.Bounds.Y));
                Mix(Bits(silhouette.Bounds.Width));
                Mix(Bits(silhouette.Bounds.Height));
                Mix(Bits(silhouette.RadiusX));
                Mix(Bits(silhouette.RadiusY));
            }

            return hash;
        }

        private void BuildFloatingBarShadowSilhouettes()
        {
            _floatingBarShadowSilhouettes.Clear();
            if (StackPanelFloatingBarRoot == null) return;

            foreach (UIElement element in StackPanelFloatingBarRoot.Children)
            {
                if (element is not FrameworkElement child) continue;
                if (child == null || !child.IsVisible || child.Visibility != Visibility.Visible
                    || child.Opacity <= 0.001
                    || child.ActualWidth <= 0.1 || child.ActualHeight <= 0.1)
                    continue;

                try
                {
                    GeneralTransform transform = child.TransformToAncestor(this);
                    Point origin = transform.Transform(new Point(0, 0));
                    Point unitX = transform.Transform(new Point(1, 0));
                    Point unitY = transform.Transform(new Point(0, 1));
                    double scaleX = (unitX - origin).Length;
                    double scaleY = (unitY - origin).Length;
                    if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY)
                        || scaleX <= 0 || scaleY <= 0)
                        continue;

                    Rect bounds = transform.TransformBounds(new Rect(child.RenderSize));
                    if (bounds.Width <= 0.1 || bounds.Height <= 0.1) continue;

                    double radius = child is Border border
                        ? Math.Max(Math.Max(border.CornerRadius.TopLeft, border.CornerRadius.TopRight),
                            Math.Max(border.CornerRadius.BottomLeft, border.CornerRadius.BottomRight))
                        : 8;
                    if (radius <= 0.01) radius = 8;

                    _floatingBarShadowSilhouettes.Add(new ClickThroughShadowRoundedRect(
                        bounds, radius * scaleX, radius * scaleY));
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        private void SyncFloatingBarShadowBounds()
        {
            if (_floatingBarShadowWindow == null) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero
                || !PInvoke.GetWindowRect(new HWND(hwnd), out RECT rect))
                return;

            _floatingBarShadowWindow.SetBoundsPx(
                rect.left,
                rect.top,
                Math.Max(1, rect.right - rect.left),
                Math.Max(1, rect.bottom - rect.top));
        }

        private void SyncFloatingBarShadowZOrder()
        {
            if (_floatingBarShadowWindow == null || !_floatingBarShadowWindow.IsVisible) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            _floatingBarShadowWindow.PlaceBelow(hwnd, Topmost);
        }

        /// <summary>检查工具栏窗口是否真的在主窗口及其透明覆盖层上方；不在就修好并记一条日志。</summary>
        /// <returns>检查后是否处于正确层级。</returns>
        internal bool VerifyZOrderAboveOwner()
        {
            if (!IsLoaded || !IsVisible) return true;

            var rawHandle = new WindowInteropHelper(this).Handle;
            var ownerHandle = new WindowInteropHelper(_owner).Handle;
            if (rawHandle == IntPtr.Zero || ownerHandle == IntPtr.Zero) return true;

            var toolbar = new HWND(rawHandle);
            var owner = new HWND(ownerHandle);

            if (IsAboveOwnerAndOverlays(toolbar, owner)) return true;

            long now = Environment.TickCount64;
            if (now - _lastZOrderWarningTick >= ZOrderWarningIntervalMs)
            {
                _lastZOrderWarningTick = now;

                var above = PInvoke.GetWindow(toolbar, GET_WINDOW_CMD.GW_HWNDPREV);
                int ownerExStyle = PInvoke.GetWindowLong(owner, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                Helpers.LogHelper.WriteLogToFile(
                    $"[浮动工具栏] Z 序丢失，重新排回主窗口上方。toolbar=0x{rawHandle.ToInt64():X} owner=0x{ownerHandle.ToInt64():X} " +
                    $"正上方窗口={DescribeWindow(above)} " +
                    $"Topmost(toolbar/owner)=({Topmost}/{_owner.Topmost}) " +
                    $"ownerRealTopmost={((ownerExStyle & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)}",
                    Helpers.LogHelper.LogType.Warning);
            }

            EnsureAboveOwner();
            _owner?.ReassertOpenPopupsAboveChrome();
            return false;
        }

        /// <summary>检查工具栏是否在主窗口以及伴随 chrome 窗口（尤其是 ScreenChromeWindow）上方。</summary>
        private bool IsAboveOwnerAndOverlays(HWND toolbar, HWND owner)
        {
            if (!IsWindowAbove(toolbar, owner)) return false;

            // ScreenChromeWindow 在面积擦/框选时会开启全屏 #01000000 覆盖层；
            // 工具栏若落到它下面，整条浮动工具栏都会变得不可点击。
            if (!IsAboveVisiblePeer(toolbar, _owner?.ScreenChromeWindowInstance)) return false;
            if (!IsAboveVisiblePeer(toolbar, _owner?.DrawingCursorWindowInstance)) return false;
            if (!IsAboveVisiblePeer(toolbar, _owner?.LeftSidePanelChromeWindowInstance)) return false;
            if (!IsAboveVisiblePeer(toolbar, _owner?.RightSidePanelChromeWindowInstance)) return false;
            return true;
        }

        private static bool IsAboveVisiblePeer(HWND toolbar, Window peer)
        {
            if (peer == null || !peer.IsLoaded || !peer.IsVisible) return true;
            IntPtr peerHandle = new WindowInteropHelper(peer).Handle;
            if (peerHandle == IntPtr.Zero) return true;
            var peerHwnd = new HWND(peerHandle);
            if (peerHwnd == toolbar) return true;
            return IsWindowAbove(toolbar, peerHwnd);
        }

        private HWND FindHighestChromePeerBelowToolbar(HWND owner, HWND toolbar)
        {
            HWND highest = owner;
            void Consider(HWND candidate)
            {
                if (candidate == IntPtr.Zero || candidate == toolbar || candidate == highest) return;
                if (IsWindowAbove(candidate, highest))
                    highest = candidate;
            }
            void ConsiderWindow(Window win)
            {
                if (win == null || !win.IsLoaded || !win.IsVisible) return;
                IntPtr h = new WindowInteropHelper(win).Handle;
                if (h != IntPtr.Zero) Consider(new HWND(h));
            }

            Consider(FindTopmostTransparentOverlay(owner));
            ConsiderWindow(_owner?.ScreenChromeWindowInstance);
            ConsiderWindow(_owner?.DrawingCursorWindowInstance);
            ConsiderWindow(_owner?.LeftSidePanelChromeWindowInstance);
            ConsiderWindow(_owner?.RightSidePanelChromeWindowInstance);
            return highest;
        }

        /// <summary>upper 是否在 lower 之上：从 lower 沿 Z 序向上（GW_HWNDPREV）能找到 upper 就算。</summary>
        private static bool IsWindowAbove(HWND upper, HWND lower)
        {
            var current = lower;

            for (int i = 0; i < 4096; i++)
            {
                var above = PInvoke.GetWindow(current, GET_WINDOW_CMD.GW_HWNDPREV);
                if (above == IntPtr.Zero) return false;
                if (above == upper) return true;
                current = above;
            }

            return false;
        }

        /// <summary>找主窗口的透明覆盖层里 Z 序最靠上的那个，返回值可能为零。</summary>
        private static HWND FindTopmostTransparentOverlay(HWND owner)
        {
            var result = HWND.Null;
            var current = owner;

            for (int i = 0; i < 256; i++)
            {
                var above = PInvoke.GetWindow(current, GET_WINDOW_CMD.GW_HWNDPREV);
                if (above == IntPtr.Zero) break;

                if (PInvoke.GetWindow(above, GET_WINDOW_CMD.GW_OWNER) == owner && IsTransparentOverlay(above))
                {
                    result = above;
                }

                current = above;
            }

            return result;
        }

        /// <summary>主窗口的透明覆盖层：点击穿透（WS_EX_TRANSPARENT）且不抢焦点（WS_EX_NOACTIVATE）。</summary>
        private static bool IsTransparentOverlay(HWND hwnd)
        {
            const int WsExTransparent = 0x00000020;
            const int WsExNoActivate = unchecked((int)0x08000000);

            int exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            return (exStyle & (WsExTransparent | WsExNoActivate)) == (WsExTransparent | WsExNoActivate);
        }

        /// <summary>把窗口句柄写成「类名 + 标题 + owner + 扩展样式」，用于定位真正压在上面的窗口。</summary>
        private static string DescribeWindow(HWND hwnd)
        {
            if (hwnd == IntPtr.Zero) return "<无>";

            var classBuffer = new char[256];
            int classLength = PInvoke.GetClassName(hwnd, new Span<char>(classBuffer));
            var textBuffer = new char[256];
            int textLength = PInvoke.GetWindowText(hwnd, new Span<char>(textBuffer));

            var className = classLength > 0
                ? new string(classBuffer, 0, Math.Min(classLength, classBuffer.Length))
                : string.Empty;
            var title = textLength > 0
                ? new string(textBuffer, 0, Math.Min(textLength, textBuffer.Length))
                : string.Empty;

            var windowOwner = PInvoke.GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER);
            int exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);

            return $"0x{((IntPtr)hwnd).ToInt64():X}(class='{className}', title='{title}', owner=0x{((IntPtr)windowOwner).ToInt64():X}, exStyle=0x{exStyle:X})";
        }

        private void SymbolIconEmoji_MouseDown(object sender, MouseButtonEventArgs e)
        {
            long now = Environment.TickCount64;
            if (_touchDragSession
                || _directDragTracker.ShouldSuppressPromotedMouse(now)
                || now < _suppressPromotedMouseUntil)
            {
                e.Handled = true;
                return;
            }

            _dragSession = true;
            _headDragStarted = false;
            _headPointerDownOwner = _owner.ToOwnerPoint(e);
            _headPointerDownScreen = _owner.ToScreenPixels(e);
            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.MotionTrace(
                $"把手按下 drag=false " +
                $"speed={Ink_Canvas.Helpers.AnimationSpeed.Multiplier:0.##}x");

            // 捕获放在窗口根上：拖动到窗口外（甚至拖出画布）也能继续收到 MouseMove。
            Mouse.Capture(RootGrid);
            e.Handled = true;
        }

        private void RootGrid_MouseMove(object sender, MouseEventArgs e)
        {
            long now = Environment.TickCount64;
            if (!_dragSession || _touchDragSession
                || _directDragTracker.ShouldSuppressPromotedMouse(now)
                || now < _suppressPromotedMouseUntil)
            {
                return;
            }

            Point currentOwner = _owner.ToOwnerPoint(e);
            Point? currentScreen = _owner.ToScreenPixels(e);
            if (!_headDragStarted)
            {
                if (!ExceedsHeadDragThreshold(_headPointerDownOwner, currentOwner)) return;

                _headDragStarted = true;
                _owner.HandleFloatingBarHeadMouseDown(
                    _headPointerDownOwner,
                    _headPointerDownScreen ?? currentScreen);
            }

            QueueHeadPointerMove(currentOwner, currentScreen);
        }

        private void RootGrid_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragSession) return;

            _dragSession = false;
            var pointer = _owner.ToOwnerPoint(e);
            var screen = _owner.ToScreenPixels(e);
            if (_headDragStarted)
            {
                if (screen.HasValue)
                {
                    ClearPendingHeadPointerMove();
                    _owner.HandleFloatingBarHeadPointerMove(pointer, screen);
                }
                else
                {
                    FlushQueuedHeadPointerMove();
                }
                _owner.HandleFloatingBarHeadPointerUp(pointer);
            }
            else
            {
                ClearPendingHeadPointerMove();
                _owner.HandleFloatingBarHeadClick();
            }
            _headDragStarted = false;
            _headPointerDownScreen = null;
            Mouse.Capture(null);
            e.Handled = true;
        }

        private void RootGrid_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_dragSession) return;

            // 捕获被系统抢走（比如切窗口）时也要收尾，但**不能**当成一次点击，
            // 否则会意外折叠/展开工具栏。
            _dragSession = false;
            if (_headDragStarted)
                _owner.CancelFloatingBarHeadDrag();
            _headDragStarted = false;
            _headPointerDownScreen = null;
            ClearPendingHeadPointerMove();
        }

        private void SymbolIconEmoji_TouchDown(object sender, TouchEventArgs e)
        {
            long now = Environment.TickCount64;
            if (_directDragTracker.ShouldSuppressWpfTouchDown(now))
            {
                _directDragTracker.MarkSuppressedWpfTouchDevice(e.TouchDevice.Id);
                e.Handled = true;
                return;
            }

            if (_touchDragSession || (e.TouchDevice.Id != _activeTouchId && _activeTouchId >= 0))
                return;

            _touchDragSession = true;
            _touchDragStarted = false;
            _activeTouchId = e.TouchDevice.Id;
            _activeTouchDevice = e.TouchDevice;
            _headPointerDownOwner = _owner.ToOwnerPoint(e);
            _headPointerDownScreen = _owner.ToScreenPixels(e);
            _suppressPromotedMouseUntil = now + FloatingBarPointerDragTracker.SuppressionWindowMs;

            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.MotionTrace(
                $"把手触摸按下 touch={_activeTouchId} drag=false " +
                $"speed={Ink_Canvas.Helpers.AnimationSpeed.Multiplier:0.##}x");

            RootGrid.CaptureTouch(e.TouchDevice);
            e.Handled = true;
        }

        private void RootGrid_TouchMove(object sender, TouchEventArgs e)
        {
            if (_directDragTracker.ConsumeSuppressedWpfTouchMoveOrUp(e.TouchDevice.Id, isUp: false))
            {
                e.Handled = true;
                return;
            }

            if (!_touchDragSession || e.TouchDevice.Id != _activeTouchId) return;
            e.Handled = true;
            _suppressPromotedMouseUntil = Environment.TickCount64 + FloatingBarPointerDragTracker.SuppressionWindowMs;

            Point currentOwner = _owner.ToOwnerPoint(e);
            Point? currentScreen = _owner.ToScreenPixels(e);
            if (!_touchDragStarted)
            {
                if (!ExceedsHeadDragThreshold(_headPointerDownOwner, currentOwner)) return;

                _touchDragStarted = true;
                _owner.HandleFloatingBarHeadMouseDown(
                    _headPointerDownOwner,
                    _headPointerDownScreen ?? currentScreen);
            }

            QueueHeadPointerMove(currentOwner, currentScreen);
        }

        private void RootGrid_TouchUp(object sender, TouchEventArgs e)
        {
            if (_directDragTracker.ConsumeSuppressedWpfTouchMoveOrUp(e.TouchDevice.Id, isUp: true))
            {
                e.Handled = true;
                return;
            }

            if (!_touchDragSession || e.TouchDevice.Id != _activeTouchId) return;

            _touchDragSession = false;
            var pointer = _owner.ToOwnerPoint(e);
            var screen = _owner.ToScreenPixels(e);
            if (_touchDragStarted)
            {
                if (screen.HasValue)
                {
                    ClearPendingHeadPointerMove();
                    _owner.HandleFloatingBarHeadPointerMove(pointer, screen);
                }
                else
                {
                    FlushQueuedHeadPointerMove();
                }
                _owner.HandleFloatingBarHeadPointerUp(pointer);
            }
            else
            {
                ClearPendingHeadPointerMove();
                _owner.HandleFloatingBarHeadClick();
            }

            _touchDragStarted = false;
            _activeTouchId = -1;
            _activeTouchDevice = null;
            _headPointerDownScreen = null;
            _suppressPromotedMouseUntil = Environment.TickCount64 + FloatingBarPointerDragTracker.SuppressionWindowMs;
            RootGrid.ReleaseTouchCapture(e.TouchDevice);
            e.Handled = true;
        }

        private void RootGrid_LostTouchCapture(object sender, TouchEventArgs e)
        {
            if (_directDragTracker.ConsumeSuppressedWpfTouchMoveOrUp(e.TouchDevice.Id, isUp: true))
            {
                return;
            }

            if (!_touchDragSession || e.TouchDevice.Id != _activeTouchId) return;

            _touchDragSession = false;
            _touchDragStarted = false;
            _activeTouchId = -1;
            _activeTouchDevice = null;
            _headPointerDownScreen = null;
            ClearPendingHeadPointerMove();
            _owner.CancelFloatingBarHeadDrag();
        }

        private void QueueHeadPointerMove(Point ownerPoint, Point? screenPoint)
        {
            _pendingPointerOwner = ownerPoint;
            _pendingPointerScreen = screenPoint;
            _pointerMovePending = true;
            if (_pointerMoveDispatchQueued) return;

            _pointerMoveDispatchQueued = true;
            Dispatcher.BeginInvoke(
                HeadPointerMoveCoalescePriority,
                new Action(() =>
                {
                    _pointerMoveDispatchQueued = false;
                    FlushQueuedHeadPointerMove();
                }));
        }

        private void FlushQueuedHeadPointerMove()
        {
            if (!_pointerMovePending || (!_headDragStarted && !_touchDragStarted)) return;

            _pointerMovePending = false;
            _owner.HandleFloatingBarHeadPointerMove(
                _pendingPointerOwner,
                _pendingPointerScreen);
        }

        private void ClearPendingHeadPointerMove()
        {
            _pointerMovePending = false;
            _pendingPointerScreen = null;
        }

        private static bool ExceedsHeadDragThreshold(Point start, Point current)
            => FloatingBarPointerDragTracker.ExceedsDragThreshold(
                start,
                current,
                SystemParameters.MinimumHorizontalDragDistance,
                SystemParameters.MinimumVerticalDragDistance);

        /// <summary>
        /// 释放不属于本窗口的 WPF 鼠标捕获。
        /// <para>WPF 的 <see cref="MouseDevice"/> 是进程级单例：主窗口某次交互如果
        /// 丢了 Up 而残留捕获，全局鼠标（含触摸提升出来的鼠标）都会被送回那个元素，
        /// 工具栏就会出现“点几下后一直没反应”。新的接触落在工具栏上时清掉它即可恢复；
        /// 本窗口内的拖动/按钮捕获保持不变。</para>
        /// </summary>
        private void ReleaseForeignMouseCapture()
        {
            var captured = Mouse.Captured;
            if (captured != null && !(captured is DependencyObject element && IsInsideThisWindow(element)))
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[工具栏] 新接触释放遗留捕获 captured={captured.GetType().Name}",
                    Helpers.LogHelper.LogType.Trace);
                Mouse.Capture(null);
            }

            var stylusCaptured = Stylus.Captured;
            if (stylusCaptured != null
                && !(stylusCaptured is DependencyObject stylusElement && IsInsideThisWindow(stylusElement)))
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[工具栏] 新接触释放遗留触控笔捕获 captured={stylusCaptured.GetType().Name}",
                    Helpers.LogHelper.LogType.Trace);
                Stylus.Capture(null);
            }
        }

        private bool IsInsideThisWindow(DependencyObject element)
        {
            int guard = 0;
            while (element != null && guard++ < 256)
            {
                if (ReferenceEquals(element, this)) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }
    }
}
