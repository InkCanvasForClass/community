using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Ink;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private readonly Dictionary<int, PalmEraserContactTracker> _palmContacts = new();
        private readonly HashSet<int> _palmSuppressedTouches = new();
        private PalmEraserContactTracker _palmContact;
        private TouchDevice _palmTouchDevice;
        private bool _changingPalmMode;
        private bool _palmPreviousManipulation;
        private bool _palmPreviousStrokeEraser;
        private double _palmPreviousWidth;
        private double _palmHeight;
        private Point? _palmLastPoint;
        private readonly PalmContactGroupTracker _palmGroupTracker = new();
        private readonly Dictionary<int, Stroke> _palmGroupStrokes = new();
        private readonly Dictionary<int, TouchDevice> _palmGroupDevices = new();
        private DispatcherTimer _palmGroupTimer;
        private InkCanvasEditingMode? _palmGroupSavedMode;
        private bool _palmGroupSavedManipulation;
        private string _palmGroupSource;
        private bool _palmGroupErasing;

        private InkCanvasEditingMode GetPalmLogicalEditingMode()
        {
            var mode = inkCanvas?.EditingMode ?? InkCanvasEditingMode.None;
            if (mode != InkCanvasEditingMode.None) return mode;
            if (_canvasGestureOwnsTouchInput && _canvasGestureSavedMode.HasValue) return _canvasGestureSavedMode.Value;
            if (_palmGroupSavedMode.HasValue) return _palmGroupSavedMode.Value;
            return isPalmEraserActive || _changingPalmMode ? palmEraserPreviousEditingMode : mode;
        }

        private bool CanStartPalmEraser()
        {
            return Settings.Canvas.EnablePalmEraser && !IsCurrentPageFrozen
                && !_isVideoPresenterSpecialMode && !IsBoardRoamingMode
                && !isSingleFingerDragMode && drawingShapeMode == 0
                && (_currentToolMode == "pen" || _currentToolMode == "color"
                    || GetPalmLogicalEditingMode() == InkCanvasEditingMode.Ink)
                && !isInMultiTouchMode
                && !(currentMode == 1 ? Settings.Gesture.IsEnableMultiTouchModeBoard : Settings.Gesture.IsEnableMultiTouchMode);
        }

        private bool UpdatePalmContact(PalmEraserContactTracker contact, double width, double height,
            out double eraserW, out double eraserH)
        {
            var advanced = Settings.Advanced;
            bool nib = Settings.Startup.IsEnableNibMode;
            double sensitivity = Settings.Canvas.PalmEraserSensitivity == 0 ? 3
                : Settings.Canvas.PalmEraserSensitivity == 1 ? 2.5 : 2;
            double factor = nib ? advanced.NibModeBoundsWidthThresholdValue : advanced.FingerModeBoundsWidthThresholdValue;
            double threshold = Math.Max(BoundsWidth, BoundsWidth * factor * sensitivity);
            double scale = (nib ? advanced.NibModeBoundsWidthEraserSize : advanced.FingerModeBoundsWidthEraserSize)
                * (advanced.IsSpecialScreen ? advanced.TouchMultiplier : 1);
            if (TouchCalibrationPolicy.TryResolve(advanced.TouchCalibration,
                TouchCalibrationDisplay.Capture(this, "WPF"), Settings.Canvas.PalmEraserSensitivity,
                out var calibratedThreshold, out var calibratedScale))
            {
                threshold = calibratedThreshold;
                scale = calibratedScale;
            }
            return contact.Update(width, height, threshold, scale, isEraserCircleShape, out eraserW, out eraserH);
        }

        private bool TryHandlePalmTouch(TouchEventArgs e, bool down)
        {
            int id = e.TouchDevice.Id;
            if (TryHandlePalmGroupTouch(e, down)) return true;
            if (isPalmEraserActive)
            {
                if (!CanStartPalmEraser())
                    EndPalmEraser();
                else if (_palmTouchDevice == e.TouchDevice)
                {
                    var point = e.GetTouchPoint(inkCanvas);
                    if (UpdatePalmContact(_palmContact, point.Bounds.Width, point.Bounds.Height, out var w, out var h))
                        MovePalmEraser(point.Position, w, h);
                }
                _palmSuppressedTouches.Add(id);
                e.Handled = true;
                return true;
            }
            if (_palmSuppressedTouches.Contains(id))
            {
                e.Handled = true;
                return true;
            }
            if (!CanStartPalmEraser() || (!down && !dec.Contains(id))
                || (_pluginCanvasGestureHandler != null && dec.Count > 1)
                || (!down && dec.Count > 1))
                return false;

            if (!_palmContacts.TryGetValue(id, out var contact))
            {
                contact = new PalmEraserContactTracker();
                _palmContacts[id] = contact;
            }
            var touch = e.GetTouchPoint(inkCanvas);
            if (!UpdatePalmContact(contact, touch.Bounds.Width, touch.Bounds.Height, out var width, out var height))
                return false;

            // 接触由书写升级为手掌时，丢弃尚未提交的预览，不删除已有干墨。
            CancelPalmTouchPreview(id);
            _palmTouchDevice = e.TouchDevice;
            _palmContact = contact;
            _palmSuppressedTouches.Add(id);
            BeginPalmEraser(touch.Position, width, height);
            inkCanvas.LostTouchCapture += PalmEraser_LostTouchCapture;
            inkCanvas.CaptureTouch(e.TouchDevice);
            e.Handled = true;
            return true;
        }

        private bool TryHandlePalmGroupTouch(TouchEventArgs e, bool down)
        {
            int id = e.TouchDevice.Id;
            // Palm-group membership is established on TouchDown. Ordinary drawing moves
            // cannot join an existing group, so avoid settings validation and display
            // environment capture on every input sample unless this contact is grouped.
            if (!down && !_palmGroupDevices.ContainsKey(id)) return false;

            var record = Settings.Advanced.TouchCalibration;
            if (record?.UsePointGrouping != true || !record.IsValid() || !CanStartPalmEraser()) return false;
            if (!record.Environment.Matches(TouchCalibrationDisplay.Capture(this, "WPF"))) return false;
            if (_pluginCanvasGestureHandler != null) return false;
            var point = e.GetTouchPoint(inkCanvas).Position;
            if (down)
            {
                if (!_palmGroupSavedMode.HasValue)
                {
                    _palmGroupSavedMode = inkCanvas.EditingMode;
                    _palmGroupSavedManipulation = inkCanvas.IsManipulationEnabled;
                    _palmGroupSource = "WPF";
                    _changingPalmMode = true;
                    try { inkCanvas.EditingMode = InkCanvasEditingMode.None; }
                    finally { _changingPalmMode = false; }
                    inkCanvas.IsManipulationEnabled = false;
                }
                _palmGroupTracker.MinimumContacts = record.MinimumContacts;
                _palmGroupTracker.WindowMilliseconds = record.WindowMilliseconds;
                _palmGroupTracker.Tolerance = record.GroupTolerance;
                _palmGroupTracker.Width = record.OutlineWidth;
                _palmGroupTracker.Height = record.OutlineHeight;
                _palmGroupTracker.Down(id, point.X, point.Y, Environment.TickCount64);
                _palmGroupDevices[id] = e.TouchDevice;
                CancelPalmTouchPreview(id);
                if (!_palmGroupErasing)
                {
                    _palmGroupStrokes[id] = new Stroke(new StylusPointCollection { new StylusPoint(point.X, point.Y) },
                        inkCanvas.DefaultDrawingAttributes.Clone());
                    GetStrokeVisual(id).Stroke = _palmGroupStrokes[id];
                    RealtimeInkFrameScheduler.RequestRedraw(GetStrokeVisual(id));
                }
                inkCanvas.LostTouchCapture -= PalmGroup_LostTouchCapture;
                inkCanvas.LostTouchCapture += PalmGroup_LostTouchCapture;
                inkCanvas.CaptureTouch(e.TouchDevice);
                _palmGroupTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input,
                    (_, _) => EvaluatePalmGroup(), Dispatcher);
                _palmGroupTimer.Start();
            }
            else
            {
                if (!_palmGroupDevices.ContainsKey(id)) return false;
                _palmGroupTracker.Move(id, point.X, point.Y);
                if (_palmGroupStrokes.TryGetValue(id, out var stroke))
                {
                    stroke.StylusPoints.Add(new StylusPoint(point.X, point.Y));
                    RealtimeInkFrameScheduler.RequestRedraw(GetStrokeVisual(id));
                }
            }
            EvaluatePalmGroup();
            e.Handled = true;
            return true;
        }

        private void EvaluatePalmGroup()
        {
            var record = Settings.Advanced.TouchCalibration;
            if (!_palmGroupSavedMode.HasValue) return;
            if (!CanStartPalmEraser() || record?.IsValid() != true
                || !record.Environment.Matches(TouchCalibrationDisplay.Capture(this, _palmGroupSource)))
            {
                CancelPalmGroup();
                return;
            }
            _palmGroupTracker.Evaluate(Environment.TickCount64);
            if (!_palmGroupTracker.TryGetCenter(out var x, out var y)) return;
            // 与面积路线一致：手掌一旦激活，本轮所有触点都不再书写，直到全部抬起。
            // 后到或未纳入分组的手指也必须丢弃预览，不能在收笔时提交为干墨。
            _palmGroupErasing = true;
            foreach (int id in _palmGroupStrokes.Keys.ToArray()) CancelPalmTouchPreview(id);
            _palmGroupStrokes.Clear();
            if (!PalmEraserContactTracker.TryGetEraserSize(record.OutlineWidth, record.OutlineHeight, 0.01,
                Math.Sqrt(record.SizeAdjustment), isEraserCircleShape, out var width, out var height)) return;
            if (!isPalmEraserActive) BeginPalmEraser(new Point(x, y), width, height);
            else MovePalmEraser(new Point(x, y), width, height);
        }

        private bool FinishPalmGroupTouch(TouchEventArgs e, bool canceled = false)
        {
            int id = e.TouchDevice.Id;
            if (!_palmGroupDevices.Remove(id)) return false;
            if (_palmGroupStrokes.Remove(id, out var stroke))
            {
                CancelPalmTouchPreview(id);
                if (!canceled)
                {
                    inkCanvas.Strokes.Add(stroke);
                    inkCanvas_StrokeCollected(inkCanvas, new InkCanvasStrokeCollectedEventArgs(stroke));
                }
            }
            _palmGroupTracker.Up(id);
            dec.Remove(id);
            // Lifting changes the centroid: do not erase a line across the jump.
            _palmLastPoint = null;
            if (inkCanvas != null) inkCanvas.ReleaseTouchCapture(e.TouchDevice);
            if (!_palmGroupTracker.TryGetCenter(out _, out _)) EndPalmEraser();
            if (_palmGroupDevices.Count == 0) CancelPalmGroup();
            e.Handled = true;
            return true;
        }

        private void PalmGroup_LostTouchCapture(object sender, TouchEventArgs e)
        {
            if (e.TouchDevice.Captured != inkCanvas) FinishPalmGroupTouch(e, true);
        }

        private void CancelPalmGroup(bool restoreMode = true)
        {
            _palmGroupTimer?.Stop();
            if (!_palmGroupSavedMode.HasValue) return;
            EndPalmEraser(false);
            inkCanvas.LostTouchCapture -= PalmGroup_LostTouchCapture;
            foreach (var device in _palmGroupDevices.Values)
            {
                dec.Remove(device.Id);
                if (device.Captured == inkCanvas) inkCanvas.ReleaseTouchCapture(device);
            }
            foreach (int id in _palmGroupStrokes.Keys) CancelPalmTouchPreview(id);
            _palmGroupDevices.Clear();
            _palmGroupStrokes.Clear();
            _palmGroupTracker.Reset();
            _palmGroupErasing = false;
            inkCanvas.IsManipulationEnabled = _palmGroupSavedManipulation;
            _changingPalmMode = true;
            try
            {
                if (restoreMode && inkCanvas.EditingMode == InkCanvasEditingMode.None && !IsCurrentPageFrozen)
                    inkCanvas.EditingMode = _palmGroupSavedMode.Value;
            }
            finally { _changingPalmMode = false; }
            _palmGroupSavedMode = null;
            if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
            if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void CancelPalmTouchPreview(int id)
        {
            if (StrokeVisualList.TryGetValue(id, out var visual))
            {
                RealtimeInkFrameScheduler.Cancel(visual);
                visual.ClearPrediction();
                InkLiveRender.ClearStroke(visual);
                RealtimeInkPerformanceMonitor.EndStroke(visual);
            }
            if (VisualCanvasList.TryGetValue(id, out var canvas))
                RemoveVisualCanvas(canvas);
            StrokeVisualList.Remove(id);
            VisualCanvasList.Remove(id);
            TouchDownPointsList.Remove(id);
            _activeRealtimeTouchStrokeIds.Remove(id);
            _activeTouchStrokeIds.Remove(id);
            CleanupRealtimeBrushTipState(id);
            CancelPauseStraightenTimer(id);
            EndTouchInkInputIfIdle();
        }

        private bool FinishPalmTouch(TouchEventArgs e)
        {
            if (FinishPalmGroupTouch(e)) return true;
            int id = e.TouchDevice.Id;
            _palmContacts.Remove(id);
            bool suppressed = _palmSuppressedTouches.Remove(id);
            if (_palmTouchDevice == e.TouchDevice)
                EndPalmEraser();
            if (!suppressed) return false;
            dec.Remove(id);
            inkCanvas.ReleaseTouchCapture(e.TouchDevice);
            if (dec.Count == 0)
            {
                ViewboxFloatingBar.IsHitTestVisible = true;
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            }
            e.Handled = true;
            return true;
        }

        private void PalmEraser_LostTouchCapture(object sender, TouchEventArgs e)
        {
            var contact = _palmContact;
            var device = e.TouchDevice;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (isPalmEraserActive && _palmContact == contact && _palmTouchDevice == device
                    && device.Captured != inkCanvas)
                {
                    dec.Remove(device.Id);
                    _palmContacts.Remove(device.Id);
                    EndPalmEraser();
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
            }), DispatcherPriority.Input);
        }

        private void BeginPalmEraser(Point position, double width, double height)
        {
            palmEraserPreviousEditingMode = inkCanvas.EditingMode;
            _palmPreviousWidth = eraserWidth;
            _palmPreviousStrokeEraser = isUsingStrokesEraser;
            _palmPreviousManipulation = inkCanvas.IsManipulationEnabled;
            // EditingModeChanged is synchronous; publish the logical palm state before switching input mode.
            isPalmEraserActive = true;
            _changingPalmMode = true;
            try
            {
                // 只使用几何擦除器；不能同时让 InkCanvas 内建点擦再次修改笔画。
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
            }
            finally { _changingPalmMode = false; }
            inkCanvas.IsManipulationEnabled = false;
            isUsingStrokesEraser = false;
            eraserWidth = width;
            _palmHeight = height;
            _palmLastPoint = null;
            EnableEraserOverlay();
            if (eraserOverlayCanvas != null) eraserOverlayCanvas.IsHitTestVisible = false;
            EraserOverlay_PointerDown(inkCanvas);
            MovePalmEraser(position, width, height);
        }

        private void MovePalmEraser(Point position, double width, double height)
        {
            if (IsCurrentPageFrozen)
            {
                EndPalmEraser();
                return;
            }
            if (eraserWidth != width || _palmHeight != height)
            {
                eraserWidth = width;
                _palmHeight = height;
                // 尺寸变化只重建命中器，不拆分同一次手掌擦的撤销记录。
                if (hitTester != null)
                {
                    hitTester.StrokeHit -= EraserGeometry_StrokeHit;
                    hitTester.EndHitTesting();
                }
                hitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                hitTester.StrokeHit += EraserGeometry_StrokeHit;
                if (_palmLastPoint.HasValue) hitTester.AddPoint(_palmLastPoint.Value);
                if (eraserFeedback != null)
                {
                    eraserFeedback.Width = width;
                    eraserFeedback.Height = height;
                }
            }
            EraserOverlay_PointerMove(inkCanvas, position);
            _palmLastPoint = position;
        }

        private void EndPalmEraser(bool restoreMode = true)
        {
            if (!isPalmEraserActive) return;
            _changingPalmMode = true;
            try
            {
                isPalmEraserActive = false;
                inkCanvas.LostTouchCapture -= PalmEraser_LostTouchCapture;
                if (_palmTouchDevice != null)
                {
                    dec.Remove(_palmTouchDevice.Id);
                    if (_palmTouchDevice.Captured == inkCanvas) inkCanvas.ReleaseTouchCapture(_palmTouchDevice);
                }
                _palmTouchDevice = null;
                _palmContact = null;
                _palmLastPoint = null;
                DisableEraserOverlay();
                eraserWidth = _palmPreviousWidth;
                isUsingStrokesEraser = _palmPreviousStrokeEraser;
                inkCanvas.IsManipulationEnabled = _palmPreviousManipulation;
                if (restoreMode && inkCanvas.EditingMode == InkCanvasEditingMode.None && !IsCurrentPageFrozen)
                    inkCanvas.EditingMode = palmEraserPreviousEditingMode;
            }
            finally { _changingPalmMode = false; }
            if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
            if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            if (eraserOverlayCanvas != null) eraserOverlayCanvas.IsHitTestVisible = false;
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        internal void ResetTouchCalibrationInput() => ResetPalmEraser();

        private void ResetPalmEraser()
        {
            CancelPalmGroup();
            EndPalmEraser();
            _palmContacts.Clear();
            _palmSuppressedTouches.Clear();
        }
    }
}
