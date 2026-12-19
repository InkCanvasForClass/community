using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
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

        private readonly HashSet<int> _rawSuppressedWpfPenIds = new HashSet<int>();
        private readonly HashSet<int> _rawWpfOwnedInvertedPenIds = new HashSet<int>();
        private bool _penCursorDotVisible;
        private bool _penCursorInContact;
        private bool _penSystemCursorHidden;
        private uint _penCursorDotStyleKey;
        private double _penCursorDotDiameter = MinPenCursorDotDiameterDip;

        internal static double ResolvePenCursorDotDiameter(DrawingAttributes attributes)
        {
            if (attributes == null) return MinPenCursorDotDiameterDip;
            double width = double.IsFinite(attributes.Width) ? attributes.Width : 0;
            double height = double.IsFinite(attributes.Height) ? attributes.Height : 0;
            return Math.Max(MinPenCursorDotDiameterDip, Math.Max(width, height));
        }

        internal static bool ShouldUseCustomMouseCursor(Settings settings, out string path)
        {
            path = settings?.Canvas?.CustomMouseCursorPath ?? string.Empty;
            return settings?.Canvas?.MouseCursorType == 1 && !string.IsNullOrWhiteSpace(path);
        }

        private bool IsRawPenOwnedByWpf()
            => _rawWpfOwnedInvertedPenIds.Count > 0;

        private bool CanRawInputCapturePhysicalPen()
        {
            if (!_rawInputInitialized || !IsRawInputStackEnabled) return false;
            if (!CanRawStackOwnTouchInput()) return false;
            return _rawPenDeviceHandles.Count > 0
                || (_rawInputUsesHelper && (_rawInputHelperClient?.PenDeviceCount ?? 0) > 0);
        }

        private bool IsPenDrawingCursorEligible()
        {
            if (inkCanvas == null || IsBoardRoamingMode || IsCurrentPageFrozen
                || IsExternalAnnotationActive || _presentationElementSelection)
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
            if (e.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice))
                return;
            if (e.StylusDevice.Inverted)
            {
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }
            UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: true);
        }

        private void MainWindow_PreviewStylusMoveForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice)) return;
            if (e.StylusDevice.Inverted)
            {
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }
            UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: !e.StylusDevice.InAir);
        }

        private void MainWindow_PreviewStylusUpForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice) || e.StylusDevice.Inverted)
                return;
            UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: false);
        }

        private void MainWindow_StylusLeaveForDrawingCursor(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice != null && IsTouchStylusDevice(e.StylusDevice)) return;
            ClearActivePenDrawingCursor(restoreSystemCursor: true);
        }

        private void UpdatePenHoverCursor(Point canvasPoint, bool inContact)
        {
            if (!IsPenDrawingCursorEligible() || !IsPointOnCanvasForCursor(canvasPoint))
            {
                ClearActivePenDrawingCursor(restoreSystemCursor: true);
                return;
            }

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
        }

        private void ClearActivePenDrawingCursor(bool restoreSystemCursor)
        {
            _penCursorInContact = false;
            _penCursorDotVisible = false;
            _penSystemCursorHidden = false;
            HidePenCursorDotVisual();
            if (restoreSystemCursor && inkCanvas != null)
                SetCursorBasedOnEditingMode(inkCanvas);
        }

        private void HidePenCursorDotVisual()
        {
            if (PenCursorDot != null)
                PenCursorDot.Visibility = Visibility.Collapsed;
        }

        private void ShowPenCursorDot(Point canvasPoint)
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
                layerPoint = inkCanvas.TransformToAncestor(DrawingCursorLayer).Transform(canvasPoint);
            }
            catch
            {
            }
            PenCursorDotTransform.X = layerPoint.X - diameter * 0.5;
            PenCursorDotTransform.Y = layerPoint.Y - diameter * 0.5;
            PenCursorDot.Visibility = Visibility.Visible;
            _penCursorDotVisible = true;
        }

        private void ApplyPenSystemCursorState()
        {
            if (inkCanvas == null) return;
            if (_penSystemCursorHidden && (_penCursorDotVisible || _penCursorInContact)
                && IsPenDrawingCursorEligible())
            {
                inkCanvas.UseCustomCursor = true;
                inkCanvas.ForceCursor = true;
                inkCanvas.Cursor = Cursors.None;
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
                _rawWpfOwnedInvertedPenIds.Remove(stylusId);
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

            if (!CanRawInputCapturePhysicalPen()) return;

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
                if (!_rawSuppressedWpfPenIds.Contains(stylusId)) return;
                // 保留 StylusUp 冒泡，让 WPF 的 Stylus 输入栈完整复位；
                // 画布自己的 StylusUp 处理器会在入口处跳过这笔。
                UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: false);
                return;
            }

            if (_rawSuppressedWpfPenIds.Contains(stylusId))
            {
                UpdatePenHoverCursor(e.GetPosition(inkCanvas), inContact: true);
                e.Handled = true;
            }
        }

        private bool ShouldSkipRawOwnedPenStylusEvent(StylusEventArgs e, bool isUp)
        {
            if (e?.StylusDevice == null || IsTouchStylusDevice(e.StylusDevice))
                return false;
            int stylusId = e.StylusDevice.Id;
            if (!_rawSuppressedWpfPenIds.Contains(stylusId))
                return false;
            if (isUp)
                _rawSuppressedWpfPenIds.Remove(stylusId);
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
                _rawContacts.Remove(stableId);
            }
            EndTouchInkInputIfIdle();
            RestoreRawEditingModeIfIdle();
            UpdateCommittedInkRendering();
        }

        private void ResetPenCursorInteractionState()
        {
            _rawSuppressedWpfPenIds.Clear();
            _rawWpfOwnedInvertedPenIds.Clear();
            ClearActivePenDrawingCursor(restoreSystemCursor: true);
        }
    }
}
