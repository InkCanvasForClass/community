using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private const double MinPenCursorDotDiameterDip = 5.0;

        private enum CanvasPointerCursorSource
        {
            Mouse,
            Touch,
            Pen
        }

        private CanvasPointerCursorSource _lastCanvasPointerSource = CanvasPointerCursorSource.Mouse;

        [DllImport("user32.dll")]
        private static extern IntPtr GetMessageExtraInfo();

        private static bool IsPromotedTouchOrPenMessage()
        {
            long extra = GetMessageExtraInfo().ToInt64();
            return (extra & 0xFFFFFF00L) == 0xFF515700L;
        }

        internal void MarkCanvasPointerSource(bool isMouse, bool isPen = false)
        {
            var next = isMouse
                ? CanvasPointerCursorSource.Mouse
                : (isPen ? CanvasPointerCursorSource.Pen : CanvasPointerCursorSource.Touch);
            if (_lastCanvasPointerSource == next) return;
            _lastCanvasPointerSource = next;

            if (isMouse)
            {
                if (_penCursorDotVisible || _penCursorInContact || _penSystemCursorHidden || _touchCursorDotVisible)
                {
                    _penCursorDotVisible = false;
                    _penCursorInContact = false;
                    _penSystemCursorHidden = false;
                    _touchCursorDotVisible = false;
                    HidePenCursorDotVisual();
                }
            }
            else if (!isPen && (_penCursorDotVisible || _penCursorInContact || _penSystemCursorHidden))
            {
                _penCursorDotVisible = false;
                _penCursorInContact = false;
                _penSystemCursorHidden = false;
                if (!_touchCursorDotVisible)
                    HidePenCursorDotVisual();
            }
            else if (isPen && _touchCursorDotVisible)
            {
                _touchCursorDotVisible = false;
                if (!_penCursorDotVisible)
                    HidePenCursorDotVisual();
            }
            if (inkCanvas != null && IsPenDrawingCursorEligible())
                SetCursorBasedOnEditingMode(inkCanvas);
            UpdateSelectionOverlayHandleVisibility();
        }

        internal void RefreshDrawingCursorSettings()
        {
            if (ResolveStylusCursorMode(Settings) != 0)
            {
                _penCursorDotVisible = false;
                _penCursorInContact = false;
                _penSystemCursorHidden = false;
            }
            if (ResolveTouchCursorMode(Settings) != 1)
            {
                _touchCursorDotVisible = false;
            }
            if (!_penCursorDotVisible && !_touchCursorDotVisible)
                HidePenCursorDotVisual();
            if (inkCanvas != null)
                SetCursorBasedOnEditingMode(inkCanvas);
        }

        private long _lastStylusHoverTick;
        private Point _lastStylusCanvasPoint;
        private bool _hasLastStylusCanvasPoint;
        private double _penCursorDotLastX = double.NaN;
        private double _penCursorDotLastY = double.NaN;

        internal void NoteStylusHoverActivity(Point? canvasPoint = null)
        {
            _lastStylusHoverTick = Environment.TickCount64;
            if (canvasPoint.HasValue && double.IsFinite(canvasPoint.Value.X) && double.IsFinite(canvasPoint.Value.Y))
            {
                _lastStylusCanvasPoint = canvasPoint.Value;
                _hasLastStylusCanvasPoint = true;
            }
        }

        internal bool IsRecentStylusHoverActivity(long windowMs = 400)
            => _lastStylusHoverTick != 0 && Environment.TickCount64 - _lastStylusHoverTick < windowMs;

        internal bool ShouldIgnoreMouseMoveForPenCursor(Point? canvasPoint)
        {
            if (_lastCanvasPointerSource != CanvasPointerCursorSource.Pen)
                return false;
            if (!_penCursorDotVisible && !_penSystemCursorHidden)
                return false;

            // WPF 异步分发的 PreviewMouseMove 中 GetMessageExtraInfo() 可能已被后续消息冲掉，
            // 数位板悬停静止时驱动/系统仍会发出同坐标的提升鼠标消息；短时间窗口内或笔仍在感应区内
            // 且坐标几乎未离开笔尖位置时，不把指针源误切回鼠标，避免圆点与系统箭头来回闪烁。
            if (IsRecentStylusHoverActivity(350))
            {
                if (!canvasPoint.HasValue || !_hasLastStylusCanvasPoint)
                    return true;
                Vector delta = canvasPoint.Value - _lastStylusCanvasPoint;
                if (delta.LengthSquared < 9.0)
                    return true;
            }

            var currentStylus = Stylus.CurrentStylusDevice;
            if (currentStylus != null && !IsTouchStylusDevice(currentStylus)
                && canvasPoint.HasValue && _hasLastStylusCanvasPoint)
            {
                Vector delta = canvasPoint.Value - _lastStylusCanvasPoint;
                if (delta.LengthSquared < 9.0)
                    return true;
            }

            return false;
        }

        private void MainWindow_PreviewMouseMoveForDrawingCursor(object sender, MouseEventArgs e)
        {
            if (e.StylusDevice != null || IsPromotedTouchOrPenMessage()) return;
            Point? canvasPoint = inkCanvas != null ? e.GetPosition(inkCanvas) : null;
            if (ShouldIgnoreMouseMoveForPenCursor(canvasPoint)) return;
            MarkCanvasPointerSource(isMouse: true);
        }

        private void MainWindow_PreviewMouseDownForDrawingCursor(object sender, MouseButtonEventArgs e)
        {
            if (e.StylusDevice != null || IsPromotedTouchOrPenMessage()) return;
            MarkCanvasPointerSource(isMouse: true);
        }

        private readonly HashSet<int> _rawSuppressedWpfPenIds = new HashSet<int>();
        private readonly Dictionary<int, int> _rawFinishingWpfPenUpTimestamps = new Dictionary<int, int>();
        private readonly HashSet<int> _rawWpfOwnedInvertedPenIds = new HashSet<int>();
        private bool _penCursorDotVisible;
        private bool _penCursorInContact;
        private bool _penSystemCursorHidden;
        private bool _touchCursorDotVisible;
        private uint _penCursorDotStyleKey;
        private double _penCursorDotDiameter = MinPenCursorDotDiameterDip;

        internal static double ResolvePenCursorDotDiameter(DrawingAttributes attributes)
        {
            if (attributes == null) return MinPenCursorDotDiameterDip;
            double width = double.IsFinite(attributes.Width) ? attributes.Width : 0;
            double height = double.IsFinite(attributes.Height) ? attributes.Height : 0;
            return Math.Max(MinPenCursorDotDiameterDip, Math.Max(width, height));
        }

        internal static bool ShouldUseBuiltInPenMouseCursor(Settings settings)
            => settings?.Canvas?.MouseCursorType == 2;

        internal static bool ShouldUseCustomMouseCursor(Settings settings, out string path)
        {
            path = settings?.Canvas?.CustomMouseCursorPath ?? string.Empty;
            return settings?.Canvas?.MouseCursorType == 1 && !string.IsNullOrWhiteSpace(path);
        }

        /// <summary>
        /// 解析数位板笔光标类型：0 随笔尖圆点（默认），1 系统指针，2 内置光标，3 自定义光标，4 隐藏光标。
        /// </summary>
        internal static int ResolveStylusCursorMode(Settings settings)
        {
            int raw = settings?.Canvas?.StylusCursorType ?? 0;
            return raw is >= 0 and <= 4 ? raw : 0;
        }

        internal static bool ShouldUseCustomStylusCursor(Settings settings, out string path)
        {
            path = settings?.Canvas?.CustomStylusCursorPath ?? string.Empty;
            return ResolveStylusCursorMode(settings) == 3 && !string.IsNullOrWhiteSpace(path);
        }

        /// <summary>
        /// 解析触摸屏光标类型：0 隐藏光标（默认），1 随笔尖圆点，2 系统指针，3 内置光标，4 自定义光标。
        /// </summary>
        internal static int ResolveTouchCursorMode(Settings settings)
        {
            int raw = settings?.Canvas?.TouchCursorType ?? 0;
            return raw is >= 0 and <= 4 ? raw : 0;
        }

        internal static bool ShouldUseCustomTouchCursor(Settings settings, out string path)
        {
            path = settings?.Canvas?.CustomTouchCursorPath ?? string.Empty;
            return ResolveTouchCursorMode(settings) == 4 && !string.IsNullOrWhiteSpace(path);
        }

        private bool IsRawPenOwnedByWpf()
            => _rawWpfOwnedInvertedPenIds.Count > 0;

        private bool CanRawInputCapturePhysicalPen()
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return false;
            if (!CanRawStackOwnTouchInput()) return false;
            if (!_rawPenInputObserved) return false;
            long lastRawPenTick = _rawLastPenTick;
            if (lastRawPenTick == 0
                || Environment.TickCount64 - lastRawPenTick > 2000)
            {
                return false;
            }
            return _rawPenDeviceHandles.Count > 0
                || (_rawInputUsesHelper && (_rawInputHelperClient?.PenDeviceCount ?? 0) > 0);
        }

        private bool IsPenDrawingCursorEligible()
        {
            if (inkCanvas == null || IsBoardRoamingMode || IsCurrentPageFrozen
                || IsExternalAnnotationActive || IsTransparentHitThrough || _presentationElementSelection)
                return false;
            if (ResolveLogicalInkTool() == LogicalInkTool.Pen)
                return true;
            // 白板/多指模式可能在笔工具下把 EditingMode 压成 None；只要当前仍是
            // 可书写逻辑工具或画布本身保持 Ink，就应继续显示笔尖圆点。
            return inkCanvas.EditingMode == InkCanvasEditingMode.Ink
                && drawingShapeMode == 0 && !isPalmEraserActive;
        }

        private bool IsPointOnCanvasForCursor(Point canvasPoint)
        {
            if (inkCanvas == null || canvasPoint.X < 0 || canvasPoint.Y < 0
                || canvasPoint.X > inkCanvas.ActualWidth || canvasPoint.Y > inkCanvas.ActualHeight)
                return false;
            try
            {
                var windowPoint = inkCanvas.TransformToAncestor(this).Transform(canvasPoint);
                return IsRawCanvasHitPoint(windowPoint);
            }
            catch
            {
                return false;
            }
        }

        private void MainWindow_PreviewStylusDownForDrawingCursor(object sender, StylusDownEventArgs e)
        {
            if (e.StylusDevice == null) return;
            if (IsTouchStylusDevice(e.StylusDevice))
            {
                MarkCanvasPointerSource(isMouse: false, isPen: false);
                return;
            }
            if (e.StylusDevice.Inverted)
            {
                MarkCanvasPointerSource(isMouse: false, isPen: true);
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }
            MarkCanvasPointerSource(isMouse: false, isPen: true);
            Point downPoint = e.GetPosition(inkCanvas);
            NoteStylusHoverActivity(downPoint);
            UpdatePenHoverCursor(downPoint, inContact: true);
        }

        private void MainWindow_PreviewStylusMoveForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice == null) return;
            if (IsTouchStylusDevice(e.StylusDevice))
            {
                MarkCanvasPointerSource(isMouse: false, isPen: false);
                return;
            }
            if (e.StylusDevice.Inverted)
            {
                MarkCanvasPointerSource(isMouse: false, isPen: true);
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }
            MarkCanvasPointerSource(isMouse: false, isPen: true);
            Point movePoint = e.GetPosition(inkCanvas);
            NoteStylusHoverActivity(movePoint);
            UpdatePenHoverCursor(movePoint, inContact: !e.StylusDevice.InAir);
        }

        private void MainWindow_PreviewStylusUpForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice) || e.StylusDevice.Inverted)
                return;
            Point upPoint = e.GetPosition(inkCanvas);
            NotifyEdgeExpandHintExternalRelease(upPoint);
            NoteStylusHoverActivity(upPoint);
            UpdatePenHoverCursor(upPoint, inContact: false);
        }

        private void MainWindow_StylusLeaveForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice != null && IsTouchStylusDevice(e.StylusDevice)) return;
            ClearActivePenDrawingCursor(restoreSystemCursor: true);
        }

        private void MainWindow_PreviewTouchDownForDrawingCursor(object sender, TouchEventArgs e)
        {
            if (e?.TouchDevice == null || inkCanvas == null) return;
            MarkCanvasPointerSource(isMouse: false, isPen: false);
            UpdateTouchCursorDot(e.GetTouchPoint(inkCanvas).Position, active: true);
        }

        private void MainWindow_PreviewTouchMoveForDrawingCursor(object sender, TouchEventArgs e)
        {
            if (e?.TouchDevice == null || inkCanvas == null) return;
            UpdateTouchCursorDot(e.GetTouchPoint(inkCanvas).Position, active: true);
        }

        private void MainWindow_PreviewTouchUpForDrawingCursor(object sender, TouchEventArgs e)
        {
            if (e?.TouchDevice != null && inkCanvas != null)
                NotifyEdgeExpandHintExternalRelease(e.GetTouchPoint(inkCanvas).Position);
            HideTouchCursorDot();
        }

        internal void UpdateTouchCursorDot(Point canvasPoint, bool active)
        {
            if (!active || ResolveTouchCursorMode(Settings) != 1
                || !IsPenDrawingCursorEligible()
                || !IsPointOnCanvasForCursor(canvasPoint))
            {
                HideTouchCursorDot();
                return;
            }
            _touchCursorDotVisible = true;
            ShowPenCursorDot(canvasPoint, isTouch: true);
        }

        internal void HideTouchCursorDot()
        {
            if (!_touchCursorDotVisible) return;
            _touchCursorDotVisible = false;
            if (!_penCursorDotVisible)
                HidePenCursorDotVisual();
        }

        private void UpdatePenHoverCursor(Point canvasPoint, bool inContact)
        {
            if (!IsPenDrawingCursorEligible() || !IsPointOnCanvasForCursor(canvasPoint))
            {
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }

            int stylusMode = ResolveStylusCursorMode(Settings);
            if (stylusMode == 0)
            {
                _penSystemCursorHidden = true;
                if (inContact)
                {
                    _penCursorInContact = true;
                    _penCursorDotVisible = false;
                    HidePenCursorDotVisual();
                }
                else
                {
                    _penCursorInContact = false;
                    ShowPenCursorDot(canvasPoint);
                }
                ApplyPenSystemCursorState();
                return;
            }

            if (stylusMode == 4)
            {
                _penSystemCursorHidden = true;
                _penCursorInContact = inContact;
                _penCursorDotVisible = false;
                HidePenCursorDotVisual();
                ApplyPenSystemCursorState();
                return;
            }

            // 模式 1/2/3（系统指针 / 软件内置 / 自定义光标）：交由 SetCursorBasedOnEditingMode 统一解析。
            _penSystemCursorHidden = false;
            _penCursorInContact = false;
            _penCursorDotVisible = false;
            HidePenCursorDotVisual();
            if (inkCanvas != null)
                SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void ClearActivePenDrawingCursor(bool restoreSystemCursor)
        {
            _penCursorInContact = false;
            _penCursorDotVisible = false;
            _penSystemCursorHidden = false;
            if (!_touchCursorDotVisible)
                HidePenCursorDotVisual();
            if (restoreSystemCursor && inkCanvas != null)
                SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void HidePenCursorDotVisual()
        {
            _penCursorDotLastX = double.NaN;
            _penCursorDotLastY = double.NaN;
            if (PenCursorDot != null)
                PenCursorDot.Visibility = Visibility.Collapsed;
        }

        private void ShowPenCursorDot(Point canvasPoint, bool isTouch = false)
        {
            if (PenCursorDot == null || DrawingCursorLayer == null || PenCursorDotTransform == null
                || inkCanvas == null)
                return;

            var attributes = inkCanvas.DefaultDrawingAttributes;
            double diameter = ResolvePenCursorDotDiameter(attributes);
            Color color = attributes?.Color ?? Colors.Red;
            byte alpha = (byte)Math.Round(color.A * 0.25);
            uint styleKey = ((uint)alpha << 24) | ((uint)color.R << 16)
                | ((uint)color.G << 8) | color.B;
            if ((_penCursorDotStyleKey != styleKey || Math.Abs(_penCursorDotDiameter - diameter) > 0.001)
                || PenCursorDot.Fill == null)
            {
                var fill = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
                fill.Freeze();
                PenCursorDot.Fill = fill;
                PenCursorDot.Width = diameter;
                PenCursorDot.Height = diameter;
                _penCursorDotStyleKey = styleKey;
                _penCursorDotDiameter = diameter;
            }

            Point layerPoint = canvasPoint;
            try
            {
                if (ReferenceEquals(PresentationSource.FromVisual(inkCanvas), PresentationSource.FromVisual(DrawingCursorLayer)))
                {
                    layerPoint = inkCanvas.TransformToVisual(DrawingCursorLayer).Transform(canvasPoint);
                }
                else
                {
                    Point screenPoint = inkCanvas.PointToScreen(canvasPoint);
                    layerPoint = DrawingCursorLayer.PointFromScreen(screenPoint);
                }
            }
            catch
            {
            }
            double targetX = layerPoint.X - diameter * 0.5;
            double targetY = layerPoint.Y - diameter * 0.5;
            if (double.IsNaN(_penCursorDotLastX)
                || Math.Abs(targetX - _penCursorDotLastX) > 0.05
                || Math.Abs(targetY - _penCursorDotLastY) > 0.05)
            {
                PenCursorDotTransform.X = targetX;
                PenCursorDotTransform.Y = targetY;
                _penCursorDotLastX = targetX;
                _penCursorDotLastY = targetY;
            }
            if (PenCursorDot.Visibility != Visibility.Visible)
                PenCursorDot.Visibility = Visibility.Visible;
            if (!isTouch)
                _penCursorDotVisible = true;
        }

        private void ApplyPenSystemCursorState()
        {
            if (inkCanvas == null) return;
            int stylusMode = ResolveStylusCursorMode(Settings);
            if (_penSystemCursorHidden
                && (stylusMode == 4 || _penCursorDotVisible || _penCursorInContact)
                && IsPenDrawingCursorEligible())
            {
                if (!inkCanvas.UseCustomCursor) inkCanvas.UseCustomCursor = true;
                if (!inkCanvas.ForceCursor) inkCanvas.ForceCursor = true;
                if (!ReferenceEquals(inkCanvas.Cursor, Cursors.None)) inkCanvas.Cursor = Cursors.None;
                return;
            }
            _penSystemCursorHidden = false;
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void HandleRawInputPenStylusRouter(StylusEventArgs e)
        {
            if (e?.StylusDevice == null) return;
            int stylusId = e.StylusDevice.Id;
            bool isDown = e.RoutedEvent == Stylus.PreviewStylusDownEvent;
            bool isUp = e.RoutedEvent == Stylus.PreviewStylusUpEvent;

            if (isDown)
            {
                _rawSuppressedWpfPenIds.Remove(stylusId);
                _rawFinishingWpfPenUpTimestamps.Remove(stylusId);
                _rawWpfOwnedInvertedPenIds.Remove(stylusId);
                _rawWpfFallbackPenId = -1;
                _rawWpfFallbackPenSuppressUntilTick = 0;
            }

            if (e.StylusDevice.Inverted)
            {
                if (isDown)
                {
                    _rawWpfOwnedInvertedPenIds.Add(stylusId);
                    CancelActiveRawPenContactForWpfErase();
                    ClearActivePenDrawingCursor(restoreSystemCursor: false);
                }
                else if (isUp)
                {
                    _rawWpfOwnedInvertedPenIds.Remove(stylusId);
                }
                return;
            }

            if (_rawWpfFallbackPenId == stylusId
                && _rawWpfFallbackPenSuppressUntilTick != 0)
            {
                if (isUp)
                {
                    _rawWpfFallbackPenId = -1;
                    _rawWpfFallbackPenSuppressUntilTick = Environment.TickCount64 + 250;
                }
                return;
            }

            if (!CanRawInputCapturePhysicalPen())
            {
                if (isDown)
                {
                    _rawWpfFallbackPenId = stylusId;
                    _rawWpfFallbackPenSuppressUntilTick = long.MaxValue;
                }
                return;
            }

            if (isDown)
            {
                if (!IsRawCanvasEventSource(e.OriginalSource)) return;
                Point windowPoint = e.GetPosition(this);
                if (!IsRawCanvasHitPoint(windowPoint)) return;

                _rawSuppressedWpfPenIds.Add(stylusId);
                _rawWpfSuppressedCount++;
                UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: true);
                e.Handled = true;
                return;
            }

            if (isUp)
            {
                if (!_rawSuppressedWpfPenIds.Remove(stylusId)) return;
                _rawFinishingWpfPenUpTimestamps[stylusId] = e.Timestamp;
                // 保留 PreviewStylusUp 与 StylusUp 冒泡，让 WPF 的 Stylus 输入栈完整复位；
                // 画布自己的 StylusUp 处理器会在入口处按时间戳跳过这笔且不置 e.Handled。
                UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: false);
                return;
            }

            if (_rawSuppressedWpfPenIds.Contains(stylusId))
            {
                UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: true);
                e.Handled = true;
            }
        }

        internal void MarkRawOwnedPenStylusUp(int stylusId, int timestamp)
        {
            _rawSuppressedWpfPenIds.Remove(stylusId);
            _rawFinishingWpfPenUpTimestamps[stylusId] = timestamp;
        }

        internal bool ShouldSkipRawOwnedPenStylusId(int stylusId, int timestamp, bool isUp)
        {
            if (isUp)
            {
                if (_rawSuppressedWpfPenIds.Remove(stylusId))
                {
                    _rawFinishingWpfPenUpTimestamps[stylusId] = timestamp;
                    return true;
                }
                return _rawFinishingWpfPenUpTimestamps.TryGetValue(stylusId, out int upTimestamp)
                    && upTimestamp == timestamp;
            }
            return _rawSuppressedWpfPenIds.Contains(stylusId);
        }

        private bool ShouldSkipRawOwnedPenStylusEvent(StylusEventArgs e, bool isUp)
        {
            if (e?.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice))
                return false;
            if (!ShouldSkipRawOwnedPenStylusId(e.StylusDevice.Id, e.Timestamp, isUp))
                return false;
            // StylusUp 不置 e.Handled，让 WPF 的 StylusLogic.PostProcessInput 正常复位。
            if (!isUp)
                e.Handled = true;
            return true;
        }

        private void CancelActiveRawPenContactForWpfErase()
        {
            List<int> penContacts = null;
            foreach (var pair in _rawContacts)
            {
                if (!pair.Value.IsPen) continue;
                (penContacts ??= new List<int>()).Add(pair.Key);
            }
            if (penContacts == null) return;

            foreach (int stableId in penContacts)
            {
                if (!_rawContacts.TryGetValue(stableId, out var state)) continue;
                state.StrokeActive = false;
                try { CancelPalmTouchPreview(RawStrokeIdBase + stableId); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _rawModelers.Remove(RawStrokeIdBase + stableId);
                _rawWidthEstimators.Remove(RawStrokeIdBase + stableId);
                _rawEstimatorLastTimes.Remove(RawStrokeIdBase + stableId);
                _rawContacts.Remove(stableId);
            }
            EndTouchInkInputIfIdle();
            RestoreRawEditingModeIfIdle();
            UpdateCommittedInkRendering();
        }

        private void ResetPenCursorInteractionState()
        {
            _rawSuppressedWpfPenIds.Clear();
            _rawFinishingWpfPenUpTimestamps.Clear();
            _rawWpfOwnedInvertedPenIds.Clear();
            _rawPenInputObserved = false;
            _rawWpfFallbackPenId = -1;
            _rawWpfFallbackPenSuppressUntilTick = 0;
            _touchCursorDotVisible = false;
            _lastCanvasPointerSource = CanvasPointerCursorSource.Mouse;
            ClearActivePenDrawingCursor(restoreSystemCursor: true);
        }
    }
}
