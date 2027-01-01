using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TouchSuite.RawInput;

namespace Ink_Canvas
{
    /// <summary>
    /// RawInput 鼠标输入栈（画布部分）。
    ///
    /// <para>范围：只接管画布上的鼠标。工具栏、菜单、侧边栏、设置窗口仍由 WPF 原生处理。</para>
    ///
    /// <para>单鼠标：raw 只负责画布落笔，系统指针保持可见，WPF 在画布上的那一次按下会被拦掉，
    /// 避免 InkCanvas 与 raw 各画一笔。选择/橡皮/形状仍交给 WPF。</para>
    ///
    /// <para>多鼠标：至少两只鼠标在
    /// <see cref="RawMouseConcurrentSeconds"/> 内都活动过才进入。进入后隐藏并钉住系统指针，
    /// 每只鼠标按自己的 PointerId 独立落笔。鼠标移到工具栏/弹层上时把系统指针临时交还 WPF
    /// （对齐 TouchSuite.Ink 的 EnterSystemCursor / ExitSystemCursor）。</para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>鼠标笔画的 id 基址，避开触摸 StableId 与 WPF TouchDevice.Id。</summary>
        private const int RawMouseStrokeIdBase = 2_500_000;

        /// <summary>多鼠标判定窗口：两只鼠标都在这段时间内动过才算同时使用。</summary>
        private const double RawMouseConcurrentSeconds = 1.5;

        private readonly Dictionary<int, RawMouseState> _rawMice = new Dictionary<int, RawMouseState>();

        /// <summary>软件光标模式（= TouchSuite.Ink 的 _softwareCursors）。</summary>
        private bool _rawMultiMouseActive;
        private bool _rawMultiMouseLatched;
        private long _rawLastMouseModeTick;
        /// <summary>鼠标事件 Trace 节流计数：down/up 全记，move 每 20 条记一条。</summary>
        private long _rawMouseTraceCount;
        /// <summary>触摸屏提升鼠标副本的丢弃日志计数（只记前若干条）。</summary>
        private int _promotedMouseDropLogCount;
        /// <summary>本次鼠标按下是否落在画布上：只有这种按下才拦抬起，避免误伤按钮的 Click。</summary>
        private bool _rawWpfMouseDownOnCanvas;
        private bool _rawCursorPinned;
        private bool _rawCursorHidden;

        // ---- 多鼠标软件光标（Win8+ D3D11+DComp，Win7 Win32 分层精灵，最终回退 WPF RawCursorLayer） ----
        private IMultiMouseCursorOverlay _d3dMultiMouseCursorOverlay;
        private bool _d3dMultiMouseCursorInitFailed;
        private IntPtr _cachedFloatingToolbarHwnd;
        private Window _cachedFloatingToolbarWindowRef;
        private readonly Dictionary<int, FrameworkElement> _rawMouseCursors =
            new Dictionary<int, FrameworkElement>();
        private BitmapSource _rawMouseCursorBitmap;
        /// <summary>系统指针已临时交还给 WPF（= TouchSuite.Ink 的 _systemCursor）。</summary>
        private bool _rawSystemCursorHandedBack;
        private int? _rawHandBackPointerId;

        // 弹层开关做短时缓存：多鼠标软件光标模式对每条鼠标报文都要判定一次，
        // 连续扫描 PresentationSource 会拖慢光标跟随。
        private bool _rawPopupOpenCache;
        private long _rawPopupCacheTick;
        private const int RawPopupRefreshMs = 40;

        private sealed class RawMouseState
        {
            public bool StrokeActive;
            public long LastSeenTick;
            public int LastScreenX;
            public int LastScreenY;
        }

        // ================= 报文分发 =================

        private void HandleRawMouseEvent(RawMouseInput.Event ev, long ticks)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            // 展台笔工具已把 WPF InkCanvas 固定在 None 以避免 DynamicRenderer 与 raw 触摸争用；
            // 此时若关闭了 Raw 鼠标而直接返回，展台内鼠标将无任何落笔路径，因此展台笔模式仍走 raw。
            if (Settings?.Input?.UseRawInputMouse != true && !CanRawStackOwnBoothInk()) return;
            if (ev.Injected || ev.Promoted) return;
            if (_modeTransitionInputGuardActive)
            {
                DiscardRawMouseStroke(ev.PointerId);
                return;
            }

            if (_rawInputUsesHelper)
                RawMouseInput.ObserveExternalEvent(ev, ticks);

            // 触摸屏会把接触提升成一份「鼠标」并混进真实鼠标通路。它的特征是绝对坐标
            // （usFlags & MOUSE_MOVE_ABSOLUTE），而真鼠标只报相对坐标（flags=0）。
            // 它和真鼠标共用 pointer id 0，会造成：抬笔后 InkPresenter 被隐藏、多指只剩一根、
            // 真鼠标落不了笔。只在触摸期间（或刚结束 250ms 内）丢弃，UU 远程等不伴随本地
            // 触摸的合法绝对坐标鼠标不受影响。
            if ((ev.Flags & 0x01) != 0)
            {
                long nowTick = Environment.TickCount64;
                if (CountActiveCanvasRawContacts() > 0
                    || nowTick - _rawLastTouchTick < 250
                    || nowTick - _rawLastPenTick < 250
                    || IsRecentStylusHoverActivity(400))
                {
                    DiscardRawMouseStroke(ev.PointerId);
                    if (++_promotedMouseDropLogCount <= 30)
                    {
                        LogHelper.WriteLogToFile(
                            $"[Raw输入] 丢弃触摸/笔提升鼠标副本 id={ev.PointerId} flags=0x{ev.Flags:X} ({ev.X},{ev.Y})",
                            LogHelper.LogType.Trace);
                    }
                    return;
                }
            }

            _rawLastInputTick = Environment.TickCount64;
            bool isZeroMotionMousePacket = !ev.Down && !ev.Up && ev.RawX == 0 && ev.RawY == 0;
            if (!isZeroMotionMousePacket || !IsRecentStylusHoverActivity(400))
                MarkCanvasPointerSource(isMouse: true);

            bool canOwnInput = CanRawStackOwnMouseInput();
            long now = Environment.TickCount64;
            if ((_rawMultiMouseActive && !canOwnInput) || now - _rawLastMouseModeTick >= 100)
            {
                _rawLastMouseModeTick = now;
                UpdateRawMouseMode();
            }

            _rawMice.TryGetValue(ev.PointerId, out var state);

            // 单鼠标且当前工具完全不接管鼠标时，悬停报文没有业务价值。
            // 仍在进行的笔画必须放行收尾，避免切到穿透态后漏掉抬笔。
            if (!_rawMultiMouseActive && !canOwnInput && state?.StrokeActive != true)
                return;

            if ((Settings?.Input?.ShowInputDebug == true
                    || Settings?.Advanced?.IsRealtimeInkDebugLogEnabled == true)
                && (ev.Down || ev.Up || ++_rawMouseTraceCount % 20 == 0))
            {
                LogHelper.WriteLogToFile(
                    $"[Raw鼠标] id={ev.PointerId} {(ev.Down ? "down" : ev.Up ? "up" : "move")} ({ev.X},{ev.Y}) flags=0x{ev.Flags:X} raw=({ev.RawX},{ev.RawY})",
                    LogHelper.LogType.Trace);
            }

            if (state != null)
            {
                state.LastSeenTick = now;
                state.LastScreenX = ev.X;
                state.LastScreenY = ev.Y;
            }

            // 1. 已经在画布落笔：只做软件光标跟随 + 续笔/收笔，绝不让工具栏/弹层检查打断这一笔。
            if (state?.StrokeActive == true)
            {
                UpdateRawMouseCursor(ev.PointerId, ev.X, ev.Y);

                if (ev.Up || (!ev.LeftDown && !ev.Down))
                {
                    state.StrokeActive = false;
                    try { CommitManualTouchStroke(RawMouseStrokeIdBase + ev.PointerId); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    _rawMice.Remove(ev.PointerId);
                    EndTouchInkInputIfIdle();
                    RestoreRawEditingModeIfIdle();
                    UpdateCommittedInkRendering();
                    return;
                }

                if (ev.Move && TryScreenPixelToCanvas(ev.X, ev.Y, out Point activePoint))
                {
                    int strokeId = RawMouseStrokeIdBase + ev.PointerId;
                    if (!StrokeVisualList.TryGetValue(strokeId, out var strokeVisual)) return;
                    try
                    {
                        AppendRawSmoothedPoints(strokeVisual, strokeId, activePoint, 0.5f, ticks);
                        RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(ex);
                    }
                }
                return;
            }

            // 2. 与 TouchSuite.UpdateHoverCursor 对齐：每条鼠标报文都判一次是否该把系统指针
            // 交还 WPF（只查缓存的工具栏矩形和弹层缓存，不做命中和窗口遍历）。
            bool pointerDown = ev.Down || (ev.LeftDown && !ev.Up);
            UpdateRawHoverCursor(ev.PointerId, ev.X, ev.Y, pointerDown);

            // 3. 与 TouchSuite 的 SystemCursorActive 分支一致：交还期间 raw 不落笔/不移动，
            // 物理事件全部由 WPF 原生处理（工具栏、滑块、下拉都属于这种情况）。
            if (_rawSystemCursorHandedBack) return;

            // 4. 非笔工具（选择/橡皮/形状等）：多鼠标模式已经退出，后续交给 WPF 原生鼠标逻辑。
            if (!canOwnInput) return;

            // 5. 软件光标跟随（对齐 TouchSuite.MouseCursor：先更新光标，再路由按键）。
            UpdateRawMouseCursor(ev.PointerId, ev.X, ev.Y);

            if (ev.Down)
            {
                if (!TryScreenPixelToCanvas(ev.X, ev.Y, out Point point))
                    return;

                if (Settings?.Input?.ContinuousCanvasInput != true
                    && !CanBeginRawInputAtScreenPoint(ev.X, ev.Y, point, out _))
                {
                    return;
                }

                if (state == null)
                {
                    state = new RawMouseState();
                    _rawMice[ev.PointerId] = state;
                }
                state.LastSeenTick = now;
                state.LastScreenX = ev.X;
                state.LastScreenY = ev.Y;
                BeginRawMouseStroke(ev.PointerId, state, point, ticks);
            }
            else if (ev.Up)
            {
                _rawMice.Remove(ev.PointerId);
            }
        }

        /// <summary>
        /// 丢弃一条被判定为触摸提升副本的鼠标会话。不能走提交路径，否则会多出一笔幽灵墨迹；
        /// 同时把视觉、模型器、活动集合和渲染归属全部复位，避免 InkPresenter 一直被隐藏。
        /// </summary>
        private void DiscardRawMouseStroke(int pointerId)
        {
            if (!_rawMice.TryGetValue(pointerId, out var state)) return;
            state.StrokeActive = false;
            _rawMice.Remove(pointerId);

            int strokeId = RawMouseStrokeIdBase + pointerId;
            StrokeVisualList.TryGetValue(strokeId, out var visual);
            try { RealtimeInkFrameScheduler.Cancel(visual); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { RemoveVisualCanvas(strokeId); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            StrokeVisualList.Remove(strokeId);
            SyncDirectCompositionLiveStrokes();
            VisualCanvasList.Remove(strokeId);
            TouchDownPointsList.Remove(strokeId);
            CleanupRealtimeBrushTipState(strokeId);
            _rawModelers.Remove(strokeId);
            _rawWidthEstimators.Remove(strokeId);
            _rawEstimatorLastTimes.Remove(strokeId);
            CancelPauseStraightenTimer(strokeId);
            _activeTouchStrokeIds.Remove(strokeId);
            _activeRealtimeTouchStrokeIds.Remove(strokeId);
            RealtimeInkPerformanceMonitor.EndStroke(visual);
            EndTouchInkInputIfIdle();
            RestoreRawEditingModeIfIdle();
            UpdateCommittedInkRendering();
        }

        // ================= 模式切换 =================

        private void UpdateRawMouseMode()
        {
            bool enabled = IsRawInputStackEnabled
                && Settings?.Input?.UseRawInputMouse == true
                && Settings?.Input?.MultiMouseWriting == true;

            if (!enabled || !CanRawStackOwnMouseInput())
            {
                _rawMultiMouseLatched = false;
                SetRawMultiMouseActive(false);
                return;
            }

            int activeDevices = RawMouseInput.ConcurrentActiveCount(RawMouseConcurrentSeconds);
            if (activeDevices >= 2)
                _rawMultiMouseLatched = true;
            else if (_rawMultiMouseLatched && activeDevices == 0)
                // 判据窗口内一只鼠标都不动了：立刻退回单鼠标并恢复系统指针，
                // 不能因为曾经锁存过就一直钉着光标。
                _rawMultiMouseLatched = false;

            SetRawMultiMouseActive(_rawMultiMouseLatched);
        }

        private void SetRawMultiMouseActive(bool active)
        {
            if (active == _rawMultiMouseActive) return;
            _rawMultiMouseActive = active;
            if (active) ClearActivePenDrawingCursor(restoreSystemCursor: false);

            CancelAllRawMouseStrokes();
            RawMouseInput.ResetButtons();

            if (active)
            {
                RawMouseInput.UseSystemPointerPosition = false;
                _rawInputHelperClient?.SetUseSystemPointerPosition(false);
                RawMouseInput.ReseedPositionsFromSystem();
                _rawSystemCursorHandedBack = false;
                _rawHandBackPointerId = null;
                if (!EnsureD3D11MultiMouseCursorOverlay())
                    EnsureRawMouseCursorBitmap();
                PinRawMouseCursor();
                if (!_rawSystemCursorHandedBack)
                {
                    ShowRawMouseCursorLayer(true);
                    foreach (var (id, px, py) in RawMouseInput.SnapshotPositions())
                        UpdateRawMouseCursor(id, px, py);
                    FlushRawMouseCursorOverlay();
                }
            }
            else
            {
                RawMouseInput.UseSystemPointerPosition = true;
                _rawInputHelperClient?.SetUseSystemPointerPosition(true);
                _rawSystemCursorHandedBack = false;
                ClearRawMouseCursors();
                UnpinRawMouseCursor();
            }

            LogHelper.WriteLogToFile(
                $"[Raw输入] 鼠标模式={(active ? "多鼠标" : "单鼠标")}",
                LogHelper.LogType.Info);
        }

        // ================= 笔画 =================

        private void BeginRawMouseStroke(int pointerId, RawMouseState state, Point point, long ticks)
        {
            // 触摸期间冒出鼠标落笔：多半是触摸屏提升的鼠标副本（或第二个鼠标设备）混进了真实鼠标通路。
            // 这是「写完抬笔墨迹消失 / 多指只有一根」的重点怀疑对象，留下证据。
            if (CountActiveCanvasRawContacts() > 0)
            {
                LogHelper.WriteLogToFile(
                    $"[Raw输入] 触摸期间出现鼠标落笔（疑似提升副本/双鼠标干扰） pointer={pointerId} "
                    + $"触点={CountActiveCanvasRawContacts()} 位置=({point.X:F1},{point.Y:F1})",
                    LogHelper.LogType.Warning);
            }

            int strokeId = RawMouseStrokeIdBase + pointerId;
            try
            {
                if (!_rawSavedEditingModeValid)
                {
                    _rawSavedEditingMode = inkCanvas.EditingMode;
                    _rawSavedEditingModeValid = true;
                }

                _rawStackHasWriting = true;
                // 与 raw 触摸路径一致：自己采集点，必须关掉 InkCanvas 内建墨迹。
                inkCanvas.EditingMode = InkCanvasEditingMode.None;

                state.StrokeActive = true;
                _activeTouchStrokeIds.Add(strokeId);

                // 鼠标落笔同样立刻切换到自绘层显示历史墨迹。
                UpdateCommittedInkRendering();

                var strokeVisual = GetStrokeVisual(strokeId);
                RealtimeInkPerformanceMonitor.BeginStroke(
                    strokeVisual, RealtimeInkInputKind.Mouse);

                var da = inkCanvas.DefaultDrawingAttributes;
                bool isHighlighter = da.IsHighlighter || da.StylusTip == System.Windows.Ink.StylusTip.Rectangle || penType == 1;
                var widthMode = InkeysStrokeWidthEstimator.ResolveMode(
                    Settings, StrokeInputSourceKind.Mouse, 0.5f, isHighlighter);
                double startTime = RawTicksToSeconds(ticks);
                var widthEstimator = new InkeysStrokeWidthEstimator();
                float startPressure = widthEstimator.Begin(
                    point, (float)Math.Max(0.35, da.Width), startTime, widthMode, 0.5f);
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
            }
            catch (Exception ex)
            {
                state.StrokeActive = false;
                LogHelper.WriteLogToFile($"[Raw输入] 鼠标落笔失败：{ex}", LogHelper.LogType.Error);
            }
        }

        private void CancelAllRawMouseStrokes()
        {
            if (_rawMice.Count == 0) return;

            foreach (var pair in _rawMice)
            {
                if (!pair.Value.StrokeActive) continue;
                pair.Value.StrokeActive = false;
                int strokeId = RawMouseStrokeIdBase + pair.Key;
                try { CancelPalmTouchPreview(strokeId); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _rawModelers.Remove(strokeId);
            _rawWidthEstimators.Remove(strokeId);
            _rawEstimatorLastTimes.Remove(strokeId);
                _activeTouchStrokeIds.Remove(strokeId);
            }
        }

        /// <summary>设备静默/掉线时收尾，避免鼠标笔画永久挂起。</summary>
        private void FlushStaleRawMouseContacts()
        {
            if (_rawMice.Count == 0) return;

            long now = Environment.TickCount64;
            List<int> stale = null;
            foreach (var pair in _rawMice)
            {
                if (now - pair.Value.LastSeenTick <= RawContactTimeoutMs) continue;
                (stale ??= new List<int>()).Add(pair.Key);
            }

            if (stale == null) return;
            foreach (int id in stale)
            {
                if (_rawMice.TryGetValue(id, out var state) && state.StrokeActive)
                {
                    state.StrokeActive = false;
                    try { CommitManualTouchStroke(RawMouseStrokeIdBase + id); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                _rawMice.Remove(id);
            }
            RestoreRawEditingModeIfIdle();
        }

        // ================= 坐标换算 =================

        private bool TryScreenPixelToCanvas(int screenX, int screenY, out Point canvasPoint)
        {
            canvasPoint = default;
            if (_rawMainWindowHandle == IntPtr.Zero || inkCanvas == null) return false;

            try
            {
                var client = new RawPOINT { X = screenX, Y = screenY };
                if (!RawScreenToClient(_rawMainWindowHandle, ref client)) return false;

                GetRawDpiScale(out double scaleX, out double scaleY);
                var windowPoint = new Point(client.X / scaleX, client.Y / scaleY);

                var transform = this.TransformToDescendant(inkCanvas);
                if (transform == null) return false;
                canvasPoint = transform.Transform(windowPoint);
                return !double.IsNaN(canvasPoint.X) && !double.IsNaN(canvasPoint.Y)
                    && !double.IsInfinity(canvasPoint.X) && !double.IsInfinity(canvasPoint.Y);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return false;
            }
        }

        // ================= WPF 鼠标短路（单鼠标） =================

        /// <summary>
        /// 单鼠标由 raw 落笔时，拦下画布上的 WPF 鼠标按下。
        /// 只拦画布且只在笔工具下生效，工具栏/侧边栏/选择橡皮形状完全不受影响。
        /// </summary>
        private void MainWindow_RawInputMouseRouterDown(object sender, MouseButtonEventArgs e)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (Settings?.Input?.UseRawInputMouse != true) return;
            // 系统指针已交还给 WPF：这一下是真点击（工具栏/菜单），必须放行。
            if (_rawSystemCursorHandedBack) return;
            if (e.ChangedButton != MouseButton.Left) return;
            if (!CanRawStackOwnMouseInput()) return;
            // 菜单/Popup 内容会沿逻辑树冒泡到主窗口，必须按来源排除，否则菜单点不动。
            if (!IsRawCanvasEventSource(e.OriginalSource)) return;

            try
            {
                if (!IsRawCanvasHitPoint(e.GetPosition(this))) return;
                _rawWpfMouseDownOnCanvas = true;
                e.Handled = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void MainWindow_RawInputMouseRouterMove(object sender, MouseEventArgs e)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (Settings?.Input?.UseRawInputMouse != true) return;
            NotifyRawChromeMouseIdleOrMoved();
        }

        private void MainWindow_RawInputMouseRouterUp(object sender, MouseButtonEventArgs e)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (Settings?.Input?.UseRawInputMouse != true) return;
            if (e.ChangedButton != MouseButton.Left) return;

            NotifyRawChromeMouseIdleOrMoved();

            // 只在"按下发生在画布上"的会话里拦抬起：
            // 按下在按钮/菜单、抬起时滑到画布的情况必须放行，否则按钮永远收不到 Click。
            if (!_rawWpfMouseDownOnCanvas) return;
            _rawWpfMouseDownOnCanvas = false;

            e.Handled = true;
        }

        // ================= 多鼠标软件光标 =================

        private bool EnsureD3D11MultiMouseCursorOverlay()
        {
            if (_d3dMultiMouseCursorOverlay?.IsActive == true)
                return true;

            if (_d3dMultiMouseCursorOverlay != null)
            {
                try { _d3dMultiMouseCursorOverlay.Dispose(); } catch { }
                _d3dMultiMouseCursorOverlay = null;
            }

            if (_d3dMultiMouseCursorInitFailed)
                return false;

            _d3dMultiMouseCursorOverlay = MultiMouseCursorOverlayFactory.TryCreate(CursorImage.Arrow);
            if (_d3dMultiMouseCursorOverlay?.IsActive == true)
            {
                if (RawCursorLayer != null)
                    RawCursorLayer.Visibility = Visibility.Collapsed;
                LogHelper.WriteLogToFile(
                    $"[Raw输入] 多鼠标光标已启用 {_d3dMultiMouseCursorOverlay.BackendName} 渲染",
                    LogHelper.LogType.Info);
                return true;
            }

            _d3dMultiMouseCursorOverlay?.Dispose();
            _d3dMultiMouseCursorOverlay = null;
            _d3dMultiMouseCursorInitFailed = true;
            LogHelper.WriteLogToFile(
                "[Raw输入] D3D11 多鼠标光标不可用，回退 WPF RawCursorLayer",
                LogHelper.LogType.Warning);
            return false;
        }

        private void FlushRawMouseCursorOverlay()
            => _d3dMultiMouseCursorOverlay?.Flush();

        /// <summary>把系统箭头位图转成 WPF 位图（只转一次，之后复用）。</summary>
        private void EnsureRawMouseCursorBitmap()
        {
            if (_rawMouseCursorBitmap != null) return;

            CursorImage icon = CursorImage.Arrow;
            if (icon.Pixels == null || icon.Pixels.Length == 0
                || icon.PixelWidth <= 0 || icon.PixelHeight <= 0)
                return;

            var bitmap = BitmapSource.Create(icon.PixelWidth, icon.PixelHeight, 96, 96,
                PixelFormats.Bgra32, null, icon.Pixels, icon.PixelWidth * 4);
            if (bitmap.CanFreeze) bitmap.Freeze();
            _rawMouseCursorBitmap = bitmap;
        }

        private FrameworkElement CreateRawMouseCursorVisual()
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            CursorImage icon = CursorImage.Arrow;
            if (_rawMouseCursorBitmap != null)
            {
                var image = new Image
                {
                    Source = _rawMouseCursorBitmap,
                    Width = icon.PixelWidth / scale,
                    Height = icon.PixelHeight / scale,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                };
                // 尺寸已经按 DPI 换算成物理像素，缩放是 1:1，用低质量模式省掉合成开销。
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
                return image;
            }

            // 取不到位图时的兜底箭头
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L0,18 L4.5,13.5 L7.5,20 L10,19 L7,12.5 L13,12.5 Z"),
                Fill = Brushes.White,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                IsHitTestVisible = false,
            };
        }

        /// <summary>
        /// 软件光标：每只物理鼠标一个系统箭头，位置按热点和 DPI 对齐。
        /// <para>用 RenderTransform 平移而不是 Canvas.Left/Top：后者每次移动都会让整层重新布局，
        /// 4K@250% 下会把 UI 线程拖慢到光标明显滞后。RenderTransform 只走合成。</para>
        /// </summary>
        private void UpdateRawMouseCursor(int pointerId, int screenX, int screenY)
        {
            // 交还系统指针期间整层软件光标都不显示（对齐 TouchSuite：CursorLayer.Collapsed）。
            if (_rawSystemCursorHandedBack) return;

            if (_d3dMultiMouseCursorOverlay?.IsActive == true)
            {
                _d3dMultiMouseCursorOverlay.SetCursorPosition(pointerId, screenX, screenY);
                return;
            }

            if (RawCursorLayer == null) return;

            if (!_rawMouseCursors.TryGetValue(pointerId, out var cursor))
            {
                cursor = CreateRawMouseCursorVisual();
                _rawMouseCursors[pointerId] = cursor;
                RawCursorLayer.Children.Add(cursor);
            }

            if (cursor.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                cursor.RenderTransform = transform;
            }

            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            CursorImage icon = CursorImage.Arrow;
            Point local = RawCursorLayer.PointFromScreen(new Point(screenX, screenY));
            transform.X = local.X - icon.HotspotX / scale;
            transform.Y = local.Y - icon.HotspotY / scale;
        }

        private void ShowRawMouseCursorLayer(bool visible)
        {
            if (_d3dMultiMouseCursorOverlay?.IsActive == true)
            {
                _d3dMultiMouseCursorOverlay.SetVisible(visible);
                if (RawCursorLayer != null)
                    RawCursorLayer.Visibility = Visibility.Collapsed;
                return;
            }

            if (RawCursorLayer == null) return;
            RawCursorLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>收掉所有软件光标（切回系统指针时用）。</summary>
        private void ClearRawMouseCursors()
        {
            _d3dMultiMouseCursorOverlay?.ClearCursors();
            if (RawCursorLayer != null)
            {
                foreach (var cursor in _rawMouseCursors.Values)
                    RawCursorLayer.Children.Remove(cursor);
            }
            _rawMouseCursors.Clear();
            ShowRawMouseCursorLayer(false);
        }

        /// <summary>
        /// 这条鼠标位置是否需要系统指针（对齐 TouchSuite.OverChrome）：
        /// 弹层/菜单打开，或系统实际命中的顶层窗口就是浮动工具栏。
        /// </summary>
        private bool IsRawScreenOverInteractiveChrome(int screenX, int screenY)
        {
            if (RawChromePopupOpen()) return true;
            return IsRawScreenOverFloatingToolbarWindow(screenX, screenY);
        }

        /// <summary>
        /// 按系统实际命中的顶层窗口判断是否落在工具栏已上屏的像素上。
        /// <para>不能用工具栏矩形缓存：移动/折叠/动画期间缓存会过期，出现“看得见却按画布处理、
        /// 已经移走却还按工具栏处理”的脏区错位。分层窗口 alpha=0 处 WindowFromPoint 不返回
        /// 工具栏窗口，和系统真实的点击路由是同一份真值（与 Inkeys 的判定方式一致）。</para>
        /// </summary>
        private bool IsRawScreenOverFloatingToolbarWindow(int screenX, int screenY)
        {
            var window = _floatingToolbarWindow;
            if (window == null || !window.IsVisible) return false;

            if (!ReferenceEquals(window, _cachedFloatingToolbarWindowRef)
                || _cachedFloatingToolbarHwnd == IntPtr.Zero)
            {
                _cachedFloatingToolbarWindowRef = window;
                _cachedFloatingToolbarHwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            }

            IntPtr toolbarHandle = _cachedFloatingToolbarHwnd;
            if (toolbarHandle == IntPtr.Zero) return false;

            IntPtr hit = RawWindowFromPoint(new RawPOINT { X = screenX, Y = screenY });
            if (hit == IntPtr.Zero
                || _d3dMultiMouseCursorOverlay?.ContainsOverlayHandle(hit) == true)
                return false;

            IntPtr top = RawGetAncestor(hit, GA_ROOT);
            return top == toolbarHandle;
        }

        private bool RawChromePopupOpen()
        {
            long now = Environment.TickCount64;
            if (now - _rawPopupCacheTick < RawPopupRefreshMs)
                return _rawPopupOpenCache;

            _rawPopupCacheTick = now;
            bool open = false;
            try
            {
                foreach (PresentationSource source in PresentationSource.CurrentSources)
                {
                    if (source?.RootVisual is FrameworkElement root
                        && root.IsVisible
                        && root.GetType().Name.Contains("PopupRoot", StringComparison.Ordinal))
                    {
                        open = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            _rawPopupOpenCache = open;
            return open;
        }

        /// <summary>
        /// 多鼠标软件光标模式下，按当前指针位置决定系统指针的归属（对齐 TouchSuite.UpdateHoverCursor）：
        /// 进入工具栏/菜单/弹层 → 交还系统指针；离开 → 收回并恢复软件光标。
        /// </summary>
        private void UpdateRawHoverCursor(int pointerId, int screenX, int screenY,
            bool pointerDown)
        {
            if (!_rawMultiMouseActive) return;

            if (IsRawScreenOverInteractiveChrome(screenX, screenY))
            {
                if (!_rawSystemCursorHandedBack)
                    EnterRawSystemCursor(pointerId, screenX, screenY,
                        injectLeftDown: pointerDown);
                return;
            }

            if (_rawSystemCursorHandedBack
                && _rawHandBackPointerId == pointerId)
                ExitRawSystemCursorIfIdle();
        }

        /// <summary>
        /// 把系统光标临时还给 WPF（对齐 TouchSuite.EnterSystemCursor）：松开裁剪、移到事件位置、
        /// 显示系统指针、收起软件光标层。物理按下已被 raw 消费时补一次真实左键按下。
        /// </summary>
        private void EnterRawSystemCursor(int pointerId, int x, int y,
            bool injectLeftDown)
        {
            // 已经是"交还"状态就只把指针重新露出来（防止上一次异常收尾后卡在隐藏状态）。
            if (_rawSystemCursorHandedBack)
            {
                ShowRawMouseCursor();
                return;
            }

            _rawSystemCursorHandedBack = true;
            _rawHandBackPointerId = pointerId;
            _rawWpfMouseDownOnCanvas = false;
            ReleaseRawClip();
            ShowRawMouseCursor();
            RawSetCursorPos(x, y);
            try { Cursor = Cursors.Arrow; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            ShowRawMouseCursorLayer(false);

            LogHelper.WriteLogToFile(
                $"[Raw输入] 交还系统光标 ({x},{y}) inject={injectLeftDown}",
                LogHelper.LogType.Trace);

            if (injectLeftDown)
                RawMouseEvent(RawMouseEventLeftDown, 0, 0, 0, new UIntPtr(RawMouseInput.InjectedMarker));
        }

        /// <summary>收回系统光标：重新钉住并隐藏，恢复软件光标（对齐 TouchSuite.ExitSystemCursor）。</summary>
        private void ExitRawSystemCursor()
        {
            if (!_rawSystemCursorHandedBack) return;
            _rawSystemCursorHandedBack = false;
            _rawHandBackPointerId = null;

            LogHelper.WriteLogToFile("[Raw输入] 收回系统光标", LogHelper.LogType.Trace);

            if (_rawMultiMouseActive)
                PinRawMouseCursor();
            else
                UnpinRawMouseCursor();

            if (!EnsureD3D11MultiMouseCursorOverlay())
                EnsureRawMouseCursorBitmap();
            ShowRawMouseCursorLayer(true);

            // 软件光标之前停在交还前的位置；用设备当前真实位置立刻摆回去，下一次移动才不会闪一下。
            foreach (var (id, px, py) in RawMouseInput.SnapshotPositions())
                UpdateRawMouseCursor(id, px, py);
            FlushRawMouseCursorOverlay();
        }

        /// <summary>
        /// 抬手后/指针回到画布时判断这一轮交互是不是结束了：指针已离开工具栏、没有弹层挂着、
        /// 物理键也松开了，才收回系统光标。位置按真实系统指针判断，避免还在工具栏上时反复切换。
        /// </summary>
        private void ExitRawSystemCursorIfIdle()
        {
            if (!_rawSystemCursorHandedBack) return;
            if (RawChromePopupOpen()) return;
            if (RawMouseInput.IsLeftButtonDown) return;

            if (RawGetCursorPos(out var sysPt)
                && IsRawScreenOverInteractiveChrome(sysPt.X, sysPt.Y))
                return;

            ExitRawSystemCursor();
        }

        internal void NotifyRawChromeMouseIdleOrMoved()
        {
            if (!_rawMultiMouseActive || !_rawSystemCursorHandedBack) return;
            ExitRawSystemCursorIfIdle();
        }

        // ================= 系统指针钉住 =================

        private void PinRawMouseCursor()
        {
            // 交还系统指针期间不能再把指针藏起来（对齐 TouchSuite.PinSystemCursor）。
            if (_rawSystemCursorHandedBack) return;
            if (!_rawMultiMouseActive)
            {
                // 单鼠标/关闭多鼠标支持：系统指针就是唯一指针，始终可见，不裁剪也不画软件光标。
                UnpinRawMouseCursor();
                return;
            }

            // 每次钉住都顺手确认一次全局隐藏，防止别的地方把指针又露出来。
            HideRawMouseCursor();
            if (_rawCursorPinned) return;

            int cx = RawGetSystemMetrics(0) / 2;
            int cy = RawGetSystemMetrics(1) / 2;
            RawSetCursorPos(cx, cy);
            var rect = new RawRECT { Left = cx, Top = cy, Right = cx + 1, Bottom = cy + 1 };
            _rawCursorPinned = RawClipCursor(ref rect);

            try { Cursor = Cursors.None; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void UnpinRawMouseCursor()
        {
            if (_rawCursorPinned)
            {
                // 解除裁剪必须传 NULL。传一个 {0,0,0,0} 的 RECT 等于把光标锁死在左上角。
                RawClipCursorRelease(IntPtr.Zero);
                _rawCursorPinned = false;
            }

            ShowRawMouseCursor();
            try { Cursor = Cursors.Arrow; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            ShowRawMouseCursorLayer(false);
        }

        private void HideRawMouseCursor()
        {
            if (_rawCursorHidden) return;
            _rawCursorHidden = true;
            // 显示计数是全局有符号计数，可能被别处改过；一直减到 <= -1 才算真隐藏。
            for (int i = 0; i < 10 && RawShowCursor(false) >= 0; i++)
            {
            }
        }

        private void ShowRawMouseCursor()
        {
            if (!_rawCursorHidden) return;
            _rawCursorHidden = false;
            // 反过来一直加回 >= 0；否则交还系统光标时指针仍是隐形的。
            for (int i = 0; i < 10 && RawShowCursor(true) < 0; i++)
            {
            }
        }

        private void ReleaseRawClip()
        {
            if (!_rawCursorPinned) return;
            RawClipCursorRelease(IntPtr.Zero);
            _rawCursorPinned = false;
        }

        private void ShutdownRawMouse()
        {
            try { CancelAllRawMouseStrokes(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _rawMice.Clear();
            _rawMultiMouseLatched = false;
            _rawWpfMouseDownOnCanvas = false;
            _rawSystemCursorHandedBack = false;
            _rawPopupCacheTick = 0;
            SetRawMultiMouseActive(false);
            if (_d3dMultiMouseCursorOverlay != null)
            {
                try { _d3dMultiMouseCursorOverlay.Dispose(); } catch { }
                _d3dMultiMouseCursorOverlay = null;
            }
            _d3dMultiMouseCursorInitFailed = false;
            _cachedFloatingToolbarWindowRef = null;
            _cachedFloatingToolbarHwnd = IntPtr.Zero;
            // 兜底：即使状态标志已经归零，也确保系统指针恢复可见、裁剪解除。
            UnpinRawMouseCursor();
        }

        // ================= Win32 =================

        [StructLayout(LayoutKind.Sequential)]
        private struct RawRECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const uint RawMouseEventLeftDown = 0x0002;

        [DllImport("user32.dll", EntryPoint = "ClipCursor")]
        private static extern bool RawClipCursor(ref RawRECT rect);

        /// <summary>ClipCursor(NULL) = 解除裁剪；不能用零矩形，那会把光标锁到左上角。</summary>
        [DllImport("user32.dll", EntryPoint = "ClipCursor")]
        private static extern bool RawClipCursorRelease(IntPtr rect);

        [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
        private static extern bool RawSetCursorPos(int x, int y);

        [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
        private static extern bool RawGetCursorPos(out RawPOINT point);

        [DllImport("user32.dll", EntryPoint = "ShowCursor")]
        private static extern int RawShowCursor(bool show);

        [DllImport("user32.dll", EntryPoint = "mouse_event")]
        private static extern void RawMouseEvent(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
    }
}
