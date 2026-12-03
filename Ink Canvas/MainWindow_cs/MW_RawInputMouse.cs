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
        /// <summary>系统指针已临时交还给 WPF（鼠标移出画布到工具栏/菜单时），此时不画软件光标。</summary>
        private bool _rawSystemCursorHandedBack;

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
            if (Settings?.Input?.UseRawInputMouse != true) return;
            if (ev.Injected || ev.Promoted) return;

            _rawMouseTraceCount++;
            if (ev.Down || ev.Up || _rawMouseTraceCount % 20 == 0)
                LogHelper.WriteLogToFile(
                    $"[Raw鼠标] id={ev.PointerId} {(ev.Down ? "down" : ev.Up ? "up" : "move")} ({ev.X},{ev.Y}) flags=0x{ev.Flags:X} raw=({ev.RawX},{ev.RawY})",
                    LogHelper.LogType.Trace);

            // 高回报率鼠标每秒上千条报文，模式判定按 100ms 节流；定时器还会再补一次。
            long now = Environment.TickCount64;
            if (now - _rawLastMouseModeTick >= 100)
            {
                _rawLastMouseModeTick = now;
                UpdateRawMouseMode();
            }

            RawMouseState state = _rawMice.TryGetValue(ev.PointerId, out var existing)
                ? existing
                : null;
            if (state != null)
            {
                state.LastSeenTick = Environment.TickCount64;
                state.LastScreenX = ev.X;
                state.LastScreenY = ev.Y;
            }

            // 非笔工具（选择/橡皮/形状等）：多鼠标模式已经在上面的 UpdateRawMouseMode 里退出，
            // 系统指针恢复可见，后续全部交给 WPF 原生鼠标逻辑。
            if (!CanRawStackOwnInput()) return;

            if (!TryGetRawMouseCanvasPoint(ev, out Point point))
            {
                // 多鼠标模式下指针移出画布（工具栏、菜单、侧边栏）：把系统指针临时交还，
                // 让用户看得见也能点击 WPF 控件；多鼠标锁存保持，回到画布自动收回。
                // 正常悬停离开才交还；笔还按着（画到画布边界外）不打断，等回到画布继续。
                if (_rawMultiMouseActive && !_rawSystemCursorHandedBack
                    && state?.StrokeActive != true)
                    HandBackRawMouseCursor(ev.X, ev.Y);
                return;
            }

            if (_rawMultiMouseActive)
            {
                if (_rawSystemCursorHandedBack)
                {
                    // 正在操作 WPF 控件（拖滑块/选下拉）：指针还没松开，不能抢回来。
                    if (RawMouseInput.IsLeftButtonDown) return;
                    ReclaimRawMouseCursor();
                }
                UpdateRawMouseCursor(ev.PointerId, ev.X, ev.Y);
            }

            if (ev.Down)
            {
                if (state == null)
                {
                    state = new RawMouseState();
                    _rawMice[ev.PointerId] = state;
                }
                state.LastSeenTick = Environment.TickCount64;
                state.LastScreenX = ev.X;
                state.LastScreenY = ev.Y;
                if (!state.StrokeActive) BeginRawMouseStroke(ev.PointerId, state, point, ticks);
            }
            else if (ev.Up)
            {
                if (state?.StrokeActive == true)
                {
                    state.StrokeActive = false;
                    try { CommitManualTouchStroke(RawMouseStrokeIdBase + ev.PointerId); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                _rawMice.Remove(ev.PointerId);
                EndTouchInkInputIfIdle();
                RestoreRawEditingModeIfIdle();
            }
            else if (ev.Move && state?.StrokeActive == true)
            {
                int strokeId = RawMouseStrokeIdBase + ev.PointerId;
                if (!StrokeVisualList.TryGetValue(strokeId, out var strokeVisual)) return;
                try
                {
                    // 鼠标与触摸共用同一个实时平滑模型（1000Hz 鼠标自动切「跟得更紧」档）
                    AppendRawSmoothedPoints(strokeVisual, strokeId, point, 0.5f, ticks);
                    RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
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

        private bool TryGetRawMouseCanvasPoint(RawMouseInput.Event ev, out Point point)
        {
            point = default;

            // 画布持续输入：跳过窗口/画布命中检查，一律换算成画布坐标进入书写。
            if (Settings?.Input?.ContinuousCanvasInput == true)
                return TryScreenPixelToCanvas(ev.X, ev.Y, out point);

            // 命中窗口检查：画布上方可能盖着 Popup 菜单、工具栏或其他窗口。
            // InputHitTest 只在本窗口可视树里找，看不见别的窗口，必须以顶层窗口为准。
            IntPtr top = RawGetAncestor(RawWindowFromPoint(new RawPOINT
            {
                X = ev.X,
                Y = ev.Y
            }), GA_ROOT);
            if (_rawMainWindowHandle == IntPtr.Zero || top != _rawMainWindowHandle)
                return false;

            if (!TryScreenPixelToCanvas(ev.X, ev.Y, out point)) return false;
            return IsRawCanvasPoint(point);
        }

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

        private void MainWindow_RawInputMouseRouterUp(object sender, MouseButtonEventArgs e)
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return;
            if (Settings?.Input?.UseRawInputMouse != true) return;
            if (e.ChangedButton != MouseButton.Left) return;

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
            if (RawCursorLayer == null || _rawSystemCursorHandedBack) return;

            if (!_rawMouseCursors.TryGetValue(pointerId, out var cursor))
            {
                cursor = CreateRawMouseCursorVisual();
                _rawMouseCursors[pointerId] = cursor;
                RawCursorLayer.Children.Add(cursor);
            }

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

        /// <summary>鼠标离开画布（工具栏/菜单）：临时把系统指针交还，软件光标整体隐藏。</summary>
        private void HandBackRawMouseCursor(int screenX, int screenY)
        {
            _rawSystemCursorHandedBack = true;
            UnpinRawMouseCursor();          // 解除裁剪 + 显示系统指针 + 恢复窗口光标
            RawSetCursorPos(screenX, screenY);
            ShowRawMouseCursorLayer(false);
        }

        /// <summary>鼠标回到画布：重新钉住系统指针，恢复软件光标。</summary>
        private void ReclaimRawMouseCursor()
        {
            _rawSystemCursorHandedBack = false;
            PinRawMouseCursor();
            EnsureRawMouseCursorBitmap();
            ShowRawMouseCursorLayer(true);
            foreach (var (id, px, py) in RawMouseInput.SnapshotPositions())
                UpdateRawMouseCursor(id, px, py);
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

        [DllImport("user32.dll", EntryPoint = "ClipCursor")]
        private static extern bool RawClipCursor(ref RawRECT rect);

        [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
        private static extern bool RawSetCursorPos(int x, int y);

        [DllImport("user32.dll", EntryPoint = "ShowCursor")]
        private static extern int RawShowCursor(bool show);
    }
}
