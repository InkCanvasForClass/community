using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.Ink.Gpu;
using Ink_Canvas.Ink.WinRT;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private enum LogicalInkTool
        {
            Cursor,
            Pen,
            PointEraser,
            StrokeEraser,
            Select,
            Shape,
            BoardRoam
        }

        private WetInkOverlayWindow _winRTInkOverlay;
        private WinRTInkHost _winRTInkHost;
        private WinRTInkInputGate _winRTInkInputGate;
        private Ink.WinRT.ChromeInputForwarder _chromeInputForwarder;
        private Ink.WinRT.WpfRenderFrameFence _winRTInkFrameFence;

        // Cached on the UI thread at pipeline start: the chrome-forwarding callbacks run on
        // the ink input thread and must not touch WPF objects (WindowInteropHelper throws).
        private IntPtr _winRTInkMainHwnd;

        private bool _winRTInkStarted;
        private bool _winRTInkDisabled;
        private bool _winRtMainOverlayWasHitThrough;
        private bool _winRtMainOverlayHitThroughForced;
        private bool _winRTInkDeviceFailureNotified;
        private string _winRTInkLastFailure;

        private WinRTInkConfig _winRTInkConfig;
        private readonly Queue<Action> _winRTInkPendingDry = new Queue<Action>();
        private readonly ConcurrentQueue<uint> _winRTInkEndedPointerIds = new ConcurrentQueue<uint>();
        private bool _winRTInkDryInProgress;
        private bool _winRTInkDryEndQueued;
        private long _winRTInkDryId;

        private EventHandler _winRTInkLocationChangedHandler;
        private SizeChangedEventHandler _winRTInkSizeChangedHandler;
        private DependencyPropertyChangedEventHandler _winRTInkIsVisibleChangedHandler;
        private PropertyDataChangedEventHandler _winRTInkAttributesChangedHandler;

        internal bool IsWinRTInkPipelineAvailable =>
            _winRTInkStarted && !_winRTInkDisabled;

        internal IntPtr WinRtInkOverlayHandle =>
            IsWinRTInkPipelineAvailable
                ? _winRTInkOverlay?.OverlayHandle ?? IntPtr.Zero
                : IntPtr.Zero;

        /// <summary>
        /// HUD / 设置页使用的 WinRT 湿墨实时状态，区分真正不可用的原因，而不是只显示“待命”。
        /// </summary>
        internal string DescribeWinRTInkPipelineState()
        {
            if (!IsWinRtInkRequested)
                return "未启用";
            if (_winRTInkDisabled)
            {
                return string.IsNullOrWhiteSpace(_winRTInkLastFailure)
                    ? "启动失败 · 已回退 WPF"
                    : "启动失败 · " + _winRTInkLastFailure;
            }
            if (IsWinRTInkPipelineAvailable)
                return "已启动 · InkPresenter/DComp";
            if (!IsWinRtInkPlatformSupported)
                return "当前系统不支持 DComp/WinRT · 已回退";

            switch (ResolveLogicalInkTool())
            {
                case LogicalInkTool.Pen:
                    break;
                case LogicalInkTool.Cursor:
                    return "等待画笔工具 · 当前为光标/漫游";
                case LogicalInkTool.PointEraser:
                case LogicalInkTool.StrokeEraser:
                    return "等待画笔工具 · 当前为橡皮";
                case LogicalInkTool.Select:
                    return "等待画笔工具 · 当前为选择";
                case LogicalInkTool.Shape:
                    return "等待画笔工具 · 当前为形状";
                default:
                    return "等待画笔工具";
            }

            if (new WindowInteropHelper(this).Handle == IntPtr.Zero)
                return "等待窗口句柄";
            return "准备启动";
        }

        internal void ResetWinRTInkFailure()
        {
            _winRTInkDisabled = false;
            _winRTInkDeviceFailureNotified = false;
            _winRTInkLastFailure = null;
        }

        /// <summary>
        /// 逐指针 / 逐手势增量热路径的异常计数。坏设备下这些回调可能每帧抛异常，
        /// 直接写 Info 会瞬间刷爆 5MB 日志并触发 LogHelper 的整目录清理，把现场证据清掉。
        /// </summary>
        private static int _winRTInkDiagExceptionCount;

        /// <summary>热路径异常节流日志：只写第 1 次与每第 100 次，并带上累计次数。</summary>
        private static void LogWinRTInkCallbackException(string what, Exception ex)
        {
            var n = Interlocked.Increment(ref _winRTInkDiagExceptionCount);
            if (n == 1 || n % 100 == 0)
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] {what} 异常（累计 {n} 次）: {ex.Message}",
                    LogHelper.LogType.Info);
        }

        internal void SyncWinRTInkPipelineWithLogicalTool()
        {
            if (inkCanvas == null)
                return;
            if (_inkWetInkPipelineSyncInProgress)
                return;

            _inkWetInkPipelineSyncInProgress = true;
            try
            {
                var route = ResolveCurrentInkWetInkRoute();
                SyncNativeCurveSmoothing();
                if (!route.UsesWinRtInk)
                {
                    ShutdownWinRTInkPipeline(disposeOverlay: true);

                    bool restoreRawInput = _rawInputSuspendedByActiveWinRt;
                    _rawInputSuspendedByActiveWinRt = false;
                    if (restoreRawInput
                        && route.EffectiveInputProvider == InkInputProvider.RawInput
                        && !_rawInputInitialized)
                    {
                        InitializeRawInputStack();
                    }
                    else if (route.EffectiveInputProvider == InkInputProvider.Wpf)
                    {
                        if (inkCanvas != null)
                            inkCanvas.IsManipulationEnabled = true;
                    }
                    return;
                }

                // WinRT 的系统 Pointer 输入与 RawInput 栈互斥，但只影响运行时，
                // 不再改写用户保存的 InputProvider。
                if (_rawInputInitialized)
                {
                    _rawInputSuspendedByActiveWinRt = true;
                    ShutdownRawInputStack();
                }

                if (ShouldRunWinRTInkForCurrentTool())
                {
                    if (_winRTInkStarted && !_winRTInkDisabled)
                    {
                        ReassertHostedWinRTInkHitRouting();
                        // Already running: tool switches (color / pen type / width) must refresh
                        // the presenter's drawing attributes, not just re-run the start guard.
                        UpdateWinRTInkStyle();
                        EnsureWinRTInkPhysicalEditingMode();
                    }
                    else
                    {
                        TryStartWinRTInkPipeline();
                    }
                }
                else
                    ShutdownWinRTInkPipeline();
            }
            finally
            {
                _inkWetInkPipelineSyncInProgress = false;
            }
        }

        internal bool ShouldRunWinRTInkForCurrentTool()
        {
            if (ResolveLogicalInkTool() != LogicalInkTool.Pen)
                return false;
            if (penType != 2)
                return true;

            // 激光笔在 WinRT 后端下可选：原生 WinRT InkPresenter，或沿用应用自绘的
            // 三层霓虹湿墨（含实时弹簧平滑）。默认保持自绘，避免改变既有视觉。
            return Settings?.Canvas?.WinRtLaserWetBackend == WinRtLaserWetBackend.Native;
        }

        private void ReassertHostedWinRTInkHitRouting()
        {
            if (!_nativeCompositionActive
                || _nativeCompositionWindow?.IsValid != true
                || !_winRTInkStarted
                || _winRTInkDisabled)
            {
                return;
            }

            // 工具切换时会先按普通 WPF 批注模式收回穿透样式，随后再同步到
            // WinRT；这里把整窗穿透和原生整客户区捕获重新落回去。
            _nativeCompositionWindow.SetCaptureWholeClient(true);
            SetNativeInkWholeWindowHitThrough();
            _winRtMainOverlayHitThroughForced = true;
            // 整客户区捕获会切换原生窗扩展样式；顺手把原生窗重新插回主窗下方，
            // 防止 DWM 在样式刷新期间把下层干墨/白板背景盖到工具栏上。
            SyncNativeCompositionWindow();
        }

        internal void TryStartWinRTInkPipeline()
        {
            // RawInput 输入栈自己采集并渲染墨迹；WinRT 湿墨覆盖层由系统 InkPresenter 驱动，
            // 同时开启会在同一笔上叠出两层墨迹。
            if (_rawInputInitialized && IsRawInputStackEnabled)
                return;
            if (!IsWinRtInkEffective)
                return;
            if (inkCanvas == null)
                return;
            if (!ShouldRunWinRTInkForCurrentTool())
                return;
            if (_winRTInkStarted || _winRTInkDisabled)
                return;

            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero)
                    return;
                _winRTInkMainHwnd = hwnd;

                _winRTInkFrameFence = new Ink.WinRT.WpfRenderFrameFence(Dispatcher);
                _chromeInputForwarder = new Ink.WinRT.ChromeInputForwarder();
                var uiDispatcher = Dispatcher;
                _winRTInkInputGate = new WinRTInkInputGate(
                    classifyPointer: ClassifyWinRTInkPointer,
                    onChromePointerDown: ForwardWinRTInkChromePointerDown,
                    onChromePointerMove: ForwardWinRTInkChromePointerMove,
                    onChromePointerRelease: ForwardWinRTInkChromePointerUp,
                    onTouchPointerPress: (pointerId, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkTouchPointerPress(pointerId, p.X, p.Y)));
                    },
                    onTouchPointerMove: (pointerId, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkTouchPointerMove(pointerId, p.X, p.Y)));
                    },
                    onTouchPointerRelease: (pointerId, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkTouchPointerRelease(pointerId, p.X, p.Y)));
                    },
                    onInkPointerPress: (pointerId, device, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPausePress(pointerId, p.X, p.Y)));
                    },
                    onInkPointerMove: (pointerId, device, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPauseMove(pointerId, p.X, p.Y)));
                    },
                    onInkPointerRelease: (pointerId, device, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPauseRelease(pointerId)));
                    },
                    onTwoFingerGestureStarted: snapshot =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkTwoFingerGestureStarted(snapshot)));
                    },
                    onTwoFingerGestureDelta: snapshot =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkTwoFingerGestureDelta(snapshot)));
                    },
                    onTwoFingerGestureCompleted: () =>
                    {
                        uiDispatcher.BeginInvoke(new Action(OnWinRTInkTwoFingerGestureCompleted));
                    },
                    onStrokeEnded: OnWinRTInkStrokeEnded,
                    onStrokeCanceled: OnWinRTInkStrokeCanceled,
                    onPalmPointerPress: (pointerId, p, width, height, pressure) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPalmPointerPress(pointerId, p.X, p.Y, width, height, pressure)));
                    },
                    onPalmPointerMove: (pointerId, p, width, height, pressure) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPalmPointerMove(pointerId, p.X, p.Y, width, height, pressure)));
                    },
                    onPalmPointerRelease: (pointerId, p) =>
                    {
                        uiDispatcher.BeginInvoke(new Action(() =>
                            OnWinRTInkPalmPointerRelease(pointerId)));
                    });

                IntPtr nativeHwnd = _nativeCompositionWindow?.Handle ?? IntPtr.Zero;
                bool canHostInNativeWindow =
                    _nativeCompositionActive
                    && nativeHwnd != IntPtr.Zero
                    && _gpuInkHost?.DirectCompositionDevice != null
                    && _gpuInkHost.DirectCompositionDevice3 != null
                    && _gpuInkHost.DirectCompositionWetInkHost != null;
                if (_winRTInkOverlay != null
                    && _winRTInkOverlay.IsHostedInNativeWindow != canHostInNativeWindow)
                {
                    DisposeWinRTInkOverlay();
                }

                if (_winRTInkOverlay == null)
                {
                    if (canHostInNativeWindow)
                    {
                        _gpuInkHost.EnsureDirectCompositionRootAttached();
                        _winRTInkOverlay = new WetInkOverlayWindow(
                            hwnd,
                            nativeHwnd,
                            IsCanvasPoint,
                            _gpuInkHost.DirectCompositionDevice,
                            _gpuInkHost.DirectCompositionWetInkHost);
                        _winRtMainOverlayWasHitThrough = IsTransparentHitThrough;
                        SetNativeInkWholeWindowHitThrough();
                        _winRtMainOverlayHitThroughForced = true;
                    }
                    else
                    {
                        _winRTInkOverlay = new WetInkOverlayWindow(hwnd, IsCanvasPoint);
                    }
                }
                _gpuInkHost?.SetDirectCompositionPresenterKeepAlive(
                    _winRTInkOverlay.IsHostedInNativeWindow);
                _winRTInkHost = new WinRTInkHost(_winRTInkOverlay, _winRTInkInputGate);
                _winRTInkHost.OnDryAvailable = OnWinRTInkDryAvailable;
                _winRTInkHost.OnDryFailed = ex => DisableWinRTInkAfterFailure(ex, notify: true);

                var config = BuildWinRTInkConfig();
                _winRTInkConfig = config;
                // Real bounds before creation: the overlay is born at its final position,
                // cloaked — entering pen mode later only uncloaks it, never moves a window
                // across the screen (the source of the entry flash).
                var initialBounds = ScreenBoundsFromConfig(config);
                _winRTInkOverlay.SetBounds(
                    initialBounds.X,
                    initialBounds.Y,
                    initialBounds.Width,
                    initialBounds.Height);
                _winRTInkOverlay.SetVisualOpacity(config.WetOverlayOpacity);
                _winRTInkHost.Start(hwnd, config);
                if (_nativeCompositionActive && _nativeCompositionWindow?.IsValid == true)
                {
                    // 系统湿墨由原生 DComp 窗口接收 WM_POINTER；整块客户端交给
                    // WinRT 输入门控，画布落入 InkPresenter，工具栏由转发器回送主窗。
                    _nativeCompositionWindow.SetCanvasHitTest(null, false);
                    _nativeCompositionWindow.SetCaptureWholeClient(true);
                    SyncNativeCompositionWindow();
                }

                WireWinRTInkGeometryListeners();
                _winRTInkStarted = true;
                ReassertHostedWinRTInkHitRouting();

                // Color / width / highlighter changes mutate inkCanvas.DefaultDrawingAttributes
                // in place; push each change to the presenter so wet ink stays in sync.
                if (_winRTInkAttributesChangedHandler == null)
                {
                    _winRTInkAttributesChangedHandler = (_, __) => UpdateWinRTInkStyle();
                    inkCanvas.DefaultDrawingAttributes.AttributeChanged += _winRTInkAttributesChangedHandler;
                }

                PushWinRTInkGateSnapshots();
                EnsureWinRTInkPhysicalEditingMode();

                // Explicit first refresh: size, attributes, bounds and uncloak in one pass.
                // Relying on window events (LocationChanged/IsVisibleChanged/StateChanged)
                // to deliver the initial bounds left the overlay parked at its birth size.
                UpdateWinRTInkTarget();

                LogHelper.WriteLogToFile(
                    $"[WinRTInk] 新墨迹管线已挂载: 覆盖层 {config.WidthPx}x{config.HeightPx}px, " +
                    $"hosted={_nativeCompositionActive}, 已通知失败={_winRTInkDisabled}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] Failed to start: {ex}",
                    LogHelper.LogType.Error);
                ShutdownWinRTInkPipeline();
                DisableWinRTInkAfterFailure(ex, notify: true);
            }
        }

        private void DisposeWinRTInkOverlay()
        {
            _gpuInkHost?.SetDirectCompositionPresenterKeepAlive(false);
            var overlay = _winRTInkOverlay;
            _winRTInkOverlay = null;
            if (overlay != null)
            {
                try { overlay.Dispose(); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放覆盖层窗口失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }
        }

        private void ShutdownWinRTInkPipeline(bool disposeOverlay = false)
        {
            if (_winRtMainOverlayHitThroughForced)
            {
                _winRtMainOverlayHitThroughForced = false;
                ClearNativeInkWholeWindowHitThrough();
                if (!_winRtMainOverlayWasHitThrough
                    && !string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                    SetTransparentNotHitThrough();
            }
            _nativeCompositionWindow?.SetCaptureWholeClient(false);
            _nativeCompositionWindow?.SetCanvasHitTest(null, false);
            EnsureChromeWindowZOrderStack();
            if (!_winRTInkStarted && _winRTInkHost == null)
            {
                if (disposeOverlay) DisposeWinRTInkOverlay();
                return;
            }

            LogHelper.WriteLogToFile("[WinRTInk] 开始卸载新墨迹管线", LogHelper.LogType.Info);
            UnwireWinRTInkGeometryListeners();
            ShutdownWinRTInkPauseStraighten();
            _winRTInkTwoFingerGestureActive = false;
            EndWinRTPalmEraser();
            CommitExternalCanvasGestureHistory();

            if (_winRTInkAttributesChangedHandler != null)
            {
                try { inkCanvas.DefaultDrawingAttributes.AttributeChanged -= _winRTInkAttributesChangedHandler; }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时解绑 DefaultDrawingAttributes.AttributeChanged 失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _winRTInkAttributesChangedHandler = null;
            }

            try { _winRTInkFrameFence?.CancelAll(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时取消渲染栅栏待回调失败: {ex.Message}", LogHelper.LogType.Info);
            }
            try { _winRTInkFrameFence?.Dispose(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时释放渲染栅栏失败: {ex.Message}", LogHelper.LogType.Info);
            }
            _winRTInkFrameFence = null;

            try { _winRTInkHost?.CancelActiveStrokes(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时取消在场笔迹失败: {ex.Message}", LogHelper.LogType.Info);
            }
            try { _winRTInkHost?.Dispose(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时释放墨迹宿主失败: {ex.Message}", LogHelper.LogType.Info);
            }
            _winRTInkHost = null;

            if (disposeOverlay)
            {
                DisposeWinRTInkOverlay();
            }
            else
            {
                // Keep the overlay HWND alive (cloaked) across tool switches: it is expensive to
                // recreate (window + DComp device + cross-screen move = the entry flash) and a
                // cloaked window is invisible to composition and hit-testing, so an idle overlay
                // is completely inert. It is destroyed when UseWinRTInk is disabled or on app exit.
                try { _winRTInkOverlay?.SetOnScreen(false); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线时隐藏覆盖层窗口失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }

            _winRTInkInputGate = null;
            _chromeInputForwarder = null;
            _winRTInkConfig = null;
            _winRTInkPendingDry.Clear();
            _winRTInkDryInProgress = false;
            _winRTInkDryEndQueued = false;
            _winRTInkStarted = false;

            if (ResolveLogicalInkTool() == LogicalInkTool.Pen
                && inkCanvas != null)
            {
                try
                {
                    if (ShouldKeepWpfEditingModeNoneForManualInk())
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    else if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                        inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 卸载管线后恢复画布编辑模式失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }

            LogHelper.WriteLogToFile(
                $"[WinRTInk] 新墨迹管线已卸载，回退到旧墨迹 (editingMode={inkCanvas?.EditingMode})",
                LogHelper.LogType.Info);
        }

        private void WireWinRTInkGeometryListeners()
        {
            if (_winRTInkLocationChangedHandler == null)
            {
                _winRTInkLocationChangedHandler = (_, __) => UpdateWinRTInkTarget();
                LocationChanged += _winRTInkLocationChangedHandler;
            }

            if (_winRTInkSizeChangedHandler == null)
            {
                _winRTInkSizeChangedHandler = (_, __) => UpdateWinRTInkTarget();
                SizeChanged += _winRTInkSizeChangedHandler;
            }

            if (_winRTInkIsVisibleChangedHandler == null)
            {
                _winRTInkIsVisibleChangedHandler = (_, __) => UpdateWinRTInkTarget();
                IsVisibleChanged += _winRTInkIsVisibleChangedHandler;
            }

            StateChanged -= WinRTInk_StateChanged;
            StateChanged += WinRTInk_StateChanged;
        }

        private void UnwireWinRTInkGeometryListeners()
        {
            if (_winRTInkLocationChangedHandler != null)
            {
                LocationChanged -= _winRTInkLocationChangedHandler;
                _winRTInkLocationChangedHandler = null;
            }

            if (_winRTInkIsVisibleChangedHandler != null)
            {
                IsVisibleChanged -= _winRTInkIsVisibleChangedHandler;
                _winRTInkIsVisibleChangedHandler = null;
            }

            if (_winRTInkSizeChangedHandler != null)
            {
                SizeChanged -= _winRTInkSizeChangedHandler;
                _winRTInkSizeChangedHandler = null;
            }

            StateChanged -= WinRTInk_StateChanged;
        }

        private void WinRTInk_StateChanged(object sender, EventArgs e)
        {
            UpdateWinRTInkTarget();
        }

        private void UpdateWinRTInkTarget()
        {
            if (!_winRTInkStarted || _winRTInkHost == null || _winRTInkDisabled)
                return;

            try
            {
                var config = BuildWinRTInkConfig();
                _winRTInkConfig = config;
                _winRTInkOverlay.SetVisualOpacity(config.WetOverlayOpacity);
                _winRTInkHost.SetSize(config.WidthPx, config.HeightPx);
                _winRTInkHost.UpdateConfig(config);
                _winRTInkHost.SetInputEnabled(IsVisible && WindowState != WindowState.Minimized);

                var bounds = ScreenBoundsFromConfig(config);
                _winRTInkOverlay.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

                PushWinRTInkGateSnapshots();
                RefreshWinRTInkOverlayVisibility();
                ReassertHostedWinRTInkHitRouting();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] UpdateTarget failed: {ex}",
                    LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// Re-pushes the current drawing style (color / width / pen type / pressure) to the
        /// presenter without touching geometry. Called on DefaultDrawingAttributes changes
        /// and tool-mode switches; the dry-ink converter reads the same refreshed config,
        /// so wet and dry ink stay consistent.
        /// </summary>
        internal void UpdateWinRTInkStyle()
        {
            if (!_winRTInkStarted || _winRTInkHost == null || _winRTInkDisabled)
                return;

            try
            {
                var config = BuildWinRTInkConfig();
                _winRTInkConfig = config;
                _winRTInkOverlay?.SetVisualOpacity(config.WetOverlayOpacity);
                _winRTInkHost.UpdateConfig(config);
                PushWinRTInkGateSnapshots();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] UpdateStyle failed: {ex}",
                    LogHelper.LogType.Error);
            }
        }

        // ---- WinRT touch/gesture bridge ----------------------------------------------

        private bool _winRTInkTwoFingerGestureActive;
        private readonly Dictionary<uint, PalmEraserContactTracker> _winRTPalmContacts =
            new Dictionary<uint, PalmEraserContactTracker>();
        private readonly Dictionary<uint, double> _winRTPalmLockedAreas =
            new Dictionary<uint, double>();
        private uint _winRTPalmPointerId;
        private bool _winRTPalmActive;

        private Point WinRTInkPointToCanvasDip(double xPhysical, double yPhysical)
        {
            var config = _winRTInkConfig;
            if (config == null)
                return new Point(xPhysical, yPhysical);

            return new Point(
                xPhysical / Math.Max(1.0, config.DpiScaleX) - config.CanvasOriginDip.X,
                yPhysical / Math.Max(1.0, config.DpiScaleY) - config.CanvasOriginDip.Y);
        }

        private void OnWinRTInkTouchPointerPress(uint pointerId, double x, double y)
        {
            if (!IsBoardRoamingMode)
                return;

            BeginBoardRoamingContact(unchecked((int)pointerId), WinRTInkPointToCanvasDip(x, y));
        }

        private void OnWinRTInkTouchPointerMove(uint pointerId, double x, double y)
        {
            if (!IsBoardRoamingMode)
                return;

            MoveBoardRoamingContact(unchecked((int)pointerId), WinRTInkPointToCanvasDip(x, y));
        }

        private void OnWinRTInkTouchPointerRelease(uint pointerId, double x, double y)
        {
            if (!IsBoardRoamingMode)
                return;

            EndBoardRoamingContact(unchecked((int)pointerId));
        }

        private void OnWinRTInkPalmPointerPress(
            uint pointerId, double x, double y,
            double width, double height, double pressure)
        {
            if (_winRTPalmActive || !TryApplyWinRTPalmSizeOverride(ref width, ref height))
                return;
            if (GetPalmEraserRuntimeBlockReason(allowMultiTouchWriting: true) != null)
                return;

            var tracker = new PalmEraserContactTracker();
            _winRTPalmContacts[pointerId] = tracker;
            double lockedArea = 0;
            if (!UpdatePalmContact(tracker, width, height, pressure,
                    ref lockedArea, out double eraserWidth, out double eraserHeight, "WPF"))
                return;

            _winRTPalmLockedAreas[pointerId] = lockedArea;
            _winRTPalmPointerId = pointerId;
            _winRTPalmActive = true;
            _winRTInkInputGate.PalmEraserActive = true;

            Point point = WinRTInkPointToCanvasDip(x, y);
            BeginPalmEraser(point, eraserWidth, eraserHeight);
        }

        private void OnWinRTInkPalmPointerMove(
            uint pointerId, double x, double y,
            double width, double height, double pressure)
        {
            if ((_winRTPalmActive && pointerId != _winRTPalmPointerId)
                || !_winRTPalmContacts.TryGetValue(pointerId, out var tracker)
                || !TryApplyWinRTPalmSizeOverride(ref width, ref height))
                return;

            double lockedArea = _winRTPalmLockedAreas.TryGetValue(pointerId, out double locked)
                ? locked
                : 0;
            if (!UpdatePalmContact(tracker, width, height, pressure,
                    ref lockedArea, out double eraserWidth, out double eraserHeight, "WPF"))
                return;

            _winRTPalmLockedAreas[pointerId] = lockedArea;
            Point point = WinRTInkPointToCanvasDip(x, y);
            if (!_winRTPalmActive)
            {
                _winRTPalmPointerId = pointerId;
                _winRTPalmActive = true;
                _winRTInkInputGate.PalmEraserActive = true;
                BeginPalmEraser(point, eraserWidth, eraserHeight);
            }
            else
            {
                MovePalmEraser(point, eraserWidth, eraserHeight);
            }
        }

        private void OnWinRTInkPalmPointerRelease(uint pointerId)
        {
            if (!_winRTPalmContacts.ContainsKey(pointerId))
                return;

            if (_winRTPalmActive && pointerId == _winRTPalmPointerId)
                EndWinRTPalmEraser();
            else
            {
                _winRTPalmContacts.Remove(pointerId);
                _winRTPalmLockedAreas.Remove(pointerId);
            }
        }

        private static bool TryApplyWinRTPalmSizeOverride(ref double width, ref double height)
        {
            if (RawSizeOverride.Enabled && RawSizeOverride.Mode == RawSizeOverrideMode.Dip)
                RawSizeOverride.TryApplyDip(ref width, ref height);
            return double.IsFinite(width) && width > 0
                && double.IsFinite(height) && height > 0;
        }

        private void EndWinRTPalmEraser()
        {
            if (!_winRTPalmActive && !isPalmEraserActive)
                return;

            _winRTPalmActive = false;
            _winRTPalmPointerId = 0;
            _winRTPalmContacts.Clear();
            _winRTPalmLockedAreas.Clear();
            if (_winRTInkInputGate != null)
                _winRTInkInputGate.PalmEraserActive = false;
            try { EndPalmEraser(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void OnWinRTInkTwoFingerGestureStarted(WinRTInkGestureSnapshot snapshot)
        {
            CommitBoothInkPreview();
            _winRTInkTwoFingerGestureActive = true;
            // The input gate has already marked the old wet contacts handled. Stop every
            // pause timer here; no dry batch should be created for the gesture.
            ShutdownWinRTInkPauseStraighten();
            // 手势期间关闭逐帧历史记录，结束时统一提交一条撤销记录。
            // 漫游/展台手势只变换视图，不写入撤销历史。
            if (!IsBoardRoamingMode && !_isVideoPresenterSpecialMode)
                BeginExternalCanvasGestureHistory();
        }

        private void OnWinRTInkTwoFingerGestureDelta(WinRTInkGestureSnapshot snapshot)
        {
            if (!_winRTInkTwoFingerGestureActive || inkCanvas == null)
                return;

            var previousFirst = WinRTInkPointToCanvasDip(
                snapshot.PreviousFirst.X,
                snapshot.PreviousFirst.Y);
            var previousSecond = WinRTInkPointToCanvasDip(
                snapshot.PreviousSecond.X,
                snapshot.PreviousSecond.Y);
            var currentFirst = WinRTInkPointToCanvasDip(
                snapshot.CurrentFirst.X,
                snapshot.CurrentFirst.Y);
            var currentSecond = WinRTInkPointToCanvasDip(
                snapshot.CurrentSecond.X,
                snapshot.CurrentSecond.Y);

            // Board roaming has a dedicated contact-point state machine. Normally WinRT ink
            // is shut down before entering roaming, but keeping this route makes the bridge
            // safe when a mode switch races with the overlay input thread.
            if (IsBoardRoamingMode)
            {
                MoveBoardRoamingContact(
                    unchecked((int)snapshot.FirstPointerId),
                    currentFirst);
                MoveBoardRoamingContact(
                    unchecked((int)snapshot.SecondPointerId),
                    currentSecond);
                return;
            }

            if (_isVideoPresenterSpecialMode)
            {
                ApplyWinRTVideoPresenterGesture(previousFirst, previousSecond, currentFirst, currentSecond);
                return;
            }

            ApplyWinRTCanvasTwoFingerGesture(
                previousFirst,
                previousSecond,
                currentFirst,
                currentSecond);
        }

        private void OnWinRTInkTwoFingerGestureCompleted()
        {
            _winRTInkTwoFingerGestureActive = false;
            CommitBoothInkPreview();
            CommitExternalCanvasGestureHistory();
            if (IsBoardRoamingMode)
                CompletePluginCanvasViewportTransform();
        }

        private void ApplyWinRTVideoPresenterGesture(
            Point previousFirst,
            Point previousSecond,
            Point currentFirst,
            Point currentSecond)
        {
            var previousMidpoint = new Point(
                (previousFirst.X + previousSecond.X) / 2,
                (previousFirst.Y + previousSecond.Y) / 2);
            var currentMidpoint = new Point(
                (currentFirst.X + currentSecond.X) / 2,
                (currentFirst.Y + currentSecond.Y) / 2);
            var translation = currentMidpoint - previousMidpoint;
            bool deferInk = EnsureBoothInkPreview();

            if (Math.Abs(translation.X) > 0.001 || Math.Abs(translation.Y) > 0.001)
            {
                _boothPreviewTranslateX += translation.X;
                _boothPreviewTranslateY += translation.Y;
                ApplyBoothPreviewTransform();

                if (!deferInk)
                {
                    var translateMatrix = Matrix.Identity;
                    translateMatrix.Translate(translation.X, translation.Y);
                    try
                    {
                        foreach (var stroke in inkCanvas.Strokes)
                            stroke.Transform(translateMatrix, false);
                        timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                        ResetRotationBaseline();
                    }
                    catch (Exception ex)
                    {
                        LogWinRTInkCallbackException("双指手势平移后同步变换画布墨迹与历史", ex);
                    }
                }
                if (deferInk) UpdateBoothInkPreviewFromState();
            }

            var previousDistance = GetDistance(previousFirst, previousSecond);
            var currentDistance = GetDistance(currentFirst, currentSecond);
            if (previousDistance <= 0.001 || currentDistance <= 0.001)
                return;

            var scaleFactor = currentDistance / previousDistance;
            if (Math.Abs(scaleFactor - 1.0) < 0.001)
                return;

            var newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));
            var ratio = newScale / Math.Max(0.0001, _boothPreviewScale);
            var newTranslateX = currentMidpoint.X
                                - (currentMidpoint.X - _boothPreviewTranslateX) * ratio;
            var newTranslateY = currentMidpoint.Y
                                - (currentMidpoint.Y - _boothPreviewTranslateY) * ratio;

            _boothPreviewScale = newScale;
            _boothPreviewTranslateX = newTranslateX;
            _boothPreviewTranslateY = newTranslateY;
            ApplyBoothPreviewTransform();
            if (deferInk) UpdateBoothInkPreviewFromState();
            else ScaleInkCanvasStrokes(currentMidpoint, ratio);
        }

        private void ApplyWinRTCanvasTwoFingerGesture(
            Point previousFirst,
            Point previousSecond,
            Point currentFirst,
            Point currentSecond)
        {
            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("移动或缩放内容");
                return;
            }

            var previousMidpoint = new Point(
                (previousFirst.X + previousSecond.X) / 2,
                (previousFirst.Y + previousSecond.Y) / 2);
            var currentMidpoint = new Point(
                (currentFirst.X + currentSecond.X) / 2,
                (currentFirst.Y + currentSecond.Y) / 2);
            var translation = currentMidpoint - previousMidpoint;
            var previousDistance = GetDistance(previousFirst, previousSecond);
            var currentDistance = GetDistance(currentFirst, currentSecond);
            var scale = previousDistance > 0.001 && currentDistance > 0.001
                ? currentDistance / previousDistance
                : 1.0;
            var rotation = NormalizeWinRTGestureAngle(
                Math.Atan2(currentSecond.Y - currentFirst.Y, currentSecond.X - currentFirst.X)
                - Math.Atan2(previousSecond.Y - previousFirst.Y, previousSecond.X - previousFirst.X));

            var enableTranslate = GestureTwoFingerTranslateEnabledForCurrentContext;
            var enableRotate = GestureTwoFingerRotationEnabledForCurrentContext;
            var enableZoom = GestureTwoFingerZoomEnabledForCurrentContext;

            var matrix = Matrix.Identity;
            if (enableTranslate)
                matrix.Translate(translation.X, translation.Y);
            if (enableRotate)
                matrix.RotateAt(rotation, currentMidpoint.X, currentMidpoint.Y);
            if (enableZoom)
                matrix.ScaleAt(scale, scale, currentMidpoint.X, currentMidpoint.Y);

            if (matrix.IsIdentity)
                return;

            _isApplyingCanvasGesture = true;
            try { ApplyWinRTCanvasGestureMatrix(matrix, enableZoom, scale, scale); }
            finally { _isApplyingCanvasGesture = false; }
        }

        private void ApplyWinRTCanvasGestureMatrix(
            Matrix matrix,
            bool scaleStrokeAttributes,
            double scaleX,
            double scaleY)
        {
            if (inkCanvas == null)
                return;

            _canvasGestureDiagSource = "winrt-touch";
            var strokes = inkCanvas.GetSelectedStrokes();
            if (strokes.Count == 0
                && (_canvasGestureDeferredActive || TryBeginDeferredCanvasGesturePreview()))
            {
                UpdateDeferredCanvasGesturePreview(
                    matrix, new Vector(scaleX, scaleY), scaleStrokeAttributes);
                return;
            }
            if (strokes.Count != 0)
            {
                foreach (var stroke in strokes)
                {
                    stroke.Transform(matrix, false);
                    UpdateWinRTGestureCircle(stroke);
                }
                if (scaleStrokeAttributes && (Math.Abs(scaleX - 1) > 1e-9 || Math.Abs(scaleY - 1) > 1e-9))
                    PreviewGestureTipScale(scaleX, scaleY);
                return;
            }

            foreach (var stroke in inkCanvas.Strokes)
                stroke.Transform(matrix, false);

            // 缩放预览走笔尖变换，避免逐帧改 Width/Height 触发全量重绘。
            if (scaleStrokeAttributes && (Math.Abs(scaleX - 1) > 1e-9 || Math.Abs(scaleY - 1) > 1e-9))
                PreviewGestureTipScale(scaleX, scaleY);

            TransformCanvasImages(matrix);
            foreach (var circle in circles)
            {
                circle.R = GetDistance(
                    circle.Stroke.StylusPoints[0].ToPoint(),
                    circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].ToPoint()) / 2;
                circle.Centroid = new Point(
                    (circle.Stroke.StylusPoints[0].X
                        + circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].X) / 2,
                    (circle.Stroke.StylusPoints[0].Y
                        + circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].Y) / 2);
            }

            PublishPluginCanvasViewportTransform(matrix);
        }

        private void UpdateWinRTGestureCircle(Stroke stroke)
        {
            if (stroke == null || stroke.StylusPoints.Count < 2)
                return;

            foreach (var circle in circles)
            {
                if (circle.Stroke != stroke)
                    continue;

                var midpoint = circle.Stroke.StylusPoints.Count / 2;
                circle.R = GetDistance(
                    circle.Stroke.StylusPoints[0].ToPoint(),
                    circle.Stroke.StylusPoints[midpoint].ToPoint()) / 2;
                circle.Centroid = new Point(
                    (circle.Stroke.StylusPoints[0].X + circle.Stroke.StylusPoints[midpoint].X) / 2,
                    (circle.Stroke.StylusPoints[0].Y + circle.Stroke.StylusPoints[midpoint].Y) / 2);
                break;
            }
        }

        private static double NormalizeWinRTGestureAngle(double radians)
        {
            while (radians > Math.PI)
                radians -= Math.PI * 2;
            while (radians < -Math.PI)
                radians += Math.PI * 2;
            return radians * 180 / Math.PI;
        }

        // ---- Pause straightening (WinRT path) ---------------------------------------
        //
        // The legacy WPF path watched StylusMove and force-committed the in-progress stroke
        // when the pen paused for PauseStraightenDelay ms (MW_TouchEvents.TryPauseStraightenInkMode):
        // the segment start→pause became a straight line, and continued writing started a new
        // stroke. The OS wet stroke cannot be edited mid-flight, so this path instead records
        // the pause position from the input gate and applies the same transform when the
        // stroke dries: points up to the pause become a straight line, the points after the
        // pause are kept as a separate continuation stroke.

        private const double WinRTInkPauseMatchToleranceDip = 20.0;
        private const double WinRTInkPauseStraightenMinLengthDip = 100.0;
        private const double WinRTInkPauseJitterThresholdPx = 1.5;

        private sealed class WinRTInkPauseState
        {
            public DispatcherTimer Timer { get; set; }
            public bool Tracking { get; set; }
            public bool Pending { get; set; }
            public Point LastPos { get; set; }
            public Point AnchorPos { get; set; }
            public Point PausePos { get; set; }
        }

        private readonly struct WinRTInkPauseMetadata
        {
            public WinRTInkPauseMetadata(bool hasPause, Point pausePosition)
            {
                HasPause = hasPause;
                PausePosition = pausePosition;
            }

            public bool HasPause { get; }
            public Point PausePosition { get; }
        }

        private readonly Dictionary<uint, WinRTInkPauseState> _winRTInkPauseStates =
            new Dictionary<uint, WinRTInkPauseState>();

        /// <summary>UI thread (marshaled from the ink input gate): an ink-allowed pointer began.</summary>
        private void OnWinRTInkPausePress(uint pointerId, double x, double y)
        {
            // 原生湿墨输入不经过 WPF Stylus/Touch 事件，仅写入坐标快照供独立采样循环消费。
            FeedEdgeExpandHintExternalSample(WinRTInkPointToCanvasDip(x, y));

            if (!Settings.Canvas.PauseStraightenLine || drawingShapeMode != 0)
            {
                RemoveWinRTInkPauseState(pointerId);
                return;
            }

            var position = new Point(x, y);
            var state = GetOrCreateWinRTInkPauseState(pointerId);
            state.Pending = false;
            state.Tracking = true;
            state.LastPos = position;
            state.AnchorPos = position;
            ResetWinRTInkPauseTimer(pointerId, state);
        }

        /// <summary>UI thread (throttled feed from the ink input gate): a pointer moved.</summary>
        private void OnWinRTInkPauseMove(uint pointerId, double x, double y)
        {
            FeedEdgeExpandHintExternalSample(WinRTInkPointToCanvasDip(x, y));

            if (!_winRTInkPauseStates.TryGetValue(pointerId, out var state)
                || !state.Tracking)
                return;

            state.LastPos = new Point(x, y);
            var dx = x - state.AnchorPos.X;
            var dy = y - state.AnchorPos.Y;
            if (dx * dx + dy * dy < WinRTInkPauseJitterThresholdPx * WinRTInkPauseJitterThresholdPx)
                return; // sub-pixel jitter while holding still does not count as movement

            state.AnchorPos = state.LastPos;
            ResetWinRTInkPauseTimer(pointerId, state);
        }

        /// <summary>UI thread (marshaled from the ink input gate): a pointer lifted.</summary>
        private void OnWinRTInkPauseRelease(uint pointerId)
        {
            if (!_winRTInkPauseStates.TryGetValue(pointerId, out var state))
                return;

            state.Tracking = false;
            state.Timer?.Stop();
            // A pause already detected stays pending until the matching dry stroke consumes it.
            if (!state.Pending)
                RemoveWinRTInkPauseState(pointerId);
        }

        private WinRTInkPauseState GetOrCreateWinRTInkPauseState(uint pointerId)
        {
            if (_winRTInkPauseStates.TryGetValue(pointerId, out var state))
                return state;

            state = new WinRTInkPauseState();
            _winRTInkPauseStates[pointerId] = state;
            return state;
        }

        private void ResetWinRTInkPauseTimer(uint pointerId, WinRTInkPauseState state)
        {
            var delay = Settings.Canvas.PauseStraightenDelay;
            if (delay < 100)
                delay = 100;

            if (state.Timer == null)
            {
                state.Timer = new DispatcherTimer();
                state.Timer.Tick += (s, e) =>
                {
                    state.Timer.Stop();
                    if (!_winRTInkPauseStates.TryGetValue(pointerId, out var current)
                        || !ReferenceEquals(current, state)
                        || !state.Tracking)
                        return;

                    // The pointer has been still for the whole delay: record its pause point.
                    state.Pending = true;
                    state.PausePos = state.LastPos;
                };
            }

            state.Timer.Interval = TimeSpan.FromMilliseconds(delay);
            state.Timer.Stop();
            state.Timer.Start();
        }

        private void RemoveWinRTInkPauseState(uint pointerId)
        {
            if (!_winRTInkPauseStates.TryGetValue(pointerId, out var state))
                return;
            state.Timer?.Stop();
            _winRTInkPauseStates.Remove(pointerId);
        }

        private void ShutdownWinRTInkPauseStraighten()
        {
            foreach (var state in _winRTInkPauseStates.Values)
                state.Timer?.Stop();
            _winRTInkPauseStates.Clear();
            while (_winRTInkEndedPointerIds.TryDequeue(out _)) { }
        }

        /// <summary>
        /// Captures pause metadata for the strokes whose StrokeEnded events preceded this dry
        /// batch. StrokeEnded carries the pointer ID while StrokesCollected only carries points,
        /// so the queue preserves the OS event order without touching WPF from the ink thread.
        /// </summary>
        private IReadOnlyList<WinRTInkPauseMetadata> CaptureWinRTInkPauseMetadata(int strokeCount)
        {
            var metadata = new List<WinRTInkPauseMetadata>(Math.Max(0, strokeCount));
            for (var i = 0; i < strokeCount; i++)
            {
                if (!_winRTInkEndedPointerIds.TryDequeue(out var pointerId))
                {
                    metadata.Add(default(WinRTInkPauseMetadata));
                    continue;
                }

                if (_winRTInkPauseStates.TryGetValue(pointerId, out var state))
                {
                    metadata.Add(new WinRTInkPauseMetadata(state.Pending, state.PausePos));
                    state.Pending = false;
                    if (!state.Tracking)
                        RemoveWinRTInkPauseState(pointerId);
                }
                else
                {
                    metadata.Add(default(WinRTInkPauseMetadata));
                }
            }

            return metadata;
        }
        /// <summary>
        /// Splits one dry batch at the recorded pause point: the segment before the pause is
        /// returned as a straightened point set (start, optional 1/3 and 2/3, pause point,
        /// flat 0.5 pressure — same shape as the legacy TryPauseStraighten), the points from
        /// the pause onward are returned as a continuation stroke. Returns false (and leaves
        /// the batch untouched) when no pause was pending or the batch never passed the pause
        /// position.
        /// </summary>
        private bool TrySplitBatchOnPauseStraighten(
            IReadOnlyList<global::Windows.UI.Input.Inking.InkPoint> batch,
            WinRTInkConfig config,
            WinRTInkPauseMetadata pauseMetadata,
            out IReadOnlyList<global::Windows.UI.Input.Inking.InkPoint> straightened,
            out IReadOnlyList<global::Windows.UI.Input.Inking.InkPoint> continuation)
        {
            straightened = null;
            continuation = null;
            if (!pauseMetadata.HasPause || batch == null || batch.Count < 2)
                return false;

            var pause = pauseMetadata.PausePosition;
            var dpi = Math.Max(1.0, Math.Max(config.DpiScaleX, config.DpiScaleY));

            var nearestIndex = -1;
            double nearestDistSq = double.MaxValue;
            for (var i = 0; i < batch.Count; i++)
            {
                var p = batch[i].Position;
                var dx = p.X - pause.X;
                var dy = p.Y - pause.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq < nearestDistSq)
                {
                    nearestDistSq = distSq;
                    nearestIndex = i;
                }
            }

            var tolerancePx = WinRTInkPauseMatchToleranceDip * dpi;
            if (nearestIndex < 1 || nearestDistSq > tolerancePx * tolerancePx)
                return false;

            var start = batch[0].Position;
            var pausePoint = batch[nearestIndex].Position;
            var dxLine = pausePoint.X - start.X;
            var dyLine = pausePoint.Y - start.Y;
            var lengthPx = Math.Sqrt(dxLine * dxLine + dyLine * dyLine);

            var straight = new List<global::Windows.UI.Input.Inking.InkPoint>
            {
                new global::Windows.UI.Input.Inking.InkPoint(start, 0.5f)
            };
            if (lengthPx > WinRTInkPauseStraightenMinLengthDip * dpi)
            {
                straight.Add(new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point(
                        start.X + dxLine / 3.0,
                        start.Y + dyLine / 3.0),
                    0.5f));
                straight.Add(new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point(
                        start.X + dxLine * 2.0 / 3.0,
                        start.Y + dyLine * 2.0 / 3.0),
                    0.5f));
            }
            straight.Add(new global::Windows.UI.Input.Inking.InkPoint(pausePoint, 0.5f));
            straightened = straight;

            if (nearestIndex < batch.Count - 1)
            {
                var rest = new List<global::Windows.UI.Input.Inking.InkPoint>(batch.Count - nearestIndex);
                for (var i = nearestIndex; i < batch.Count; i++)
                    rest.Add(batch[i]);
                continuation = rest;
            }

            return true;
        }

        private (int X, int Y, int Width, int Height) ScreenBoundsFromConfig(WinRTInkConfig config)
        {
            try
            {
                var topLeft = PointToScreen(new Point(0, 0));
                return (
                    (int)Math.Round(topLeft.X),
                    (int)Math.Round(topLeft.Y),
                    Math.Max(1, (int)Math.Round(config.WidthPx)),
                    Math.Max(1, (int)Math.Round(config.HeightPx)));
            }
            catch
            {
                return ((int)Math.Round(Left), (int)Math.Round(Top), 1, 1);
            }
        }

        private WinRTInkConfig BuildWinRTInkConfig()
        {
            var dpi = GetWinRTDpiScales();
            var style = CaptureWinRTStrokeStyleSnapshot();

            var widthDip = Math.Max(1.0, ActualWidth);
            var heightDip = Math.Max(1.0, ActualHeight);
            var widthPx = (float)(widthDip * dpi.X);
            var heightPx = (float)(heightDip * dpi.Y);

            var origin = InkCanvasOriginInWindow();
            var allowHardwarePressure = !style.IgnorePressure
                && !style.IsHighlighter
                && !style.TipRectangle
                && style.PenPressureWidthMode == 0;

            return new WinRTInkConfig(
                widthPx,
                heightPx,
                style,
                dpi.X,
                dpi.Y,
                origin,
                allowHardwarePressure);
        }

        private Point InkCanvasOriginInWindow()
        {
            if (inkCanvas == null)
                return new Point(0, 0);
            try
            {
                return inkCanvas.TransformToAncestor(this).Transform(new Point(0, 0));
            }
            catch
            {
                return new Point(0, 0);
            }
        }

        internal WinRTStrokeStyleSnapshot CaptureWinRTStrokeStyleSnapshot()
        {
            var attrs = inkCanvas.DefaultDrawingAttributes;
            var color = attrs.Color;

            var isHighlighterMode = penType == 1
                                    || attrs.IsHighlighter
                                    || attrs.StylusTip == StylusTip.Rectangle;
            var isFixedWidthMode = isHighlighterMode || penType == 2;
            var tipRectangle = attrs.StylusTip == StylusTip.Rectangle || penType == 1;
            var useVelocity = ShouldUseRealtimeVelocityBrushTip()
                              && !isFixedWidthMode
                              && drawingShapeMode == 0
                              && !isPalmEraserActive;
            var fitToCurve = IsRealtimeInkSmoothingEnabled
                             && drawingShapeMode == 0
                             && !isPalmEraserActive;

            return new WinRTStrokeStyleSnapshot(
                color,
                Math.Max(0.1, attrs.Width),
                Math.Max(0.1, attrs.Height),
                isHighlighter: attrs.IsHighlighter,
                ignorePressure: Settings.Canvas.DisablePressure || isFixedWidthMode,
                tipRectangle,
                useVelocityBrushTip: useVelocity,
                isLaser: penType == 2,
                penPressureWidthMode: Settings.Canvas.PenPressureWidthMode,
                fitToCurve: fitToCurve);
        }

        private void PushWinRTInkGateSnapshots()
        {
            if (_winRTInkInputGate == null)
                return;

            _winRTInkInputGate.CanvasInputEnabled =
                IsEnabled && IsVisible && inkCanvas != null && !IsPluginCanvasToolActive && !IsExternalAnnotationActive;
            _winRTInkInputGate.PageFrozen = IsCurrentPageFrozen;
            _winRTInkInputGate.MultiTouchWriting = MultiTouchWritingEnabled;
            _winRTInkInputGate.TwoFingerGestureAllowed = ResolveTwoFingerGestureAllowed();
            bool winRTPalmAvailable = GetPalmEraserRuntimeBlockReason(allowMultiTouchWriting: true) == null;
            _winRTInkInputGate.PalmEraserEnabled = winRTPalmAvailable;
            _winRTInkInputGate.PalmSizeOverrideEnabled =
                RawSizeOverride.Enabled && RawSizeOverride.Mode == RawSizeOverrideMode.Dip;
            _winRTInkInputGate.PalmSizeOverrideWidthDip =
                _winRTInkInputGate.PalmSizeOverrideEnabled ? RawSizeOverride.Width : 0;
            _winRTInkInputGate.PalmSizeOverrideHeightDip =
                _winRTInkInputGate.PalmSizeOverrideEnabled ? RawSizeOverride.Height : 0;

            var palm = BuildPalmEraserPolicy();
            _winRTInkInputGate.PalmEraserThresholdDip = winRTPalmAvailable && palm.Enabled
                ? PalmThresholdDip(palm)
                : double.MaxValue;
        }

        private static double PalmThresholdDip(Ink.PalmEraserPolicy policy)
        {
            // Approximation of PalmEraserCalculator's threshold: bounds * thresholdFactor *
            // sensitivity. Exact recognition is evaluated per-contact in the gate.
            return policy.BoundsWidthDip * policy.ThresholdFactor * policy.SensitivityMultiplier;
        }

        private void EnsureWinRTInkPhysicalEditingMode()
        {
            if (inkCanvas == null)
                return;

            if (!ShouldRunWinRTInkForCurrentTool())
                return;
            if (!IsWinRTInkPipelineAvailable)
                return;

            if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
        }

        private LogicalInkTool ResolveLogicalInkTool()
        {
            if (_presentationElementSelection || IsExternalAnnotationActive)
                return LogicalInkTool.Cursor;
            if (IsBoardRoamingMode)
                return LogicalInkTool.BoardRoam;
            if (drawingShapeMode != 0
                || string.Equals(_currentToolMode, "shape", StringComparison.OrdinalIgnoreCase))
                return LogicalInkTool.Shape;

            switch (_currentToolMode)
            {
                case "pen":
                case "color":
                    return LogicalInkTool.Pen;
                case "eraser":
                    return LogicalInkTool.PointEraser;
                case "eraserByStrokes":
                    return LogicalInkTool.StrokeEraser;
                case "select":
                    return LogicalInkTool.Select;
                case "roaming":
                    return LogicalInkTool.BoardRoam;
                case "cursor":
                default:
                    return LogicalInkTool.Cursor;
            }
        }

        private bool ResolveTwoFingerGestureAllowed()
        {
            if (_pluginCanvasGestureHandler != null)
                return true;
            if (_isVideoPresenterSpecialMode)
                return BoothTwoFingerTranslateEnabled || BoothTwoFingerZoomEnabled;
            if (IsBoardRoamingMode || IsCurrentPageFrozen
                || !IsCanvasTwoFingerGestureEligibleForCurrentTool())
                return false;
            if ((IsInPPTPresentationMode || ArePPTControlsVisible)
                && !Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode)
                return false;
            return GestureTwoFingerTranslateEnabledForCurrentContext
                || GestureTwoFingerZoomEnabledForCurrentContext
                || GestureTwoFingerRotationEnabledForCurrentContext;
        }

        private bool IsCanvasPoint(int screenX, int screenY)
        {
            // Inert whenever the pipeline is down: the overlay stays cloaked then (invisible
            // to hit-testing), but if a NCHITTEST ever leaks through, everything passes.
            if (!IsWinRTInkPipelineAvailable)
                return false;

            CanvasHitZone zone;
            string detail;
            try
            {
                var windowPoint = PointFromScreen(new Point(screenX, screenY));
                zone = ResolveHitZone(windowPoint.X, windowPoint.Y, out detail);
            }
            catch (Exception ex)
            {
                zone = CanvasHitZone.Outside;
                detail = $"IsCanvasPoint exception: {ex.GetType().Name}: {ex.Message}";
            }

            LogWinRTInkHitTestResult(zone, detail, screenX, screenY);
            return zone == CanvasHitZone.CanvasSurface;
        }

        private CanvasHitZone _lastWinRTInkHitZone = (CanvasHitZone)(-1);
        private string _lastWinRTInkHitDetail;

        /// <summary>
        /// Field diagnostics for the overlay hit-test gate: logs each transition (zone or
        /// classification changed) so unclickable-chrome reports can be traced to the exact
        /// decision — top-level window under the cursor and the WPF element hit.
        /// </summary>
        private void LogWinRTInkHitTestResult(CanvasHitZone zone, string detail, int screenX, int screenY)
        {
            if (zone == _lastWinRTInkHitZone && detail == _lastWinRTInkHitDetail)
                return;
            _lastWinRTInkHitZone = zone;
            _lastWinRTInkHitDetail = detail;
            try
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] NCHITTEST screen=({screenX},{screenY}) zone={zone} {detail ?? ""}",
                    LogHelper.LogType.Event);
            }
            catch { /* never throw from hit-test logging */ }
        }

        private enum CanvasHitZone
        {
            Outside,
            UiChrome,
            SelectionOverlay,
            EraserOverlay,
            CanvasSurface
        }

        private enum TopWindowClass
        {
            Main,
            Overlay,
            Foreign
        }

        private CanvasHitZone ResolveHitZone(double xDip, double yDip, out string detail)
        {
            detail = null;
            if (inkCanvas == null)
            {
                detail = "inkCanvas==null";
                return CanvasHitZone.Outside;
            }

            try
            {
                var windowPoint = new Point(xDip, yDip);
                if (windowPoint.X < 0 || windowPoint.Y < 0
                    || windowPoint.X > ActualWidth || windowPoint.Y > ActualHeight)
                {
                    detail = "outside window bounds";
                    return CanvasHitZone.Outside;
                }

                var topClass = ClassifyTopWindow(windowPoint);
                var hit = InputHitTest(windowPoint) as DependencyObject;
                detail = $"top={topClass} hit={DescribeHit(hit)}";

                if (topClass == TopWindowClass.Foreign)
                {
                    detail += " [foreign-top-window]";
                    return CanvasHitZone.Outside;
                }

                if (hit != null
                    && (IsUnderNamed(hit, "EraserOverlayCanvas")
                        || IsUnderElement(hit, EraserOverlayCanvas)))
                {
                    detail += " [eraser-overlay]";
                    return CanvasHitZone.EraserOverlay;
                }

                if (hit != null)
                {
                    var selectionCover = FindName("GridInkCanvasSelectionCover") as FrameworkElement;
                    if (selectionCover != null
                        && selectionCover.Visibility == Visibility.Visible
                        && (IsUnderNamed(hit, "GridInkCanvasSelectionCover")
                            || IsUnderElement(hit, selectionCover)))
                    {
                        detail += " [selection-overlay]";
                        return CanvasHitZone.SelectionOverlay;
                    }
                }

                if (hit != null && IsUiChromeHit(hit))
                {
                    detail += " [chrome]";
                    return CanvasHitZone.UiChrome;
                }

                if (hit != null && !IsUnderElement(hit, inkCanvas))
                {
                    detail += " [non-canvas-structural]";
                    return CanvasHitZone.UiChrome;
                }

                detail += " [canvas]";
                return CanvasHitZone.CanvasSurface;
            }
            catch (Exception ex)
            {
                detail = $"ResolveHitZone exception: {ex.GetType().Name}: {ex.Message}";
                return CanvasHitZone.CanvasSurface;
            }
        }

        private static string DescribeHit(DependencyObject hit)
        {
            if (hit == null)
                return "null";
            var name = hit is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name)
                ? $"#{fe.Name}"
                : "";
            return $"{hit.GetType().Name}{name}";
        }

        /// <summary>
        /// Distinguishes the main window from a separate HWND (the floating toolbar, a
        /// popup, or another app). Use the overlay's guarded lookup so this also works
        /// when the classifier itself was called from WM_NCHITTEST.
        /// </summary>
        private TopWindowClass ClassifyTopWindow(Point windowPoint)
        {
            try
            {
                var screen = PointToScreen(windowPoint);
                var overlay = _winRTInkOverlay;
                var underlyingWindow = overlay?.FindUnderlyingWindow(
                    (int)Math.Round(screen.X), (int)Math.Round(screen.Y)) ?? IntPtr.Zero;
                if (underlyingWindow == IntPtr.Zero || underlyingWindow == _winRTInkMainHwnd)
                    return TopWindowClass.Main;
                if (underlyingWindow == overlay.OverlayHandle)
                    return TopWindowClass.Overlay;

                return TopWindowClass.Foreign;
            }
            catch
            {
                return TopWindowClass.Main;
            }
        }

        // ---- Pointer classification & chrome re-dispatch ----------------------------
        //
        // Pointer input that reaches the ink HWND bypasses the overlay WM_NCHITTEST
        // pass-through entirely (empirically confirmed: touch presses over the floating bar
        // produce no WM_NCHITTEST at all), so the authoritative chrome gate runs here, in
        // the CoreInkIndependentInputSource press handler. Every press is classified on the
        // UI thread via a short synchronous marshal; chrome hits are then replayed as
        // mouse messages to the window underneath the overlay.

        /// <summary>
        /// Ink input thread: classifies one pointer press. Marshals the WPF hit-zone
        /// resolution onto the UI thread (the ink thread must not touch WPF) with a short
        /// timeout; on failure the press is suppressed so no ghost ink lands on chrome.
        /// </summary>
        private Ink.WinRT.PointerGateResult ClassifyWinRTInkPointer(
            global::Windows.UI.Core.PointerEventArgs e)
        {
            try
            {
                var position = e.CurrentPoint.Position;
                if (!TryGetWinRTInkScreenPoint(position, out var screenX, out var screenY))
                {
                    LogHelper.WriteLogToFile(
                        "[WinRTInk] gate classify: overlay not on screen, suppressing press.",
                        LogHelper.LogType.Event);
                    return Ink.WinRT.PointerGateResult.BlockSilently;
                }

                var zone = CanvasHitZone.Outside;
                var classified = false;
                var dispatcher = _winRTInkOverlay?.UiDispatcher;
                if (dispatcher != null)
                {
                    try
                    {
                        dispatcher.Invoke(
                            new Action(() =>
                            {
                                try
                                {
                                    PushWinRTInkGateSnapshots();
                                    var windowPoint = PointFromScreen(new Point(screenX, screenY));
                                    zone = ResolveHitZone(windowPoint.X, windowPoint.Y, out _);
                                    classified = true;
                                }
                                catch (Exception ex)
                                {
                                    LogWinRTInkCallbackException("指针门控内解析命中区域分类", ex);
                                }
                            }),
                            DispatcherPriority.Send,
                            CancellationToken.None,
                            TimeSpan.FromMilliseconds(300));
                    }
                    catch (Exception ex)
                    {
                        LogWinRTInkCallbackException("指针门控向 UI 线程派发命中区域分类", ex);
                    }
                }

                LogHelper.WriteLogToFile(
                    $"[WinRTInk] gate classify raw=({position.X:0.#},{position.Y:0.#}) screen=({screenX:0},{screenY:0}) zone={zone} classified={classified}",
                    LogHelper.LogType.Event);

                if (!classified)
                    return Ink.WinRT.PointerGateResult.BlockSilently;
                if (zone == CanvasHitZone.CanvasSurface)
                    return Ink.WinRT.PointerGateResult.AllowInk;
                // UiChrome / SelectionOverlay / EraserOverlay / Outside (e.g. an open popup
                // palette): suppress inking and let the forwarder re-dispatch the press.
                return Ink.WinRT.PointerGateResult.BlockAndForward;
            }
            catch
            {
                return Ink.WinRT.PointerGateResult.BlockSilently;
            }
        }

        /// <summary>
        /// Maps an ink-presenter-space position (overlay client, physical px) to screen
        /// coordinates using the overlay's current window rect.
        /// </summary>
        private bool TryGetWinRTInkScreenPoint(
            global::Windows.Foundation.Point position,
            out double screenX,
            out double screenY)
        {
            screenX = 0;
            screenY = 0;
            var overlayHwnd = _winRTInkOverlay?.OverlayHandle ?? IntPtr.Zero;
            if (overlayHwnd == IntPtr.Zero)
                return false;
            if (!GetWindowRect(overlayHwnd, out var rect))
                return false;
            // Parked far off-screen: no live wet ink, so the press cannot be mapped.
            if (rect.Left <= -50000 || rect.Top <= -50000)
                return false;
            screenX = rect.Left + position.X;
            screenY = rect.Top + position.Y;
            return true;
        }

        private void ForwardWinRTInkChromePointerDown(global::Windows.UI.Core.PointerEventArgs e)
        {
            try
            {
                if (!TryGetWinRTInkScreenPoint(e.CurrentPoint.Position, out var screenX, out var screenY))
                    return;
                var target = _chromeInputForwarder?.ForwardDown(
                    screenX,
                    screenY,
                    _winRTInkMainHwnd,
                    _winRTInkOverlay) ?? IntPtr.Zero;
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] chrome forward down screen=({screenX:0},{screenY:0}) target=0x{target.ToString("X")}",
                    LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] chrome forward down failed: {ex.Message}",
                    LogHelper.LogType.Error);
            }
        }

        private void ForwardWinRTInkChromePointerMove(global::Windows.UI.Core.PointerEventArgs e)
        {
            try
            {
                if (!TryGetWinRTInkScreenPoint(e.CurrentPoint.Position, out var screenX, out var screenY))
                    return;
                _chromeInputForwarder?.ForwardMove(screenX, screenY);
            }
            catch (Exception ex)
            {
                LogWinRTInkCallbackException("转发界面区域指针移动到主窗口", ex);
            }
        }

        private void ForwardWinRTInkChromePointerUp(global::Windows.UI.Core.PointerEventArgs e)
        {
            try
            {
                if (!TryGetWinRTInkScreenPoint(e.CurrentPoint.Position, out var screenX, out var screenY))
                    return;
                _chromeInputForwarder?.ForwardUp(screenX, screenY);
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] chrome forward up screen=({screenX:0},{screenY:0})",
                    LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] chrome forward up failed: {ex.Message}",
                    LogHelper.LogType.Error);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeWin32Rect lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeWin32Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private bool IsUiChromeHit(DependencyObject hit)
        {
            if (hit == null)
                return false;

            if (IsUnderNamed(hit, "ViewboxFloatingBar")
                || IsUnderNamed(hit, "ViewboxBlackboardLeftSide")
                || IsUnderNamed(hit, "ViewboxBlackboardCenterSide")
                || IsUnderNamed(hit, "ViewboxBlackboardRightSide")
                || IsUnderNamed(hit, "BlackboardLeftSide")
                || IsUnderNamed(hit, "BlackboardCenterSide")
                || IsUnderNamed(hit, "BlackboardRightSide")
                || IsUnderNamed(hit, "BorderInkReplayToolBox")
                || IsUnderNamed(hit, "IdleMiniBar")
                || IsUnderNamed(hit, "FloatingbarUIForInkReplay")
                || IsUnderNamed(hit, "EdgeExpandHint")
                || IsUnderNamed(hit, "QuickDrawFloatingButton")
                || IsUnderNamed(hit, "PPTTimeCapsuleContainer")
                || IsUnderNamed(hit, "DynamicNotification")
                || IsUnderNamed(hit, "PPTEnhancedPreviewLoadingOverlay")
                || IsUnderNamed(hit, "PPTControlsGrid")
                || IsUnderNamed(hit, "GridPPTControlLeft")
                || IsUnderNamed(hit, "GridPPTControlRight")
                || IsUnderNamed(hit, "LeftBottomPanelForPPTNavigation")
                || IsUnderNamed(hit, "RightBottomPanelForPPTNavigation")
                || IsUnderNamed(hit, "LeftSidePanelForPPTNavigation")
                || IsUnderNamed(hit, "RightSidePanelForPPTNavigation")
                || IsUnderNamed(hit, "PPTQuickPanelContainer"))
            {
                return true;
            }

            var current = hit;
            while (current != null)
            {
                if (current is Button
                    || current is Thumb
                    || current is Slider
                    || current is ToggleButton
                    || current is ScrollBar)
                {
                    return true;
                }

                current = VisualTreeHelper.GetParent(current)
                          ?? (current as FrameworkElement)?.Parent;
            }

            return false;
        }

        private static bool IsUnderNamed(DependencyObject hit, string name)
        {
            var current = hit;
            while (current != null)
            {
                if (current is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
                    return true;
                current = VisualTreeHelper.GetParent(current)
                          ?? (current as FrameworkElement)?.Parent;
            }
            return false;
        }

        private static bool IsUnderElement(DependencyObject hit, FrameworkElement element)
        {
            var current = hit;
            while (current != null)
            {
                if (ReferenceEquals(current, element))
                    return true;
                current = VisualTreeHelper.GetParent(current)
                          ?? (current as FrameworkElement)?.Parent;
            }
            return false;
        }

        private (double X, double Y) GetWinRTDpiScales()
        {
            try
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    var m = source.CompositionTarget.TransformToDevice;
                    return (m.M11 > 0 ? m.M11 : 1.0, m.M22 > 0 ? m.M22 : 1.0);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 读取 WinRT 墨迹覆盖层 DPI 缩放失败，回退到 GetDpiScale(): {ex.Message}", LogHelper.LogType.Info);
            }

            var scale = GetDpiScale();
            return (scale > 0 ? scale : 1.0, scale > 0 ? scale : 1.0);
        }

        private void RefreshWinRTInkOverlayVisibility()
        {
            try
            {
                if (_winRTInkOverlay != null)
                {
                    var onScreen = _winRTInkStarted
                                   && IsVisible
                                   && WindowState != WindowState.Minimized;
                    _winRTInkOverlay.SetOnScreen(onScreen);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 刷新覆盖层窗口可见状态失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        internal void CancelActiveWinRTInk()
        {
            try { _winRTInkHost?.CancelActiveStrokes(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 取消在场笔迹失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>Ink-thread StrokeEnded for a live stroke. Queue only the pointer ID;</summary>
        private void OnWinRTInkStrokeEnded(uint pointerId)
        {
            _winRTInkEndedPointerIds.Enqueue(pointerId);
        }

        /// <summary>
        /// Ink-thread StrokeEnded canceled by the gate (frozen page / palm eraser / two-finger
        /// gesture / CancelActiveStrokes). The presenter drops the wet stroke; nothing to dry.
        /// </summary>
        private void OnWinRTInkStrokeCanceled()
        {
            // Nothing queued from the OS side for this stroke. If a BeginDry was already in
            // flight for a previous stroke the serialization queue still owns it.
        }

        /// <summary>
        /// UI thread: a BeginDry batch (one or more wet strokes that just went dry) is ready to
        /// be materialized as WPF strokes. Serialized: the OS presenter raises no new StrokeEnded
        /// until EndDry, so at most one batch is pending at a time here.
        /// </summary>
        private void OnWinRTInkDryAvailable(
            IReadOnlyList<IReadOnlyList<global::Windows.UI.Input.Inking.InkPoint>> pointBatches)
        {
            try
            {
            if (pointBatches == null)
            {
                // Defensive null batch — the presenter still requires a matching EndDry only
                // when BeginDry returned successfully, so a null batch is treated as failure.
                DisableWinRTInkAfterFailure(
                    new InvalidOperationException("WinRT InkSynchronizer returned a null dry batch."),
                    notify: true);
                return;
            }

            if (pointBatches.Count == 0)
            {
                // A successful BeginDry can return no strokes; it still needs exactly one EndDry.
                CompleteWinRTInkDry();
                return;
            }

            var config = _winRTInkConfig;
            if (config == null)
            {
                CompleteWinRTInkDry();
                DisableWinRTInkAfterFailure(
                    new InvalidOperationException("WinRT Ink configuration was unavailable while drying."),
                    notify: true);
                return;
            }

            var pauseMetadata = CaptureWinRTInkPauseMetadata(pointBatches.Count);
            var pendingDry = new Action(() =>
                MaterializeWinRTInkDry(pointBatches, config, pauseMetadata));
            _winRTInkPendingDry.Enqueue(pendingDry);
            DrainWinRTInkPendingDry();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] Dry batch enqueue failed: {ex}",
                    LogHelper.LogType.Error);
                CompleteWinRTInkDry();
                DisableWinRTInkAfterFailure(ex, notify: true);
            }
        }

        private void DrainWinRTInkPendingDry()
        {
            if (_winRTInkDryInProgress || _winRTInkPendingDry.Count == 0)
                return;

            var next = _winRTInkPendingDry.Dequeue();
            _winRTInkDryInProgress = true;
            try
            {
                next();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] Dry materialize failed: {ex}",
                    LogHelper.LogType.Error);
                try { CompleteWinRTInkDry(); }
                catch (Exception completeEx)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 墨迹转干失败后调用 CompleteWinRTInkDry 收尾失败: {completeEx.Message}", LogHelper.LogType.Info);
                }
                DisableWinRTInkAfterFailure(ex, notify: true);
            }
        }

        /// <summary>
        /// Materializes one dry batch on the UI thread: convert InkPoints to WPF Stroke, add it
        /// to the canvas (source of truth — TimeMachine/dirty hooks fire first), post-process,
        /// then atomically retire the wet stroke with the dry frame and drain the next batch.
        /// </summary>
        private void MaterializeWinRTInkDry(
            IReadOnlyList<IReadOnlyList<global::Windows.UI.Input.Inking.InkPoint>> pointBatches,
            WinRTInkConfig config,
            IReadOnlyList<WinRTInkPauseMetadata> pauseMetadata)
        {
            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("书写");
                CompleteWinRTInkDry();
                return;
            }

            var committedStrokes = new List<System.Windows.Ink.Stroke>();
            GpuDCompHandoffTransaction dcompHandoff = null;
            bool isLaserFadeHandoff = config.Style.IsLaser;
            bool needsWetRetirementSync = config.WetOverlayOpacity < 0.999f
                                          || isLaserFadeHandoff;
            try
            {
                var strokes = new List<System.Windows.Ink.Stroke>(pointBatches.Count);
                for (var i = 0; i < pointBatches.Count; i++)
                {
                    var pause = pauseMetadata != null && i < pauseMetadata.Count
                        ? pauseMetadata[i]
                        : default(WinRTInkPauseMetadata);
                    if (TrySplitBatchOnPauseStraighten(
                            pointBatches[i],
                            config,
                            pause,
                            out var straightened,
                            out var continuation))
                    {
                        strokes.Add(WinRTStrokeConverter.CreateStroke(
                            straightened,
                            config.Style,
                            config.DpiScaleX,
                            config.DpiScaleY,
                            config.CanvasOriginDip,
                            pauseStraightened: true));
                        if (continuation != null)
                        {
                            strokes.Add(WinRTStrokeConverter.CreateStroke(
                                continuation,
                                config.Style,
                                config.DpiScaleX,
                                config.DpiScaleY,
                                config.CanvasOriginDip));
                        }
                    }
                    else
                    {
                        strokes.Add(WinRTStrokeConverter.CreateStroke(
                            pointBatches[i],
                            config.Style,
                            config.DpiScaleX,
                            config.DpiScaleY,
                            config.CanvasOriginDip));
                    }
                }

                // Dry ink is the single source of truth: add first so StrokesChanged / TimeMachine
                // / dirty-page hooks fire before post-processing. Batch GPU updates so the final
                // dry frame can be committed together with wet-overlay retirement.
                _gpuInkHost?.BeginBatchUpdate();
                try
                {
                    foreach (var stroke in strokes)
                    {
                        var attrs = stroke.DrawingAttributes;
                        UInk.UInkConversion.SetLogicalPenKind(
                            stroke,
                            attrs != null && (attrs.IsHighlighter || attrs.StylusTip == StylusTip.Rectangle));
                        inkCanvas.Strokes.Add(stroke);
                        committedStrokes.Add(stroke);
                    }

                    foreach (var stroke in strokes)
                        ProcessCommittedStroke(stroke);

                    // In hosted native composition the WinRT wet overlay and D3D11 dry surface
                    // share one DComp device. Arm a one-shot transaction so the dry swap-chain
                    // bind and wet-opacity hide are committed atomically, with no overlap frame
                    // and no gap frame regardless of GPU/CPU speed.
                    if (needsWetRetirementSync
                        && !isLaserFadeHandoff
                        && _gpuInkHost?.UsingDirectComposition == true
                        && _winRTInkOverlay?.IsHostedInNativeWindow == true)
                    {
                        var overlay = _winRTInkOverlay;
                        dcompHandoff = _gpuInkHost.ArmDirectCompositionHandoff(
                            overlay.PrepareAtomicHandoffHideWithoutCommit,
                            overlay.RollbackAtomicHandoffHide,
                            overlay.MarkAtomicHandoffHiddenCommitted);
                    }
                }
                finally
                {
                    _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                }

                if (dcompHandoff != null && !dcompHandoff.IsCommitted)
                    _gpuInkHost?.CancelDirectCompositionHandoff(dcompHandoff);

                inkCanvas.InvalidateVisual();

                if (needsWetRetirementSync)
                {
                    if (dcompHandoff?.IsCommitted == true)
                    {
                        // The shared-DComp commit already swapped the dry surface in and hid the
                        // wet overlay in one transaction. EndDry can now retire the presenter's
                        // own wet strokes asynchronously, then restore opacity for the next stroke.
                        CompleteWinRTInkDry(restoreWetOverlay: true);
                        return;
                    }

                    if (!isLaserFadeHandoff
                        && _gpuInkHost?.UsingNativeHwndPresentation == true)
                    {
                        // Native HWND swap-chain dry frame was presented synchronously above;
                        // hide the separate wet overlay in the same UI turn and only then queue EndDry.
                        _winRTInkOverlay?.SetVisualOpacity(0f);
                        CompleteWinRTInkDry(restoreWetOverlay: true);
                        return;
                    }

                    // WPF D3DImage / WriteableBitmap fallback: the dry update lives in the WPF
                    // visual tree, so retire the wet overlay on the next actual composition frame.
                    // This is frame-based (not a millisecond delay), so slow devices stay aligned.
                    var retireWetOnRender = new Action(() =>
                    {
                        try
                        {
                            _gpuInkHost?.FlushPendingIfNotBatched();
                            _winRTInkOverlay?.SetVisualOpacity(0f);
                            CompleteWinRTInkDry(restoreWetOverlay: true);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile(
                                $"[WinRTInk] WPF fallback handoff failed: {ex}",
                                LogHelper.LogType.Error);
                            DisableWinRTInkAfterFailure(ex, notify: true);
                        }
                    });
                    if (_winRTInkFrameFence != null)
                    {
                        var highlighterDryId = ++_winRTInkDryId;
                        _winRTInkFrameFence.Arm(
                            highlighterDryId,
                            retireWetOnRender,
                            framesToWait: 1);
                    }
                    else
                    {
                        retireWetOnRender();
                    }
                    return;
                }

                var dryId = ++_winRTInkDryId;
                _winRTInkFrameFence?.Arm(dryId, () =>
                {
                    try
                    {
                        CompleteWinRTInkDry();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"[WinRTInk] Fence callback failed: {ex}",
                            LogHelper.LogType.Error);
                        DisableWinRTInkAfterFailure(ex, notify: true);
                    }
                });
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] Dry commit failed: {ex}",
                    LogHelper.LogType.Error);
                foreach (var stroke in committedStrokes)
                {
                    try
                    {
                        if (inkCanvas.Strokes.Contains(stroke))
                            inkCanvas.Strokes.Remove(stroke);
                    }
                    catch (Exception removeEx)
                    {
                        LogHelper.WriteLogToFile($"[WinRTInk] 墨迹转干提交失败后回滚移除已提交笔画失败: {removeEx.Message}", LogHelper.LogType.Info);
                    }
                }
                dcompHandoff?.Cancel();
                CompleteWinRTInkDry();
                DisableWinRTInkAfterFailure(ex, notify: true);
            }
        }

        /// <summary>
        /// Ends the current dry batch on the ink thread, then drains the next pending batch.
        /// Must be called exactly once per BeginDry.
        /// </summary>
        private void CompleteWinRTInkDry(bool restoreWetOverlay = false)
        {
            if (_winRTInkDryEndQueued)
                return;
            _winRTInkDryEndQueued = true;

            var host = _winRTInkHost;
            if (host != null)
            {
                try
                {
                    host.QueueEndDry(() =>
                    {
                        // EndDry's completion runs on the ink thread; all queue state and WPF
                        // operations must return to the UI dispatcher before draining the next batch.
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                FinishWinRTInkDryBatch(restoreWetOverlay);
                            }
                            catch (Exception ex)
                            {
                                LogHelper.WriteLogToFile(
                                    $"[WinRTInk] Dry drain failed: {ex}",
                                    LogHelper.LogType.Error);
                            }
                        }), DispatcherPriority.Background);
                    });
                }
                catch (Exception ex)
                {
                    _winRTInkDryEndQueued = false;
                    _winRTInkDryInProgress = false;
                    LogHelper.WriteLogToFile(
                        $"[WinRTInk] EndDry queue failed: {ex}",
                        LogHelper.LogType.Error);
                }
            }
            else
            {
                FinishWinRTInkDryBatch(restoreWetOverlay);
            }
        }

        private void FinishWinRTInkDryBatch(bool restoreWetOverlay)
        {
            _winRTInkDryEndQueued = false;
            _winRTInkDryInProgress = false;
            if (restoreWetOverlay)
            {
                try
                {
                    _winRTInkOverlay?.RestoreWetOverlayAfterHandoff(
                        _winRTInkConfig?.WetOverlayOpacity ?? 1f);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"[WinRTInk] Restore wet overlay after handoff failed: {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            }
            DrainWinRTInkPendingDry();
        }

        private void DisableWinRTInkAfterFailure(Exception ex, bool notify)
        {
            _winRTInkDisabled = true;
            var rootCause = ex?.GetBaseException();
            _winRTInkLastFailure = string.IsNullOrWhiteSpace(rootCause?.Message)
                ? "未知启动错误"
                : rootCause.Message;
            try
            {
                _winRTInkInputGate.CanvasInputEnabled = false;
                _winRTInkHost?.SetInputEnabled(false);
                _winRTInkOverlay?.SetOnScreen(false);
            }
            catch (Exception cleanupEx)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 失败后关闭输入门控/宿主输入/隐藏覆盖层失败: {cleanupEx.Message}", LogHelper.LogType.Info);
            }
            try { CancelActiveWinRTInk(); }
            catch (Exception cleanupEx)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 失败后取消在场笔迹失败: {cleanupEx.Message}", LogHelper.LogType.Info);
            }

            try
            {
                if (inkCanvas != null
                    && inkCanvas.EditingMode == InkCanvasEditingMode.None
                    && ResolveLogicalInkTool() == LogicalInkTool.Pen)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                }
            }
            catch (Exception cleanupEx)
            {
                LogHelper.WriteLogToFile($"[WinRTInk] 失败后恢复画布批注编辑模式失败: {cleanupEx.Message}", LogHelper.LogType.Info);
            }

            if (notify && !_winRTInkDeviceFailureNotified)
            {
                _winRTInkDeviceFailureNotified = true;
                try
                {
                    ShowNotification(Properties.CanvasStrings.Canvas_WetInkRendererFailed);
                }
                catch (Exception notifyEx)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 失败后弹出新墨迹渲染器故障通知失败: {notifyEx.Message}", LogHelper.LogType.Info);
                }
            }

            LogHelper.WriteLogToFile(
                $"[WinRTInk] Freehand disabled after pipeline failure: {ex}",
                LogHelper.LogType.Error);

            try
            {
                // 失败后有效路由会自动切回用户原本保存的 WPF/RawInput 方案。
                Dispatcher.BeginInvoke(
                    new Action(ApplyRawInputModeChange),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception syncEx)
            {
                LogHelper.WriteLogToFile(
                    $"[WinRTInk] 故障后恢复备用湿墨路由失败: {syncEx.Message}",
                    LogHelper.LogType.Warning);
            }
        }
    }
}
