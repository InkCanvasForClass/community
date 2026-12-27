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
        /// <summary>手掌擦默认长宽比（宽 9 : 高 14，与 TouchSuite 矩形默认一致），无其他尺寸来源时使用。</summary>
        private const double DefaultPalmAspect = 9.0 / 14.0;

        private readonly Dictionary<int, PalmEraserContactTracker> _palmContacts = new();
        private readonly Dictionary<int, double> _palmLockedAreas = new();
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
            => GetPalmEraserRuntimeBlockReason(allowMultiTouchWriting: true) == null;

        /// <summary>
        /// 双指手势与多指手掌擦的冲突仲裁：若当前触点仍处于手掌分组判定窗口且彼此落在
        /// 手掌轮廓内，则先保留给手掌擦；只有分组判定为手指或窗口结束后才允许接手势。
        /// </summary>
        private bool IsPendingPalmGroupGestureContest()
        {
            if (!_palmGroupSavedMode.HasValue) return false;

            EvaluatePalmGroup();
            if (isPalmEraserActive || _palmGroupErasing) return true;
            if (_canvasGestureContacts.Count < 2) return false;

            ApplyPalmGroupSettings(_palmGroupTracker);
            var contacts = _canvasGestureContacts.Values.Take(2).ToArray();
            var first = contacts[0].GetTouchPoint(inkCanvas).Position;
            var second = contacts[1].GetTouchPoint(inkCanvas).Position;
            double width = Math.Max(1, _palmGroupTracker.Width) * Math.Max(1, _palmGroupTracker.Tolerance);
            double height = Math.Max(1, _palmGroupTracker.Height) * Math.Max(1, _palmGroupTracker.Tolerance);
            return Math.Abs(first.X - second.X) <= width
                   && Math.Abs(first.Y - second.Y) <= height
                   && Environment.TickCount64 - _canvasGestureFirstTouchTime
                      < Math.Max(0, _palmGroupTracker.WindowMilliseconds);
        }

        internal string GetPalmEraserRuntimeBlockReason(bool allowMultiTouchWriting = false)
        {
            if (Settings?.Canvas?.EnablePalmEraser != true)
                return "未启用「启用手掌擦」";
            if (IsCurrentPageFrozen)
                return "当前页面已冻结";
            if (_isVideoPresenterSpecialMode)
                return "当前处于视频展台特殊模式";
            if (IsBoardRoamingMode)
                return "当前处于黑板漫游模式";
            if (isSingleFingerDragMode)
                return "当前处于单指拖动画布模式";
            if (drawingShapeMode != 0)
                return "当前正在绘制形状";
            var logicalMode = GetPalmLogicalEditingMode();
            bool palmToolAllowed =
                string.Equals(_currentToolMode, "pen", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentToolMode, "color", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentToolMode, "eraser", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentToolMode, "eraserByStrokes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentToolMode, "select", StringComparison.OrdinalIgnoreCase)
                || logicalMode == InkCanvasEditingMode.Ink
                || logicalMode == InkCanvasEditingMode.EraseByPoint
                || logicalMode == InkCanvasEditingMode.EraseByStroke
                || logicalMode == InkCanvasEditingMode.Select;
            if (!palmToolAllowed)
            {
                string tool = string.IsNullOrEmpty(_currentToolMode) ? "未知" : _currentToolMode;
                string mode = inkCanvas?.EditingMode.ToString() ?? "未知";
                return $"当前不是笔/颜色工具（工具：{tool}，画布：{mode}）";
            }
            bool multiTouchWriting = isInMultiTouchMode || GestureMultiTouchEnabledForCurrentContext;
            if (!allowMultiTouchWriting && multiTouchWriting)
                return "当前处于多指书写模式";
            if (!Settings.Canvas.PalmAreaDetectionEnabled
                && !Settings.Canvas.PalmMultiTouchEnabled)
                return "面积判定和多点判定都已关闭";
            if (allowMultiTouchWriting && multiTouchWriting
                && !Settings.Canvas.PalmAreaDetectionEnabled)
                return "多指书写下需开启面积判定才能手掌擦";
            return null;
        }

        private bool UpdatePalmContact(PalmEraserContactTracker contact, double width, double height,
            double pressure01, ref double lockedArea, out double eraserW, out double eraserH,
            string source = "WPF")
        {
            eraserW = eraserH = 0;
            var advanced = Settings.Advanced;
            bool nib = Settings.Startup.IsEnableNibMode;
            double threshold = ResolvePalmThresholdWidth(source);
            double sizeFactor = (nib ? advanced.NibModeBoundsWidthEraserSize : advanced.FingerModeBoundsWidthEraserSize)
                * (advanced.IsSpecialScreen ? advanced.TouchMultiplier : 1);
            var measurement = ResolvePalmCalibrationMeasurement(source);
            if (TouchCalibrationPolicy.TryResolve(measurement, advanced.TouchCalibration?.SizeAdjustment ?? 1, 1,
                out _, out var calibratedScale))
            {
                sizeFactor = calibratedScale;
            }

            if (!contact.Update(width, height, threshold, sizeFactor, isEraserCircleShape,
                    out _, out _, Settings.Canvas.PalmSmoothJitter))
                return false;

            double contactWidth = contact.MedianWidth;
            double contactHeight = contact.MedianHeight;
            if (!(contactWidth > 0) || !(contactHeight > 0)) return false;

            var canvas = Settings.Canvas;
            GetCalibratedPalmBounds(source, out double palmWidth, out double palmHeight);
            double gain = ResolvePalmPressureGain(pressure01);
            double area = PalmEraserSizePolicy.ResolveArea(
                contactWidth, contactHeight,
                palmWidth, palmHeight,
                measurement?.PalmArea ?? 0,
                canvas.PalmFollowSize,
                canvas.PalmSizeLimit,
                gain,
                canvas.PalmSizeMultiplier);
            if (!(area > 0)) return false;

            if (canvas.PalmLockSize)
            {
                lockedArea = Math.Max(lockedArea, area);
                area = lockedArea;
            }
            else
            {
                lockedArea = 0;
            }

            double aspect = ResolvePalmAspect(contactWidth, contactHeight, palmWidth, palmHeight);
            if (!(aspect > 0) || !double.IsFinite(aspect)) aspect = DefaultPalmAspect;

            (double sizeW, double sizeH) = PalmEraserSizePolicy.ResolveDimensions(
                area, aspect, isEraserCircleShape);
            if (!(sizeW > 0) || !(sizeH > 0)) return false;
            eraserW = sizeW;
            eraserH = sizeH;
            return true;
        }

        private double ResolvePalmAspect(
            double contactWidth, double contactHeight,
            double palmWidth, double palmHeight)
        {
            var canvas = Settings.Canvas;
            string source = canvas.PalmAspectSource ?? "Custom";
            if (string.Equals(source, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                double customW = canvas.PalmAspectW;
                double customH = canvas.PalmAspectH;
                if (customW > 0 && customH > 0)
                    return customW / customH;
            }
            else if (string.Equals(source, "Trace", StringComparison.OrdinalIgnoreCase)
                     && palmWidth > 0 && palmHeight > 0)
            {
                return palmWidth / palmHeight;
            }
            else if (string.Equals(source, "Contact", StringComparison.OrdinalIgnoreCase)
                     && contactWidth > 0 && contactHeight > 0)
            {
                return contactWidth / contactHeight;
            }

            if (palmWidth > 0 && palmHeight > 0)
                return palmWidth / palmHeight;
            return DefaultPalmAspect;
        }

        /// <summary>
        /// 按输入来源取可用的校准测量。v2 的 Raw/WPF 尺寸比例不同，不做跨来源回退；
        /// 显示环境不匹配则视为无效。
        /// </summary>
        private TouchCalibrationMeasurement ResolvePalmCalibrationMeasurement(string source)
        {
            var record = Settings.Advanced.TouchCalibration;
            if (record?.IsValid() != true) return null;

            string preferred = string.IsNullOrEmpty(source) ? "WPF" : source;
            var measurement = record.ResolveMeasurement(preferred);
            return measurement != null && MatchesCurrentDisplay(measurement) ? measurement : null;
        }

        private bool MatchesCurrentDisplay(TouchCalibrationMeasurement measurement)
        {
            if (measurement?.Environment == null) return false;
            return measurement.Environment.Matches(
                TouchCalibrationDisplay.Capture(this, measurement.Source ?? "WPF"));
        }

        private void GetCalibratedPalmBounds(string source, out double width, out double height)
        {
            var record = Settings.Advanced.TouchCalibration;
            var measurement = ResolvePalmCalibrationMeasurement(source);
            if (measurement != null && record != null)
            {
                double adjust = Math.Sqrt(Math.Clamp(record.SizeAdjustment, 0.5, 2.0));
                width = record.OutlineWidth * adjust;
                height = record.OutlineHeight * adjust;
                return;
            }
            width = height = 0;
        }

        private double ResolvePalmPressureGain(double pressure01)
        {
            var canvas = Settings.Canvas;
            if (!canvas.PalmPressureEnabled) return 1;

            double p = double.IsFinite(pressure01) ? Math.Clamp(pressure01, 0, 1) : 0.5;
            double threshold = Math.Clamp(canvas.PalmPressureThreshold, 0, 1);
            double max = Math.Clamp(canvas.PalmPressureMaxGain, 1, 3);
            if (max <= 1) return 1;
            double min = 1 / max;
            if (threshold <= 0) return 1 + p * (max - 1);
            if (p < threshold) return min + (1 - min) * (p / threshold);
            if (threshold >= 1) return 1;
            return 1 + (p - threshold) / (1 - threshold) * (max - 1);
        }

        /// <summary>手掌判定阈值（接触宽度，DIP）：按手指~手掌面积的比例换算。</summary>
        private double ResolvePalmThresholdWidth(string source = "WPF")
        {
            var advanced = Settings.Advanced;
            double ratio = Math.Clamp(Settings.Canvas.PalmAreaThresholdRatio, 0, 1);
            var measurement = ResolvePalmCalibrationMeasurement(source);
            if (measurement?.HasAreas == true)
            {
                double area = measurement.FingerArea + (measurement.PalmArea - measurement.FingerArea) * ratio;
                return Math.Sqrt(area);
            }

            bool nib = Settings.Startup.IsEnableNibMode;
            double factor = nib ? advanced.NibModeBoundsWidthThresholdValue : advanced.FingerModeBoundsWidthThresholdValue;
            return Math.Max(BoundsWidth, BoundsWidth * factor * (2 + ratio));
        }

        /// <summary>
        /// 多点判手掌的公共参数。设置页可独立开关面积/多点两条路线，
        /// 手掌宽高优先取触摸校准结果，未校准时用一个保守的默认手掌尺寸。
        /// </summary>
        private void ApplyPalmGroupSettings(PalmContactGroupTracker tracker, string source = "WPF")
        {
            if (tracker == null) return;
            var canvas = Settings.Canvas;
            tracker.MinimumContacts = Math.Clamp(canvas.PalmMultiTouchMinimumContacts, 2, 5);
            tracker.WindowMilliseconds = Math.Clamp(canvas.PalmMultiTouchWindowMs, 0, 1000);
            tracker.Tolerance = Math.Clamp(canvas.PalmMultiTouchTolerance, 1, 2);
            GetPalmGroupBounds(source, out double width, out double height);
            tracker.Width = width;
            tracker.Height = height;
        }

        private void GetPalmGroupBounds(string source, out double width, out double height)
        {
            var record = Settings.Advanced.TouchCalibration;
            var measurement = ResolvePalmCalibrationMeasurement(source);
            if (measurement != null && record != null)
            {
                width = record.OutlineWidth;
                height = record.OutlineHeight;
                return;
            }

            // 未标定手掌尺寸：按手指模式笔宽推一个手掌大小的占位值，
            // 保证多点判定仍可用，擦除区不会退化成手指大小。
            double fallback = Math.Max(BoundsWidth * 6, 96);
            width = fallback;
            height = fallback;
        }

        private bool TryGetPalmGroupEraserSize(out double width, out double height, string source = "WPF")
        {
            width = height = 0;
            GetCalibratedPalmBounds(source, out double palmWidth, out double palmHeight);
            if (!(palmWidth > 0) || !(palmHeight > 0))
                GetPalmGroupBounds(source, out palmWidth, out palmHeight);
            if (!(palmWidth > 0) || !(palmHeight > 0))
                return false;

            var measurement = ResolvePalmCalibrationMeasurement(source);
            double pressureGain = ResolvePalmPressureGain(0.5);
            double area = PalmEraserSizePolicy.ResolveArea(
                1, 1,
                palmWidth, palmHeight,
                measurement?.PalmArea ?? 0,
                followSize: false,
                sizeLimit: 0,
                pressureGain,
                Settings.Canvas.PalmSizeMultiplier);
            double aspect = ResolvePalmAspect(0, 0, palmWidth, palmHeight);
            (width, height) = PalmEraserSizePolicy.ResolveDimensions(
                area, aspect, isEraserCircleShape);
            return width > 0 && height > 0;
        }

        private bool TryHandlePalmTouch(TouchEventArgs e, bool down)
        {
            int id = e.TouchDevice.Id;
            if (TryHandlePalmGroupTouch(e, down)) return true;
            if (isPalmEraserActive)
            {
                if (!CanStartPalmEraser())
                {
                    EndPalmEraser();
                }
                else if (_palmTouchDevice == e.TouchDevice)
                {
                    var point = e.GetTouchPoint(inkCanvas);
                    double activeLocked = _palmLockedAreas.TryGetValue(id, out var lockedValue) ? lockedValue : 0;
                    if (UpdatePalmContact(_palmContact, point.Bounds.Width, point.Bounds.Height,
                            0.5, ref activeLocked, out var w, out var h))
                    {
                        _palmLockedAreas[id] = activeLocked;
                        MovePalmEraser(point.Position, w, h);
                    }
                    _palmSuppressedTouches.Add(id);
                    e.Handled = true;
                    return true;
                }
                else if (_palmSuppressedTouches.Contains(id) || !MultiTouchWritingEnabled)
                {
                    _palmSuppressedTouches.Add(id);
                    e.Handled = true;
                    return true;
                }
                // 多指书写：其他触点继续参与面积判定；普通手指会返回 false 并各自落笔。
            }
            else if (_palmSuppressedTouches.Contains(id))
            {
                e.Handled = true;
                return true;
            }
            if (!CanStartPalmEraser() || !Settings.Canvas.PalmAreaDetectionEnabled
                || (!down && !dec.Contains(id))
                || (_pluginCanvasGestureHandler != null && dec.Count > 1)
                || (!down && dec.Count > 1))
                return false;

            if (!_palmContacts.TryGetValue(id, out var contact))
            {
                contact = new PalmEraserContactTracker();
                _palmContacts[id] = contact;
            }
            var touch = e.GetTouchPoint(inkCanvas);
            double locked = 0;
            if (!UpdatePalmContact(contact, touch.Bounds.Width, touch.Bounds.Height,
                    0.5, ref locked, out var width, out var height))
                return false;
            _palmLockedAreas[id] = locked;

            // 接触由书写升级为手掌时，丢弃尚未提交的预览，不删除已有干墨。
            CancelPalmTouchPreview(id);
            _palmSuppressedTouches.Add(id);
            if (!isPalmEraserActive)
            {
                _palmTouchDevice = e.TouchDevice;
                _palmContact = contact;
                BeginPalmEraser(touch.Position, width, height);
                inkCanvas.LostTouchCapture += PalmEraser_LostTouchCapture;
                inkCanvas.CaptureTouch(e.TouchDevice);
            }
            else
            {
                // 已有一只手在擦：第二根手掌触点只抑制自身笔画，不能替换当前擦除驱动触点。
                inkCanvas.CaptureTouch(e.TouchDevice);
            }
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

            if (MultiTouchWritingEnabled
                || !Settings.Canvas.PalmMultiTouchEnabled || !CanStartPalmEraser()) return false;
            if (_pluginCanvasGestureHandler != null) return false;
            var point = e.GetTouchPoint(inkCanvas).Position;
            if (down)
            {
                if (!_palmGroupSavedMode.HasValue)
                {
                    _palmGroupSavedMode = inkCanvas.EditingMode;
                    _palmGroupSavedManipulation = inkCanvas.IsManipulationEnabled;
                    _changingPalmMode = true;
                    try { inkCanvas.EditingMode = InkCanvasEditingMode.None; }
                    finally { _changingPalmMode = false; }
                    inkCanvas.IsManipulationEnabled = false;
                }
                ApplyPalmGroupSettings(_palmGroupTracker);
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
            if (!_palmGroupSavedMode.HasValue) return;
            if (MultiTouchWritingEnabled
                || !CanStartPalmEraser() || !Settings.Canvas.PalmMultiTouchEnabled)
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
            if (!TryGetPalmGroupEraserSize(out var width, out var height)) return;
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
            SyncEraserOverlayForCurrentEditingMode();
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
            SyncDirectCompositionLiveStrokes();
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
            _palmLockedAreas.Remove(id);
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
            if (eraserOverlayCanvas != null)
            {
                eraserOverlayCanvas.IsHitTestVisible = false;
                // ScreenChromeWindow 是 WS_EX_LAYERED 分层窗，必须把背景设为 alpha=0 才真正穿透。
                eraserOverlayCanvas.Background = System.Windows.Media.Brushes.Transparent;
            }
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
                // 非 GPU 实时透明擦除路径才需要重建 WPF 增量命中器；
                // GPU 实时擦除路径直接记录逐点尺寸，抬手时统一截断。
                if (!_geometryEraserUsesLiveGpu)
                {
                    if (hitTester != null)
                    {
                        hitTester.StrokeHit -= EraserGeometry_StrokeHit;
                        hitTester.EndHitTesting();
                    }
                    hitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                    hitTester.StrokeHit += EraserGeometry_StrokeHit;
                    if (_palmLastPoint.HasValue) hitTester.AddPoint(_palmLastPoint.Value);
                }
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
            bool keepTouchWritingState = HasActiveTouchInkStroke();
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
                if (!keepTouchWritingState)
                {
                    if (_hasStoredInkCanvasManipulationStateForTouchInk)
                    {
                        inkCanvas.IsManipulationEnabled = _isInkCanvasManipulationEnabledBeforeTouchInk;
                        _hasStoredInkCanvasManipulationStateForTouchInk = false;
                    }
                    else
                    {
                        inkCanvas.IsManipulationEnabled = _palmPreviousManipulation;
                    }
                    if (restoreMode && inkCanvas.EditingMode == InkCanvasEditingMode.None && !IsCurrentPageFrozen)
                    {
                        InkCanvasEditingMode restore = palmEraserPreviousEditingMode;
                        if (restore == InkCanvasEditingMode.None && MultiTouchWritingEnabled
                            && lastInkCanvasEditingMode != InkCanvasEditingMode.None
                            && lastInkCanvasEditingMode != InkCanvasEditingMode.EraseByPoint
                            && lastInkCanvasEditingMode != InkCanvasEditingMode.EraseByStroke
                            && lastInkCanvasEditingMode != InkCanvasEditingMode.Select)
                            restore = lastInkCanvasEditingMode;
                        if (restore != InkCanvasEditingMode.None)
                            inkCanvas.EditingMode = restore;
                    }
                }
            }
            finally { _changingPalmMode = false; }
            if (!keepTouchWritingState)
            {
                if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            }
            // 手掌擦期间借用了橡皮覆盖层的命中控制并调用过 DisableEraserOverlay。
            // 恢复工具模式时 _changingPalmMode 让 EditingModeChanged 提前返回，因此这里必须
            // 主动按最终模式重新同步覆盖层；否则后续线擦会绕过预览直接交给 WPF 原生擦除。
            SyncEraserOverlayForCurrentEditingMode();
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        private bool HasActiveTouchInkStroke()
            => (_activeTouchStrokeIds?.Count ?? 0) > 0
               || (_activeRealtimeTouchStrokeIds?.Count ?? 0) > 0;

        internal void ResetTouchCalibrationInput() => ResetPalmEraser();

        private void ResetPalmEraser()
        {
            CancelPalmGroup();
            EndPalmEraser();
            _palmContacts.Clear();
            _palmLockedAreas.Clear();
            _palmSuppressedTouches.Clear();
        }
    }
}
