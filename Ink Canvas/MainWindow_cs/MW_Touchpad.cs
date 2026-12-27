using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private TouchpadManipulation _boardTouchpad;
        private HwndSource _boardTouchpadSource;
        private bool _isBoardTouchpadGesture;
        private bool _isBoardWheelGesture;
        private DispatcherTimer _boardTouchpadWheelTimer;
        private const int BoardWmMouseWheel = 0x020a;
        private const int BoardWmMouseHWheel = 0x020e;
        private static readonly TimeSpan BoardWheelGestureIdleDelay =
            TimeSpan.FromMilliseconds(950);

        private TimeSpan GetBoardWheelGestureIdleDelay() =>
            _gpuInkHost != null && _gpuInkHost.IsActive
                ? _gpuInkHost.GetAdaptiveWheelGestureIdleDelay()
                : BoardWheelGestureIdleDelay;
        private long _zoomDiagWheelSequence;
        private long _zoomDiagCurrentWheelSequence;
        private long _zoomDiagWheelBurstStartedTicks;
        private long _zoomDiagWheelBurstEvents;
        private long _zoomDiagNativeTouchpadFrames;
        private long _zoomDiagBoardApplyFrames;
        private string _zoomDiagBoardApplySource = "direct";
        private string _zoomDiagEndTrigger = "direct";

        private void InitializeBoardTouchpadInput()
        {
            SourceInitialized += (s, e) =>
            {
                _boardTouchpadSource = (HwndSource)PresentationSource.FromVisual(this);
                _boardTouchpadSource.AddHook(BoardTouchpadWndProc);
                try
                {
                    _boardTouchpad = new TouchpadManipulation(_boardTouchpadSource,
                        () => IsCanvasWheelNavigationAllowed && IsVisible
                            && IsBoardCanvasPoint(Mouse.GetPosition(this)),
                        GetBoardTouchpadGestureOptions, ApplyNativeBoardTouchpadDelta,
                        () => EndBoardTouchpadGestureFromEvent("native-touchpad"));
                }
                catch (Exception ex) when (ex is COMException || ex is UnauthorizedAccessException
                    || ex is System.ComponentModel.Win32Exception)
                {
                    LogHelper.WriteLogToFile($"[Touchpad] Native gestures unavailable; using wheel input: {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            };
            // Commit before another input changes ink, history, tool, or page.
            PreviewMouseDown += (s, e) =>
            {
                if (_isBoardWheelGesture && e.ChangedButton == MouseButton.Middle)
                    return;
                EndBoardTouchpadGestureFromEvent("mouse-down");
            };
            PreviewStylusDown += (s, e) => EndBoardTouchpadGestureFromEvent("stylus-down");
            PreviewTouchDown += (s, e) => EndBoardTouchpadGestureFromEvent("touch-down");
            PreviewKeyDown += (s, e) =>
            {
                if (!IsBoardWheelModifierKey(e.Key))
                    EndBoardTouchpadGestureFromEvent("key-down");
            };
            Deactivated += (s, e) => EndBoardTouchpadGestureFromEvent("deactivated");
            SizeChanged += (s, e) => EndBoardTouchpadGestureFromEvent("size-changed");
            Closed += (s, e) =>
            {
                EndBoardTouchpadGestureFromEvent("closed");
                _boardTouchpad?.Dispose();
                _boardTouchpad = null;
                _boardTouchpadSource?.RemoveHook(BoardTouchpadWndProc);
            };
        }

        private bool IsBoardCanvasPoint(Point point)
        {
            var hit = InputHitTest(point) as DependencyObject;
            while (hit is Visual)
            {
                if (ReferenceEquals(hit, inkCanvas) || ReferenceEquals(hit, eraserOverlayCanvas)
                    || ReferenceEquals(hit, RectangleSelectionInputLayer)
                    || ReferenceEquals(hit, GridInkCanvasSelectionCover)
                    || ReferenceEquals(hit, ImageSelectionOverlay)) return true;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return false;
        }

        private bool IsBoardCanvasChromeHit(DependencyObject hit)
        {
            if (hit == null) return true;
            while (hit is Visual)
            {
                if (ReferenceEquals(hit, RectangleSelectionInputLayer)
                    || ReferenceEquals(hit, EraserOverlayCanvas)
                    || ReferenceEquals(hit, SelectedInkHighlightLayer)
                    || ReferenceEquals(hit, StrokeErasePreviewLayer)
                    || ReferenceEquals(hit, ImageSelectionOverlay))
                    return true;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return false;
        }

        internal bool TryHandleForwardedChromeMouseWheel(int message, IntPtr wParam, IntPtr lParam, DependencyObject chromeHit)
        {
            if (!IsCanvasWheelNavigationAllowed
                || (message != BoardWmMouseWheel && message != BoardWmMouseHWheel))
                return false;
            if (!IsBoardCanvasChromeHit(chromeHit))
                return false;
            return DispatchBoardMouseWheelMessage(message, wParam, lParam);
        }

        private static bool IsBoardWheelModifierKey(Key key) =>
            key is Key.LeftCtrl or Key.RightCtrl
                or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin;

        private void EndBoardTouchpadGestureFromEvent(string trigger)
        {
            CommitSelectionWheelGesture();
            if (!_isBoardTouchpadGesture)
                return;
            _zoomDiagEndTrigger = trigger;
            EndBoardTouchpadGesture();
        }

        private bool IsCanvasWheelNavigationAllowed =>
            !_isVideoPresenterSpecialMode
            && (currentMode == 1 || (currentMode == 0 && IsAnnotating));

        private IntPtr BoardTouchpadWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (!IsCanvasWheelNavigationAllowed
                || (message != BoardWmMouseWheel && message != BoardWmMouseHWheel)) return IntPtr.Zero;
            var packed = lParam.ToInt64();
            var screenPoint = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
            var clientPoint = PointFromScreen(screenPoint);
            if (!IsBoardCanvasPoint(clientPoint))
            {
                GpuInkZoomDiagnostics.TraceThrottled("board-wheel-miss",
                    "board-wheel-miss",
                    $"msg=0x{message:X4} screen={GpuInkZoomDiagnostics.Point(screenPoint)} " +
                    $"client={GpuInkZoomDiagnostics.Point(clientPoint)}",
                    250);
                return IntPtr.Zero;
            }
            handled = DispatchBoardMouseWheelMessage(message, wParam, lParam);
            return IntPtr.Zero;
        }

        private bool DispatchBoardMouseWheelMessage(int message, IntPtr wParam, IntPtr lParam)
        {
            var packed = lParam.ToInt64();
            var screenPoint = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
            long keyState = wParam.ToInt64();
            int rawDelta = unchecked((short)(keyState >> 16));
            var decoded = DecodeBoardWheelMessage(message, wParam, Keyboard.Modifiers);
            var wheelTarget = _canvasGestureDeferredActive && _canvasGestureDeferredTarget != null
                && VisualTreeHelper.GetParent(_canvasGestureDeferredTarget) is Visual parentVisual
                ? parentVisual
                : inkCanvas;
            var center = wheelTarget.PointFromScreen(screenPoint);
            long sequence = ++_zoomDiagWheelSequence;
            _zoomDiagCurrentWheelSequence = sequence;
            GpuInkZoomDiagnostics.Trace("board-wheel-input",
                $"seq={sequence} msg={(message == BoardWmMouseHWheel ? "hwheel" : "wheel")} " +
                $"rawDelta={rawDelta} keyState=0x{keyState & 0xffff:X4} keyboard={Keyboard.Modifiers} " +
                $"decodedDelta={decoded.Delta} horizontal={decoded.Horizontal} control={decoded.Control} " +
                $"alt={decoded.Alt} shift={decoded.Shift} center={GpuInkZoomDiagnostics.Point(center)} " +
                $"target={(_canvasGestureDeferredActive && _canvasGestureDeferredTarget != null ? "deferredParent" : "inkCanvas")}");
            bool handled = HandleBoardTouchpadWheel(decoded.Delta,
                decoded.Horizontal, decoded.Control, decoded.Alt,
                center);
            GpuInkZoomDiagnostics.Trace("board-wheel-output",
                $"seq={sequence} handled={handled} boardGesture={_isBoardTouchpadGesture} " +
                $"wheelGesture={_isBoardWheelGesture} selectionWheel={_isSelectionWheelGesture} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            return handled;
        }

        private static (int Delta, bool Horizontal, bool Control, bool Alt, bool Shift)
            DecodeBoardWheelMessage(int message, IntPtr wParam, ModifierKeys modifiers)
        {
            // Pinch compatibility messages carry MK_CONTROL; Keyboard.Modifiers may not reflect it.
            int delta = unchecked((short)(wParam.ToInt64() >> 16));
            long keyState = wParam.ToInt64();
            bool control = (keyState & 0x0008) != 0 || (modifiers & ModifierKeys.Control) != 0;
            bool alt = (keyState & 0x0001) != 0 || (modifiers & ModifierKeys.Alt) != 0;
            bool shift = (keyState & 0x0004) != 0 || (modifiers & ModifierKeys.Shift) != 0;
            return (delta, message == BoardWmMouseHWheel || shift, control, alt, shift);
        }

        private (bool Translate, bool Zoom) GetBoardTouchpadGestureOptions()
        {
            bool desktopAnnotation = currentMode == 0 && IsAnnotating;
            return (
                IsBoardRoamingMode
                    || (desktopAnnotation
                        ? Settings.Gesture.IsEnableTwoFingerTranslate
                        : Settings.Gesture.IsEnableTwoFingerTranslateBoard),
                desktopAnnotation
                    ? Settings.Gesture.IsEnableTwoFingerZoom
                    : Settings.Gesture.IsEnableTwoFingerZoomBoard);
        }

        private bool HandleBoardTouchpadWheel(int delta, bool horizontal, bool control, Point center)
            => HandleBoardTouchpadWheel(delta, horizontal, control, false, center);

        // Plain wheel pans vertically, Shift pans horizontally, Ctrl zooms and Alt rotates,
        // always anchored at the pointer.
        private bool HandleBoardTouchpadWheel(int delta, bool horizontal, bool control, bool alt, Point center)
        {
            long started = GpuInkZoomDiagnostics.StartTiming();
            long sequence = _zoomDiagCurrentWheelSequence;
            if (sequence == 0) sequence = ++_zoomDiagWheelSequence;
            if (!IsCanvasWheelNavigationAllowed)
            {
                GpuInkZoomDiagnostics.Trace("wheel-rejected",
                    $"seq={sequence} reason=mode currentMode={currentMode} " +
                    $"annotating={IsAnnotating} videoPresenter={_isVideoPresenterSpecialMode}");
                return false;
            }
            if (delta == 0 || IsCurrentPageFrozen)
            {
                GpuInkZoomDiagnostics.Trace("wheel-rejected",
                    $"seq={sequence} reason={(delta == 0 ? "zero-delta" : "frozen-page")} delta={delta}");
                return true;
            }
            // 套索/框选选中墨迹时，鼠标滚轮仅控制选中墨迹，不再移动/缩放整个画布。
            if (TryHandleSelectionWheel(delta, horizontal, control, alt, center))
                return true;
            string mode = control ? "zoom" : alt ? "rotate" : horizontal ? "panH" : "panV";
            var matrix = Matrix.Identity;
            if (control)
            {
                var scale = Math.Pow(1.1, Math.Clamp(delta / 120.0, -4, 4));
                matrix.ScaleAt(scale, scale, center.X, center.Y);
            }
            else if (alt)
            {
                var degrees = Math.Clamp(delta / 120.0, -4, 4) * 5.0;
                matrix.RotateAt(degrees, center.X, center.Y);
            }
            else
            {
                var lines = SystemParameters.WheelScrollLines;
                var distance = delta / 120.0 * (lines < 0 ? inkCanvas.ActualHeight : lines * 16.0);
                matrix.Translate(horizontal ? -distance : 0, horizontal ? 0 : distance);
            }
            bool wasGesture = _isBoardTouchpadGesture;
            _isBoardWheelGesture = true;
            _zoomDiagBoardApplySource = "wheel";
            try
            {
                ApplyBoardTouchpadDelta(matrix);
            }
            finally
            {
                _zoomDiagBoardApplySource = "direct";
            }
            if (!wasGesture && _isBoardTouchpadGesture)
            {
                _zoomDiagWheelBurstStartedTicks = GpuInkZoomDiagnostics.StartTiming();
                _zoomDiagWheelBurstEvents = 0;
            }
            if (_isBoardTouchpadGesture) _zoomDiagWheelBurstEvents++;
            if (!_isBoardTouchpadGesture) _isBoardWheelGesture = false;
            if (_isBoardTouchpadGesture)
            {
                TimeSpan idleDelay = GetBoardWheelGestureIdleDelay();
                _boardTouchpadWheelTimer ??= new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = idleDelay
                };
                _boardTouchpadWheelTimer.Interval = idleDelay;
                _boardTouchpadWheelTimer.Stop();
                _boardTouchpadWheelTimer.Tick -= BoardTouchpadWheelCompleted;
                _boardTouchpadWheelTimer.Tick += BoardTouchpadWheelCompleted;
                _boardTouchpadWheelTimer.Start();
            }
            GpuInkZoomDiagnostics.Trace("wheel-apply",
                $"seq={sequence} mode={mode} delta={delta} horizontal={horizontal} control={control} " +
                $"alt={alt} center={GpuInkZoomDiagnostics.Point(center)} " +
                $"{GpuInkZoomDiagnostics.Matrix(matrix)} beforeGesture={wasGesture} " +
                $"afterGesture={_isBoardTouchpadGesture} wheelGesture={_isBoardWheelGesture} " +
                $"burstEvents={_zoomDiagWheelBurstEvents} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            return true;
        }

        private void BoardTouchpadWheelCompleted(object sender, EventArgs e)
        {
            _zoomDiagEndTrigger = "wheel-timer";
            EndBoardTouchpadGesture();
        }

        private void ApplyNativeBoardTouchpadDelta(Matrix delta)
        {
            long frame = ++_zoomDiagNativeTouchpadFrames;
            long started = GpuInkZoomDiagnostics.StartTiming();
            // Native deltas use window DIPs. Conjugate into the canvas coordinate system.
            var transform = inkCanvas.TransformToAncestor(this);
            var origin = transform.Transform(new Point());
            var x = transform.Transform(new Point(1, 0)) - origin;
            var y = transform.Transform(new Point(0, 1)) - origin;
            var toWindow = new Matrix(x.X, x.Y, y.X, y.Y, origin.X, origin.Y);
            bool conjugatedDeferred = false;
            if (_canvasGestureDeferredActive && !_canvasGestureDeferredGpuOnly && _canvasGestureDeferredMatrix.HasInverse)
            {
                // p_win = (p_local * M_deferred) * M_base_to_win, so strip M_deferred first.
                var invDeferred = _canvasGestureDeferredMatrix;
                invDeferred.Invert();
                toWindow = Matrix.Multiply(invDeferred, toWindow);
                conjugatedDeferred = true;
            }
            if (!toWindow.HasInverse)
            {
                GpuInkZoomDiagnostics.WarningThrottled("native-touchpad-no-inverse",
                    "touchpad-native-rejected",
                    $"frame={frame} reason=toWindow-not-invertible " +
                    $"{GpuInkZoomDiagnostics.Matrix(toWindow)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}",
                    250);
                return;
            }
            var fromWindow = toWindow;
            fromWindow.Invert();
            var canvasDelta = toWindow * delta * fromWindow;
            if (GpuInkZoomDiagnostics.ShouldTraceSample(frame, 6, 12))
            {
                GpuInkZoomDiagnostics.Trace("touchpad-native-frame",
                    $"frame={frame} raw={GpuInkZoomDiagnostics.Matrix(delta)} " +
                    $"toWindow={GpuInkZoomDiagnostics.Matrix(toWindow)} conjugatedDeferred={conjugatedDeferred} " +
                    $"canvasDelta={GpuInkZoomDiagnostics.Matrix(canvasDelta)} " +
                    $"deferredActive={_canvasGestureDeferredActive} gpuOnly={_canvasGestureDeferredGpuOnly} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            }
            if (TryHandleSelectionTouchpadDelta(canvasDelta))
                return;
            _zoomDiagBoardApplySource = "native-touchpad";
            try
            {
                ApplyBoardTouchpadDelta(canvasDelta);
            }
            finally
            {
                _zoomDiagBoardApplySource = "direct";
            }
            if (GpuInkZoomDiagnostics.ShouldTraceSample(frame, 6, 12))
            {
                GpuInkZoomDiagnostics.Trace("touchpad-native-applied",
                    $"frame={frame} boardGesture={_isBoardTouchpadGesture} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            }
        }

        private void ApplyBoardTouchpadDelta(Matrix delta)
        {
            string source = _zoomDiagBoardApplySource;
            long attempt = ++_zoomDiagBoardApplyFrames;
            string rejectReason = null;
            if (!IsCanvasWheelNavigationAllowed) rejectReason = "mode";
            else if (IsCurrentPageFrozen) rejectReason = "frozen-page";
            else if (delta.IsIdentity) rejectReason = "identity";
            else if (!IsFiniteCanvasGestureMatrix(delta)) rejectReason = "non-finite";
            else if (delta.M11 <= 0 || delta.M22 <= 0) rejectReason = "non-positive-axis";
            else if (_isBoardRoamingPointerDown) rejectReason = "roaming-pointer-down";
            else if (_boardRoamingContactIds.Count > 0) rejectReason = "roaming-contacts";
            else if (dec.Count > 0) rejectReason = "touch-contacts";
            else if (_canvasGestureOwnsTouchInput) rejectReason = "canvas-gesture-touch";
            else if (Mouse.LeftButton == MouseButtonState.Pressed) rejectReason = "left-button-down";
            if (rejectReason != null)
            {
                bool suspicious = rejectReason == "non-finite" || rejectReason == "non-positive-axis";
                string details =
                    $"attempt={attempt} source={source} reason={rejectReason} " +
                    $"{GpuInkZoomDiagnostics.Matrix(delta)} boardGesture={_isBoardTouchpadGesture} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}";
                if (suspicious)
                    GpuInkZoomDiagnostics.WarningThrottled($"touchpad-apply-reject-{rejectReason}",
                        "touchpad-apply-rejected", details, 250);
                else if (GpuInkZoomDiagnostics.ShouldTraceSample(attempt, 5, 20))
                    GpuInkZoomDiagnostics.Trace("touchpad-apply-rejected", details);
                return;
            }
            long started = GpuInkZoomDiagnostics.StartTiming();
            bool beganGesture = !_isBoardTouchpadGesture;
            if (!_isBoardTouchpadGesture)
            {
                BeginCanvasGestureHistory(new StrokeCollection());
                _isBoardTouchpadGesture = true;
            }
            _isApplyingCanvasGesture = true;
            try
            {
                _canvasGestureDiagSource = source;
                ApplyCanvasGestureTransformation(delta, new Vector(delta.M11, delta.M22), delta.M11 != 1,
                    new StrokeCollection());
            }
            finally { _isApplyingCanvasGesture = false; }
            if (delta.HasInverse)
            {
                var inverse = delta;
                inverse.Invert();
                var offset = inverse.Transform(new Point());
                _boardRoamingViewportWorldPosition += new Vector(offset.X, offset.Y);
            }
            _boardRoamingPreviewDirty = true;
            RefreshBoardRoamingPopup(delta.M11 != 1);
            if (GpuInkZoomDiagnostics.ShouldTraceSample(attempt, 6, 12) || beganGesture)
            {
                GpuInkZoomDiagnostics.Trace("touchpad-apply",
                    $"attempt={attempt} source={source} beganGesture={beganGesture} " +
                    $"delta={GpuInkZoomDiagnostics.Matrix(delta)} " +
                    $"accumulated={(_canvasGestureDeferredActive ? GpuInkZoomDiagnostics.Matrix(_canvasGestureDeferredMatrix) : "none")} " +
                    $"wheelGesture={_isBoardWheelGesture} " +
                    $"viewportWorld={GpuInkZoomDiagnostics.Point(_boardRoamingViewportWorldPosition)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            }
        }

        private void EndBoardTouchpadGesture()
        {
            _boardTouchpad?.Stop();
            if (!_isBoardTouchpadGesture)
            {
                _zoomDiagCurrentWheelSequence = 0;
                _zoomDiagEndTrigger = "direct";
                return;
            }
            string trigger = _zoomDiagEndTrigger;
            long started = GpuInkZoomDiagnostics.StartTiming();
            var finalMatrix = _canvasGestureDeferredActive
                ? _canvasGestureDeferredMatrix
                : Matrix.Identity;
            double burstMs = _zoomDiagWheelBurstStartedTicks == 0
                ? 0
                : GpuInkZoomDiagnostics.ElapsedMilliseconds(_zoomDiagWheelBurstStartedTicks);
            long burstEvents = _zoomDiagWheelBurstEvents;
            GpuInkZoomDiagnostics.Trace("touchpad-end-begin",
                $"trigger={trigger} boardGesture={_isBoardTouchpadGesture} wheelGesture={_isBoardWheelGesture} " +
                $"burstEvents={burstEvents} burstMs={GpuInkZoomDiagnostics.Milliseconds(burstMs)} " +
                $"final={GpuInkZoomDiagnostics.Matrix(finalMatrix)} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            _isBoardTouchpadGesture = false;
            _isBoardWheelGesture = false;
            _boardTouchpadWheelTimer?.Stop();
            string outcome = "ok";
            try
            {
                CommitDeferredCanvasGesturePreview();
                CommitGestureTipPreview();
                CommitCanvasGestureHistory();
                MarkCurrentPageInkChanged();
            }
            catch
            {
                outcome = "exception";
                throw;
            }
            finally
            {
                _canvasGestureStrokePoints = null;
                _canvasGestureDrawingAttributes = null;
                _canvasGestureGeometries = null;
                _canvasGestureElementTransforms = null;
                _canvasGestureCompactAffineHistory = false;
                _canvasGestureCommittedAffine = null;
                // Content is already transformed; rebase cached preview bounds with the viewport.
                if (IsValidBoardRoamingBounds(_boardRoamingWorldBounds))
                    _boardRoamingWorldBounds.Offset(-_boardRoamingViewportWorldPosition.X,
                        -_boardRoamingViewportWorldPosition.Y);
                _boardRoamingViewportWorldPosition = new Point();
                _boardRoamingPreviewDirty = true;
                RefreshBoardRoamingPopup(false);
                _zoomDiagWheelBurstStartedTicks = 0;
                _zoomDiagWheelBurstEvents = 0;
                _zoomDiagCurrentWheelSequence = 0;
                _zoomDiagEndTrigger = "direct";
                GpuInkZoomDiagnostics.Trace("touchpad-end",
                    $"trigger={trigger} outcome={outcome} burstEvents={burstEvents} " +
                    $"burstMs={GpuInkZoomDiagnostics.Milliseconds(burstMs)} " +
                    $"endMs={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"final={GpuInkZoomDiagnostics.Matrix(finalMatrix)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            }
        }
    }
}
