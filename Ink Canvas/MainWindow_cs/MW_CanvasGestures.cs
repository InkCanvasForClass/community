using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private readonly Dictionary<int, TouchDevice> _canvasGestureContacts = new();
        private readonly HashSet<int> _canvasGestureCanceledContacts = new();
        private bool _canvasGestureOwnsTouchInput;
        private bool _canvasGestureIgnoreManipulation;
        private bool _changingCanvasGestureMode;
        private bool _changingCanvasGestureCapture;
        private bool _isApplyingCanvasGesture;
        private bool _canvasGestureInputEventsAttached;
        private InkCanvasEditingMode? _canvasGestureSavedMode;
        private bool _canvasGestureSavedManipulation;
        private int _canvasGestureMode;
        private int _canvasGesturePageIndex;
        private long _canvasGestureFirstTouchTime;
        private int _canvasGestureFirstContactId = -1;
        private int _canvasGestureSecondContactId = -1;
        private Point _canvasGestureFirstPoint;
        private Point _canvasGestureSecondPoint;
        private Matrix _canvasGestureAppliedMatrix = Matrix.Identity;
        private double _canvasGestureAppliedScale = 1;
        private StrokeCollection _canvasGestureSelectedStrokes;
        private Dictionary<Stroke, StylusPointCollection> _canvasGestureStrokePoints;
        private Dictionary<Stroke, DrawingAttributes> _canvasGestureDrawingAttributes;
        private Dictionary<FilledGlyphStroke, Geometry> _canvasGestureGeometries;
        private Dictionary<UIElement, Transform> _canvasGestureElementTransforms;
        private HashSet<Stroke> _canvasGestureShapeStartStrokes;

        // 缩放预览：手势期间逐帧改 DrawingAttributes.Width/Height 会让 InkPresenter
        // 对每条笔迹重新光栅化，极其卡顿。改为逐帧只更新 StylusTipTransform
        // （渲染上等价于笔尖整体等比放大/缩小），手势结束时再一次性写回真实笔宽。
        private Dictionary<Stroke, Matrix> _gestureTipBaselines = new();
        private double _gestureTipScaleX = 1;
        private double _gestureTipScaleY = 1;
        private bool _gestureTipPreviewActive;
        private bool _externalCanvasGestureHistoryActive;
        private UIElement _canvasGestureDeferredTarget;
        private Transform _canvasGestureDeferredOriginalTransform;
        private CacheMode _canvasGestureDeferredOriginalCacheMode;
        private Matrix _canvasGestureDeferredMatrix = Matrix.Identity;
        private bool _canvasGestureDeferredActive;
        private bool _canvasGestureDeferredGpuOnly;
        private bool _canvasGestureCompactAffineHistory;
        private bool _deferStrokeInitialHistoryForCompactAffine;
        private HashSet<Stroke> _deferredStrokeInitialHistory =
            new(ReferenceEqualityComparer.Instance);
        private HashSet<Stroke> DeferredStrokeInitialHistory =>
            _deferredStrokeInitialHistory ??=
                new HashSet<Stroke>(ReferenceEqualityComparer.Instance);
        private CompactAffineGestureHistory _canvasGestureCommittedAffine;
        private long _zoomDiagDeferredSession;
        private long _zoomDiagDeferredUpdates;
        private string _canvasGestureDiagSource = "unknown";

        private sealed class CompactAffineGestureHistory
        {
            internal Matrix Matrix;
            internal List<Stroke> Strokes;
        }

        private bool IsCanvasGestureManipulationSuppressed
            => !_isVideoPresenterSpecialMode && _pluginCanvasGestureHandler == null
                && (_canvasGestureOwnsTouchInput || _canvasGestureIgnoreManipulation);

        private bool CanUseCanvasTwoFingerGesture()
        {
            if (IsBoardRoamingMode || _isVideoPresenterSpecialMode || _pluginCanvasGestureHandler != null
                || IsCurrentPageFrozen || (ArePPTControlsVisible
                    && !Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode)) return false;
            if (!IsCanvasTwoFingerGestureEligibleForCurrentTool()) return false;

            return GestureTwoFingerTranslateEnabledForCurrentContext
                || GestureTwoFingerZoomEnabledForCurrentContext
                || GestureTwoFingerRotationEnabledForCurrentContext;
        }

        // Track before the editing-mode and handwriting branches. Raw touch remains available even
        // when handwriting or palm calibration disables WPF Manipulation promotion.
        private bool TrackCanvasGestureTouchDown(TouchEventArgs e)
        {
            _canvasGestureCanceledContacts.Remove(e.TouchDevice.Id);
            if (_canvasGestureContacts.Count == 0) _canvasGestureIgnoreManipulation = false;
            if (!_canvasGestureOwnsTouchInput && !CanUseCanvasTwoFingerGesture()) return false;
            AttachCanvasGestureInputEvents();
            if (_canvasGestureContacts.Count == 0)
            {
                _canvasGestureSavedMode = inkCanvas.EditingMode;
                _canvasGestureSavedManipulation = inkCanvas.IsManipulationEnabled;
                _canvasGestureMode = currentMode;
                _canvasGesturePageIndex = GetCurrentFreezePageIndex();
                _canvasGestureFirstTouchTime = Environment.TickCount64;
                _canvasGestureShapeStartStrokes = drawingShapeMode == 0 ? null : new HashSet<Stroke>(inkCanvas.Strokes);
            }
            _canvasGestureContacts[e.TouchDevice.Id] = e.TouchDevice;
            if (_canvasGestureContacts.Count == 2) RebaseCanvasGesture();
            if (!_canvasGestureOwnsTouchInput) return false;

            inkCanvas.CaptureTouch(e.TouchDevice);
            e.Handled = true;
            return true;
        }

        private bool TryStartCanvasGesture(TouchEventArgs e)
        {
            if (_canvasGestureOwnsTouchInput) return true;
            if (_canvasGestureContacts.Count != 2 || !CanUseCanvasTwoFingerGesture()
                || isPalmEraserActive || _palmGroupErasing
                || _canvasGestureContacts.Keys.Any(id => _palmSuppressedTouches.Contains(id))) return false;

            // 多指手掌擦候选优先：触点还在手掌范围内且处于判定窗口时，不能先切进双指手势。
            // 分开很远的正常双指手势无需等待该窗口。
            if (IsPendingPalmGroupGestureContest()) return false;

            _canvasGestureOwnsTouchInput = true;
            _canvasGestureIgnoreManipulation = true;
            _canvasGestureSelectedStrokes = inkCanvas.GetSelectedStrokes();
            _changingCanvasGestureCapture = true;
            _changingCanvasGestureMode = true;
            try
            {
                CancelPalmGroup(false);
                foreach (int id in StrokeVisualList.Keys.Union(VisualCanvasList.Keys).ToArray())
                    CancelPalmTouchPreview(id);
                AbortAllActiveTouchInputs();
                CancelPauseStraightenTimer(-200001);
                _pauseStraightenInkModeTracking = false;
                isMultiTouchTimerActive = false;
                isTouchDown = false;
                isMouseDown = false;
                _isMouseRealtimeInking = false;
                inkCanvas.ReleaseStylusCapture();
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = false;
                if (_canvasGestureShapeStartStrokes != null)
                {
                    var commitType = _currentCommitType;
                    _currentCommitType = CommitReason.CodeInput;
                    try
                    {
                        foreach (var stroke in inkCanvas.Strokes.Where(stroke => !_canvasGestureShapeStartStrokes.Contains(stroke)).ToArray())
                            inkCanvas.Strokes.Remove(stroke);
                    }
                    finally { _currentCommitType = commitType; }
                    isWaitUntilNextTouchDown = true;
                }
                foreach (var contact in _canvasGestureContacts.Values)
                {
                    if (!dec.Contains(contact.Id)) dec.Add(contact.Id);
                    inkCanvas.CaptureTouch(contact);
                }
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;
            }
            finally
            {
                _changingCanvasGestureMode = false;
                _changingCanvasGestureCapture = false;
            }

            // 若 RawInput/WinRT 手势的历史快照还没提交，先收尾，避免两套快照互相覆盖。
            CommitExternalCanvasGestureHistory();
            BeginCanvasGestureHistory(_canvasGestureSelectedStrokes);
            RebaseCanvasGesture();
            e.Handled = true;
            return true;
        }

        private void BeginCanvasGestureHistory(StrokeCollection selection)
        {
            var strokes = selection.Count > 0 ? selection : inkCanvas.Strokes;
            // GPU 全画布预览不会在逐帧更新时改模型；无需在第二指刚落下时克隆整页数万点。
            // 点集快照与矩阵在提交时合并，并且连续仿射手势可直接链接到上一历史条目。
            bool compactAffine = selection.Count == 0
                && IsGpuInkActive
                && (!IsBoardRoamingMode || _isBoardWheelGesture)
                && !_isVideoPresenterSpecialMode
                && _pluginCanvasGestureHandler == null
                && InkCanvasGridForInkReplay != null;
            _canvasGestureCompactAffineHistory = compactAffine;
            _canvasGestureCommittedAffine = null;
            _canvasGestureStrokePoints = new Dictionary<Stroke, StylusPointCollection>();
            _canvasGestureDrawingAttributes = new Dictionary<Stroke, DrawingAttributes>();
            _canvasGestureGeometries = null;
            foreach (var stroke in strokes)
            {
                if (!compactAffine)
                    _canvasGestureStrokePoints[stroke] = stroke.StylusPoints.Clone();
                _canvasGestureDrawingAttributes[stroke] = stroke.DrawingAttributes.Clone();
                if (stroke is FilledGlyphStroke glyph && glyph.GlyphGeometry != null)
                {
                    _canvasGestureGeometries ??= new Dictionary<FilledGlyphStroke, Geometry>();
                    _canvasGestureGeometries[glyph] = glyph.GlyphGeometry;
                }
            }
            _canvasGestureElementTransforms = new Dictionary<UIElement, Transform>();
            if (selection.Count == 0)
                foreach (UIElement child in inkCanvas.Children)
                    if (child is Image || child is MediaElement || child is CanvasMediaControl)
                        _canvasGestureElementTransforms[child] = child.RenderTransform.CloneCurrentValue();
            BeginGestureTipPreview(strokes);
        }

        /// <summary>
        /// 手势缩放的笔宽预览：逐帧只改 StylusTipTransform，避免 InkPresenter
        /// 因 Width/Height 变化反复重建全部笔迹几何。手势结束时由
        /// <see cref="CommitGestureTipPreview"/> 一次性写回真实笔宽。
        /// </summary>
        private void BeginGestureTipPreview(StrokeCollection strokes)
        {
            _gestureTipBaselines ??= new Dictionary<Stroke, Matrix>();
            _gestureTipBaselines.Clear();
            _gestureTipScaleX = 1;
            _gestureTipScaleY = 1;
            _gestureTipPreviewActive = false;
            if (strokes == null) return;
            foreach (var stroke in strokes)
                _gestureTipBaselines[stroke] = stroke.DrawingAttributes.StylusTipTransform;
        }

        private void PreviewGestureTipScale(double scaleX, double scaleY, bool applyToStrokes = true)
        {
            if (_gestureTipBaselines == null || _gestureTipBaselines.Count == 0) return;
            if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0) return;

            _gestureTipScaleX *= scaleX;
            _gestureTipScaleY *= scaleY;
            var previewScale = Math.Sqrt(_gestureTipScaleX * _gestureTipScaleY);
            if (!double.IsFinite(previewScale) || previewScale <= 0) return;

            if (!applyToStrokes)
            {
                _gestureTipPreviewActive = true;
                return;
            }

            foreach (var pair in _gestureTipBaselines)
            {
                var matrix = pair.Value;
                matrix.Scale(previewScale, previewScale);
                try { pair.Key.DrawingAttributes.StylusTipTransform = matrix; }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            _gestureTipPreviewActive = true;
        }

        internal static void ScaleStrokeDrawingAttributes(Stroke stroke, double scaleX, double scaleY)
        {
            if (stroke?.DrawingAttributes == null) return;
            if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0) return;
            var da = stroke.DrawingAttributes;
            var tip = da.StylusTipTransform;
            double tipScaleX = Math.Sqrt(tip.M11 * tip.M11 + tip.M12 * tip.M12);
            double tipScaleY = Math.Sqrt(tip.M21 * tip.M21 + tip.M22 * tip.M22);
            if (!double.IsFinite(tipScaleX) || !double.IsFinite(tipScaleY)
                || tipScaleX <= 1e-12 || tipScaleY <= 1e-12)
            {
                da.Width = Math.Clamp(
                    da.Width * scaleX,
                    DrawingAttributes.MinWidth,
                    DrawingAttributes.MaxWidth);
                da.Height = Math.Clamp(
                    da.Height * scaleY,
                    DrawingAttributes.MinHeight,
                    DrawingAttributes.MaxHeight);
                return;
            }

            double desiredWidth = da.Width * tipScaleX * scaleX;
            double desiredHeight = da.Height * tipScaleY * scaleY;
            double width = Math.Clamp(
                desiredWidth,
                DrawingAttributes.MinWidth,
                DrawingAttributes.MaxWidth);
            double height = Math.Clamp(
                desiredHeight,
                DrawingAttributes.MinHeight,
                DrawingAttributes.MaxHeight);
            double residualScaleX = desiredWidth / width;
            double residualScaleY = desiredHeight / height;
            if (!double.IsFinite(residualScaleX) || !double.IsFinite(residualScaleY)
                || residualScaleX <= 1e-12 || residualScaleY <= 1e-12)
                return;

            double unitM11 = tip.M11 / tipScaleX;
            double unitM12 = tip.M12 / tipScaleX;
            double unitM21 = tip.M21 / tipScaleY;
            double unitM22 = tip.M22 / tipScaleY;
            da.Width = width;
            da.Height = height;
            da.StylusTipTransform = new Matrix(
                unitM11 * residualScaleX,
                unitM12 * residualScaleX,
                unitM21 * residualScaleY,
                unitM22 * residualScaleY,
                tip.OffsetX,
                tip.OffsetY);
        }

        internal static void RotateStrokeTipIfNeeded(Stroke stroke, double angleDeg)
        {
            if (stroke?.DrawingAttributes == null || !double.IsFinite(angleDeg) || Math.Abs(angleDeg) <= 1e-4)
                return;
            var da = stroke.DrawingAttributes;
            if (da.StylusTip != StylusTip.Rectangle && Math.Abs(da.Width - da.Height) <= 1e-4)
                return;
            var tip = da.StylusTipTransform;
            tip.Rotate(angleDeg);
            da.StylusTipTransform = tip;
        }

        internal static bool HasNonIdentityLinearTransform(Matrix matrix)
        {
            const double eps = 1e-6;
            return Math.Abs(matrix.M11 - 1.0) > eps
                || Math.Abs(matrix.M12) > eps
                || Math.Abs(matrix.M21) > eps
                || Math.Abs(matrix.M22 - 1.0) > eps;
        }

        /// <summary>
        /// 按给定 2D 仿射变换矩阵的线性部分同步变换笔画笔尖（Width/Height/StylusTipTransform），
        /// 保证矩形荧光笔与普通画笔在选区等比缩放、水平/垂直拉伸、以及旋转后与选区框完全一致。
        /// </summary>
        internal static void TransformStrokeDrawingAttributes(
            Stroke stroke,
            Matrix affineTransform,
            DrawingAttributes baseline = null)
        {
            if (stroke?.DrawingAttributes == null) return;
            double l11 = affineTransform.M11;
            double l12 = affineTransform.M12;
            double l21 = affineTransform.M21;
            double l22 = affineTransform.M22;
            if (!double.IsFinite(l11) || !double.IsFinite(l12)
                || !double.IsFinite(l21) || !double.IsFinite(l22))
                return;
            double detL = l11 * l22 - l12 * l21;
            if (!double.IsFinite(detL) || Math.Abs(detL) <= 1e-12)
                return;

            var da = stroke.DrawingAttributes;
            double baseWidth = baseline != null ? baseline.Width : da.Width;
            double baseHeight = baseline != null ? baseline.Height : da.Height;
            Matrix baseTip = baseline != null ? baseline.StylusTipTransform : da.StylusTipTransform;

            if (!HasNonIdentityLinearTransform(affineTransform))
            {
                if (baseline != null)
                {
                    da.Width = baseWidth;
                    da.Height = baseHeight;
                    da.StylusTipTransform = baseTip;
                }
                return;
            }

            // 有效笔尖基矩阵 A = diag(baseWidth, baseHeight) * baseTip（行向量约定）
            double a11 = baseWidth * baseTip.M11;
            double a12 = baseWidth * baseTip.M12;
            double a21 = baseHeight * baseTip.M21;
            double a22 = baseHeight * baseTip.M22;

            // 变换后的笔尖矩阵 C = A * L
            double c11 = a11 * l11 + a12 * l21;
            double c12 = a11 * l12 + a12 * l22;
            double c21 = a21 * l11 + a22 * l21;
            double c22 = a21 * l12 + a22 * l22;

            // 矩形/椭圆笔尖关于中心对称，翻转一行保证行列式为正，避免反射矩阵问题。
            if (c11 * c22 - c12 * c21 < 0)
            {
                c11 = -c11;
                c12 = -c12;
            }

            double desiredWidth = Math.Sqrt(c11 * c11 + c12 * c12);
            double desiredHeight = Math.Sqrt(c21 * c21 + c22 * c22);
            if (!double.IsFinite(desiredWidth) || !double.IsFinite(desiredHeight)
                || desiredWidth <= 1e-12 || desiredHeight <= 1e-12)
                return;

            double newWidth = Math.Clamp(desiredWidth, DrawingAttributes.MinWidth, DrawingAttributes.MaxWidth);
            double newHeight = Math.Clamp(desiredHeight, DrawingAttributes.MinHeight, DrawingAttributes.MaxHeight);
            double residualX = desiredWidth / newWidth;
            double residualY = desiredHeight / newHeight;
            if (!double.IsFinite(residualX) || !double.IsFinite(residualY)
                || residualX <= 1e-12 || residualY <= 1e-12)
                return;

            // 圆形笔尖在纯等比缩放/旋转下仍为圆形，直接保留无旋转的对角矩阵，避免无意义旋转。
            bool circularEllipse = da.StylusTip == StylusTip.Ellipse
                && Math.Abs(desiredWidth - desiredHeight) <= 1e-3 * Math.Max(desiredWidth, desiredHeight)
                && Math.Abs(c11 * c21 + c12 * c22) <= 1e-3 * desiredWidth * desiredHeight;

            Matrix newTip;
            if (circularEllipse)
            {
                newTip = new Matrix(
                    SnapNearAxis(residualX), 0,
                    0, SnapNearAxis(residualY),
                    0, 0);
            }
            else
            {
                double m11 = SnapNearAxis((c11 / desiredWidth) * residualX);
                double m12 = SnapNearAxis((c12 / desiredWidth) * residualX);
                double m21 = SnapNearAxis((c21 / desiredHeight) * residualY);
                double m22 = SnapNearAxis((c22 / desiredHeight) * residualY);
                newTip = new Matrix(m11, m12, m21, m22, 0, 0);
            }

            if (!newTip.HasInverse || Math.Abs(newTip.Determinant) <= 1e-12)
                return;

            da.Width = newWidth;
            da.Height = newHeight;
            da.StylusTipTransform = newTip;
        }

        private static double SnapNearAxis(double value)
        {
            if (Math.Abs(value) < 1e-6) return 0;
            if (Math.Abs(value - 1.0) < 1e-6) return 1.0;
            if (Math.Abs(value + 1.0) < 1e-6) return -1.0;
            return value;
        }

        /// <summary>收尾：恢复原始笔尖变换，并把累计缩放一次性写回 Width/Height。</summary>
        private void CommitGestureTipPreview()
        {
            if (!_gestureTipPreviewActive || _gestureTipBaselines == null)
            {
                _gestureTipBaselines?.Clear();
                _gestureTipScaleX = 1;
                _gestureTipScaleY = 1;
                return;
            }

            bool applyScale = Math.Abs(_gestureTipScaleX - 1) > 1e-6 || Math.Abs(_gestureTipScaleY - 1) > 1e-6;
            // 收尾时写回真实笔宽同样属于手势内部变换，不进入逐帧属性历史，
            // 否则会残留到下一次图形绘制的撤销记录里。
            var previousGuard = _isApplyingCanvasGesture;
            _isApplyingCanvasGesture = true;
            _gpuInkHost?.BeginBatchUpdate();
            try
            {
                foreach (var pair in _gestureTipBaselines)
                {
                    var stroke = pair.Key;
                    try
                    {
                        if (stroke.DrawingAttributes.StylusTipTransform != pair.Value)
                            stroke.DrawingAttributes.StylusTipTransform = pair.Value;
                        if (!applyScale) continue;
                        ScaleStrokeDrawingAttributes(stroke, _gestureTipScaleX, _gestureTipScaleY);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
            }
            finally
            {
                _gpuInkHost?.EndBatchUpdate();
                _isApplyingCanvasGesture = previousGuard;
            }

            _gestureTipBaselines.Clear();
            _gestureTipScaleX = 1;
            _gestureTipScaleY = 1;
            _gestureTipPreviewActive = false;
        }

        /// <summary>
        /// Desktop annotation uses a transparent, layered window. Mutating every stroke on every
        /// touch frame forces InkPresenter to rebuild the whole ink geometry in that window, which
        /// becomes very expensive for a large stroke or a dense page. Preview the full canvas with
        /// one cached render transform, then write the accumulated matrix into the real strokes once
        /// when the gesture ends.
        /// </summary>
        private bool TryBeginDeferredCanvasGesturePreview()
        {
            string rejectReason = null;
            if (_canvasGestureDeferredActive) rejectReason = "already-active";
            else if (currentMode != 0 && !IsGpuInkActive) rejectReason = "non-gpu-mode";
            else if (IsBoardRoamingMode && !_isBoardWheelGesture) rejectReason = "board-roaming-non-wheel";
            else if (_isVideoPresenterSpecialMode) rejectReason = "video-presenter";
            else if (_pluginCanvasGestureHandler != null) rejectReason = "plugin-handler";
            else if (_canvasGestureStrokePoints == null) rejectReason = "history-not-ready";
            else if (InkCanvasGridForInkReplay == null) rejectReason = "canvas-grid-missing";
            if (rejectReason != null)
            {
                if (_canvasGestureStrokePoints != null && rejectReason != "already-active")
                {
                    GpuInkZoomDiagnostics.WarningThrottled(
                        $"gesture-preview-reject-{rejectReason}",
                        "gesture-deferred-rejected",
                        $"source={_canvasGestureDiagSource} reason={rejectReason} " +
                        $"currentMode={currentMode} gpuActive={IsGpuInkActive} " +
                        $"boardRoam={IsBoardRoamingMode} wheel={_isBoardWheelGesture} " +
                        $"video={_isVideoPresenterSpecialMode} plugin={_pluginCanvasGestureHandler != null} " +
                        $"grid={(InkCanvasGridForInkReplay != null)} " +
                        $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}",
                        300);
                }
                return false;
            }

            if (IsGpuInkActive)
            {
                _zoomDiagDeferredSession++;
                _zoomDiagDeferredUpdates = 0;
                _canvasGestureDeferredTarget = null;
                _canvasGestureDeferredOriginalTransform = null;
                _canvasGestureDeferredOriginalCacheMode = null;
                _canvasGestureDeferredMatrix = Matrix.Identity;
                _committedGestureMatrix = Matrix.Identity;
                _canvasGestureDeferredGpuOnly = true;
                _canvasGestureDeferredActive = true;
                GpuInkZoomDiagnostics.Trace("gesture-deferred-begin",
                    $"session={_zoomDiagDeferredSession} source={_canvasGestureDiagSource} " +
                    $"path=gpuOnly currentMode={currentMode} boardRoam={IsBoardRoamingMode} " +
                    $"wheel={_isBoardWheelGesture} strokes={inkCanvas?.Strokes.Count ?? 0} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
                return true;
            }

            var target = InkCanvasGridForInkReplay;
            var originalTransform = target.RenderTransform;
            if (originalTransform != null && !originalTransform.Value.IsIdentity)
                return false;

            _canvasGestureDeferredTarget = target;
            _canvasGestureDeferredOriginalTransform = originalTransform;
            _canvasGestureDeferredOriginalCacheMode = target.CacheMode;
            _canvasGestureDeferredMatrix = Matrix.Identity;
            _committedGestureMatrix = Matrix.Identity;
            _canvasGestureDeferredGpuOnly = false;
            _zoomDiagDeferredSession++;
            _zoomDiagDeferredUpdates = 0;
            if (CommittedInkLayer != null)
                CommittedInkLayer.RenderTransform = Transform.Identity;
            target.SetCurrentValue(UIElement.RenderTransformProperty, new MatrixTransform(Matrix.Identity));
            if (!IsGpuInkActive)
            {
                target.SetCurrentValue(UIElement.CacheModeProperty, new BitmapCache
                {
                    RenderAtScale = 1,
                    SnapsToDevicePixels = false,
                    EnableClearType = false
                });
            }
            _canvasGestureDeferredActive = true;
            GpuInkZoomDiagnostics.Trace("gesture-deferred-begin",
                $"session={_zoomDiagDeferredSession} source={_canvasGestureDiagSource} " +
                $"path=renderTransform currentMode={currentMode} boardRoam={IsBoardRoamingMode} " +
                $"wheel={_isBoardWheelGesture} strokes={inkCanvas?.Strokes.Count ?? 0} " +
                $"target={target.GetType().Name} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            return true;
        }

        private void UpdateDeferredCanvasGesturePreview(Matrix deltaMatrix, Vector scale, bool enableZoom)
        {
            if (!_canvasGestureDeferredActive) return;

            long started = GpuInkZoomDiagnostics.StartTiming();
            long update = ++_zoomDiagDeferredUpdates;
            if (string.IsNullOrEmpty(_canvasGestureDiagSource))
                _canvasGestureDiagSource = "unknown";
            _canvasGestureDeferredMatrix = Matrix.Multiply(_canvasGestureDeferredMatrix, deltaMatrix);
            if (_canvasGestureDeferredGpuOnly)
            {
                _gpuInkHost?.SetPreviewTransform(_canvasGestureDeferredMatrix);
                if (inkCanvas != null && inkCanvas.Children.Count > 0)
                    TransformCanvasImages(deltaMatrix);
            }
            else
            {
                var transform = new MatrixTransform(_canvasGestureDeferredMatrix);
                if (transform.CanFreeze) transform.Freeze();
                _canvasGestureDeferredTarget?.SetCurrentValue(UIElement.RenderTransformProperty, transform);
                _gpuInkHost?.SetPreviewTransform(_canvasGestureDeferredMatrix);
            }

            if (enableZoom && (Math.Abs(scale.X - 1) > 1e-9 || Math.Abs(scale.Y - 1) > 1e-9))
                PreviewGestureTipScale(scale.X, scale.Y, applyToStrokes: false);

            bool invalidMatrix = !double.IsFinite(_canvasGestureDeferredMatrix.M11)
                || !double.IsFinite(_canvasGestureDeferredMatrix.M12)
                || !double.IsFinite(_canvasGestureDeferredMatrix.M21)
                || !double.IsFinite(_canvasGestureDeferredMatrix.M22)
                || !double.IsFinite(_canvasGestureDeferredMatrix.OffsetX)
                || !double.IsFinite(_canvasGestureDeferredMatrix.OffsetY)
                || !_canvasGestureDeferredMatrix.HasInverse;
            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(started);
            if (invalidMatrix)
            {
                GpuInkZoomDiagnostics.WarningThrottled("gesture-deferred-invalid-matrix",
                    "gesture-deferred-invalid-matrix",
                    $"session={_zoomDiagDeferredSession} update={update} " +
                    $"source={_canvasGestureDiagSource} delta={GpuInkZoomDiagnostics.Matrix(deltaMatrix)} " +
                    $"accumulated={GpuInkZoomDiagnostics.Matrix(_canvasGestureDeferredMatrix)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}",
                    100);
            }
            if (_canvasGestureDeferredGpuOnly && _gpuInkHost != null
                && !_gpuInkHost.HasPreviewTransform)
            {
                GpuInkZoomDiagnostics.WarningThrottled("gesture-missing-host-preview",
                    "gesture-missing-host-preview",
                    $"session={_zoomDiagDeferredSession} update={update} " +
                    $"source={_canvasGestureDiagSource} " +
                    $"accumulated={GpuInkZoomDiagnostics.Matrix(_canvasGestureDeferredMatrix)} " +
                    $"{_gpuInkHost.DescribeZoomBuffers()} {_gpuInkHost.DescribeZoomPreviewState()}",
                    150);
            }
            if (invalidMatrix || GpuInkZoomDiagnostics.ShouldTraceSample(update, 6, 8))
            {
                GpuInkZoomDiagnostics.Trace("gesture-deferred-update",
                    $"session={_zoomDiagDeferredSession} update={update} " +
                    $"source={_canvasGestureDiagSource} gpuOnly={_canvasGestureDeferredGpuOnly} " +
                    $"delta={GpuInkZoomDiagnostics.Matrix(deltaMatrix)} " +
                    $"accumulated={GpuInkZoomDiagnostics.Matrix(_canvasGestureDeferredMatrix)} " +
                    $"scale={GpuInkZoomDiagnostics.Vector(scale)} enableZoom={enableZoom} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            }
        }

        /// <summary>
        /// The preview transform is attached above InkCanvas so all ink/overlay layers move
        /// together. Touch APIs report coordinates in that transformed local space; map them back
        /// to stable window-space gesture coordinates so the transform does not feed back into the
        /// next touch delta.
        /// </summary>
        private Point MapCanvasGestureInputPoint(Point point)
            => _canvasGestureDeferredActive && !_canvasGestureDeferredGpuOnly
                ? _canvasGestureDeferredMatrix.Transform(point)
                : point;

        private Point MapCanvasGesturePointToTransformedLocal(Point point)
        {
            if (!_canvasGestureDeferredActive || _canvasGestureDeferredGpuOnly || !_canvasGestureDeferredMatrix.HasInverse)
                return point;
            var inverse = _canvasGestureDeferredMatrix;
            inverse.Invert();
            return inverse.Transform(point);
        }

        private void CommitDeferredCanvasGesturePreview()
        {
            if (!_canvasGestureDeferredActive) return;

            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagSession = _zoomDiagDeferredSession;
            long diagUpdates = _zoomDiagDeferredUpdates;
            long diagDrawsBefore = _gpuInkHost?.VisualPreviewDrawCount ?? -1;
            long diagBuildsBefore = _gpuInkHost?.Engine?.SceneCacheBuildCount ?? -1;
            int diagStrokeCount = inkCanvas?.Strokes.Count ?? -1;
            var target = _canvasGestureDeferredTarget;
            var originalTransform = _canvasGestureDeferredOriginalTransform;
            var originalCacheMode = _canvasGestureDeferredOriginalCacheMode;
            var matrix = _canvasGestureDeferredMatrix;
            bool wasGpuOnly = _canvasGestureDeferredGpuOnly;
            bool changed = !matrix.IsIdentity;
            bool wasSelfRendering = _committedInkSelfRender;
            bool previousApplying = _isApplyingCanvasGesture;
            GpuInkZoomDiagnostics.Trace("gesture-deferred-commit-begin",
                $"session={diagSession} updates={diagUpdates} source={_canvasGestureDiagSource} " +
                $"gpuOnly={wasGpuOnly} changed={changed} strokes={diagStrokeCount} " +
                $"matrix={GpuInkZoomDiagnostics.Matrix(matrix)} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}");
            _canvasGestureDeferredActive = false;
            _canvasGestureDeferredGpuOnly = false;
            _canvasGestureDeferredTarget = null;
            _canvasGestureDeferredOriginalTransform = null;
            _canvasGestureDeferredOriginalCacheMode = null;
            _canvasGestureDeferredMatrix = Matrix.Identity;

            _isApplyingCanvasGesture = true;
            string diagOutcome = "ok";
            double transformMs = 0;
            double tipMs = 0;
            double clearMs = 0;
            double batchEndMs = 0;
            try
            {
                if (changed && inkCanvas != null)
                {
                    bool captureCompactAffine = wasGpuOnly && _canvasGestureCompactAffineHistory
                        && inkCanvas.Strokes.Count > 0;
                    List<Stroke> compactStrokes = null;
                    if (captureCompactAffine)
                        compactStrokes = new List<Stroke>(inkCanvas.Strokes);
                    // Avoid rebuilding every committed DrawingVisual from item notifications while
                    // committing the model. One rebuild below is enough for the cached ink layer.
                    if (wasSelfRendering) _committedInkSelfRender = false;
                    _gpuInkHost?.BeginBatchUpdate();
                    try
                    {
                        double angleDeg = Math.Atan2(matrix.M12, matrix.M11) * (180.0 / Math.PI);
                        long transformStarted = GpuInkZoomDiagnostics.StartTiming();
                        bool previousDefer =
                            _deferStrokeInitialHistoryForCompactAffine;
                        _deferStrokeInitialHistoryForCompactAffine =
                            previousDefer || captureCompactAffine;
                        try
                        {
                            inkCanvas.Strokes.Transform(matrix, false);
                        }
                        finally
                        {
                            _deferStrokeInitialHistoryForCompactAffine =
                                previousDefer;
                        }
                        double rotateMs = 0;
                        // Commit final widths and nib rotation inside the same GPU batch so position,
                        // width, and highlighter angle update atomically before preview clears.
                        long tipStarted = GpuInkZoomDiagnostics.StartTiming();
                        CommitGestureTipPreview();
                        tipMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(tipStarted);
                        if (Math.Abs(angleDeg) > 1e-4)
                        {
                            long rotateStarted = GpuInkZoomDiagnostics.StartTiming();
                            foreach (Stroke stroke in inkCanvas.Strokes)
                                RotateStrokeTipIfNeeded(stroke, angleDeg);
                            rotateMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(rotateStarted);
                        }
                        transformMs =
                            GpuInkZoomDiagnostics.ElapsedMilliseconds(transformStarted)
                            - tipMs - rotateMs;
                        tipMs += rotateMs;
                        long clearStarted = GpuInkZoomDiagnostics.StartTiming();
                        _gpuInkHost?.ClearPreviewTransform();
                        clearMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(clearStarted);
                    }
                    finally
                    {
                        long batchEndStarted = GpuInkZoomDiagnostics.StartTiming();
                        _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                        batchEndMs =
                            GpuInkZoomDiagnostics.ElapsedMilliseconds(batchEndStarted);
                    }
                    if (!wasGpuOnly)
                        TransformCanvasImages(matrix);
                    UpdateGestureCircleGeometry();
                    _committedGestureMatrix = Matrix.Identity;
                    _committedRebuildNeeded = true;
                    if (captureCompactAffine)
                    {
                        _canvasGestureCommittedAffine = new CompactAffineGestureHistory
                        {
                            Matrix = matrix,
                            Strokes = compactStrokes
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                diagOutcome = "exception";
                LogHelper.WriteLogToFile($"Deferred canvas gesture commit failed: {ex}", LogHelper.LogType.Warning);
            }
            finally
            {
                _isApplyingCanvasGesture = previousApplying;
                _committedInkSelfRender = wasSelfRendering;
                _gpuInkHost?.ClearPreviewTransform(flushIfNeeded: true);
                if (target != null)
                {
                    target.SetCurrentValue(UIElement.RenderTransformProperty, originalTransform);
                    target.SetCurrentValue(UIElement.CacheModeProperty, originalCacheMode);
                }
                if (CommittedInkLayer != null && changed)
                {
                    CommittedInkLayer.RenderTransform = Transform.Identity;
                    if (wasSelfRendering && CommittedInkLayer.Visibility == Visibility.Visible)
                    {
                        RebuildCommittedStrokeVisuals();
                        _committedRebuildNeeded = false;
                    }
                }
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                long drawsAfter = _gpuInkHost?.VisualPreviewDrawCount ?? -1;
                long buildsAfter = _gpuInkHost?.Engine?.SceneCacheBuildCount ?? -1;
                string details =
                    $"session={diagSession} updates={diagUpdates} source={_canvasGestureDiagSource} " +
                    $"outcome={diagOutcome} gpuOnly={wasGpuOnly} changed={changed} " +
                    $"strokes={diagStrokeCount} draws={diagDrawsBefore}->{drawsAfter} " +
                    $"sceneBuilds={diagBuildsBefore}->{buildsAfter} " +
                    $"modelMs={GpuInkZoomDiagnostics.Milliseconds(transformMs)} " +
                    $"tipMs={GpuInkZoomDiagnostics.Milliseconds(tipMs)} " +
                    $"clearMs={GpuInkZoomDiagnostics.Milliseconds(clearMs)} " +
                    $"batchEndMs={GpuInkZoomDiagnostics.Milliseconds(batchEndMs)} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(matrix)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}";
                GpuInkZoomDiagnostics.Trace("gesture-deferred-commit", details);
                if (elapsed >= 40)
                {
                    GpuInkZoomDiagnostics.Warning("gesture-deferred-commit-slow", details);
                }
            }
        }

        private void UpdateGestureCircleGeometry(StrokeCollection strokes = null)
        {
            foreach (var circle in circles)
            {
                if (circle.Stroke == null || circle.Stroke.StylusPoints.Count < 2) continue;
                if (strokes != null && !strokes.Contains(circle.Stroke)) continue;
                int midpoint = circle.Stroke.StylusPoints.Count / 2;
                circle.R = GetDistance(
                    circle.Stroke.StylusPoints[0].ToPoint(),
                    circle.Stroke.StylusPoints[midpoint].ToPoint()) / 2;
                circle.Centroid = new Point(
                    (circle.Stroke.StylusPoints[0].X + circle.Stroke.StylusPoints[midpoint].X) / 2,
                    (circle.Stroke.StylusPoints[0].Y + circle.Stroke.StylusPoints[midpoint].Y) / 2);
            }
        }

        /// <summary>
        /// RawInput / WinRT 手势没有自己的历史快照，借用画布手势的历史字段：
        /// 手势期间关闭逐帧历史记录，结束时统一提交一条撤销记录。
        /// </summary>
        private void BeginExternalCanvasGestureHistory()
        {
            // 画布手势独占触摸时不应被 RawInput/WinRT 覆盖；两者不会同时发生。
            if (_externalCanvasGestureHistoryActive || _canvasGestureOwnsTouchInput) return;
            _externalCanvasGestureHistoryActive = true;
            _canvasGestureSelectedStrokes = inkCanvas.GetSelectedStrokes();
            BeginCanvasGestureHistory(_canvasGestureSelectedStrokes);
        }

        private void CommitExternalCanvasGestureHistory()
        {
            if (!_externalCanvasGestureHistoryActive) return;
            _externalCanvasGestureHistoryActive = false;
            try
            {
                CommitDeferredCanvasGesturePreview();
                CommitGestureTipPreview();
                CommitCanvasGestureHistory();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Canvas gesture history commit failed: {ex}", LogHelper.LogType.Warning);
            }
            finally
            {
                _canvasGestureStrokePoints = null;
                _canvasGestureDrawingAttributes = null;
                _canvasGestureGeometries = null;
                _canvasGestureElementTransforms = null;
                _canvasGestureSelectedStrokes = null;
                _canvasGestureCompactAffineHistory = false;
                _canvasGestureCommittedAffine = null;
            }
        }

        private Point GetCanvasGestureTouchPoint(TouchDevice device)
        {
            if (_canvasGestureDeferredActive && !_canvasGestureDeferredGpuOnly && _canvasGestureDeferredTarget != null
                && VisualTreeHelper.GetParent(_canvasGestureDeferredTarget) is IInputElement parent)
                return device.GetTouchPoint(parent).Position;
            return device.GetTouchPoint(inkCanvas).Position;
        }

        private void RebaseCanvasGesture()
        {
            _canvasGestureFirstContactId = -1;
            _canvasGestureSecondContactId = -1;
            foreach (int id in _canvasGestureContacts.Keys)
            {
                if (_canvasGestureFirstContactId == -1) _canvasGestureFirstContactId = id;
                else { _canvasGestureSecondContactId = id; break; }
            }
            if (_canvasGestureSecondContactId != -1)
            {
                _canvasGestureFirstPoint = GetCanvasGestureTouchPoint(_canvasGestureContacts[_canvasGestureFirstContactId]);
                _canvasGestureSecondPoint = GetCanvasGestureTouchPoint(_canvasGestureContacts[_canvasGestureSecondContactId]);
            }
            _canvasGestureAppliedMatrix = Matrix.Identity;
            _canvasGestureAppliedScale = 1;
        }

        private bool TryHandleCanvasGestureTouchMove(TouchEventArgs e)
        {
            if (_canvasGestureCanceledContacts.Contains(e.TouchDevice.Id))
            {
                e.Handled = true;
                return true;
            }
            if (!_canvasGestureContacts.ContainsKey(e.TouchDevice.Id)) return false;
            if (!_canvasGestureOwnsTouchInput)
            {
                // Save the pre-move positions before taking over a pending palm-group pair.
                var first = _canvasGestureFirstPoint;
                var second = _canvasGestureSecondPoint;
                if (!TryStartCanvasGesture(e)) return false;
                _canvasGestureFirstPoint = first;
                _canvasGestureSecondPoint = second;
            }
            e.Handled = true;
            bool changedPage = _canvasGestureMode != currentMode || _canvasGesturePageIndex != GetCurrentFreezePageIndex();
            if (changedPage || !CanUseCanvasTwoFingerGesture())
            {
                ResetCanvasGestureInput(!changedPage && !IsCurrentPageFrozen);
                return true;
            }
            if (_canvasGestureContacts.Count < 2 || (e.TouchDevice.Id != _canvasGestureFirstContactId
                && e.TouchDevice.Id != _canvasGestureSecondContactId)) return true;

            var firstPoint = GetCanvasGestureTouchPoint(_canvasGestureContacts[_canvasGestureFirstContactId]);
            var secondPoint = GetCanvasGestureTouchPoint(_canvasGestureContacts[_canvasGestureSecondContactId]);
            var initialVector = _canvasGestureSecondPoint - _canvasGestureFirstPoint;
            var vector = secondPoint - firstPoint;
            var initialCenter = _canvasGestureFirstPoint + initialVector / 2;
            var center = firstPoint + vector / 2;
            if (!IsFiniteCanvasGesturePoint(initialCenter) || !IsFiniteCanvasGesturePoint(center)
                || !double.IsFinite(initialVector.Length) || !double.IsFinite(vector.Length)) return true;

            bool translate = GestureTwoFingerTranslateEnabledForCurrentContext;
            bool rotate = GestureTwoFingerRotationEnabledForCurrentContext;
            bool zoom = GestureTwoFingerZoomEnabledForCurrentContext;
            var matrix = Matrix.Identity;
            if (translate) matrix.Translate(center.X - initialCenter.X, center.Y - initialCenter.Y);
            var pivot = matrix.Transform(initialCenter);
            bool hasSpan = initialVector.Length >= 1 && vector.Length >= 1;
            if (rotate && hasSpan) matrix.RotateAt(Vector.AngleBetween(initialVector, vector), pivot.X, pivot.Y);
            double scale = zoom && hasSpan ? vector.Length / initialVector.Length : 1;
            if (!double.IsFinite(scale) || scale <= 0) return true;
            if (zoom) matrix.ScaleAt(scale, scale, pivot.X, pivot.Y);
            if (!_canvasGestureAppliedMatrix.HasInverse || !IsFiniteCanvasGestureMatrix(matrix)) return true;

            // Derive frame deltas from the initial pair, rather than accumulating scale/rotation
            // from separately delivered finger events. This keeps the gesture pivot stable.
            var delta = _canvasGestureAppliedMatrix;
            delta.Invert();
            delta.Append(matrix);
            if (!IsFiniteCanvasGestureMatrix(delta) || delta.IsIdentity) return true;
            _isApplyingCanvasGesture = true;
            try
            {
                ApplyCanvasGestureTransformation(delta, new Vector(scale / _canvasGestureAppliedScale,
                    scale / _canvasGestureAppliedScale), scale != _canvasGestureAppliedScale, _canvasGestureSelectedStrokes);
            }
            finally { _isApplyingCanvasGesture = false; }
            _canvasGestureAppliedMatrix = matrix;
            _canvasGestureAppliedScale = scale;
            return true;
        }

        private static bool IsFiniteCanvasGesturePoint(Point point)
            => double.IsFinite(point.X) && double.IsFinite(point.Y);

        private static bool IsFiniteCanvasGestureMatrix(Matrix matrix)
            => double.IsFinite(matrix.M11) && double.IsFinite(matrix.M12) && double.IsFinite(matrix.M21)
                && double.IsFinite(matrix.M22) && double.IsFinite(matrix.OffsetX) && double.IsFinite(matrix.OffsetY);

        private bool TryHandleCanvasGestureTouchUp(TouchEventArgs e)
        {
            if (_canvasGestureCanceledContacts.Remove(e.TouchDevice.Id))
            {
                e.Handled = true;
                return true;
            }
            if (!_canvasGestureContacts.Remove(e.TouchDevice.Id)) return false;
            if (!_canvasGestureOwnsTouchInput)
            {
                if (_canvasGestureContacts.Count == 0) _canvasGestureSavedMode = null;
                return false;
            }
            dec.Remove(e.TouchDevice.Id);
            _changingCanvasGestureCapture = true;
            try { inkCanvas.ReleaseTouchCapture(e.TouchDevice); }
            finally { _changingCanvasGestureCapture = false; }
            if (_canvasGestureContacts.Count == 0) ResetCanvasGestureInput();
            else if (e.TouchDevice.Id == _canvasGestureFirstContactId || e.TouchDevice.Id == _canvasGestureSecondContactId)
                RebaseCanvasGesture();
            e.Handled = true;
            return true;
        }

        /// <summary>
        /// 橡皮覆盖层（位于 ScreenChromeWindow）丢失触摸捕获时，清掉登记在 _canvasGestureContacts
        /// 但尚未进入双指手势接管的残留触点，避免后续切到几何或画笔时单指被误判为双指手势。
        /// </summary>
        internal void ReleaseCanvasGestureContactFromOverlay(int touchId)
        {
            if (_canvasGestureContacts == null || _canvasGestureOwnsTouchInput)
                return;
            if (_canvasGestureContacts.Remove(touchId) && _canvasGestureContacts.Count == 0)
                _canvasGestureSavedMode = null;
        }

        /// <summary>禁用橡皮覆盖层时清掉尚未形成双指手势的残留跟踪触点。</summary>
        internal void ReleaseNonOwnedCanvasGestureContacts()
        {
            if (_canvasGestureContacts == null || _canvasGestureOwnsTouchInput)
                return;
            _canvasGestureContacts.Clear();
            _canvasGestureSavedMode = null;
        }

        private void AttachCanvasGestureInputEvents()
        {
            if (_canvasGestureInputEventsAttached) return;
            inkCanvas.LostTouchCapture += (sender, e) =>
            {
                if (_changingCanvasGestureCapture || e.TouchDevice.Captured == inkCanvas
                    || !_canvasGestureContacts.ContainsKey(e.TouchDevice.Id)) return;
                if (_canvasGestureOwnsTouchInput)
                {
                    if (_canvasGestureContacts.Count > 1)
                    {
                        _canvasGestureContacts.Remove(e.TouchDevice.Id);
                        dec.Remove(e.TouchDevice.Id);
                        RebaseCanvasGesture();
                        return;
                    }
                    ResetCanvasGestureInput();
                }
                else
                {
                    _canvasGestureContacts.Remove(e.TouchDevice.Id);
                }
            };
            inkCanvas.Unloaded += (sender, e) => ResetCanvasGestureInput(false);
            _canvasGestureInputEventsAttached = true;
        }

        private void ResetCanvasGestureInput(bool restoreMode = true)
        {
            if (_canvasGestureContacts == null) return;
            bool owned = _canvasGestureOwnsTouchInput;
            var savedMode = _canvasGestureSavedMode;
            if (owned)
            {
                try
                {
                    CommitDeferredCanvasGesturePreview();
                    CommitGestureTipPreview();
                    CommitCanvasGestureHistory();
                }
                catch (Exception ex) { LogHelper.WriteLogToFile($"Canvas gesture history commit failed: {ex}", LogHelper.LogType.Warning); }
            }
            _canvasGestureOwnsTouchInput = false;
            _changingCanvasGestureCapture = true;
            _changingCanvasGestureMode = true;
            try
            {
                var contacts = _canvasGestureContacts.Values.ToArray();
                _canvasGestureContacts.Clear();
                foreach (var contact in contacts)
                {
                    _canvasGestureCanceledContacts.Add(contact.Id);
                    dec.Remove(contact.Id);
                    inkCanvas.ReleaseTouchCapture(contact);
                }
                if (owned)
                {
                    inkCanvas.IsManipulationEnabled = _canvasGestureSavedManipulation;
                    if (restoreMode && savedMode.HasValue && inkCanvas.EditingMode == InkCanvasEditingMode.None
                        && !IsCurrentPageFrozen)
                        inkCanvas.EditingMode = savedMode.Value;
                    isTouchDown = false;
                    isMouseDown = false;
                    isMultiTouchTimerActive = false;
                    isWaitUntilNextTouchDown = false;
                    if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                    if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
            }
            finally
            {
                _changingCanvasGestureCapture = false;
                _changingCanvasGestureMode = false;
                _canvasGestureSavedMode = null;
                _canvasGestureSelectedStrokes = null;
                _canvasGestureStrokePoints = null;
                _canvasGestureDrawingAttributes = null;
                _canvasGestureGeometries = null;
                _canvasGestureElementTransforms = null;
                _canvasGestureShapeStartStrokes = null;
                _canvasGestureFirstContactId = -1;
                _canvasGestureSecondContactId = -1;
                _canvasGestureCompactAffineHistory = false;
                _canvasGestureCommittedAffine = null;
            }
        }

        private void CommitCompactAffineManipulationHistory(
            List<Stroke> movedStrokes,
            Matrix matrix,
            Dictionary<Stroke, DrawingAttributes> beforeAttributes,
            Dictionary<UIElement, Tuple<Transform, Transform>> elementTransforms,
            Dictionary<FilledGlyphStroke, Geometry> beforeGeometries = null)
        {
            if (movedStrokes == null || movedStrokes.Count == 0) return;
            bool affineChain = timeMachine.CanChainAffineManipulation(movedStrokes);
            var chainRootAfterPoints = affineChain
                ? null
                : new Dictionary<Stroke, StylusPointCollection>(movedStrokes.Count);
            Dictionary<FilledGlyphStroke, Geometry> chainRootBeforeGeometries = null;
            Dictionary<FilledGlyphStroke, Geometry> chainRootAfterGeometries = null;
            Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> attributeHistory =
                beforeAttributes != null
                    ? new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>()
                    : null;
            foreach (var stroke in movedStrokes)
            {
                if (affineChain)
                {
                    StrokeInitialHistory.Remove(stroke);
                    DeferredStrokeInitialHistory.Add(stroke);
                }
                else
                {
                    var afterPoints = stroke.StylusPoints.Clone();
                    StrokeInitialHistory[stroke] = afterPoints;
                    chainRootAfterPoints[stroke] = afterPoints;
                    if (stroke is FilledGlyphStroke glyph && glyph.GlyphGeometry != null)
                    {
                        chainRootAfterGeometries ??= new Dictionary<FilledGlyphStroke, Geometry>();
                        chainRootAfterGeometries[glyph] = glyph.GlyphGeometry;
                        if (beforeGeometries != null
                            && beforeGeometries.TryGetValue(glyph, out var beforeGeom)
                            && beforeGeom != null)
                        {
                            chainRootBeforeGeometries ??= new Dictionary<FilledGlyphStroke, Geometry>();
                            chainRootBeforeGeometries[glyph] = beforeGeom;
                        }
                    }
                }
                if (stroke is FilledGlyphStroke movedGlyph && movedGlyph.GlyphGeometry != null)
                {
                    StrokeInitialGeometryHistory[movedGlyph] = movedGlyph.GlyphGeometry;
                }
                if (beforeAttributes != null
                    && beforeAttributes.TryGetValue(stroke, out var before))
                {
                    var after = stroke.DrawingAttributes.Clone();
                    if (!AreDrawingAttributesEqual(before, after))
                        attributeHistory[stroke] = Tuple.Create(before, after);
                }
            }
            timeMachine.CommitAffineManipulationHistory(
                movedStrokes,
                matrix,
                chainRootAfterPoints,
                attributeHistory?.Count > 0 ? attributeHistory : null,
                elementTransforms?.Count > 0 ? elementTransforms : null,
                chainRootBeforeGeometries,
                chainRootAfterGeometries);
        }

        private void CommitCanvasGestureHistory()
        {
            CommitDeferredCanvasGesturePreview();
            if (_canvasGestureStrokePoints == null) return;
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            int diagSourceStrokes = _canvasGestureStrokePoints.Count;
            var compactAffine = _canvasGestureCommittedAffine;
            _canvasGestureCommittedAffine = null;
            var elements = new Dictionary<UIElement, Tuple<Transform, Transform>>();
            if (_canvasGestureElementTransforms != null)
                foreach (var item in _canvasGestureElementTransforms)
                    if (inkCanvas.Children.Contains(item.Key) && item.Value.Value != item.Key.RenderTransform.Value)
                        elements[item.Key] = Tuple.Create(item.Value, item.Key.RenderTransform.CloneCurrentValue());

            if (compactAffine != null)
            {
                CommitCompactAffineManipulationHistory(
                    compactAffine.Strokes,
                    compactAffine.Matrix,
                    _canvasGestureDrawingAttributes,
                    elements,
                    _canvasGestureGeometries);
                double compactElapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                string compactDetails =
                    $"source={_canvasGestureDiagSource} compact=true " +
                    $"sourceStrokes={diagSourceStrokes} strokes={compactAffine.Strokes.Count} " +
                    $"elements={elements.Count} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(compactAffine.Matrix)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(compactElapsed)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}";
                GpuInkZoomDiagnostics.Trace("gesture-history-commit", compactDetails);
                if (compactElapsed >= 40)
                    GpuInkZoomDiagnostics.Warning("gesture-history-commit-slow", compactDetails);
                _canvasGestureDiagSource = "unknown";
                return;
            }

            var presentStrokes = new HashSet<Stroke>(inkCanvas.Strokes, ReferenceEqualityComparer.Instance);
            var points = new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>();
            var attributes = new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>();
            Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> geometries = null;
            foreach (var item in _canvasGestureStrokePoints)
            {
                if (!presentStrokes.Contains(item.Key)) continue;
                var after = item.Key.StylusPoints.Clone();
                var beforeAttributes = _canvasGestureDrawingAttributes[item.Key];
                var afterAttributes = item.Key.DrawingAttributes.Clone();
                bool attributesChanged = !AreDrawingAttributesEqual(beforeAttributes, afterAttributes);
                bool pointsChanged = !item.Value.SequenceEqual(after);
                if (pointsChanged || attributesChanged)
                {
                    points[item.Key] = Tuple.Create(item.Value, after);
                    StrokeInitialHistory[item.Key] = after;
                }
                if (item.Key is FilledGlyphStroke glyph
                    && _canvasGestureGeometries != null
                    && _canvasGestureGeometries.TryGetValue(glyph, out var beforeGeom)
                    && beforeGeom != null
                    && glyph.GlyphGeometry != null
                    && (!ReferenceEquals(beforeGeom, glyph.GlyphGeometry) || pointsChanged))
                {
                    geometries ??= new Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>>();
                    geometries[glyph] = Tuple.Create(beforeGeom, glyph.GlyphGeometry);
                    StrokeInitialGeometryHistory[glyph] = glyph.GlyphGeometry;
                }
                if (attributesChanged) attributes[item.Key] = Tuple.Create(beforeAttributes, afterAttributes);
            }
            if (points.Count > 0 || attributes.Count > 0 || elements.Count > 0 || geometries?.Count > 0)
                timeMachine.CommitStrokeManipulationHistory(
                    points.Count > 0 ? points : null,
                    attributes.Count > 0 ? attributes : null,
                    elements.Count > 0 ? elements : null,
                    geometries);
            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
            string details =
                $"source={_canvasGestureDiagSource} compact=false " +
                $"sourceStrokes={diagSourceStrokes} pointChanges={points.Count} " +
                $"attributeChanges={attributes.Count} elements={elements.Count} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}";
            GpuInkZoomDiagnostics.Trace("gesture-history-commit", details);
            if (elapsed >= 40)
                GpuInkZoomDiagnostics.Warning("gesture-history-commit-slow", details);
            _canvasGestureDiagSource = "unknown";
        }
    }
}
