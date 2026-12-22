using Ink_Canvas.Helpers;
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

        private void InitializeBoardTouchpadInput()
        {
            SourceInitialized += (s, e) =>
            {
                _boardTouchpadSource = (HwndSource)PresentationSource.FromVisual(this);
                _boardTouchpadSource.AddHook(BoardTouchpadWndProc);
                try
                {
                    _boardTouchpad = new TouchpadManipulation(_boardTouchpadSource,
                        () => currentMode == 1 && IsVisible && !_isVideoPresenterSpecialMode
                            && IsBoardCanvasPoint(Mouse.GetPosition(this)),
                        GetBoardTouchpadGestureOptions, ApplyNativeBoardTouchpadDelta, EndBoardTouchpadGesture);
                }
                catch (Exception ex) when (ex is COMException || ex is UnauthorizedAccessException
                    || ex is System.ComponentModel.Win32Exception)
                {
                    LogHelper.WriteLogToFile($"[Touchpad] Native gestures unavailable; using wheel input: {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            };
            // Commit before another input changes ink, history, tool, or page.
            PreviewMouseDown += (s, e) => EndBoardTouchpadGesture();
            PreviewStylusDown += (s, e) => EndBoardTouchpadGesture();
            PreviewTouchDown += (s, e) => EndBoardTouchpadGesture();
            PreviewKeyDown += (s, e) => EndBoardTouchpadGesture();
            Deactivated += (s, e) => EndBoardTouchpadGesture();
            SizeChanged += (s, e) => EndBoardTouchpadGesture();
            Closed += (s, e) =>
            {
                EndBoardTouchpadGesture();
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
                    || ReferenceEquals(hit, GridInkCanvasSelectionCover)) return true;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return false;
        }

        private IntPtr BoardTouchpadWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (currentMode != 1 || _isVideoPresenterSpecialMode
                || (message != BoardWmMouseWheel && message != BoardWmMouseHWheel)) return IntPtr.Zero;
            var packed = lParam.ToInt64();
            var screenPoint = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
            if (!IsBoardCanvasPoint(PointFromScreen(screenPoint))) return IntPtr.Zero;
            var decoded = DecodeBoardWheelMessage(message, wParam, Keyboard.Modifiers);
            var wheelTarget = _canvasGestureDeferredActive && _canvasGestureDeferredTarget != null
                && VisualTreeHelper.GetParent(_canvasGestureDeferredTarget) is Visual parentVisual
                ? parentVisual
                : inkCanvas;
            handled = HandleBoardTouchpadWheel(decoded.Delta,
                decoded.Horizontal, decoded.Control, decoded.Alt,
                wheelTarget.PointFromScreen(screenPoint));
            return IntPtr.Zero;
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

        private (bool Translate, bool Zoom) GetBoardTouchpadGestureOptions() =>
            (IsBoardRoamingMode || Settings.Gesture.IsEnableTwoFingerTranslateBoard,
                Settings.Gesture.IsEnableTwoFingerZoomBoard);

        private bool HandleBoardTouchpadWheel(int delta, bool horizontal, bool control, Point center)
            => HandleBoardTouchpadWheel(delta, horizontal, control, false, center);

        // Plain wheel pans vertically, Shift pans horizontally, Ctrl zooms and Alt rotates,
        // always anchored at the pointer.
        private bool HandleBoardTouchpadWheel(int delta, bool horizontal, bool control, bool alt, Point center)
        {
            if (currentMode != 1 || _isVideoPresenterSpecialMode) return false;
            if (delta == 0 || IsCurrentPageFrozen) return true;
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
            _isBoardWheelGesture = true;
            ApplyBoardTouchpadDelta(matrix);
            if (!_isBoardTouchpadGesture) _isBoardWheelGesture = false;
            if (_isBoardTouchpadGesture)
            {
                _boardTouchpadWheelTimer ??= new DispatcherTimer(DispatcherPriority.Input)
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _boardTouchpadWheelTimer.Stop();
                _boardTouchpadWheelTimer.Tick -= BoardTouchpadWheelCompleted;
                _boardTouchpadWheelTimer.Tick += BoardTouchpadWheelCompleted;
                _boardTouchpadWheelTimer.Start();
            }
            return true;
        }

        private void BoardTouchpadWheelCompleted(object sender, EventArgs e) => EndBoardTouchpadGesture();

        private void ApplyNativeBoardTouchpadDelta(Matrix delta)
        {
            // Native deltas use window DIPs. Conjugate into the canvas coordinate system.
            var transform = inkCanvas.TransformToAncestor(this);
            var origin = transform.Transform(new Point());
            var x = transform.Transform(new Point(1, 0)) - origin;
            var y = transform.Transform(new Point(0, 1)) - origin;
            var toWindow = new Matrix(x.X, x.Y, y.X, y.Y, origin.X, origin.Y);
            if (_canvasGestureDeferredActive && !_canvasGestureDeferredGpuOnly && _canvasGestureDeferredMatrix.HasInverse)
            {
                // p_win = (p_local * M_deferred) * M_base_to_win, so strip M_deferred first.
                var invDeferred = _canvasGestureDeferredMatrix;
                invDeferred.Invert();
                toWindow = Matrix.Multiply(invDeferred, toWindow);
            }
            if (!toWindow.HasInverse) return;
            var fromWindow = toWindow;
            fromWindow.Invert();
            ApplyBoardTouchpadDelta(toWindow * delta * fromWindow);
        }

        private void ApplyBoardTouchpadDelta(Matrix delta)
        {
            if (currentMode != 1 || IsCurrentPageFrozen || delta.IsIdentity || !IsFiniteCanvasGestureMatrix(delta)
                || delta.M11 <= 0 || delta.M22 <= 0 || _isBoardRoamingPointerDown
                || _boardRoamingContactIds.Count > 0 || dec.Count > 0 || _canvasGestureOwnsTouchInput
                || Mouse.LeftButton == MouseButtonState.Pressed) return;
            if (!_isBoardTouchpadGesture)
            {
                BeginCanvasGestureHistory(new StrokeCollection());
                _isBoardTouchpadGesture = true;
            }
            _isApplyingCanvasGesture = true;
            try
            {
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
        }

        private void EndBoardTouchpadGesture()
        {
            _boardTouchpad?.Stop();
            if (!_isBoardTouchpadGesture) return;
            _isBoardTouchpadGesture = false;
            _isBoardWheelGesture = false;
            _boardTouchpadWheelTimer?.Stop();
            try
            {
                CommitDeferredCanvasGesturePreview();
                CommitGestureTipPreview();
                CommitCanvasGestureHistory();
                MarkCurrentPageInkChanged();
            }
            finally
            {
                _canvasGestureStrokePoints = null;
                _canvasGestureDrawingAttributes = null;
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
            }
        }
    }
}
