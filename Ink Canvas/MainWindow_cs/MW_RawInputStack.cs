using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.PalmEraserPreview;
using Ink_Canvas.Windows;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TouchSuite.RawInput;

namespace Ink_Canvas
{
    /// <summary>
    /// 基于 TouchSuite.RawInput 的触摸输入栈。
    ///
    /// <para>接管范围：画布上的触摸书写与手掌擦。选择、橡皮、形状、双指手势仍由 WPF 处理
    /// （raw 触点只负责把 dec 记好，让 Manipulation 的双指判定继续成立）。</para>
    ///
    /// <para>工作方式：输入线程在后台解析 HID 报文，WM_INPUT 的唤醒消息投到主窗口；
    /// UI 线程用 ContactTracker 把原始触点合成稳定身份，再复用现有的
    /// StrokeVisual → CommitManualTouchStroke 管线落笔，因此墨迹外观、撤销和页面管理与
    /// WPF 路径完全一致。</para>
    ///
    /// <para>回退：设置 → 画布 → “RawInput 输入栈”关闭并重启，即可整体退回 WPF
    /// 内置触摸墨迹，所有 raw 代码都不会运行。</para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 是否启用共享库输入栈。false = 完全退回 WPF 内置触摸。
        /// 读取设置项，改动后需要重启窗口（输入线程在窗口加载时启动）。
        /// </summary>
        internal bool IsRawInputStackEnabled =>
            ResolveCurrentInkWetInkRoute().EffectiveInputProvider == InkInputProvider.RawInput;

        /// <summary>raw 笔画的 id 基址，避开 WPF TouchDevice.Id（通常很小）和鼠标实时笔锋 id。</summary>
        private const int RawStrokeIdBase = 1_000_000;

        /// <summary>
        /// 手写笔使用独立 ContactTracker，避免触摸屏的接触数/抬手帧把笔轨迹一起结束。
        /// 同一 Tracker 内的手写笔 StableId 加这个偏移，与触摸（1..）和鼠标（2_500_000+）分开。
        /// </summary>
        private const int RawPenStableIdOffset = 500_000;

        /// <summary>Raw 输入停笔后保留自绘缓存的空闲时长；超时释放重复的 DrawingGroup 几何。</summary>
        private static readonly TimeSpan CommittedInkVisualIdleTimeout = TimeSpan.FromSeconds(3);

        /// <summary>输入线程唤醒后的批量处理间隔。</summary>
        private const int RawInputFlushIntervalMs = 30;
        /// <summary>单次 DrainRawInput 的时间预算（毫秒）。超预算后让出给 Input 优先级，防止高负载下饿死 UI。</summary>
        private static readonly long RawDrainTimeBudgetTicks =
            Math.Max(1L, System.Diagnostics.Stopwatch.Frequency * 6 / 1000);

        private bool _rawInputInitialized;
        /// <summary>未启动的原因。HUD 直接显示，便于在没有日志的设备上看清为什么 RawInput 没生效。</summary>
        private string _rawInputInitStatus = "尚未初始化";
        private bool _rawInitRetryScheduled;
        private bool _rawDrainPending;
        private int _rawInputReadIndex;
        private IntPtr _rawMainWindowHandle;
        private HwndSource _rawInputHwndSource;
        private ContactTracker _rawContactTracker;
        private ContactTracker _rawPenContactTracker;
        private DispatcherTimer _rawInputFlushTimer;
        private RawInputHelperClient _rawInputHelperClient;
        private bool _rawInputUsesHelper;
        private bool _rawInputForceLocal;
        private bool _rawInputHelperFaultHandling;
        // RawInput 绝对屏幕像素驱动的浮动工具栏拖动会话（触点身份来自现有主 ContactTracker）。
        private int _rawFloatingBarDragStableId = -1;
        private long _rawFloatingBarDragLastSeenTick;

        private readonly List<InputItem> _rawInputItems = new List<InputItem>();
        private readonly List<ContactTracker.TrackIn> _rawTrackInputs = new List<ContactTracker.TrackIn>();
        private readonly List<ContactTracker.ContactEvent> _rawContactEvents =
            new List<ContactTracker.ContactEvent>();
        private readonly Dictionary<int, RawContactState> _rawContacts =
            new Dictionary<int, RawContactState>();
        private readonly HashSet<IntPtr> _rawHidDeviceHandles = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> _rawPenDeviceHandles = new HashSet<IntPtr>();
        /// <summary>已记录过原始尺寸能力诊断的设备，避免每帧刷日志。</summary>
        private readonly HashSet<IntPtr> _rawSizeDiagLogged = new HashSet<IntPtr>();
        private readonly HashSet<int> _rawSuppressedWpfTouches = new HashSet<int>();
        /// <summary>已被 raw 接管、需要在 Move/Up 继续屏蔽的触摸 Stylus 设备。</summary>
        private readonly HashSet<int> _rawSuppressedWpfStyli = new HashSet<int>();
        private readonly HashSet<int> _rawDecIds = new HashSet<int>();

        /// <summary>每个活动 raw 笔画一个实时平滑模型（触摸/鼠标共用，抬手/取消时移除）。</summary>
        private readonly Dictionary<int, RealtimeStrokeModeler> _rawModelers =
            new Dictionary<int, RealtimeStrokeModeler>();
        private readonly Dictionary<int, InkeysStrokeWidthEstimator> _rawWidthEstimators =
            new Dictionary<int, InkeysStrokeWidthEstimator>();
        private readonly Dictionary<int, double> _rawEstimatorLastTimes =
            new Dictionary<int, double>();

        private static double RawTicksToSeconds(long ticks)
            => ticks > 0
                ? ticks / (double)System.Diagnostics.Stopwatch.Frequency
                : System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        /// <summary>实时平滑输出缓冲（复用，避免每条报文分配）。</summary>
        private readonly List<Point> _rawModelerOutput = new List<Point>();
        private readonly List<Point> _rawPredictionOutput = new List<Point>();

        private bool _rawStackHasWriting;
        private bool _rawPalmActive;
        private int _rawPalmStableId = -1;

        // 多触点手掌分组：给只报坐标、不报接触尺寸的触摸屏用。
        // 能报尺寸的屏幕走单触点面积路线，两条路互不替代。
        private readonly PalmContactGroupTracker _rawPalmGroupTracker = new PalmContactGroupTracker();
        private bool _rawPalmGroupTracking;
        private bool _rawPalmGroupActive;
        private long _rawPalmGroupFirstDownTick;

        // 双指手势（RawInput 模式不再依赖 WPF Manipulation，自己算平移/缩放/旋转）
        private bool _rawGestureActive;
        private bool _rawGestureCompleted;
        private int _rawGestureId1 = -1;
        private int _rawGestureId2 = -1;
        private bool _rawGestureHasBaseline;
        private double _rawGestureLastCenterX;
        private double _rawGestureLastCenterY;
        private double _rawGestureLastDistance;
        private double _rawGestureLastAngle;

        // 输入调试统计（右上角 HUD）
        private long _rawFrameCount;
        private long _rawEventCount;

        // raw 输入存活检测：raw 已初始化并接管了 WPF 输入，一旦 raw 侧静默，
        // WPF 触摸/鼠标又被我们拦掉，用户就会看到「什么都画不出来」。这里做看门狗。
        private long _rawLastInputTick;
        /// <summary>最后一次收到触摸 HID 帧的时刻，用于识别触摸屏提升出来的绝对坐标鼠标副本。</summary>
        private long _rawLastTouchTick;
        /// <summary>最后一次收到笔 HID 帧的时刻，用于识别数位板笔提升出来的绝对坐标鼠标副本。</summary>
        private long _rawLastPenTick;
        /// <summary>只有真正解出过有效笔帧，才允许 RawInput 接管并屏蔽 WPF 数位笔事件。</summary>
        private bool _rawPenInputObserved;
        /// <summary>尚未证明 RawInput 笔链路可用时，这笔由 WPF 原生完成；其间丢弃重复的 raw 帧。</summary>
        private int _rawWpfFallbackPenId = -1;
        private long _rawWpfFallbackPenSuppressUntilTick;
        /// <summary>最后一次收到 WPF 触摸（TouchDown/Move/Up）的时刻。物理笔与鼠标不算，避免用笔书写时误判 raw 停摆。</summary>
        private long _wpfLastInputTick;
        private long _rawWatchdogRestartTick;
        private long _rawWpfSuppressedCount;
        private string _rawLastEvent = "-";
        private string _rawLastDevice = "-";
        private InkCanvasEditingMode _rawSavedEditingMode = InkCanvasEditingMode.Ink;
        private bool _rawSavedEditingModeValid;

        private sealed class RawContactState
        {
            public bool IsPen;
            public bool StrokeActive;
            /// <summary>落笔命中工具栏/弹窗/遮挡窗：整笔抑制到抬笔，不再进入书写。</summary>
            public bool SuppressedByUi;
            public bool Palm;
            public PalmEraserContactTracker PalmTracker;
            /// <summary>本触点本次按压内锁定的擦除面积（擦时只增不减）。</summary>
            public double PalmLockedArea;
            /// <summary>该触点纳入了本轮多触点手掌分组跟踪。</summary>
            public bool PalmGroupTracked;
            /// <summary>最后一次的 InkCanvas 坐标（双指手势起手/增量都靠它）。</summary>
            public double LastX;
            public double LastY;
            /// <summary>最后一次接触尺寸与压感（调试框显示用）。</summary>
            public double LastW;
            public double LastH;
            public float LastPressure;
            /// <summary>设备上报的原始宽/高计数（未换算，调试框显示用）。</summary>
            public int LastRawW;
            public int LastRawH;
            /// <summary>最后一次收到该触点报文的时间，用于设备静默/拔出时的超时兜底。</summary>
            public long LastSeenTick;
        }

        /// <summary>触点超过这个时间没有任何报文就强制结束（设备掉线/输入线程异常时防止永久卡住）。</summary>
        private const int RawContactTimeoutMs = 3000;

        /// <summary>当前是否存在画布侧有效 raw 触点（不含被工具栏/UI 抑制的触点，供 WPF 手势结束逻辑判断是否要恢复 EditingMode）。</summary>
        private bool HasActiveRawInput => _rawInputInitialized && CountActiveCanvasRawContacts() > 0;

        // ================= 生命周期 =================

        private void InitializeRawInputStack()
        {
            if (!IsRawInputStackEnabled)
            {
                _rawInputInitStatus = "设置已关闭";
                return;
            }
            if (_rawInputInitialized) return;
            if (inkCanvas == null || !inkCanvas.IsLoaded)
            {
                _rawInputInitStatus = "画布尚未加载";
                ScheduleRawInputInitRetry();
                return;
            }

            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero)
                {
                    _rawInputInitStatus = "窗口句柄尚未创建";
                    LogHelper.WriteLogToFile("[Raw输入] 窗口句柄尚未创建，跳过初始化",
                        LogHelper.LogType.Warning);
                    ScheduleRawInputInitRetry();
                    return;
                }
                _rawMainWindowHandle = hwnd;

                _rawInputHwndSource = HwndSource.FromHwnd(hwnd);
                if (_rawInputHwndSource == null)
                {
                    _rawInputInitStatus = "无法获取窗口消息源";
                    LogHelper.WriteLogToFile("[Raw输入] 无法获取窗口消息源，跳过初始化",
                        LogHelper.LogType.Warning);
                    return;
                }
                _rawInputHwndSource.AddHook(RawInputStackWndProc);

                // 不强制要求接触宽高：不声明 0x0D:0x48/0x49 的设备也要能写字。
                // 有宽高的设备照常读取，手掌擦仍能工作；没有宽高的只放弃手掌判定。
                RawHidTouch.RequireContactSize = false;

                int virtualWidth = RawGetSystemMetrics(SM_CXVIRTUALSCREEN);
                int virtualHeight = RawGetSystemMetrics(SM_CYVIRTUALSCREEN);
                _rawContactTracker = new ContactTracker(virtualWidth, virtualHeight);
                _rawPenContactTracker = new ContactTracker(virtualWidth, virtualHeight);
                _rawHidDeviceHandles.Clear();
                _rawPenDeviceHandles.Clear();
                _rawSizeDiagLogged.Clear();

                bool hasTouchDevice = false;
                bool hasPenDevice = false;
                List<RawHidTouch.HidDeviceInfo> devices = null;
                bool preferHelper = RawInputHelperClient.ShouldUseElevatedHelper(
                    Settings?.Input?.UseRawInputHelper == true,
                    AppRestartHelper.IsRunningAsAdmin(),
                    _rawInputForceLocal);

                if (preferHelper)
                {
                    _rawInputHelperClient = new RawInputHelperClient(
                        Dispatcher, hwnd,
                        QueueRawInputDrainFromHelper,
                        OnRawInputHelperFaulted);
                    if (_rawInputHelperClient.TryStart(out string helperDetail))
                    {
                        _rawInputUsesHelper = true;
                        hasTouchDevice = _rawInputHelperClient.TouchDeviceCount > 0;
                        hasPenDevice = _rawInputHelperClient.PenDeviceCount > 0;
                        LogHelper.WriteLogToFile(
                            $"[Raw输入] 已启动独立 RawInput helper：{helperDetail}",
                            LogHelper.LogType.Info);
                    }
                    else
                    {
                        LogHelper.WriteLogToFile(
                            $"[Raw输入] helper 启动失败，回退进程内 RawInput：{helperDetail}",
                            LogHelper.LogType.Warning);
                        _rawInputHelperClient.Dispose();
                        _rawInputHelperClient = null;
                    }
                }

                // helper 不可用（关闭开关、UAC 取消、启动失败）时保持原路径。
                if (!_rawInputUsesHelper)
                {
                    // 触摸与鼠标共用同一个输入线程：同一台机器的触摸提升副本要靠到达顺序判重，
                    // 拆成两条线程会失去先后关系。单鼠标时报文只用于设备计数，落笔仍交给 WPF。
                    if (!InputThread.Start(hwnd, registerMouse: true,
                            out string detail, out devices))
                    {
                        _rawInputInitStatus = "输入线程启动失败：" + detail;
                        LogHelper.WriteLogToFile($"[Raw输入] 输入线程启动失败，回退 WPF：{detail}",
                            LogHelper.LogType.Warning);
                        try { InputThread.Stop(); }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                        DisposeRawInputWindowHook();
                        _rawContactTracker = null;
                        _rawPenContactTracker = null;
                        _rawMainWindowHandle = IntPtr.Zero;
                        return;
                    }

                    foreach (var device in devices)
                    {
                        if (RawInputDeviceUsage.IsTouchUsage(device.UsagePage, device.Usage))
                            _rawHidDeviceHandles.Add(device.Handle);
                        else if (RawInputDeviceUsage.IsPenUsage(device.UsagePage, device.Usage))
                        {
                            _rawHidDeviceHandles.Add(device.Handle);
                            _rawPenDeviceHandles.Add(device.Handle);
                        }
                    }

                    // 触摸设备缺失时不再整栈退出：鼠标 RawInput 是独立开关，桌面/无触摸设备上
                    // 仍应能只用鼠标接管画布，否则用户看到的就是「设置开了却显示未启动」。
                    hasTouchDevice = _rawHidDeviceHandles.Count > _rawPenDeviceHandles.Count;
                    hasPenDevice = _rawPenDeviceHandles.Count > 0;
                }

                if (!hasTouchDevice && !hasPenDevice && !_rawInputUsesHelper
                    && Settings?.Input?.UseRawInputMouse != true)
                {
                    _rawInputInitStatus = "未发现触摸/笔数字化器（鼠标 RawInput 也已关闭）";
                    LogHelper.WriteLogToFile("[Raw输入] 未发现触摸/笔数字化器，保持 WPF 输入",
                        LogHelper.LogType.Info);
                    if (_rawInputUsesHelper)
                        _rawInputHelperClient?.Dispose();
                    else
                        InputThread.Stop();
                    _rawInputHelperClient = null;
                    _rawInputUsesHelper = false;
                    DisposeRawInputWindowHook();
                    _rawContactTracker = null;
                    _rawPenContactTracker = null;
                    _rawMainWindowHandle = IntPtr.Zero;
                    return;
                }

                RawInputDiagnostics.Sink = message =>
                    LogHelper.WriteLogToFile("[Raw输入] " + message, LogHelper.LogType.Trace);

                _rawInputFlushTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(RawInputFlushIntervalMs)
                };
                _rawInputFlushTimer.Tick += RawInputFlushTimer_Tick;
                _rawInputFlushTimer.Start();

                _rawInputInitialized = true;
                _rawInputInitStatus = null;

                // 自绘已提交笔画：跟踪笔迹集合，实际内容变化时增量刷新。
                SubscribeCommittedStrokes();

                if (hasTouchDevice)
                {
                    // RawInput 模式不再使用 WPF Manipulation：双指手势由 raw 自己计算，
                    // 同时避免 WPF 触摸与 raw 触点各算一套导致画布被变换两次。
                    if (inkCanvas != null) inkCanvas.IsManipulationEnabled = false;

                    PreviewTouchDown += MainWindow_RawInputTouchRouterDown;
                    PreviewTouchMove += MainWindow_RawInputTouchRouterMove;
                    PreviewTouchUp += MainWindow_RawInputTouchRouterUp;
                }

                // 触摸与物理笔都在 PreviewStylus 阶段决定是否由 RawInput 接管；始终挂载以支持热插拔数位板。
                PreviewStylusDown += MainWindow_RawInputStylusRouter;
                PreviewStylusMove += MainWindow_RawInputStylusRouter;
                PreviewStylusUp += MainWindow_RawInputStylusRouter;

                if (hasTouchDevice || hasPenDevice)
                {
                    // WinRT 湿墨覆盖层由系统 InkPresenter 单独驱动，会和 raw 墨迹重复出墨。
                    try { ShutdownWinRTInkPipeline(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }

                // 单鼠标落笔由 raw 驱动时，拦下 WPF 在画布上的那一次鼠标按下，
                // 避免 InkCanvas 与 raw 各画一笔。只拦画布，工具栏/侧边栏仍归 WPF。
                PreviewMouseDown += MainWindow_RawInputMouseRouterDown;
                PreviewMouseMove += MainWindow_RawInputMouseRouterMove;
                PreviewMouseUp += MainWindow_RawInputMouseRouterUp;

                if (hasTouchDevice || hasPenDevice)
                {
                    int digitizerCount = _rawInputUsesHelper
                        ? (_rawInputHelperClient?.TouchDeviceCount ?? 0)
                          + (_rawInputHelperClient?.PenDeviceCount ?? 0)
                        : _rawHidDeviceHandles.Count;
                    LogHelper.WriteLogToFile(
                        $"[Raw输入] 已接管画布数字化器输入，设备数={digitizerCount} "
                        + $"（触摸={hasTouchDevice}, 笔={hasPenDevice}）",
                        LogHelper.LogType.Info);
                }
                else
                {
                    LogHelper.WriteLogToFile("[Raw输入] 未发现触摸/笔数字化器，仅接管画布鼠标",
                        LogHelper.LogType.Info);
                }

                // 实时墨迹由每条笔画各自追加 DrawingVisual（见 StrokeVisual.Redraw）。
                // 不要把多指笔画合并进同一个 DrawingVisual：两指拉开时合并视觉的包围盒
                // 横跨整屏，每帧脏矩形接近全屏，WPF 渲染线程要把已累积的全部线段重新合成，
                // 帧率随时长线性暴跌（实测 30 秒内从 50 帧掉到 10 帧）。
            }
            catch (Exception ex)
            {
                _rawInputInitStatus = "初始化异常：" + ex.Message;
                LogHelper.WriteLogToFile($"[Raw输入] 初始化失败，回退 WPF：{ex}",
                    LogHelper.LogType.Error);
                ShutdownRawInputStack();
            }
        }

        /// <summary>
        /// 同进程的浮动工具栏/设置窗口创建或激活时，会把 0x0D 数字化器类的 raw input
        /// 注册接到自己窗口（Windows 每个设备类在进程内只能注册一个窗口），隐藏输入窗口
        /// 从此收不到 WM_INPUT，表现为「WPF 还能收到触摸、raw 却完全静默」。
        /// 这里让输入线程重新注册把设备类抢回；不重建线程、不清空触点表。
        /// </summary>
        private void RequestRawInputReRegister(string reason)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (_rawInputUsesHelper)
            {
                // helper 进程没有其它 WPF 窗口争用 0x0D 设备类，不需要重注册。
                return;
            }
            try
            {
                if (InputThread.RequestReRegister())
                {
                    if (ShouldLogRawInputDiagnostics())
                    {
                        LogHelper.WriteLogToFile($"[Raw输入] 重新注册 0x0D 数字化器（{reason}）",
                            LogHelper.LogType.Trace);
                    }
                }
                else
                {
                    LogHelper.WriteLogToFile($"[Raw输入] 重新注册失败：输入线程未运行（{reason}）",
                        LogHelper.LogType.Warning);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Raw输入] 重新注册异常（{reason}）：{ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        private static bool ShouldLogRawInputDiagnostics()
        {
            return Settings?.Input?.ShowInputDebug == true
                || Settings?.Advanced?.IsRealtimeInkDebugLogEnabled == true;
        }

        /// <summary>
        /// raw 书写期间接管「已提交笔画」的显示：InkCanvas 的 InkPresenter 会被隐藏，
        /// 历史墨迹由 CommittedInkLayer 里的单个批量 DrawingVisual 负责。
        /// 每条笔画保留独立 DrawingGroup，既维持 Z 序和单笔刷新能力，又避免为几千条笔画
        /// 创建几千个 Visual 节点，显著降低 WPF 合成器与非托管内存压力。
        /// </summary>
        private readonly Dictionary<Stroke, DrawingGroup> _committedStrokeVisuals =
            new Dictionary<Stroke, DrawingGroup>();
        private DrawingVisual _committedBatchVisual;
        private DrawingGroup _committedBatchDrawing;
        private VisualCanvas _committedBatchHost;
        private InkPresenter _rawInkPresenter;
        private StrokeCollection _subscribedCommittedStrokes;
        private bool _committedInkSelfRender;
        private bool _committedRebuildNeeded = true;
        private Matrix _committedGestureMatrix = Matrix.Identity;
        private DispatcherTimer _committedInkVisualIdleTimer;

        /// <summary>收藏当前笔迹集合，内容任何增删都同步到自绘层。</summary>
        private void SubscribeCommittedStrokes()
        {
            if (inkCanvas?.Strokes == null) return;
            if (ReferenceEquals(_subscribedCommittedStrokes, inkCanvas.Strokes)) return;

            if (_subscribedCommittedStrokes != null)
                _subscribedCommittedStrokes.StrokesChanged -= OnCommittedStrokesChanged;

            _subscribedCommittedStrokes = inkCanvas.Strokes;
            _subscribedCommittedStrokes.StrokesChanged += OnCommittedStrokesChanged;
            _committedRebuildNeeded = true;
        }

        private void UnsubscribeCommittedStrokes()
        {
            if (_subscribedCommittedStrokes != null)
            {
                _subscribedCommittedStrokes.StrokesChanged -= OnCommittedStrokesChanged;
                _subscribedCommittedStrokes = null;
            }
        }

        private void OnCommittedStrokesChanged(object sender, StrokeCollectionChangedEventArgs e)
        {
            // 现场取证：「抬笔就消失」发生时，这里能抓到是谁把笔画从集合里删掉的。
            if (e.Removed != null && e.Removed.Count > 0)
                LogStrokeRemovalDump(e.Removed.Count);

            foreach (Stroke stroke in e.Removed)
                RemoveCommittedStrokeVisual(stroke);

            if (IsGpuInkActive)
            {
                _committedRebuildNeeded = true;
                return;
            }

            if (_committedInkSelfRender)
            {
                foreach (Stroke stroke in e.Added)
                    AddCommittedStrokeVisual(stroke);
            }
            else if ((e.Added != null && e.Added.Count > 0)
                     || (e.Removed != null && e.Removed.Count > 0))
            {
                // 隐藏期间不复制新笔画的几何；下一次 Raw 书写时统一重建。
                _committedRebuildNeeded = true;
            }
        }

        private long _strokeRemovalLogTick;
        private int _strokeRemovalLogCount;
        private long _abortLogTick;
        private int _abortLogCount;

        /// <summary>输入被中止时留现场：活动集合、触点、当前显示层与调用栈。</summary>
        private void LogAbortDump(string reason)
        {
            long now = Environment.TickCount64;
            if (now - _abortLogTick > 1000)
            {
                _abortLogTick = now;
                _abortLogCount = 0;
            }
            if (_abortLogCount >= 3) return;
            _abortLogCount++;

            string stack = Environment.StackTrace ?? "";
            if (stack.Length > 900) stack = stack.Substring(0, 900);
            stack = stack.Replace("\r\n", " | ").Replace("\n", " | ");
            LogHelper.WriteLogToFile(
                $"[现场] 中止输入 {reason} 活动笔=[{string.Join(",", _activeTouchStrokeIds)}] "
                + $"实时笔=[{string.Join(",", _activeRealtimeTouchStrokeIds)}] 触点={_rawContacts.Count} "
                + $"显示={(_committedInkSelfRender ? "self" : "presenter")} 栈={stack}",
                LogHelper.LogType.Trace);
        }

        private void LogStrokeRemovalDump(int removedCount)
        {
            if (!ShouldLogRawInputDiagnostics()) return;
            long now = Environment.TickCount64;
            if (now - _strokeRemovalLogTick > 1000)
            {
                _strokeRemovalLogTick = now;
                _strokeRemovalLogCount = 0;
            }
            if (_strokeRemovalLogCount >= 3) return;
            _strokeRemovalLogCount++;

            string stack = Environment.StackTrace ?? "";
            if (stack.Length > 900) stack = stack.Substring(0, 900);
            stack = stack.Replace("\r\n", " | ").Replace("\n", " | ");
            LogHelper.WriteLogToFile(
                $"[笔迹] 移除{removedCount}笔 剩余={inkCanvas?.Strokes.Count ?? -1} "
                + $"自绘={_committedInkSelfRender} 显示={(_committedInkSelfRender ? "self" : "presenter")} "
                + $"活动笔=[{string.Join(",", _activeTouchStrokeIds)}] 触点={_rawContacts.Count} 栈={stack}",
                LogHelper.LogType.Trace);
        }

        /// <summary>
        /// 每帧/定时同步：书写期间隐藏 InkPresenter、显示自绘层；结束书写后还原。
        /// 只在「有 raw 笔画正在写」时切换，物理笔/选择/橡皮等其它模式完全不受影响。
        /// </summary>
        private void UpdateCommittedInkRendering()
        {
            if (IsGpuInkActive)
            {
                UnsubscribeCommittedStrokes();
                StopCommittedInkVisualIdleTimer();
                _committedInkSelfRender = false;
                if (_rawInkPresenter != null)
                    _rawInkPresenter.Opacity = 1;
                if (CommittedInkLayer != null)
                {
                    CommittedInkLayer.RenderTransform = Transform.Identity;
                    CommittedInkLayer.Visibility = Visibility.Collapsed;
                }
                return;
            }

            SubscribeCommittedStrokes();

            bool wantSelfRender = _rawInputInitialized && (HasActiveRawInput || HasActiveCanvasRawMouse());

            if (wantSelfRender && _committedRebuildNeeded)
            {
                _committedGestureMatrix = Matrix.Identity;
                if (CommittedInkLayer != null) CommittedInkLayer.RenderTransform = Transform.Identity;
                RebuildCommittedStrokeVisuals();
                _committedRebuildNeeded = false;
            }

            // 每次都强制对齐实际显示状态，而不是只在状态翻转时设置一次：
            // 只要曾经有任何异常路径让 _committedInkSelfRender 与 InkPresenter 的真实可见性
            // 不同步，已提交墨迹就会永久隐藏（表现为抬笔后墨迹消失）。
            _committedInkSelfRender = wantSelfRender;
            if (wantSelfRender)
            {
                StopCommittedInkVisualIdleTimer();
            }
            else if (_committedStrokeVisuals.Count > 0 || _committedBatchVisual != null)
            {
                ScheduleCommittedInkVisualIdleRelease();
            }
            if (_rawInkPresenter == null
                || inkCanvas == null
                || !_rawInkPresenter.IsDescendantOf(inkCanvas))
                _rawInkPresenter = FindVisualChild<InkPresenter>(inkCanvas);
            if (_rawInkPresenter != null)
                _rawInkPresenter.Opacity = wantSelfRender ? 0 : 1;
            if (CommittedInkLayer != null)
            {
                if (!wantSelfRender && !_committedGestureMatrix.IsIdentity)
                {
                    CommittedInkLayer.RenderTransform = Transform.Identity;
                    _committedGestureMatrix = Matrix.Identity;
                    _committedRebuildNeeded = true;
                }

                CommittedInkLayer.Visibility = wantSelfRender
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void ScheduleCommittedInkVisualIdleRelease()
        {
            if (_committedInkVisualIdleTimer != null) return;
            _committedInkVisualIdleTimer = new DispatcherTimer(
                DispatcherPriority.Background, Dispatcher)
            {
                Interval = CommittedInkVisualIdleTimeout
            };
            _committedInkVisualIdleTimer.Tick += CommittedInkVisualIdleTimer_Tick;
            _committedInkVisualIdleTimer.Start();
        }

        private void StopCommittedInkVisualIdleTimer()
        {
            if (_committedInkVisualIdleTimer == null) return;
            _committedInkVisualIdleTimer.Stop();
            _committedInkVisualIdleTimer.Tick -= CommittedInkVisualIdleTimer_Tick;
            _committedInkVisualIdleTimer = null;
        }

        private void CommittedInkVisualIdleTimer_Tick(object sender, EventArgs e)
            => ReleaseCommittedInkVisualCacheIfIdle();

        private void ReleaseCommittedInkVisualCacheIfIdle()
        {
            StopCommittedInkVisualIdleTimer();
            if (_committedInkSelfRender
                || (_rawInputInitialized && (HasActiveRawInput || HasActiveCanvasRawMouse())))
                return;

            ClearCommittedStrokeVisuals();
            _committedRebuildNeeded = true;
            _committedGestureMatrix = Matrix.Identity;
            if (CommittedInkLayer != null)
                CommittedInkLayer.RenderTransform = Transform.Identity;
        }

        /// <summary>
        /// 双指手势实时同步 CommittedInkLayer：使用 GPU MatrixTransform 零重绘跟随，
        /// 仅在部分选区移动时才标记按需重建，避免整帧卡顿或手势结束后回闪旧位置。
        /// </summary>
        internal void SyncCommittedInkLayerForGesture(Matrix deltaMatrix, bool allStrokesTransformed)
        {
            if (CommittedInkLayer == null || IsGpuInkActive) return;

            if (!allStrokesTransformed)
            {
                _committedGestureMatrix = Matrix.Identity;
                CommittedInkLayer.RenderTransform = Transform.Identity;
                _committedRebuildNeeded = true;
                if (_committedInkSelfRender && CommittedInkLayer.Visibility == Visibility.Visible)
                {
                    RebuildCommittedStrokeVisuals();
                    _committedRebuildNeeded = false;
                }
                return;
            }

            // 注意：_rawInkPresenter.Opacity == 0 时显示的是 CommittedInkLayer，
            // 先把矩阵累积到 GPU RenderTransform 上做到 120Hz 零延迟跟随，同时标记底层模型已变化，
            // 这样下次从 InkPresenter 切回 CommittedInkLayer 时一定会重建新坐标，绝不回闪旧位置。
            _committedGestureMatrix = Matrix.Multiply(_committedGestureMatrix, deltaMatrix);
            _committedRebuildNeeded = true;
            if (_committedInkSelfRender)
            {
                var transform = new MatrixTransform(_committedGestureMatrix);
                if (transform.CanFreeze) transform.Freeze();
                CommittedInkLayer.RenderTransform = transform;
            }
        }

        private void RebuildCommittedStrokeVisuals()
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            ClearCommittedStrokeVisuals();
            if (inkCanvas?.Strokes == null) return;
            EnsureCommittedBatchVisual();
            int strokeCount = inkCanvas.Strokes.Count;
            foreach (Stroke stroke in inkCanvas.Strokes)
                AddCommittedStrokeVisual(stroke);
            stopwatch.Stop();

            if (strokeCount >= 256)
            {
                LogHelper.WriteLogToFile(
                    $"[Raw输入] 批量重建已提交墨迹：笔画={strokeCount}，耗时={stopwatch.ElapsedMilliseconds}ms，"
                    + $"Visual={(_committedBatchHost == null ? 0 : 1)}",
                    stopwatch.ElapsedMilliseconds >= 50
                        ? LogHelper.LogType.Warning
                        : LogHelper.LogType.Info);
            }
        }

        private void ClearCommittedStrokeVisuals()
        {
            foreach (Stroke stroke in _committedStrokeVisuals.Keys)
                UnsubscribeCommittedStroke(stroke);
            if (_committedBatchHost != null && _committedBatchVisual != null)
                _committedBatchHost.RemoveVisual(_committedBatchVisual);
            _committedBatchDrawing?.Children.Clear();
            _committedStrokeVisuals.Clear();
            _committedBatchVisual = null;
            _committedBatchDrawing = null;
            _committedBatchHost = null;
        }

        private void AddCommittedStrokeVisual(Stroke stroke)
        {
            if (stroke == null || CommittedInkLayer == null) return;
            if (_committedStrokeVisuals.ContainsKey(stroke)) return;

            EnsureCommittedBatchVisual();
            if (_committedBatchDrawing == null) return;

            DrawingGroup drawing = BuildCommittedStrokeVisual(stroke);
            if (drawing == null) return;
            _committedBatchDrawing.Children.Add(drawing);
            _committedStrokeVisuals[stroke] = drawing;

            // 笔画加入集合后还会被干墨后处理（笔锋重算、拉直、手写美化等）改写点位/属性。
            // 自绘层必须跟着重画，否则书写期间显示的是后处理前的“硬笔”外观，抬笔切回
            // InkPresenter 后笔锋才出现。
            stroke.StylusPointsChanged += OnCommittedStrokeContentChanged;
            stroke.StylusPointsReplaced += OnCommittedStrokePointsReplaced;
            stroke.DrawingAttributesChanged += OnCommittedStrokeAttributesChanged;
        }

        private void RemoveCommittedStrokeVisual(Stroke stroke)
        {
            if (stroke == null) return;
            UnsubscribeCommittedStroke(stroke);
            if (!_committedStrokeVisuals.TryGetValue(stroke, out var drawing)) return;
            _committedStrokeVisuals.Remove(stroke);
            _committedBatchDrawing?.Children.Remove(drawing);
        }

        private void UnsubscribeCommittedStroke(Stroke stroke)
        {
            if (stroke == null) return;
            stroke.StylusPointsChanged -= OnCommittedStrokeContentChanged;
            stroke.StylusPointsReplaced -= OnCommittedStrokePointsReplaced;
            stroke.DrawingAttributesChanged -= OnCommittedStrokeAttributesChanged;
        }

        private void OnCommittedStrokeContentChanged(object sender, EventArgs e)
            => RefreshCommittedStrokeVisual(sender as Stroke);

        private void OnCommittedStrokePointsReplaced(object sender, StylusPointsReplacedEventArgs e)
            => RefreshCommittedStrokeVisual(sender as Stroke);

        private void OnCommittedStrokeAttributesChanged(object sender, PropertyDataChangedEventArgs e)
            => RefreshCommittedStrokeVisual(sender as Stroke);

        /// <summary>已提交笔画的点位/属性变化后，重画它自己的静态视觉（保持原有 Z 序）。</summary>
        private void RefreshCommittedStrokeVisual(Stroke stroke)
        {
            if (stroke == null) return;
            if (!_committedStrokeVisuals.TryGetValue(stroke, out var oldDrawing)) return;

            // 自绘层当前不可见（选择/手势等）：留到下次切回自绘层时整体重建，
            // 避免不可见期间为每次选区变换重复光栅化。
            if (!_committedInkSelfRender)
            {
                _committedRebuildNeeded = true;
                return;
            }

            using (DrawingContext dc = oldDrawing.Open())
                stroke.Draw(dc);
        }

        /// <summary>
        /// 把一条已提交笔画画成独立的 DrawingGroup，并挂到单一批量 DrawingVisual 下。
        /// 直接调用 <see cref="Stroke.Draw"/>，保证外观与 InkPresenter 一致，同时避免
        /// 每条笔画各占一个 Visual 合成节点。
        /// </summary>
        private DrawingGroup BuildCommittedStrokeVisual(Stroke stroke)
        {
            if (stroke == null) return null;
            var drawing = new DrawingGroup();
            using (DrawingContext dc = drawing.Open())
                stroke.Draw(dc);
            return drawing;
        }

        private void EnsureCommittedBatchVisual()
        {
            if (CommittedInkLayer == null) return;

            _committedBatchDrawing ??= new DrawingGroup();
            if (_committedBatchVisual == null)
            {
                _committedBatchVisual = new DrawingVisual();
                using (DrawingContext dc = _committedBatchVisual.RenderOpen())
                    dc.DrawDrawing(_committedBatchDrawing);
            }

            if (ReferenceEquals(_committedBatchHost, CommittedInkLayer)) return;
            _committedBatchHost?.RemoveVisual(_committedBatchVisual);
            CommittedInkLayer.AddVisual(_committedBatchVisual);
            _committedBatchHost = CommittedInkLayer;
        }

        /// <summary>停栈/关开关时还原：InkPresenter 重新显示，自绘层收起并清空缓存。</summary>
        private void RestoreCommittedInkSelfRender()
        {
            StopCommittedInkVisualIdleTimer();
            if (_rawInkPresenter != null)
                _rawInkPresenter.Opacity = 1;
            _committedInkSelfRender = false;
            if (CommittedInkLayer != null)
            {
                CommittedInkLayer.RenderTransform = Transform.Identity;
                CommittedInkLayer.Visibility = Visibility.Collapsed;
            }
            _committedGestureMatrix = Matrix.Identity;
            ClearCommittedStrokeVisuals();
        }

        /// <summary>每秒记录一次输入速率与窗口状态，便于现场排查「输入够但出帧不够」。</summary>
        private void LogWindowLayeredState()
        {
            if (!ShouldLogRawInputDiagnostics()) return;
            long now = Environment.TickCount64;
            if (now - _rawLastLayerLogTick < 1000 || _rawMainWindowHandle == IntPtr.Zero) return;
            _rawLastLayerLogTick = now;

            try
            {
                int exStyle = RawGetWindowLong(_rawMainWindowHandle, RawGwlExStyle);
                bool layered = (exStyle & RawWsExLayered) != 0;

                // 每秒输入速率：和帧率对比，区分「输入本身就这么稀」和「输入正常但渲染出不来」。
                long eventDelta = _rawEventCount - _diagLastEventCount;
                long frameDelta = _rawFrameCount - _diagLastFrameCount;
                _diagLastEventCount = _rawEventCount;
                _diagLastFrameCount = _rawFrameCount;

                string inkThread = Helpers.InkLiveRender.Enabled
                    ? Helpers.InkLiveRender.DescribeState()
                    : "关闭";
                string hostState = MultithreadedInkLayer == null
                    ? "null"
                    : $"vis={MultithreadedInkLayer.Visibility} "
                      + $"size={MultithreadedInkLayer.ActualWidth:F0}x{MultithreadedInkLayer.ActualHeight:F0} "
                      + $"parent={(VisualTreeHelper.GetParent(MultithreadedInkLayer) != null ? "Y" : "N")}";

                // 状态快照：触点/鼠标/笔画视觉/自绘层，用来复现「抬手消失 / 多指只有一根」。
                var contactDump = new System.Text.StringBuilder();
                foreach (var kv in _rawContacts)
                {
                    contactDump.Append(kv.Key).Append(kv.Value.StrokeActive ? 'A' : '-');
                    if (kv.Value.SuppressedByUi) contactDump.Append('S');
                    if (kv.Value.Palm) contactDump.Append('P');
                    contactDump.Append(' ');
                }
                var mouseDump = new System.Text.StringBuilder();
                foreach (var kv in _rawMice)
                {
                    mouseDump.Append(kv.Key).Append(kv.Value.StrokeActive ? 'A' : '-');
                    mouseDump.Append(' ');
                }

                LogHelper.WriteLogToFile(
                    $"[诊断] 输入 1秒 触点事件={eventDelta} HID帧={frameDelta} "
                    + $"活动触点={_rawContacts.Count} layered={layered} "
                    + $"tier={RenderCapability.Tier >> 16} 笔宽={inkCanvas?.DefaultDrawingAttributes?.Width:F1} "
                    + $"chrome={IsUsingWindowChromeRendering} "
                    + $"墨迹线程={inkThread} host[{hostState}] "
                    + $"笔画={inkCanvas?.Strokes.Count ?? -1} "
                    + $"显示={(_committedInkSelfRender ? "self" : "presenter")} "
                    + $"presenterOp={(_rawInkPresenter?.Opacity ?? -1):F2} "
                    + $"layer={CommittedInkLayer?.Visibility} "
                    + $"editing={inkCanvas?.EditingMode} frozen={IsCurrentPageFrozen} "
                    + $"活动笔=[{string.Join(",", _activeTouchStrokeIds)}] "
                    + $"实时笔=[{string.Join(",", _activeRealtimeTouchStrokeIds)}] "
                    + $"触点=[{contactDump}] 鼠标=[{mouseDump}] "
                    + $"视觉={StrokeVisualList.Count}/{VisualCanvasList.Count} 自绘={_committedStrokeVisuals.Count}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private long _rawLastLayerLogTick;
        private long _diagLastEventCount;
        private long _diagLastFrameCount;

        private const int RawGwlExStyle = -20;
        private const int RawWsExLayered = 0x00080000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int RawGetWindowLong(IntPtr hWnd, int nIndex);

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) return match;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        /// <summary>画布/窗口句柄还没就绪时，延后一个 Loaded 优先级再试一次（只重试一次，避免死循环）。</summary>
        /// <summary>
        /// 预测尾只在有新鲜输入时才有意义：手指停住/采样断流时必须立刻收掉，
        /// 否则会留在屏幕上形成明显的“甩尾”。
        /// </summary>
        private void ClearStalePredictions()
        {
            if (!InkWetInkRouteResolver.ResolveRealtimePrediction(Settings)) return;
            if (_rawModelers.Count == 0) return;

            double freq = System.Diagnostics.Stopwatch.Frequency;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var pair in _rawModelers)
            {
                double ageSeconds = (now - pair.Value.LastInputTimestamp) / freq;
                if (ageSeconds < 0.035) continue;
                if (StrokeVisualList.TryGetValue(pair.Key, out var visual))
                    visual.ClearPrediction();
            }
        }

        /// <summary>
        /// raw 存活检测：raw 侧长时间没有可处理的触摸帧、而 WPF 仍在收到触摸时，请求输入线程
        /// 重新注册 0x0D 数字化器。
        /// <para>判据只看 WPF 触摸：物理笔和鼠标不更新 _wpfLastInputTick，否则用笔书写时
        /// raw 本来就没有触摸帧，会被误判成“输入栈失效”并来回切到 WPF。</para>
        /// <para>只重注册，不回退 WPF、不拆栈：触摸始终由 raw 接管，重注册只用于抢回
        /// 可能被同进程其它窗口顶掉的注册。</para>
        /// </summary>
        private void MaybeDetectRawInputStall()
        {
            if (!_rawInputInitialized) return;
            if (_rawInputUsesHelper) return;

            long now = Environment.TickCount64;
            if (_rawLastInputTick == 0)
            {
                _rawLastInputTick = now;
                return;
            }
            if (now - _rawLastInputTick <= 2000) return;
            if (now - _wpfLastInputTick > 500) return; // WPF 侧也没有触摸：只是没人在用触摸

            if (now - _rawWatchdogRestartTick < 5000) return;
            _rawWatchdogRestartTick = now;

            LogHelper.WriteLogToFile(
                $"[Raw输入] raw 已 {now - _rawLastInputTick}ms 没有可处理的触摸帧，"
                + "但 WPF 刚收到触摸：请求重新注册 0x0D（不回退 WPF）",
                LogHelper.LogType.Warning);
            if (!InputThread.RequestReRegister())
                LogHelper.WriteLogToFile("[Raw输入] 重新注册请求失败：输入线程未运行",
                    LogHelper.LogType.Warning);
            _rawLastInputTick = now;
        }

        private void ScheduleRawInputInitRetry()
        {
            if (_rawInitRetryScheduled) return;
            _rawInitRetryScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _rawInitRetryScheduled = false;
                if (IsRawInputStackEnabled && !_rawInputInitialized) InitializeRawInputStack();
            }));
        }

        /// <summary>
        /// 设置页切换输入模式后立即应用：RawInput → 启动输入线程并关闭 WPF 手势；
        /// WPF → 停输入线程并恢复 WPF Manipulation。两种模式不会同时工作。
        /// </summary>
        internal void ApplyRawInputModeChange()
        {
            try
            {
                SyncWinRTInkPipelineWithLogicalTool();
                SyncNativeCurveSmoothing();
                var route = ResolveCurrentInkWetInkRoute();
                if (route.EffectiveInputProvider == InkInputProvider.RawInput)
                {
                    if (!_rawInputInitialized)
                        InitializeRawInputStack();
                }
                else
                {
                    if (_rawInputInitialized)
                        ShutdownRawInputStack();
                    if (route.EffectiveInputProvider == InkInputProvider.Wpf
                        && inkCanvas != null)
                    {
                        inkCanvas.IsManipulationEnabled = true;
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Raw输入] 切换输入模式失败：{ex}", LogHelper.LogType.Error);
            }
        }

        private void ShutdownRawInputStack()
        {
            bool wasInitialized = _rawInputInitialized;
            _rawInputInitialized = false;
            CancelRawFloatingBarDrag();

            // 停栈时还原：InkPresenter 重新显示、自绘层收起、事件解绑。
            RestoreCommittedInkSelfRender();
            UnsubscribeCommittedStrokes();

            try
            {
                PreviewTouchDown -= MainWindow_RawInputTouchRouterDown;
                PreviewTouchMove -= MainWindow_RawInputTouchRouterMove;
                PreviewTouchUp -= MainWindow_RawInputTouchRouterUp;
                PreviewStylusDown -= MainWindow_RawInputStylusRouter;
                PreviewStylusMove -= MainWindow_RawInputStylusRouter;
                PreviewStylusUp -= MainWindow_RawInputStylusRouter;
                PreviewMouseDown -= MainWindow_RawInputMouseRouterDown;
                PreviewMouseMove -= MainWindow_RawInputMouseRouterMove;
                PreviewMouseUp -= MainWindow_RawInputMouseRouterUp;
                ShutdownRawMouse();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _rawSuppressedWpfTouches.Clear();
            _rawSuppressedWpfStyli.Clear();
            _rawSuppressedWpfPenIds.Clear();
            _rawFinishingWpfPenUpTimestamps.Clear();

            try
            {
                if (_rawInputFlushTimer != null)
                {
                    _rawInputFlushTimer.Stop();
                    _rawInputFlushTimer.Tick -= RawInputFlushTimer_Tick;
                    _rawInputFlushTimer = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            if (wasInitialized)
            {
                try { AbortRawContacts(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            DisposeRawInputWindowHook();

            try { _rawInputHelperClient?.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _rawInputHelperClient = null;
            _rawInputUsesHelper = false;

            try { InputThread.Stop(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            RawInputDiagnostics.Sink = null;
            _rawContactTracker = null;
            _rawPenContactTracker = null;
            _rawHidDeviceHandles.Clear();
            _rawPenDeviceHandles.Clear();
            _rawSizeDiagLogged.Clear();
            _rawDrainPending = false;
            _rawInputReadIndex = 0;
            _rawInputItems.Clear();
            _rawMainWindowHandle = IntPtr.Zero;
            try { ResetPenCursorInteractionState(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            // 退出 RawInput 模式后把 WPF 手势能力还回去（设置关闭并重启时生效）。
            try
            {
                if (inkCanvas != null && !IsRawInputStackEnabled)
                    inkCanvas.IsManipulationEnabled = true;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void DisposeRawInputWindowHook()
        {
            if (_rawInputHwndSource == null) return;
            try { _rawInputHwndSource.RemoveHook(RawInputStackWndProc); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _rawInputHwndSource = null;
        }

        // ================= 输入线程唤醒 =================

        private void QueueRawInputDrainFromHelper()
        {
            if (!_rawInputInitialized || !_rawInputUsesHelper)
                return;
            QueueRawInputDrain();
        }

        private void QueueRawInputDrain(DispatcherPriority priority = DispatcherPriority.Normal)
        {
            if (_rawDrainPending || Dispatcher.HasShutdownStarted)
                return;
            _rawDrainPending = true;
            Dispatcher.BeginInvoke(new Action(DrainRawInput), priority);
        }

        private void OnRawInputHelperFaulted(string reason)
        {
            if (!_rawInputInitialized || !_rawInputUsesHelper
                || _rawInputHelperFaultHandling || Dispatcher.HasShutdownStarted)
                return;

            _rawInputHelperFaultHandling = true;
            _rawInputForceLocal = true;
            _rawInputUsesHelper = false;
            LogHelper.WriteLogToFile(
                $"[Raw输入] {reason}；本次运行回退到进程内 RawInput",
                LogHelper.LogType.Warning);

            var failedClient = _rawInputHelperClient;
            _rawInputHelperClient = null;
            try { failedClient?.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try { ShutdownRawInputStack(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                try
                {
                    _rawInputForceLocal = true;
                    if (IsRawInputStackEnabled && !_rawInputInitialized)
                        InitializeRawInputStack();
                }
                finally
                {
                    _rawInputHelperFaultHandling = false;
                }
            }));
        }

        private IntPtr RawInputStackWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_rawInputInitialized && InputThread.WakeMessage != 0
                && msg == InputThread.WakeMessage)
            {
                if (_rawInputUsesHelper)
                    QueueRawInputDrainFromHelper();
                else
                    QueueRawInputDrain();
            }
            return IntPtr.Zero;
        }

        private void DrainRawInput()
        {
            _rawDrainPending = false;
            if (!_rawInputInitialized || _rawContactTracker == null || _rawPenContactTracker == null) return;

            if (_rawInputReadIndex >= _rawInputItems.Count)
            {
                _rawInputItems.Clear();
                _rawInputReadIndex = 0;
                if (_rawInputUsesHelper)
                    _rawInputHelperClient?.ResetWakePending();
                bool hasItems = _rawInputUsesHelper
                    ? _rawInputHelperClient?.Drain(_rawInputItems) > 0
                    : InputThread.Drain(_rawInputItems);
                if (!hasItems)
                    return;
            }

            long drainStart = System.Diagnostics.Stopwatch.GetTimestamp();
            bool yielded = false;
            int processedInPass = 0;
            BeginDirectCompositionLiveSyncBatch();
            try
            {
                if (!CanRawStackOwnTouchInput() && CountActiveCanvasRawContacts() > 0)
                    AbortRawContacts();

                while (_rawInputReadIndex < _rawInputItems.Count)
                {
                    if (processedInPass > 0
                        && System.Diagnostics.Stopwatch.GetTimestamp() - drainStart >= RawDrainTimeBudgetTicks)
                    {
                        yielded = true;
                        break;
                    }

                    var item = _rawInputItems[_rawInputReadIndex++];
                    processedInPass++;
                    long processStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (item.Ticks > 0)
                        InkLatencyStats.ReportInputQueue(
                            InkLatencyStats.TicksToMilliseconds(processStart - item.Ticks));

                    if (item.IsMouse)
                    {
                        HandleRawMouseEvent(item.Mouse, item.Ticks);
                    }
                    else if (item.Frames != null)
                    {
                        foreach (var frame in item.Frames)
                            ProcessRawFrame(frame, item.Ticks);
                    }

                    InkLatencyStats.ReportProcessing(
                        InkLatencyStats.TicksToMilliseconds(
                            System.Diagnostics.Stopwatch.GetTimestamp() - processStart));
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Raw输入] 处理报文异常：{ex}", LogHelper.LogType.Error);
            }
            finally
            {
                if (_rawInputReadIndex >= _rawInputItems.Count)
                {
                    _rawInputItems.Clear();
                    _rawInputReadIndex = 0;
                }
                FlushRawMouseCursorOverlay();
                RealtimeInkFrameScheduler.Flush();
                EndDirectCompositionLiveSyncBatch();
                UpdateCommittedInkRendering();
                // The input debug overlay rebuilds WPF visuals. Updating it for every
                // high-rate input batch makes the UI thread compete with ink rendering;
                // the 30 ms flush timer owns that diagnostic refresh instead.
                MaybeLogInputRate();
                if (yielded)
                    QueueRawInputDrain(DispatcherPriority.Input);
            }
        }

        private long _inputDiagLastTick;
        private long _inputDiagLastEventCount;
        private long _inputDiagLastFrameCount;

        /// <summary>每秒记录一次原始输入速率（在真正的输入处理路径里，避免被别的异常吞掉）。</summary>
        private void MaybeLogInputRate()
        {
            if (!ShouldLogRawInputDiagnostics()) return;
            long now = Environment.TickCount64;
            if (now - _inputDiagLastTick < 1000) return;
            _inputDiagLastTick = now;

            try
            {
                long events = _rawEventCount - _inputDiagLastEventCount;
                long frames = _rawFrameCount - _inputDiagLastFrameCount;
                _inputDiagLastEventCount = _rawEventCount;
                _inputDiagLastFrameCount = _rawFrameCount;

                string layered = "?";
                try
                {
                    layered = ((RawGetWindowLong(_rawMainWindowHandle, RawGwlExStyle)
                                & RawWsExLayered) != 0).ToString();
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                LogHelper.WriteLogToFile(
                    "[诊断] 输入 1秒 事件=" + events + " HID帧=" + frames
                    + " 触点=" + _rawContacts.Count + " layered=" + layered
                    + " " + InkLatencyStats.Describe(
                        Helpers.InkLiveRender.Enabled && Helpers.InkLiveRender.IsReady)
                    + (_rawInputUsesHelper
                        ? " helper丢=" + (_rawInputHelperClient?.DroppedItems ?? 0)
                        : ""),
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile("[诊断] 输入统计失败: " + ex.Message,
                    LogHelper.LogType.Warning);
            }
        }

        private void RawInputFlushTimer_Tick(object sender, EventArgs e)
        {
            if (!_rawInputInitialized || _rawContactTracker == null || _rawPenContactTracker == null) return;

            MaybeDetectRawInputStall();
            ClearStalePredictions();

            try
            {
                _rawContactEvents.Clear();
                if (_rawContactTracker.FlushPendingLifts(_rawContactEvents))
                {
                    foreach (var ev in _rawContactEvents)
                    {
                        ProcessRawFloatingBarDragEvent(ev);
                        ProcessRawContactEvent(ev, 0);
                    }
                }
                if (_rawPenContactTracker.FlushPendingLifts(_rawContactEvents))
                {
                    foreach (var ev in _rawContactEvents)
                    {
                        ContactTracker.ContactEvent routed = OffsetRawPenContactEvent(ev);
                        ProcessRawFloatingBarDragEvent(routed);
                        ProcessRawContactEvent(routed, 0, true);
                    }
                }

                FlushRawFloatingBarDragStale();
                FlushStaleRawContacts();
                // 手掌多指按住不动时没有 Move 事件，靠这里在标定窗口到期后完成判定。
                EvaluateRawPalmGroup();
                FlushStaleRawMouseContacts();
                UpdateRawMouseMode();
                UpdateCommittedInkRendering();
                LogWindowLayeredState();

                // 输入线程异常 / 设备被拔掉时，触点表可能永远不空；这里只做“已经空了但状态没恢复”的兜底。
                if (CountActiveCanvasRawContacts() == 0 && !HasActiveCanvasRawMouse() && _rawStackHasWriting)
                    RestoreRawEditingModeIfIdle();
                UpdateTouchDebugOverlay();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        // ================= 帧处理 =================

        private void ProcessRawFrame(RawHidTouch.RawFrame frame, long ticks)
        {
            bool isPenFrame = IsRawPenFrame(frame);
            if (isPenFrame)
            {
                if (frame.DeviceHandle != IntPtr.Zero)
                {
                    _rawHidDeviceHandles.Add(frame.DeviceHandle);
                    _rawPenDeviceHandles.Add(frame.DeviceHandle);
                }
                if (HasUsableRawPenContact(frame))
                {
                    _rawPenInputObserved = true;
                    _rawLastPenTick = Environment.TickCount64;
                }
                if (IsRawPenOwnedByWpf() || IsWpfFallbackPenActive())
                    return;
                if (IsWpfFallbackPenGraceActive())
                {
                    if (!HasPressedRawPenContact(frame))
                        _rawWpfFallbackPenSuppressUntilTick = 0;
                    return;
                }
            }

            if (_rawInputUsesHelper)
            {
                if (frame.DeviceHandle != IntPtr.Zero)
                {
                    _rawHidDeviceHandles.Add(frame.DeviceHandle);
                    if (isPenFrame) _rawPenDeviceHandles.Add(frame.DeviceHandle);
                }
            }
            else if (!IsRawHidDevice(frame.DeviceHandle))
            {
                return;
            }
            if (isPenFrame && frame.DeviceHandle != IntPtr.Zero)
                _rawPenDeviceHandles.Add(frame.DeviceHandle);
            _rawFrameCount++;
            Helpers.HudDiagnosticsRuntime.NotifyCanvasActivity();
            _rawLastInputTick = Environment.TickCount64;
            if (isPenFrame)
                _rawLastPenTick = _rawLastInputTick;
            else
                _rawLastTouchTick = _rawLastInputTick;
            _rawLastDevice = frame.Device ?? "-";

            if (!isPenFrame)
                LogRawSizeDiagnosticsOnce(frame);

            _rawTrackInputs.Clear();
            foreach (var contact in frame.Contacts)
            {
                if (!TryConvertRawContact(contact, out double x, out double y,
                        out double width, out double height))
                    continue;

                float pressure = contact.Pressure01.HasValue
                    ? (float)contact.Pressure01.Value
                    : 0.5f;
                // Graphics tablets typically do not declare ContactId (0x0D:0x51).
                // Use the pen link slot as a stable CID on the isolated pen tracker so fast
                // pen strokes do not split under ContactTracker's nearest-neighbor radius.
                bool hasCid = isPenFrame ? true : contact.HasCid;
                int contactId = isPenFrame && !contact.HasCid ? contact.Link : contact.ContactId;
                _rawTrackInputs.Add(new ContactTracker.TrackIn(
                    contact.Link,
                    hasCid,
                    contactId,
                    contact.Down,
                    (float)x,
                    (float)y,
                    (float)width,
                    (float)height,
                    pressure,
                    contact.WLogical,
                    contact.HLogical));
            }

            _rawContactEvents.Clear();
            ContactTracker tracker = isPenFrame ? _rawPenContactTracker : _rawContactTracker;
            tracker.Sync(_rawTrackInputs, frame.CountZero, _rawContactEvents);
            if (!isPenFrame)
                PublishRawFrameToCalibration(_rawTrackInputs);
            foreach (var ev in _rawContactEvents)
            {
                ContactTracker.ContactEvent routed = isPenFrame
                    ? OffsetRawPenContactEvent(ev)
                    : ev;
                ProcessRawFloatingBarDragEvent(routed);
                ProcessRawContactEvent(routed, ticks, isPenFrame);
            }

            if (!isPenFrame)
                PublishRawFrameToPalmPreview(frame);
        }

        private static bool HasUsableRawPenContact(RawHidTouch.RawFrame frame)
        {
            if (frame?.Contacts == null) return false;
            for (int i = 0; i < frame.Contacts.Count; i++)
            {
                RawHidTouch.RawContact contact = frame.Contacts[i];
                if (contact != null
                    && contact.XLogMax > contact.XLogMin
                    && contact.YLogMax > contact.YLogMin)
                    return true;
            }
            return false;
        }

        private static bool HasPressedRawPenContact(RawHidTouch.RawFrame frame)
        {
            if (frame?.Contacts == null) return false;
            for (int i = 0; i < frame.Contacts.Count; i++)
            {
                RawHidTouch.RawContact contact = frame.Contacts[i];
                if (contact != null
                    && contact.Down
                    && contact.XLogMax > contact.XLogMin
                    && contact.YLogMax > contact.YLogMin)
                    return true;
            }
            return false;
        }

        private bool IsWpfFallbackPenActive()
            => _rawWpfFallbackPenSuppressUntilTick == long.MaxValue;

        private bool IsWpfFallbackPenGraceActive()
            => _rawWpfFallbackPenSuppressUntilTick != 0
               && _rawWpfFallbackPenSuppressUntilTick != long.MaxValue
               && Environment.TickCount64 <= _rawWpfFallbackPenSuppressUntilTick;

        private static ContactTracker.ContactEvent OffsetRawPenContactEvent(
            ContactTracker.ContactEvent ev)
        {
            return new ContactTracker.ContactEvent(
                ev.StableId + RawPenStableIdOffset,
                ev.Kind,
                ev.X,
                ev.Y,
                ev.W,
                ev.H,
                ev.Pressure01,
                ev.RawW,
                ev.RawH);
        }

        /// <summary>
        /// 用 RawInput 的 HID 绝对屏幕像素驱动浮动工具栏把手拖动。
        /// 仅在 Down 命中把手后跟踪该触点，Move/Up 不再做命中判定；不改变 WPF/WISP 坐标路径。
        /// </summary>
        private void ProcessRawFloatingBarDragEvent(ContactTracker.ContactEvent ev)
        {
            if (ev.Kind == ContactTracker.Kind.Move || ev.Kind == ContactTracker.Kind.Up)
            {
                if (ev.StableId != _rawFloatingBarDragStableId) return;
            }
            else if (ev.Kind == ContactTracker.Kind.Down)
            {
                if (_rawFloatingBarDragStableId >= 0) return;
            }
            else
            {
                return;
            }

            var toolbarWindow = _floatingToolbarWindow;
            if (toolbarWindow == null || !toolbarWindow.IsVisible)
            {
                if (ev.Kind != ContactTracker.Kind.Down) CancelRawFloatingBarDrag();
                return;
            }

            if (!TryGetRawScreenPixel(ev.X, ev.Y, out int screenX, out int screenY))
                return;

            var screenPx = new Point(screenX, screenY);
            switch (ev.Kind)
            {
                case ContactTracker.Kind.Down:
                    if (!IsRawScreenOverFloatingToolbarWindow(screenX, screenY)) return;
                    if (toolbarWindow.TryBeginRawTouchDrag(ev.StableId, screenPx))
                    {
                        _rawFloatingBarDragStableId = ev.StableId;
                        _rawFloatingBarDragLastSeenTick = Environment.TickCount64;
                    }
                    break;
                case ContactTracker.Kind.Move:
                    _rawFloatingBarDragLastSeenTick = Environment.TickCount64;
                    toolbarWindow.UpdateRawTouchDrag(ev.StableId, screenPx);
                    break;
                case ContactTracker.Kind.Up:
                    _rawFloatingBarDragStableId = -1;
                    toolbarWindow.EndRawTouchDrag(ev.StableId, screenPx);
                    break;
            }
        }

        private void FlushRawFloatingBarDragStale()
        {
            if (_rawFloatingBarDragStableId >= 0
                && Environment.TickCount64 - _rawFloatingBarDragLastSeenTick > RawContactTimeoutMs)
            {
                CancelRawFloatingBarDrag();
            }
        }

        private void CancelRawFloatingBarDrag()
        {
            if (_rawFloatingBarDragStableId < 0) return;
            int stableId = _rawFloatingBarDragStableId;
            _rawFloatingBarDragStableId = -1;
            _floatingToolbarWindow?.EndRawTouchDrag(stableId, screenPx: null, canceled: true);
        }

        private static readonly List<RawTouchCalibrationContact> _rawCalibrationContacts = new();

        /// <summary>把本帧换算后的接触尺寸送到触摸校准页，用于同时记录 RawInput 校准数据。</summary>
        private static void PublishRawFrameToCalibration(List<ContactTracker.TrackIn> inputs)
        {
            if (!RawTouchCalibrationBridge.HasSubscribers) return;
            _rawCalibrationContacts.Clear();
            for (int i = 0; i < inputs.Count; i++)
            {
                var contact = inputs[i];
                _rawCalibrationContacts.Add(new RawTouchCalibrationContact(
                    contact.W, contact.H, contact.Pressure01, contact.Down));
            }
            RawTouchCalibrationBridge.Publish(_rawCalibrationContacts);
        }

        /// <summary>把原始 HID 帧送到手掌擦预览窗；没有订阅者时直接返回。</summary>
        private static void PublishRawFrameToPalmPreview(RawHidTouch.RawFrame frame)
        {
            if (!PalmEraserPreviewBridge.HasSubscribers) return;
            if (frame.Contacts == null || frame.Contacts.Count == 0) return;

            var contacts = new List<ContactRect>(frame.Contacts.Count);
            RawHidTouch.RawContact first = null;
            int firstWidthLogical = 0;
            int firstHeightLogical = 0;
            bool hasRawOverride = RawSizeOverride.TryGetRaw(
                out int overrideRawWidth, out int overrideRawHeight);
            foreach (var contact in frame.Contacts)
            {
                if (!contact.Down) continue;
                first ??= contact;
                int widthLogical = hasRawOverride ? overrideRawWidth : contact.WLogical;
                int heightLogical = hasRawOverride ? overrideRawHeight : contact.HLogical;
                if (firstWidthLogical <= 0)
                {
                    firstWidthLogical = widthLogical;
                    firstHeightLogical = heightLogical;
                }
                contacts.Add(new ContactRect(
                    contact.ContactId, null, null, null,
                    contact.Nx, contact.Ny, contact.Pressure01,
                    widthLogical, heightLogical));
            }
            if (contacts.Count == 0 || first == null) return;

            var sample = new TouchSample("RawHID", null, null,
                contacts.Count == 1 ? contacts[0].P01 : null,
                $"{contacts.Count} contacts",
                WidthLogical: firstWidthLogical, HeightLogical: firstHeightLogical,
                XNorm: first.Nx, YNorm: first.Ny,
                Contacts: contacts,
                XLogMax: first.XLogMax, YLogMax: first.YLogMax,
                WidthLogMax: first.WLogMax, HeightLogMax: first.HLogMax,
                DeviceKey: frame.Device ?? string.Empty);
            PalmEraserPreviewBridge.Publish(sample);
        }

        /// <summary>每台设备首次出帧时记录一次原始宽高与量程，定位 0×0/尺寸异常。</summary>
        private void LogRawSizeDiagnosticsOnce(RawHidTouch.RawFrame frame)
        {
            if (frame.DeviceHandle == IntPtr.Zero) return;
            if (!_rawSizeDiagLogged.Add(frame.DeviceHandle)) return;

            RawHidTouch.RawContact first = null;
            if (frame.Contacts != null)
            {
                foreach (var contact in frame.Contacts)
                {
                    if (first == null) first = contact;
                    if (contact.Down) { first = contact; break; }
                }
            }
            if (first == null) return;

            LogHelper.WriteLogToFile(
                $"[Raw尺寸诊断] 设备={frame.Device} W={first.WLogical}/{first.WLogMax} " +
                $"H={first.HLogical}/{first.HLogMax} X={first.XLogical}/{first.XLogMax} " +
                $"Y={first.YLogical}/{first.YLogMax} P={first.Pressure01}",
                LogHelper.LogType.Trace);
        }

        /// <summary>
        /// 按句柄过滤报文来源，放行数字化器 0x0D:0x04/0x20/0x22/0x05
        /// （触摸屏 / 笔 / 手指 / 触摸板）。
        /// <para>只读库里的设备表缓存（<see cref="RawHidTouch.TryGetUsage"/>），不在这里重新枚举 HID：
        /// Scan 会枚举全部 RawInput 设备并逐个读 preparsed data，放在 UI 线程就是一次可见卡顿。
        /// 句柄还没进表说明设备刚出现，输入线程会自己限流重扫，丢这一帧即可。</para>
        /// </summary>
        private bool IsRawHidDevice(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            if (_rawHidDeviceHandles.Contains(handle)) return true;

            if (!RawHidTouch.TryGetUsage(handle, out ushort usagePage, out ushort usage))
                return false;

            if (!RawInputDeviceUsage.IsDigitizerUsage(usagePage, usage)) return false;

            _rawHidDeviceHandles.Add(handle);
            if (RawInputDeviceUsage.IsPenUsage(usagePage, usage)) _rawPenDeviceHandles.Add(handle);
            return true;
        }

        private bool IsRawPenFrame(RawHidTouch.RawFrame frame)
        {
            if (frame == null) return false;
            if (RawInputDeviceUsage.TryDecode(frame.DeviceName,
                    out ushort decodedPage, out ushort decodedUsage, out _))
                return RawInputDeviceUsage.IsPenUsage(decodedPage, decodedUsage);

            if (frame.DeviceHandle != IntPtr.Zero
                && RawHidTouch.TryGetUsage(frame.DeviceHandle, out ushort usagePage, out ushort usage))
                return RawInputDeviceUsage.IsPenUsage(usagePage, usage);

            return frame.DeviceHandle != IntPtr.Zero
                && _rawPenDeviceHandles.Contains(frame.DeviceHandle);
        }

        /// <param name="ticks">输入线程收到这条报文的 QPC 时刻；0 表示未知（定时器补发的抬手）。</param>
        private void ProcessRawContactEvent(ContactTracker.ContactEvent ev, long ticks)
            => ProcessRawContactEvent(ev, ticks, false);

        private void ProcessRawContactEvent(ContactTracker.ContactEvent ev, long ticks, bool isPenFrame)
        {
            _rawEventCount++;
            // Move 每秒上百条，写进 HUD 只会把 Down/Up 冲掉；调试行只保留落笔/抬手。
            if (ev.Kind != ContactTracker.Kind.Move)
                _rawLastEvent = $"{ev.Kind}#{ev.StableId}";
            switch (ev.Kind)
            {
                case ContactTracker.Kind.Down:
                    HandleRawContactDownWithKind(ev, ticks, isPenFrame);
                    break;
                case ContactTracker.Kind.Move:
                    HandleRawContactMove(ev, ticks);
                    break;
                case ContactTracker.Kind.Up:
                    HandleRawContactUp(ev);
                    break;
            }
        }

        /// <summary>诊断用：raw 丢弃触摸的原因（Trace 级，定位用完后应删除）。</summary>
        private void RawDiag(string message)
        {
            LogHelper.WriteLogToFile("[Raw诊断] " + message, LogHelper.LogType.Trace);
        }

        private void HandleRawContactDown(ContactTracker.ContactEvent ev, long ticks)
            => HandleRawContactDownWithKind(ev, ticks, false);

        private void HandleRawContactDownWithKind(ContactTracker.ContactEvent ev, long ticks, bool isPen)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;

            // 模式切换期间的接触整次丢弃：Move/Up 找不到触点状态自然不会起笔或提交。
            if (_modeTransitionInputGuardActive)
            {
                return;
            }

            // raw 只接管笔工具下的画布书写/画布手势（含视频展台的笔工具书写）。
            // 选择、橡皮、形状、黑板漫游、冻结页等一律交回 WPF 原生触摸与 Manipulation，
            // 否则会吞掉翻页按钮的点击和展台的双指缩放/旋转。
            if (!CanRawStackOwnTouchInput()) return;
            if (!TryGetRawScreenPixel(ev.X, ev.Y, out int screenX, out int screenY))
            {
                RawDiag($"按下丢弃：坐标换算失败 id={ev.StableId} canvas=({ev.X:F1},{ev.Y:F1})");
                return;
            }

            var point = new Point(ev.X, ev.Y);

            // 浮动工具栏拖动期间（含 ContinuousCanvasInput），把手上的触点整次留给工具栏。
            if (_rawFloatingBarDragStableId >= 0 && IsRawScreenOverFloatingToolbarWindow(screenX, screenY))
            {
                RawDiag($"按下抑制：id={ev.StableId} screen=({screenX},{screenY}) reason=raw-floating-bar-drag");
                return;
            }

            // 画布持续输入：不再判断输入是否落在画布上（含被其他应用窗口盖住的区域），一律进入画布书写。
            if (Settings?.Input?.ContinuousCanvasInput != true
                && !CanBeginRawInputAtScreenPoint(screenX, screenY, point, out string blockReason))
            {
                // UI 触点不属于画布 raw 会话，不写入 _rawContacts。否则窗口失活或手势清理
                // 会把它当成活动画布触点一起 Abort，导致工具栏按钮在触摸抬起前被取消。
                RawDiag($"按下抑制：id={ev.StableId} screen=({screenX},{screenY}) reason={blockReason}");
                return;
            }

            // 物理笔拥有本轮 RawInput 时，旁路落下的手指/手掌不参与双指手势或手掌擦，
            // 直到它抬起；避免休息的手掌取消正在写的笔迹。
            if (!isPen && HasActiveRawPenContact())
                return;

            if (!_rawContacts.TryGetValue(ev.StableId, out var state))
            {
                state = new RawContactState();
                _rawContacts[ev.StableId] = state;
            }
            state.IsPen = isPen;
            state.SuppressedByUi = false;
            state.LastSeenTick = Environment.TickCount64;
            state.LastX = ev.X;
            state.LastY = ev.Y;
            state.LastW = ev.W;
            state.LastH = ev.H;
            state.LastPressure = ev.Pressure01;
            state.LastRawW = ev.RawW;
            state.LastRawH = ev.RawH;
            MarkCanvasPointerSource(isMouse: false, isPen: isPen);
            if (!isPen)
                UpdateTouchCursorDot(point, active: true);

            if (isPen)
            {
                PrepareRawCanvasForPen(ev.StableId);
                BeginRawStroke(ev.StableId, state, point, ev.Pressure01, ticks);
                return;
            }

            RawDiag($"按下进入画布 id={ev.StableId} canvas=({point.X:F1},{point.Y:F1}) " +
                    $"W={ev.W:F2} H={ev.H:F2} raw={ev.RawW}×{ev.RawH} P={ev.Pressure01:F2} " +
                    $"multi={MultiTouchWritingEnabled} own={CanRawStackOwnTouchInput()} " +
                    $"contacts={_rawContacts.Count} palm={_rawPalmActive}");

            // 手掌状态自愈：手掌触点已不存在（抬起报文丢失/异常路径）时先清掉，
            // 否则过期的手掌标记会把之后的第一笔连续吞掉。
            if (_rawPalmActive)
            {
                bool stalePalm = _rawPalmGroupActive
                    ? _rawPalmGroupTracker.Count == 0
                    : _rawPalmStableId < 0 || !_rawContacts.ContainsKey(_rawPalmStableId);
                if (stalePalm)
                {
                    _rawPalmActive = false;
                    _rawPalmStableId = -1;
                    _rawPalmGroupActive = false;
                    _rawPalmGroupTracking = false;
                    _rawPalmGroupTracker.Reset();
                    _rawPalmGroupFirstDownTick = 0;
                    try { EndPalmEraser(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
            }

            // 手掌分组先记账：分组在标定窗口内判定，只有真正多指平铺时才升级为手掌擦。
            TryTrackRawPalmGroupDown(ev.StableId, state, point);

            // 手势结束后的剩余手指：本轮不落笔、不点击，直到全部抬起。
            // 只有确实还有其它活动触点时才继续抑制；若已经没有任何残留触点，
            // 说明标记过期（工具切换/窗口失活等路径曾漏清理），这里自愈放行，
            // 否则会把下一次落笔的第一笔吞掉。
            if (_rawGestureCompleted)
            {
                int activeTouches = CountActiveCanvasRawTouches();
                if (activeTouches <= 1)
                {
                    // 没有其他活动触点，属于过期标记，自愈放行。
                    _rawGestureCompleted = false;
                }
                else
                {
                    // 上一轮双指手势抬起了一指，现在第二指重新按下：立即清除抑制并恢复双指手势，
                    // 避免硬件断触/手抖断触后必须全抬手才能继续缩放。
                    _rawGestureCompleted = false;
                    if (!_rawPalmActive && !MultiTouchWritingEnabled
                        && !IsPendingRawPalmGroupGestureContest()
                        && CanStartRawCanvasGesture())
                    {
                        EnterRawGesture();
                    }
                    return;
                }
            }

            // 手掌擦进行中：非多指书写沿用整轮抑制；多指书写只抑制手掌触点，
            // 其他触点继续做面积判定并各自落笔。
            if (_rawPalmActive
                && (_rawPalmGroupActive
                    || !MultiTouchWritingEnabled
                    || ev.StableId == _rawPalmStableId))
                return;

            // 面积路线：能上报接触尺寸的触摸屏靠面积判手掌，单根接触就够，
            // 多指时每根各判各的；必须在双指手势之前尝试，否则手掌多触点会被当成手势。
            if (TryUpdateRawPalm(ev.StableId, state, point, ev.W, ev.H, ev.Pressure01)) return;

            // 多指书写：每个画布触点独立成笔。
            if (MultiTouchWritingEnabled)
            {
                _gpuInkHost?.SettleHeldPreviewNow();
                BeginRawStroke(ev.StableId, state, point, ev.Pressure01, ticks);
                return;
            }

            // 第二根手指落在画布上：RawInput 模式自己接管双指手势（仅统计画布上的有效触点，
            // 工具栏内抑制中的触点不计入双指手势）。
            if (CountActiveCanvasRawTouches() > 1)
            {
                if (_isVideoPresenterSpecialMode && _rawGestureActive && !_boothRawGestureHasMoved)
                    AnchorRawBoothGestureStabilizer();
                // 手势进行中又来第三根手指：保持当前手势，不重置基线。
                if (_rawPalmActive || _rawGestureActive) return;
                // 多指手掌擦候选还没过判定窗口时先不让双指手势抢走；
                // 即使第二指先落下，后续移动/窗口结束后仍会由 Move 分支补起手势。
                if (IsPendingRawPalmGroupGestureContest()) return;
                // 双指手势被用户关闭/当前页面不支持时，第二指直接忽略，
                // 不能把第一指已经开始的笔画取消掉。
                if (!CanStartRawCanvasGesture()) return;
                EnterRawGesture();
                return;
            }

            BeginRawStroke(ev.StableId, state, point, ev.Pressure01, ticks);
        }

        private void HandleRawContactMove(ContactTracker.ContactEvent ev, long ticks)
        {
            if (!_rawInputInitialized) return;

            RawContactState state = null;
            if (_rawContacts.TryGetValue(ev.StableId, out state))
            {
                if (state.SuppressedByUi) return;
                state.LastSeenTick = Environment.TickCount64;
                state.LastX = ev.X;
                state.LastY = ev.Y;
                state.LastW = ev.W;
                state.LastH = ev.H;
                state.LastPressure = ev.Pressure01;
                state.LastRawW = ev.RawW;
                state.LastRawH = ev.RawH;
            }

            if (state == null) return;

            var point = new Point(ev.X, ev.Y);

            if (state.IsPen)
            {
                if (!state.StrokeActive) return;
                int penStrokeId = RawStrokeIdBase + ev.StableId;
                if (!StrokeVisualList.TryGetValue(penStrokeId, out var penVisual)) return;
                try
                {
                    AppendRawSmoothedPoints(penVisual, penStrokeId, point, ev.Pressure01, ticks);
                    RealtimeInkFrameScheduler.RequestRedraw(penVisual);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return;
            }

            // 手掌分组优先：判定成立后本轮所有触点都不再书写，直接走擦除。
            if (state.PalmGroupTracked && UpdateRawPalmGroup(ev.StableId, state, point))
            {
                HideTouchCursorDot();
                return;
            }
            UpdateTouchCursorDot(point, active: true);

            if (_rawPalmActive)
            {
                if (ev.StableId == _rawPalmStableId && state.Palm)
                {
                    TryUpdateRawPalm(ev.StableId, state, point, ev.W, ev.H, ev.Pressure01);
                    return;
                }
                if (state.Palm || !MultiTouchWritingEnabled) return;
                // 多指书写：另一只手仍可继续写字；若本触点面积也达到手掌阈值，
                // TryUpdateRawPalm 只取消它自己的预览并标记为辅助手掌触点。
                if (TryUpdateRawPalm(ev.StableId, state, point, ev.W, ev.H, ev.Pressure01))
                    return;
            }
            else if (TryUpdateRawPalm(ev.StableId, state, point, ev.W, ev.H, ev.Pressure01))
            {
                return;
            }

            if (_rawGestureActive)
            {
                UpdateRawGesture();
                return;
            }
            if (_rawGestureCompleted)
            {
                if (CountActiveCanvasRawTouches() >= 2 && !_rawPalmActive && !MultiTouchWritingEnabled
                    && !IsPendingRawPalmGroupGestureContest() && CanStartRawCanvasGesture())
                {
                    _rawGestureCompleted = false;
                    EnterRawGesture();
                }
                return;
            }

            if (!_rawGestureActive && !_rawPalmActive && !MultiTouchWritingEnabled
                && CountActiveCanvasRawTouches() > 1
                && !IsPendingRawPalmGroupGestureContest()
                && CanStartRawCanvasGesture())
            {
                EnterRawGesture();
                return;
            }

            if (!state.StrokeActive) return;

            int strokeId = RawStrokeIdBase + ev.StableId;
            if (!StrokeVisualList.TryGetValue(strokeId, out var strokeVisual)) return;

            try
            {
                AppendRawSmoothedPoints(strokeVisual, strokeId, point, ev.Pressure01, ticks);
                RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>
        /// 实时平滑后的追加：模型器把这段位移按固定输出率拆步积分，追加平滑点；
        /// 未启用平滑 / 模型器缺失 / 时间戳异常时退回直接追加原始点。
        /// </summary>
        private void AppendRawSmoothedPoints(StrokeVisual strokeVisual, int strokeId,
            Point point, float pressure, long ticks)
        {
            double timeSeconds = RawTicksToSeconds(ticks);
            bool hasPrevTime = _rawEstimatorLastTimes.TryGetValue(strokeId, out double prevTime);
            if (!hasPrevTime) prevTime = timeSeconds;
            if (timeSeconds < prevTime) timeSeconds = prevTime;

            _rawWidthEstimators.TryGetValue(strokeId, out var estimator);
            estimator?.ObserveRawInput(point, pressure, timeSeconds);

            if (!InkWetInkRouteResolver.ResolveRealtimeSmoothing(Settings)
                || !_rawModelers.TryGetValue(strokeId, out var modeler))
            {
                float pf = estimator != null
                    ? estimator.AppendModeledPoint(point, pressure, timeSeconds)
                    : pressure;
                AppendDirectTouchPoint(strokeVisual, strokeId, point, pf);
                _rawEstimatorLastTimes[strokeId] = timeSeconds;
                return;
            }

            _rawModelerOutput.Clear();
            if (modeler.Update(point.X, point.Y, ticks, _rawModelerOutput) == 0)
            {
                // 时间戳倒流/断流重置：补原始点保持笔画连续
                float pf = estimator != null
                    ? estimator.AppendModeledPoint(point, pressure, timeSeconds)
                    : pressure;
                AppendDirectTouchPoint(strokeVisual, strokeId, point, pf);
                _rawEstimatorLastTimes[strokeId] = timeSeconds;
                return;
            }

            int outCount = _rawModelerOutput.Count;
            double span = Math.Max(0.0, timeSeconds - prevTime);
            for (int i = 0; i < outCount; i++)
            {
                double stepTime = prevTime + span * ((i + 1) / (double)outCount);
                Point outPt = _rawModelerOutput[i];
                float pf = estimator != null
                    ? estimator.AppendModeledPoint(outPt, pressure, stepTime)
                    : pressure;
                AppendDirectTouchPoint(strokeVisual, strokeId, outPt, pf);
            }
            _rawEstimatorLastTimes[strokeId] = timeSeconds;

            if (!InkWetInkRouteResolver.ResolveRealtimePrediction(Settings))
            {
                strokeVisual.ClearPrediction();
                return;
            }

            double ageSeconds = Math.Max(0.0,
                (System.Diagnostics.Stopwatch.GetTimestamp() - modeler.LastInputTimestamp)
                / (double)System.Diagnostics.Stopwatch.Frequency);
            modeler.BuildPrediction(ageSeconds, _rawPredictionOutput);
            strokeVisual.SetPredictionPoints(_rawPredictionOutput);
        }

        private void HandleRawContactUp(ContactTracker.ContactEvent ev)
        {
            if (!_rawInputInitialized) return;

            if (!_rawContacts.TryGetValue(ev.StableId, out var state))
                return;

            if (state.SuppressedByUi)
            {
                state.SuppressedByUi = false;
                _rawContacts.Remove(ev.StableId);
                if (!state.IsPen && CountActiveCanvasRawTouches() == 0)
                    HideTouchCursorDot();
                return;
            }

            if (!state.IsPen && state.PalmGroupTracked)
            {
                state.PalmGroupTracked = false;
                _rawPalmGroupTracker.Up(ev.StableId);
                // 手掌组里还有触点按着就继续擦；最后一根抬起才结束。
                if (_rawPalmGroupActive && !_rawPalmGroupTracker.TryGetCenter(out _, out _))
                    EndRawPalmGroup();
            }

            if (!state.IsPen && state.Palm && ev.StableId == _rawPalmStableId)
            {
                _rawPalmActive = false;
                _rawPalmStableId = -1;
                try { EndPalmEraser(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            else if (state.StrokeActive)
            {
                state.StrokeActive = false;
                try { CommitManualTouchStroke(RawStrokeIdBase + ev.StableId); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            _rawContacts.Remove(ev.StableId);
            if (!state.IsPen && CountActiveCanvasRawTouches() == 0)
                HideTouchCursorDot();

            if (!state.IsPen && _rawGestureActive)
            {
                // 第三指及以上抬起不影响当前双指手势。
                if (ev.StableId != _rawGestureId1 && ev.StableId != _rawGestureId2)
                {
                    // no-op
                }
                else if (CountActiveCanvasRawTouches() >= 2)
                {
                    // 仍有至少两根活动触点：无缝切到剩余两指并重置基线。
                    int newId1 = -1, newId2 = -1;
                    foreach (var pair in _rawContacts)
                    {
                        if (pair.Value.SuppressedByUi || pair.Value.IsPen) continue;
                        if (newId1 < 0) newId1 = pair.Key;
                        else { newId2 = pair.Key; break; }
                    }
                    if (newId1 >= 0 && newId2 >= 0)
                    {
                        _rawGestureId1 = newId1;
                        _rawGestureId2 = newId2;
                        _rawGestureHasBaseline = false;
                    }
                    else
                    {
                        EndRawGesture();
                    }
                }
                else
                {
                    // 仅剩 1 指或 0 指：结束当前轮并继续抑制残指误落笔；若第二指再次按下会立即恢复双指手势。
                    EndRawGesture();
                }
            }

            if (CountActiveCanvasRawContacts() == 0)
            {
                EndRawGesture(commitHistory: false, markCompleted: false);
                if (_rawPalmActive)
                {
                    _rawPalmActive = false;
                    _rawPalmStableId = -1;
                    _rawPalmGroupActive = false;
                    _rawPalmGroupTracking = false;
                    _rawPalmGroupTracker.Reset();
                    _rawPalmGroupFirstDownTick = 0;
                    try { EndPalmEraser(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                else if (_rawPalmGroupTracking || _rawPalmGroupActive)
                {
                    _rawPalmGroupActive = false;
                    _rawPalmGroupTracking = false;
                    _rawPalmGroupTracker.Reset();
                    _rawPalmGroupFirstDownTick = 0;
                }
                EndTouchInkInputIfIdle();
                RestoreRawEditingModeIfIdle();
                UpdateCommittedInkRendering();
            }
        }

        // ================= 书写 =================

        private bool HasActiveRawPenContact()
        {
            foreach (var state in _rawContacts.Values)
            {
                if (state.IsPen && !state.SuppressedByUi) return true;
            }
            return false;
        }

        private void PrepareRawCanvasForPen(int activePenStableId)
        {
            if (_rawGestureActive)
                EndRawGesture(commitHistory: false, markCompleted: false);
            _rawGestureCompleted = false;

            if (_rawPalmActive || _rawPalmGroupActive || _rawPalmGroupTracking)
            {
                _rawPalmActive = false;
                _rawPalmStableId = -1;
                _rawPalmGroupActive = false;
                _rawPalmGroupTracking = false;
                _rawPalmGroupTracker.Reset();
                _rawPalmGroupFirstDownTick = 0;
                if (isPalmEraserActive)
                {
                    try { EndPalmEraser(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
            }

            // 物理笔独占本轮 RawInput：取消触屏半成品并屏蔽仍按着的触点，
            // 防止双指手势或休息手掌抢走/取消笔迹。
            foreach (var pair in _rawContacts)
            {
                if (pair.Key == activePenStableId || pair.Value.IsPen) continue;
                pair.Value.SuppressedByUi = true;
                pair.Value.Palm = false;
                pair.Value.PalmGroupTracked = false;
                if (!pair.Value.StrokeActive) continue;
                pair.Value.StrokeActive = false;
                try { CancelPalmTouchPreview(RawStrokeIdBase + pair.Key); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _rawModelers.Remove(RawStrokeIdBase + pair.Key);
                _rawWidthEstimators.Remove(RawStrokeIdBase + pair.Key);
                _rawEstimatorLastTimes.Remove(RawStrokeIdBase + pair.Key);
            }
        }

        private void BeginRawStroke(int stableId, RawContactState state, Point point, float pressure,
            long ticks = 0)
        {
            int strokeId = RawStrokeIdBase + stableId;
            try
            {
                if (!_rawSavedEditingModeValid)
                {
                    // 手掌先落下时 EditingMode 已被手掌擦临时设为 None；
                    // Raw 书写恢复必须回到手掌落下前的笔模式。
                    _rawSavedEditingMode = isPalmEraserActive
                        && palmEraserPreviousEditingMode != InkCanvasEditingMode.None
                        ? palmEraserPreviousEditingMode
                        : inkCanvas.EditingMode;
                    _rawSavedEditingModeValid = true;
                }

                _rawStackHasWriting = true;
                // 与现有多指书写路径一致：raw 自己采集点，必须关掉 InkCanvas 内建墨迹。
                inkCanvas.EditingMode = InkCanvasEditingMode.None;

                state.StrokeActive = true;
                _activeTouchStrokeIds.Add(strokeId);

                // 立刻切换渲染归属，避免落笔第一帧还由 InkPresenter 画历史墨迹。
                UpdateCommittedInkRendering();

                // 多指书写时双指手势必须让位（与 WPF 的多指书写路径一致）；
                // 普通书写不碰它，双指仍然可以提升 Manipulation 平移/缩放画布。
                if (MultiTouchWritingEnabled)
                    BeginTouchInkInput();

                var strokeVisual = GetStrokeVisual(strokeId);
                RealtimeInkPerformanceMonitor.BeginStroke(
                    strokeVisual, RealtimeInkInputKind.TouchInterpolated);

                var da = inkCanvas.DefaultDrawingAttributes;
                bool isFixedWidthTool = IsFixedWidthInkToolActive(da);
                var widthMode = InkeysStrokeWidthEstimator.ResolveMode(
                    Settings,
                    state.IsPen ? StrokeInputSourceKind.Pen : StrokeInputSourceKind.Touch,
                    pressure,
                    isFixedWidthTool);
                double startTime = RawTicksToSeconds(ticks);
                var widthEstimator = new InkeysStrokeWidthEstimator();
                float startPressure = widthEstimator.Begin(
                    point,
                    (float)Math.Max(0.35, da.Width),
                    startTime,
                    widthMode,
                    pressure,
                    allowTouchHardwareUpgrade: !state.IsPen && widthMode != InkStrokeWidthMode.Fixed);
                _rawWidthEstimators[strokeId] = widthEstimator;
                _rawEstimatorLastTimes[strokeId] = startTime;

                AppendDirectTouchPoint(strokeVisual, strokeId, point, startPressure);
                if (strokeVisual.Stroke?.DrawingAttributes != null)
                    strokeVisual.Stroke.DrawingAttributes.IgnorePressure = widthMode == InkStrokeWidthMode.Fixed;
                RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);

                if (InkWetInkRouteResolver.ResolveRealtimeSmoothing(Settings))
                {
                    var rawModeler = new RealtimeStrokeModeler();
                    rawModeler.Reset(point.X, point.Y, ticks);
                    _rawModelers[strokeId] = rawModeler;
                }

                // 诊断：确认单指/多指两条路拿到的压感与笔宽是否一致。
                LogHelper.WriteLogToFile(
                    $"[Raw笔] 落笔 id={stableId} 模式={(MultiTouchWritingEnabled ? "多指" : "单指")} "
                    + $"p={pressure:F2} 宽={(strokeVisual.Stroke?.DrawingAttributes.Width ?? 0):F2} "
                    + $"ignoreP={strokeVisual.Stroke?.DrawingAttributes.IgnorePressure}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                state.StrokeActive = false;
                LogHelper.WriteLogToFile($"[Raw输入] 建立笔画失败：{ex}", LogHelper.LogType.Error);
            }
        }

        private void CancelRawStroke(int stableId, RawContactState state)
        {
            state.StrokeActive = false;
            int strokeId = RawStrokeIdBase + stableId;
            _rawModelers.Remove(strokeId);
            _rawWidthEstimators.Remove(strokeId);
            _rawEstimatorLastTimes.Remove(strokeId);
            try { CancelPalmTouchPreview(strokeId); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void CancelAllRawStrokes()
        {
            foreach (var pair in _rawContacts)
            {
                if (!pair.Value.StrokeActive) continue;
                pair.Value.StrokeActive = false;
                int strokeId = RawStrokeIdBase + pair.Key;
                try { CancelPalmTouchPreview(strokeId); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _rawModelers.Remove(strokeId);
                _rawWidthEstimators.Remove(strokeId);
                _rawEstimatorLastTimes.Remove(strokeId);
            }
        }

        /// <summary>
        /// 第二指落在画布：取消当前书写/鼠标注入，切换为 raw 双指手势。
        /// RawInput 模式下 WPF Manipulation 已关闭，手势必须由这里独立完成。
        /// </summary>
        private void EnterRawGesture()
        {
            CommitBoothInkPreview();
            CancelAllRawStrokes();

            if (_rawPalmActive || isPalmEraserActive)
            {
                _rawPalmActive = false;
                _rawPalmStableId = -1;
                try { EndPalmEraser(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            _rawGestureId1 = -1;
            _rawGestureId2 = -1;
            foreach (var pair in _rawContacts)
            {
                if (pair.Value.SuppressedByUi) continue;
                int stableId = pair.Key;
                if (_rawGestureId1 < 0)
                {
                    _rawGestureId1 = stableId;
                }
                else if (_rawGestureId2 < 0)
                {
                    _rawGestureId2 = stableId;
                    break;
                }
            }

            if (_rawGestureId1 < 0 || _rawGestureId2 < 0 || !CanStartRawCanvasGesture())
            {
                // 当前页面不支持手势：本轮只抑制输入，第二指不能变成新笔画。
                _rawGestureActive = false;
                _rawGestureCompleted = true;
                _rawGestureHasBaseline = false;
                return;
            }

            _rawGestureActive = true;
            _rawGestureCompleted = false;
            _rawGestureHasBaseline = false;
            if (_isVideoPresenterSpecialMode)
            {
                _boothRawGestureHasMoved = false;
                RawBoothGestureStabilizer.Reset();
                AnchorRawBoothGestureStabilizer();
            }
            // 手势期间关闭逐帧历史记录，结束时统一提交一条撤销记录。
            // 展台手势只变换预览/视图，不写入撤销历史（与既有约定一致）。
            if (!_isVideoPresenterSpecialMode && !IsBoardRoamingMode)
                BeginExternalCanvasGestureHistory();
        }

        /// <summary>
        /// 结束 raw 双指手势并提交撤销记录。raw 手势没有自己的历史快照，
        /// 每个触摸帧都走 Stroke_StylusPointsChanged 会把历史与点集克隆做满，
        /// 这里改为手势结束一次性提交。
        /// </summary>
        private void EndRawGesture(bool commitHistory = true, bool markCompleted = true)
        {
            CommitBoothInkPreview();
            if (commitHistory && _rawGestureActive)
                CommitExternalCanvasGestureHistory();
            _rawGestureActive = false;
            _rawGestureCompleted = markCompleted;
            _rawGestureHasBaseline = false;
            _rawGestureId1 = -1;
            _rawGestureId2 = -1;
            _boothRawGestureHasMoved = false;
            RawBoothGestureStabilizer.Reset();
        }

        private bool CanStartRawCanvasGesture()
        {
            if (IsCurrentPageFrozen || IsBoardRoamingMode) return false;
            if (drawingShapeMode != 0) return false;
            if (_pluginCanvasGestureHandler != null) return false;

            // 视频展台：raw 接管书写后，双指就是预览画面的平移/缩放（旋转按约定禁用）。
            if (_isVideoPresenterSpecialMode)
                return BoothTwoFingerTranslateEnabled || BoothTwoFingerZoomEnabled;

            return CanUseCanvasTwoFingerGesture();
        }

        private void UpdateRawGesture()
        {
            if (_isVideoPresenterSpecialMode)
            {
                UpdateRawBoothGestureFromContacts();
                return;
            }

            if (!_rawContacts.TryGetValue(_rawGestureId1, out var first)
                || !_rawContacts.TryGetValue(_rawGestureId2, out var second))
                return;

            double x1 = first.LastX, y1 = first.LastY;
            double x2 = second.LastX, y2 = second.LastY;
            double centerX = (x1 + x2) * 0.5;
            double centerY = (y1 + y2) * 0.5;
            double dx = x2 - x1, dy = y2 - y1;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double angle = Math.Atan2(dy, dx);

            if (!_rawGestureHasBaseline)
            {
                _rawGestureHasBaseline = true;
                _rawGestureLastCenterX = centerX;
                _rawGestureLastCenterY = centerY;
                _rawGestureLastDistance = distance;
                _rawGestureLastAngle = angle;
                return;
            }

            bool enableTranslate = GestureTwoFingerTranslateEnabledForCurrentContext;
            bool enableZoom = GestureTwoFingerZoomEnabledForCurrentContext;
            bool enableRotate = GestureTwoFingerRotationEnabledForCurrentContext;

            double deltaX = centerX - _rawGestureLastCenterX;
            double deltaY = centerY - _rawGestureLastCenterY;
            double scale = _rawGestureLastDistance > 1 ? distance / _rawGestureLastDistance : 1;
            double degrees = (angle - _rawGestureLastAngle) * 180.0 / Math.PI;

            // WPF Matrix 方法按调用顺序追加。先把上一帧指心平移到当前指心，
            // 再围绕当前指心缩放/旋转；否则先缩放后平移会用错支点，在双指平移时
            // 把逐触点上报的微小间距变化累积成明显的旋转、缩放和上下抖动。
            var matrix = Matrix.Identity;
            if (enableTranslate) matrix.Translate(deltaX, deltaY);
            if (enableRotate && Math.Abs(degrees) > 0.01)
                matrix.RotateAt(degrees, centerX, centerY);
            if (enableZoom && Math.Abs(scale - 1) > 0.0001)
                matrix.ScaleAt(scale, scale, centerX, centerY);

            bool changed = (enableTranslate && (Math.Abs(deltaX) > 0.01 || Math.Abs(deltaY) > 0.01))
                || (enableRotate && Math.Abs(degrees) > 0.01)
                || (enableZoom && Math.Abs(scale - 1) > 0.0001);
            if (changed)
            {
                _isApplyingCanvasGesture = true;
                try
                {
                    _canvasGestureDiagSource = "raw-touch";
                    ApplyCanvasGestureTransformation(matrix,
                        enableZoom ? new Vector(scale, scale) : new Vector(1, 1), enableZoom);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Raw输入] 双指手势失败：{ex.Message}", LogHelper.LogType.Warning);
                }
                finally { _isApplyingCanvasGesture = false; }
            }

            _rawGestureLastCenterX = centerX;
            _rawGestureLastCenterY = centerY;
            _rawGestureLastDistance = distance;
            _rawGestureLastAngle = angle;
        }

        private void RestoreRawEditingModeIfIdle()
        {
            if (!_rawStackHasWriting) return;
            if (CountActiveCanvasRawContacts() > 0 || HasActiveCanvasRawMouse()) return;

            _rawStackHasWriting = false;
            if (isPalmEraserActive)
            {
                try { EndPalmEraser(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            // 展台笔工具由 raw 接管时必须继续停在 None：恢复 Ink 会让 WPF DynamicRenderer
            // 在下一根手指按下时抢先在触摸线程起湿墨，和 raw 自绘争用 InkPresenter 导致崩溃。
            // 同时，展台当前已经切到漫游/套索/光标等非笔工具时，也不能把旧笔迹的 Ink
            // 快照恢复回来，否则漫游会变成 WPF 输入栈书写。
            bool boothNonPenTool = _isVideoPresenterSpecialMode
                && ResolveLogicalInkTool() != LogicalInkTool.Pen;
            if (!RawBoothInkKeepsWpfEditingNone && !boothNonPenTool && _rawSavedEditingModeValid && inkCanvas != null
                && inkCanvas.EditingMode == InkCanvasEditingMode.None
                && !IsCurrentPageFrozen)
            {
                inkCanvas.EditingMode = _rawSavedEditingMode;
            }
            _rawSavedEditingModeValid = false;
            EndTouchInkInputIfIdle();
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void AbortRawContacts()
        {
            bool hadRawState = _rawContacts.Count > 0
                || _rawPalmActive || _rawPalmGroupActive || _rawPalmGroupTracking
                || _rawGestureActive || _rawDecIds.Count > 0
                || _rawSuppressedWpfTouches.Count > 0 || _rawSuppressedWpfStyli.Count > 0
                || isPalmEraserActive;
            if (hadRawState)
                LogAbortDump("AbortRawContacts");
            foreach (var pair in _rawContacts)
            {
                if (!pair.Value.StrokeActive) continue;
                try { CancelPalmTouchPreview(RawStrokeIdBase + pair.Key); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _rawModelers.Remove(RawStrokeIdBase + pair.Key);
                _rawWidthEstimators.Remove(RawStrokeIdBase + pair.Key);
                _rawEstimatorLastTimes.Remove(RawStrokeIdBase + pair.Key);
            }
            _rawContacts.Clear();
            _rawPalmActive = false;
            _rawPalmStableId = -1;
            _rawPalmGroupActive = false;
            _rawPalmGroupTracking = false;
            _rawPalmGroupTracker.Reset();
            _rawPalmGroupFirstDownTick = 0;
            // 工具切换/失活会走到这里；必须清掉“本轮手势已结束”的抑制标记，
            // 否则切换回批注后的第一笔会被当作手势后的残留触点吞掉。
            EndRawGesture(markCompleted: false);
            _rawSuppressedWpfTouches.Clear();
            _rawSuppressedWpfStyli.Clear();
            _rawSuppressedWpfPenIds.Clear();
            _rawFinishingWpfPenUpTimestamps.Clear();
            _rawWpfFallbackPenId = -1;
            _rawWpfFallbackPenSuppressUntilTick = 0;

            foreach (int id in _rawDecIds)
                dec.Remove(id);
            _rawDecIds.Clear();

            if (isPalmEraserActive)
            {
                try { EndPalmEraser(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            RestoreRawEditingModeIfIdle();
        }

        // ================= 手掌擦 =================

        /// <summary>
        /// raw 栈的手掌擦前置条件。与 WPF 的 CanStartPalmEraser 保持一致：
        /// 多指书写期间仅允许面积路线；手掌触点只影响自身，不再取消其他手指的笔画。
        /// </summary>
        private bool CanStartRawPalmEraser()
            => GetPalmEraserRuntimeBlockReason(allowMultiTouchWriting: true) == null;

        /// <summary>
        /// 多点判手掌是否可用。设置页可独立开关这条路线，给只报坐标、
        /// 不报接触尺寸的触摸屏使用；参数与 WPF 栈共用同一套。
        /// </summary>
        private bool CanTrackRawPalmGroup()
        {
            return !MultiTouchWritingEnabled
                && Settings.Canvas.PalmMultiTouchEnabled
                && CanStartRawPalmEraser();
        }

        private void TryTrackRawPalmGroupDown(int stableId, RawContactState state, Point point)
        {
            // 单触点面积路线已经进手掌擦时，不再让后续触点把状态搅成两组。
            if (_rawPalmActive && !_rawPalmGroupActive) return;
            if (!_rawPalmGroupTracking && !_rawPalmGroupActive && _rawPalmGroupTracker.Count == 0)
                _rawPalmGroupTracking = CanTrackRawPalmGroup();
            if (!_rawPalmGroupTracking && !_rawPalmGroupActive) return;

            ApplyPalmGroupSettings(_rawPalmGroupTracker, "Raw");
            long now = Environment.TickCount64;
            if (_rawPalmGroupTracker.Count == 0) _rawPalmGroupFirstDownTick = now;
            _rawPalmGroupTracker.Down(stableId, point.X, point.Y, now);
            state.PalmGroupTracked = true;
        }

        private bool IsPendingRawPalmGroupGestureContest()
        {
            if (!_rawPalmGroupTracking && !_rawPalmGroupActive) return false;

            EvaluateRawPalmGroup();
            if (_rawPalmGroupActive) return true;
            if (!_rawPalmGroupTracking || _rawPalmGroupTracker.Count < 2) return false;

            RawContactState first = null;
            RawContactState second = null;
            foreach (var pair in _rawContacts)
            {
                if (pair.Value.SuppressedByUi || !pair.Value.PalmGroupTracked) continue;
                if (first == null)
                {
                    first = pair.Value;
                }
                else
                {
                    second = pair.Value;
                    break;
                }
            }

            if (first == null || second == null) return false;
            ApplyPalmGroupSettings(_rawPalmGroupTracker, "Raw");
            double width = Math.Max(1, _rawPalmGroupTracker.Width)
                           * Math.Max(1, _rawPalmGroupTracker.Tolerance);
            double height = Math.Max(1, _rawPalmGroupTracker.Height)
                            * Math.Max(1, _rawPalmGroupTracker.Tolerance);
            long elapsed = Environment.TickCount64 - _rawPalmGroupFirstDownTick;
            return Math.Abs(first.LastX - second.LastX) <= width
                   && Math.Abs(first.LastY - second.LastY) <= height
                   && elapsed < Math.Max(0, _rawPalmGroupTracker.WindowMilliseconds);
        }

        /// <summary>喂入移动并判定；返回 true 表示当前已处于手掌擦，调用方应停止落墨。</summary>
        private bool UpdateRawPalmGroup(int stableId, RawContactState state, Point point)
        {
            if (_rawPalmActive && !_rawPalmGroupActive) return false;
            if (!_rawPalmGroupTracking && !_rawPalmGroupActive) return false;

            _rawPalmGroupTracker.Move(stableId, point.X, point.Y);
            EvaluateRawPalmGroup();
            return _rawPalmGroupActive;
        }

        private void EvaluateRawPalmGroup()
        {
            if (!_rawPalmGroupTracking && !_rawPalmGroupActive) return;
            if (_rawPalmGroupTracker.Count == 0) return;

            _rawPalmGroupTracker.Evaluate(Environment.TickCount64);
            bool hasCenter = _rawPalmGroupTracker.TryGetCenter(out double x, out double y);

            if (_rawPalmGroupActive)
            {
                if (!hasCenter || !CanStartRawPalmEraser())
                {
                    EndRawPalmGroup();
                    return;
                }
                if (!TryGetPalmGroupEraserSize(out double eraserWidth, out double eraserHeight, "Raw")) return;
                try { MovePalmEraser(new Point(x, y), eraserWidth, eraserHeight); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                return;
            }

            if (!hasCenter || !CanStartRawPalmEraser()) return;
            if (!TryGetPalmGroupEraserSize(out double width, out double height, "Raw")) return;
            ActivateRawPalmGroup(x, y, width, height);
        }

        private void ActivateRawPalmGroup(double x, double y, double width, double height)
        {
            _rawPalmGroupActive = true;
            _rawPalmActive = true;
            _rawPalmStableId = -1;

            // 手掌成立：本轮已落墨的笔画全部作废，进行中的双指手势立即终止。
            EndRawGesture();
            CancelAllRawStrokes();
            try { BeginPalmEraser(new Point(x, y), width, height); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void EndRawPalmGroup()
        {
            if (_rawPalmGroupActive)
            {
                _rawPalmGroupActive = false;
                _rawPalmActive = false;
                _rawPalmStableId = -1;
                try { EndPalmEraser(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            _rawPalmGroupTracking = false;
            _rawPalmGroupTracker.Reset();
            _rawPalmGroupFirstDownTick = 0;
        }

        private bool TryUpdateRawPalm(int stableId, RawContactState state,
            Point point, double contactWidth, double contactHeight, float pressure)
        {
            // 面积路线：设备没报接触尺寸或用户关闭面积判定时，这条路线不成立，交给多点分组。
            // 已经在面积手掌擦中的触点不受开关影响，仍要继续移动擦除区。
            if (!_rawPalmActive && !Settings.Canvas.PalmAreaDetectionEnabled) return false;
            if (contactWidth <= 0 || contactHeight <= 0) return false;
            if (!CanStartRawPalmEraser()) return false;

            state.PalmTracker ??= new PalmEraserContactTracker();
            double lockedArea = state.PalmLockedArea;
            if (!UpdatePalmContact(state.PalmTracker, contactWidth, contactHeight, pressure,
                    ref lockedArea, out double eraserWidthDip, out double eraserHeightDip, "Raw"))
                return false;
            state.PalmLockedArea = lockedArea;

            if (!_rawPalmActive)
            {
                _rawPalmActive = true;
                _rawPalmStableId = stableId;
                state.Palm = true;
                // 多指书写下只取消手掌触点自己的未提交笔画，其他手指继续书写；
                // 普通模式下仍终止手势并进入整轮手掌擦。
                if (_rawGestureActive) EndRawGesture();
                else if (!MultiTouchWritingEnabled) EndRawGesture();
                CancelRawStroke(stableId, state);
                BeginPalmEraser(point, eraserWidthDip, eraserHeightDip);
            }
            else if (state.Palm && stableId == _rawPalmStableId)
            {
                MovePalmEraser(point, eraserWidthDip, eraserHeightDip);
            }
            else
            {
                // 已有手掌在擦时，第二根手掌触点只抑制自身，不替换当前擦除驱动触点。
                state.Palm = true;
                CancelRawStroke(stableId, state);
            }
            return true;
        }

        /// <summary>设备静默/掉线时强制结束残留触点，避免 raw 栈永久拿不到 Up。</summary>
        private void FlushStaleRawContacts()
        {
            if (_rawContacts.Count == 0) return;

            long now = Environment.TickCount64;
            List<int> stale = null;
            foreach (var pair in _rawContacts)
            {
                if (now - pair.Value.LastSeenTick <= RawContactTimeoutMs) continue;
                (stale ??= new List<int>()).Add(pair.Key);
            }

            if (stale == null) return;
            foreach (int stableId in stale)
            {
                HandleRawContactUp(new ContactTracker.ContactEvent(
                    stableId, ContactTracker.Kind.Up, 0, 0, 0, 0, 0.5f));
            }
        }

        /// <summary>
        /// InkCanvas 坐标 → 屏幕物理像素。全程只用布局变换 + Win32 ClientToScreen，
        /// 不依赖 PointToScreen 在 DPI 下的返回值语义（不同 WPF 版本/宿主解释不一致）。
        /// </summary>
        private bool TryGetRawScreenPixel(double canvasX, double canvasY,
            out int screenX, out int screenY)
        {
            screenX = 0;
            screenY = 0;
            if (_rawMainWindowHandle == IntPtr.Zero) return false;

            try
            {
                var canvasPoint = MapCanvasGesturePointToTransformedLocal(
                    new Point(canvasX, canvasY));
                canvasPoint = MapBoothInkPreviewPointToTransformedLocal(canvasPoint);
                var windowPoint = inkCanvas.TransformToAncestor(this)
                    .Transform(canvasPoint);
                return TryWindowPointToScreenPixel(windowPoint, out screenX, out screenY);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        private bool TryGetRawScreenPixelFromWindow(Point windowPoint,
            out int screenX, out int screenY)
            => TryWindowPointToScreenPixel(windowPoint, out screenX, out screenY);

        private bool TryWindowPointToScreenPixel(Point windowPoint,
            out int screenX, out int screenY)
        {
            screenX = 0;
            screenY = 0;
            if (_rawMainWindowHandle == IntPtr.Zero) return false;

            try
            {
                GetRawDpiScale(out double scaleX, out double scaleY);
                var client = new RawPOINT
                {
                    X = (int)Math.Round(windowPoint.X * scaleX),
                    Y = (int)Math.Round(windowPoint.Y * scaleY)
                };
                if (!RawClientToScreen(_rawMainWindowHandle, ref client)) return false;
                screenX = client.X;
                screenY = client.Y;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        // ================= 坐标换算 =================

        private bool TryConvertRawContact(RawHidTouch.RawContact contact,
            out double x, out double y, out double width, out double height)
        {
            x = 0;
            y = 0;
            width = 0;
            height = 0;

            if (contact.XLogMax <= contact.XLogMin || contact.YLogMax <= contact.YLogMin)
                return false;

            int virtualLeft = RawGetSystemMetrics(SM_XVIRTUALSCREEN);
            int virtualTop = RawGetSystemMetrics(SM_YVIRTUALSCREEN);
            int virtualWidth = RawGetSystemMetrics(SM_CXVIRTUALSCREEN);
            int virtualHeight = RawGetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (virtualWidth <= 0 || virtualHeight <= 0) return false;

            GetRawDpiScale(out double scaleX, out double scaleY);
            if (_rawMainWindowHandle == IntPtr.Zero) return false;

            // 设备逻辑量 → 物理虚拟屏像素 → 窗口客户区物理像素 → 窗口 DIP → InkCanvas 坐标。
            // 全程走 Win32 屏幕坐标 + 布局变换，避免 PointFromScreen/PointToScreen 的 DPI 歧义。
            var client = new RawPOINT
            {
                X = (int)Math.Round(virtualLeft + contact.Nx * virtualWidth),
                Y = (int)Math.Round(virtualTop + contact.Ny * virtualHeight)
            };
            if (!RawScreenToClient(_rawMainWindowHandle, ref client)) return false;

            var windowPoint = new Point(client.X / scaleX, client.Y / scaleY);
            Point canvasPoint;
            try
            {
                var transform = this.TransformToDescendant(inkCanvas);
                if (transform == null) return false;
                canvasPoint = transform.Transform(windowPoint);
                canvasPoint = MapCanvasGestureInputPoint(canvasPoint);
                canvasPoint = MapBoothInkPreviewInputPoint(canvasPoint);
            }
            catch { return false; }

            if (double.IsNaN(canvasPoint.X) || double.IsNaN(canvasPoint.Y)
                || double.IsInfinity(canvasPoint.X) || double.IsInfinity(canvasPoint.Y))
                return false;

            x = canvasPoint.X;
            y = canvasPoint.Y;

            // 接触尺寸换算成 DIP（手掌阈值与 WPF TouchPoint.Bounds 同量纲）。
            // Raw 覆盖替换设备计数后必须继续走同一套量程换算，不能再按 DPI 直接除。
            bool hasRawOverride = RawSizeOverride.TryGetRaw(
                out int overrideRawW, out int overrideRawH);
            double logicalWidth = hasRawOverride ? overrideRawW : contact.WLogical;
            double logicalHeight = hasRawOverride ? overrideRawH : contact.HLogical;
            bool isotropic = string.Equals(
                Settings?.Canvas?.PalmHidSizeScale,
                "Isotropic",
                StringComparison.OrdinalIgnoreCase);
            (width, height) = RawContactSizeConverter.ToDipPair(
                logicalWidth,
                logicalHeight,
                contact.WLogMax,
                contact.HLogMax,
                virtualWidth,
                virtualHeight,
                scaleX,
                scaleY,
                isotropic);

            // DIP 覆盖直接替换最终结果；Raw 覆盖已在上面参与量程换算。
            if (!hasRawOverride)
                RawSizeOverride.TryApplyDip(ref width, ref height);

            return true;
        }

        private void GetRawDpiScale(out double scaleX, out double scaleY)
        {
            scaleX = 1;
            scaleY = 1;
            try
            {
                var source = PresentationSource.FromVisual(this);
                var transform = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (transform.M11 > 0) scaleX = transform.M11;
                if (transform.M22 > 0) scaleY = transform.M22;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        // ================= WPF 触摸短路 =================

        /// <summary>
        /// 事件是否真的发源于主窗口的画布，而不是挂在主窗口逻辑树上的 Popup 内容。
        /// <para>Popup（工具栏菜单、右键菜单、下拉面板）有自己的 PopupRoot，视觉父级为 null，
        /// 但 WPF 会把其中的输入事件沿逻辑树冒泡/隧道到 PlacementTarget 所在窗口。
        /// 只按坐标判断画布会把菜单点击一起拦掉（表现为菜单有悬停高亮、点不动）。</para>
        /// </summary>
        private bool IsRawCanvasEventSource(object originalSource)
        {
            if (originalSource is not DependencyObject source) return false;

            int guard = 0;
            DependencyObject current = source;
            while (current != null && guard++ < 128)
            {
                if (ReferenceEquals(current, inkCanvas) || current is VisualCanvas) return true;
                if (ReferenceEquals(current, this)) return false;

                DependencyObject parent = current is Visual
                    ? VisualTreeHelper.GetParent(current)
                    : (current is FrameworkContentElement fce
                        ? fce.Parent
                        : LogicalTreeHelper.GetParent(current));

                // PopupRoot 之类的独立视觉根：找不到本窗口，说明不是画布来源。
                if (parent == null) return false;
                current = parent;
            }
            return false;
        }

        /// <summary>
        /// 主窗口最外层的触摸拦截：只有落在画布上的触摸才由 raw 接管，
        /// 侧边栏、标题栏、背景保持 WPF 原生触摸。必须在隧道阶段执行，
        /// 早于 InkCanvas 的 PreviewTouchDown。
        /// </summary>
        private void MainWindow_RawInputTouchRouterDown(object sender, TouchEventArgs e)
        {
            _wpfLastInputTick = Environment.TickCount64;
            // 调试框对照用：先记下 WPF 的触摸尺寸，再决定是否拦截。
            NoteWpfTouchDebug(e);
            // 新的一指按下：先清掉上一次可能残留的同 ID 抑制标记。
            // 上次触摸若丢 Up，残留标记会让本次触摸的 Move/Up 被误吞，
            // 落在翻页按钮、侧边栏、工具栏等非画布控件上时表现为“点不动/需要点两下”。
            _rawSuppressedWpfTouches.Remove(e.TouchDevice.Id);
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            // 只有 raw 真正要接管的笔工具画布输入才短路 WPF；选择/橡皮/形状、黑板漫游、
            // 冻结页等全部保留 WPF 原生触摸，否则翻页按钮点不动、展台手势失效。
            // 视频展台的笔工具书写也由 raw 接管，保证和白板/桌面同一套墨迹管线。
            if (!CanRawStackOwnTouchInput()) return;
            try
            {
                // 菜单/下拉/Popup 里的触摸不归 raw 管，必须先按事件来源排除。
                if (!IsRawCanvasEventSource(e.OriginalSource))
                {
                    RawDiag($"WPF 未拦截：来源不是画布 id={e.TouchDevice.Id}");
                    return;
                }

                int id = e.TouchDevice.Id;
                var windowPoint = e.GetTouchPoint(this).Position;

                // 透明/穿透像素可能实际落在别的窗口上：不拦，交回 WPF，否则这次触摸会彻底丢失。
                if (!TryGetRawScreenPixelFromWindow(windowPoint, out int screenX, out int screenY))
                {
                    RawDiag($"WPF 未拦截：坐标换算失败 id={id}");
                    return;
                }
                IntPtr wpfHit = RawWindowFromPoint(
                    new RawPOINT { X = screenX, Y = screenY });
                IntPtr wpfTop = RawGetAncestor(wpfHit, GA_ROOT);
                if (wpfTop != _rawMainWindowHandle)
                {
                    RawDiag($"WPF 未拦截：顶层窗口不符 id={id} top=0x{wpfTop.ToInt64():X} " +
                            $"main=0x{_rawMainWindowHandle.ToInt64():X}");
                    return;
                }

                // 非画布区域交回 WPF：raw 不再为侧边栏/标题栏合成鼠标。
                if (!IsRawCanvasHitPoint(windowPoint))
                {
                    RawDiag($"WPF 未拦截：不在画布 id={id} win=({windowPoint.X:F1},{windowPoint.Y:F1}) " +
                            $"hit={DescribeRawHitChain(windowPoint)}");
                    return;
                }

                _rawSuppressedWpfTouches.Add(id);
                _rawWpfSuppressedCount++;
                e.Handled = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>
        /// 在 PreviewStylus 阶段分流：触摸按原有 Touch 路径拦截；物理笔在画笔工具下
        /// 由 RawInput 自绘，笔尾翻转等非书写路径继续交给 WPF。
        /// </summary>
        private void MainWindow_RawInputStylusRouter(object sender, StylusEventArgs e)
        {
            // 先按触点身份清理残留抑制：上一次触摸如果丢了 Up，ID 会留在集合里，
            // 之后同一 ID 的新触摸（可能落在翻页按钮/侧边栏上）Move/Up 就会被误吞，
            // 表现为非画布控件首击失效、需要点两下。
            if (IsTouchStylusDevice(e.StylusDevice))
            {
                int stylusIdForReset = e.StylusDevice.Id;
                if (e.RoutedEvent == Stylus.PreviewStylusDownEvent)
                    _rawSuppressedWpfStyli.Remove(stylusIdForReset);
                // 调试框对照：raw 在这条路径上把触摸标成 Handled，WPF 不会再提升 Touch 事件，
                // WPF 侧尺寸只能从触摸笔的 StylusPoint 这里记录。
                NoteWpfStylusDebug(e, e.RoutedEvent == Stylus.PreviewStylusUpEvent);
            }

            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (!IsTouchStylusDevice(e.StylusDevice))
            {
                NoteDebugStylus(e);
                HandleRawInputPenStylusRouter(e);
                return;
            }
            // 与 PreviewTouchDown 同一口径：raw 不接管时保留 WPF 原生 Stylus 路径。
            if (!CanRawStackOwnTouchInput()) return;
            try
            {
                int stylusId = e.StylusDevice.Id;
                if (e.RoutedEvent == Stylus.PreviewStylusDownEvent)
                {
                    // 菜单/Popup 里的触摸不归 raw 管。
                    if (!IsRawCanvasEventSource(e.OriginalSource)) return;
                    // 画布之外的触摸不拦，让 WPF 原生处理。
                    if (!IsRawCanvasHitPoint(e.GetPosition(this))) return;
                    _rawSuppressedWpfStyli.Add(stylusId);
                    e.Handled = true;
                    return;
                }

                if (_rawSuppressedWpfStyli.Contains(stylusId))
                {
                    if (e.RoutedEvent == Stylus.PreviewStylusUpEvent)
                    {
                        // 不再阻断 StylusUp：WPF 的触摸栈要靠这次抬起完成状态复位
                        // （StylusLogic.PostProcessInput → ResetStateForStylusUp / OnDeactivate），
                        // 在隧道阶段 e.Handled=true 会让下一次触摸沿用本次抬起点的坐标，
                        // 表现为“抬起后的第一下点不中/点错，第二下才正常”。
                        // 画布自身的抬起逻辑在 MainWindow_StylusUp 里按触摸设备直接跳过。
                        _rawSuppressedWpfStyli.Remove(stylusId);
                        return;
                    }
                    e.Handled = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void MainWindow_RawInputTouchRouterMove(object sender, TouchEventArgs e)
        {
            _wpfLastInputTick = Environment.TickCount64;
            NoteWpfTouchDebug(e);
            if (_rawSuppressedWpfTouches.Contains(e.TouchDevice.Id))
                e.Handled = true;
        }

        private void MainWindow_RawInputTouchRouterUp(object sender, TouchEventArgs e)
        {
            _wpfLastInputTick = Environment.TickCount64;
            NoteWpfTouchDebug(e, true);

            // 不再阻断 TouchUp，也不在这里摘除抑制标记：
            // WPF 的触摸栈需要完整跑完这次抬起才能复位坐标与“触控转鼠标”状态；
            // 在隧道阶段 e.Handled=true 会让下一次触摸沿用本次抬起点的坐标，首击点不中。
            // 画布侧抬起逻辑由 InkCanvas_PreviewTouchUp 开头的抑制判断跳过并负责移除标记。
        }

        /// <summary>
        /// raw 栈是否应接管当前触摸（WPF 触碰入口与 raw 帧处理共用）。
        /// 只在该模式下才短路 WPF：选择、橡皮、形状、展台、黑板漫游等一律保持原逻辑。
        /// </summary>
        private bool CanRawStackOwnInput()
        {
            if (!IsRawInputStackEnabled || !_rawInputInitialized) return false;
            if (inkCanvas == null || !inkCanvas.IsLoaded) return false;
            if (!IsLoaded || IsVisible == false) return false;
            // 光标模式/画布穿透态鼠标本来就交给下层窗口，raw 栈不应再接管悬停或落笔。
            if (IsTransparentHitThrough) return false;
            if (WindowState == WindowState.Minimized) return false;
            if (IsBoardRoamingMode || IsCurrentPageFrozen || _isVideoPresenterSpecialMode) return false;
            // isInMultiTouchMode 是多指书写模式：raw 天然按 StableId 分笔，正是要接管的状态。
            if (drawingShapeMode != 0 || isSingleFingerDragMode) return false;
            if (_pluginCanvasGestureHandler != null) return false;

            var mode = inkCanvas.EditingMode;
            if (mode == InkCanvasEditingMode.Select
                || mode == InkCanvasEditingMode.EraseByPoint
                || mode == InkCanvasEditingMode.EraseByStroke)
                return false;

            // 笔/颜色工具，或者画布本身处于墨迹模式（例如白板启动默认笔）。
            if (_currentToolMode != "pen" && _currentToolMode != "color"
                && mode != InkCanvasEditingMode.Ink)
                return false;

            return true;
        }

        /// <summary>
        /// 视频展台特殊模式下 raw 是否接管当前触摸：只接管笔/颜色工具的画布书写。
        /// 选择/橡皮/形状仍交给 WPF 原生路径，避免破坏展台原有交互。
        /// <para>书写会话进行中（<see cref="_rawContacts"/> 非空）要持续接管：raw 自己会把
        /// EditingMode 临时压成 None，不能因此把后续触点又交回 WPF。</para>
        /// </summary>
        private bool CanRawStackOwnBoothInk()
        {
            if (!_isVideoPresenterSpecialMode) return false;
            if (!IsRawInputStackEnabled || !_rawInputInitialized) return false;
            if (inkCanvas == null || !inkCanvas.IsLoaded) return false;
            if (!IsLoaded || !IsVisible) return false;
            if (WindowState == WindowState.Minimized) return false;
            if (IsCurrentPageFrozen) return false;
            if (drawingShapeMode != 0 || isSingleFingerDragMode) return false;
            if (_pluginCanvasGestureHandler != null) return false;
            if (CountActiveCanvasRawContacts() > 0) return true;

            var mode = inkCanvas.EditingMode;
            if (mode == InkCanvasEditingMode.Select
                || mode == InkCanvasEditingMode.EraseByPoint
                || mode == InkCanvasEditingMode.EraseByStroke)
                return false;
            // 展台只接管明确的笔/颜色工具；光标+Ink 仍交给 WPF 原生墨迹，
            // 避免 raw 在 WPF DynamicRenderer 已经起笔后再切 None 造成跨线程崩溃。
            if (_currentToolMode != "pen" && _currentToolMode != "color")
                return false;

            return true;
        }

        /// <summary>raw 触摸统一入口：普通画布书写，或视频展台的笔工具书写。</summary>
        private bool CanRawStackOwnTouchInput()
            => CanRawStackOwnInput() || CanRawStackOwnBoothInk();

        /// <summary>raw 鼠标统一入口：普通画布书写，或视频展台的笔工具书写。</summary>
        private bool CanRawStackOwnMouseInput()
            => CanRawStackOwnInput() || CanRawStackOwnBoothInk();

        /// <summary>
        /// 展台笔工具由 raw 接管书写时，WPF InkCanvas 必须保持 EditingMode=None。
        /// <para>一旦恢复成 Ink，WPF 的 DynamicRenderer 会在触摸线程先起湿墨；raw 随后切 None、
        /// 隐藏 InkPresenter 时会触发跨线程 InvalidOperationException（后台线程未处理异常，
        /// 直接导致整个进程退出）。</para>
        /// </summary>
        private bool RawBoothInkKeepsWpfEditingNone =>
            RawBoothWpfInkMustStayNone
            && (_currentToolMode == "pen" || _currentToolMode == "color");

        internal bool ShouldKeepWpfEditingModeNoneForRawInput() =>
            RawBoothInkKeepsWpfEditingNone || IsWinRTInkPipelineAvailable;

        /// <summary>展台 + raw 触摸栈启用时，WPF InkCanvas 不允许进入 Ink（会启动 DynamicRenderer）。</summary>
        private bool RawBoothWpfInkMustStayNone =>
            _isVideoPresenterSpecialMode
            && _rawInputInitialized
            && IsRawInputStackEnabled;

        /// <summary>
        /// PreviewTouchDown 入口：命中画布且属于 raw 接管范围时返回 true，
        /// 调用方应直接 return（不设 Handled，保留 Manipulation 提升）。
        /// </summary>
        private int CountActiveCanvasRawContacts()
        {
            int count = 0;
            foreach (var state in _rawContacts.Values)
            {
                if (!state.SuppressedByUi) count++;
            }
            return count;
        }

        private int CountActiveCanvasRawTouches()
        {
            int count = 0;
            foreach (var state in _rawContacts.Values)
            {
                if (!state.SuppressedByUi && !state.IsPen) count++;
            }
            return count;
        }

        private bool HasActiveCanvasRawMouse()
        {
            foreach (var state in _rawMice.Values)
            {
                if (state.StrokeActive) return true;
            }
            return false;
        }

        private bool TrySuppressWpfTouchDownForRawInputStack(TouchEventArgs e)
        {
            if (!CanRawStackOwnTouchInput()) return false;

            try
            {
                var windowPoint = e.GetTouchPoint(this).Position;
                // 工具栏是独立窗口，落在它可视像素上的触摸不会进主窗口；
                // 能到这里的就是画布输入，直接按画布判断即可。
                if (!IsRawCanvasHitPoint(windowPoint)) return false;

                _rawSuppressedWpfTouches.Add(e.TouchDevice.Id);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        /// <summary>PreviewTouchMove / TouchDown / TouchMove / PreviewTouchUp 的配对判断。</summary>
        private bool IsWpfTouchSuppressedForRawInputStack(TouchEventArgs e, bool isUp)
        {
            int id = e.TouchDevice.Id;
            if (!_rawSuppressedWpfTouches.Contains(id)) return false;
            if (isUp) _rawSuppressedWpfTouches.Remove(id);
            return true;
        }

        /// <summary>诊断用：打印窗口坐标处命中链，定位是谁盖在了画布上。</summary>
        private string DescribeRawHitChain(Point windowPoint)
        {
            try
            {
                var element = this.InputHitTest(windowPoint) as DependencyObject;
                if (element == null) return "<null>";

                var sb = new System.Text.StringBuilder();
                int guard = 0;
                while (element != null && guard++ < 6)
                {
                    sb.Append(element.GetType().Name);
                    if (element is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name))
                        sb.Append('#').Append(fe.Name);
                    if (ReferenceEquals(element, this)) break;
                    sb.Append(" < ");
                    element = VisualTreeHelper.GetParent(element);
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "<" + ex.GetType().Name + ">";
            }
        }

        private bool IsRawCanvasHitPoint(Point windowPoint)
        {
            try
            {
                var element = this.InputHitTest(windowPoint) as DependencyObject;
                int guard = 0;
                while (element != null && guard++ < 64)
                {
                    // 只要命中的元素在 inkCanvas 子树里（含 InkCanvas 模板内的
                    // InkPresenter / InkCanvasInnerCanvas / AdornerDecorator / 选择框装饰层），
                    // 以及我们自己挂的墨迹层，都算画布。
                    // 注意：不能再按"父级是 inkCanvas 就排除"判断 —— InkCanvas 的内部视觉
                    // 恰恰都是 inkCanvas 的子元素，那样会把每一次触摸都误判成非画布。
                    if (ReferenceEquals(element, inkCanvas) || element is VisualCanvas) return true;
                    if (ReferenceEquals(element, this)) return false;
                    element = VisualTreeHelper.GetParent(element);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            return false;
        }

        private static bool IsRawClickThroughWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            int ex = RawGetWindowLong(hwnd, RawGwlExStyle);
            if ((ex & (int)RawWsExTransparent) != 0)
                return true;
            if ((ex & RawWsExLayered) != 0
                && RawGetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)
                && (flags & RawLwaAlpha) != 0 && alpha == 0)
                return true;
            return false;
        }

        /// <summary>
        /// 命中的窗口是不是 WPF 的 Popup（下拉框 / 菜单弹层）。
        /// Popup 是 owner 窗口的附属顶层窗，<c>GA_ROOT</c> 会沿 owner 链解析成主窗口，
        /// 只按顶层窗口判断会把落在弹层可见像素上的触摸误判成画布输入。
        /// </summary>
        private static bool IsRawPopupWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                return HwndSource.FromHwnd(hwnd)?.RootVisual?.GetType().Name == "PopupRoot";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        /// <summary>
        /// 仅在 Down 时判定落笔是否被工具栏/弹层/其它非穿透窗口拦住（对齐 TouchSuite.Ink Blocked）。
        /// 一旦在画布落笔，后续 Move/Up 不再调用此方法，保证穿行工具栏时墨迹连续不断。
        /// <para>归属完全按系统实际命中的顶层窗口判定：分层工具栏窗口 alpha=0 处的点击/触摸
        /// 由系统直接让给下层，WindowFromPoint 也就返回主窗口；可见像素处返回工具栏窗口。
        /// 不再用 WPF 逻辑视树或工具栏矩形做第二次判断，避免和已上屏像素产生脏区错位。</para>
        /// </summary>
        private bool CanBeginRawInputAtScreenPoint(int screenX, int screenY, Point canvasPoint, out string reason)
        {
            reason = null;
            if (inkCanvas == null)
            {
                reason = "no-canvas";
                return false;
            }

            if (canvasPoint.X < 0 || canvasPoint.Y < 0
                || canvasPoint.X > inkCanvas.ActualWidth
                || canvasPoint.Y > inkCanvas.ActualHeight)
            {
                reason = "out-of-bounds";
                return false;
            }

            IntPtr hit = RawWindowFromPoint(new RawPOINT
            {
                X = screenX,
                Y = screenY
            });
            IntPtr top = RawGetAncestor(hit, GA_ROOT);

            if (_rawMainWindowHandle == IntPtr.Zero)
            {
                reason = "no-main-hwnd";
                return false;
            }

            // 命中的是 WPF Popup（下拉框、菜单弹层）时一律不落笔。
            // Popup 是 owner 窗口的附属顶层窗，GA_ROOT 会被解析成 owner（常见就是主窗口），
            // 只按顶层窗口判定会把落在弹层上的触摸误当成画布输入，墨迹画到弹层下面。
            if (hit != IntPtr.Zero && top == _rawMainWindowHandle
                && hit != _rawMainWindowHandle && IsRawPopupWindow(hit))
            {
                reason = $"popup=0x{hit.ToInt64():X}";
                return false;
            }

            if (top != IntPtr.Zero && top != _rawMainWindowHandle && !IsRawClickThroughWindow(top))
            {
                reason = $"top=0x{top.ToInt64():X}";
                return false;
            }

            Point winPoint;
            try
            {
                winPoint = inkCanvas.TransformToAncestor(this).Transform(canvasPoint);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                reason = "transform-fail";
                return false;
            }

            if (!IsRawCanvasHitPoint(winPoint))
            {
                reason = $"hit={DescribeRawHitChain(winPoint)}";
                return false;
            }

            return true;
        }

        private bool IsRawCanvasPoint(Point canvasPoint)
        {
            if (inkCanvas == null) return false;
            try
            {
                var winPoint = inkCanvas.TransformToAncestor(this).Transform(canvasPoint);
                var screen = PointToScreen(winPoint);
                return CanBeginRawInputAtScreenPoint(
                    (int)Math.Round(screen.X), (int)Math.Round(screen.Y), canvasPoint, out _);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        // ================= 调试信息 =================

        /// <summary>右上角 HUD 的输入调试行。返回 null 表示用户关闭了输入调试。</summary>
        internal string DescribeRawInputDebugSnapshot(bool respectSettings = true)
        {
            if (respectSettings && Settings?.Input?.ShowInputDebug != true) return null;

            if (!IsRawInputStackEnabled)
                return "输入  WPF 原生（设置已关闭 RawInput）";
            if (!_rawInputInitialized)
                return $"输入  WPF 原生（RawInput 未启动：{_rawInputInitStatus}）";

            int activeStrokes = 0;
            foreach (var state in _rawContacts.Values)
            {
                if (state.StrokeActive) activeStrokes++;
            }
            int activeMouseStrokes = 0;
            foreach (var state in _rawMice.Values)
            {
                if (state.StrokeActive) activeMouseStrokes++;
            }

            string gesture = _rawGestureActive ? "手势中" : (_rawGestureCompleted ? "手势收尾" : "—");
            string mouseMode = _rawMultiMouseActive ? "多鼠标" : "单鼠标";
            bool parentElevated = AppRestartHelper.IsRunningAsAdmin();
            string source = _rawInputUsesHelper
                ? $"独立 helper PID={_rawInputHelperClient?.HelperPid ?? 0} "
                  + $"权限={(_rawInputHelperClient?.HelperElevated == true ? "管理员" : "普通")} "
                  + $"丢弃={_rawInputHelperClient?.DroppedItems ?? 0}"
                : (parentElevated ? "进程内线程（管理员权限）" : "进程内线程");
            int penDeviceCount = _rawInputUsesHelper
                ? Math.Max(_rawPenDeviceHandles.Count, _rawInputHelperClient?.PenDeviceCount ?? 0)
                : _rawPenDeviceHandles.Count;
            int touchDeviceCount = _rawInputUsesHelper
                ? Math.Max(0, _rawInputHelperClient?.TouchDeviceCount ?? Math.Max(0, _rawHidDeviceHandles.Count - _rawPenDeviceHandles.Count))
                : Math.Max(0, _rawHidDeviceHandles.Count - penDeviceCount);
            string pointerSource = _lastCanvasPointerSource switch
            {
                CanvasPointerCursorSource.Pen => "手写笔",
                CanvasPointerCursorSource.Touch => "触摸",
                _ => "鼠标"
            };
            string cursorOverlay = _d3dMultiMouseCursorOverlay?.IsActive == true
                ? $" | 多鼠标光标 {_d3dMultiMouseCursorOverlay.BackendName}({_d3dMultiMouseCursorOverlay.ActiveCursorCount})"
                : (_d3dMultiMouseCursorInitFailed && _rawMultiMouseActive ? " | 多鼠标光标 WPF回退" : "");

            string promotedLine;
            if (_rawInputUsesHelper)
            {
                promotedLine = "鼠标过滤 由高权限 helper 完成";
            }
            else
            {
                RawMouseInput.GetPromotedCounts(_rawPromotedCounts);
                promotedLine =
                    $"鼠标过滤 签名{_rawPromotedCounts[0]} 消息{_rawPromotedCounts[1]} "
                    + $"设备{_rawPromotedCounts[2]} 驱动位{_rawPromotedCounts[3]} 影子{_rawPromotedCounts[4]} 定型{_rawPromotedCounts[5]}";
                if (_rawPromotedCounts[5] > 0)
                    promotedLine += "（零句柄流已定型屏蔽）";
                else if (_rawPromotedCounts[2] == 0 && RawMouseInput.ZeroHandleMouseReports > 0)
                    promotedLine += "（设备判据不可用：hDevice=0，确认数条后整流定型）";
            }

            string continuous = Settings?.Input?.ContinuousCanvasInput == true ? " | 持续输入" : "";
            string latency = Helpers.InkLatencyStats.Describe(
                Helpers.InkLiveRender.Enabled && Helpers.InkLiveRender.IsReady);
            string inkThread = Helpers.InkLiveRender.Enabled
                ? "墨迹线程 " + Helpers.InkLiveRender.DescribeState()
                : "墨迹线程 关闭";
            return $"输入 RawInput（{source}）{continuous} | 触摸 {touchDeviceCount} / 笔 {penDeviceCount} | 触点 {_rawContacts.Count} | 笔 {activeStrokes}\n"
                 + $"鼠标 {RawMouseInput.DeviceCount} 只（{mouseMode}）| 鼠标笔 {activeMouseStrokes} | 同时活动 {RawMouseInput.ConcurrentActiveCount(RawMouseConcurrentSeconds)}{cursorOverlay}\n"
                 + promotedLine + "\n"
                 + $"帧 {_rawFrameCount} | 事件 {_rawEventCount} | WPF拦截 {_rawWpfSuppressedCount} | {_rawLastEvent} | {gesture} | 指针 {pointerSource} | {_rawLastDevice}\n"
                 + latency + " | " + inkThread;
        }

        /// <summary>HUD 用的提升鼠标判据统计缓存，顺序同 RawMouseInput.PromotedFilter。</summary>
        private readonly long[] _rawPromotedCounts = new long[6];

        // ================= dec 记账 =================

        private void AddRawDec(int stableId)
        {
            int id = RawStrokeIdBase + stableId;
            if (_rawDecIds.Add(id)) dec.Add(id);
        }

        private void RemoveRawDec(int stableId)
        {
            int id = RawStrokeIdBase + stableId;
            if (_rawDecIds.Remove(id)) dec.Remove(id);
        }

        // ================= Win32 =================

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
        private static extern int RawGetSystemMetrics(int nIndex);

        private const uint GA_ROOT = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RawPOINT
        {
            public int X;
            public int Y;
        }

        private const uint RawWsExTransparent = 0x00000020;
        private const uint RawLwaAlpha = 0x00000002;

        [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
        private static extern IntPtr RawWindowFromPoint(RawPOINT point);

        [DllImport("user32.dll", EntryPoint = "GetLayeredWindowAttributes")]
        private static extern bool RawGetLayeredWindowAttributes(
            IntPtr hwnd, out uint colorKey, out byte alpha, out uint flags);

        [DllImport("user32.dll", EntryPoint = "GetAncestor")]
        private static extern IntPtr RawGetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "ScreenToClient")]
        private static extern bool RawScreenToClient(IntPtr hwnd, ref RawPOINT point);

        [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
        private static extern bool RawClientToScreen(IntPtr hwnd, ref RawPOINT point);
    }
}
