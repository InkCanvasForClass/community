using Ink_Canvas.Plugins;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private PresentationSourceDescriptor _annotationPresentation;
        private DispatcherTimer _annotationTimer;
        private bool _hasAnnotationSnapshot;
        private string _lastTool, _lastColor, _lastBrushKind, _lastTip, _lastEraserShape;
        private double _lastWidth, _lastHeight, _lastOpacity, _lastVelocityMix, _lastMinDistanceScale, _lastFadeDelay, _lastFadeSpeed, _lastEraserWidth;
        private bool _lastPressure, _lastHighlighterOverlap, _lastFadeEnabled, _lastSmoothing, _lastFrozen;
        private int _lastInkStyle, _lastSmoothingQuality;
        private bool _annotationFrozen;
        private bool _annotationCanvasHitTest;
        private Visibility _annotationCanvasVisibility;
        private Brush _annotationBackground;
        private double _annotationOpacity;
        private Visibility _annotationCover;
        private bool _annotationUndo, _annotationRedo;
        private bool IsExternalAnnotationActive => _annotationPresentation != null && !IsWhiteboardMode;

        private void AttachPresentationAnnotation(PresentationSourceDescriptor source)
        {
            if (!source.SupportsExternalAnnotation) return;
            _annotationPresentation = source;
            _annotationCanvasHitTest = inkCanvas.IsHitTestVisible;
            _annotationCanvasVisibility = inkCanvas.Visibility;
            _annotationBackground = GridTransparencyFakeBackground.Background;
            _annotationOpacity = GridTransparencyFakeBackground.Opacity;
            _annotationCover = GridBackgroundCoverHolder.Visibility;
            _hasAnnotationSnapshot = false;
            _annotationUndo = IsUndoEnabled;
            _annotationRedo = IsRedoEnabled;
            AbortAllActiveTouchInputs();
            inkCanvas.Select(new System.Windows.Ink.StrokeCollection());
            inkCanvas.ReleaseMouseCapture();
            inkCanvas.ReleaseAllTouchCaptures();
            _annotationTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input,
                (s, e) => SyncPresentationAnnotation(), Dispatcher);
            SyncPresentationAnnotation();
            SyncWinRTInkPipelineWithLogicalTool();
        }

        private void ApplyPresentationAnnotationRouting()
        {
            if (!IsExternalAnnotationActive) return;
            DisableEraserOverlay();
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsHitTestVisible = false;
            inkCanvas.Visibility = Visibility.Collapsed;
            GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
            GridTransparencyFakeBackground.Background = Brushes.Transparent;
            GridTransparencyFakeBackground.Opacity = 0;
            GridBackgroundCoverHolder.Visibility = Visibility.Collapsed;
            SetTransparentHitThrough();
        }

        private void SyncPresentationAnnotation()
        {
            if (!IsExternalAnnotationActive) return;
            ApplyPresentationAnnotationRouting();
            var status = _annotationPresentation.AnnotationStatus;
            var wasFrozen = _annotationFrozen;
            var couldUndo = IsUndoEnabled;
            var couldRedo = IsRedoEnabled;
            if (status != null) _annotationFrozen = status.Frozen;
            IsUndoEnabled = status?.CanUndo == true && !_annotationFrozen;
            IsRedoEnabled = status?.CanRedo == true && !_annotationFrozen;
            if (wasFrozen != _annotationFrozen) UpdateInkFreezeButtonState();
            if (couldUndo != IsUndoEnabled || couldRedo != IsRedoEnabled)
                RaisePluginEvent(PluginUndoRedoStateChanged, IsUndoEnabled, IsRedoEnabled, nameof(PluginUndoRedoStateChanged));
            var attributes = inkCanvas.DefaultDrawingAttributes;
            var color = attributes.Color;
            var tool = _currentToolMode == "select" ? "select" :
                _currentToolMode == "eraser" ? "eraser" :
                _currentToolMode == "eraserByStrokes" ? "stroke-eraser" :
                _currentToolMode == "pen" || _currentToolMode == "color" ? "pen" : "play";
            var colorHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            var width = attributes.Width;
            var height = attributes.Height;
            var opacity = color.A / 255.0;
            var pressure = !Settings.Canvas.DisablePressure && !attributes.IgnorePressure;
            var brushKind = penType == 2 ? "laser" : penType == 1 ? "highlighter" : "pen";
            var tip = attributes.StylusTip == System.Windows.Ink.StylusTip.Rectangle ? "rectangle" : "ellipse";
            var inkStyle = Settings.Canvas.DisablePressure ? 2 : Settings.Canvas.InkStyle;
            var velocityMix = Settings.Canvas.VelocityBrushTipMix;
            var minDistanceScale = Settings.Canvas.RealtimeBrushTipMinDistanceScale;
            var highlighterOverlap = Settings.Canvas.HighlighterOverlapEnabled;
            var fadeEnabled = penType == 2 && Settings.Canvas.EnableInkFade;
            var fadeDelay = Settings.Canvas.InkFadeTime;
            var fadeSpeed = Settings.Canvas.InkFadeSpeedMultiplier;
            var smoothing = Settings.Canvas.UseAsyncInkSmoothing;
            var smoothingQuality = Settings.Canvas.InkSmoothingQuality;
            var eWidth = eraserWidth;
            var eShape = isEraserCircleShape ? "circle" : "rectangle";
            var frozen = _annotationFrozen;

            if (_hasAnnotationSnapshot
                && tool == _lastTool
                && colorHex == _lastColor
                && width == _lastWidth
                && height == _lastHeight
                && opacity == _lastOpacity
                && pressure == _lastPressure
                && brushKind == _lastBrushKind
                && tip == _lastTip
                && inkStyle == _lastInkStyle
                && velocityMix == _lastVelocityMix
                && minDistanceScale == _lastMinDistanceScale
                && highlighterOverlap == _lastHighlighterOverlap
                && fadeEnabled == _lastFadeEnabled
                && fadeDelay == _lastFadeDelay
                && fadeSpeed == _lastFadeSpeed
                && smoothing == _lastSmoothing
                && smoothingQuality == _lastSmoothingQuality
                && eWidth == _lastEraserWidth
                && eShape == _lastEraserShape
                && frozen == _lastFrozen)
                return;

            var state = new PresentationAnnotationState
            {
                Tool = tool,
                Color = colorHex,
                Width = width,
                Height = height,
                Opacity = opacity,
                Pressure = pressure,
                BrushKind = brushKind,
                Tip = tip,
                InkStyle = inkStyle,
                VelocityMix = velocityMix,
                MinDistanceScale = minDistanceScale,
                HighlighterOverlap = highlighterOverlap,
                FadeEnabled = fadeEnabled,
                FadeDelay = fadeDelay,
                FadeSpeed = fadeSpeed,
                Smoothing = smoothing,
                SmoothingQuality = smoothingQuality,
                EraserWidth = eWidth,
                EraserShape = eShape,
                Frozen = frozen
            };
            try
            {
                _annotationPresentation.AnnotationStateChanged?.Invoke(state);
                _lastTool = tool;
                _lastColor = colorHex;
                _lastWidth = width;
                _lastHeight = height;
                _lastOpacity = opacity;
                _lastPressure = pressure;
                _lastBrushKind = brushKind;
                _lastTip = tip;
                _lastInkStyle = inkStyle;
                _lastVelocityMix = velocityMix;
                _lastMinDistanceScale = minDistanceScale;
                _lastHighlighterOverlap = highlighterOverlap;
                _lastFadeEnabled = fadeEnabled;
                _lastFadeDelay = fadeDelay;
                _lastFadeSpeed = fadeSpeed;
                _lastSmoothing = smoothing;
                _lastSmoothingQuality = smoothingQuality;
                _lastEraserWidth = eWidth;
                _lastEraserShape = eShape;
                _lastFrozen = frozen;
                _hasAnnotationSnapshot = true;
            }
            catch (Exception ex) { Helpers.LogHelper.WriteLogToFile($"外部批注同步失败: {ex}"); }
            SyncWinRTInkPipelineWithLogicalTool();
        }

        private bool TryPresentationAnnotationCommand(string command)
        {
            if (!IsExternalAnnotationActive) return false;
            if (!_annotationFrozen) _annotationPresentation.AnnotationCommand?.Invoke(command);
            return true;
        }

        private void DetachPresentationAnnotation()
        {
            if (_annotationPresentation == null) return;
            _annotationTimer?.Stop();
            _annotationTimer = null;
            var wasOnBoard = IsWhiteboardMode;
            _annotationPresentation = null;
            _hasAnnotationSnapshot = false;
            _annotationFrozen = false;
            if (wasOnBoard) return;
            SetTransparentNotHitThrough();
            inkCanvas.IsHitTestVisible = _annotationCanvasHitTest;
            inkCanvas.Visibility = _annotationCanvasVisibility;
            GridTransparencyFakeBackground.Background = _annotationBackground;
            GridTransparencyFakeBackground.Opacity = _annotationOpacity;
            GridBackgroundCoverHolder.Visibility = _annotationCover;
            IsUndoEnabled = _annotationUndo;
            IsRedoEnabled = _annotationRedo;
            UpdateCurrentToolMode("cursor");
            SetCurrentToolMode(InkCanvasEditingMode.None);
            ApplyCursorInputRouting();
        }
    }
}
