using Ink_Canvas.Helpers;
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
    /// 每只鼠标按自己的 PointerId 独立落笔。退出书写状态或设置关闭后自动恢复系统指针。</para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>鼠标笔画的 id 基址，避开触摸 StableId 与 WPF TouchDevice.Id。</summary>
        private const int RawMouseStrokeIdBase = 2_500_000;

        /// <summary>多鼠标判定窗口：两只鼠标都在这段时间内动过才算同时使用。</summary>
        private const double RawMouseConcurrentSeconds = 1.5;

        private readonly Dictionary<int, RawMouseState> _rawMice = new Dictionary<int, RawMouseState>();

        private bool _rawMultiMouseActive;
        private bool _rawMultiMouseLatched;
        private long _rawLastMouseModeTick;
        /// <summary>鼠标事件 Trace 节流计数：down/up 全记，move 每 20 条记一条。</summary>
        private long _rawMouseTraceCount;
        /// <summary>本次鼠标按下是否落在画布上：只有这种按下才拦抬起，避免误伤按钮的 Click。</summary>
        private bool _rawWpfMouseDownOnCanvas;
        private bool _rawCursorPinned;
        private bool _rawCursorHidden;
        private Cursor _rawSavedWindowCursor;
        private bool _rawSavedWindowCursorValid;

        // ---- 多鼠标软件光标（照 TouchSuite.Ink：系统指针钉死 + 应用层每只鼠标一个箭头） ----
        private readonly Dictionary<int, FrameworkElement> _rawMouseCursors =
            new Dictionary<int, FrameworkElement>();
        private BitmapSource _rawMouseCursorBitmap;
        /// <summary>系统指针已临时交还给 WPF（鼠标移出画布到工具栏/菜单时），对应哪个物理鼠标。</summary>
        private bool _rawSystemCursorHandedBack;
        private int? _rawHandBackPointerId;
        private readonly Dictionary<int, (int OffsetX, int OffsetY, int LastRawX, int LastRawY)> _rawMouseOffsets =
            new Dictionary<int, (int OffsetX, int OffsetY, int LastRawX, int LastRawY)>();

        private sealed class RawMouseState
        {
            public bool StrokeActive;
            /// <summary>按下时落在工具栏/弹层/遮挡窗内，整笔抑制到抬笔，防止滑入画布时补落墨。</summary>
            public bool SuppressedByUi;
            public long LastSeenTick;
            public int LastScreenX;
            public int LastScreenY;
        }

        // ================= 报文分发 =================

        private void HandleRawMouseEvent(RawMouseInput.Event ev, long ticks)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (Settings?.Input?.UseRawInputMouse != true) return;
            if (ev.Injected || ev.Promoted) return;

            _rawMouseTraceCount++;
            if (ev.Down || ev.Up || _rawMouseTraceCount % 20 == 0)
                LogHelper.WriteLogToFile(
                    $"[Raw鼠标] id={ev.PointerId} {(ev.Down ? "down" : ev.Up ? "up" : "move")} ({ev.X},{ev.Y}) flags=0x{ev.Flags:X} raw=({ev.RawX},{ev.RawY})",
                    LogHelper.LogType.Trace);

            bool canOwnInput = CanRawStackOwnInput();
            long now = Environment.TickCount64;
            if ((_rawMultiMouseActive && !canOwnInput) || now - _rawLastMouseModeTick >= 100)
            {
                _rawLastMouseModeTick = now;
                UpdateRawMouseMode();
            }

            RawMouseState state = _rawMice.TryGetValue(ev.PointerId, out var existing)
                ? existing
                : null;

            var (effX, effY) = ResolveEffectiveRawMousePos(ev.PointerId, ev.X, ev.Y);
            if (state != null)
            {
                state.LastSeenTick = now;
                state.LastScreenX = effX;
                state.LastScreenY = effY;
            }

            // 非笔工具（选择/橡皮/形状等）：多鼠标模式已经在上面的 UpdateRawMouseMode 里退出，
            // 系统指针恢复可见，后续全部交给 WPF 原生鼠标逻辑。
            if (!canOwnInput) return;

            // 1. 已经在画布落笔：无论移到工具栏上方、弹层上方还是窗外，全程只做纯坐标转换并持续书写，
            // 绝不再拿工具栏/遮挡检查打断 Move/Up。
            if (state?.StrokeActive == true)
            {
                if (_rawMultiMouseActive && (!_rawSystemCursorHandedBack || ev.PointerId != _rawHandBackPointerId))
                    UpdateRawMouseCursor(ev.PointerId, effX, effY);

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

                if (ev.Move && TryScreenPixelToCanvas(effX, effY, out Point activePoint))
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

            // 2. 在工具栏/UI 上按下的笔次：整笔抑制到抬笔。
            if (state?.SuppressedByUi == true)
            {
                if (_rawMultiMouseActive && _rawSystemCursorHandedBack && ev.PointerId == _rawHandBackPointerId)
                    SyncHandBackMouseOffsetFromSystemCursor(ev.PointerId, ev.X, ev.Y);

                if (ev.Up || (!ev.LeftDown && !ev.Down))
                {
                    state.SuppressedByUi = false;
                    _rawMice.Remove(ev.PointerId);
                    TryReclaimHandBackCursorIfIdle(ev.PointerId);
                }
                return;
            }

            // 3. 多鼠标：工具栏/弹层/非画布 UI 交互时交还系统指针（照 TouchSuite.Ink），
            // 由拥有交还权的指针在彻底回到画布且无弹层、无按键时才收回，绝不被画布上另一只鼠标抢走。
            if (_rawMultiMouseActive)
            {
                bool overChrome = IsRawScreenOverInteractiveChrome(effX, effY);
                bool hasOpenPopup = HasOpenRawChromePopup();
                if (overChrome || hasOpenPopup)
                {
                    bool pointerDown = ev.Down || (ev.LeftDown && !ev.Up);
                    if (pointerDown)
                    {
                        if (state == null)
                        {
                            state = new RawMouseState();
                            _rawMice[ev.PointerId] = state;
                        }
                        state.LastSeenTick = now;
                        state.LastScreenX = effX;
                        state.LastScreenY = effY;
                        state.SuppressedByUi = true;
                        HandBackRawMouseCursor(effX, effY, ev.PointerId, injectLeftDown: true);
                        return;
                    }

                    if (!_rawSystemCursorHandedBack)
                    {
                        HandBackRawMouseCursor(effX, effY, ev.PointerId, injectLeftDown: false);
                    }
                    else if (ev.PointerId == _rawHandBackPointerId)
                    {
                        SyncHandBackMouseOffsetFromSystemCursor(ev.PointerId, ev.X, ev.Y);
                    }
                    return;
                }

                if (_rawSystemCursorHandedBack)
                {
                    if (ev.PointerId == _rawHandBackPointerId)
                    {
                        if (!TryReclaimHandBackCursorIfIdle(ev.PointerId))
                            return;
                        (effX, effY) = ResolveEffectiveRawMousePos(ev.PointerId, ev.X, ev.Y);
                    }
                }

                UpdateRawMouseCursor(ev.PointerId, effX, effY);
            }

            if (!TryScreenPixelToCanvas(effX, effY, out Point point))
                return;

            if (ev.Down)
            {
                if (state == null)
                {
                    state = new RawMouseState();
                    _rawMice[ev.PointerId] = state;
                }
                state.LastSeenTick = now;
                state.LastScreenX = effX;
                state.LastScreenY = effY;

                if (Settings?.Input?.ContinuousCanvasInput != true
                    && !CanBeginRawInputAtScreenPoint(effX, effY, point, out _))
                {
                    state.SuppressedByUi = true;
                    if (_rawMultiMouseActive)
                        HandBackRawMouseCursor(effX, effY, ev.PointerId, injectLeftDown: true);
                    return;
                }

                BeginRawMouseStroke(ev.PointerId, state, point, ticks);
            }
            else if (ev.Up)
            {
                _rawMice.Remove(ev.PointerId);
            }
        }

        // ================= 模式切换 =================

        private void UpdateRawMouseMode()
        {
            bool enabled = IsRawInputStackEnabled
                && Settings?.Input?.UseRawInputMouse == true
                && Settings?.Input?.MultiMouseWriting == true;

            if (!enabled || !CanRawStackOwnInput())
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

            CancelAllRawMouseStrokes();
            RawMouseInput.ResetButtons();

            if (active)
            {
                RawMouseInput.UseSystemPointerPosition = false;
                RawMouseInput.ReseedPositionsFromSystem();
                _rawSystemCursorHandedBack = false;
                _rawHandBackPointerId = null;
                _rawMouseOffsets.Clear();
                PinRawMouseCursor();
                EnsureRawMouseCursorBitmap();
                ShowRawMouseCursorLayer(true);
                foreach (var (id, px, py) in RawMouseInput.SnapshotPositions())
                    UpdateRawMouseCursor(id, px, py);
            }
            else
            {
                RawMouseInput.UseSystemPointerPosition = true;
                _rawSystemCursorHandedBack = false;
                _rawHandBackPointerId = null;
                _rawMouseOffsets.Clear();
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
                AppendDirectTouchPoint(strokeVisual, strokeId, point, 0.5f);
                RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);

                if (Settings?.Input?.RawInputRealtimeSmoothing == true)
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
            if (e.ChangedButton != MouseButton.Left) return;
            if (!CanRawStackOwnInput()) return;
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
                return new Image
                {
                    Source = _rawMouseCursorBitmap,
                    Width = icon.PixelWidth / scale,
                    Height = icon.PixelHeight / scale,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                };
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

        /// <summary>软件光标：每只物理鼠标一个系统箭头，位置按热点和 DPI 对齐。</summary>
        private void UpdateRawMouseCursor(int pointerId, int screenX, int screenY)
        {
            if (RawCursorLayer == null) return;
            if (_rawSystemCursorHandedBack && pointerId == _rawHandBackPointerId) return;

            if (!_rawMouseCursors.TryGetValue(pointerId, out var cursor))
            {
                cursor = CreateRawMouseCursorVisual();
                _rawMouseCursors[pointerId] = cursor;
                RawCursorLayer.Children.Add(cursor);
            }
            if (cursor.Visibility != Visibility.Visible) cursor.Visibility = Visibility.Visible;

            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            CursorImage icon = CursorImage.Arrow;
            Point local = PointFromScreen(new Point(screenX, screenY));
            System.Windows.Controls.Canvas.SetLeft(cursor, local.X - icon.HotspotX / scale);
            System.Windows.Controls.Canvas.SetTop(cursor, local.Y - icon.HotspotY / scale);
        }

        private void ShowRawMouseCursorLayer(bool visible)
        {
            if (RawCursorLayer == null) return;
            RawCursorLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>收掉所有软件光标（切回系统指针时用）。</summary>
        private void ClearRawMouseCursors()
        {
            if (RawCursorLayer != null)
            {
                foreach (var cursor in _rawMouseCursors.Values)
                    RawCursorLayer.Children.Remove(cursor);
            }
            _rawMouseCursors.Clear();
            ShowRawMouseCursorLayer(false);
        }

        private (int X, int Y) ResolveEffectiveRawMousePos(int pointerId, int rawX, int rawY)
        {
            if (!_rawMultiMouseActive)
                return (rawX, rawY);

            int offsetX = 0;
            int offsetY = 0;
            if (_rawMouseOffsets.TryGetValue(pointerId, out var entry))
            {
                offsetX = entry.OffsetX;
                offsetY = entry.OffsetY;
            }
            _rawMouseOffsets[pointerId] = (offsetX, offsetY, rawX, rawY);

            int vx = RawGetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = RawGetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = RawGetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vh = RawGetSystemMetrics(SM_CYVIRTUALSCREEN);
            int x = rawX + offsetX;
            int y = rawY + offsetY;
            if (vw > 0 && vh > 0)
            {
                x = Math.Clamp(x, vx, vx + vw - 1);
                y = Math.Clamp(y, vy, vy + vh - 1);
            }
            return (x, y);
        }

        private void SyncHandBackMouseOffsetFromSystemCursor(int pointerId, int rawX, int rawY)
        {
            if (!RawGetCursorPos(out var sysPt)) return;
            _rawMouseOffsets[pointerId] = (sysPt.X - rawX, sysPt.Y - rawY, rawX, rawY);
        }

        private bool IsRawScreenOverInteractiveChrome(int screenX, int screenY)
        {
            if (_floatingToolbarWindow != null && _floatingToolbarWindow.HitTestScreenPoint(screenX, screenY))
                return true;

            IntPtr top = RawGetAncestor(RawWindowFromPoint(new RawPOINT { X = screenX, Y = screenY }), GA_ROOT);
            if (_rawMainWindowHandle == IntPtr.Zero) return true;
            if (top != IntPtr.Zero && top != _rawMainWindowHandle && !IsRawClickThroughWindow(top))
                return true;

            try
            {
                var windowPoint = PointFromScreen(new Point(screenX, screenY));
                if (IsRawFloatingToolbarHitAtScreen(screenX, screenY, windowPoint)) return true;
                return !IsRawCanvasHitPoint(windowPoint);
            }
            catch
            {
                return true;
            }
        }

        private bool HasOpenRawChromePopup()
        {
            try
            {
                foreach (PresentationSource source in PresentationSource.CurrentSources)
                {
                    if (source?.RootVisual is FrameworkElement root
                        && root.IsVisible
                        && root.GetType().Name.Contains("PopupRoot", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            return false;
        }

        /// <summary>鼠标离开画布（工具栏/菜单）：临时把系统指针交还；必要时在按下点补发一次真左键按下。</summary>
        private void HandBackRawMouseCursor(int screenX, int screenY, int? pointerId = null, bool injectLeftDown = false)
        {
            bool wasHandedBack = _rawSystemCursorHandedBack;
            int? prevPointerId = _rawHandBackPointerId;
            _rawSystemCursorHandedBack = true;
            if (pointerId.HasValue) _rawHandBackPointerId = pointerId.Value;

            bool sameActivePointer = wasHandedBack && pointerId.HasValue && prevPointerId == pointerId;
            UnpinRawMouseCursor();          // 解除裁剪 + 显示系统指针 + 恢复窗口光标
            if (!sameActivePointer)
                RawSetCursorPos(screenX, screenY);

            // 若交还权从另一只鼠标切换过来，先把前一只鼠标的软件箭头恢复可见。
            if (wasHandedBack && prevPointerId.HasValue && prevPointerId != pointerId
                && _rawMouseCursors.TryGetValue(prevPointerId.Value, out var prevCursor))
            {
                prevCursor.Visibility = Visibility.Visible;
            }

            // 只隐藏接管系统指针那只鼠标的软件箭头，其它鼠标在画布上仍保留软件光标。
            if (pointerId.HasValue && _rawMouseCursors.TryGetValue(pointerId.Value, out var handedCursor))
                handedCursor.Visibility = Visibility.Collapsed;
            else if (!pointerId.HasValue)
                ShowRawMouseCursorLayer(false);

            if (injectLeftDown && !sameActivePointer)
            {
                RawMouseEvent(RawMouseEventLeftDown, 0, 0, 0, new UIntPtr(RawMouseInput.InjectedMarker));
            }
        }

        private bool TryReclaimHandBackCursorIfIdle(int? requesterPointerId = null)
        {
            if (!_rawMultiMouseActive || !_rawSystemCursorHandedBack) return false;
            if (requesterPointerId.HasValue && _rawHandBackPointerId.HasValue
                && requesterPointerId.Value != _rawHandBackPointerId.Value)
                return false;

            if (HasOpenRawChromePopup()) return false;
            if (RawMouseInput.IsLeftButtonDown) return false;

            if (RawGetCursorPos(out var sysPt))
            {
                if (IsRawScreenOverInteractiveChrome(sysPt.X, sysPt.Y)) return false;

                if (_rawHandBackPointerId.HasValue)
                {
                    int pid = _rawHandBackPointerId.Value;
                    if (_rawMouseOffsets.TryGetValue(pid, out var cur))
                        _rawMouseOffsets[pid] = (sysPt.X - cur.LastRawX, sysPt.Y - cur.LastRawY, cur.LastRawX, cur.LastRawY);
                    else if (RawMouseInput.TryGetPosition(pid, out int rx, out int ry))
                        _rawMouseOffsets[pid] = (sysPt.X - rx, sysPt.Y - ry, rx, ry);
                }
            }

            ReclaimRawMouseCursor();
            return true;
        }

        internal void NotifyRawChromeMouseIdleOrMoved()
        {
            if (!_rawMultiMouseActive || !_rawSystemCursorHandedBack) return;
            TryReclaimHandBackCursorIfIdle(_rawHandBackPointerId);
        }

        /// <summary>鼠标回到画布：重新钉住系统指针，恢复软件光标。</summary>
        private void ReclaimRawMouseCursor()
        {
            _rawSystemCursorHandedBack = false;
            int? prevId = _rawHandBackPointerId;
            _rawHandBackPointerId = null;

            PinRawMouseCursor();
            EnsureRawMouseCursorBitmap();
            ShowRawMouseCursorLayer(true);
            if (prevId.HasValue && _rawMouseCursors.TryGetValue(prevId.Value, out var prevCursor))
                prevCursor.Visibility = Visibility.Visible;

            foreach (var (id, px, py) in RawMouseInput.SnapshotPositions())
            {
                var (effX, effY) = ResolveEffectiveRawMousePos(id, px, py);
                UpdateRawMouseCursor(id, effX, effY);
            }
        }

        // ================= 系统指针钉住 =================

        private void PinRawMouseCursor()
        {
            if (_rawCursorPinned) return;

            int cx = RawGetSystemMetrics(0) / 2;
            int cy = RawGetSystemMetrics(1) / 2;
            RawSetCursorPos(cx, cy);
            var rect = new RawRECT { Left = cx, Top = cy, Right = cx + 1, Bottom = cy + 1 };
            _rawCursorPinned = RawClipCursor(ref rect);

            HideRawMouseCursor();
            try
            {
                if (!_rawSavedWindowCursorValid)
                {
                    _rawSavedWindowCursor = Cursor;
                    _rawSavedWindowCursorValid = true;
                }
                Cursor = Cursors.None;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void UnpinRawMouseCursor()
        {
            if (_rawCursorPinned)
            {
                var none = default(RawRECT);
                RawClipCursor(ref none);
                _rawCursorPinned = false;
            }

            ShowRawMouseCursor();
            try
            {
                if (_rawSavedWindowCursorValid)
                {
                    Cursor = _rawSavedWindowCursor;
                    _rawSavedWindowCursorValid = false;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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
            for (int i = 0; i < 10 && RawShowCursor(true) < 0; i++)
            {
            }
        }

        private void ShutdownRawMouse()
        {
            try { CancelAllRawMouseStrokes(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _rawMice.Clear();
            _rawMultiMouseLatched = false;
            _rawWpfMouseDownOnCanvas = false;
            _rawHandBackPointerId = null;
            _rawMouseOffsets.Clear();
            SetRawMultiMouseActive(false);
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
